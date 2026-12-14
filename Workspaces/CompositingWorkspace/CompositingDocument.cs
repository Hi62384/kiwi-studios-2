using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Array = Godot.Collections.Array;
using Dictionary = Godot.Collections.Dictionary;

public partial class CompositingDocument : Resource
{
    private sealed class TextureStamp { public bool Dirty = true; public long Hash; }
    private static readonly ConditionalWeakTable<Texture2D, TextureStamp> TextureStamps = new();
    internal static long TextureSignature(Texture2D texture)
    {
        var stamp = TextureStamps.GetValue(texture, value =>
        {
            var created = new TextureStamp(); value.Changed += () => created.Dirty = true; return created;
        });
        // Mutable ImageTexture.Update does not reliably emit Resource.Changed.
        if (texture is not CompressedTexture2D) stamp.Dirty = true;
        if (!stamp.Dirty) return stamp.Hash;
        using var image = texture.GetImage();
        stamp.Hash = image == null ? GD.Hash(texture.ResourcePath) : GD.Hash(new Array { image.GetSize(), (int)image.GetFormat(), image.GetData() });
        stamp.Dirty = false; return stamp.Hash;
    }
    [Export] public int version { get; set; } = 1;
    [Export] public string document_id { get; set; } = Guid.NewGuid().ToString("N");
    [Export] public string title { get; set; } = "Untitled Composition";
    [Export] public Vector2I canvas_size { get; set; } = new(1920, 1080);
    [Export] public double pixel_aspect_ratio { get; set; } = 1;
    [Export] public double frame_rate { get; set; } = 24;
    [Export] public double duration { get; set; } = 10;
    [Export(PropertyHint.Enum, "Linear sRGB")] public int working_color_space { get; set; }
    [Export] public Dictionary input_color_settings { get; set; } = new();
    [Export] public Dictionary output_color_settings { get; set; } = new() { ["transform"] = "sRGB" };
    [Export] public Godot.Collections.Array<Resource> layers { get; set; } = new();
    [Export] public Godot.Collections.Array<Resource> graphs { get; set; } = new();
    [Export] public string active_graph_id { get; set; } = "";
    [Export] public string solo_layer_id { get; set; } = "";
    [Export] public Godot.Collections.Array<string> media_references { get; set; } = new();
    [Export] public Godot.Collections.Array<Dictionary> render_references { get; set; } = new();
    [Export] public Godot.Collections.Array<Resource> masks { get; set; } = new();
    [Export] public Godot.Collections.Array<Dictionary> animation { get; set; } = new();
    [Export] public Dictionary processing_settings { get; set; } = new() { ["precision"] = "float32", ["tile_size"] = 256, ["cache"] = true };
    [Export] public Dictionary render_settings { get; set; } = new() { ["transparent"] = true, ["quality"] = "Preview" };
    [Export] public Dictionary cache_references { get; set; } = new();
    [Export] public Dictionary workspace_state { get; set; } = new();

    public Resource? layer(string id) => layer_resource(this, id);
    public string[] validate() => validate_resource(this);
    public long signature() => signature_resource(this);
    public Resource add_layer(int kind, string name = "Layer") => add_layer_resource(this, kind, name);
    public bool has_layer_track(string layer_id, string property) => TrackIndex(this, layer_id, property) >= 0;
    public bool set_layer_key(string layer_id, string property, double time, Variant value) => set_layer_key_resource(this, layer_id, property, time, value);
    public Variant sample_layer_value(string layer_id, string property, double time, Variant base_value) => sample_layer_value_resource(this, layer_id, property, time, base_value);
    private static string Text(Resource resource, string property) => resource.Get(property).AsString();
    private static Variant Value(Dictionary data, string property, Variant fallback = default) => data.TryGetValue(property, out var value) ? value : fallback;

    public Resource? layer_resource(Resource document, string id)
    {
        foreach (Variant value in document.Get("layers").AsGodotArray())
        { var item = value.As<Resource>(); if (item != null && Text(item, "id") == id) return item; }
        return null;
    }

    public Resource add_layer_resource(Resource document, int kind, string name = "Layer")
    {
        var item = new CompositeLayer { kind = kind, name = name, position = (Vector2)document.Get("canvas_size").AsVector2I() * .5f };
        var list = document.Get("layers").AsGodotArray(); list.Add(item); document.Set("layers", list); return item;
    }

    public string[] validate_resource(Resource document)
    {
        var errors = new List<string>(); var ids = new HashSet<string>(); var parents = new Dictionary<string, string>();
        if (document.Get("version").AsInt32() != 1) errors.Add("Unsupported compositing document version.");
        if (Text(document, "document_id").Length == 0 || Text(document, "title").Trim().Length == 0) errors.Add("A composition needs a document ID and title.");
        Vector2I size = document.Get("canvas_size").AsVector2I(); double aspect = document.Get("pixel_aspect_ratio").AsDouble();
        if (size.X < 1 || size.Y < 1 || size.X > 16384 || size.Y > 16384 || !double.IsFinite(aspect) || aspect <= 0) errors.Add("Canvas size and pixel aspect ratio are invalid.");
        double fps = document.Get("frame_rate").AsDouble(), length = document.Get("duration").AsDouble();
        if (!double.IsFinite(fps) || fps <= 0 || fps > 240 || !double.IsFinite(length) || length <= 0) errors.Add("Composition frame rate and duration are invalid.");
        using var layerRules = new CompositeLayer(); using var graphRules = new CompositeGraph();
        foreach (Variant value in document.Get("layers").AsGodotArray())
        {
            var item = value.As<Resource>(); if (item == null) { errors.Add("A compositing layer is missing."); continue; }
            string id = Text(item, "id"); if (!ids.Add(id)) errors.Add("Layer IDs must be unique.");
            parents[id] = Text(item, "parent_id"); errors.AddRange(layerRules.validate_resource(item));
        }
        foreach (Variant value in document.Get("layers").AsGodotArray())
        {
            var item = value.As<Resource>(); if (item == null) continue;
            string parent = Text(item, "parent_id");
            if (parent.Length > 0 && !ids.Contains(parent)) errors.Add(Text(item, "name") + " has a missing parent.");
        }
        foreach (string id in ids)
        {
            var seen = new HashSet<string>(); string current = id;
            while (current.Length > 0 && parents.TryGetValue(current, out string? parent))
            {
                if (!seen.Add(current)) { errors.Add("Layer parenting cannot contain cycles."); goto ParentsChecked; }
                current = parent;
            }
        }
        ParentsChecked:
        foreach (Variant value in document.Get("graphs").AsGodotArray())
        { var graph = value.As<Resource>(); if (graph == null) errors.Add("A compositing graph is missing."); else errors.AddRange(graphRules.validate_resource(graph)); }
        return errors.ToArray();
    }

    public long signature_resource(Resource document) => SignatureWithGraph(document, null);

    internal long SignatureWithGraph(Resource document, Resource? extraGraph, bool includeLayout = true, bool includeGraphs = true,
        bool includeTexturePixels = true)
    {
        var layerData = new Array(); var graphData = new Array();
        string[] layerFields = { "id", "name", "kind", "parent_id", "visible", "locked", "opacity", "blend_mode", "position", "rotation", "scale", "anchor", "source_path", "source_image", "color", "mask_id", "processing_graph_id", "start_time", "end_time", "source_time_offset", "playback_speed", "effects", "settings", "children" };
        foreach (Variant value in document.Get("layers").AsGodotArray())
        {
            var item = value.As<Resource>(); if (item == null) { layerData.Add(default(Variant)); continue; }
            var data = new Array();
            foreach (string field in layerFields)
            {
                Variant fieldValue = item.Get(field);
                if (field == "source_image" && fieldValue.AsGodotObject() is Texture2D texture)
                    data.Add(includeTexturePixels ? TextureSignature(texture) : (long)texture.GetInstanceId());
                else if (field == "children")
                {
                    var childIds = new Array(); foreach (Variant child in fieldValue.AsGodotArray()) childIds.Add(child.As<Resource>()?.Get("id") ?? default);
                    data.Add(childIds);
                }
                else data.Add(fieldValue);
            }
            using var tracked = item.Get("settings").AsGodotDictionary();
            if (!includeLayout || tracked.GetValueOrDefault("live_scene", false).AsBool())
                AppendFileStamp(data, Text(item, "source_path"));
            AppendFileStamp(data, tracked.GetValueOrDefault("tracking_path", "").AsString());
            if (!includeLayout) AppendFileStamp(data, tracked.GetValueOrDefault("font_path", "").AsString());
            if (tracked.GetValueOrDefault("tracking_document", default(Variant)).AsGodotObject() is MotionTrackingDocument motion)
                data.Add(motion.planar_samples);
            layerData.Add(data);
        }
        var graphWalk = new HashSet<ulong>();
        void AppendGraph(Resource graph)
        {
            ulong instance = graph.GetInstanceId();
            if (graphWalk.Count >= 24 || !graphWalk.Add(instance)) return;
            var nodeData = new Array(); var edgeData = new Array();
            foreach (Variant nodeValue in graph.Get("nodes").AsGodotArray())
            {
                var node = nodeValue.As<Resource>(); if (node == null) continue;
                using var settings = node.Get("settings").AsGodotDictionary();
                using var groupSettings = settings.TryGetValue(CompositeLinkedGroup.Embedded, out var definition) &&
                    definition.VariantType == Variant.Type.Object && definition.AsGodotObject() is CompositeGraph
                    ? settings.Duplicate(false) : null;
                if (groupSettings != null && definition.AsGodotObject() is CompositeGraph embedded)
                {
                    groupSettings.Remove(CompositeLinkedGroup.Embedded);
                    groupSettings["embedded_group_id"] = embedded.id;
                    AppendGraph(embedded);
                }
                var nodeFields = new Array { node.Get("id"), node.Get("kind"), groupSettings ?? settings };
                // Embedded metric depth can be edited in place without
                // changing either the texture resource identity or node settings.
                if (Text(node, "kind") == "Depth Map" &&
                    settings.GetValueOrDefault("texture", default(Variant)).AsGodotObject() is Texture2D depthTexture)
                    nodeFields.Add(includeTexturePixels ? TextureSignature(depthTexture) : (long)depthTexture.GetInstanceId());
                if (includeLayout)
                {
                    nodeFields.Add(node.Get("position"));
                    nodeFields.Add(node.Get("exposed"));
                }
                if (node is CompositeGraphNode native) nodeFields.Add(native.parameter_tracks);
                AppendFileStamp(nodeFields, settings.GetValueOrDefault("tracking_path", "").AsString());
                if (!includeLayout) AppendFileStamp(nodeFields, settings.GetValueOrDefault("path", "").AsString());
                nodeData.Add(nodeFields);
            }
            foreach (Variant edgeValue in graph.Get("connections").AsGodotArray())
            {
                var edge = edgeValue.As<Resource>(); if (edge == null) continue;
                edgeData.Add(new Array { edge.Get("from_node"), edge.Get("from_port"), edge.Get("to_node"), edge.Get("to_port") });
            }
            var comments = new Array();
            if (includeLayout && graph is CompositeGraph nativeGraph)
                foreach (var frame in nativeGraph.comments)
                    comments.Add(new Array { frame.id, frame.title, frame.tint, frame.position, frame.members });
            graphData.Add(new Array { graph.Get("id"), includeLayout ? graph.Get("name") : default,
                nodeData, edgeData, graph.Get("output_node"), comments,
                includeLayout && graph is CompositeGraph group ? Variant.From(group.group_source_path) : default,
                includeLayout && graph is CompositeGraph owner ? Variant.From(owner.group_owner_graph + "/" + owner.group_owner_node) : default });
            graphWalk.Remove(instance);
        }
        bool included = false;
        if (includeGraphs)
        {
            foreach (Variant value in document.Get("graphs").AsGodotArray())
            {
                var graph = value.As<Resource>();
                if (graph == null) { graphData.Add(default(Variant)); continue; }
                AppendGraph(graph);
                included |= graph == extraGraph;
            }
        }
        if (extraGraph != null && !included) AppendGraph(extraGraph);
        var state = new Array();
        foreach (string property in new[] { "version", "document_id", "title", "canvas_size", "pixel_aspect_ratio", "frame_rate", "duration", "working_color_space", "input_color_settings", "output_color_settings" }) state.Add(document.Get(property));
        state.Add(layerData); state.Add(graphData);
        foreach (string property in new[] { "active_graph_id", "solo_layer_id", "media_references", "render_references", "masks", "animation", "processing_settings", "render_settings" }) state.Add(document.Get(property));
        return GD.Hash(state);

        static void AppendFileStamp(Array fields, string path)
        {
            if (path.Length == 0) return;
            var stamp = CompositingEvaluator.TrackingFileStamp(path);
            fields.Add(stamp.Modified);
            fields.Add(stamp.Length);
        }
    }

    private static int TrackIndex(Resource document, string layerId, string property)
    {
        using var tracks = document.Get("animation").AsGodotArray();
        for (int i = 0; i < tracks.Count; i++)
        {
            using var track = tracks[i].AsGodotDictionary();
            if (Value(track, "layer_id", "").AsString() == layerId && Value(track, "property", "").AsString() == property)
                return i;
        }
        return -1;
    }
    public bool has_layer_track_resource(Resource document, string layerId, string property) => TrackIndex(document, layerId, property) >= 0;

    internal bool LayerHasKeys(Resource document, string layerId)
    {
        using var tracks = document.Get("animation").AsGodotArray();
        foreach (Variant value in tracks)
        {
            using var track = value.AsGodotDictionary();
            if (Value(track, "layer_id", "").AsString() == layerId) return true;
        }
        return false;
    }

    internal CompositeLayerAnimationChannels.Channel[] InstanceChannels(Resource document, string id)
    {
        var result = new List<CompositeLayerAnimationChannels.Channel>();
        using var tracks = document.Get("animation").AsGodotArray();
        foreach (Variant value in tracks)
        {
            using var track = value.AsGodotDictionary();
            string key = Value(track, "property", "").AsString();
            if (Value(track, "layer_id", "").AsString() != id || !CompositeInstanceParameters.IsTrack(key)) continue;
            var stored = Value(track, "keys");
            if (stored.VariantType != Variant.Type.Array) continue;
            using var keys = stored.AsGodotArray();
            if (keys.Count == 0) continue;
            using var first = keys[0].AsGodotDictionary();
            result.Add(new(key, CompositeInstanceParameters.TrackLabel(key), Value(first, "value")));
        }
        return result.ToArray();
    }

    internal void RemoveInstanceTracks(Resource document, string id, string property = "")
    {
        using var tracks = document.Get("animation").AsGodotArray();
        for (int index = tracks.Count - 1; index >= 0; index--)
        {
            using var track = tracks[index].AsGodotDictionary();
            string key = Value(track, "property", "").AsString();
            if (Value(track, "layer_id", "").AsString() == id && CompositeInstanceParameters.IsTrack(key) &&
                (property.Length == 0 || key == property)) tracks.RemoveAt(index);
        }
        document.Set("animation", tracks);
    }

    internal void ApplyLayerAnimation(Resource document, Resource layer, double time)
    {
        string id = Text(layer, "id");
        using var tracks = document.Get("animation").AsGodotArray();
        using var settings = layer.Get("settings").AsGodotDictionary();
        bool linked = layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.LinkedComposition;
        Dictionary? sampledSettings = null;
        Dictionary? sampledOverrides = null;
        try
        {
            foreach (Variant value in tracks)
            {
                using var track = value.AsGodotDictionary();
                if (Value(track, "layer_id", "").AsString() != id) continue;
                string property = Value(track, "property", "").AsString();
                var stored = Value(track, "keys");
                if (stored.VariantType != Variant.Type.Array) continue;
                using var keys = stored.AsGodotArray();
                if (linked && CompositeInstanceParameters.IsTrack(property) && keys.Count > 0)
                {
                    if (sampledOverrides == null)
                    {
                        var raw = Value(settings, CompositeInstanceParameters.ValuesKey);
                        using var baseOverrides = raw.VariantType == Variant.Type.Dictionary ? raw.AsGodotDictionary() : null;
                        sampledOverrides = baseOverrides?.Duplicate(false) ?? new Dictionary();
                    }
                    using var first = keys[0].AsGodotDictionary();
                    var fallback = Value(first, "value");
                    string instanceKey = property[CompositeInstanceParameters.TrackPrefix.Length..];
                    sampledOverrides[instanceKey] = SampleKeys(keys, time, fallback, fallback.VariantType == Variant.Type.Int);
                    continue;
                }
                var channel = System.Array.Find(CompositeLayerAnimationChannels.For(layer), entry => entry.Key == property);
                if (channel.Key == null) continue;
                if (property.StartsWith(CompositeLayerAnimationChannels.SettingPrefix, StringComparison.Ordinal))
                {
                    string name = property[CompositeLayerAnimationChannels.SettingPrefix.Length..];
                    sampledSettings ??= settings.Duplicate(false);
                    sampledSettings[name] = SampleKeys(keys, time, Value(settings, name, channel.Default));
                }
                else layer.Set(property, SampleKeys(keys, time, layer.Get(property)));
            }
            if (sampledOverrides != null)
            {
                sampledSettings ??= settings.Duplicate(false);
                sampledSettings[CompositeInstanceParameters.ValuesKey] = sampledOverrides;
            }
            if (sampledSettings != null) layer.Set("settings", sampledSettings);
        }
        finally
        {
            sampledOverrides?.Dispose();
            sampledSettings?.Dispose();
        }
    }
    private static bool SameKeyTime(double a, double b) => Math.Abs(a - b) < .00001;

    internal List<(double Time, Variant Value, string Interpolation)> LayerKeys(Resource document, string layerId, string property)
    {
        using var keys = LayerKeyArray(document, layerId, property);
        return ReadKeys(keys);
    }

    internal Array LayerKeyArray(Resource document, string layerId, string property)
    {
        int index = TrackIndex(document, layerId, property);
        if (index < 0) return new Array();
        using var tracks = document.Get("animation").AsGodotArray();
        using var track = tracks[index].AsGodotDictionary();
        var stored = Value(track, "keys");
        return stored.VariantType == Variant.Type.Array ? stored.AsGodotArray() : new Array();
    }

    internal static List<(double Time, Variant Value, string Interpolation)> ReadKeys(Array keys)
    {
        var result = new List<(double, Variant, string)>(keys.Count);
        foreach (Variant entry in keys)
        {
            using var key = entry.AsGodotDictionary();
            result.Add((Value(key, "time", 0d).AsDouble(), Value(key, "value"),
                Value(key, "interpolation", "linear").AsString()));
        }
        return result;
    }

    internal bool EditLayerKey(Resource document, string layerId, string property, double time, double? moveTo, string interpolation)
    {
        int trackIndex = TrackIndex(document, layerId, property);
        if (trackIndex < 0) return false;
        using var tracks = document.Get("animation").AsGodotArray();
        using var track = tracks[trackIndex].AsGodotDictionary();
        var stored = Value(track, "keys");
        if (stored.VariantType != Variant.Type.Array) return false;
        using var keys = stored.AsGodotArray();
        if (moveTo is { } target && (!double.IsFinite(target) || target < 0 || target > document.Get("duration").AsDouble()))
            return false;
        if (!EditKeys(keys, time, moveTo, interpolation)) return false;
        if (keys.Count == 0) tracks.RemoveAt(trackIndex);
        document.Set("animation", tracks);
        return true;
    }

    internal static bool EditKeys(Array keys, double time, double? moveTo, string interpolation)
    {
        if (!double.IsFinite(time) || moveTo is { } target && (!double.IsFinite(target) || target < 0)) return false;
        int source = -1;
        for (int index = 0; index < keys.Count; index++)
        {
            using var row = keys[index].AsGodotDictionary();
            double existing = Value(row, "time", 0d).AsDouble();
            if (SameKeyTime(existing, time)) source = index;
            else if (moveTo.HasValue && SameKeyTime(existing, moveTo.Value)) return false;
        }
        if (source < 0) return false;
        if (moveTo.HasValue)
        {
            using var row = keys[source].AsGodotDictionary();
            row["time"] = moveTo.Value;
            row["interpolation"] = interpolation is "hold" or "smooth" ? interpolation : "linear";
            keys.RemoveAt(source);
            int insertion = 0;
            for (; insertion < keys.Count; insertion++)
            {
                using var next = keys[insertion].AsGodotDictionary();
                if (Value(next, "time", 0d).AsDouble() > moveTo.Value) break;
            }
            keys.Insert(insertion, row);
        }
        else keys.RemoveAt(source);
        return true;
    }

    public bool set_layer_key_resource(Resource document, string layerId, string property, double time, Variant value)
    {
        if (layer_resource(document, layerId) is not { } layer ||
            !CompositeLayerAnimationChannels.Supports(layer, property) || !double.IsFinite(time)) return false;
        time = Math.Clamp(time, 0, document.Get("duration").AsDouble());
        var tracks = document.Get("animation").AsGodotArray(); int index = TrackIndex(document, layerId, property);
        if (index < 0) { tracks.Add(new Dictionary { ["layer_id"] = layerId, ["property"] = property, ["keys"] = new Array() }); index = tracks.Count - 1; }
        var track = tracks[index].AsGodotDictionary(); var keys = Value(track, "keys", new Array()).AsGodotArray(); bool replaced = false;
        for (int i = 0; i < keys.Count; i++)
        {
            using var key = keys[i].AsGodotDictionary();
            if (!SameKeyTime(Value(key, "time", -1d).AsDouble(), time)) continue;
            key["time"] = time;
            key["value"] = value;
            replaced = true;
            break;
        }
        if (!replaced) keys.Add(new Dictionary { ["time"] = time, ["value"] = value });
        var sorted = new List<Dictionary>(); foreach (Variant key in keys) sorted.Add(key.AsGodotDictionary());
        sorted.Sort((a, b) => Value(a, "time", 0d).AsDouble().CompareTo(Value(b, "time", 0d).AsDouble()));
        keys.Clear(); foreach (var key in sorted) keys.Add(key);
        track["keys"] = keys; tracks[index] = track; document.Set("animation", tracks); return true;
    }

    public Variant sample_layer_value_resource(Resource document, string layerId, string property, double time, Variant baseValue)
    {
        int index = TrackIndex(document, layerId, property); if (index < 0) return baseValue;
        var keys = Value(document.Get("animation").AsGodotArray()[index].AsGodotDictionary(), "keys", new Array()).AsGodotArray();
        return SampleKeys(keys, time, baseValue);
    }

    internal static Variant SampleKeys(Array keys, double time, Variant baseValue, bool discrete = false)
    {
        if (keys.Count == 0) return baseValue;
        if (time <= Value(keys[0].AsGodotDictionary(), "time", 0d).AsDouble()) return Value(keys[0].AsGodotDictionary(), "value", baseValue);
        for (int i = 1; i < keys.Count; i++)
        {
            var left = keys[i - 1].AsGodotDictionary(); var right = keys[i].AsGodotDictionary();
            double leftTime = Value(left, "time", 0d).AsDouble(), rightTime = Value(right, "time", leftTime).AsDouble();
            if (time > rightTime) continue;
            double amount = rightTime == leftTime ? 0 : (time - leftTime) / (rightTime - leftTime);
            Variant a = Value(left, "value", baseValue), b = Value(right, "value", baseValue);
            string interpolation = Value(left, "interpolation", "").AsString();
            if (discrete || interpolation == "hold") return time < rightTime ? a : b;
            if (interpolation == "smooth")
                amount = amount * amount * (3 - 2 * amount);
            if (a.VariantType == Variant.Type.Vector2 && b.VariantType == Variant.Type.Vector2) return a.AsVector2().Lerp(b.AsVector2(), (float)amount);
            if (a.VariantType == Variant.Type.Vector3 && b.VariantType == Variant.Type.Vector3) return a.AsVector3().Lerp(b.AsVector3(), (float)amount);
            if (a.VariantType == Variant.Type.Color && b.VariantType == Variant.Type.Color) return a.AsColor().Lerp(b.AsColor(), (float)amount);
            if (a.VariantType is Variant.Type.Float or Variant.Type.Int) return a.AsDouble() + (b.AsDouble() - a.AsDouble()) * amount;
            return amount < .5 ? a : b;
        }
        return Value(keys[keys.Count - 1].AsGodotDictionary(), "value", baseValue);
    }
}
