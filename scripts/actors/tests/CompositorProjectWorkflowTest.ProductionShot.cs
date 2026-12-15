using Godot;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class CompositorProjectWorkflowTest
{
    private async Task VerifyProductionShot(CompositingWorkspace workspace)
    {
        if (RenderingServer.GetCurrentRenderingMethod() != "forward_plus")
            throw new InvalidOperationException("The production shot requires Forward+ native scene passes.");
        string outdoor = OS.GetEnvironment("KIWI_MATTE_REAL_FOOTAGE");
        string indoor = OS.GetEnvironment("KIWI_MATTE_INDOOR_FOOTAGE");
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        if (!File.Exists(outdoor) || !File.Exists(indoor) || ffmpeg.Length == 0 || ffprobe.Length == 0)
            throw new InvalidOperationException("Set both recorded footage fixture paths and install FFmpeg and FFprobe.");

        string folder = ProjectSettings.GlobalizePath("user://composite_production_" + ActorData.new_id());
        Directory.CreateDirectory(folder);
        string hdOutdoor = Path.Combine(folder, "outdoor.mp4"), hdIndoor = Path.Combine(folder, "indoor.mp4");
        string shotPlate = Path.Combine(folder, "plate.mp4"), cgiScene = Path.Combine(folder, "creature.tres"),
            fogScene = Path.Combine(folder, "smoke.tres"), export = Path.Combine(folder, "finished.mp4");
        var host = workspace.evaluator.SceneRenderer!;
        var evaluator = workspace.evaluator;
        const double first = .2, last = .6;
        Vector2I hd = new(1920, 1080), delivery = new(480, 270);

        string RunMedia(string program, params string[] args)
        {
            using var output = new GArray();
            int result = OS.Execute(program, args, output, readStderr: true);
            string log = string.Join("\n", output.Select(item => item.AsString())).Trim();
            if (result != 0) throw new IOException(program + " failed: " + log);
            return log;
        }
        void Stage(string source, string destination, Vector2I size)
        {
            string filter = $"fps=5,scale={size.X}:{size.Y}:force_original_aspect_ratio=increase,crop={size.X}:{size.Y},setsar=1";
            RunMedia(ffmpeg, "-nostdin", "-v", "error", "-threads", "2", "-i", source, "-filter_threads", "2",
                "-vf", filter, "-an", "-frames:v", "5", "-c:v", "libx264", "-threads", "2", "-preset", "ultrafast",
                "-pix_fmt", "yuv420p", destination);
        }
        async Task<CompositeBuffer> Read(string label, Func<CompositeBuffer?> evaluate)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 55)
            {
                var result = evaluate();
                if (result?.image != null) return result;
                result?.Dispose();
                if (!CompositeSceneRenderHost.Pending(evaluator.last_error)) break;
                await Frame();
            }
            throw new InvalidOperationException(label + ": " + evaluator.last_error);
        }
        static float Difference(Color a, Color b) => Mathf.Abs(a.R - b.R) + Mathf.Abs(a.G - b.G) + Mathf.Abs(a.B - b.B);
        static float Peak(Image image, Func<Color, float> channel)
        {
            float peak = 0;
            for (int y = 2; y < image.GetHeight(); y += 4)
                for (int x = 2; x < image.GetWidth(); x += 4)
                    peak = Math.Max(peak, channel(image.GetPixel(x, y)));
            return peak;
        }
        static CompositeLayer Source(CompositingDocument document, CompositeLayer.Kind kind, string name, string path)
        {
            var layer = Add(document, kind, name);
            layer.source_path = path;
            if (kind == CompositeLayer.Kind.Cgi) layer.settings["live_scene"] = true;
            return layer;
        }
        static CompositeLayer Roto(CompositingDocument document, string name, float left, float right)
        {
            var mask = Add(document, CompositeLayer.Kind.Mask, name);
            var shape = CompositeRoto.NewShape(name);
            shape["points"] = new Vector2[] { new(left, .18f), new(right, .18f), new(right, .82f), new(left, .82f) };
            mask.settings[CompositeRoto.Property] = new GArray { shape };
            return mask;
        }
        static CompositeGraphNode Node(CompositeGraph graph, string kind, Settings? settings = null)
        {
            var node = new CompositeGraphNode { kind = kind, settings = settings ?? new Settings() };
            graph.nodes.Add(node);
            return node;
        }
        static void Wire(CompositeGraph graph, CompositeGraphNode source, CompositeGraphNode target, string input = "image", string output = "image")
        {
            graph.connections.Add(new CompositeGraphConnection
                { from_node = source.id, from_port = output, to_node = target.id, to_port = input });
        }
        static Settings Link(CompositeLayer layer) => new() { ["layer_id"] = layer.id };

        try
        {
            Stage(outdoor, hdOutdoor, hd);
            Stage(indoor, hdIndoor, hd);
            Stage(outdoor, shotPlate, delivery);
            string reflector = SaveProductionScenes(cgiScene, fogScene);

            using (var performance = new CompositingDocument { title = "Two HD plates", canvas_size = hd, duration = .8, frame_rate = 5 })
            using (var passes = new CompositeGraph())
            {
                var exterior = Source(performance, CompositeLayer.Kind.Video, "Exterior", hdOutdoor);
                var insert = Source(performance, CompositeLayer.Kind.Video, "Interior insert", hdIndoor);
                var split = Roto(performance, "Insert coverage", .03f, .46f);
                insert.mask_id = split.id;
                var adjustment = Add(performance, CompositeLayer.Kind.Adjustment, "Interior exposure");
                adjustment.mask_id = split.id;
                adjustment.settings["exposure"] = -.55;
                var cgi = Source(performance, CompositeLayer.Kind.Cgi, "Animated creature", cgiScene);
                var beauty = Node(passes, "Layer Source", Link(cgi));
                var depth = Node(passes, "Scene Depth", Link(cgi));
                var alpha = Node(passes, "Alpha Extract");
                Wire(passes, beauty, alpha);

                var clock = Stopwatch.StartNew();
                Color cold;
                using (var frame = await Read("Cold full-HD composite", () => evaluator.evaluate(performance, first)))
                using (var image = frame.image!)
                {
                    cold = image.GetPixel(240, 360);
                    Check(image.GetSize() == hd && cold.A > .99f && host.Footage.CachedBytes >= (long)hd.X * hd.Y * 8,
                        "The 1920×1080 grade and mask evaluate with both independent HD footage caches populated");
                }
                double coldMs = clock.Elapsed.TotalMilliseconds;
                clock.Restart();
                using (var metrics = evaluator.MeasurePreview())
                using (var frame = await Read("Warm full-HD composite", () => evaluator.evaluate(performance, first)))
                using (var image = frame.image!)
                {
                    Check(metrics.CacheHits > 0 && Difference(image.GetPixel(240, 360), cold) < .0001f,
                        "Repeating the 1080p frame hits the evaluator cache and preserves the graded pixels");
                }
                double warmMs = clock.Elapsed.TotalMilliseconds;
                using (var frame = await Read("Unmasked exterior witness", () => evaluator.evaluate_layer_preview(performance, exterior.id, first)))
                using (var image = frame.image!)
                    Check(Difference(image.GetPixel(240, 360), cold) > .08f, "The masked second plate and local grade affect the HD composite");
                using (var frame = await Read("HD depth", () => evaluator.evaluate_node_output(performance, passes, depth.id, first)))
                using (var image = frame.image!)
                    Check(image.GetSize() == hd && frame.depth_units == "meters" && Peak(image, pixel => pixel.R) > 1,
                        "The HD composition generates a separate metric scene depth pass");
                using (var frame = await Read("HD alpha", () => evaluator.evaluate_node_output(performance, passes, alpha.id, first)))
                using (var image = frame.image!)
                    Check(image.GetSize() == hd && Peak(image, pixel => pixel.R) > .95f && image.GetPixel(0, 0).R < .01f,
                        "The HD composition generates an independent alpha pass with transparent surroundings");
                using var process = Process.GetCurrentProcess();
                GD.Print($"COMPOSITOR_HD cold_ms={coldMs:F1} warm_ms={warmMs:F1} footage_bytes={host.Footage.CachedBytes} scene_bytes={host.CachedBytes} peak_rss={process.PeakWorkingSet64}");
                Check(host.Footage.CachedBytes <= CompositeFootageFrames.Budget && host.CachedBytes <= CompositeSceneRenderHost.FrameCacheBudget,
                    "Footage and scene capture caches remain within their budgets at 1080p");
                evaluator.clear_cache();
                var hdExporter = workspace.media_exporter;
                string hdExport = Path.Combine(folder, "two_plates_hd.mp4");
                if (!hdExporter.StartQueuedRender(performance, hdExport, "mp4", ffmpeg,
                        new CompositeWorkspaceExporter.RenderRange(first, last, 5, hd.X, 16)) ||
                    !await Finished(new Signal(hdExporter, CompositeWorkspaceExporter.SignalName.completed)))
                    throw new IOException("Failed to export the multilayer HD composition. " + workspace.status.Text);
                string hdStream = RunMedia(ffprobe, "-v", "error", "-count_frames", "-select_streams", "v:0",
                    "-show_entries", "stream=width,height,nb_read_frames", "-of", "csv=p=0", hdExport);
                Check(hdStream == "1920,1080,2", "The masked two-plate timeline encodes two full-resolution 1080p frames");
            }
            evaluator.clear_cache();

            using var shot = new CompositingDocument { title = "Creature on recorded plate", canvas_size = delivery, duration = .8, frame_rate = 5 };
            using var graph = new CompositeGraph();
            var plateLayer = Source(shot, CompositeLayer.Kind.Video, "Recorded plate", shotPlate);
            var creatureLayer = Source(shot, CompositeLayer.Kind.Cgi, "Creature and catchers", cgiScene);
            var fogLayer = Source(shot, CompositeLayer.Kind.Cgi, "Timed smoke", fogScene);
            var holdout = Roto(shot, "Foreground holdout", .45f, .502f);
            creatureLayer.visible = fogLayer.visible = false;
            // The source's graph supplies the visible layer. Layer Source reads its underlying footage.
            plateLayer.processing_graph_id = graph.id;
            shot.graphs.Add(graph);

            var plate = Node(graph, "Layer Source", Link(plateLayer));
            var canvasPlate = Node(graph, CompositeWarpNodes.Reframe);
            var objectPass = Node(graph, "Layer Source", Link(creatureLayer));
            var shadows = Node(graph, "Scene Shadows", Link(creatureLayer));
            var reflection = Node(graph, "Scene Reflections", new Settings
                { ["layer_id"] = creatureLayer.id, ["receiver"] = reflector, ["opacity"] = .7, ["roughness"] = 0, ["fresnel"] = 0 });
            var smoke = Node(graph, "Scene Volumetrics", Link(fogLayer));
            var motion = Node(graph, "Scene Motion", Link(creatureLayer));
            var shadePlate = Node(graph, CompositeSurfaceNodes.Shadow, new Settings { ["strength"] = .75 });
            var mirrorPlate = Node(graph, CompositeSurfaceNodes.Reflection);
            var blur = Node(graph, "Motion Blur", new Settings { ["blur_mode"] = 3, ["shutter"] = 180, ["samples"] = 3 });
            var over = Node(graph, "Over");
            var volume = Node(graph, CompositeSurfaceNodes.Volumetric, new Settings { ["strength"] = .6 });
            var matte = Node(graph, "Roto Matte", Link(holdout));
            var foreground = Node(graph, "Mask");
            var restore = Node(graph, "Over");
            var grade = Node(graph, "Color Grade", new Settings { ["exposure"] = -.25, ["saturation"] = 1.08 });
            var grain = Node(graph, "Grain", new Settings { ["strength"] = .025 });
            var output = Node(graph, "Output");
            Wire(graph, plate, canvasPlate);
            Wire(graph, canvasPlate, shadePlate);
            Wire(graph, shadows, shadePlate, "shadow");
            Wire(graph, shadePlate, mirrorPlate);
            Wire(graph, reflection, mirrorPlate, "reflection");
            Wire(graph, objectPass, blur);
            Wire(graph, motion, blur, "motion", "motion");
            Wire(graph, blur, over, "foreground");
            Wire(graph, mirrorPlate, over, "background");
            Wire(graph, over, volume);
            Wire(graph, smoke, volume, "volume");
            Wire(graph, canvasPlate, foreground);
            Wire(graph, matte, foreground, "mask", "mask");
            Wire(graph, foreground, restore, "foreground");
            Wire(graph, volume, restore, "background");
            Wire(graph, restore, grade);
            Wire(graph, grade, grain);
            Wire(graph, grain, output);
            graph.output_node = output.id;
            Check(graph.compile_errors().Length == 0, "The saved-shot graph connects typed shadow, reflection, volumetric, matte and motion branches");

            async Task<float> PassPeak(CompositeGraphNode pass, Func<Color, float> channel, double time = first)
            {
                using var result = await Read(pass.kind, () => evaluator.evaluate_node_output(shot, graph, pass.id, time));
                using var image = result.image!;
                return Peak(image, channel);
            }
            float shadowPeak = await PassPeak(shadows, pixel => pixel.A);
            float reflectionPeak = await PassPeak(reflection, pixel => pixel.A);
            Check(shadowPeak > .4f && reflectionPeak > .35f, $"Independent live shadow and reflection passes contain the moving subject ({shadowPeak:F3}/{reflectionPeak:F3})");
            float smokePeak = await PassPeak(smoke, pixel => Math.Max(Math.Abs(pixel.R), Math.Abs(pixel.G)));
            float dryPeak = await PassPeak(smoke, pixel => pixel.A, last);
            float motionPeak = await PassPeak(motion, pixel => Math.Abs(pixel.R));
            Check(smokePeak > .02f && dryPeak < .01f && motionPeak > .2f,
                $"The smoke clears on cue and the actor's motion pass carries displacement ({smokePeak:F3}/{dryPeak:F3}/{motionPeak:F3})");

            using (var original = await Read("Foreground source", () => evaluator.evaluate_node_output(shot, graph, canvasPlate.id, first)))
            using (var originalImage = original.image!)
            using (var affected = await Read("Before foreground holdout", () => evaluator.evaluate_node_output(shot, graph, volume.id, first)))
            using (var affectedImage = affected.image!)
            using (var restored = await Read("After foreground holdout", () => evaluator.evaluate_node_output(shot, graph, restore.id, first)))
            using (var restoredImage = restored.image!)
            {
                bool restoresPlate = false, leavesExterior = true;
                for (int y = 65; y < 200; y += 5)
                {
                    var platePixel = originalImage.GetPixel(227, y);
                    restoresPlate |= Difference(platePixel, affectedImage.GetPixel(227, y)) > .06f &&
                        Difference(platePixel, restoredImage.GetPixel(227, y)) < .01f;
                    leavesExterior &= Difference(affectedImage.GetPixel(205, y), restoredImage.GetPixel(205, y)) < .01f;
                }
                Check(restoresPlate && leavesExterior, "The foreground roto restores affected plate pixels only inside its aligned coverage");
            }

            async Task WriteWitness(double time, string name)
            {
                using var result = await Read("Production shot", () => evaluator.evaluate(shot, time));
                using var image = result.image!;
                new CompositeOutputColor(shot, true).SavePng(result, Path.Combine(folder, name + ".png"));
            }
            await WriteWitness(first, "first");
            await WriteWitness(last, "last");
            await WriteWitness(first, "rewind");
            using var firstImage = Image.LoadFromFile(Path.Combine(folder, "first.png"));
            using var lastImage = Image.LoadFromFile(Path.Combine(folder, "last.png"));
            using var rewind = Image.LoadFromFile(Path.Combine(folder, "rewind.png"));
            Check(firstImage.GetData().SequenceEqual(rewind.GetData()) && !firstImage.GetData().SequenceEqual(lastImage.GetData()),
                "Seeking the production shot backward restores its finished frame while the later frame reflects timeline changes");
            evaluator.clear_cache();

            var exporter = workspace.media_exporter;
            var range = new CompositeWorkspaceExporter.RenderRange(first, .8, 5, delivery.X, 14);
            if (!exporter.StartQueuedRender(shot, export, "mp4", ffmpeg, range) ||
                !await Finished(new Signal(exporter, CompositeWorkspaceExporter.SignalName.completed)))
                throw new IOException("Failed to encode the production shot. " + workspace.status.Text);
            string frames = RunMedia(ffprobe, "-v", "error", "-count_frames", "-select_streams", "v:0",
                "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", export);
            RunMedia(ffmpeg, "-nostdin", "-v", "error", "-threads", "1", "-i", export, "-threads", "1",
                Path.Combine(folder, "decoded_%d.png"));
            using var decodedFirst = Image.LoadFromFile(Path.Combine(folder, "decoded_1.png"));
            using var decodedLast = Image.LoadFromFile(Path.Combine(folder, "decoded_3.png"));
            float MeanError(Image expected, Image actual)
            {
                if (actual == null || actual.GetSize() != delivery) return float.PositiveInfinity;
                float sum = 0;
                int count = 0;
                for (int y = 3; y < delivery.Y; y += 7)
                for (int x = 3; x < delivery.X; x += 7)
                {
                    sum += Difference(expected.GetPixel(x, y), actual.GetPixel(x, y));
                    count += 3;
                }
                return sum / count;
            }
            float firstError = MeanError(firstImage, decodedFirst), lastError = MeanError(lastImage, decodedLast);
            Check(frames == "3" && firstError < .045f && lastError < .045f,
                $"Encoded first and last frames match the rendered shadow, reflection, smoke and grade ({firstError:F4}/{lastError:F4})");
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
    }

    private static string SaveProductionScenes(string cgiPath, string smokePath)
    {
        var view = new Transform3D(new Basis(Vector3.Right, -Mathf.Atan2(2, 5)), new Vector3(0, 2, 5));
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var cgi = new ActorSceneData { editor_camera_transform = view };
        using var smoke = new ActorSceneData { editor_camera_transform = view };
        ActorData Place(ActorSceneData scene, string type, string name, Vector3 position, double duration = .8)
        {
            var actor = registry.get_definition(type)!.create_actor();
            actor.display_name = name;
            actor.set_value("position", position);
            scene.actors.Add(actor);
            scene.clips.Add(ActorClip.create(actor, 0, duration));
            return actor;
        }
        using var surface = registry.get_object_definition("material")!.create_object();
        surface.set_value("emission_enabled", true);
        surface.set_value("emission_color", new Color(.37f, .62f, .16f));
        surface.set_value("emission_energy", .6);
        using var eyePaint = registry.get_object_definition("material")!.create_object();
        eyePaint.set_value("emission_enabled", true);
        eyePaint.set_value("emission_color", new Color(.85f, .55f, .13f));
        eyePaint.set_value("emission_energy", 1.1);
        void Part(string name, Vector3 center, Vector3 scale, ActorObjectData paint)
        {
            var part = Place(cgi, "basic_shape", name, center);
            part.set_value("shape", 1);
            part.set_value("scale", scale);
            part.set_value("material", ActorObjectReference.from_object(paint));
            var move = new ActorAnimationTrack { path = new[] { "position" } };
            move.keys.Add(new ActorKeyframe { time = 0, value = center - Vector3.Right * .62f });
            move.keys.Add(new ActorKeyframe { time = .8, value = center + Vector3.Right * .62f });
            part.animation_tracks.Add(move);
        }
        Part("Body", new Vector3(0, .67f, 0), new Vector3(.75f, .81f, .55f), surface);
        Part("Head", new Vector3(0, 1.26f, .17f), new Vector3(.58f, .52f, .55f), surface);
        Part("Left eye", new Vector3(-.18f, 1.32f, .42f), Vector3.One * .15f, eyePaint);
        Part("Right eye", new Vector3(.18f, 1.32f, .42f), Vector3.One * .15f, eyePaint);
        Part("Left foot", new Vector3(-.29f, .19f, .13f), new Vector3(.3f, .31f, .42f), surface);
        Part("Right foot", new Vector3(.29f, .19f, .13f), new Vector3(.3f, .31f, .42f), surface);
        Place(cgi, "shadow_catcher", "Ground shadow receiver", Vector3.Zero).set_value("plane_size", new Vector2(8, 8));
        var reflector = Place(cgi, "reflection_catcher", "Floor reflection receiver", Vector3.Zero);
        reflector.set_value("plane_size", new Vector2(6, 8));
        var key = Place(cgi, "directional_light", "Creature key", Vector3.Zero);
        key.set_value("rotation", new Vector3(-67, -25, 0));
        key.set_value("energy", 2.0);
        key.set_value("shadows", true);
        key.set_value("shadow_normal_bias", 0.0);
        key.set_value("shadow_bias", .01);
        key.set_value("shadow_max_distance", 20.0);

        using var white = registry.get_object_definition("material")!.create_object();
        white.set_value("emission_enabled", true);
        white.set_value("emission_color", Colors.White);
        white.set_value("emission_energy", 1.0);
        var backdrop = Place(smoke, "basic_shape", "Smoke capture backdrop", view.Origin - view.Basis.Z * 7);
        backdrop.set_value("scale", new Vector3(4, 3, .2f));
        backdrop.set_value("material", ActorObjectReference.from_object(white));
        var fog = Place(smoke, "fog_volume", "Ground smoke", view.Origin - view.Basis.Z * 4, .5);
        fog.set_value("volume_size", new Vector3(2.2f, 1.25f, 2.1f));
        fog.set_value("density", .65);
        using var appearance = FogAppearance.definition().create_object();
        appearance.set_value("color", new Color(.68f, .72f, .76f));
        appearance.set_value("emission", new Color(.23f, .25f, .28f));
        fog.set_value("appearance", ActorObjectReference.from_object(appearance));

        if (ResourceSaver.Save(cgi, cgiPath) != Error.Ok || ResourceSaver.Save(smoke, smokePath) != Error.Ok)
            throw new IOException("Failed to save the editable CGI or smoke scene.");
        return reflector.id;
    }
}
