using Godot;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private enum FrameRepairMode { KeepSource, Nearest, Blend, AlignAndBlend, Transparent, Replace, Before, After }

    internal CompositeBuffer? RepairFrame(Resource document, Resource graph, double time, Settings settings,
        Func<double, CompositeBuffer?> sample, Func<CompositeBuffer?> replacement, bool uncertainty)
    {
        var mode = (FrameRepairMode)Math.Clamp(Value(settings, "mode", 0).AsInt32(), 0, 7);
        double fps = Number(document, "frame_rate");
        double first = Value(settings, "repair_start", 0.0).AsDouble();
        double last = Value(settings, "repair_end", first).AsDouble();
        if (mode == FrameRepairMode.KeepSource || !double.IsFinite(fps) || fps <= 0 ||
            !double.IsFinite(first) || !double.IsFinite(last)) return Unchanged();
        if (last < first) (first, last) = (last, first);
        // Ranges describe the centers of the first and last affected output frames.
        double halfFrame = .5 / fps;
        if (time < first - halfFrame + 1e-7 || time >= last + halfFrame - 1e-7) return Unchanged();
        if (mode == FrameRepairMode.Transparent)
        {
            if (uncertainty) return Confidence(document, null, time, true);
            var missing = Transparent(document, time);
            missing.InputInterpretation = "Frame marked missing";
            return missing;
        }
        if (mode == FrameRepairMode.Replace)
        {
            var manual = replacement();
            return manual?.image == null
                ? Fail(last_error.Length > 0 ? last_error : "Connect an image to the replacement input.")
                : uncertainty ? Confidence(document, manual, time, false) : RepairedFrame(manual, time, "replacement");
        }
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");
        var (clipStart, clipEnd, video) = TemporalClipBounds(document, graph, time, settings);
        double before = TemporalSampleTime(video, first, -Math.Clamp(Value(settings, "before_offset", 1).AsInt32(), 1, 120), fps);
        double after = TemporalSampleTime(video, last, Math.Clamp(Value(settings, "after_offset", 1).AsInt32(), 1, 120), fps);
        bool hasBefore = double.IsFinite(before) && before >= clipStart - 1e-7 && before < first;
        bool hasAfter = double.IsFinite(after) && after <= clipEnd + 1e-7 && after > last;
        _temporalDepth++;
        try
        {
            if (mode is FrameRepairMode.Before or FrameRepairMode.After or FrameRepairMode.Nearest)
            {
                bool useBefore = mode == FrameRepairMode.Before ||
                    (mode == FrameRepairMode.Nearest && hasBefore && (!hasAfter || time - before <= after - time));
                if (useBefore ? !hasBefore : !hasAfter)
                    return Fail("The chosen replacement frame is outside the clip. Change the range or use a manual replacement.");
                var neighbor = sample(useBefore ? Math.Max(clipStart, before) : Math.Min(clipEnd, after));
                if (mode == FrameRepairMode.Nearest && neighbor?.image == null && hasBefore && hasAfter &&
                    !CompositeSceneRenderHost.Pending(last_error))
                {
                    last_error = "";
                    neighbor = sample(useBefore ? Math.Min(clipEnd, after) : Math.Max(clipStart, before));
                }
                return neighbor?.image == null ? null : uncertainty ? Confidence(document, neighbor, time, false)
                    : RepairedFrame(neighbor, time, "neighbor");
            }
            if (!hasBefore || !hasAfter) return Fail("Interpolation needs an intact frame on each side of the repair range.");
            var left = sample(Math.Max(clipStart, before));
            if (left?.image is not { } leftFrame) return null;
            var right = sample(Math.Min(clipEnd, after));
            if (right?.image is not { } rightFrame) return null;
            if (leftFrame.GetSize() != rightFrame.GetSize())
                return Fail("Interpolation needs frames with matching dimensions.");
            if (after <= before) return Fail("Repair anchors must be distinct and in time order.");
            double fraction = (time - before) / (after - before);
            if (left.FootagePath.Length > 0 && right.FootagePath.Length > 0)
            {
                if (!CompositeFootageRelink.SameSource(left.FootagePath, right.FootagePath)) return Fail("Frame Repair cannot interpolate between different source clips.");
                if (double.IsFinite(left.FootageTime) && double.IsFinite(right.FootageTime))
                {
                    if (Math.Abs(left.FootageTime - right.FootageTime) < 1e-7)
                        return Fail("Both anchors decode to the same presentation frame. Move one anchor farther from the repair range.");
                    if (video != null)
                        fraction = (source_time_for_layer(video, time) - left.FootageTime) / (right.FootageTime - left.FootageTime);
                }
            }
            float mix = (float)Math.Clamp(fraction, 0, 1);
            if (mix <= 0 || mix >= 1)
            {
                var endpoint = mix <= 0 ? left : right;
                return uncertainty ? Confidence(document, endpoint, time, false) : RepairedFrame(endpoint, time, "neighbor");
            }
            using var convertedA = LinearRepairCopy(left, leftFrame);
            using var convertedB = LinearRepairCopy(right, rightFrame);
            var a = convertedA ?? leftFrame;
            var b = convertedB ?? rightFrame;
            double[]? motion = null;
            FootageLumaFrame? beforeProxy = null, afterProxy = null;
            int search = Math.Clamp(Value(settings, "motion_search", 24).AsInt32(), 4, 48);
            if (mode == FrameRepairMode.AlignAndBlend)
            {
                bool useModel = Value(settings, "dense_repair_motion", false).AsBool() &&
                    Value(settings, LearnedFlowPath, "").AsString().Length > 0 && !DraftTemporal(document);
                if (!useModel)
                {
                    beforeProxy = CompositeTemporalAlignment.Proxy(a);
                    afterProxy = CompositeTemporalAlignment.Proxy(b);
                    motion = CompositeTemporalAlignment.Match(beforeProxy, FootagePointTracker.Detect(beforeProxy, 20), afterProxy, search);
                }
            }
            float cut = Value(settings, "cut_threshold", .17f).AsSingle();
            cut = float.IsFinite(cut) ? Math.Clamp(cut, .03f, .35f) : .17f;
            float occlusion = Value(settings, "occlusion_threshold", 0f).AsSingle();
            occlusion = float.IsFinite(occlusion) ? Math.Clamp(occlusion, 0, 1) : 0;
            float blend = Coverage(Value(settings, "blend_strength", 1f).AsSingle());
            float weight = Mathf.Lerp(mix >= .5f ? 1 : 0, mix, blend);
            if (mode == FrameRepairMode.AlignAndBlend && Value(settings, "dense_repair_motion", false).AsBool())
            {
                bool draft = DraftTemporal(document);
                bool learned = !draft && Value(settings, LearnedFlowPath, "").AsString().Length > 0;
                CompositeDenseFlow.Field? forward, backward;
                if (learned)
                {
                    var solved = RequestLearnedFlow(a, b, settings);
                    if (solved == null)
                        return uncertainty && !CompositeSceneRenderHost.Pending(last_error)
                            ? FailedLearnedConfidence() : null;
                    forward = solved.Forward; backward = solved.Backward;
                }
                else
                {
                    if (beforeProxy == null || afterProxy == null) return Fail("Missing motion analysis rasters.");
                    forward = CompositeDenseFlow.Estimate(beforeProxy, afterProxy, motion, search, draft);
                    backward = CompositeDenseFlow.Estimate(afterProxy, beforeProxy,
                        motion == null ? null : FootagePlanarSolver.Inverse(motion), search, draft);
                }
                var pair = forward != null && backward != null ? CompositeDenseFlow.Between(forward, backward, mix) : null;
                if (pair == null || forward == null || !RepairFramesAgree(a, b, null, cut, forward.Map))
                    return uncertainty ? Confidence(document, left, time, true)
                        : Fail("Dense frame repair has insufficient consistent same-shot motion. Choose closer anchors or a single intact frame.");
                return DenseRepairFrames(document, left, a, b, pair, mix, weight, time, uncertainty, occlusion,
                    !draft && Value(settings, "native_flow_detail", false).AsBool(), learned);

                CompositeBuffer FailedLearnedConfidence()
                {
                    var warning = last_error;
                    last_error = "";
                    var result = Confidence(document, left, time, true);
                    result.InputInterpretation = warning;
                    return result;
                }
            }
            if (!RepairFramesAgree(a, b, motion, cut))
                return uncertainty ? Confidence(document, left, time, true)
                    : Fail("The repair anchors look like a cut. Choose a single intact neighbor or move the anchors.");
            if (mode == FrameRepairMode.AlignAndBlend && motion == null)
                return uncertainty ? Confidence(document, left, time, true)
                    : Fail("Frame Repair could not find reliable motion. Try Blend or choose an intact neighbor.");
            if (motion != null)
            {
                var corners = new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down };
                var anchors = corners.Select(corner =>
                    new FootagePlanarSolver.PointPair(corner, corner.Lerp(FootagePlanarSolver.Map(motion, corner), mix)));
                var middle = FootagePlanarSolver.Solve(anchors);
                var toLeft = middle is { } aligned ? FootagePlanarSolver.Inverse(aligned.Matrix) : null;
                if (toLeft == null) return uncertainty ? Confidence(document, left, time, true)
                    : Fail("Frame Repair could not construct the intermediate warp.");
                var size = a.GetSize();
                float local = Coverage(Value(settings, "local_motion", 0f).AsSingle());
                var residual = local > 0 && beforeProxy != null && afterProxy != null
                    ? CompositeTemporalAlignment.LocalResidual(beforeProxy, afterProxy, motion, mix, search, DraftTemporal(document)) : null;
                Func<Vector2, Vector2>? fieldFrom = residual == null ? null : uv => uv - residual(uv) * (mix * local);
                Func<Vector2, Vector2>? fieldTo = residual == null ? null : uv => uv + residual(uv) * ((1 - mix) * local);
                using var warpedA = _pixels.Transform(a, size, (Vector2)size / 2, 0, Vector2.One, Vector2.One / 2, false, toLeft, fieldFrom);
                using var warpedB = _pixels.Transform(b, size, (Vector2)size / 2, 0, Vector2.One, Vector2.One / 2,
                    false, FootagePlanarSolver.Multiply(motion, toLeft), fieldTo);
                if (uncertainty) return UncertaintyImage(document, left, warpedA, warpedB, time, occlusion);
                return BlendRepairFrames(left, warpedA, warpedB, weight, time, compensate: true, occlusion: occlusion);
            }
            if (uncertainty) return UncertaintyImage(document, left, a, b, time, occlusion);
            return BlendRepairFrames(left, a, b, weight, time, compensate: false, occlusion: occlusion);
        }
        finally { _temporalDepth--; }

        CompositeBuffer? Unchanged()
        {
            var source = sample(time);
            return uncertainty && source?.image != null ? Confidence(document, source, time, false) : source;
        }
    }

    private static CompositeBuffer Confidence(Resource document, CompositeBuffer? source, double time, bool unknown)
    {
        var size = source?.image?.GetSize() ?? Canvas(document);
        var bytes = new byte[checked(size.X * size.Y)];
        if (unknown) Array.Fill(bytes, (byte)255);
        return ConfidenceRaster(document, source, size, bytes, time);
    }

    private static CompositeBuffer UncertaintyImage(Resource document, CompositeBuffer source, Image a, Image b,
        double time, float tolerance)
    {
        var size = a.GetSize();
        var left = MemoryMarshal.Cast<byte, float>(TemporalPixels(a));
        var right = MemoryMarshal.Cast<byte, float>(TemporalPixels(b));
        byte[] data = new byte[checked(size.X * size.Y)];
        if (tolerance <= 0) tolerance = .14f;
        for (int p = 0; p < data.Length; p++)
        {
            int i = p * 4;
            float aAlpha = left[i + 3], bAlpha = right[i + 3];
            float difference = Math.Min(aAlpha, bAlpha) <= .00001f ? Math.Abs(aAlpha - bAlpha)
                : Mathf.SmoothStep(tolerance * .5f, tolerance * 2, AnchorDisagreement(left, right, i));
            data[p] = (byte)(255 * Coverage(difference));
        }
        return ConfidenceRaster(document, source, size, data, time);
    }

    private static CompositeBuffer ConfidenceRaster(Resource document, CompositeBuffer? source, Vector2I size, byte[] data, double time)
    {
        var result = Buffer(Image.CreateFromData(size.X, size.Y, false, Image.Format.L8, data), time, "frame repair confidence", document);
        result.channel_layout = "mask_coverage";
        if (source != null)
        {
            result.coordinate_domain = source.coordinate_domain;
            result.pixel_aspect_ratio = source.pixel_aspect_ratio;
        }
        result.InputInterpretation = "Brighter regions show conflicting anchors, uncertain alignment, or missing coverage.";
        return result;
    }

    private static float AnchorDisagreement(ReadOnlySpan<float> left, ReadOnlySpan<float> right, int i)
    {
        float difference = Math.Abs(left[i] - right[i]) + Math.Abs(left[i + 1] - right[i + 1]) +
            Math.Abs(left[i + 2] - right[i + 2]);
        float radiance = Math.Max(1, Math.Max(Math.Abs(DenoiseLuma(left, i)), Math.Abs(DenoiseLuma(right, i))));
        return difference / (3 * radiance);
    }

    private Image? LinearRepairCopy(CompositeBuffer source, Image frame) =>
        StraightLinearCopy(source, frame, forceFloat: true);

    private static bool RepairFramesAgree(Image a, Image b, double[]? motion, float threshold,
        Func<Vector2, Vector2>? field = null)
    {
        int inBounds = 0;
        double delta = 0, coverage = 0;
        int width = a.GetWidth(), height = a.GetHeight();
        const int samples = 28;
        for (int y = 0; y < samples; y++)
        for (int x = 0; x < samples; x++)
        {
            var point = new Vector2((x + .5f) / samples, (y + .5f) / samples);
            var match = field != null ? field(point) : motion == null ? point : FootagePlanarSolver.Map(motion, point);
            if (!match.IsFinite() || match.X < 0 || match.Y < 0 || match.X >= 1 || match.Y >= 1) continue;
            inBounds++;
            var first = a.GetPixel((int)(point.X * width), (int)(point.Y * height));
            var second = b.GetPixel((int)(match.X * width), (int)(match.Y * height));
            float alphaA = float.IsFinite(first.A) ? Math.Clamp(first.A, 0, 1) : 0;
            float alphaB = float.IsFinite(second.A) ? Math.Clamp(second.A, 0, 1) : 0;
            float alpha = Math.Min(alphaA, alphaB);
            float visible = Math.Max(alphaA, alphaB);
            float difference = (Math.Abs(first.R - second.R) + Math.Abs(first.G - second.G) +
                Math.Abs(first.B - second.B)) / 3;
            if (visible <= .00001f) continue;
            coverage += visible;
            delta += Math.Abs(alphaA - alphaB);
            if (alpha > .00001f && float.IsFinite(difference))
                delta += alpha * difference / Math.Max(1, Math.Max(first.Luminance, second.Luminance));
        }
        return inBounds >= samples * samples / 2 && (coverage <= .00001 || delta / coverage <= threshold);
    }

    private static CompositeBuffer RepairedFrame(CompositeBuffer source, double time, string label)
    {
        var result = source.WithImage(source.image);
        result.frame_time = time;
        result.FootageTime = double.NaN;
        result.source_identity = "frame_repair:" + label + ":" + source.source_identity;
        result.InputInterpretation = label == "neighbor" ? "Frame repair · reused a neighboring observation"
            : label == "replacement" ? "Frame repair · manually supplied image" : "Frame repair · synthesized intermediate";
        return result;
    }

    private static CompositeBuffer BlendRepairFrames(CompositeBuffer source, Image before, Image after, float mix, double time,
        bool compensate, float occlusion)
    {
        var size = before.GetSize();
        var bytes = TemporalPixels(before);
        var pixels = MemoryMarshal.Cast<byte, float>(bytes);
        var next = MemoryMarshal.Cast<byte, float>(TemporalPixels(after));
        int uncertain = 0, compared = 0;
        for (int i = 0; i < size.X * size.Y * 4; i += 4)
        {
            float from = pixels[i + 3], to = next[i + 3];
            // A warped frame can uncover a border that is still available in the other anchor.
            float weight = compensate && from <= .00001f && to > .00001f ? 1 :
                compensate && to <= .00001f && from > .00001f ? 0 : mix;
            if (occlusion > 0 && Math.Min(from, to) > .00001f)
            {
                compared++;
                float disagreement = AnchorDisagreement(pixels, next, i);
                if (disagreement > occlusion)
                {
                    uncertain++;
                    float nearest = mix >= .5f ? 1 : 0;
                    weight = Mathf.Lerp(mix, nearest, Mathf.SmoothStep(occlusion, occlusion * 2, disagreement));
                }
            }
            from *= 1 - weight;
            to *= weight;
            float alpha = from + to;
            for (int channel = 0; channel < 3; channel++)
                pixels[i + channel] = alpha > .00001f ? (pixels[i + channel] * from + next[i + channel] * to) / alpha : 0;
            pixels[i + 3] = alpha;
        }
        var result = RepairedFrame(source, time, "interpolated");
        result.image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        if (compared > 0)
            result.InputInterpretation += $" · anchor disagreement in {uncertain / (double)compared:P1} of overlapping pixels";
        return result;
    }
}
