using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private void VerifyDenseTemporalFlow()
    {
        VerifyNativeFlowDetail();
        const int width = 100, height = 72;
        var size = new Vector2(width, height);
        var rng = new Random(731);
        var data = new byte[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++) data[y * width + x] = (byte)rng.Next(35, 220);
        // Add spatial coherence so both the coarse and fine levels contain
        // texture rather than only independently random sensor noise.
        var texture = (byte[])data.Clone();
        for (int y = 1; y < height - 1; y++)
        for (int x = 1; x < width - 1; x++)
        {
            int i = y * width + x;
            data[i] = (byte)((texture[i] * 4 + texture[i - 1] + texture[i + 1] + texture[i - width] + texture[i + width]) / 8);
        }
        var moved = new byte[data.Length];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int sx = x < 50 ? x - 6 : x, sy = x < 50 ? y : y + 5;
            if (sx >= 0 && sx < width && sy >= 0 && sy < height && (sx < 50) == (x < 50))
                moved[y * width + x] = data[sy * width + sx];
        }
        // The object is absent in a textured area of the neighbor.
        for (int y = 25; y < 47; y++)
        for (int x = 61; x < 83; x++) moved[y * width + x] = 0;
        var before = new FootageLumaFrame(width, height, data);
        var after = new FootageLumaFrame(width, height, moved);
        var field = CompositeDenseFlow.Estimate(before, after, null, 12, false);
        Vector2 Delta(int x, int y)
        {
            var uv = (new Vector2(x, y) + Vector2.One * .5f) / size;
            return field == null ? new Vector2(float.NaN, float.NaN) : (field.Map(uv) - uv) * size;
        }
        var left = Delta(22, 34);
        var right = Delta(86, 18);
        var hidden = Delta(72, 39);
        Check(field != null && left.IsFinite() && right.IsFinite() &&
            left.DistanceTo(new Vector2(6, 0)) < 1.6f && right.DistanceTo(new Vector2(0, -5)) < 1.6f,
            $"Dense local compensation independently follows two moving image regions ({left}, {right})");
        Check(!hidden.IsFinite(), "Dense local correspondence rejects an occluded textured region");
        Check(CompositeDenseFlow.Estimate(before, new FootageLumaFrame(width, height, new byte[data.Length]), null, 12, false) == null,
            "A missing image does not produce an invented flow map");
        var reverse = CompositeDenseFlow.Estimate(after, before, null, 12, false);
        var middle = field != null && reverse != null ? CompositeDenseFlow.Between(field, reverse, .5f) : null;
        var middleLeft = (new Vector2(25, 34) + Vector2.One * .5f) / size;
        Vector2 aLeft = default, bLeft = default;
        bool leftMapped = middle != null && middle.TryMap(middleLeft, out aLeft, out bLeft);
        Check(leftMapped && ((aLeft - middleLeft) * size).DistanceTo(new Vector2(-3, 0)) < 1.6f &&
            ((bLeft - middleLeft) * size).DistanceTo(new Vector2(3, 0)) < 1.6f,
            "Bidirectional interpolation maps both anchors into a shared intermediate coordinate system");
        var middleRight = (new Vector2(86, 18) + Vector2.One * .5f) / size;
        Vector2 aRight = default, bRight = default;
        bool rightMapped = middle != null && middle.TryMap(middleRight, out aRight, out bRight);
        Check(rightMapped && ((aRight - middleRight) * size).DistanceTo(new Vector2(0, 2.5f)) < 1.6f &&
            ((bRight - middleRight) * size).DistanceTo(new Vector2(0, -2.5f)) < 1.6f,
            "Intermediate interpolation keeps distinct object motion rather than using one global warp");
        Check(middle != null && !middle.TryMap((new Vector2(72, 37) + Vector2.One * .5f) / size, out _, out _),
            "A missing textured region remains uncertain in the intermediate field");

        // Verify the actual temporal denoise consumer, not just the map.
        using var document = new CompositingDocument { canvas_size = new Vector2I(width, height), duration = 1, frame_rate = 4 };
        using var evaluator = new CompositingEvaluator();
        using var graph = new CompositeGraph();
        using var noisy = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
        using var neighbor = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int p = y * width + x;
            float a = data[p] / 255f + .045f, b = moved[p] / 255f;
            noisy.SetPixel(x, y, new Color(a, a, a, 1));
            neighbor.SetPixel(x, y, new Color(b, b, b, 1));
        }
        using var reference = new CompositeBuffer { image = noisy };
        using var prior = new CompositeBuffer { image = neighbor };
        using var settings = new Settings
        {
            ["align_mode"] = 3, ["align_search"] = 12, ["radius"] = 1, ["temporal_direction"] = 1,
            ["strength"] = 1f, ["motion"] = .25f, ["cut"] = .4f
        };
        var result = evaluator.Denoise(document, graph, .5, settings, time => time < .49 ? prior : reference);
        using var ownedResult = result != reference && result != prior ? result : null;
        var rendered = result?.image;
        float error = 0, sourceError = 0;
        int samples = 0;
        for (int y = 15; y < 50; y++)
        for (int x = 15; x < 36; x++)
        {
            float clean = data[y * width + x] / 255f;
            error += Math.Abs((rendered?.GetPixel(x, y).R ?? 1) - clean);
            sourceError += Math.Abs(noisy.GetPixel(x, y).R - clean);
            samples++;
        }
        Check(samples > 0 && error < sourceError * .85f && rendered!.GetPixel(22, 34).A > .99f,
            $"Dense-motion denoise reduces aligned moving-region error without losing alpha ({error / samples:F4} vs {sourceError / samples:F4})");
        Check(rendered != null && Math.Abs(rendered.GetPixel(72, 39).R - noisy.GetPixel(72, 39).R) < .001f,
            "Occluded regions retain the current sample instead of averaging missing content");
        if (ownedResult != null) rendered?.Dispose();

        using var intact = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float v = data[y * width + x] / 255f;
            intact.SetPixel(x, y, new Color(v, v, v, 1));
        }
        using var anchorA = new CompositeBuffer { image = intact };
        using var anchorB = new CompositeBuffer { image = neighbor };
        using var repairSettings = new Settings
        {
            ["mode"] = 3, ["repair_start"] = .5d, ["repair_end"] = .5d,
            ["dense_repair_motion"] = true, ["motion_search"] = 12, ["cut_threshold"] = .25f
        };
        CompositeBuffer Sample(double t) => t < .5 ? anchorA : anchorB;
        using var repaired = evaluator.RepairFrame(document, graph, .5, repairSettings, Sample, () => null, false);
        using var confidenceImage = evaluator.RepairFrame(document, graph, .5, repairSettings, Sample, () => null, true);
        var repairedImage = repaired?.image;
        var confidenceRaster = confidenceImage?.image;
        float alignedError = 0, crossfadeError = 0;
        int count = 0;
        for (int y = 16; y < 50; y++)
        for (int x = 17; x < 36; x++)
        {
            float wanted = data[y * width + x - 3] / 255f;
            alignedError += Math.Abs((repairedImage?.GetPixel(x, y).R ?? 1) - wanted);
            crossfadeError += Math.Abs((intact.GetPixel(x, y).R + neighbor.GetPixel(x, y).R) * .5f - wanted);
            count++;
        }
        Check(repairedImage != null && alignedError < crossfadeError * .85f && repairedImage.GetPixel(25, 34).A > .99f,
            $"Dense frame repair reduces moving-region interpolation error ({alignedError / count:F4} vs {crossfadeError / count:F4})");
        Check(confidenceRaster != null && confidenceRaster.GetPixel(72, 37).R > .9f &&
            repairedImage != null && Math.Abs(repairedImage.GetPixel(72, 37).R - neighbor.GetPixel(72, 37).R) < .001f,
            "Dense frame repair marks disocclusion and uses a recorded anchor instead of blending unrelated pixels");
        repairSettings["native_flow_detail"] = true;
        using var detailed = evaluator.RepairFrame(document, graph, .5, repairSettings, Sample, () => null, false);
        using var detailedConfidence = evaluator.RepairFrame(document, graph, .5, repairSettings, Sample, () => null, true);
        Check(detailed?.image != null && detailed.image.GetPixel(25, 34).A > .99f &&
            detailed.InputInterpretation.Contains("native-resolution refinement") &&
            detailedConfidence?.image?.GetPixel(72, 37).R > .9f &&
            Math.Abs(detailed.image.GetPixel(72, 37).R - neighbor.GetPixel(72, 37).R) < .001f,
            "Native-resolution refinement is used by the actual repair consumer without overriding unknown-region fallback");
    }

    private void VerifyNativeFlowDetail()
    {
        const int width = 96, height = 72;
        var size = new Vector2(width, height);
        var wanted = new Vector2(2.2f, -1.3f);
        var coarse = new Vector2(1f, -.5f);
        var first = new byte[width * height];
        var second = new byte[first.Length];
        static byte Signal(float x, float y) => (byte)Mathf.RoundToInt(255 * (.50f + .16f * MathF.Sin(.48f * x + .19f * y) +
            .16f * MathF.Cos(.17f * x - .58f * y) + .08f * MathF.Sin(.8f * x + .73f * y)));
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            first[y * width + x] = Signal(x, y);
            second[y * width + x] = Signal(x - wanted.X, y - wanted.Y);
        }
        var a = new FootageLumaFrame(width, height, first);
        var b = new FootageLumaFrame(width, height, second);
        var center = new Vector2(43.5f, 32.5f) / size;
        var from = center - coarse * .5f / size;
        var to = center + coarse * .5f / size;
        bool accepted = CompositeNativeFlowRefinement.Refine(a, b, .5f, ref from, ref to);
        Check(accepted && ((to - from) * size).DistanceTo(wanted) < .35f &&
            ((from + to) * .5f).DistanceTo(center) < .00001f,
            "Native-resolution optical-flow refinement recovers subpixel motion without shifting the intermediate sampling center");
        var flat = new FootageLumaFrame(width, height, new byte[first.Length]);
        var oldFrom = from; var oldTo = to;
        Check(!CompositeNativeFlowRefinement.Refine(flat, flat, .5f, ref from, ref to) &&
            from == oldFrom && to == oldTo,
            "Textureless patches cannot invent a native-resolution motion refinement");
        from = new Vector2(.001f, .001f); to = from;
        Check(!CompositeNativeFlowRefinement.Refine(a, b, .5f, ref from, ref to),
            "Subpixel refinement rejects unsupported boundary neighborhoods");
    }
}
