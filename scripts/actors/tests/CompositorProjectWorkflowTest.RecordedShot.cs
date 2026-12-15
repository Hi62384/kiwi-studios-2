using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class CompositorProjectWorkflowTest
{
    private async Task VerifyFrameRateIndependentExport(CompositingWorkspace workspace)
    {
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        if (ffmpeg.Length == 0 || ffprobe.Length == 0) return;
        string prefix = "user://compositor_fps_" + ActorData.new_id();
        string expectedPath = ProjectSettings.GlobalizePath(prefix + "_expected.png");
        string sampledPath = ProjectSettings.GlobalizePath(prefix + "_sampled.png");
        string clip = prefix + ".mp4";
        string clipPath = ProjectSettings.GlobalizePath(clip);
        Vector2I size = new(64, 32);
        using var document = new CompositingDocument { canvas_size = size, duration = .2, frame_rate = 24 };
        Add(document, CompositeLayer.Kind.Solid, "Background", new Color(.08f, .11f, .3f));
        var fade = Add(document, CompositeLayer.Kind.Solid, "Animated foreground", new Color(.88f, .3f, .04f));
        document.set_layer_key(fade.id, "opacity", 0, .1);
        document.set_layer_key(fade.id, "opacity", .2, .83);
        try
        {
            using (var witness = workspace.evaluator.evaluate(document, 1d / 6)!)
            using (var raster = witness.image!)
                new CompositeOutputColor(document, true).SavePng(witness, expectedPath);
            using var expected = Image.LoadFromFile(expectedPath);
            var target = expected.GetPixel(32, 16);
            foreach (int rate in new[] { 24, 30, 60 })
            {
                var exporter = workspace.media_exporter;
                bool started = exporter.StartQueuedRender(document, clip, "mp4", ffmpeg,
                    new CompositeWorkspaceExporter.RenderRange(0, document.duration, rate, size.X, 14));
                bool complete = started && await Finished(new Signal(exporter, CompositeWorkspaceExporter.SignalName.completed));
                using var probe = new GArray();
                int checkedFrames = !complete ? -1 : OS.Execute(ffprobe, new[]
                {
                    "-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames",
                    "-of", "csv=p=0", clipPath
                }, probe);
                int decoded = checkedFrames != 0 ? -1 : OS.Execute(ffmpeg, new[]
                {
                    "-nostdin", "-v", "error", "-threads", "1", "-i", clipPath,
                    "-vf", $"select=eq(n\\,{rate / 6})", "-frames:v", "1", "-threads", "1", "-y", sampledPath
                });
                using var sampled = decoded == 0 ? Image.LoadFromFile(sampledPath) : null;
                Color color = sampled?.GetPixel(32, 16) ?? default;
                string count = string.Join("", probe).Trim();
                int expectedCount = (rate + 4) / 5;
                Check(sampled != null && count == expectedCount.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                    Math.Abs(color.R - target.R) + Math.Abs(color.G - target.G) + Math.Abs(color.B - target.B) < .1f,
                    $"At {rate} FPS the encoded fade has {expectedCount} frames and matches the same scene time");
            }
        }
        finally
        {
            File.Delete(clipPath);
            File.Delete(expectedPath);
            File.Delete(sampledPath);
        }
    }

    private async Task VerifyRecordedShot(CompositingWorkspace workspace)
    {
        string? footage = System.Environment.GetEnvironmentVariable("KIWI_MATTE_REAL_FOOTAGE");
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        if (!File.Exists(footage) || ffmpeg.Length == 0 || ffprobe.Length == 0)
            throw new InvalidOperationException("The recorded shot requires KIWI_MATTE_REAL_FOOTAGE, FFmpeg and FFprobe.");
        if (DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("The recorded shot requires a renderer with viewport readback.");

        string prefix = "user://recorded_composite_" + ActorData.new_id();
        string scenePath = prefix + "_scene.tres", documentPath = prefix + "_edit.tres";
        string videoPath = prefix + ".mp4", decodedPath = prefix + "_decoded.png", referencePath = prefix + "_reference.png";
        string[] outputPaths = [documentPath, scenePath, videoPath, decodedPath, referencePath];
        string Absolute(string path) => ProjectSettings.GlobalizePath(path);
        byte[] Hash(string path)
        {
            using var stream = File.OpenRead(Absolute(path));
            return SHA256.HashData(stream);
        }
        static float Difference(Color a, Color b) => Mathf.Abs(a.R - b.R) + Mathf.Abs(a.G - b.G) + Mathf.Abs(a.B - b.B);
        string Execute(string program, params string[] arguments)
        {
            using var output = new GArray();
            int status = OS.Execute(program, arguments, output, readStderr: true);
            string message = string.Join("\n", output);
            if (status != 0) throw new InvalidOperationException(Path.GetFileName(program) + " failed: " + message);
            return message.Trim();
        }
        async Task<CompositeBuffer> Evaluate(Func<CompositeBuffer?> evaluate)
        {
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                var result = evaluate();
                if (result?.image != null) return result;
                result?.Dispose();
                if (!CompositeSceneRenderHost.Pending(workspace.evaluator.last_error)) break;
                await Frame();
            } while (elapsed.Elapsed.TotalSeconds < 30);
            throw new InvalidOperationException("Recorded shot evaluation: " + workspace.evaluator.last_error);
        }

        byte[] sourceHash = Hash(footage!);
        try
        {
            using var scene = new ActorSceneData();
            var box = new ActorData { id = ActorData.new_id(), type_id = "basic_shape", display_name = "CGI subject" };
            box.set_value("position", new Vector3(0, 0, -4));
            box.set_value("box_size", new Vector3(1.5f, 1.5f, 1));
            using var material = new ActorObjectData { type_id = "material" };
            material.set_value("emission_enabled", true);
            material.set_value("emission_color", new Color(1, .03f, .01f));
            material.set_value("emission_energy", 1.3);
            using var operations = new ActorDataOperations();
            box.set_value("material", operations.from_object(material));
            scene.actors.Add(box);
            scene.clips.Add(ActorClip.create(box, 0, .5));
            if (ResourceSaver.Save(scene, scenePath) != Error.Ok) throw new IOException("Could not save the CGI scene.");
            byte[] sceneHash = Hash(scenePath);

            Vector2I size = new(192, 144);
            using var composition = new CompositingDocument { canvas_size = size, duration = .5, frame_rate = 10 };
            var plate = Add(composition, CompositeLayer.Kind.Video, "Recorded outdoor plate");
            plate.source_path = footage!;
            plate.source_time_offset = 1;
            plate.scale = new Vector2(.25f, .25f);
            var cgi = Add(composition, CompositeLayer.Kind.Cgi, "Linked CGI");
            cgi.source_path = scenePath;
            cgi.settings["live_scene"] = true;
            var mask = Add(composition, CompositeLayer.Kind.Mask, "Editable reveal");
            var shape = CompositeRoto.NewShape("Keep the right side of the CGI");
            shape["points"] = new Vector2[] { new(.5f, .2f), new(.9f, .2f), new(.9f, .8f), new(.5f, .8f) };
            mask.settings[CompositeRoto.Property] = new GArray { shape };

            var graph = new CompositeGraph();
            CompositeGraphNode Node(string kind, Settings settings)
            {
                var node = new CompositeGraphNode { kind = kind, settings = settings };
                graph.nodes.Add(node);
                return node;
            }
            void Wire(CompositeGraphNode from, string output, CompositeGraphNode to, string input)
                => graph.connections.Add(new CompositeGraphConnection
                    { from_node = from.id, from_port = output, to_node = to.id, to_port = input });
            var beauty = Node("Layer Source", new Settings { ["layer_id"] = cgi.id });
            var alpha = Node("Alpha Extract", new Settings());
            var roto = Node("Roto Matte", new Settings { ["layer_id"] = mask.id });
            var grade = Node("Color Grade", new Settings { ["exposure"] = -.7 });
            var masked = Node("Mask", new Settings());
            var output = Node("Output", new Settings());
            Wire(beauty, "image", alpha, "image");
            Wire(beauty, "image", grade, "image");
            Wire(grade, "image", masked, "image");
            Wire(roto, "mask", masked, "mask");
            Wire(masked, "image", output, "image");
            graph.output_node = output.id;
            composition.graphs.Add(graph);
            cgi.processing_graph_id = graph.id;
            composition.set_layer_key(cgi.id, "opacity", .1, 1);
            composition.set_layer_key(cgi.id, "opacity", .3, 0);
            Check(ResourceSaver.Save(composition, documentPath) == Error.Ok, "Saved an editable recorded plate, CGI, roto and graph");
            using var reopened = ResourceLoader.Load<CompositingDocument>(documentPath, cacheMode: ResourceLoader.CacheMode.Ignore)
                ?? throw new IOException("Could not reopen the shot.");
            var loadedGraph = (CompositeGraph)reopened.graphs[0];
            var loadedMask = (CompositeLayer)reopened.layer(mask.id)!;
            Check(reopened.layers.Count == 3 && loadedGraph.connections.Count == 5 && loadedGraph.output_node == output.id &&
                loadedMask.settings[CompositeRoto.Property].AsGodotArray().Count == 1 && reopened.has_layer_track(cgi.id, "opacity"),
                "Reopen preserves graph branches, editable roto controls and a timeline opacity track");
            await Frame();

            const int left = 87, right = 105, y = 72;
            Color opening, ending;
            using (var raw = await Evaluate(() => workspace.evaluator.evaluate_node_output(reopened, loadedGraph, beauty.id, .1)))
            using (var coverage = await Evaluate(() => workspace.evaluator.evaluate_node_output(reopened, loadedGraph, alpha.id, .1)))
            using (var graded = await Evaluate(() => workspace.evaluator.evaluate_node_output(reopened, loadedGraph, masked.id, .1)))
            {
                Color rawLeft = raw.image!.GetPixel(left, y), rawRight = raw.image.GetPixel(right, y);
                float alphaRight = coverage.image!.GetPixel(right, y).R, alphaCorner = coverage.image.GetPixel(4, 4).R;
                Color gradedLeft = graded.image!.GetPixel(left, y), gradedRight = graded.image.GetPixel(right, y);
                Check(rawLeft.A > .9f && alphaRight > .9f && alphaCorner < .01f,
                    $"The live CGI beauty and independent alpha pass agree on coverage ({rawLeft.A:F2}, {alphaRight:F2}, {alphaCorner:F2})");
                Check(gradedLeft.A < .01f && gradedRight.A > .9f && gradedRight.R < rawRight.R * .8f,
                    $"A typed roto branch cuts the CGI while the grade changes surviving CGI pixels ({gradedLeft}, {gradedRight}, {rawRight})");
            }
            using (var photo = await Evaluate(() => workspace.evaluator.evaluate_layer_preview(reopened, plate.id, .1)))
            using (var early = await Evaluate(() => workspace.evaluator.evaluate(reopened, .1, false)))
            {
                opening = early.image!.GetPixel(right, y);
                Check(Difference(photo.image!.GetPixel(left, y), early.image.GetPixel(left, y)) < .02f &&
                    Difference(photo.image.GetPixel(right, y), opening) > .15f, "Masked CGI reveals the plate on one side and composites over it on the other");
                new CompositeOutputColor(reopened, video: true).SavePng(early, Absolute(referencePath));
            }
            using (var latest = await Evaluate(() => workspace.evaluator.evaluate(reopened, .3, false)))
            using (var photo = await Evaluate(() => workspace.evaluator.evaluate_layer_preview(reopened, plate.id, .3)))
            using (var earlier = await Evaluate(() => workspace.evaluator.evaluate(reopened, .1, false)))
            {
                ending = latest.image!.GetPixel(right, y);
                Check(Difference(ending, photo.image!.GetPixel(right, y)) < .02f && Difference(ending, opening) > .15f &&
                    Difference(earlier.image!.GetPixel(right, y), opening) < .01f, "Forward and backward seeks evaluate the timeline opacity deterministically");
            }

            var exporter = workspace.media_exporter;
            var range = new CompositeWorkspaceExporter.RenderRange(.1, .4, 10, 192, 14);
            if (!exporter.StartQueuedRender(reopened, videoPath, "mp4", ffmpeg, range) ||
                !await Finished(new Signal(exporter, CompositeWorkspaceExporter.SignalName.completed)))
                throw new IOException("The recorded shot could not render to MP4.");
            string frames = Execute(ffprobe, "-v", "error", "-count_frames", "-select_streams", "v:0",
                "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", Absolute(videoPath));
            Check(frames == "3", "The half-open queued range exports exactly three encoded frames");
            Execute(ffmpeg, "-nostdin", "-v", "error", "-threads", "1", "-i", Absolute(videoPath),
                "-frames:v", "1", "-threads", "1", Absolute(decodedPath));
            using var decoded = Image.LoadFromFile(Absolute(decodedPath));
            using var reference = Image.LoadFromFile(Absolute(referencePath));
            Check(decoded?.GetSize() == size && reference?.GetSize() == size &&
                Difference(decoded.GetPixel(left, y), reference.GetPixel(left, y)) < .2f &&
                Difference(decoded.GetPixel(right, y), reference.GetPixel(right, y)) < .2f,
                "Decoded MP4 matches the color-transformed plate and CGI on both sides of the cutout");
            Check(sourceHash.AsSpan().SequenceEqual(Hash(footage!)) && sceneHash.AsSpan().SequenceEqual(Hash(scenePath)),
                "Editing, seeking and export preserve both input files byte-for-byte");
        }
        finally
        {
            foreach (string path in outputPaths) File.Delete(Absolute(path));
        }
    }
}
