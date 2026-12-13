using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

// Automatic wiring is deliberately limited to a traceable image chain.
// Arbitrary compositing, nested groups, and occupied auxiliary matte ports
// are not silently interpreted as geometry-preserving transforms.
internal static class CompositeMatteGraphRoute
{
    internal sealed record Plan(CompositeGraphNode Output, CompositeGraphConnection ImageWire, CompositeGraphNode[] Stages);

    private static bool Companion(string kind) => CompositeWarpNodes.SupportsMask(kind) ||
        kind is CompositingEvaluator.RetimeNode or CompositingEvaluator.FrameDelayNode;

    private static bool PreservesCoordinates(string kind) => kind is "Color Grade" or "Color Match" or "Color LUT" or
        "Grain" or "Vignette" or "Sharpen" or "Deblock" or "Spatial Denoise" or "Mask" or "Chroma Key" or "Luma Key";

    internal static Plan? Trace(CompositeGraph graph, string videoId, out string error)
    {
        error = "";
        if (graph.validate().Length > 0 || graph.node(graph.output_node) is not CompositeGraphNode { kind: "Output" } output)
        { error = "Complete the graph's valid Output connection first."; return null; }
        var wires = graph.connections.OfType<CompositeGraphConnection>().ToArray();
        CompositeGraphConnection? ImageInput(string id) =>
            wires.FirstOrDefault(w => w.to_node == id && w.to_port == "image");
        var outputWire = ImageInput(output.id);
        if (outputWire == null) { error = "The processing graph has no image at its output."; return null; }
        var stages = new List<CompositeGraphNode>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var currentWire = outputWire;
        while (graph.node(currentWire.from_node) is CompositeGraphNode node)
        {
            if (!seen.Add(node.id)) { error = "The processing graph contains a cycle."; return null; }
            if (CompositeGraphNode.PortTypeFor(node, currentWire.from_port, true) != "image")
            { error = "The processing graph's image path is not a standard image connection."; return null; }
            if (node.kind == "Layer Source")
            {
                if (node.settings.GetValueOrDefault("layer_id", "").AsString() != videoId ||
                    node.parameter_tracks.ContainsKey("layer_id"))
                { error = "The output is not derived from a fixed source of the selected footage."; return null; }
                stages.Reverse();
                return new Plan(output, outputWire, stages.ToArray());
            }
            if (Companion(node.kind))
            {
                if (wires.Any(w => w.to_node == node.id && w.to_port == "mask" ||
                    w.from_node == node.id && w.from_port == "mask"))
                { error = node.kind + " already uses its companion matte port. Route the new mask manually."; return null; }
                stages.Add(node);
            }
            else if (!PreservesCoordinates(node.kind))
            { error = node.kind + " may change or combine the subject unpredictably. Route its matte manually."; return null; }
            if (ImageInput(node.id) is not { } input)
            { error = "The processing graph has a disconnected image input."; return null; }
            currentWire = input;
        }
        error = "The processing graph has a missing source.";
        return null;
    }

    internal static CompositeGraphNode Apply(CompositeGraph graph, Plan plan, CompositeGraphNode raw)
    {
        // The caller traces before editing and owns the single undo checkpoint.
        // Validate all companion ports before changing any wire.
        if (!graph.nodes.Contains(raw) || raw.kind != "Roto Matte" ||
            !graph.connections.Contains(plan.ImageWire) ||
            plan.Stages.Any(node => CompositeGraphNode.PortTypeFor(node, "mask", false) != "mask" ||
                CompositeGraphNode.PortTypeFor(node, "mask", true) != "mask"))
            throw new InvalidOperationException("The matte route no longer matches the processing graph.");
        void Wire(string from, string output, string to, string input) => graph.connections.Add(
            new CompositeGraphConnection { from_node = from, from_port = output, to_node = to, to_port = input });
        string matte = raw.id;
        foreach (var stage in plan.Stages)
        {
            Wire(matte, "mask", stage.id, "mask");
            matte = stage.id;
        }
        var apply = new CompositeGraphNode
        {
            kind = "Mask",
            position = plan.Output.position + new Vector2(-190, 160),
            // A source-space painted proxy may be lower resolution than the
            // decoded plate, but both have the same normalized coordinates.
            settings = new Settings { ["fit_mask"] = true, ["replace_alpha"] = false }
        };
        graph.nodes.Add(apply);
        Wire(plan.ImageWire.from_node, plan.ImageWire.from_port, apply.id, "image");
        Wire(matte, "mask", apply.id, "mask");
        // Only the final output image connection is redirected. All previous
        // image branches, keyframes and existing masks remain untouched.
        plan.ImageWire.from_node = apply.id;
        plan.ImageWire.from_port = "image";
        return apply;
    }
}
