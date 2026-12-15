using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using Keys = Godot.Collections.Array;

public partial class CompositeGraphNode : Resource
{
    internal const string RepairEnabled = "operation_enabled";
    internal const string RepairStart = "operation_start";
    internal const string RepairEnd = "operation_end";
    internal static bool CanBypassRepair(string kind) => kind is "Patch Repair" or "Clean Plate" or "Frame Repair" or
        "Deblock" or "Stuck Pixels" or "Spatial Denoise" or "Temporal Denoise" or "Deflicker" or "Sharpen" or "Color Grade";
    internal static bool RepairActive(Settings settings, double time)
    {
        if (!settings.GetValueOrDefault(RepairEnabled, true).AsBool()) return false;
        double start = settings.GetValueOrDefault(RepairStart, -1.0).AsDouble();
        double end = settings.GetValueOrDefault(RepairEnd, -1.0).AsDouble();
        return (!double.IsFinite(start) || start < 0 || time >= start) &&
            (!double.IsFinite(end) || end < 0 || time <= end);
    }
    [Export] public string id { get; set; } = Guid.NewGuid().ToString("N");
    [Export(PropertyHint.Enum, "Image Source,Solid Color,Layer Source,Over,Merge,Mask,Blur,Glow,Light Wrap,Motion Blur,Temporal Denoise,Frame Blend,Temporal Smooth,Echo Trails,Frame Difference,Deflicker,Deblock,Frame Repair,Sharpen,Stuck Pixels,Rolling Shutter,Lens Correction,Chroma Key,Luma Key,Color Grade,Color Match,Color LUT,Output,Alpha Extract,Depth Range Matte,Depth Compare,Depth of Field,Depth Map,Reference Plane Depth,Scene Depth,Occlusion Proxy Depth,Scene Normals,Scene Specular,Scene Emission,Scene Volumetrics,Scene Object IDs,Scene Material IDs,Object Matte,Scene Motion,Normal Matte,Scene Shadows,Scene Reflections,Roto Matte,Temporal Matte,Clean Plate,Patch Repair,Grain,Vignette,Chromatic Aberration,Spatial Denoise,Extract Channel,Combine Channels,Shuffle Channels,Copy Channel,Channel Math,Channel to Matte,Gradient,Checkerboard,Procedural Shape,Depth Merge,Depth Remap,Depth Fog,Depth Visualization,Depth Edge,Image Sequence,Matte Combine,Matte Refine,Matte Transform,Shadow Attenuation,Reflection Composite,Light Spill,Retime,Frame Delay,Reframe,Corner Pin,UV Map,Mesh Warp,Tracked Warp,Group Input,Group Output,Linked Group," +
        CompositeSurfaceNodes.Volumetric + "," +
        "Scalar Value,Integer Value,Boolean Value,Color Value,Vector2 Value,Vector3 Value,Transform Value,Resource Reference,Select Image,Extract RGB,RGBA from RGB,Premultiply,Unpremultiply")]
    public string kind { get; set; } = "Image Source";
    [Export] public Vector2 position { get; set; }
    [Export] public Godot.Collections.Dictionary settings { get; set; } = new();
    [Export] public bool exposed { get; set; }
    [Export] public Settings parameter_tracks { get; set; } = new();

    internal Keys KeysFor(string parameter) => parameter_tracks.TryGetValue(parameter, out var keys) ? keys.AsGodotArray() : new Keys();

    internal Variant Sample(string parameter, double time, Variant fallback, bool stepped = false)
    {
        using var keys = KeysFor(parameter);
        return CompositingDocument.SampleKeys(keys, time, fallback, stepped);
    }

    internal Settings SampledSettings(double time)
    {
        var sampled = settings.Duplicate(false);
        var raw = settings.GetValueOrDefault(CompositeInstanceParameters.ValuesKey, default(Variant));
        using var baseOverrides = kind == CompositeLinkedGroup.Kind && raw.VariantType == Variant.Type.Dictionary
            ? raw.AsGodotDictionary() : null;
        using var instanceValues = kind == CompositeLinkedGroup.Kind ? baseOverrides?.Duplicate(false) ?? new Settings() : null;
        foreach (var track in parameter_tracks)
        {
            using var keys = track.Value.AsGodotArray();
            if (keys.Count == 0) continue;
            using var head = keys[0].AsGodotDictionary();
            var value = head.GetValueOrDefault("value", default(Variant));
            bool discrete = value.VariantType is Variant.Type.Bool or Variant.Type.Int or Variant.Type.String;
            var sample = CompositingDocument.SampleKeys(keys, time, value, discrete);
            string property = track.Key.AsString();
            if (instanceValues != null && property.StartsWith(CompositeInstanceParameters.TrackPrefix, StringComparison.Ordinal))
                instanceValues[property[CompositeInstanceParameters.TrackPrefix.Length..]] = sample;
            else sampled[track.Key] = sample;
        }
        if (instanceValues is { Count: > 0 }) sampled[CompositeInstanceParameters.ValuesKey] = instanceValues;
        return sampled;
    }

    internal void SetKey(string parameter, double time, Variant value)
    {
        if (!double.IsFinite(time) || time < 0) return;
        using var keys = KeysFor(parameter);
        int index = 0;
        while (index < keys.Count && keys[index].AsGodotDictionary()["time"].AsDouble() < time - .00001) index++;
        using var key = new Settings { ["time"] = time, ["value"] = value };
        if (index < keys.Count && Math.Abs(keys[index].AsGodotDictionary()["time"].AsDouble() - time) <= .00001)
        {
            using var existing = keys[index].AsGodotDictionary();
            existing["value"] = value;
        }
        else keys.Insert(index, key);
        parameter_tracks[parameter] = keys;
    }

    public StringName port_type(string nodeKind, string port) => PortType(nodeKind, port);
    internal static string PortTypeFor(Resource model, string port, bool output)
    {
        string kind = model.Get("kind").AsString();
        if (model is CompositeGraphNode node)
        {
            if (kind == CompositeImageSequence.Kind && output && port == "image" &&
                node.settings.GetValueOrDefault(CompositeImageSequence.DepthOutput, false).AsBool())
                return "depth";
            if (kind == CompositeImageSequence.Kind && output && port == "image" && CompositeImageSequence.IsMotion(node.settings))
                return "motion";
            if (kind == CompositeLinkedGroup.Kind)
                return System.Array.Find(CompositeLinkedGroup.InstancePorts(node, output), value => value.Id == port).Type ?? "";
            if (kind is CompositeLinkedGroup.Input or CompositeLinkedGroup.Output)
                return port == "image" && output == (kind == CompositeLinkedGroup.Input)
                    ? CompositeLinkedGroup.BoundaryType(node) : "";
        }
        return (output ? HasOutput(kind, port) : HasInput(kind, port)) ? PortType(kind, port) : "";
    }

    internal static string PortType(string nodeKind, string port)
    {
        if (CompositeAlphaNodes.Handles(nodeKind)) return CompositeAlphaNodes.PortType(port);
        if (CompositeRgbNodes.Handles(nodeKind)) return CompositeRgbNodes.Port(nodeKind, port);
        if (port == "value" && CompositeValueNodes.Type(nodeKind) is { Length: > 0 } valueType) return valueType;
        if (CompositeValueNodes.InputType(nodeKind, port) is { Length: > 0 } inputType) return inputType;
        if (nodeKind == CompositeValueNodes.SelectImage && port == "image") return "image";
        return ImagePortType(nodeKind, port);
    }

    private static string ImagePortType(string nodeKind, string port) => CompositeWarpNodes.SupportsMask(nodeKind)
        ? port is "image" or "uv_map" || nodeKind == "Lens Correction" && port == "plate" || CompositeWarpNodes.LegacyOutput(nodeKind) && port == "output"
            ? "image" : port == "mask" ? "mask" :
            CompositeWarpNodes.Auxiliary(nodeKind, port) ? port == "pass" ? "image" : "depth" : ""
        : CompositeSurfaceNodes.Contains(nodeKind)
        ? CompositeSurfaceNodes.MaskPort(port) ? "mask" : "image"
        : CompositeMatteNodes.Contains(nodeKind)
        ? port is "mask" or "matte_b" ? "mask" : ""
        : CompositeDepthNodes.Contains(nodeKind)
        ? port is "depth" or "foreground_depth" ? "depth" : port is "image" or "mask" ? port : ""
        : CompositePatternNodes.Contains(nodeKind)
        ? port == "image" ? port : ""
        : CompositeChannelNodes.Contains(nodeKind)
        ? CompositeChannelNodes.ScalarPort(port) ? "channel" : port is "image" or "mask" ? port : ""
        : nodeKind switch
    {
        CompositeLinkedGroup.Input or CompositeLinkedGroup.Output or CompositeLinkedGroup.Kind or "Image Source" or CompositeImageSequence.Kind or "Layer Source" or "Solid Color" or "Scene Specular" or "Scene Emission" or "Scene Volumetrics" or "Output" => port == "image" ? "image" : "",
        "Scene Shadows" => port == "image" ? "image" : port == "occluder_depth" ? "depth" : "",
        "Scene Reflections" => port == "image" ? "image" : port == "mask" ? "mask" : port == "occluder_depth" ? "depth" : "",
        "Over" or "Merge" => port is "foreground" or "background" or "image" ? "image" : "",
        "Light Wrap" => port is "foreground" or "background" or "image" ? "image" : port == "edge_mask" ? "mask" : "",
        "Color Match" => port is "image" or "reference" ? "image" : "",
        "Mask" or "Alpha Extract" => port == "image" ? "image" : port == "mask" ? "mask" : "",
        "Blur" or "Color Grade" or "Temporal Denoise" or "Spatial Denoise" => port is "image" or "output" ? "image" : port == "mask" ? "mask" : "",
        "Motion Blur" => port is "image" or "output" ? "image" : port == "motion" ? "motion" : "",
        CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode => port is "image" or "output" ? "image" : port == "mask" ? "mask" : "",
        "Glow" or "Grain" or "Vignette" or "Chromatic Aberration" or "Frame Blend" or "Temporal Smooth" or "Echo Trails" or "Frame Difference" or "Rolling Shutter" or "Color LUT" => port is "image" or "output" ? "image" : "",
        "Chroma Key" => port is "image" or "output" ? "image" : port is "exclude" or "core" or "mask" ? "mask" : "",
        "Luma Key" => port is "image" or "output" ? "image" : port == "mask" ? "mask" : "",
        "Deflicker" => port == "image" ? "image" : port is "mask" or "reference_mask" or "protect" ? "mask" : "",
        "Deblock" or "Sharpen" or "Stuck Pixels" => port == "image" ? "image" : "",
        "Frame Repair" => port is "image" or "replacement" ? "image" : port == "uncertainty" ? "mask" : "",
        "Depth Map" or "Reference Plane Depth" or "Scene Depth" or "Occlusion Proxy Depth" => port == "depth" ? "depth" : "",
        "Depth Compare" => port == "image" ? "image" : port is "depth" or "foreground_depth" ? "depth" :
            port is "mask" or "occlusion_mask" or "confidence_mask" or "depth_bypass_mask" ? "mask" : "",
        "Depth of Field" => port == "image" ? "image" : port == "depth" ? "depth" : "",
        "Depth Range Matte" => port == "depth" ? "depth" : port == "mask" ? "mask" : "",
        "Roto Matte" => port == "mask" ? "mask" : "",
        "Temporal Matte" => port == "mask" ? "mask" : port == "guide" ? "image" : "",
        "Scene Motion" => port == "motion" ? "motion" : "",
        "Scene Normals" => port == "normals" ? "normals" : "",
        "Scene Object IDs" => port == "ids" ? "object_ids" : "",
        "Scene Material IDs" => port == "material_ids" ? "material_ids" : "",
        "Object Matte" => port is "ids" ? "object_ids" : port is "mask" ? "mask" : "",
        "Normal Matte" => port == "mask" ? "mask" : port == "normals" ? "normals" : "",
        "Clean Plate" => port is "image" or "reference" or "plate" ? "image" : port is "mask" or "protect" or "missing" ? "mask" : port is "depth" or "reference_depth" ? "depth" : "",
        "Patch Repair" => port == "image" ? "image" : port is "mask" or "protect" ? "mask" : "",
        _ => ""
    };

    public bool has_output(string nodeKind, string port) => HasOutput(nodeKind, port);
    private static bool HasOutput(string nodeKind, string port)
    {
        if (CompositeAlphaNodes.Handles(nodeKind)) return CompositeAlphaNodes.Output(nodeKind) == port;
        if (CompositeRgbNodes.Handles(nodeKind)) return CompositeRgbNodes.Output(nodeKind) == port;
        if (CompositeValueNodes.Type(nodeKind).Length > 0) return port == "value";
        if (nodeKind == CompositeValueNodes.SelectImage) return port == "image";
        if (CompositeChannelNodes.Contains(nodeKind)) return port == CompositeChannelNodes.Output(nodeKind);
        if (CompositeDepthNodes.Contains(nodeKind)) return port == CompositeDepthNodes.Output(nodeKind);
        if (CompositeWarpNodes.SupportsMask(nodeKind))
            return port is "image" or "mask" || CompositeWarpNodes.Auxiliary(nodeKind, port) ||
                CompositeWarpNodes.LegacyOutput(nodeKind) && port == "output";
        if (CompositeSurfaceNodes.Contains(nodeKind)) return port == "image";
        if (CompositeMatteNodes.Contains(nodeKind)) return port == "mask";
        if (nodeKind is "Output" or CompositeLinkedGroup.Output) return false;
        if (nodeKind is "Alpha Extract" or "Roto Matte" or "Normal Matte" or "Object Matte" or "Temporal Matte" or "Depth Range Matte") return port == "mask";
        if (nodeKind == "Scene Object IDs") return port == "ids";
        if (nodeKind == "Scene Material IDs") return port == "material_ids";
        if (nodeKind == "Scene Motion") return port == "motion";
        if (nodeKind == "Scene Normals") return port == "normals";
        if (nodeKind is "Mask" or CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode)
            return port is "image" or "mask" || nodeKind != "Mask" && port == "output";
        if (nodeKind == "Clean Plate") return port is "image" or "plate" or "missing";
        if (nodeKind == "Frame Repair") return port is "image" or "uncertainty";
        if (nodeKind is "Chroma Key" or "Luma Key") return port is "output" or "image" or "mask";
        if (nodeKind is "Depth Map" or "Reference Plane Depth" or "Scene Depth" or "Occlusion Proxy Depth") return port == "depth";
        if (nodeKind == "Depth Compare") return port is "image" or "mask";
        if (nodeKind == "Depth of Field") return port == "image";
        return PortType(nodeKind, port).Length > 0 && port is "image" or "output";
    }

    public bool has_input(string nodeKind, string port) => HasInput(nodeKind, port);
    private static bool HasInput(string nodeKind, string port)
    {
        if (CompositeAlphaNodes.Handles(nodeKind)) return CompositeAlphaNodes.Input(nodeKind) == port;
        if (CompositeRgbNodes.Handles(nodeKind)) return System.Array.IndexOf(CompositeRgbNodes.Inputs(nodeKind), port) >= 0;
        if (CompositeValueNodes.InputType(nodeKind, port).Length > 0) return true;
        if (nodeKind == CompositeValueNodes.SelectImage || CompositeValueNodes.Type(nodeKind).Length > 0) return false;
        if (CompositeWarpNodes.SupportsMask(nodeKind)) return System.Array.IndexOf(CompositeWarpNodes.Inputs(nodeKind), port) >= 0;
        if (CompositeSurfaceNodes.Contains(nodeKind)) return System.Array.IndexOf(CompositeSurfaceNodes.Inputs(nodeKind), port) >= 0;
        if (CompositeMatteNodes.Contains(nodeKind)) return System.Array.IndexOf(CompositeMatteNodes.Inputs(nodeKind), port) >= 0;
        if (CompositePatternNodes.Contains(nodeKind)) return false;
        if (CompositeDepthNodes.Contains(nodeKind)) return System.Array.IndexOf(CompositeDepthNodes.Inputs(nodeKind), port) >= 0;
        if (CompositeChannelNodes.Contains(nodeKind)) return System.Array.IndexOf(CompositeChannelNodes.Inputs(nodeKind), port) >= 0;
        if (nodeKind is CompositeLinkedGroup.Kind or CompositeLinkedGroup.Output) return port == "image";
        if (nodeKind is CompositeLinkedGroup.Input or "Image Source" or CompositeImageSequence.Kind or "Solid Color" or "Layer Source" or "Depth Map" or "Reference Plane Depth" or "Scene Depth" or "Occlusion Proxy Depth" or "Scene Normals" or "Scene Motion" or "Scene Specular" or "Scene Emission" or "Scene Volumetrics" or "Scene Object IDs" or "Scene Material IDs" or "Roto Matte") return false;
        if (nodeKind == "Object Matte") return port == "ids";
        if (nodeKind == "Alpha Extract") return port == "image";
        if (nodeKind is "Mask" or "Blur" or "Color Grade" or "Temporal Denoise" or "Spatial Denoise" or
            CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode) return port is "image" or "mask";
        if (nodeKind == "Depth Compare") return port is "image" or "depth" or "foreground_depth" or "occlusion_mask" or "confidence_mask" or "depth_bypass_mask";
        if (nodeKind == "Depth of Field") return port is "image" or "depth";
        if (nodeKind == "Depth Range Matte") return port == "depth";
        if (nodeKind == "Clean Plate") return port is "image" or "reference" or "mask" or "protect" or "depth" or "reference_depth";
        if (nodeKind == "Frame Repair") return port is "image" or "replacement";
        if (nodeKind == "Patch Repair") return port is "image" or "mask" or "protect";
        if (nodeKind == "Light Wrap") return port is "foreground" or "background" or "edge_mask";
        if (nodeKind == "Chroma Key") return port is "image" or "exclude" or "core";
        if (nodeKind == "Deflicker") return port is "image" or "mask" or "reference_mask" or "protect";
        if (nodeKind == "Normal Matte") return port == "normals";
        if (nodeKind == "Temporal Matte") return port is "mask" or "guide";
        if (nodeKind == "Scene Shadows") return port == "occluder_depth";
        if (nodeKind == "Scene Reflections") return port is "mask" or "occluder_depth";
        return PortType(nodeKind, port).Length > 0 && port is not "output" and not "mask";
    }
}
