using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeInstanceParameters
{
    internal const string ControlsKey = "instance_controls", ValuesKey = "instance_values";
    internal const string TrackPrefix = ValuesKey + "/";
    internal static bool IsTrack(string property) => property.StartsWith(TrackPrefix, StringComparison.Ordinal);

    internal static string TrackLabel(string property) =>
        "Instance · " + property[(property.LastIndexOf('/') + 1)..].Capitalize();
    internal readonly record struct Control(string Caption, Variant Default, double Min = 0, double Max = 0, double Step = 0)
    {
        internal Settings Serialize() => new()
        { ["caption"] = Caption, ["default"] = Default, ["min"] = Min, ["max"] = Max, ["step"] = Step };
    }

    internal static string Key(Resource graph, CompositeGraphNode node, string property) =>
        graph.Get("id").AsString() + "/" + node.id + "/" + property;

    internal static Settings Controls(CompositeGraphNode node) =>
        node.exposed && node.settings.TryGetValue(ControlsKey, out var value) && value.VariantType == Variant.Type.Dictionary
            ? value.AsGodotDictionary() : new Settings();

    internal static bool ReadControl(Variant value, out Control control)
    {
        control = default;
        if (value.VariantType != Variant.Type.Dictionary) return false;
        using var row = value.AsGodotDictionary();
        var fallback = row.GetValueOrDefault("default", default(Variant));
        if (fallback.VariantType is not (Variant.Type.Int or Variant.Type.Float or Variant.Type.Color)) return false;
        double min = row.GetValueOrDefault("min", 0d).AsDouble();
        double max = row.GetValueOrDefault("max", 1d).AsDouble();
        double step = row.GetValueOrDefault("step", .01d).AsDouble();
        if (!double.IsFinite(min) || !double.IsFinite(max) || min > max || !double.IsFinite(step) || step < 0) return false;
        control = new Control(row.GetValueOrDefault("caption", "").AsString(), fallback, min, max, step);
        return true;
    }

    internal static bool TryValue(Control control, Variant requested, out Variant result)
    {
        result = default;
        if (control.Default.VariantType == Variant.Type.Color)
        {
            if (requested.VariantType != Variant.Type.Color) return false;
            var color = requested.AsColor();
            if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A)) return false;
            result = color;
            return true;
        }
        if (requested.VariantType is not (Variant.Type.Int or Variant.Type.Float)) return false;
        double number = requested.AsDouble();
        if (!double.IsFinite(number)) return false;
        number = Math.Clamp(number, control.Min, control.Max);
        result = control.Default.VariantType == Variant.Type.Int ? Variant.From((long)Math.Round(number)) : Variant.From(number);
        return true;
    }

    internal static CompositingDocument? Apply(CompositingDocument source, Settings values)
    {
        if (values.Count == 0) return null;
        CompositingDocument? copy = null;
        for (int g = 0; g < source.graphs.Count; g++)
        {
            if (source.graphs[g] is not CompositeGraph graph) continue;
            var graphCopy = ApplyGraph(graph, values);
            if (graphCopy == null) continue;
            if (copy == null)
            {
                copy = (CompositingDocument)source.Duplicate(false);
                copy.graphs = source.graphs.Duplicate(false);
            }
            copy.graphs[g] = graphCopy;
        }
        return copy;
    }

    internal static CompositeGraph? ApplyGraph(CompositeGraph graph, Settings values, bool groupKeys = false,
        Settings? layerBindings = null)
    {
        if (values.Count == 0 && (layerBindings?.Count ?? 0) == 0) return null;
        CompositeGraph? graphCopy = null;
        for (int n = 0; n < graph.nodes.Count; n++)
        {
            if (graph.nodes[n] is not CompositeGraphNode node) continue;
            CompositeGraphNode? nodeCopy = null;
            if (node.kind != CompositeLinkedGroup.Input && layerBindings != null &&
                node.settings.GetValueOrDefault("layer_id", "").AsString() is { Length: > 0 } layer &&
                layerBindings.TryGetValue(layer, out var bound) && bound.VariantType == Variant.Type.String)
            {
                nodeCopy = CopyNode(node);
                nodeCopy.settings["layer_id"] = bound;
            }
            if (values.Count > 0 && node.exposed)
            {
                using var controls = Controls(node);
                foreach (var row in controls)
                {
                    string property = row.Key.AsString();
                    string key = groupKeys ? CompositeLinkedGroup.ParameterKey(node, property) : Key(graph, node, property);
                    if (!values.TryGetValue(key, out var requested) ||
                        !ReadControl(row.Value, out var control) || !TryValue(control, requested, out var value)) continue;
                    nodeCopy ??= CopyNode(node);
                    nodeCopy.settings[property] = value;
                    nodeCopy.parameter_tracks.Remove(property);
                }
            }
            if (nodeCopy == null) continue;
            if (graphCopy == null)
            {
                graphCopy = (CompositeGraph)graph.Duplicate(false);
                graphCopy.nodes = graph.nodes.Duplicate(false);
            }
            graphCopy.nodes[n] = nodeCopy;
        }
        return graphCopy;

        static CompositeGraphNode CopyNode(CompositeGraphNode node)
        {
            var copy = (CompositeGraphNode)node.Duplicate(false);
            copy.settings = node.settings.Duplicate(false);
            copy.parameter_tracks = node.parameter_tracks.Duplicate(false);
            return copy;
        }
    }
}
