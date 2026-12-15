using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private async Task VerifyRecordedFootageEditing(CompositingWorkspace workspace)
    {
        string green = OS.GetEnvironment("KIWI_KEY_REAL_FOOTAGE");
        string outdoor = OS.GetEnvironment("KIWI_MATTE_REAL_FOOTAGE");
        if (green.Length > 0) await VerifyRecordedKey(workspace.evaluator, green);
        if (outdoor.Length > 0) await VerifyRecordedRemoval(workspace.evaluator, outdoor);
        if (green.Length > 0 || outdoor.Length > 0)
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            GD.Print($"Recorded footage test process peak working set: {process.PeakWorkingSet64 / (1024 * 1024)} MiB");
        }
    }

    private async Task<CompositeBuffer?> EvaluateRecordedFootage(CompositingEvaluator evaluator,
        CompositingDocument document, CompositeGraph graph, double time)
    {
        ulong deadline = Time.GetTicksMsec() + 30000;
        do
        {
            var result = evaluator.evaluate_graph(document, graph, time, true);
            if (result != null || !CompositeSceneRenderHost.Pending(evaluator.last_error)) return result;
            await Frame();
        } while (Time.GetTicksMsec() < deadline);
        return null;
    }

    private static CompositeGraphNode AddRecordedFootageNode(CompositeGraph graph, string kind, Settings? settings = null)
    {
        var node = new CompositeGraphNode { kind = kind, settings = settings ?? new Settings() };
        graph.nodes.Add(node);
        return node;
    }

    private static void ConnectRecordedFootage(CompositeGraph graph, CompositeGraphNode from, CompositeGraphNode to,
        string input = "image", string output = "image") =>
        graph.connections.Add(new CompositeGraphConnection { from_node = from.id, to_node = to.id,
            from_port = output, to_port = input });

    private static void SaveRecordedFootageStill(string name, Image source)
    {
        string folder = OS.GetEnvironment("KIWI_FOOTAGE_EVIDENCE_DIR");
        if (folder.Length == 0) return;
        using var resized = (Image)source.Duplicate();
        Vector2I size = CompositeFootageGeometry.Fit(source.GetSize(), 640 * 360);
        resized.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
        using var display = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
            display.SetPixel(x, y, resized.GetPixel(x, y).LinearToSrgb().Clamp());
        if (display.SavePng(folder.PathJoin(name + ".png")) != Error.Ok)
            throw new InvalidOperationException("Could not save the recorded footage verification still.");
    }

    private async Task VerifyRecordedKey(CompositingEvaluator evaluator, string path)
    {
        // Kaltura's recorded hair stress plate has an unoccluded key margin and a gray shirt.
        using var document = new CompositingDocument { canvas_size = new Vector2I(640, 360), frame_rate = 24, duration = 2 };
        var video = Add(document, CompositeLayer.Kind.Video, "Recorded green screen");
        video.source_path = path;
        using var graph = new CompositeGraph();
        var source = AddRecordedFootageNode(graph, "Layer Source", new Settings { ["layer_id"] = video.id });
        var key = AddRecordedFootageNode(graph, "Chroma Key", new Settings
        {
            ["key_color"] = Colors.Lime, ["tolerance"] = .16f, ["softness"] = .23f,
            ["spill"] = .8f, ["brightness_sensitivity"] = 0f
        });
        var output = AddRecordedFootageNode(graph, "Output");
        graph.output_node = output.id;
        ConnectRecordedFootage(graph, source, key);
        ConnectRecordedFootage(graph, key, output);
        foreach (double time in new[] { 0.0, .5, 1.0 })
        {
            using var keyed = await EvaluateRecordedFootage(evaluator, document, graph, time);
            if (keyed?.image is not { } image)
            {
                Check(false, "Recorded green-screen decode and key: " + evaluator.last_error);
                return;
            }
            var size = image.GetSize();
            float back = image.GetPixel(size.X / 8, size.Y / 3).A;
            float shirt = image.GetPixel(size.X / 2, size.Y * 9 / 10).A;
            int edge = 0;
            for (int y = size.Y / 5; y < size.Y * 3 / 4; y += 2)
            for (int x = size.X / 4; x < size.X * 3 / 4; x += 2)
            {
                float alpha = image.GetPixel(x, y).A;
                if (alpha is > .03f and < .97f) edge++;
            }
            Check(back < .05f && shirt > .95f && edge > 20,
                $"Recorded chroma key at {time:F2}s clears the backdrop, holds the shirt and preserves {edge} fractional edge samples ({back:F3}/{shirt:F3})");
            if (time == 0) SaveRecordedFootageStill("recorded_key", image);
        }
    }

    private async Task VerifyRecordedRemoval(CompositingEvaluator evaluator, string path)
    {
        // The first visible pedestrian in OpenCV vtest clears this corner of the footpath.
        using var document = new CompositingDocument { canvas_size = new Vector2I(768, 576), frame_rate = 10, duration = 4 };
        var video = Add(document, CompositeLayer.Kind.Video, "Recorded pedestrians");
        video.source_path = path;
        var mask = Add(document, CompositeLayer.Kind.Mask, "Editable pedestrian mask");
        using var shape = CompositeRoto.NewShape("Pedestrian");
        var outline = new[] { new Vector2(.33f, .36f), new Vector2(.40f, .36f),
            new Vector2(.40f, .55f), new Vector2(.33f, .55f) };
        var pose = CompositeRoto.At(shape, 0) with { Points = outline };
        CompositeRoto.SetPose(shape, pose, 0, insertKey: true);
        CompositeRoto.SetPose(shape, pose with
        {
            Points = Array.ConvertAll(outline, p => p + new Vector2(.045f, -.015f))
        }, .5, insertKey: true);
        mask.settings[CompositeRoto.Property] = new Godot.Collections.Array { shape };
        using var graph = new CompositeGraph();
        var source = AddRecordedFootageNode(graph, "Layer Source", new Settings { ["layer_id"] = video.id });
        var matte = AddRecordedFootageNode(graph, "Roto Matte", new Settings { ["layer_id"] = mask.id });
        var clean = AddRecordedFootageNode(graph, "Clean Plate", new Settings
        {
            ["layer_id"] = video.id, ["source_time"] = 1.6, ["reference_end"] = 3.6, ["reference_count"] = 5
        });
        var output = AddRecordedFootageNode(graph, "Output");
        graph.output_node = output.id;
        ConnectRecordedFootage(graph, source, clean);
        ConnectRecordedFootage(graph, matte, clean, "mask", "mask");
        ConnectRecordedFootage(graph, source, output);
        using var original = await EvaluateRecordedFootage(evaluator, document, graph, 0);
        using var donor = await EvaluateRecordedFootage(evaluator, document, graph, 2.2);
        graph.connections.RemoveAt(graph.connections.Count - 1);
        ConnectRecordedFootage(graph, clean, output);
        using var repaired = await EvaluateRecordedFootage(evaluator, document, graph, 0);
        if (original?.image is not { } before || donor?.image is not { } reference || repaired?.image is not { } after)
        {
            Check(false, "Recorded pedestrian removal evaluates the decoded frame and donor range: " + evaluator.last_error);
            return;
        }
        double originalError = 0, repairedError = 0;
        for (int y = 109; y < 146; y++)
        for (int x = 131; x < 150; x++)
        {
            float background = reference.GetPixel(2 * x, 2 * y).Luminance;
            originalError += Math.Abs(before.GetPixel(2 * x, 2 * y).Luminance - background);
            repairedError += Math.Abs(after.GetPixel(2 * x, 2 * y).Luminance - background);
        }
        Check(originalError > 4 && repairedError < originalError * .4 && before.GetPixel(200, 100) == after.GetPixel(200, 100),
            $"Recorded temporal removal restores the obscured footpath and preserves a pixel outside the editable matte ({originalError:F2} to {repairedError:F2})");
        SaveRecordedFootageStill("recorded_removal_before", before);
        SaveRecordedFootageStill("recorded_removal_after", after);
        using var early = evaluator.evaluate_node_output(document, graph, matte.id, 0);
        using var late = evaluator.evaluate_node_output(document, graph, matte.id, .5);
        var earlyMatte = early?.image?.GetPixel(258, 242);
        var lateMatte = late?.image?.GetPixel(258, 242);
        Check(earlyMatte is { } open && open.R * open.A > .9f && lateMatte is { } closed && closed.R * closed.A < .1f,
            "Editable roto keys move the removal matte through recorded footage");

        // Deliberately offset the authored tracking origin at a shot boundary.
        // Locking the next shot must start from its own first observation.
        using var track = new MotionTrackingDocument { footage = path };
        for (int frame = 0; frame < 10; frame++)
            track.planar_samples.Add(new Settings { ["time"] = frame / 10.0,
                ["matrix"] = new[] { 1d, 0, frame < 5 ? 0 : .12, 0, 1, 0, 0, 0, 1 } });
        video.settings["tracking_document"] = track;
        video.settings["shot_cuts"] = new[] { .5 };
        graph.connections.RemoveAt(graph.connections.Count - 1);
        ConnectRecordedFootage(graph, source, output);
        using var unwarped = await EvaluateRecordedFootage(evaluator, document, graph, .5);
        var stabilize = AddRecordedFootageNode(graph, "Tracked Warp", new Settings
        {
            ["layer_id"] = video.id, ["stabilize"] = true, ["stabilize_lock_reference"] = true
        });
        graph.connections.RemoveAt(graph.connections.Count - 1);
        ConnectRecordedFootage(graph, source, stabilize);
        ConnectRecordedFootage(graph, stabilize, output);
        using var stable = await EvaluateRecordedFootage(evaluator, document, graph, .5);
        var unchanged = unwarped?.image?.GetPixel(211, 115);
        Check(unchanged.HasValue && stable?.image?.GetPixel(211, 115).IsEqualApprox(unchanged.Value) == true,
            "Graph stabilization restarts its locked reference at the footage layer's shot boundary");

        graph.connections.RemoveAt(graph.connections.Count - 1);
        ConnectRecordedFootage(graph, source, output);
        using var previous = await EvaluateRecordedFootage(evaluator, document, graph, .1);
        using var center = await EvaluateRecordedFootage(evaluator, document, graph, .2);
        using var next = await EvaluateRecordedFootage(evaluator, document, graph, .3);
        var denoise = AddRecordedFootageNode(graph, "Temporal Denoise", new Settings
        {
            ["layer_id"] = video.id, ["radius"] = 1, ["strength"] = 1f, ["motion"] = .3f
        });
        graph.connections.RemoveAt(graph.connections.Count - 1);
        ConnectRecordedFootage(graph, source, denoise);
        ConnectRecordedFootage(graph, denoise, output);
        using var denoised = await EvaluateRecordedFootage(evaluator, document, graph, .2);
        if (previous?.image is not { } first || center?.image is not { } current ||
            next?.image is not { } last || denoised?.image is not { } filtered)
        {
            Check(false, "Recorded temporal denoise evaluates adjacent source presentations: " + evaluator.last_error);
            return;
        }
        double noisy = 0, smoothed = 0;
        for (int y = 5; y < 65; y += 2)
        for (int x = 5; x < 110; x += 2)
        {
            float mean = (first.GetPixel(x, y).Luminance + last.GetPixel(x, y).Luminance) * .5f;
            noisy += Math.Abs(current.GetPixel(x, y).Luminance - mean);
            smoothed += Math.Abs(filtered.GetPixel(x, y).Luminance - mean);
        }
        Check(noisy > .001 && smoothed < noisy * .65 && filtered.GetPixel(20, 20).A == current.GetPixel(20, 20).A,
            $"Temporal denoise reduces stationary background fluctuations on recorded footage and keeps alpha ({noisy:F3} to {smoothed:F3})");
    }
}
