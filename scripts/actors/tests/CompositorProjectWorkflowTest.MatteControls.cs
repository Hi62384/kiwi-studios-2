using System;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private void VerifyMatteControls()
    {
        using var document = new CompositingDocument { canvas_size = new Vector2I(8, 8), duration = 1 };
        using var evaluator = new CompositingEvaluator();
        using var graph = new CompositeGraph();
        CompositeGraphNode Node(string kind, Settings? values = null)
        {
            var node = new CompositeGraphNode { kind = kind, settings = values ?? new Settings() };
            graph.nodes.Add(node);
            return node;
        }
        void Wire(CompositeGraphNode from, string output, CompositeGraphNode to, string input) =>
            graph.connections.Add(new CompositeGraphConnection { from_node = from.id, from_port = output, to_node = to.id, to_port = input });
        var a = Node("Solid Color", new Settings { ["color"] = new Color(1, 1, 1, .25f) });
        var b = Node("Solid Color", new Settings { ["color"] = new Color(1, 1, 1, .75f) });
        var alphaA = Node("Alpha Extract");
        var alphaB = Node("Alpha Extract");
        Wire(a, "image", alphaA, "image");
        Wire(b, "image", alphaB, "image");
        var combine = Node("Matte Combine", new Settings { ["operation"] = 8, ["mix"] = .5f });
        Wire(alphaA, "mask", combine, "mask");
        Wire(alphaB, "mask", combine, "matte_b");
        var refine = Node("Matte Refine", new Settings { ["operation"] = 5, ["gamma"] = 2f });
        Wire(alphaA, "mask", refine, "mask");
        var transform = Node("Matte Transform");
        Wire(alphaA, "mask", transform, "mask");
        var apply = Node("Mask");
        Wire(a, "image", apply, "image");
        Wire(transform, "mask", apply, "mask");
        var sink = Node("Output");
        Wire(apply, "image", sink, "image");
        graph.output_node = sink.id;

        float Pixel(CompositeGraphNode node, int x = 3, int y = 3)
        {
            using var rendered = evaluator.evaluate_node_output(document, graph, node.id, 0);
            return rendered?.image?.GetPixel(x, y).R ?? float.NaN;
        }
        bool Near(float value, float expected) => float.IsFinite(value) && Math.Abs(value - expected) < .002f;
        Check(Near(Pixel(combine), .53125f), "Matte Combine mixes alpha-over coverage without double-applying alpha");
        combine.settings["mix"] = 0f;
        Check(Near(Pixel(combine), .25f), "Matte Combine mix changes invalidate cached pixels");
        combine.settings["mix"] = 1f;
        combine.settings["operation"] = 7;
        Check(Near(Pixel(combine), .0625f), "Matte Combine alpha erase retains fractional coverage");
        Check(Near(Pixel(refine), .5f), "Matte Levels gamma remaps fractional coverage");
        refine.settings["gamma"] = 1f;
        Check(Near(Pixel(refine), .25f), "Matte Levels neutral gamma restores the original coverage");
        refine.settings["operation"] = 6;
        Check(Near(Pixel(refine), .15625f), "Smooth Levels applies the cubic coverage ramp");
        refine.settings["operation"] = 5;
        refine.settings["black"] = .3f;
        refine.settings["white"] = .3f;
        Check(Near(Pixel(refine), 0f), "Equal Matte Levels bounds form a finite hard threshold");
        refine.settings["operation"] = 1;
        refine.settings["radius"] = 2;
        refine.settings["preserve_edges"] = false;
        Check(Near(Pixel(refine, 0, 0), .09f), "Matte feather has the expected transparent-frame boundary");
        refine.settings["preserve_edges"] = true;
        refine.settings["feather_passes"] = 3;
        Check(Near(Pixel(refine, 0, 0), .25f) && Near(Pixel(refine), .25f),
            "Repeated feather passes preserve constant coverage at the frame boundary");
        refine.settings["operation"] = 3;
        Check(Near(Pixel(refine, 0, 0), .25f), "Preserve edges prevents unwanted boundary erosion");
        refine.settings["preserve_edges"] = false;
        Check(Near(Pixel(refine, 0, 0), 0) && Near(Pixel(refine), .25f),
            "Contract keeps legacy zero-coverage borders when edge preservation is disabled");

        transform.settings["scale_x"] = .5f;
        transform.settings["scale_y"] = .5f;
        transform.settings["pivot_x"] = 0f;
        transform.settings["pivot_y"] = 0f;
        Check(Near(Pixel(transform, 1, 1), .25f) && Near(Pixel(transform, 5, 5), 0),
            "Matte Transform scales around the explicitly authored pivot");
        transform.settings["pivot_x"] = .5f;
        transform.settings["pivot_y"] = .5f;
        Check(Near(Pixel(transform, 1, 1), 0) && Near(Pixel(transform, 5, 5), .25f),
            "Moving the pivot updates the transformed matte at the same playhead");
        transform.settings["extend_edges"] = true;
        Check(Near(Pixel(transform, 1, 1), .25f), "Matte Transform can extend source-edge coverage beyond its bounds");
        transform.settings["extend_edges"] = false;
        transform.settings["scale_x"] = 1f;
        transform.settings["scale_y"] = 1f;
        transform.settings["offset_x"] = .25f;
        transform.settings["sampling"] = 0;
        Check(Near(Pixel(transform, 0, 3), .1875f), "Matte Transform bilinear sampling preserves fractional shifted edges");
        transform.settings["sampling"] = 1;
        Check(Near(Pixel(transform, 0, 3), .25f), "Matte Transform nearest sampling preserves the original pixel values");
        using var first = evaluator.evaluate_graph(document, graph, 0, false);
        int hits = evaluator.graph_cache_hits;
        using var cached = evaluator.evaluate_graph(document, graph, 0, false);
        Check(first?.image != null && cached?.image != null && evaluator.graph_cache_hits == hits + 1,
            "Unchanged matte graph evaluation reuses the cached output");
    }

    private void VerifyTemporalReferenceAgreement()
    {
        byte[] Reference(Vector4 pixel)
        {
            var bytes = new byte[16];
            System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Vector4>(bytes)[0] = pixel;
            return bytes;
        }
        Vector4 Read(byte[] bytes) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Vector4>(bytes)[0];
        var background = new Vector4(2, .25f, .12f, 1);
        var alternate = new Vector4(2.04f, .26f, .11f, 1);
        var foreground = new Vector4(.03f, 1f, .9f, 1);
        var other = new Vector4(.75f, .8f, .15f, 1);
        var size = Vector2I.One;
        var accepted = Read(CompositingEvaluator.SelectTemporalColors(
            new[] { Reference(background), Reference(alternate), Reference(foreground) }, size, 3, .1f));
        Check(accepted == background || accepted == alternate,
            "Temporal clean plate chooses an observed HDR background over an obstructing foreground");
        var rejected = Read(CompositingEvaluator.SelectTemporalColors(
            new[] { Reference(background), Reference(foreground), Reference(other) }, size, 3, .1f));
        Check(rejected.W == 0, "Temporal clean plate reports a gap when no reference majority agrees");
        var mask = Reference(Vector4.Zero);
        var visible = Read(CompositingEvaluator.SelectTemporalColors(
            new[] { Reference(background), mask, Reference(alternate), mask, mask }, size, 2, .1f));
        Check(visible == background || visible == alternate,
            "Temporal clean plate finds agreement among unmasked reference observations only");
        var noConsensus = Read(CompositingEvaluator.SelectTemporalColors(
            new[] { Reference(background), mask, Reference(foreground) }, size, 2, .1f));
        Check(noConsensus.W == 0, "Two conflicting unoccluded observations remain unresolved rather than fabricating a patch");
        var four = new[] { Reference(background), Reference(foreground), Reference(alternate), Reference(other) };
        Check(Read(CompositingEvaluator.SelectTemporalColors(four, size, 3, .1f)).W == 0,
            "Unidentified conflicting references do not gain a majority");
        var excluded = Read(CompositingEvaluator.SelectTemporalColors(four, size, 3, .1f, 1, new[] { 1f }));
        Check(excluded == background || excluded == alternate,
            "An authored target obstruction is excluded from its own presentation frame");
        Check(Read(CompositingEvaluator.SelectTemporalColors(four, size, 3, .1f, 1, new[] { 0f })).W == 0,
            "Current-frame rejection does not discard observations outside the repair matte");
        var three = new[] { Reference(background), Reference(foreground), Reference(alternate) };
        var twoClean = Read(CompositingEvaluator.SelectTemporalColors(three, size, 3, .1f, 1, new[] { 1f }));
        Check(twoClean == background || twoClean == alternate,
            "Two independent agreeing donors suffice when the third is the known obstruction");
        Check(Read(CompositingEvaluator.SelectTemporalColors(new[] { Reference(background), Reference(foreground), mask },
            size, 3, .1f, 1, new[] { 1f })).W == 0,
            "Rejecting a target obstruction never permits single-observation repair");
        Check(Read(CompositingEvaluator.SelectTemporalColors(four, size, 3, 0f, 1, new[] { 1f })) ==
            Read(CompositingEvaluator.SelectTemporalColors(four, size, 3, 0f)),
            "Zero reference agreement retains legacy medoid behavior");
        var legacy = Read(CompositingEvaluator.SelectTemporalColors(
            new[] { Reference(background), Reference(foreground), Reference(other) }, size, 3, 0f));
        Check(legacy.W == 1, "Disabling reference agreement preserves manual medoid selection");
    }
}
