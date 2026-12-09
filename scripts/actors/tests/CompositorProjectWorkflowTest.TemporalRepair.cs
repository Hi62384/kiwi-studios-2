using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositorProjectWorkflowTest
{
    private async Task VerifyTemporalCleanPlate()
    {
        string ffmpeg = ActorVideo.executable("ffmpeg");
        if (ffmpeg.Length == 0) return;
        string folder = "user://clean_plate_" + ActorData.new_id();
        string path = folder.PathJoin("plate.mkv");
        const int width = 96, height = 72;
        var size = new Vector2I(width, height);
        var background = new Color(.1f, .72f, .18f);
        DirAccess.MakeDirRecursiveAbsolute(folder);
        using var template = Image.CreateEmpty(width, height, false, Image.Format.Rgb8);
        try
        {
            for (int i = 0; i < 4; i++)
            {
                template.Fill(background);
                template.FillRect(new Rect2I(0, 0, 10, 10), Colors.Magenta);
                template.FillRect(new Rect2I(43 + i * 6, 28, 4, 16), Colors.Cyan);
                if (i == 1) template.FillRect(new Rect2I(30, 20, 30, 34), Colors.Red);
                if (template.SavePng(folder.PathJoin($"plate_{i:D2}.png")) != Error.Ok)
                    throw new InvalidOperationException("The temporal repair fixture could not write its frame.");
            }
            using var log = new Godot.Collections.Array();
            string Native(string file) => ProjectSettings.GlobalizePath(file);
            int written = OS.Execute(ffmpeg, new[] { "-nostdin", "-v", "error", "-framerate", "8", "-i",
                Native(folder.PathJoin("plate_%02d.png")), "-threads", "1", "-c:v", "ffv1", Native(path) }, log, true);
            if (written != 0) throw new InvalidOperationException("The temporal repair fixture could not encode its footage.");
            var workspace = new CompositingWorkspace();
            AddChild(workspace);
            try
            {
                using var document = new CompositingDocument { canvas_size = size, frame_rate = 8, duration = .5 };
                var video = Add(document, CompositeLayer.Kind.Video, "Repair footage");
                video.source_path = path;
                var mask = Add(document, CompositeLayer.Kind.Mask, "Object area");
                using var shape = CompositeRoto.NewShape("Occluder");
                var positions = new[] { new Vector2(.30f, .24f), new Vector2(.65f, .24f), new Vector2(.65f, .78f), new Vector2(.30f, .78f) };
                CompositeRoto.SetPose(shape, CompositeRoto.At(shape, 0) with { Points = positions }, 0);
                mask.settings[CompositeRoto.Property] = new Godot.Collections.Array { shape };
                using var graph = new CompositeGraph();
                CompositeGraphNode Node(string kind, Settings? setting = null)
                {
                    var node = new CompositeGraphNode { kind = kind, settings = setting ?? new Settings() };
                    graph.nodes.Add(node);
                    return node;
                }
                void Connect(CompositeGraphNode source, CompositeGraphNode target, string input, string output) =>
                    graph.connections.Add(new CompositeGraphConnection { from_node = source.id, to_node = target.id,
                        from_port = output, to_port = input });
                var footage = Node("Layer Source", new Settings { ["layer_id"] = video.id });
                var matte = Node("Roto Matte", new Settings { ["layer_id"] = mask.id });
                var clean = Node("Clean Plate", new Settings { ["layer_id"] = video.id, ["source_time"] = 0.0,
                    ["reference_end"] = .375, ["reference_count"] = 5 });
                var sink = Node("Output");
                graph.output_node = sink.id;
                Connect(footage, clean, "image", "image");
                Connect(matte, clean, "mask", "mask");
                Connect(clean, sink, "image", "image");
                var evaluator = workspace.evaluator;
                CompositeBuffer? result;
                ulong wait = Time.GetTicksMsec() + 20000;
                do
                {
                    result = evaluator.evaluate_graph(document, graph, .125, true);
                    if (result != null || !CompositeSceneRenderHost.Pending(evaluator.last_error)) break;
                    await Frame();
                } while (Time.GetTicksMsec() < wait);
                using (result)
                {
                    var image = result?.image;
                    Color repaired = image?.GetPixel(45, 36) ?? Colors.Transparent;
                    Color corner = image?.GetPixel(3, 3) ?? Colors.Transparent;
                    Check(repaired.G > repaired.R + .3f && repaired.A > .99f && corner.R > .8f && corner.B > .8f,
                        $"A reference range removes a transient occluder and preserves pixels outside the matte ({repaired}/{corner}) {evaluator.last_error}");
                }
                using var tracking = new MotionTrackingDocument { footage = path };
                for (int i = 0; i < 4; i++)
                    tracking.planar_samples.Add(new Settings { ["time"] = i / 8.0,
                        ["matrix"] = new[] { 1.0, 0, i * 6.0 / width, 0, 1, 0, 0, 0, 1 } });
                video.settings["tracking_document"] = tracking;
                clean.settings["align"] = true;
                using var tracked = evaluator.evaluate_graph(document, graph, .125, true);
                var stripe = tracked?.image?.GetPixel(50, 35) ?? Colors.Transparent;
                Check(stripe.G > .86f && stripe.B > .86f && stripe.R < .08f,
                    $"Temporal repair aligns the reference range to the current frame before combining samples ({stripe}) {evaluator.last_error}");
                clean.settings["align"] = false;
                clean.settings["reference_end"] = .001;
                using var duplicateFrames = evaluator.evaluate_graph(document, graph, .125, true);
                Check(duplicateFrames == null && evaluator.last_error.Contains("three different"),
                    "Temporal repair requires distinct decoded source frames");
            }
            finally { workspace.QueueFree(); await Frame(); }
        }
        finally
        {
            foreach (string file in DirAccess.GetFilesAt(folder)) DirAccess.RemoveAbsolute(folder.PathJoin(file));
            DirAccess.RemoveAbsolute(folder);
        }
    }
}
