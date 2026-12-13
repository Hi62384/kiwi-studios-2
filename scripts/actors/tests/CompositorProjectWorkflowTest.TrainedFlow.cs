using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private void VerifyLearnedFlowValidation()
    {
        const int width = 80, height = 64, count = width * height;
        var rng = new Random(194);
        var pixels = new byte[count * 4];
        for (int p = 0; p < count; p++)
        {
            for (int c = 0; c < 3; c++) pixels[p * 4 + c] = (byte)rng.Next(40, 225);
            pixels[p * 4 + 3] = 255;
        }
        var first = new CompositeLearnedFlow.Raster(width, height, pixels);
        var second = ShiftRaster(first, 6, -4);
        // Missing coverage is not accepted even if the model claims perfect
        // forward/backward consistency at that coordinate.
        for (int y = 24; y < 44; y++)
        for (int x = 50; x < 68; x++) second.Rgba[(y * width + x) * 4 + 3] = 0;
        var forward = new float[count * 2];
        var backward = new float[count * 2];
        Array.Fill(forward, 6f, 0, count); Array.Fill(forward, -4f, count, count);
        Array.Fill(backward, -6f, 0, count); Array.Fill(backward, 4f, count, count);
        var pair = CompositeLearnedFlow.ValidatePair(first, second, forward, backward, CancellationToken.None);
        var extent = new Vector2(width, height);
        Vector2 Uv(int x, int y) => (new Vector2(x, y) + Vector2.One * .5f) / extent;
        var uv = Uv(24, 22);
        Check(pair != null && ((pair.Forward.Map(uv) - uv) * extent).DistanceTo(new Vector2(6, -4)) < .01f,
            "Model flow vectors are interpreted in model pixels and normalized for compositor coordinates");
        Check(pair != null && !pair.Forward.Map(Uv(54, 37)).IsFinite(),
            "Bidirectional learned flow cannot fill a transparent or missing observation");
        Array.Fill(backward, 0f);
        Check(CompositeLearnedFlow.ValidatePair(first, second, forward, backward, CancellationToken.None) == null,
            "An inconsistent learned backward field cannot authorize invented motion");
        bool malformed = false;
        try { CompositeLearnedFlow.ValidatePair(first, second, new float[1], backward, CancellationToken.None); }
        catch (InvalidDataException) { malformed = true; }
        Check(malformed, "Incompatible flow tensor sizes fail explicitly");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        bool canceled = false;
        try { CompositeLearnedFlow.ValidatePair(first, second, forward, backward, stop.Token); }
        catch (OperationCanceledException) { canceled = true; }
        Check(canceled, "Learned correspondence validation honors cancellation");
    }

    private static CompositeLearnedFlow.Raster ShiftRaster(CompositeLearnedFlow.Raster source, int dx, int dy)
    {
        var output = new byte[source.Rgba.Length];
        for (int y = 0; y < source.Height; y++)
        for (int x = 0; x < source.Width; x++)
        {
            int sx = x - dx, sy = y - dy;
            if (sx < 0 || sx >= source.Width || sy < 0 || sy >= source.Height) continue;
            System.Buffer.BlockCopy(source.Rgba, (sy * source.Width + sx) * 4, output, (y * source.Width + x) * 4, 4);
        }
        return new CompositeLearnedFlow.Raster(source.Width, source.Height, output);
    }

    private async Task VerifyTrainedFootageModels()
    {
        string flow = System.Environment.GetEnvironmentVariable("KIWI_TEST_TRAINED_FLOW") ?? "";
        string matte = System.Environment.GetEnvironmentVariable("KIWI_TEST_TRAINED_MATTE") ?? "";
        string outdoor = System.Environment.GetEnvironmentVariable("KIWI_MATTE_REAL_FOOTAGE") ?? "";
        string indoor = System.Environment.GetEnvironmentVariable("KIWI_MATTE_INDOOR_FOOTAGE") ?? "";
        if (flow.Length == 0 && matte.Length == 0) return;
        Check(outdoor.Length > 0 && File.Exists(outdoor) && indoor.Length > 0 && File.Exists(indoor),
            "Pretrained-model acceptance has recorded outdoor and indoor sources");
        if (!File.Exists(outdoor) || !File.Exists(indoor)) return;
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        const int width = 160, height = 120;
        var size = new Vector2I(width, height);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        var token = timeout.Token;

        async Task<CompositeLearnedFlow.Raster> Decode(string source, double at)
        {
            var index = await CompositeFootageDecoder.ReadIndex(ffprobe, source, token);
            var color = index.Color with { Interpretation = CompositeInputColor.Profile.Srgb };
            var bytes = await CompositeFootageDecoder.Decode(ffmpeg, source, index.At(at), width, height, token, color);
            return new CompositeLearnedFlow.Raster(width, height, bytes);
        }

        if (flow.Length > 0)
        {
            Check(File.Exists(flow), "The pinned pretrained RAFT model is available");
            var recorded = await Decode(outdoor, .2);
            var moved = ShiftRaster(recorded, 6, -4);
            var ideal = ShiftRaster(recorded, 3, -2);
            using var first = Image.CreateFromData(width, height, false, Image.Format.Rgba8, recorded.Rgba);
            using var second = Image.CreateFromData(width, height, false, Image.Format.Rgba8, moved.Rgba);
            using var expected = Image.CreateFromData(width, height, false, Image.Format.Rgba8, ideal.Rgba);
            using var document = new CompositingDocument { canvas_size = size, duration = 1, frame_rate = 4 };
            using var graph = new CompositeGraph();
            using var evaluator = new CompositingEvaluator();
            using var before = new CompositeBuffer { image = first, color_space = "srgb" };
            using var after = new CompositeBuffer { image = second, color_space = "srgb" };
            using var settings = new Settings
            {
                ["mode"] = 3, ["repair_start"] = .5d, ["repair_end"] = .5d,
                ["dense_repair_motion"] = true, ["cut_threshold"] = .25f,
                [CompositingEvaluator.LearnedFlowPath] = flow,
                ["learned_flow_range"] = 0, ["learned_flow_output"] = 1
            };
            CompositeBuffer Sample(double at) => at < .5 ? before : after;
            CompositeBuffer? result = null;
            bool waited = false;
            long deadline = (long)Time.GetTicksMsec() + 110_000;
            do
            {
                result = evaluator.RepairFrame(document, graph, .5, settings, Sample, () => null, false);
                if (result != null || !CompositeSceneRenderHost.Pending(evaluator.last_error)) break;
                waited = true;
                // Media export calls clear_cache between pending retries.
                evaluator.clear_cache();
                await Frame();
                await Task.Delay(40, token);
            } while ((long)Time.GetTicksMsec() < deadline);
            using (result)
            {
                var rendered = result?.image;
                double repairedError = 0, baselineError = 0;
                int count = 0;
                for (int y = 15; y < height - 15; y++)
                for (int x = 15; x < width - 15; x++)
                {
                    var wanted = expected.GetPixel(x, y).SrgbToLinear();
                    var a = first.GetPixel(x, y).SrgbToLinear();
                    var b = second.GetPixel(x, y).SrgbToLinear();
                    var blend = a.Lerp(b, .5f);
                    var output = rendered?.GetPixel(x, y) ?? Colors.Magenta;
                    static double Difference(Color a, Color b) => (Math.Abs(a.R-b.R) + Math.Abs(a.G-b.G) + Math.Abs(a.B-b.B)) / 3;
                    repairedError += Difference(output, wanted);
                    baselineError += Difference(blend, wanted);
                    count++;
                }
                GD.Print($"TRAINED_FOOTAGE flow recorded_translation samples={count} repaired_mae={repairedError/count:F5} crossfade_mae={baselineError/count:F5}");
                Check(waited && rendered != null && result!.InputInterpretation.Contains("learned bidirectional") &&
                    repairedError < baselineError * .90 && rendered.GetPixel(80, 60).A > .98f,
                    "Pretrained RAFT repairs translated recorded imagery better than unaligned crossfade: " + evaluator.last_error);
                using var uncertainty = evaluator.RepairFrame(document, graph, .5, settings, Sample, () => null, true);
                Check(uncertainty?.image != null, "The learned repair exposes a cached, matching uncertainty output without a second model job");

                // Reuse the exact trained flow pair in reverse for all three
                // temporal consumers. No extra native inference is required.
                using var filter = new Settings
                {
                    [CompositingEvaluator.LearnedFlowPath] = flow, ["learned_flow_range"] = 0,
                    ["learned_flow_output"] = 1, ["radius"] = 1, ["temporal_direction"] = 1,
                    ["strength"] = 1f, ["align_mode"] = 3, ["motion"] = .4f, ["cut"] = .25f,
                    ["auto_align"] = true, ["dense_motion"] = true, ["cut_threshold"] = .25f
                };
                evaluator.last_error = "";
                var denoised = evaluator.Denoise(document, graph, .5, filter, Sample);
                using var denoiseOwned = denoised != before && denoised != after ? denoised : null;
                Check(denoised?.image != null && denoised.InputInterpretation.Contains("learned bidirectional") &&
                    denoised.image.GetPixel(80, 60).A > .98f,
                    "Temporal denoise consumes the cached reverse learned correspondence: " + evaluator.last_error);
                evaluator.last_error = "";
                var smoothed = evaluator.TemporalEffect(document, graph, .5, "Temporal Smooth", filter, Sample);
                using var smoothOwned = smoothed != before && smoothed != after ? smoothed : null;
                Check(smoothed?.image != null && smoothed.InputInterpretation.Contains("learned bidirectional") &&
                    smoothed.image.GetPixel(80, 60).A > .98f,
                    "Temporal Smooth shares the same bidirectional learned flow without a new inference job: " + evaluator.last_error);

                using var oldMatte = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
                using var newMatte = Image.CreateEmpty(width, height, false, Image.Format.Rgbaf);
                oldMatte.Fill(new Color(.3f, .3f, .3f, 1));
                newMatte.Fill(new Color(.5f, .5f, .5f, 1));
                using var priorMask = new CompositeBuffer { image = oldMatte, channel_layout = "mask_coverage" };
                using var currentMask = new CompositeBuffer { image = newMatte, channel_layout = "mask_coverage" };
                filter["hold_core"] = false;
                filter["tolerance"] = 1f;
                filter["cut"] = .7f;
                evaluator.last_error = "";
                using var temporalMatte = evaluator.SmoothMatte(document, graph, .5, filter,
                    at => at < .5 ? priorMask : currentMask, Sample);
                bool changed = false;
                if (temporalMatte?.image is { } alpha)
                    for (int y = 15; y < height - 15 && !changed; y++)
                    for (int x = 15; x < width - 15 && !changed; x++)
                        changed |= alpha.GetPixel(x, y).R < .49f;
                Check(changed && temporalMatte!.InputInterpretation.Contains("learned bidirectional"),
                    "Temporal matte consumes validated learned guide flow and retains editable fractional coverage: " + evaluator.last_error);
            }
            // A canceled evaluation cannot publish a delayed result into the
            // next document, and the same evaluator remains reusable.
            evaluator.last_error = "";
            await evaluator.CancelLearnedFlow();
            using var pending = evaluator.RepairFrame(document, graph, .5, settings, Sample, () => null, false);
            Check(pending == null && CompositeSceneRenderHost.Pending(evaluator.last_error),
                "Clearing learned motion results starts a fresh bounded request");
            await evaluator.CancelLearnedFlow().WaitAsync(TimeSpan.FromSeconds(15), token);
            evaluator.last_error = "";
            using var restarted = evaluator.RepairFrame(document, graph, .5, settings, Sample, () => null, false);
            Check(restarted == null && CompositeSceneRenderHost.Pending(evaluator.last_error),
                "Canceled learned motion cannot publish stale results and a fresh request is permitted");
            await evaluator.CancelLearnedFlow().WaitAsync(TimeSpan.FromSeconds(15), token);
        }

        if (matte.Length > 0)
        {
            Check(File.Exists(matte), "The pinned lightweight pretrained U2-Net model is available");
            string directory = ProjectSettings.GlobalizePath("user://trained-matte-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                foreach (var (source, label, end) in new[] { (outdoor, "outdoor", .32), (indoor, "indoor", .41) })
                {
                    var batch = await Task.Run(() => CompositeLearnedMatteSequence.Generate(source, matte, directory,
                        ffmpeg, ffprobe, size, 0, end, CompositeInputColor.Profile.Auto, CompositeFootageDecoder.Fields.Original,
                        0, 0, null, token), token);
                    try
                    {
                        var signatures = new HashSet<string>(StringComparer.Ordinal);
                        int minimum = 255, maximum = 0, total = 0, fractional = 0;
                        foreach (var frame in batch.Frames)
                        {
                            using var image = Image.LoadFromFile(frame.Path);
                            image.Convert(Image.Format.Rgba8);
                            var bytes = image.GetData();
                            signatures.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
                            for (int i = 3; i < bytes.Length; i += 4)
                            {
                                minimum = Math.Min(minimum, bytes[i]); maximum = Math.Max(maximum, bytes[i]);
                                if (bytes[i] is > 3 and < 252) fractional++;
                                total++;
                            }
                        }
                        GD.Print($"TRAINED_FOOTAGE matte {label} frames={batch.Frames.Count} unique={signatures.Count} alpha_range={minimum}-{maximum} fractional={fractional/(double)Math.Max(1,total):P2}");
                        Check(batch.Frames.Count >= 2 && signatures.Count >= 2 && minimum < maximum &&
                            maximum - minimum >= 8 && fractional > 0,
                            $"Actual pretrained foreground model yields nonconstant editable soft alpha on {label} recording");
                    }
                    finally { CompositeLearnedMatteSequence.Discard(batch); }
                }
            }
            finally { Directory.Delete(directory, true); }
        }
    }
}
