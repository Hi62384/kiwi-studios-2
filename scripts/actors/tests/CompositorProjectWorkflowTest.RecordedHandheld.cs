using Godot;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private async Task VerifyRecordedHandheld(CompositingEvaluator evaluator, string path, string label,
        float backgroundHeight)
    {
        using var media = ActorVideo.info(path);
        double fps = media.GetValueOrDefault("fps", 30.0).AsDouble();
        double duration = media.GetValueOrDefault("duration", 0.0).AsDouble();
        var sourceSize = CompositeFootageGeometry.Read(media).Size;
        var proxy = CompositeFootageGeometry.Fit(sourceSize, 320 * 180);
        bool severeShake = label is "shake" or "shake_reanchored";
        // The ostrich plate has a heavily blurred jump at about 1.3 s. Evaluate the
        // observed motion on each side with a new reference after the failed interval.
        double start = label switch { "pan" => 1.0, "shake_reanchored" => 2.4, _ => 0.0 };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        string ffmpeg = ActorVideo.executable("ffmpeg");
        var cadence = await CompositeFootageDecoder.ReadIndex(ActorVideo.executable("ffprobe"), path, timeout.Token);
        var observations = await Task.Run(async () =>
        {
            var frames = await FootageTrackingDecode.Read(ffmpeg, path, proxy.X, proxy.Y, start,
                Math.Min(duration, start + 3.2), timeout.Token, lowResource: true);
            return TrackRecordedBackdrop(frames, cadence, backgroundHeight, timeout.Token);
        }, timeout.Token);
        double minimumSeconds = severeShake ? 1 : 2.8;
        bool complete = observations.Count > fps * minimumSeconds &&
            observations[^1].Time - observations[0].Time > minimumSeconds;
        Check(complete,
            $"Recorded {label} has measured background motion on {observations.Count} source presentations");
        if (!complete) return;

        var canvas = CompositeFootageGeometry.Fit(sourceSize, 640 * 360);
        using var document = new CompositingDocument { canvas_size = canvas, frame_rate = fps, duration = duration };
        using var track = new MotionTrackingDocument { footage = path, camera_aspect = sourceSize.X / (float)sourceSize.Y };
        foreach (var (time, matrix) in observations)
            track.planar_samples.Add(new Settings { ["time"] = time, ["matrix"] = matrix });
        var video = Add(document, CompositeLayer.Kind.Video, "Recorded handheld footage");
        video.source_path = path;
        video.settings["tracking_document"] = track;
        video.settings["tracking_mode"] = 2;
        const double smoothing = .45;
        video.settings["stabilize_window"] = smoothing;
        video.settings["stabilize_auto_crop"] = true;
        video.settings["stabilize_shot_crop"] = true;
        const double blurredTime = 1.4002;
        bool verifyBlurredFrame = label == "shake" && observations[^1].Time < 1.4;
        if (verifyBlurredFrame)
        {
            Check(evaluator.TrackingProjection(document, video, blurredTime) == null,
                "Recorded severe motion reports an unobserved stabilization pose through the blurred jump");
        }
        var model = CompositeStabilizationModel.Read(video.settings);
        var originalPath = new List<Vector2>(observations.Count);
        var stablePath = new List<Vector2>(observations.Count);
        var presentationTimes = new List<double>(observations.Count);
        var probe = new Vector2(.52f, .3f);
        var pixels = (Vector2)canvas;
        double minimumCrop = double.PositiveInfinity, maximumCrop = 0;
        double minimumDynamicCrop = double.PositiveInfinity, maximumDynamicCrop = 0;
        double difference = 0, previewTime = observations[0].Time;
        foreach (var (time, observed) in observations)
        {
            var uncropped = CompositingEvaluator.StabilizedProjection(track, time, fps, 2, smoothing, 1, model: model);
            var perFrameCrop = CompositingEvaluator.StabilizedProjection(track, time, fps, 2, smoothing, 1, true, model: model);
            var fixedCrop = evaluator.TrackingProjection(document, video, time);
            if (uncropped == null || perFrameCrop == null || fixedCrop == null ||
                FootagePlanarSolver.Inverse(uncropped) is not { } inverse ||
                FootagePlanarSolver.Inverse(fixedCrop) is not { } renderToOutput)
                continue;
            var point = FootagePlanarSolver.Map(observed, probe);
            originalPath.Add(point * pixels);
            stablePath.Add(FootagePlanarSolver.Map(renderToOutput, point) * pixels);
            presentationTimes.Add(time);
            var fixedFraming = FootagePlanarSolver.Multiply(inverse, fixedCrop);
            double fixedScale = FootagePlanarSolver.Map(fixedFraming, Vector2.Right)
                .DistanceTo(FootagePlanarSolver.Map(fixedFraming, Vector2.Zero));
            var dynamicCrop = FootagePlanarSolver.Multiply(inverse, perFrameCrop);
            double dynamicScale = FootagePlanarSolver.Map(dynamicCrop, Vector2.Right)
                .DistanceTo(FootagePlanarSolver.Map(dynamicCrop, Vector2.Zero));
            minimumCrop = Math.Min(minimumCrop, fixedScale);
            maximumCrop = Math.Max(maximumCrop, fixedScale);
            minimumDynamicCrop = Math.Min(minimumDynamicCrop, dynamicScale);
            maximumDynamicCrop = Math.Max(maximumDynamicCrop, dynamicScale);
            double distance = FootagePlanarSolver.Map(perFrameCrop, Vector2.Right)
                .DistanceTo(FootagePlanarSolver.Map(fixedCrop, Vector2.Right));
            if (distance > difference)
            {
                difference = distance;
                previewTime = time;
            }
        }
        double before = Jitter(originalPath, presentationTimes, fps), after = Jitter(stablePath, presentationTimes, fps);
        Check(stablePath.Count == observations.Count && before > (severeShake ? 1 : .035) && after < before * .75 &&
            maximumCrop - minimumCrop < .001 && minimumCrop > .65,
            $"Recorded {label} reduces background jitter {before:F3}->{after:F3}px and holds fixed crop {minimumCrop:P2}; dynamic crop {minimumDynamicCrop:P2}–{maximumDynamicCrop:P2}");
        if (label == "pan" && stablePath.Count > 1)
        {
            var pan = originalPath[^1] - originalPath[0];
            var fixedPan = stablePath[^1] - stablePath[0];
            float retained = pan.Dot(fixedPan) / Math.Max(.0001f, pan.LengthSquared());
            Check(pan.Length() > 10 && retained is > .8f and < 1.2f,
                $"Recorded stabilizer preserves the intentional pan ({pan.Length():F1}px, {retained:P1} retained)");
        }

        using var graph = new CompositeGraph();
        var source = AddRecordedFootageNode(graph, "Layer Source", new Settings { ["layer_id"] = video.id });
        var warp = AddRecordedFootageNode(graph, "Tracked Warp", new Settings
        {
            ["layer_id"] = video.id, ["stabilize"] = true, ["smoothing"] = smoothing,
            ["auto_crop"] = true, ["stabilize_shot_crop"] = true
        });
        var output = AddRecordedFootageNode(graph, "Output");
        graph.output_node = output.id;
        ConnectRecordedFootage(graph, source, output);
        using var original = await EvaluateRecordedFootage(evaluator, document, graph, previewTime);
        var previewProjection = evaluator.TrackingProjection(document, video, previewTime);
        graph.connections.RemoveAt(0);
        ConnectRecordedFootage(graph, source, warp);
        ConnectRecordedFootage(graph, warp, output);
        using var stabilized = await EvaluateRecordedFootage(evaluator, document, graph, previewTime);
        if (original?.image is not { } raw || stabilized?.image is not { } render || previewProjection == null)
        {
            Check(false, "Recorded handheld compositor graph: " + evaluator.last_error);
            return;
        }
        double error = FramingError(raw, render, previewProjection);
        Check(error < .005 && render.GetPixel(0, 0).A > .99f &&
            render.GetPixel(render.GetWidth() - 1, render.GetHeight() - 1).A > .99f,
            $"Recorded {label} graph renders the same fixed framing as the layer stabilizer ({error:F4} mean luminance error)");
        SaveRecordedFootageStill("handheld_" + label + "_before", raw);
        SaveRecordedFootageStill("handheld_" + label + "_after", render);
        if (verifyBlurredFrame)
        {
            using var gap = await EvaluateRecordedFootage(evaluator, document, graph, blurredTime);
            graph.connections.RemoveAt(graph.connections.Count - 1);
            ConnectRecordedFootage(graph, source, output);
            using var gapSource = await EvaluateRecordedFootage(evaluator, document, graph, blurredTime);
            Check(gap?.image is { } view && gapSource?.image is { } actual && view.GetPixel(0, 0).A > .99f &&
                FramingError(actual, view, null) < .005,
                "Recorded blurred tracking gap shows the unstabilized source frame with full coverage");
        }
    }

    private static double FramingError(Image raw, Image render, double[]? projection)
    {
        double reconstructionError = 0;
        int count = 0;
        for (int y = 12; y < render.GetHeight() - 12; y += 13)
        for (int x = 12; x < render.GetWidth() - 12; x += 13)
        {
            var uv = new Vector2((x + .5f) / render.GetWidth(), (y + .5f) / render.GetHeight());
            var sourceUv = projection == null ? uv : FootagePlanarSolver.Map(projection, uv);
            var point = sourceUv * (Vector2)raw.GetSize() - Vector2.One * .5f;
            int left = Mathf.FloorToInt(point.X), top = Mathf.FloorToInt(point.Y);
            if (left < 0 || top < 0 || left + 1 >= raw.GetWidth() || top + 1 >= raw.GetHeight()) continue;
            float u = point.X - left, v = point.Y - top;
            float upper = Mathf.Lerp(raw.GetPixel(left, top).Luminance, raw.GetPixel(left + 1, top).Luminance, u);
            float lower = Mathf.Lerp(raw.GetPixel(left, top + 1).Luminance, raw.GetPixel(left + 1, top + 1).Luminance, u);
            reconstructionError += Math.Abs(render.GetPixel(x, y).Luminance - Mathf.Lerp(upper, lower, v));
            count++;
        }
        return count > 100 ? reconstructionError / count : double.PositiveInfinity;
    }

    private static List<(double Time, double[] Matrix)> TrackRecordedBackdrop(
        IReadOnlyList<FootageTrackingDecode.TimedFrame> frames, CompositeFootageDecoder.Index cadence,
        float backgroundHeight, CancellationToken cancellation)
    {
        var observations = new List<(double Time, double[] Matrix)>(frames.Count);
        if (frames.Count == 0) return observations;
        double[] cumulative = [1, 0, 0, 0, 1, 0, 0, 0, 1];
        var previous = frames[0].Image;
        var region = new Rect2I(0, 0, previous.Width, (int)(previous.Height * backgroundHeight));
        var model = new CompositeStabilizationModel(3, 1, 1, 1, 0, 0, false);
        double aspect = previous.Width / (double)previous.Height;
        int previousIndex = 0;
        observations.Add((Presentation(frames[0].Seconds), cumulative));
        for (int i = 1; i < frames.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var frame = frames[i];
            var points = FootagePointTracker.Detect(previous, 32, region);
            var pair = CompositeTemporalAlignment.Match(previous, points, frame.Image, 16) ??
                CompositeTemporalAlignment.Match(previous, points, frame.Image, 36);
            if (pair == null)
            {
                // A blurred frame has no usable geometry. Try the next observation
                // against the last reliably measured frame without inventing a pose.
                if (i - previousIndex < 3) continue;
                break;
            }
            cumulative = FootagePlanarSolver.Multiply(model.Simplify(pair, aspect), cumulative);
            observations.Add((Presentation(frame.Seconds), cumulative));
            previous = frame.Image;
            previousIndex = i;
        }
        return observations;

        double Presentation(double rounded)
        {
            // FFmpeg showinfo can round a presentation down. Match the proxy to the
            // nearest indexed presentation before measuring the corresponding warp.
            double previous = cadence.At(rounded);
            double next = cadence.Offset(rounded, 1);
            return double.IsFinite(next) && Math.Abs(next - rounded) < Math.Abs(rounded - previous) ? next : previous;
        }
    }

    private static double Jitter(IReadOnlyList<Vector2> path, IReadOnlyList<double> times, double fps)
    {
        double total = 0;
        int count = 0;
        for (int i = 2; i < path.Count; i++)
        {
            if (times[i] - times[i - 1] > 1.5 / fps || times[i - 1] - times[i - 2] > 1.5 / fps) continue;
            total += (path[i] - 2 * path[i - 1] + path[i - 2]).LengthSquared();
            count++;
        }
        return count == 0 ? double.NaN : Math.Sqrt(total / count);
    }
}
