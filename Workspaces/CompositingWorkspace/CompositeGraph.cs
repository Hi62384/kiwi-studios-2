using Godot;
using System;
using System.Collections.Generic;

public partial class CompositeGraph : Resource
{
    [Export] public string id { get; set; } = Guid.NewGuid().ToString("N");
    [Export] public string name { get; set; } = "Main Graph";
    [Export] public Godot.Collections.Array<Resource> nodes { get; set; } = new();
    [Export] public Godot.Collections.Array<Resource> connections { get; set; } = new();
    [Export] public Godot.Collections.Array<CompositeGraphComment> comments { get; set; } = new();
    [Export] public string output_node { get; set; } = "";
    [Export] public string group_source_path { get; set; } = "";
    [Export] public Godot.Collections.Dictionary<string, string> group_layer_names { get; set; } = new();
    [Export] public string group_owner_graph { get; set; } = "";
    [Export] public string group_owner_node { get; set; } = "";

    public Resource? node(string id) => node_resource(this, id);
    public string[] validate() => validate_resource(this);
    public string[] compile_errors() => compile_errors_resource(this);
    private static string Text(Resource item, string property) => item.Get(property).AsString();

    public Resource? node_resource(Resource graph, string nodeId)
    {
        foreach (Variant value in graph.Get("nodes").AsGodotArray())
        {
            var item = value.As<Resource>();
            if (item != null && Text(item, "id") == nodeId) return item;
        }
        return null;
    }

    public string[] validate_resource(Resource graph)
    {
        var errors = new List<string>();
        var nodesById = new Dictionary<string, Resource>(StringComparer.Ordinal);
        using var graphNodes = graph.Get("nodes").AsGodotArray();
        using var graphEdges = graph.Get("connections").AsGodotArray();
        foreach (Variant value in graphNodes)
        {
            var item = value.As<Resource>();
            string nodeId = item == null ? "" : Text(item, "id");
            if (item == null || nodeId.Length == 0 || !nodesById.TryAdd(nodeId, item))
                errors.Add("Graph node IDs must be present and unique.");
        }
        var adjacency = new Dictionary<string, List<string>>();
        var occupiedInputs = new HashSet<(string, string)>();
        foreach (Variant value in graphEdges)
        {
            var edge = value.As<Resource>();
            if (edge == null) { errors.Add("A graph connection refers to a missing node."); continue; }
            string from = Text(edge, "from_node"), to = Text(edge, "to_node");
            if (!nodesById.TryGetValue(from, out var source) || !nodesById.TryGetValue(to, out var destination))
            { errors.Add("A graph connection refers to a missing node."); continue; }
            string fromPort = Text(edge, "from_port"), toPort = Text(edge, "to_port");
            string sourceType = CompositeGraphNode.PortTypeFor(source, fromPort, true);
            string destinationType = CompositeGraphNode.PortTypeFor(destination, toPort, false);
            if (sourceType.Length == 0 || sourceType != destinationType)
            { errors.Add("A graph connection has incompatible port types."); continue; }
            if (!occupiedInputs.Add((to, toPort))) errors.Add("An input port can only have one connection.");
            if (!adjacency.TryGetValue(from, out var next)) adjacency[from] = next = new List<string>();
            next.Add(to);
        }
        var visiting = new HashSet<string>(); var visited = new HashSet<string>();
        bool Cycle(string current)
        {
            if (visiting.Contains(current)) return true;
            if (visited.Contains(current)) return false;
            visiting.Add(current);
            if (adjacency.TryGetValue(current, out var next)) foreach (string child in next) if (Cycle(child)) return true;
            visiting.Remove(current); visited.Add(current); return false;
        }
        foreach (string nodeId in nodesById.Keys) if (Cycle(nodeId)) { errors.Add("Ordinary graph cycles are not supported."); break; }
        string output = Text(graph, "output_node");
        var outputResource = nodesById.GetValueOrDefault(output);
        if (output.Length > 0 && (outputResource == null || Text(outputResource, "kind") != "Output")) errors.Add("Choose a valid Output node.");
        return errors.ToArray();
    }

    public string[] compile_errors_resource(Resource graph) => Compile(graph, outputOnly: false);
    internal string[] CompileOutput(Resource graph) => Compile(graph, outputOnly: true);

    private string[] Compile(Resource graph, bool outputOnly)
    {
        var errors = new List<string>(validate_resource(graph));
        string output = PreviewOutput(graph);
        if (output.Length == 0) errors.Add("The graph has no Output or Group Output node.");
        if (outputOnly && errors.Count > 0) return errors.ToArray();
        var ports = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var upstream = outputOnly ? new Dictionary<string, List<string>>(StringComparer.Ordinal) : null;
        using var edges = graph.Get("connections").AsGodotArray();
        foreach (Variant value in edges)
        {
            if (value.As<Resource>() is not { } edge) continue;
            string target = Text(edge, "to_node");
            if (!ports.TryGetValue(target, out var connected)) ports[target] = connected = new HashSet<string>(StringComparer.Ordinal);
            connected.Add(Text(edge, "to_port"));
            if (upstream != null)
            {
                if (!upstream.TryGetValue(target, out var inputs)) upstream[target] = inputs = new List<string>();
                inputs.Add(Text(edge, "from_node"));
            }
        }
        HashSet<string>? branch = null;
        if (upstream != null)
        {
            branch = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(output);
            while (pending.TryPop(out string? nodeId))
            {
                if (!branch.Add(nodeId) || !upstream.TryGetValue(nodeId, out var inputs)) continue;
                foreach (string source in inputs) pending.Push(source);
            }
        }
        using var nodes = graph.Get("nodes").AsGodotArray();
        foreach (Variant value in nodes)
        {
            var item = value.As<Resource>(); if (item == null) continue;
            string nodeId = Text(item, "id");
            if (branch == null || branch.Contains(nodeId))
                errors.AddRange(InputProblems(item, ports.GetValueOrDefault(nodeId)));
        }
        return errors.ToArray();
    }

    internal static IEnumerable<string> InputProblems(Resource graph, Resource node)
    {
        string nodeId = Text(node, "id");
        var connected = new HashSet<string>(StringComparer.Ordinal);
        using var edges = graph.Get("connections").AsGodotArray();
        foreach (Variant item in edges)
            if (item.As<Resource>() is { } edge && Text(edge, "to_node") == nodeId)
                connected.Add(Text(edge, "to_port"));
        return InputProblems(node, connected);
    }

    private static IEnumerable<string> InputProblems(Resource node, HashSet<string>? connected)
    {
        string kind = Text(node, "kind");
        bool Has(string port) => connected?.Contains(port) == true;
        if (kind == CompositeSurfaceNodes.Shadow && Has("shadow") == Has("shadow_mask"))
            yield return "Shadow Attenuation needs exactly one shadow image or shadow matte.";
        string[] required = kind == CompositeLinkedGroup.Output ? ["image"] : Required(kind);
        if ((kind is "Clean Plate" or "Patch Repair") && node is CompositeGraphNode repair &&
            !repair.settings.GetValueOrDefault(CompositeGraphNode.RepairEnabled, true).AsBool() &&
            !repair.parameter_tracks.ContainsKey(CompositeGraphNode.RepairEnabled))
            required = ["image"];
        if (kind == "Motion Blur")
        {
            using var settings = node.Get("settings").AsGodotDictionary();
            if (settings.GetValueOrDefault("blur_mode", 0).AsInt32() == 3) required = ["image", "motion"];
        }
        foreach (string port in required)
            if (!Has(port)) yield return $"Node '{kind}' is missing its '{port}' input.";
    }

    internal static string PreviewOutput(Resource graph)
    {
        string id = Text(graph, "output_node");
        if (id.Length > 0 || graph is not CompositeGraph native) return id;
        foreach (var item in native.nodes)
            if (item is CompositeGraphNode { kind: CompositeLinkedGroup.Output } node) return node.id;
        return "";
    }

    private static string[] Required(string kind) => CompositeWarpNodes.Contains(kind) ? CompositeWarpNodes.Required(kind) : CompositeSurfaceNodes.Contains(kind) ? CompositeSurfaceNodes.Required(kind) : CompositeMatteNodes.Contains(kind) ? CompositeMatteNodes.Inputs(kind) : CompositeDepthNodes.Contains(kind) ? CompositeDepthNodes.Inputs(kind) : CompositeChannelNodes.Contains(kind) ? CompositeChannelNodes.Required(kind) : kind switch
    {
        CompositeValueNodes.SelectImage => ["when_true", "when_false"],
        CompositeRgbNodes.Extract => ["image"],
        CompositeRgbNodes.Combine => ["rgb"],
        CompositeAlphaNodes.Premultiply => ["image"],
        CompositeAlphaNodes.Unpremultiply => ["associated"],
        "Over" or "Merge" or "Light Wrap" => new[] { "foreground", "background" },
        "Color Match" => new[] { "image", "reference" },
        "Deflicker" or "Deblock" or "Spatial Denoise" or "Frame Repair" or "Sharpen" or "Stuck Pixels" => new[] { "image" },
        CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode or "Color Grade" or "Color LUT" or "Alpha Extract" or "Blur" or "Glow" or "Grain" or "Vignette" or "Chromatic Aberration" or "Motion Blur" or "Temporal Denoise" or "Frame Blend" or "Temporal Smooth" or "Echo Trails" or "Frame Difference" or "Rolling Shutter" or "Lens Correction" or "Chroma Key" or "Luma Key" or "Output" => new[] { "image" },
        "Mask" or "Clean Plate" or "Patch Repair" => new[] { "image", "mask" },
        "Depth Compare" or "Depth of Field" => new[] { "image", "depth" },
        "Depth Range Matte" => new[] { "depth" },
        "Normal Matte" => new[] { "normals" },
        "Temporal Matte" => new[] { "mask" },
        "Object Matte" => new[] { "ids" },
        _ => Array.Empty<string>()
    };
}
