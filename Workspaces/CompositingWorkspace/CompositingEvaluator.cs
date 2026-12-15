using System.Linq;
using Godot;
using System;
using System.Collections.Generic;
using Array = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator : RefCounted
{
    [Export] public string last_error { get; set; } = "";
    [Export] public int nodes_evaluated { get; set; }
    [Export] public int graph_cache_hits { get; set; }
    internal int SourceCacheHits { get; private set; }
    internal int BranchCacheHits { get; private set; }
    private readonly Dictionary<long, (CompositeBuffer Buffer, LinkedListNode<long> Recency, bool Packed)> _cache = new();
    private readonly LinkedList<long> _recentFrames = new();
    private const long CacheBudget = 256L * 1024 * 1024;
    internal static bool SupportsFullPreview(Vector2I size) => size.X is > 0 and <= 8192 && size.Y is > 0 and <= 8192 &&
        (long)size.X * size.Y * 32 <= CacheBudget;
    private long _cacheBytes;
    private const long TextCacheBudget = 16L * 1024 * 1024;
    private readonly Dictionary<long, Image> _textCache = new();
    private long _textCacheBytes;
    private readonly HashSet<string> _evaluationStack = new();
    private readonly HashSet<(string Document, string Layer)> _maskStack = new();
    private readonly HashSet<(ulong Document, string Layer)> _groupStack = new();
    private int _temporalDepth;
    private readonly CompositePixelFilters _pixels = new();
    private readonly CompositingDocument _documents = new();
    private readonly CompositeGraph _graphs = new();
    internal CompositeSceneRenderHost? SceneRenderer { get; set; }
    internal CompositeFootageFrames? FootageReaderOverride { get; set; }
    internal CompositeFootageFrames? FootageReader => FootageReaderOverride ?? SceneRenderer?.Footage;
    private static string Text(Resource resource, string key) => resource.Get(key).AsString();
    private static double Number(Resource resource, string key) => resource.Get(key).AsDouble();
    private static Variant Value(Settings settings, string key, Variant fallback = default) => settings.TryGetValue(key, out var value) ? value : fallback;
    private static Settings Options(Resource resource) => resource.Get("settings").AsGodotDictionary();
    private static bool CacheEnabled(Resource document)
    {
        using var settings = document.Get("processing_settings").AsGodotDictionary();
        return Value(settings, "cache", true).AsBool();
    }
    private static bool DraftTemporal(Resource document)
    {
        using var settings = document.Get("processing_settings").AsGodotDictionary();
        return Value(settings, "draft_temporal", false).AsBool();
    }
    private static CompositeSceneRenderHost.Quality SceneQuality(Resource document)
    {
        using var settings = document.Get("processing_settings").AsGodotDictionary();
        int fallback = Value(settings, "draft_temporal", false).AsBool() ? (int)CompositeSceneRenderHost.Quality.Fast : 0;
        int quality = Value(settings, "scene_render_quality", fallback).AsInt32();
        return (CompositeSceneRenderHost.Quality)Math.Clamp(quality, 0, 3);
    }
    private static long Key(params Variant[] values)
    {
        using var parts = new Array(values);
        return GD.Hash(parts);
    }
    private static Vector2I Canvas(Resource document) => document.Get("canvas_size").AsVector2I();
    private static bool IsDocument(Resource document) => document is CompositingDocument
        || document.GetScript().As<Script>()?.ResourcePath == "res://Workspaces/CompositingWorkspace/compositing_document.gd";
    public void clear_cache()
    {
        foreach (var value in _cache.Values) ReleaseBuffer(value.Buffer);
        _cache.Clear();
        _recentFrames.Clear();
        _cacheBytes = 0;
        ClearTileCache();
        ClearTextCache();
        _tracking.Clear();
        _shotCrops.Clear();
        _linkedSources.Clear();
        _bakeChecks.Clear();
        _paintedCoverage.Clear();
        _paintedCoverageBytes = 0;
        ClearLocalInpaint();
    }
    private CompositeBuffer? Fail(string message) { last_error = message; return null; }

    private CompositeBuffer? ReadCache(long key)
    {
        if (!_cache.TryGetValue(key, out var saved)) return null;
        _recentFrames.Remove(saved.Recency);
        _recentFrames.AddLast(saved.Recency);
        if (_previewMetrics != null) _previewMetrics.CacheHits++;
        var copy = saved.Buffer.duplicate_buffer();
        if (saved.Packed) copy.image!.Convert(Image.Format.Rgbaf);
        return copy;
    }

    private void Store(long key, CompositeBuffer value, Resource document)
    {
        var compact = PackPreviewCache(document) ? PackPreviewBuffer(value) : null;
        long bytes = CacheBytes(compact ?? value);
        if (bytes > CacheBudget)
        {
            if (compact != null) ReleaseBuffer(compact);
            return;
        }
        if (bytes + _tileCacheBytes + _textCacheBytes > CacheBudget) ClearTextCache();
        if (bytes + _tileCacheBytes > CacheBudget) ClearTileCache();
        void Evict(long id)
        {
            if (!_cache.Remove(id, out var old)) return;
            _recentFrames.Remove(old.Recency);
            _cacheBytes -= CacheBytes(old.Buffer);
            ReleaseBuffer(old.Buffer);
        }
        Evict(key);
        while (_cache.Count > 0 && (_cache.Count >= 48 || _cacheBytes + _tileCacheBytes + _textCacheBytes + bytes > CacheBudget))
        {
            Evict(_recentFrames.First!.Value);
        }
        _cache[key] = (compact ?? value.duplicate_buffer(), _recentFrames.AddLast(key), compact != null);
        _cacheBytes += bytes;
    }
    private static long CacheBytes(CompositeBuffer buffer)
    {
        static long Read(Image? image, int stride) => image == null ? 0 : (long)image.GetWidth() * image.GetHeight() * stride;
        int stride = buffer.image?.GetFormat() switch { Image.Format.Rf => 4, Image.Format.Rgbah => 8, _ => 16 };
        return Read(buffer.image, stride) + Read(buffer.validity, 4);
    }
    private static bool PackPreviewCache(Resource document)
    {
        using var settings = document.Get("processing_settings").AsGodotDictionary();
        return Value(settings, "draft_temporal", false).AsBool() && Value(settings, "compact_preview_cache", true).AsBool();
    }

    private static CompositeBuffer? PackPreviewBuffer(CompositeBuffer source)
    {
        if (source.channel_layout != "RGBA" || source.color_space == "data" || source.image is not { } image ||
            image.GetFormat() != Image.Format.Rgbaf || image.HasMipmaps() ||
            Math.Max(image.GetWidth(), image.GetHeight()) > 2048) return null;

        var input = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(image.GetData());
        foreach (float value in input)
            if (!float.IsFinite(value) || Math.Abs(value) > 65504) return null;
        var bytes = new byte[checked(input.Length * 2)];
        var packed = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(bytes);
        for (int i = 0; i < packed.Length; i++) packed[i] = (Half)input[i];
        return source.WithImage(Image.CreateFromData(image.GetWidth(), image.GetHeight(), false, Image.Format.Rgbah, bytes));
    }

    private static void ReleaseBuffer(CompositeBuffer buffer)
    {
        buffer.image?.Dispose();
        buffer.validity?.Dispose();
        buffer.Dispose();
    }

    private void ClearTextCache()
    {
        foreach (var raster in _textCache.Values) raster.Dispose();
        _textCache.Clear();
        _textCacheBytes = 0;
    }

    private void CacheTextRaster(long key, Image raster)
    {
        static long Bytes(Image value) => (long)value.GetWidth() * value.GetHeight() * 16;
        long bytes = Bytes(raster);
        long available = Math.Min(TextCacheBudget, CacheBudget - _cacheBytes - _tileCacheBytes);
        if (bytes > available) return;
        while (_textCache.Count > 0 && (_textCache.Count >= 32 || _textCacheBytes + bytes > available))
        {
            using var iterator = _textCache.Keys.GetEnumerator();
            if (!iterator.MoveNext() || !_textCache.Remove(iterator.Current, out var old)) break;
            _textCacheBytes -= Bytes(old);
            old.Dispose();
        }
        _textCache[key] = (Image)raster.Duplicate();
        _textCacheBytes += bytes;
    }

    public CompositeBuffer? evaluate(Resource? document, double time, bool force = false)
    {
        last_error = ""; nodes_evaluated = 0; graph_cache_hits = 0; SourceCacheHits = BranchCacheHits = 0;
        if (document == null || !IsDocument(document)) return Fail("Composition is missing or invalid.");
        string identity = document.ResourcePath.Length > 0 ? LinkedPath(document.ResourcePath) : Text(document, "document_id");
        if (_evaluationStack.Count >= 32) return Fail("Linked composition nesting exceeds 32 documents.");
        if (!_evaluationStack.Add(identity)) return Fail("Linked composition cycle detected at '" + Text(document, "title") + "'.");
        try
        {
            if (document.Get("working_color_space").AsInt32() != 0) return Fail("The selected working color space is not supported by the float preview backend.");
            string[] errors = _documents.validate_resource(document);
            if (errors.Length > 0) return Fail(string.Join("; ", errors));
            if (!double.IsFinite(time) || time < 0 || time > Number(document, "duration")) return Fail("Requested frame lies outside the composition duration.");
            var linked = LinkedVersion(document);
            // Sequence files are evaluated and stamped at their actual sample times, including subframes.
            bool cache = CacheEnabled(document) && !linked.ImageSequences;
            long key = Key(_documents.SignatureWithGraph(document, null, includeLayout: false), linked.Version, Math.Round(time * Number(document, "frame_rate"), 5), Canvas(document), document.Get("working_color_space"));
            if (!force && cache && ReadCache(key) is { } cached) return cached;
            CompositeBuffer output = Transparent(document, time); var seen = new HashSet<string>();
            foreach (Variant value in document.Get("layers").AsGodotArray())
            {
                var item = value.As<Resource>();
                if (item != null && Text(item, "parent_id").Length == 0)
                {
                    var next = RenderLayer(document, item, output, time, seen);
                    if (next != output) ReleaseBuffer(output);
                    output = next;
                }
                if (last_error.Length > 0)
                {
                    ReleaseBuffer(output);
                    return null;
                }
            }
            output.source_identity = key.ToString();
            if (cache) Store(key, output, document);
            return output;
        }
        finally { _evaluationStack.Remove(identity); }
    }

    private long GraphKey(Resource document, Resource graph, double time, string node, out bool cache)
    {
        var linked = LinkedVersion(document, graph);
        using var nodes = graph.Get("nodes").AsGodotArray();
        bool sequence = nodes.Any(value => value.As<Resource>() is { } item && Text(item, "kind") == CompositeImageSequence.Kind);
        cache = CacheEnabled(document) && !linked.ImageSequences && !sequence;
        return Key(_documents.SignatureWithGraph(document, graph, includeLayout: false), linked.Version,
            Text(graph, "id"), node, Math.Round(time * Number(document, "frame_rate"), 5), Canvas(document));
    }

    public CompositeBuffer? evaluate_graph(Resource? document, Resource? graph, double time, bool force = false)
    {
        last_error = "";
        if (document == null || graph == null) return Fail("Composition graph is missing.");
        string output = CompositeGraph.PreviewOutput(graph);
        long key = GraphKey(document, graph, time, output, out bool cache);
        if (!force && cache && ReadCache(key) is { } cached) { graph_cache_hits++; return cached; }
        string[] errors = _graphs.CompileOutput(graph);
        if (errors.Length > 0) return Fail(string.Join("; ", errors));
        var result = EvaluateGraphRoot(document, graph, output, time, force);
        if (result == null) { if (last_error.Length == 0) last_error = "Graph output did not produce an image."; return null; }
        if (last_error.Length > 0)
        {
            ReleaseBuffer(result);
            return null;
        }
        if (cache) Store(key, result, document);
        return result;
    }

    public CompositeBuffer? evaluate_node_output(Resource? document, Resource? graph, string node_id, double time)
    {
        last_error = ""; nodes_evaluated = 0;
        if (document == null || graph == null || _graphs.node_resource(graph, node_id) == null) return Fail("The selected graph node is missing.");
        long key = GraphKey(document, graph, time, node_id, out bool cache);
        if (cache && ReadCache(key) is { } cached) { graph_cache_hits++; return cached; }
        var result = EvaluateGraphRoot(document, graph, node_id, time, false);
        if (last_error.Length > 0)
        {
            if (result != null) ReleaseBuffer(result);
            return null;
        }
        if (result != null && cache) Store(key, result, document);
        if (result == null && last_error.Length == 0) last_error = "The selected node does not produce an image.";
        return result;
    }

    private string _keyDiagnosticNode = "";
    private CompositePixelFilters.KeyView _keyDiagnosticView;

    internal CompositeBuffer? EvaluateKeyDiagnostic(Resource document, Resource graph, string nodeId, double time,
        CompositePixelFilters.KeyView view)
    {
        last_error = ""; nodes_evaluated = 0;
        if (_graphs.node_resource(graph, nodeId) is not { } node || Text(node, "kind") != "Chroma Key")
            return Fail("Select a Chroma Key node to inspect its key.");
        _keyDiagnosticNode = nodeId;
        _keyDiagnosticView = view;
        try
        {
            var result = EvalNode(document, graph, new GraphDependencies(this, document, graph), nodeId,
                time, new(), new(), false);
            return last_error.Length == 0 ? result : null;
        }
        finally
        {
            _keyDiagnosticNode = "";
            _keyDiagnosticView = CompositePixelFilters.KeyView.Color;
        }
    }

    internal CompositeBuffer? evaluate_layer_preview(Resource document, string id, double time)
    {
        last_error = "";
        nodes_evaluated = 0;
        var layer = _documents.layer_resource(document, id);
        if (layer == null) return Fail("Select a layer to preview it.");
        var kind = (CompositeLayer.Kind)layer.Get("kind").AsInt32();
        if (kind == CompositeLayer.Kind.Mask)
        {
            // Processed footage has no implicit canvas mapping for its
            // original source alpha. Preview that generated mask in its
            // authored source coordinates; normal Mask() consumers continue
            // to require a valid canvas mapping.
            using var maskOptions = Options(layer);
            if (CompositePaintedMatte.SourceBound(maskOptions) &&
                Value(maskOptions, CompositePaintedMatte.Enabled, false).AsBool() &&
                _documents.layer_resource(document, Value(maskOptions, CompositeRotoTiming.Property, "").AsString()) is { } source &&
                Text(source, "processing_graph_id").Length > 0)
            {
                var raw = RenderSourceRoto(document, layer, time);
                if (raw != null) raw.InputInterpretation = "Source-space matte · route through the footage processing graph";
                return raw;
            }
            var matte = Mask(document, id, time);
            if (matte == null) return Fail(last_error.Length > 0 ? last_error : "The selected mask has no image.");
            var result = Buffer(matte, time, "mask:" + id, document);
            result.channel_layout = "mask_coverage";
            return result;
        }
        if (kind == CompositeLayer.Kind.Adjustment)
        {
            using var scope = (Resource)document.Duplicate(true);
            scope.Set("solo_layer_id", "");
            var stopAt = new Dictionary<string, string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            for (var current = layer; current != null && visited.Add(Text(current, "id"));)
            {
                string parent = Text(current, "parent_id");
                stopAt[parent] = Text(current, "id");
                current = parent.Length == 0 ? null : _documents.layer_resource(document, parent);
            }
            var past = new HashSet<string>(StringComparer.Ordinal);
            using var layers = scope.Get("layers").AsGodotArray();
            foreach (var value in layers)
            {
                if (value.AsGodotObject() is not Resource item) continue;
                string parent = Text(item, "parent_id");
                if (past.Contains(parent)) item.Set("visible", false);
                if (stopAt.GetValueOrDefault(parent) == Text(item, "id")) past.Add(parent);
            }
            return evaluate(scope, time);
        }
        var previous = document.Get("solo_layer_id");
        document.Set("solo_layer_id", id);
        try { return evaluate(document, time); }
        finally { document.Set("solo_layer_id", previous); }
    }

    private CompositeBuffer? EvalNode(Resource document, Resource graph, GraphDependencies plan, string id, double time,
        Dictionary<(string Node, string Port), CompositeBuffer> memo, HashSet<string> visiting, bool force,
        Func<CompositeLinkedGroup.Port, double, CompositeBuffer?>? groupInput = null, string outputPort = "")
    {
        var node = plan.Node(id);
        if (node == null) return Fail("Graph contains a missing node.");
        string kind = Text(node, "kind");
        bool warpedMask = outputPort == "mask" && CompositeWarpNodes.SupportsMask(kind);
        bool retimedMask = outputPort == "mask" && kind is RetimeNode or FrameDelayNode;
        bool auxiliaryWarp = CompositeWarpNodes.Auxiliary(kind, outputPort);
        bool repairPlate = outputPort == "plate" && kind == "Clean Plate";
        bool repairMissing = outputPort == "missing" && kind == "Clean Plate";
        bool repairUncertainty = outputPort == "uncertainty" && kind == "Frame Repair";
        bool depthVisibility = outputPort == "mask" && kind == "Depth Compare";
        bool alphaOutput = outputPort == "mask" && (kind is "Mask" or "Chroma Key" or "Luma Key");
        var memoKey = (id, kind == CompositeLinkedGroup.Kind || warpedMask || retimedMask || auxiliaryWarp || alphaOutput || repairPlate || repairMissing ||
            repairUncertainty || depthVisibility ? outputPort : "");
        if (memo.TryGetValue(memoKey, out var cached)) return cached;
        if (alphaOutput)
        {
            var keyed = EvalNode(document, graph, plan, id, time, memo, visiting, force, groupInput);
            if (keyed?.image == null) return null;
            if (keyed.channel_layout == "mask_coverage") return memo[memoKey] = keyed;
            return memo[memoKey] = ReadImageMatte(keyed, document, time, true, 0);
        }
        if (!visiting.Add(id)) return Fail("Graph cycle detected.");
        var measurement = _previewMetrics;
        long measuredAt = 0;
        string measuredKind = "";
        string measuredGraph = "";
        try
        {
            if (measurement != null) measuredGraph = Text(graph, "id");
            bool diagnostic = groupInput == null && id == _keyDiagnosticNode && _keyDiagnosticView != CompositePixelFilters.KeyView.Color;
            var dependency = plan.Cache && !diagnostic && groupInput == null ? plan.KeyAt(id, time) : null;
            long outputKey = dependency is { } stamp
                ? warpedMask || retimedMask || auxiliaryWarp || repairPlate || repairMissing || repairUncertainty || depthVisibility
                    ? Key(stamp.Key, outputPort) : stamp.Key : 0;
            if (!force && dependency is { Reuse: true } saved && ReadCache(outputKey) is { } source)
            {
                if (saved.Source) SourceCacheHits++;
                else BranchCacheHits++;
                measurement?.RecordNode(measuredGraph, id, kind, 0, cached: true);
                memo[memoKey] = source;
                return source;
            }
            using Settings settings = NodeSettings(node, time);
            CompositeBuffer? result = null;
            if (measurement != null)
            {
                measuredAt = System.Diagnostics.Stopwatch.GetTimestamp();
                measuredKind = kind;
            }
            nodes_evaluated++;
            CompositeBuffer? InputAt(string port, double at)
            {
                if (plan.InputWire(id, port) is not { } wire) return null;
                return EvalNode(document, graph, plan, wire.Node, at, at == time ? memo : new(),
                    visiting, force, groupInput, wire.Output);
            }
            CompositeBuffer? Input(string port) => InputAt(port, time);
            Variant InputValue(string port, Variant fallback) => Input(port) is { ValueType.Length: > 0 } signal
                ? signal.Value : fallback;
            if (TryCgiShotGate(document, kind, settings, time, out var gated)) result = gated;
            else if (CompositeGraphNode.CanBypassRepair(kind) && !CompositeGraphNode.RepairActive(settings, time))
            {
                result = Input("image");
                if (result?.image is { } unprocessed && (repairPlate || repairUncertainty || repairMissing))
                {
                    var size = unprocessed.GetSize();
                    result = repairUncertainty
                        ? ConfidenceRaster(document, result, size, new byte[checked(size.X * size.Y)], time)
                        : repairMissing ? MissingRepairCoverage(result, size, default, null, null)
                        : result.WithImage(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgbaf));
                }
            }
            else switch (kind)
            {
                case CompositeImageSequence.Kind: result = ImageSequence(document, settings, time); break;
                case "Image Source":
                    string imagePath = InputValue("resource", Value(settings, "path", "")).AsString();
                    if (last_error.Length == 0)
                        result = ImageSource(CompositeSourceAssets.Resolve(imagePath, ProjectAssetReference.Root()), time, settings);
                    break;
                case CompositeValueNodes.Scalar: case CompositeValueNodes.Integer: case CompositeValueNodes.Boolean:
                case CompositeValueNodes.ColorValue: case CompositeValueNodes.Vector2Value: case CompositeValueNodes.Vector3Value:
                case CompositeValueNodes.TransformValue: case CompositeValueNodes.ResourceValue:
                    result = CompositeValueNodes.Evaluate(kind, settings, time); break;
                case CompositeValueNodes.SelectImage:
                    bool chooseFirst = InputValue("condition", Value(settings, "condition", false)).AsBool();
                    if (last_error.Length == 0) result = Input(chooseFirst ? "when_true" : "when_false");
                    break;
                case CompositeRgbNodes.Extract:
                case CompositeRgbNodes.Combine:
                    var rgbSource = Input(kind == CompositeRgbNodes.Extract ? "image" : "rgb");
                    var rgbMatte = kind == CompositeRgbNodes.Combine ? Input("mask") : null;
                    if (last_error.Length == 0) result = ConvertRgb(kind, rgbSource, rgbMatte);
                    break;
                case CompositeAlphaNodes.Premultiply:
                case CompositeAlphaNodes.Unpremultiply:
                    var alphaSource = Input(CompositeAlphaNodes.Input(kind));
                    if (last_error.Length == 0) result = ConvertAlpha(kind, alphaSource);
                    break;
                case CompositeWarpNodes.Reframe: case CompositeWarpNodes.CornerPin: case CompositeWarpNodes.UvMap: case CompositeWarpNodes.Mesh: case CompositeWarpNodes.Tracked:
                    result = EvaluateWarp(document, kind, settings, Input, outputPort); break;
                case CompositeLinkedGroup.Kind:
                    if (node is CompositeGraphNode groupNode)
                        result = EvaluateLinkedGroup(document, groupNode, settings, outputPort, time, InputAt);
                    break;
                case CompositeLinkedGroup.Input when groupInput != null && node is CompositeGraphNode boundary:
                    var port = new CompositeLinkedGroup.Port(id, CompositeLinkedGroup.BoundaryName(boundary),
                        CompositeLinkedGroup.BoundaryType(boundary));
                    result = groupInput(port, time);
                    if (result == null && last_error.Length == 0) return Fail("Connect the group input “" + port.Name + "”.");
                    break;
                case CompositeLinkedGroup.Input when node is CompositeGraphNode previewBoundary &&
                    CompositeLinkedGroup.BoundaryType(previewBoundary) != "image":
                    return Fail("Preview this typed Group Input through a linked instance.");
                case CompositeLinkedGroup.Input:
                case "Layer Source":
                    var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
                    if (layer == null)
                    {
                        if (kind == CompositeLinkedGroup.Input) return Transparent(document, time);
                        return Fail("Layer Source needs a valid layer reference.");
                    }
                    using (var copy = _animated_layer(document, layer, time))
                    {
                        copy.Set("processing_graph_id", "");
                        if (ResolveCgiCamera(document, settings, time, out var calibratedBeauty))
                        {
                            result = LayerSource(document, copy, time, calibratedBeauty);
                            if (result != null && kind == "Layer Source" &&
                                Value(settings, CompositeCgiShot.Plate, "").AsString() == Text(layer, "id") &&
                                Value(settings, CompositeCgiShot.Scene, "").AsString().Length == 0)
                                result = AlignCgiPlate(document, copy, result);
                        }
                    }
                    break;
                case CompositePatternNodes.Gradient: case CompositePatternNodes.Checkerboard: case CompositePatternNodes.Shape:
                    result = RenderPattern(document, kind, settings, time); break;
                case "Solid Color":
                    var tint = InputValue("tint", Value(settings, "color", Colors.White)).AsColor();
                    var rgb = InputValue("rgb", new Vector3(tint.R, tint.G, tint.B)).AsVector3();
                    if (last_error.Length == 0) result = Solid(document, new Color(rgb.X, rgb.Y, rgb.Z, tint.A), time);
                    break;
                case "Over": case "Merge":
                    var foreground = Input("foreground"); var background = Input("background");
                    double opacity = InputValue("opacity", Value(settings, "opacity", 1d)).AsDouble();
                    if (foreground != null && background != null && last_error.Length == 0)
                        result = Blend(background, foreground, kind == "Merge" ? Value(settings, "mode", 0).AsInt32() : 0,
                            Math.Clamp(opacity, 0, 1), null);
                    break;
                case "Color Grade":
                    if (Input("image") is { image: { } ungraded } grade)
                    {
                        if (plan.Input(id, "mask") == null) result = _grade(grade, settings);
                        else if (Input("mask") is { image: { } gradeMatte } gradeMask)
                        {
                            using var linear = StraightLinearCopy(grade, ungraded);
                            using var coverage = gradeMask.alpha_association == "premultiplied"
                                ? CoverageImage(ReadTemporalCoverage(gradeMatte, true), gradeMatte.GetSize()) : null;
                            result = ProcessStraightColor(grade, _pixels.Grade(linear ?? ungraded, settings, coverage ?? gradeMatte),
                                "selective_grade:" + grade.source_identity);
                        }
                    }
                    break;
                case "Color Match":
                    if (Input("image") is { } inputColor && Input("reference") is { } referenceColor)
                        result = ColorMatch(inputColor, referenceColor, settings);
                    break;
                case "Color LUT":
                    if (Input("image") is { } colors) result = ApplyLuts(colors, settings);
                    break;
                case CompositeChannelNodes.Extract: case CompositeChannelNodes.Combine: case CompositeChannelNodes.Shuffle:
                case CompositeChannelNodes.Copy: case CompositeChannelNodes.Arithmetic: case CompositeChannelNodes.Matte:
                    result = EvaluateChannels(kind, settings, Input, port => plan.Input(id, port) != null);
                    break;
                case "Alpha Extract":
                    if (Input("image") is { image: not null } alpha)
                        result = ReadImageMatte(alpha, document, time, Value(settings, "match_input", false).AsBool(),
                            Value(settings, "channel", 0).AsInt32());
                    break;
                case CompositeMatteNodes.Combine: case CompositeMatteNodes.Refine: case CompositeMatteNodes.Transform:
                    result = EvaluateMatteNode(kind, settings, Input); break;
                case "Temporal Matte":
                    result = SmoothMatte(document, graph, time, settings, at => InputAt("mask", at),
                        plan.Input(id, "guide") != null ? at => InputAt("guide", at) : null);
                    break;
                case "Mask":
                    var masked = Input("image"); var matte = Input("mask");
                    if (masked?.image is { } subjectImage && matte?.image is { } matteImage)
                    {
                        using var subjectLinear = StraightLinearCopy(masked, subjectImage);
                        bool replace = Value(settings, "replace_alpha", false).AsBool();
                        Color? edgeBackground = Value(settings, "edge_cleanup", false).AsBool()
                            ? Value(settings, "edge_background", Colors.Black).AsColor() : null;
                        using var fitted = Value(settings, "fit_mask", false).AsBool() && matteImage.GetSize() != subjectImage.GetSize()
                            ? (Image)matteImage.Duplicate() : null;
                        fitted?.Resize(subjectImage.GetWidth(), subjectImage.GetHeight(), Image.Interpolation.Bilinear);
                        result = ProcessStraightColor(masked, _pixels.ApplyMatte(subjectLinear ?? subjectImage, fitted ?? matteImage, replace, edgeBackground,
                            Value(settings, "edge_cleanup_strength", 1f).AsSingle(), matte.alpha_association == "premultiplied"),
                            "matte:" + masked.source_identity + ":" + matte.source_identity);
                        result.frame_time = time;
                    }
                    break;
                case "Roto Matte":
                    int matteSource = Value(settings, RotoMatteSource, 0).AsInt32();
                    if (matteSource is 1 or 2)
                    {
                        result = RenderTrackedRegionMatte(document, settings, time, matteSource == 2);
                        break;
                    }
                    var matteLayer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
                    if (matteLayer == null || matteLayer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Mask)
                        return Fail("Roto Matte needs a mask layer.");
                    if (Value(settings, RawRotoPort, false).AsBool())
                    {
                        result = RenderSourceRoto(document, matteLayer, time);
                        break;
                    }
                    if (Mask(document, Text(matteLayer, "id"), time) is { } roto)
                    {
                        result = Buffer(roto, time, "roto:" + Text(matteLayer, "id"), document);
                        result.channel_layout = "mask_coverage";
                    }
                    break;
                case "Clean Plate":
                case "Patch Repair":
                    result = EvaluateRepair(document, kind, settings, time, InputAt,
                        repairMissing ? RepairOutput.MissingCoverage : repairPlate ? RepairOutput.Plate : RepairOutput.Image,
                        plan.InputWire(id, "reference_depth") != null);
                    break;
                case "Blur":
                    if (Input("image") is { image: { } blurImage } blur)
                    {
                        int radius = Math.Clamp(InputValue("radius", Value(settings, "radius", 2)).AsInt32(), 0, 32);
                        var coverage = Input("mask");
                        if (last_error.Length > 0) break;
                        if (coverage?.image is { } region)
                        {
                            using var original = StraightLinearCopy(blur, blurImage);
                            using var mask = coverage.alpha_association == "premultiplied"
                                ? CoverageImage(ReadTemporalCoverage(region, true), region.GetSize()) : null;
                            result = ProcessStraightColor(blur, _pixels.BlurMasked(original ?? blurImage, mask ?? region, radius, out _),
                                "blur:" + blur.source_identity + ":" + coverage.source_identity);
                        }
                        else result = _blur(blur, radius);
                    }
                    break;
                case "Glow": if (Input("image") is { } bright) result = Glow(bright, settings); break;
                case "Grain": if (Input("image") is { } clean) result = Grain(clean, settings, time, Number(document, "frame_rate")); break;
                case "Vignette": if (Input("image") is { } exposure) result = Vignette(exposure, settings); break;
                case "Chromatic Aberration": if (Input("image") is { } unfringed) result = ColorFringing(unfringed, settings); break;
                case "Light Wrap":
                    if (Input("foreground") is { } wrapSubject && Input("background") is { } wrapPlate)
                    {
                        var edgeMaskBuffer = Input("edge_mask");
                        var edgeMask = edgeMaskBuffer?.image;
                        if (last_error.Length == 0)
                            result = LightWrap(wrapSubject, wrapPlate, settings, edgeMask, PreviewRasterScale(document),
                                edgeMaskBuffer?.alpha_association == "premultiplied");
                    }
                    break;
                case "Motion Blur":
                    // Value inputs override only this sampled settings copy,
                    // never the saved node or its parameter tracks.
                    if (!ResolveMotionControls(document, settings, Input, port => plan.Input(id, port) != null))
                        break;
                    int blurMode = Value(settings, "blur_mode", 0).AsInt32();
                    bool hasMotion = plan.Input(id, "motion") != null;
                    if (Value(settings, "preserve_source_motion", false).AsBool())
                    {
                        var original = Input("image");
                        if (original == null) break;
                        if (original.FootagePath.Length > 0)
                        {
                            result = original;
                            break;
                        }
                    }
                    if (blurMode == 1)
                    {
                        if (Input("image") is { } directional) result = DirectionalMotionBlur(document, directional, settings);
                    }
                    else if (blurMode == 3 || blurMode == 0 && hasMotion)
                    {
                        if (Input("image") is { } motionSubject && Input("motion") is { } velocity)
                            result = VectorMotionBlur(document, motionSubject, velocity, settings);
                    }
                    else result = MotionBlur(document, graph, time, settings, at =>
                    {
                        // Even an exact-center calibrated subframe uses the
                        // continuous camera clock and its held observation.
                        // Never share a presentation-frame memo with it.
                        if (groupInput != null || at == time &&
                            !Value(settings, CompositeCgiShot.SourceShutter, false).AsBool())
                            return InputAt("image", at);
                        if (plan.InputWire(id, "image") is not { } wire) return null;
                        return EvaluateOwnedGraphBranch(document, graph, plan, wire.Node, at, force, wire.Output, visiting);
                    }, groupInput == null);
                    break;
                case "Temporal Denoise":
                    var denoiseMaskBuffer = Input("mask");
                    var denoiseMask = denoiseMaskBuffer?.image;
                    if (denoiseMask != null || plan.Input(id, "mask") == null)
                        result = Denoise(document, graph, time, settings, at => InputAt("image", at), denoiseMask,
                            denoiseMaskBuffer?.alpha_association == "premultiplied");
                    break;
                case "Frame Blend":
                case "Temporal Smooth":
                case "Echo Trails":
                case "Frame Difference":
                    result = TemporalEffect(document, graph, time, kind, settings, at => InputAt("image", at));
                    break;
                case "Deflicker":
                    var deflickerMask = Input("mask");
                    var referenceMask = Input("reference_mask");
                    var protectMask = Input("protect");
                    result = Deflicker(document, graph, time, settings, at => InputAt("image", at),
                        deflickerMask?.image, referenceMask?.image, protectMask?.image,
                        deflickerMask?.alpha_association == "premultiplied",
                        referenceMask?.alpha_association == "premultiplied",
                        protectMask?.alpha_association == "premultiplied");
                    break;
                case "Deblock":
                    if (Input("image") is { } blocky) result = Deblock(blocky, settings);
                    break;
                case "Spatial Denoise":
                    var spatialMaskBuffer = Input("mask");
                    var spatialMask = spatialMaskBuffer?.image;
                    if ((spatialMask != null || plan.Input(id, "mask") == null) && Input("image") is { } noisy)
                        result = SpatialDenoise(noisy, settings, spatialMask, DraftTemporal(document),
                            spatialMaskBuffer?.alpha_association == "premultiplied");
                    break;
                case "Frame Repair":
                    result = RepairFrame(document, graph, time, settings, at => InputAt("image", at), () => Input("replacement"), repairUncertainty);
                    break;
                case "Sharpen":
                    if (Input("image") is { } soft) result = Sharpen(soft, settings, DraftTemporal(document));
                    break;
                case "Stuck Pixels":
                    result = RepairSensorPixels(document, graph, time, settings, at => InputAt("image", at));
                    break;
                case "Lens Correction":
                    if (Input("image") is { } lensFrame)
                    {
                        var lensPlate = Input("plate");
                        if (last_error.Length > 0) break;
                        if (auxiliaryWarp)
                        {
                            if (Input("depth") is { } lensDepth)
                                result = CorrectLens(document, lensDepth, settings, lensPlate ?? lensFrame, false, depthOutput: true);
                            else if (last_error.Length == 0) return Fail("Connect a depth pass to Lens Correction's Depth input.");
                        }
                        else if (!warpedMask) result = CorrectLens(document, lensFrame, settings, lensPlate, false);
                        else if (Input("mask") is { } lensMask) result = CorrectLens(document, lensMask, settings, lensPlate ?? lensFrame, true);
                        else if (last_error.Length == 0) return Fail("Connect a mask to Lens Correction's Mask input.");
                    }
                    break;
                case "Rolling Shutter":
                    if (Input("image") is { } rollingFrame)
                    {
                        if (!warpedMask) result = CorrectReadout(document, rollingFrame, settings, time);
                        else if (Input("mask") is { } rollingMask) result = CorrectReadout(document, rollingMask, settings, time, rollingFrame);
                        else if (last_error.Length == 0) return Fail("Connect a mask to Rolling Shutter's Mask input.");
                    }
                    break;
                case "Chroma Key":
                    if (Input("image") is { image: { } keyImage } chroma)
                    {
                        var excluded = Input("exclude");
                        var protectedArea = Input("core");
                        if (last_error.Length == 0)
                        {
                            var view = diagnostic ? _keyDiagnosticView : CompositePixelFilters.KeyView.Color;
                            using var keyLinear = StraightLinearCopy(chroma, keyImage);
                            using var excludedMask = excluded?.image is { } holes && excluded.alpha_association == "premultiplied"
                                ? CoverageImage(ReadTemporalCoverage(holes, true), holes.GetSize()) : null;
                            using var protectedMask = protectedArea?.image is { } core && protectedArea.alpha_association == "premultiplied"
                                ? CoverageImage(ReadTemporalCoverage(core, true), core.GetSize()) : null;
                            result = ProcessStraightColor(chroma, _pixels.ChromaKey(keyLinear ?? keyImage, settings, excludedMask ?? excluded?.image, protectedMask ?? protectedArea?.image,
                                view, PreviewRasterScale(document)),
                                "chroma:" + chroma.source_identity);
                            if (diagnostic) result.channel_layout = "mask_coverage";
                        }
                    }
                    break;
                case "Luma Key": if (Input("image") is { } luma) result = _luma_key(luma, settings); break;
                case CompositeDepthNodes.Merge: case CompositeDepthNodes.Remap:
                case CompositeDepthNodes.Fog: case CompositeDepthNodes.Visualize: case CompositeDepthNodes.Edge:
                    result = EvaluateDepthNode(kind, settings, Input("depth"), Input); break;
                case "Depth Map": result = DepthMap(document, settings, time); break;
                case "Depth Range Matte":
                    if (Input("depth") is { } rangeDepth) result = DepthRangeMatte(rangeDepth, settings);
                    break;
                case "Reference Plane Depth": result = PlaneDepth(document, settings, time); break;
                case "Scene Depth": result = SceneDepth(document, settings, time); break;
                case "Occlusion Proxy Depth": result = SceneDepth(document, settings, time, proxiesOnly: true); break;
                case CompositeSurfaceNodes.Shadow: case CompositeSurfaceNodes.Reflection: case CompositeSurfaceNodes.Spill:
                case CompositeSurfaceNodes.Volumetric:
                    result = EvaluateSurface(kind, settings, Input, port => plan.Input(id, port) != null);
                    break;
                case "Scene Shadows":
                    var shadowOcclusion = Input("occluder_depth");
                    if (last_error.Length == 0) result = SceneShadows(document, settings, time, shadowOcclusion);
                    break;
                case "Scene Reflections":
                    var reflectionMask = Input("mask");
                    var reflectionOcclusion = last_error.Length == 0 ? Input("occluder_depth") : null;
                    if (last_error.Length == 0) result = SceneReflections(document, settings, time, reflectionMask?.image, reflectionOcclusion);
                    break;
                case "Scene Normals": result = SceneNormals(document, settings, time); break;
                case "Scene Specular": result = SceneSpecular(document, settings, time); break;
                case "Scene Emission": result = SceneEmission(document, settings, time); break;
                case "Scene Volumetrics": result = SceneVolumetrics(document, settings, time); break;
                case "Scene Object IDs": result = SceneIdentities(document, settings, time, false); break;
                case "Scene Material IDs": result = SceneIdentities(document, settings, time, true); break;
                case "Object Matte":
                    if (Input("ids") is { } identities) result = ObjectMatte(identities, settings);
                    break;
                case "Scene Motion": result = SceneMotion(document, settings, time); break;
                case "Normal Matte":
                    if (Input("normals") is { } normals) result = NormalMatte(normals, settings);
                    break;
                case "Depth Compare":
                    if (Input("image") is { } subject && Input("depth") is { } plate)
                    {
                        var foregroundDepth = Input("foreground_depth");
                        var occlusionMask = Input("occlusion_mask");
                        var depthConfidence = Input("confidence_mask");
                        var depthBypass = Input("depth_bypass_mask");
                        if (last_error.Length == 0)
                            result = DepthCompare(document, subject, plate, foregroundDepth, occlusionMask, depthConfidence, depthBypass, settings, depthVisibility);
                    }
                    break;
                case "Depth of Field":
                    if (Input("image") is { } lensSubject && Input("depth") is { } viewDepth)
                        result = Defocus(lensSubject, viewDepth, settings, PreviewRasterScale(document), DraftTemporal(document));
                    break;
                case FrameDelayNode:
                    result = FrameDelay(document, settings, time, mapped => InputAt(retimedMask ? "mask" : "image", mapped), retimedMask); break;
                case RetimeNode:
                    result = Retime(document, settings, time, mapped => InputAt(retimedMask ? "mask" : "image", mapped), retimedMask); break;
                case "Output":
                case CompositeLinkedGroup.Output:
                    result = Input("image"); break;
            }
            if (result == null && last_error.Length == 0) last_error = $"Node '{kind}' is missing a required input or source.";
            if (result != null)
            {
                memo[memoKey] = result;
                if (dependency is { Reuse: true } && last_error.Length == 0) Store(outputKey, result, document);
            }
            return result;
        }
        finally
        {
            if (measuredAt != 0) measurement!.RecordNode(measuredGraph, id, measuredKind, measuredAt);
            visiting.Remove(id);
        }
    }

    private CompositeBuffer RenderLayer(Resource document, Resource original, CompositeBuffer backdrop, double time, HashSet<string> seen)
    {
        if (last_error.Length > 0) return backdrop;
        string id = Text(original, "id"); double end = Number(original, "end_time");
        if (!original.Get("visible").AsBool() || seen.Contains(id) || time < Number(original, "start_time") || end >= 0 && time >= end) return backdrop;
        int kind = original.Get("kind").AsInt32(); string solo = Text(document, "solo_layer_id");
        if (solo.Length > 0 && !SoloContains(document, id, solo) && !(kind == 9 && SoloContains(document, solo, id))) return backdrop;
        if (kind == (int)CompositeLayer.Kind.Mask && solo != id)
        {
            using var maskSettings = Options(original);
            if (Value(maskSettings, CompositeSubjectMatte.CanvasMatte, false).AsBool()) return backdrop;
            foreach (var entry in document.Get("layers").AsGodotArray())
                if (entry.As<Resource>() is { } target && Text(target, "mask_id") == id)
                    return backdrop;
            foreach (var graph in document.Get("graphs").AsGodotArray())
                if (graph.As<Resource>() is { } resource)
                    foreach (var node in resource.Get("nodes").AsGodotArray())
                        if (node.As<Resource>() is { } matte && Text(matte, "kind") == "Roto Matte" &&
                            Value(Options(matte), "layer_id", "").AsString() == id)
                            return backdrop;
        }
        seen.Add(id);
        using var layer = _animated_layer(document, original, time);
        if (kind == 8)
        {
            using var settings = Options(layer);
            using var adjusted = _grade(backdrop, settings);
            using var pixels = adjusted.image!;
            using var matte = Mask(document, Text(layer, "mask_id"), time);
            using var backdropOriginal = StraightLinearCopy(backdrop, backdrop.image!);
            return ProcessStraightColor(backdrop, _pixels.mix_adjustment(backdropOriginal ?? backdrop.image!, pixels, (float)Number(layer, "opacity"), matte),
                "adjustment:" + backdrop.source_identity);
        }
        CompositeBuffer? source;
        if (kind == 9)
        {
            using var groupSettings = Options(layer);
            bool passThrough = Value(groupSettings, "pass_through", false).AsBool();
            float opacity = (float)Number(layer, "opacity");
            if (passThrough && opacity <= 0) return backdrop;
            source = passThrough ? RenderGroupChildren(document, id, backdrop, time, seen) : LayerSource(document, layer, time);
            if (source == null) return backdrop;
            if (passThrough)
            {
                string mask = Text(layer, "mask_id");
                if (source == backdrop || opacity >= 1 && mask.Length == 0) return source;
                try
                {
                    using var matte = Mask(document, mask, time);
                    using var groupOriginal = StraightLinearCopy(backdrop, backdrop.image!);
                    using var adjusted = StraightLinearCopy(source, source.image!);
                    var result = ProcessStraightColor(backdrop, _pixels.mix_adjustment(groupOriginal ?? backdrop.image!, adjusted ?? source.image!, opacity, matte),
                        "group:" + id + ":" + source.source_identity);
                    result.FootagePath = "";
                    result.FootageTime = double.NaN;
                    return result;
                }
                finally { ReleaseBuffer(source); }
            }
        }
        else source = LayerSource(document, layer, time);
        if (source == null) return backdrop;
        if (source.image == null)
        {
            ReleaseBuffer(source);
            Fail("A layer processing graph must output an image.");
            return backdrop;
        }
        CompositeBuffer? transformed = null;
        try
        {
            transformed = Transform(document, source, layer, time);
            using var layerMask = Mask(document, Text(layer, "mask_id"), time);
            return Blend(backdrop, transformed, layer.Get("blend_mode").AsInt32(), Number(layer, "opacity"), layerMask);
        }
        finally
        {
            if (transformed != null && transformed != source && transformed != backdrop) ReleaseBuffer(transformed);
            if (source != backdrop) ReleaseBuffer(source);
        }
    }

    public Resource _animated_layer(Resource document, Resource source, double time)
    {
        var result = (Resource)source.Duplicate(false);
        _documents.ApplyLayerAnimation(document, result, time);
        return result;
    }
    private bool SoloContains(Resource document, string id, string solo)
    {
        var visited = new HashSet<string>(); var current = _documents.layer_resource(document, id);
        while (current != null && visited.Add(Text(current, "id")))
        { if (Text(current, "id") == solo) return true; current = _documents.layer_resource(document, Text(current, "parent_id")); }
        return false;
    }

    private CompositeBuffer RenderGroupChildren(Resource document, string id, CompositeBuffer backdrop, double time,
        HashSet<string>? ancestors = null)
    {
        var result = backdrop;
        var entry = (document.GetInstanceId(), id);
        if (_groupStack.Count >= 64)
        {
            Fail("Group evaluation exceeds 64 nested groups.");
            return result;
        }
        if (!_groupStack.Add(entry))
        {
            Fail("A group and its processing graph depend on each other.");
            return result;
        }
        try
        {
            var childrenSeen = ancestors == null ? new HashSet<string> { id } : new HashSet<string>(ancestors);
            using var layers = document.Get("layers").AsGodotArray();
            foreach (var value in layers)
            {
                if (value.As<Resource>() is not { } child || Text(child, "parent_id") != id) continue;
                var previous = result;
                result = RenderLayer(document, child, previous, time, childrenSeen);
                if (previous != result && previous != backdrop) ReleaseBuffer(previous);
                if (last_error.Length > 0) break;
            }
            return result;
        }
        finally { _groupStack.Remove(entry); }
    }

    private CompositeBuffer? LayerSource(Resource document, Resource layer, double time, CompositeSceneRenderHost.CalibratedCamera? calibrated = null)
    {
        string path = Text(layer, "source_path"), name = Text(layer, "name"), graphId = Text(layer, "processing_graph_id");
        int kind = layer.Get("kind").AsInt32();
        using var settings = Options(layer);
        if (kind == (int)CompositeLayer.Kind.Mask && Value(settings, CompositePaintedMatte.Enabled, false).AsBool())
            return CompositePaintedMatte.SourceBound(settings)
                ? RenderFramedPaintedMatte(document, layer, settings, time)
                : RenderPaintedMatte(document, layer, settings, time);
        string linkedMatte = kind == (int)CompositeLayer.Kind.Mask
            ? Value(settings, CompositingWorkspace.LinkedMatte, "").AsString() : "";
        if (linkedMatte.Length > 0) return RenderLinkedMatte(document, layer, linkedMatte, time);
        if (graphId.Length > 0)
        {
            foreach (Variant value in document.Get("graphs").AsGodotArray())
            { var graph = value.As<Resource>(); if (graph != null && Text(graph, "id") == graphId) return evaluate_graph(document, graph, time); }
            return Fail(name + " references a missing processing graph.");
        }
        if (kind == (int)CompositeLayer.Kind.Group)
        {
            var empty = Transparent(document, time);
            var result = RenderGroupChildren(document, Text(layer, "id"), empty, time);
            if (result != empty) ReleaseBuffer(empty);
            return result;
        }
        if (kind == (int)CompositeLayer.Kind.Mask && settings.ContainsKey(CompositeRoto.Property))
        {
            string timingLayer = Value(settings, CompositeRotoTiming.Property, "").AsString();
            if (!CompositeRotoTiming.TryResolve(document, timingLayer, out var timing))
                return Fail($"Roto mask “{name}” references missing or invalid footage timing.");
            if (timingLayer.Length > 0 && !timing.Contains(time)) return Transparent(document, time);
            using var shapes = settings[CompositeRoto.Property].AsGodotArray();
            if (timingLayer.Length > 0 && Value(settings, RotoFramingProperty, false).AsBool())
                return RenderFramedRoto(document, layer, shapes, timingLayer, time, timing.SourceTime(time));
            return Buffer(CompositeRoto.Render(Canvas(document), shapes, timing.SourceTime(time)), time, "roto:" + Text(layer, "id"), document);
        }
        if (kind == (int)CompositeLayer.Kind.Mask && Value(settings, CompositeSubjectMatte.CanvasMatte, false).AsBool())
        {
            using var matte = layer.Get("source_image").As<Texture2D>()?.GetImage();
            if (matte == null || matte.IsEmpty()) return Fail("The subject mask's image is missing.");
            var extent = Canvas(document);
            if (matte.GetSize() != extent) matte.Resize(extent.X, extent.Y, Image.Interpolation.Bilinear);
            return Buffer(_pixels.normalize(matte, false, false), time, "subject mask:" + Text(layer, "id"), document);
        }
        if (kind == 1) return Solid(document, layer.Get("color").AsColor(), time);
        if (kind == (int)CompositeLayer.Kind.Gradient)
            return RenderPattern(document, CompositePatternNodes.Gradient, settings, time);
        if (kind == 6)
        {
            var shape = _pixels.shape(Value(settings, "size", new Vector2I(256, 256)).AsVector2I(), Value(settings, "shape", "rectangle").AsString(), layer.Get("color").AsColor(), Value(settings, "points", System.Array.Empty<Vector2>()).AsVector2Array());
            return Buffer(_pixels.normalize(shape, true, false), time, "shape:" + Text(layer, "id"), document);
        }
        if (kind == 5) return TextSource(document, layer, time);
        if (kind == 2)
        {
            if (path.Length == 0) return Fail("Choose footage for layer “" + name + "”.");
            if (!Godot.FileAccess.FileExists(path))
                return Fail("Missing footage “" + path.GetFile() + "” on layer “" + name + "”.");
            double sourceTime = source_time_for_layer(layer, time);
            using var media = ActorVideo.info(path);
            var geometry = CompositeFootageGeometry.Read(media);
            var inputColor = CompositeInputColor.Read(Value(settings, CompositeInputColor.Property, 0));
            if (FootageReader is { } reader)
            {
                var fields = ReadFieldMode(settings);
                var decoded = reader.Frame(path, sourceTime, fields: fields, inputColor: inputColor);
                if (decoded.Image == null) return Fail(CompositeSceneRenderHost.Pending(decoded.Error)
                    ? decoded.Error : decoded.Error + " Layer “" + name + "”, footage “" + path.GetFile() + "”.");
                var footage = Buffer(_pixels.normalize(decoded.Image, decoded.Image.GetFormat() != Image.Format.Rgbah, false),
                    time, path + "@" + decoded.Time + ":" + fields + ":" + inputColor);
                if (inputColor == CompositeInputColor.Profile.RawData) footage.color_space = "data";
                footage.FootagePath = ProjectSettings.GlobalizePath(path);
                footage.FootageTime = decoded.Time;
                footage.pixel_aspect_ratio = geometry.PixelAspect;
                footage.coordinate_domain = "source";
                footage.InputInterpretation = decoded.Color.Describe();
                return footage;
            }
            var texture = GD.Load<CSharpScript>("res://scripts/actors/core/ActorVideo.cs").Call("frame", path, sourceTime, true).As<Texture2D>();
            if (texture == null) return Fail("Waiting for the requested video frame: " + path);
            using var frame = texture.GetImage();
            if (frame == null || frame.IsEmpty()) return Fail("The requested video frame could not be read.");
            var profile = inputColor == CompositeInputColor.Profile.Auto ? CompositeInputColor.Profile.Srgb : inputColor;
            var fallback = InterpretedSource(frame, profile, false, time, path + "@" + sourceTime + ":" + profile);
            fallback.FootagePath = ProjectSettings.GlobalizePath(path);
            fallback.FootageTime = sourceTime;
            fallback.pixel_aspect_ratio = geometry.PixelAspect;
            fallback.coordinate_domain = "source";
            return fallback;
        }
        if (kind is 3 or 4 && Value(settings, "live_scene", false).AsBool())
        {
            if (path.Length == 0 || SceneRenderer == null) return Fail("Choose a saved Kiwi scene for this layer.");
            var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document), quality: SceneQuality(document), calibrated: calibrated);
            if (frame.Frame == null) return Fail(CompositeSceneRenderHost.Pending(frame.Error)
                ? frame.Error : frame.Error + " Layer “" + name + "”, scene “" + path.GetFile() + "”.");
            var capture = Buffer(_pixels.normalize(frame.Frame, true, false), time, path, document);
            if (calibrated is { } shot && shot.Lens.HasDistortion) capture.LensMapping = (shot.Lens, false);
            capture.InputInterpretation = "Input · Kiwi scene beauty, display sRGB → linear-light working values";
            if (frame.Overlay is { } notice) capture.InputInterpretation += "\n" + notice.Summary;
            return capture;
        }
        var sourceTexture = layer.Get("source_image").As<Texture2D>();
        if (kind == 0 || kind is 3 or 4 or 7 && (sourceTexture != null || path.Length > 0))
        {
            using var image = sourceTexture?.GetImage() ??
                (path.Length > 0 ? Image.LoadFromFile(ProjectSettings.GlobalizePath(path)) : null);
            if (image == null || image.IsEmpty()) return Fail(kind == 0 ? "Image source is missing or unreadable: " + path : name + " render or mask source is missing.");
            string identity = path.Length > 0 ? path : sourceTexture?.ResourcePath ?? "";
            bool linear = Value(settings, "scene_linear", false).AsBool();
            bool premultiplied = Value(settings, "premultiplied", false).AsBool();
            if (kind == (int)CompositeLayer.Kind.Mask)
                return Buffer(_pixels.normalize(image, !linear, premultiplied), time, identity);
            var profile = CompositeInputColor.Still(CompositeInputColor.Read(Value(settings, CompositeInputColor.Property, 0)),
                identity, linear);
            return InterpretedSource(image, profile, premultiplied, time, identity);
        }
        if (kind is 3 or 4) return Fail(name + " needs a linked Kiwi scene or a baked image source.");
        if (kind == (int)CompositeLayer.Kind.Mask) return Transparent(document, time);
        if (kind == 10)
        {
            if (path.Length == 0 || !ResourceLoader.Exists(path)) return Fail(name + " references a missing composition resource.");
            var linked = LoadLinked(path);
            if (linked == null || !IsDocument(linked)) return Fail(name + " could not load its linked composition.");
            double linkedTime = source_time_for_layer(layer, time);
            if (linkedTime >= Number(linked, "duration")) return Transparent(document, time);
            using var instance = settings.TryGetValue(CompositeInstanceParameters.ValuesKey, out var overrides) &&
                overrides.VariantType == Variant.Type.Dictionary ? overrides.AsGodotDictionary() : null;
            using var evaluated = linked is CompositingDocument native && instance != null
                ? CompositeInstanceParameters.Apply(native, instance) : null;
            var quality = SceneQuality(document);
            if (quality == SceneQuality(evaluated ?? linked)) return evaluate(evaluated ?? linked, linkedTime);
            using var qualityCopy = evaluated == null ? linked.Duplicate(false) : null;
            var configured = evaluated ?? qualityCopy!;
            CompositeWorkspacePreview.SetQuality(configured, quality);
            return evaluate(configured, linkedTime);
        }
        return Fail(name + " does not produce an image in the current preview backend.");
    }

    public double source_time_for_layer(Resource layer, double time) => Number(layer, "source_time_offset") + Math.Max(0, time - Number(layer, "start_time")) * Number(layer, "playback_speed");

    private static CompositeFootageDecoder.Fields ReadFieldMode(Settings settings) =>
        (CompositeFootageDecoder.Fields)Math.Clamp(Value(settings, "deinterlace_fields", 0).AsInt32(), 0, 3);

    private static CompositeFootageDecoder.Fields LayerFieldMode(Resource layer)
    {
        using var settings = Options(layer);
        return ReadFieldMode(settings);
    }
    private CompositeBuffer? SceneShadows(Resource document, Settings settings, double time, CompositeBuffer? occluder)
    {
        var layer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Shadows needs a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        if (!ResolveCgiCamera(document, settings, time, out var calibrated)) return null;
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(document),
            CompositeSceneRenderHost.Pass.Shadow, quality: SceneQuality(document), calibrated: calibrated, receiverDepth: occluder != null);
        if (frame.Frame == null) return Fail(frame.Error);
        var result = Buffer(_pixels.normalize(frame.Frame, true, false), time, "scene_shadow:" + path, document);
        if (calibrated is { } shot && shot.Lens.HasDistortion) result.LensMapping = (shot.Lens, false);
        if (frame.Overlay is { } warning) result.InputInterpretation = warning.Summary;
        return OccludeCatcher(document, settings, result, frame, occluder);
    }
    private CompositeBuffer? ImageSource(string path, double time, Settings settings)
    {
        if (path.Length == 0) return Fail("Image Source node needs a file path.");
        using var image = Image.LoadFromFile(ProjectSettings.GlobalizePath(path));
        if (image == null || image.IsEmpty()) return Fail("Image Source node cannot read: " + path);
        var profile = CompositeInputColor.Still(CompositeInputColor.Read(Value(settings, CompositeInputColor.Property, 0)),
            path, Value(settings, "linear_input", false).AsBool());
        return InterpretedSource(image, profile, Value(settings, "premultiplied", false).AsBool(), time, path);
    }
    private static CompositeBuffer Buffer(Image image, double time, string identity = "", Resource? document = null) => new()
    { image = image, frame_time = time, source_identity = identity, pixel_aspect_ratio = document == null ? 1 : (float)Number(document, "pixel_aspect_ratio") };
    private CompositeBuffer Solid(Resource document, Color color, double time)
    {
        Vector2I size = Canvas(document); var image = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgbaf); image.Fill(color.SrgbToLinear());
        return Buffer(image, time, "", document);
    }
    private CompositeBuffer Transparent(Resource document, double time) { var result = Solid(document, Colors.Transparent, time); result.source_identity = "transparent"; return result; }
    private CompositeBuffer Transform(Resource document, CompositeBuffer source, Resource layer, double time)
    {
        if (source.source_identity == "roto_aligned:" + Text(layer, "id")) return source;
        var projection = TrackingProjection(document, layer, time, out bool hidden);
        if (hidden)
        {
            var unavailable = Transparent(document, time);
            unavailable.InputInterpretation = $"Tracked layer “{Text(layer, "name")}” is hidden because its source observation or active footage plate is unavailable.";
            return unavailable;
        }
        float mirrorBorder = 0;
        List<CompositePixelFilters.BorderFrame>? borderFrames = null;
        var canvas = Canvas(document);
        if (projection != null && layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video)
        {
            using var settings = Options(layer);
            if (Value(settings, "tracking_mode", 0).AsInt32() == 2)
            {
                if (Value(settings, "stabilize_neighbor_fill", false).AsBool())
                    borderFrames = StabilizationBorders(source, layer, settings, projection, canvas);
                if (Value(settings, "stabilize_mirror_edges", false).AsBool())
                {
                    float amount = Value(settings, "stabilize_mirror_limit", .1).AsSingle();
                    mirrorBorder = float.IsFinite(amount) ? Math.Clamp(amount, 0, .5f) : 0;
                }
            }
        }
        var scale = layer.Get("scale").AsVector2();
        if (source.coordinate_domain == "source" && source.FootagePath.Length > 0)
            scale.X *= VideoPixelAspectScale(document, source.pixel_aspect_ratio);
        using var linear = StraightLinearCopy(source, source.image!);
        return Buffer(_pixels.Transform(linear ?? source.image!, canvas, layer.Get("position").AsVector2(),
            (float)Number(layer, "rotation"), scale, layer.Get("anchor").AsVector2(),
            false, projection, mirrorBorder: mirrorBorder, borderFrames: borderFrames),
            time, "transparent", document);
    }
    private Image? Mask(Resource document, string id, double time)
    {
        if (id.Length == 0) return null;
        var key = (Text(document, "document_id"), id);
        if (!_maskStack.Add(key)) { last_error = "A mask graph refers to its own result."; return null; }
        try { return RenderMask(document, id, time); }
        finally { _maskStack.Remove(key); }
    }

    private Image? RenderMask(Resource document, string id, double time)
    {
        var layer = _documents.layer_resource(document, id);
        if (layer == null) { last_error = "A layer references a missing mask."; return null; }
        double end = Number(layer, "end_time");
        if (time < Number(layer, "start_time") || (end >= 0 && time >= end))
            return Transparent(document, time).image;
        using var sampled = _animated_layer(document, layer, time);
        var source = LayerSource(document, sampled, time);
        if (source == null) return null;
        CompositeBuffer? transformed = null;
        try
        {
            transformed = Transform(document, source, sampled, time);
            float opacity = (float)Number(sampled, "opacity");
            if (transformed.alpha_association == "premultiplied")
            {
                using var coverage = CoverageImage(ReadTemporalCoverage(transformed.image!, true), transformed.image!.GetSize());
                return Math.Abs(opacity - 1) > .00001 ? _pixels.opacity(coverage, opacity) : (Image)coverage.Duplicate();
            }
            if (Math.Abs(opacity - 1) > .00001) return _pixels.opacity(transformed.image!, opacity);
            var mask = transformed.image;
            transformed.image = null;
            return mask;
        }
        finally
        {
            if (transformed != null && transformed != source) ReleaseBuffer(transformed);
            ReleaseBuffer(source);
        }
    }
    private CompositeBuffer Blend(CompositeBuffer backdrop, CompositeBuffer source, int mode, double opacity, Image? mask)
    {
        using var linearBack = StraightLinearCopy(backdrop, backdrop.image!);
        using var linearSource = StraightLinearCopy(source, source.image!);
        var result = ProcessStraightColor(backdrop, _pixels.blend(linearBack ?? backdrop.image!, linearSource ?? source.image!,
            mode, (float)opacity, mask, false), "merge:" + backdrop.source_identity + ":" + source.source_identity);
        result.frame_time = source.frame_time;
        result.FootagePath = "";
        result.FootageTime = double.NaN;
        result.InputInterpretation = "";
        result.LensMapping = backdrop.LensMapping == source.LensMapping ? backdrop.LensMapping : null;
        return result;
    }
    private static CompositeBuffer Process(CompositeBuffer source, Image image, string? identity = null)
    { var result = source.WithImage(image); if (identity != null) result.source_identity = identity; return result; }
    private static CompositeBuffer ProcessStraightColor(CompositeBuffer source, Image image, string identity)
    {
        var result = Process(source, image, identity);
        result.alpha_association = "straight";
        if (source.color_space == "srgb") result.color_space = "linear_srgb";
        return result;
    }
    public CompositeBuffer _grade(CompositeBuffer source, Settings settings)
    {
        using var linear = StraightLinearCopy(source, source.image!);
        return ProcessStraightColor(source, _pixels.grade(linear ?? source.image!, settings), "grade:" + source.source_identity);
    }
    public CompositeBuffer _chroma_key(CompositeBuffer source, Settings settings)
    {
        using var linear = StraightLinearCopy(source, source.image!);
        return ProcessStraightColor(source, _pixels.chroma_key(linear ?? source.image!, settings), "chroma:" + source.source_identity);
    }
    public CompositeBuffer _luma_key(CompositeBuffer source, Settings settings)
    {
        using var linear = StraightLinearCopy(source, source.image!);
        return ProcessStraightColor(source, _pixels.luma_key(linear ?? source.image!, settings), "luma_key:" + source.source_identity);
    }
    public CompositeBuffer _blur(CompositeBuffer source, int radius)
    {
        using var linear = StraightLinearCopy(source, source.image!);
        return ProcessStraightColor(source, _pixels.blur(linear ?? source.image!, radius), "blur:" + source.source_identity);
    }
    public float _curve_sample(Array points, float value) => _pixels.curve_sample(points, value);
    public float _mask_coverage(Color color) => Math.Clamp(color.A * (color.R * .2126f + color.G * .7152f + color.B * .0722f), 0, 1);

    private CompositeBuffer? TextSource(Resource document, Resource layer, double time)
    {
        using var settings = Options(layer);
        Vector2I size = Value(settings, "size", new Vector2I(640, 180)).AsVector2I();
        size.X = Math.Clamp(size.X, 1, 4096); size.Y = Math.Clamp(size.Y, 1, 2048);
        string text = Value(settings, "text", "Text").AsString(), path = Value(settings, "font_path", "").AsString(), id = Text(layer, "id");
        int fontSize = Math.Clamp(Value(settings, "font_size", 72).AsInt32(), 1, 512); Color color = layer.Get("color").AsColor();
        var stamp = TrackingFileStamp(path);
        long key = Key(id, text, fontSize, path, color, size, (long)stamp.Modified, stamp.Length);
        if (_textCache.TryGetValue(key, out var cached)) return Buffer((Image)cached.Duplicate(), time, "text:" + id + ":" + text, document);
        Image? image;
        if (DisplayServer.GetName() == "headless") image = CompositeBitmapFont.Render(size, text, fontSize, color);
        else
        {
            Font? font = ThemeDB.FallbackFont;
            if (path.Length > 0 && ResourceLoader.Exists(path) && ResourceLoader.Load(path) is Font loadedFont) font = loadedFont;
            if (font == null) return Fail(Text(layer, "name") + " cannot find a usable font.");
            if (Engine.GetMainLoop() is not SceneTree tree) return Fail("Text rendering needs an active scene tree.");
            var viewport = new SubViewport { Size = size, TransparentBg = true, GuiDisableInput = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Once };
            tree.Root.AddChild(viewport);
            try
            {
                var canvas = new Control { Size = size }; viewport.AddChild(canvas);
                using var line = new TextLine(); line.AddString(text, font, fontSize);
                line.Draw(canvas.GetCanvasItem(), new Vector2(2, 2), color);
                RenderingServer.ForceDraw(true, 0); image = viewport.GetTexture().GetImage();
            }
            finally { viewport.Free(); }
        }
        using var source = image;
        if (source == null || source.IsEmpty()) return Fail(Text(layer, "name") + " text could not be rasterized.");
        var normalized = _pixels.normalize(source, true, false);
        CacheTextRaster(key, normalized);
        return Buffer(normalized, time, "text:" + id + ":" + text, document);
    }
}
