using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private const long TileCacheBudget = 16L * 1024 * 1024;
    private readonly Dictionary<Rect2I, Image> _reusableTiles = new();
    private (long Dependency, int DownstreamRadius)? _tileCacheBranch;
    private long _tileCacheBytes;

    private void ClearTileCache()
    {
        foreach (var raster in _reusableTiles.Values) raster.Dispose();
        _reusableTiles.Clear();
        _tileCacheBranch = null;
        _tileCacheBytes = 0;
    }

    internal static bool SupportsTiledNode(string kind) =>
        kind is "Image Source" or "Layer Source" or "Solid Color" or "Color Grade" or "Blur" or "Over" or "Merge" or "Alpha Extract" or "Mask";

    private CompositeBuffer? EvaluateGraphRoot(Resource document, Resource graph, string id, double time, bool force)
    {
        var dependencies = new GraphDependencies(this, document, graph);
        Vector2I canvas = Canvas(document);
        if ((long)canvas.X * canvas.Y >= TiledGraph.MinimumArea)
        {
            using var options = document.Get("processing_settings").AsGodotDictionary();
            if (Value(options, "tiled_graphs", true).AsBool())
            {
                using var frame = new TiledGraph(this, document, dependencies, time,
                    !force && dependencies.Cache && _previewMetrics != null);
                if (frame.Render(id) is { } tiled) return tiled;
            }
        }
        return EvaluateOwnedGraphBranch(document, graph, dependencies, id, time, force);
    }

    private CompositeBuffer? EvaluateOwnedGraphBranch(Resource document, Resource graph, GraphDependencies dependencies,
        string id, double time, bool force, string output = "", HashSet<string>? visiting = null)
    {
        var memo = new Dictionary<(string Node, string Port), CompositeBuffer>();
        CompositeBuffer? result = null;
        try { return result = EvalNode(document, graph, dependencies, id, time, memo, visiting ?? new(), force, outputPort: output); }
        finally
        {
            var buffers = new HashSet<CompositeBuffer>(ReferenceEqualityComparer.Instance);
            var images = new HashSet<Image>(ReferenceEqualityComparer.Instance);
            if (result != null)
            {
                buffers.Add(result);
                if (result.image is { } image) images.Add(image);
                if (result.validity is { } validity) images.Add(validity);
            }
            foreach (var value in memo.Values)
            {
                if (!buffers.Add(value)) continue;
                if (value.image is { } image && images.Add(image)) image.Dispose();
                if (value.validity is { } validity && images.Add(validity)) validity.Dispose();
                value.Dispose();
            }
        }
    }

    private sealed class TiledGraph(CompositingEvaluator evaluator, Resource document, GraphDependencies dependencies,
        double time, bool reuseTiles) : IDisposable
    {
        internal const int MinimumArea = 1280 * 720;
        private const int TileSize = 128;
        private const long IntermediateBudget = 32L * 1024 * 1024;

        private sealed class Node(string id, string kind) : IDisposable
        {
            internal string Id { get; } = id;
            internal string Kind { get; } = kind;
            internal Node? Primary, Secondary;
            internal Settings? Options;
            internal Image? Source;
            internal Vector2I Size;
            internal int Halo, Radius;
            internal int Work;
            internal Color Fill;
            internal CompositeInputColor.Profile Profile;
            internal bool Premultiplied;
            internal string Identity = "", Interpretation = "", Layout = "RGBA";
            internal float Aspect = 1;

            public void Dispose()
            {
                Source?.Dispose();
                Options?.Dispose();
            }
        }

        private readonly Dictionary<string, Node?> _planned = new(StringComparer.Ordinal);
        private readonly List<Node> _owned = new();
        private readonly Dictionary<(Node Node, Rect2I Area), Image> _tiles = new();
        private bool _hasProcessing;
        private Node? _reuse;

        internal CompositeBuffer? Render(string id)
        {
            if (Plan(id) is not { } root || !_hasProcessing || (long)root.Size.X * root.Size.Y < MinimumArea) return null;
            long extent = TileSize + 2L * root.Halo;
            if (extent * extent * _owned.Count * 16 > IntermediateBudget) return null;
            if (reuseTiles) SelectReusableBranch(root);
            var output = Image.CreateEmpty(root.Size.X, root.Size.Y, false, Image.Format.Rgbaf);
            int count = 0;
            try
            {
                for (int y = 0; y < root.Size.Y; y += TileSize)
                for (int x = 0; x < root.Size.X; x += TileSize)
                {
                    var area = new Rect2I(x, y, Math.Min(TileSize, root.Size.X - x), Math.Min(TileSize, root.Size.Y - y));
                    var raster = RenderTile(root, area);
                    output.BlitRect(raster, new Rect2I(Vector2I.Zero, area.Size), area.Position);
                    ++count;
                    ReleaseTiles();
                }
                evaluator.nodes_evaluated += _planned.Count;
                if (evaluator._previewMetrics is { } metrics) metrics.TilesRendered += count;
                var result = Buffer(output, time, root.Identity);
                result.channel_layout = root.Layout;
                result.pixel_aspect_ratio = root.Aspect;
                result.InputInterpretation = root.Interpretation;
                return result;
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }

        private void SelectReusableBranch(Node root)
        {
            var first = root.Primary;
            var second = root.Secondary;
            if (second != null && (first == null || second.Work > first.Work)) (first, second) = (second, first);
            foreach (var upstream in new[] { first, second })
            {
                if (upstream == null || upstream.Work == 0 ||
                    dependencies.KeyAt(upstream.Id, time) is not { Reuse: true } key) continue;
                int margin = root.Kind == "Blur" && upstream == root.Primary ? root.Radius : 0;
                var branch = (key.Key, margin);
                if (evaluator._tileCacheBranch != branch)
                {
                    evaluator.ClearTileCache();
                    evaluator._tileCacheBranch = branch;
                }
                _reuse = upstream;
                return;
            }
        }

        private Node? Plan(string id)
        {
            if (_planned.TryGetValue(id, out var known)) return known;
            if (_planned.Count >= 48 || dependencies.Node(id) is not { } model) return null;
            _planned[id] = null;
            string kind = Text(model, "kind");
            using (var nodeOptions = NodeSettings(model, time))
                if (CompositeCgiShot.RequiresFullFrame(nodeOptions)) return null;
            if (kind is "Output" or CompositeLinkedGroup.Output)
                return _planned[id] = Input("image");
            if (!SupportsTiledNode(kind)) return null;
            foreach (string port in CompositeValueNodes.InputNames(kind))
                if (dependencies.InputWire(id, port) != null) return null;
            var node = new Node(id, kind) { Options = NodeSettings(model, time) };
            _owned.Add(node);
            var settings = node.Options!;
            if (kind == "Color Grade" && !CompositeGraphNode.RepairActive(settings, time))
                return _planned[id] = Input("image");
            if (kind == "Solid Color")
            {
                node.Fill = Value(settings, "color", Colors.White).AsColor().SrgbToLinear();
                node.Size = Canvas(document);
                node.Aspect = (float)Number(document, "pixel_aspect_ratio");
            }
            else if (kind == "Image Source")
            {
                string path = Value(settings, "path", "").AsString();
                if (!ReadSource(node, path, settings, "linear_input")) return null;
            }
            else if (kind == "Layer Source")
            {
                var layer = evaluator._documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
                if (layer == null) return null;
                var layerKind = (CompositeLayer.Kind)layer.Get("kind").AsInt32();
                if (layerKind == CompositeLayer.Kind.Solid)
                {
                    node.Size = Canvas(document);
                    node.Fill = layer.Get("color").AsColor().SrgbToLinear();
                    node.Aspect = (float)Number(document, "pixel_aspect_ratio");
                }
                else
                {
                    if (layerKind is not (CompositeLayer.Kind.Image or CompositeLayer.Kind.Cgi or CompositeLayer.Kind.Vfx))
                        return null;
                    using var options = CompositingEvaluator.Options(layer);
                    if (Value(options, "live_scene", false).AsBool() ||
                        !ReadSource(node, Text(layer, "source_path"), options, "scene_linear", layer.Get("source_image").As<Texture2D>()))
                        return null;
                }
            }
            else
            {
                bool blend = kind is "Over" or "Merge";
                if (Input(blend ? "background" : "image") is not { } primary) return null;
                string mask = blend ? "foreground" : "mask";
                var secondary = Input(mask);
                if ((secondary == null && (blend || kind == "Mask" || dependencies.Input(id, mask) != null)) ||
                    secondary != null && primary.Size != secondary.Size)
                    return null;
                node.Primary = primary;
                node.Secondary = secondary;
                node.Size = primary.Size;
                node.Aspect = primary.Aspect;
                node.Layout = primary.Layout;
                node.Identity = primary.Identity;
                node.Interpretation = primary.Interpretation;
                node.Halo = Math.Max(primary.Halo, secondary?.Halo ?? 0);
                node.Work = 1 + Math.Max(primary.Work, secondary?.Work ?? 0);
                _hasProcessing = true;
                switch (kind)
                {
                    case "Blur":
                        node.Radius = Math.Clamp(Value(settings, "radius", 2).AsInt32(), 0, 32);
                        node.Halo += node.Radius;
                        if (secondary != null) node.Identity = "blur:" + primary.Identity + ":" + secondary.Identity;
                        break;
                    case "Color Grade" when secondary != null:
                        node.Identity = "selective_grade:" + primary.Identity;
                        break;
                    case "Alpha Extract":
                        bool match = Value(settings, "match_input", false).AsBool();
                        if (!match && primary.Size != Canvas(document)) return null;
                        node.Layout = "mask_coverage";
                        if (!match) node.Aspect = (float)Number(document, "pixel_aspect_ratio");
                        node.Interpretation = "";
                        node.Identity = "alpha:" + primary.Identity;
                        break;
                    case "Mask":
                        node.Identity = "matte:" + primary.Identity + ":" + secondary!.Identity;
                        break;
                    case "Over":
                    case "Merge":
                        node.Identity = "merge:" + primary.Identity + ":" + secondary!.Identity;
                        node.Interpretation = "";
                        break;
                }
            }
            return node.Size.X > 0 && node.Size.Y > 0 ? _planned[id] = node : null;

            Node? Input(string port)
            {
                if (dependencies.InputWire(id, port) is not { } wire) return null;
                if (wire.Output == "mask" && dependencies.Node(wire.Node) is { } upstream && Text(upstream, "kind") == "Mask")
                    return null;
                return Plan(wire.Node);
            }
        }

        private static bool ReadSource(Node node, string path, Settings settings, string linearKey, Texture2D? texture = null)
        {
            string identity = path.Length > 0 ? path : texture?.ResourcePath ?? "";
            node.Profile = CompositeInputColor.Still(CompositeInputColor.Read(Value(settings, CompositeInputColor.Property, 0)),
                identity, Value(settings, linearKey, false).AsBool());
            if (node.Profile == CompositeInputColor.Profile.RawData) return false;
            node.Source = texture?.GetImage() ?? (path.Length > 0 && Godot.FileAccess.FileExists(path)
                ? Image.LoadFromFile(ProjectSettings.GlobalizePath(path)) : null);
            if (node.Source == null || node.Source.IsEmpty() || node.Source.IsCompressed()) return false;
            node.Premultiplied = Value(settings, "premultiplied", false).AsBool();
            node.Work = 1;
            node.Size = node.Source.GetSize();
            node.Identity = identity;
            node.Interpretation = DescribeInputColor(node.Profile, node.Premultiplied);
            return true;
        }

        private Image RenderTile(Node node, Rect2I area)
        {
            if (_tiles.TryGetValue((node, area), out var cached)) return cached;
            if (node == _reuse && evaluator._reusableTiles.TryGetValue(area, out var reused))
            {
                if (evaluator._previewMetrics is { } metrics) metrics.TilesReused++;
                return reused;
            }
            var settings = node.Options!;
            Image output;
            switch (node.Kind)
            {
                case "Image Source":
                case "Layer Source" when node.Source != null:
                    using (var crop = node.Source!.GetRegion(area))
                        output = InterpretRaster(crop, node.Profile, node.Premultiplied);
                    break;
                case "Solid Color":
                case "Layer Source":
                    output = Image.CreateEmpty(area.Size.X, area.Size.Y, false, Image.Format.Rgbaf);
                    output.Fill(node.Fill);
                    break;
                case "Blur":
                    output = BlurTile(node, area);
                    break;
                case "Color Grade":
                    output = evaluator._pixels.Grade(RenderTile(node.Primary!, area), settings,
                        node.Secondary == null ? null : RenderTile(node.Secondary, area));
                    break;
                case "Alpha Extract":
                    output = evaluator._pixels.ExtractMatte(RenderTile(node.Primary!, area), area.Size.X, area.Size.Y,
                        Value(settings, "channel", 0).AsInt32(), false, false);
                    break;
                case "Mask":
                    Color? plate = Value(settings, "edge_cleanup", false).AsBool()
                        ? Value(settings, "edge_background", Colors.Black).AsColor() : null;
                    output = evaluator._pixels.ApplyMatte(RenderTile(node.Primary!, area), RenderTile(node.Secondary!, area),
                        Value(settings, "replace_alpha", false).AsBool(), plate, Value(settings, "edge_cleanup_strength", 1f).AsSingle());
                    break;
                default:
                    int mode = node.Kind == "Merge" ? Value(settings, "mode", 0).AsInt32() : 0;
                    output = evaluator._pixels.blend(RenderTile(node.Primary!, area), RenderTile(node.Secondary!, area),
                        mode, Value(settings, "opacity", 1d).AsSingle(), null, false);
                    break;
            }
            _tiles[(node, area)] = output;
            if (node == _reuse)
            {
                long bytes = (long)area.Size.X * area.Size.Y * 16;
                long retained = evaluator._tileCacheBytes + bytes;
                if (retained <= TileCacheBudget && evaluator._cacheBytes + evaluator._textCacheBytes + retained <= CacheBudget)
                {
                    evaluator._reusableTiles[area] = (Image)output.Duplicate();
                    evaluator._tileCacheBytes = retained;
                }
            }
            return output;
        }

        private Image BlurTile(Node node, Rect2I area)
        {
            if (node.Radius == 0) return (Image)RenderTile(node.Primary!, area).Duplicate();
            var matte = node.Secondary == null ? null : RenderTile(node.Secondary, area);
            if (matte != null && !CompositePixelFilters.HasMaskCoverage(matte))
                return (Image)RenderTile(node.Primary!, area).Duplicate();
            var halo = area.Grow(node.Radius).Intersection(new Rect2I(Vector2I.Zero, node.Size));
            var original = RenderTile(node.Primary!, halo);
            using var filtered = evaluator._pixels.blur(original, node.Radius);
            var core = new Rect2I(area.Position - halo.Position, area.Size);
            var blurred = filtered.GetRegion(core);
            if (matte == null) return blurred;
            using (blurred)
            using (var source = original.GetRegion(core))
                return evaluator._pixels.mix_adjustment(source, blurred, 1, matte);
        }

        private void ReleaseTiles()
        {
            foreach (var image in _tiles.Values) image.Dispose();
            _tiles.Clear();
        }

        public void Dispose()
        {
            ReleaseTiles();
            foreach (var node in _owned) node.Dispose();
        }
    }
}
