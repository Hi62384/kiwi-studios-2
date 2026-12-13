using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private void VerifyMatteGraphRouting()
    {
        using var document = new CompositingDocument { duration = 1, frame_rate = 4, canvas_size = new Vector2I(8, 8) };
        var plate = Add(document, CompositeLayer.Kind.Solid, "Test plate", Colors.White);
        using var graph = new CompositeGraph();
        CompositeGraphNode Node(string kind, Settings? values = null)
        {
            var n = new CompositeGraphNode { kind = kind, settings = values ?? new Settings() };
            graph.nodes.Add(n); return n;
        }
        CompositeGraphConnection Wire(CompositeGraphNode from, string port, CompositeGraphNode to, string input)
        {
            var w = new CompositeGraphConnection { from_node = from.id, from_port = port, to_node = to.id, to_port = input };
            graph.connections.Add(w); return w;
        }
        var source = Node("Layer Source", new Settings { ["layer_id"] = plate.id });
        var retime = Node(CompositingEvaluator.RetimeNode, new Settings { ["mode"] = 0, ["offset"] = .5d });
        var delay = Node(CompositingEvaluator.FrameDelayNode, new Settings { ["frames"] = 1 });
        var reframe = Node(CompositeWarpNodes.Reframe, new Settings { ["fit"] = 2 });
        var grade = Node("Color Grade");
        var sink = Node("Output");
        graph.output_node = sink.id;
        var first = Wire(source, "image", retime, "image");
        var second = Wire(retime, "image", delay, "image");
        var third = Wire(delay, "image", reframe, "image");
        Wire(reframe, "image", grade, "image");
        var output = Wire(grade, "output", sink, "image");
        var plan = CompositeMatteGraphRoute.Trace(graph, plate.id, out string error);
        Check(plan != null && plan.Stages.Select(n => n.kind).SequenceEqual(new[]
            { CompositingEvaluator.RetimeNode, CompositingEvaluator.FrameDelayNode, CompositeWarpNodes.Reframe }),
            "Automatic matte routing traces a compatible source, retiming and spatial chain in order");
        Check(CompositeMatteGraphRoute.Trace(graph, "wrong-layer", out _) == null,
            "Automatic matte routing refuses a different footage source");
        if (plan == null) return;
        // A simple authored mask gives a deterministic temporal fixture without a decoder.
        var matteLayer = Add(document, CompositeLayer.Kind.Mask, "Animated matte");
        using var shape = CompositeRoto.NewShape("Coverage");
        var points = new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down };
        CompositeRoto.SetPose(shape, CompositeRoto.At(shape, 0) with { Points = points, Opacity = .15f }, 0, insertKey: true);
        CompositeRoto.SetPose(shape, CompositeRoto.At(shape, 0) with { Points = points, Opacity = .35f }, .5, insertKey: true);
        CompositeRoto.SetPose(shape, CompositeRoto.At(shape, 0) with { Points = points, Opacity = .85f }, .75, insertKey: true);
        matteLayer.settings[CompositeRoto.Property] = new Godot.Collections.Array { shape };
        var raw = Node("Roto Matte", new Settings { ["layer_id"] = matteLayer.id, [CompositingEvaluator.RawRotoPort] = true });
        // A pre-existing matte output consumer must not be hijacked.
        var occupied = Wire(raw, "mask", retime, "mask");
        Check(CompositeMatteGraphRoute.Trace(graph, plate.id, out _) == null,
            "Automatic routing never overwrites an occupied matte input");
        graph.connections.Remove(occupied);
        var apply = CompositeMatteGraphRoute.Apply(graph, plan, raw);
        Check(graph.validate().Length == 0 && first.from_node == source.id && second.from_node == retime.id &&
            third.from_node == delay.id && output.from_node == apply.id &&
            graph.connections.OfType<CompositeGraphConnection>().Count(w => w.to_port == "mask") == 4,
            "Auto-route preserves the original image chain and wires companion mask ports and the final alpha multiply");
        using var evaluator = new CompositingEvaluator();
        using var atQuarter = evaluator.evaluate_graph(document, graph, .25, true);
        using var atHalf = evaluator.evaluate_graph(document, graph, .5, true);
        using var atStart = evaluator.evaluate_graph(document, graph, 0, true);
        Check(atQuarter?.image != null && atHalf?.image != null && atStart?.image != null &&
            Math.Abs(atQuarter.image.GetPixel(4, 4).A - .35f) < .04f &&
            Math.Abs(atHalf.image.GetPixel(4, 4).A - .85f) < .04f && atStart.image.GetPixel(4, 4).A < .01f,
            "A routed matte follows actual retiming and transparent frame-delay preroll in the composited output");
        var unsafeNode = Node("Over");
        Wire(apply, "image", unsafeNode, "foreground");
        Wire(source, "image", unsafeNode, "background");
        output.from_node = unsafeNode.id;
        Check(CompositeMatteGraphRoute.Trace(graph, plate.id, out _) == null,
            "Arbitrary image-combining graphs are left for explicit artist routing");
    }
}
