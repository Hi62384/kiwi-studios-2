using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal static class SceneCompositionControls
{
    internal readonly record struct Field(string Key, string Group, CompositeInstanceParameters.Control Control, Variant Inherited);

    internal static Field[] Describe(CompositingDocument source, double time)
    {
        time = double.IsFinite(time) && double.IsFinite(source.duration) && source.duration > 0
            ? Math.Clamp(time, 0, source.duration) : 0;
        var fields = new List<Field>();
        foreach (var graph in source.graphs.OfType<CompositeGraph>())
        foreach (var node in graph.nodes.OfType<CompositeGraphNode>())
        {
            using var exposed = CompositeInstanceParameters.Controls(node);
            foreach (var entry in exposed)
            {
                if (!CompositeInstanceParameters.ReadControl(entry.Value, out var control)) continue;
                string property = entry.Key.AsString();
                var value = node.settings.GetValueOrDefault(property, control.Default);
                if (node.parameter_tracks.ContainsKey(property))
                    value = node.Sample(property, time, value, control.Default.VariantType == Variant.Type.Int);
                if (!CompositeInstanceParameters.TryValue(control, value, out var inherited)) inherited = control.Default;
                fields.Add(new(CompositeInstanceParameters.Key(graph, node, property), graph.name + " · " + node.kind,
                    control.Caption.Length > 0 ? control : control with { Caption = property.Capitalize() }, inherited));
            }
        }
        return fields.ToArray();
    }

    internal static Settings Values(Settings all, string link)
    {
        if (!all.TryGetValue(link, out var raw) || raw.VariantType != Variant.Type.Dictionary) return new Settings();
        return raw.AsGodotDictionary();
    }

    internal static Settings RetainCompatible(Settings values, Field[] fields)
    {
        var compatible = new Settings();
        foreach (var field in fields)
            if (values.TryGetValue(field.Key, out var requested) &&
                CompositeInstanceParameters.TryValue(field.Control, requested, out var value))
                compatible[field.Key] = value;
        return compatible;
    }

    internal static CompositingDocument InstanceCopy(CompositingDocument original, Settings values, double time)
    {
        var copy = CompositingWorkspace.CopyEditableComposition(original);
        using var filtered = RetainCompatible(values, Describe(copy, time));
        var overridden = CompositeInstanceParameters.Apply(copy, filtered);
        if (overridden != null)
        {
            copy.Dispose();
            copy = overridden;
        }
        copy.title = original.title + " · Scene Instance";
        copy.workspace_state = original.workspace_state.Duplicate(false);
        copy.workspace_state.Remove("comparison_reference");
        copy.workspace_state["preview_time"] = time;
        return copy;
    }
}
