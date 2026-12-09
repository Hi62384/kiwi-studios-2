using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Array = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeLinkedGroup
{
    internal const string Kind = "Linked Group";
    internal const string Input = "Group Input";
    internal const string Output = "Group Output";
    internal const string Path = "group_path";
    internal const string Embedded = "group_definition";
    internal const string LayerBindings = "group_layers";
    internal const string Inputs = "group_inputs", Outputs = "group_outputs";
    internal const string SignalType = "group_port_type", Caption = "group_port_name";
    internal const string PreviewPort = "group_preview_port";
    internal static readonly string[] Types = ["image", "mask", "depth", "normals", "motion", "object_ids", "material_ids", "channel",
        "scalar", "integer", "boolean", "color", "vector2", "vector3", "transform", "resource", CompositeRgbNodes.Type, CompositeAlphaNodes.Associated];
    internal static readonly string[] TypeLabels = ["RGBA Image", "Mask", "Depth", "Normals", "Motion", "Object IDs", "Material IDs", "Scalar Channel",
        "Scalar", "Integer", "Boolean", "Color", "Vector2", "Vector3", "2D Transform", "Resource Reference", "RGB Image", "Premultiplied RGBA"];

    internal readonly record struct Port(string Id, string Name, string Type);

    internal static string BoundaryType(CompositeGraphNode node)
    {
        string type = node.settings.GetValueOrDefault(SignalType, "image").AsString();
        return Types.Contains(type) ? type : "image";
    }

    internal static string BoundaryName(CompositeGraphNode node)
    {
        string name = node.settings.GetValueOrDefault(Caption, "").AsString().Trim();
        return name.Length > 0 ? name : TypeLabels[System.Array.IndexOf(Types, BoundaryType(node))];
    }

    internal static CompositeGraphNode Boundary(string kind, string type, string caption, Vector2 position) => new()
    {
        kind = kind,
        position = position,
        settings = new Settings { [SignalType] = type, [Caption] = caption }
    };

    internal static Port[] Interface(CompositeGraph graph, bool output)
    {
        var nodes = graph.nodes.OfType<CompositeGraphNode>().Where(node => node.kind == (output ? Output : Input));
        var ports = nodes.Select(node => new Port(node.id, BoundaryName(node), BoundaryType(node))).ToList();
        if (output && graph.output_node.Length > 0) ports.Insert(0, new Port("image", "Image", "image"));
        return ports.ToArray();
    }

    internal static Port[] InstancePorts(CompositeGraphNode node, bool output)
    {
        if (!node.settings.TryGetValue(output ? Outputs : Inputs, out var value) || value.VariantType != Variant.Type.Array)
            return [new Port("image", "Image", "image")];
        using var rows = value.AsGodotArray();
        var result = new List<Port>(rows.Count);
        foreach (var row in rows)
        {
            if (row.VariantType != Variant.Type.Dictionary) continue;
            using var item = row.AsGodotDictionary();
            string id = item.GetValueOrDefault("id", "").AsString();
            string type = item.GetValueOrDefault("type", "").AsString();
            if (id.Length > 0 && Types.Contains(type))
                result.Add(new Port(id, item.GetValueOrDefault("name", type).AsString(), type));
        }
        return result.ToArray();
    }

    internal static void CaptureInterface(CompositeGraphNode instance, CompositeGraph definition)
    {
        Store(Inputs, false);
        Store(Outputs, true);
        void Store(string key, bool output)
        {
            using var rows = new Array();
            foreach (var port in Interface(definition, output))
            {
                using var row = new Settings { ["id"] = port.Id, ["name"] = port.Name, ["type"] = port.Type };
                rows.Add(row);
            }
            instance.settings[key] = rows;
        }
    }

    internal static string ParameterKey(CompositeGraphNode node, string property) => node.id + "/" + property;

    internal static CompositeGraph? Definition(Settings settings, Func<string, Resource?> load)
    {
        var value = settings.GetValueOrDefault(Embedded, default(Variant));
        if (value.VariantType == Variant.Type.Object && value.AsGodotObject() is CompositeGraph embedded)
            return embedded;
        return load(settings.GetValueOrDefault(Path, "").AsString()) as CompositeGraph;
    }
}

public partial class CompositingEvaluator
{
    private readonly HashSet<string> _activeNodeGroups =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private CompositeBuffer? EvaluateLinkedGroup(Resource document, CompositeGraphNode node, Settings settings,
        string output, double time, Func<string, double, CompositeBuffer?> input)
    {
        string path = Value(settings, CompositeLinkedGroup.Path, "").AsString();
        if (CompositeLinkedGroup.Definition(settings, LoadLinked) is not { } group)
            return Fail(path.Length == 0 ? "Choose a saved node group." : "The node group is missing or unreadable: " + path);
        string key = path.Length > 0 ? LinkedPath(path) : "embedded:" + group.GetInstanceId();
        if (_activeNodeGroups.Count >= 24 || !_activeNodeGroups.Add(key))
            return Fail("Linked node groups contain a cycle or exceed the nesting limit.");
        try
        {
            var published = CompositeLinkedGroup.InstancePorts(node, true);
            string preview = output.Length == 0 ? Value(settings, CompositeLinkedGroup.PreviewPort, "").AsString() : output;
            var expected = System.Array.Find(published, port => port.Id == preview);
            if (expected.Id == null && output.Length == 0) expected = published.FirstOrDefault();
            var current = CompositeLinkedGroup.Interface(group, true);
            var actual = System.Array.Find(current, port => port.Id == expected.Id);
            if (actual.Id == null && expected.Id == "image" && current.Length == 1 && current[0].Type == "image")
                actual = current[0];
            if (actual.Id == null || actual.Type != expected.Type)
                return Fail("The linked group output changed. Refresh the node’s ports.");

            var errors = group.compile_errors();
            if (errors.Length > 0) return Fail(group.name + " · " + errors[0]);
            var overrides = Value(settings, CompositeInstanceParameters.ValuesKey, default(Variant));
            using var values = overrides.VariantType == Variant.Type.Dictionary ? overrides.AsGodotDictionary() : new Settings();
            var bindings = Value(settings, CompositeLinkedGroup.LayerBindings, default(Variant));
            using var layers = bindings.VariantType == Variant.Type.Dictionary ? bindings.AsGodotDictionary() : null;
            using var instance = CompositeInstanceParameters.ApplyGraph(group, values, groupKeys: true, layerBindings: layers);
            var graph = instance ?? group;
            string target = actual.Id == "image" ? graph.output_node : actual.Id;
            var available = CompositeLinkedGroup.InstancePorts(node, false);
            bool legacyInput = !node.settings.ContainsKey(CompositeLinkedGroup.Inputs) &&
                CompositeLinkedGroup.Interface(group, false) is [{ Type: "image" }];
            return EvalNode(document, graph, new GraphDependencies(this, document, graph), target,
                time, new(), new(), force: true, groupInput: ResolveInput);

            CompositeBuffer? ResolveInput(CompositeLinkedGroup.Port requested, double at)
            {
                var binding = System.Array.Find(available, port => port.Id == requested.Id);
                string? slot = binding.Type == requested.Type ? binding.Id : legacyInput ? "image" : null;
                if (slot == null) return Fail("The linked group input “" + requested.Name + "” changed. Refresh the node’s ports.");
                // This input belongs to the caller. Apart from allowing reuse of a
                // group in series, suspending this scope preserves temporal inputs.
                _activeNodeGroups.Remove(key);
                try { return input(slot, at); }
                finally { _activeNodeGroups.Add(key); }
            }
        }
        finally
        {
            _activeNodeGroups.Remove(key);
        }
    }
}
