using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using Godot;
using Settings = Godot.Collections.Dictionary;

// This is a real-source integration test, not a synthetic substitute for footage.
// CI stages the public recordings outside the repository. Only one live scene
// and one compositor are used, and frames are evaluated sequentially.
public partial class CgiRealFootageTest : Node
{
    private int _checks, _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string label)
    {
        _checks++;
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", label);
    }

    private async Task<CompositeBuffer> Render(CompositingEvaluator evaluator,
        CompositingDocument document, CompositeGraph graph, CompositeGraphNode node, double time)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed.TotalSeconds < 55)
        {
            var buffer = evaluator.evaluate_node_output(document, graph, node.id, time);
            if (buffer?.image != null) return buffer;
            buffer?.Dispose();
            if (!CompositeSceneRenderHost.Pending(evaluator.last_error))
                throw new InvalidOperationException(node.kind + ": " + evaluator.last_error);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        var host = evaluator.SceneRenderer;
        throw new TimeoutException(node.kind + ": " + evaluator.last_error +
            $" · native cache={host?.CachedCaptureCount} captures/{host?.CachedBytes} bytes, " +
            $"hits={host?.CaptureCacheHits}, evictions={host?.CaptureEvictions}");
    }

    private static CompositeGraphNode NodeFor(CompositeGraph graph, string kind, Settings settings)
    {
        var node = new CompositeGraphNode { kind = kind, settings = settings };
        graph.nodes.Add(node);
        return node;
    }

    private static void Link(CompositeGraph graph, CompositeGraphNode from, string port,
        CompositeGraphNode to, string input)
    {
        graph.connections.Add(new CompositeGraphConnection
        {
            from_node = from.id, from_port = port, to_node = to.id, to_port = input
        });
    }

    // Reuse the actual point tracker, measured-anchor importer and metric
    // resection solver on recorded RGB pixels. Odometry is used only as an
    // independent comparison, never as a search prediction or solver seed.
    private async Task VerifyRecoveredMetricCamera(string footage, KiwiFootageDepthMap asset, Transform3D[] reference)
    {
        const int width = 320, height = 240;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var frames = await FootageTrackingDecode.Read(ActorVideo.executable("ffmpeg"),
            footage, width, height, 0, .61, timeout.Token, lowResource: true);
        Check(frames.Count >= 3, "Recorded RGB stream supplies independent camera-tracking observations");
        if (frames.Count < 3) return;
        var dimensions = new Vector2(width, height);
        using var tracked = new MotionTrackingDocument
        {
            footage = footage, source_frame_rate = 5, source_duration = 1,
            source_frame_size = new Vector2I(640, 480)
        };
        // Limit the computation to at most 72 anchors and three decoded
        // luma frames. No neural model or large reconstruction allocation.
        var seeds = FootagePointTracker.Detect(frames[0].Image, 100, accept: p =>
            p.X > 12 && p.Y > 12 && p.X < width - 13 && p.Y < height - 13 &&
            MotionTrackingWorkspace.MetricDepthAnchor(asset, (p + Vector2.One * .5f) / dimensions, out _))
            .Take(72).ToArray();
        var first = frames[0].Image;
        for (int i = 0; i < seeds.Length; i++)
        {
            var initial = seeds[i];
            var times = new List<double> { frames[0].Seconds };
            var points = new List<Vector2> { (initial + Vector2.One * .5f) / dimensions };
            var quality = new List<float> { 1 };
            var flags = new List<int> { 1 };
            var previous = initial;
            for (int ordinal = 1; ordinal <= 2; ordinal++)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var match = FootagePointTracker.Track(frames[ordinal - 1].Image, frames[ordinal].Image,
                    previous, previous, 9, 34, .75, timeout.Token);
                if (!match.Found) break;
                // Check the original reference too, rather than relying on
                // accumulated adjacent-frame matching alone.
                var cycle = FootagePointTracker.Track(frames[ordinal].Image, first,
                    match.Position, initial, 9, 20, .75, timeout.Token);
                if (!cycle.Found || cycle.Position.DistanceTo(initial) > 2) break;
                times.Add(frames[ordinal].Seconds);
                points.Add((match.Position + Vector2.One * .5f) / dimensions);
                quality.Add((float)match.Quality);
                flags.Add(0);
                previous = match.Position;
            }
            if (times.Count < 2) continue;
            tracked.tracks.Add(new Settings
            {
                ["id"] = $"recorded-{i}", ["title"] = $"Recorded feature {i}",
                ["times"] = times.ToArray(), ["points"] = points.ToArray(),
                ["quality"] = quality.ToArray(), ["flags"] = flags.ToArray()
            });
        }
        bool seeded = MotionTrackingWorkspace.SeedMetricDepthCamera(tracked, asset, .0001, out string error);
        Check(seeded && tracked.metric_scale_known && tracked.camera_samples.Count == 1,
            $"Measured depth creates a metric camera reference from the tracked RGB features ({tracked.reconstructed_points.Count}) · {error}");
        if (!seeded) return;
        var world = tracked.reconstructed_points.ToDictionary(row => row["track_id"].AsString(), row => row["position"].AsVector3());
        var pose = asset.CameraPose;
        for (int ordinal = 1; ordinal <= 2; ordinal++)
        {
            double time = frames[ordinal].Seconds;
            var observations = new List<FootageCameraResection.Observation>();
            foreach (var track in tracked.tracks)
            {
                if (!world.TryGetValue(track["id"].AsString(), out var point)) continue;
                foreach (var sample in MotionTrackingWorkspace.ReadSamples(track))
                    if (sample.Observed && Math.Abs(sample.Time - time) < .0001)
                        observations.Add(new FootageCameraResection.Observation(point, sample.Point));
            }
            var solved = FootageCameraResection.Solve(asset.Lens, observations.ToArray(),
                pose, .0125, timeout.Token);
            if (solved is not { } solution)
            {
                Check(false, $"Measured depth and RGB tracking recover camera frame {ordinal} from {observations.Count} observations");
                continue;
            }
            pose = solution.Camera;
            float translation = pose.Origin.DistanceTo(reference[ordinal].Origin);
            float rotation = Mathf.RadToDeg(MathF.Acos(Math.Clamp(
                (pose.Basis.X.Dot(reference[ordinal].Basis.X) + pose.Basis.Y.Dot(reference[ordinal].Basis.Y) +
                    pose.Basis.Z.Dot(reference[ordinal].Basis.Z) - 1) / 2, -1, 1)));
            Check(solution.Inliers >= 8 && solution.Error * height < 3 &&
                translation < .12f && rotation < 5,
                $"Recovered metric camera frame {ordinal} agrees with independent odometry: {solution.Inliers} inliers, " +
                $"reprojection {solution.Error * height:F2}px at tracking size, translation {translation:F3}m, rotation {rotation:F2}deg");
        }
    }

    private static float Difference(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    // Open3D's bundled odometry.log contains camera-to-world optical poses
    // for the same five RGB-D captures. Rebase them to the first Godot
    // camera, which lets the existing authored scene use its original scale.
    // These are supplied reference poses, not a Kiwi camera-tracking solve.
    private static Transform3D[] ReadRedwoodPoses(string fixture)
    {
        var rows = File.ReadLines(Path.Combine(fixture, "redwood", "odometry.log"))
            .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith("#"))
            .Take(26).ToArray();
        if (rows.Length != 25) throw new InvalidDataException("Expected five recorded RGB-D camera poses.");
        var poses = new Transform3D[5];
        var optical = new Basis(Vector3.Right, Vector3.Down, Vector3.Forward);
        for (int i = 0; i < poses.Length; i++)
        {
            var metadata = rows[i * 5].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (metadata.Length != 3 || metadata.Any(value =>
                !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
                throw new InvalidDataException("Invalid Redwood odometry record header.");
            var matrix = new float[16];
            for (int row = 0; row < 4; row++)
            {
                var fields = rows[i * 5 + row + 1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length != 4) throw new InvalidDataException("Invalid Redwood odometry matrix row.");
                for (int col = 0; col < 4; col++)
                    if (!float.TryParse(fields[col], NumberStyles.Float, CultureInfo.InvariantCulture,
                        out matrix[row * 4 + col]) || !float.IsFinite(matrix[row * 4 + col]))
                        throw new InvalidDataException("Invalid Redwood odometry value.");
            }
            var camera = new Transform3D(new Basis(
                new Vector3(matrix[0], matrix[4], matrix[8]),
                new Vector3(matrix[1], matrix[5], matrix[9]),
                new Vector3(matrix[2], matrix[6], matrix[10])) * optical,
                new Vector3(matrix[3], matrix[7], matrix[11]));
            if (Math.Abs(matrix[12]) + Math.Abs(matrix[13]) + Math.Abs(matrix[14]) +
                Math.Abs(matrix[15] - 1) > .0001f || !FootageCameraCalibration.ValidCamera(camera))
                throw new InvalidDataException("Redwood odometry is not a rigid transform.");
            poses[i] = new Transform3D(camera.Basis.Orthonormalized(), camera.Origin);
        }
        var inverse = poses[0].AffineInverse();
        for (int i = 0; i < poses.Length; i++) poses[i] = inverse * poses[i];
        poses[0] = Transform3D.Identity;
        return poses;
    }

    private static Vector3 WorldPoint(Vector2I pixel, float z) =>
        new((pixel.X - 319.5f) * z / 525, (239.5f - pixel.Y) * z / 525, -z);

    private static bool ProjectedWitness(FootageCameraCalibration.Intrinsics lens, Transform3D pose,
        Vector3 world, Vector2I size, out Vector2I pixel, out float viewZ)
    {
        viewZ = -(pose.AffineInverse() * world).Z;
        var uv = FootageCameraCalibration.Project(lens, pose, world);
        pixel = uv.IsFinite() ? new Vector2I((int)MathF.Floor(uv.X * size.X),
            (int)MathF.Floor(uv.Y * size.Y)) : new Vector2I(-1, -1);
        return uv.IsFinite() && float.IsFinite(viewZ) && viewZ > .1f &&
            pixel.X >= 8 && pixel.X < size.X - 8 && pixel.Y >= 8 && pixel.Y < size.Y - 8;
    }

    private static Vector2I FindDepth(float[] values, int x0, int x1, Func<Vector2I, float, bool>? accept = null)
    {
        const int w = 640, h = 480;
        // Only use measured, locally consistent depth. No hole filling or
        // invented measurements are allowed in the acceptance fixture.
        for (int y = 120; y < h - 100; y += 7)
            for (int x = x0; x < x1; x += 7)
            {
                float z = values[y * w + x];
                if (z < .7f || z > 4.5f) continue;
                bool valid = true;
                for (int dy = -3; dy <= 3 && valid; dy++)
                    for (int dx = -3; dx <= 3; dx++)
                        if (Math.Abs(values[(y + dy) * w + x + dx] - z) > .07f)
                        { valid = false; break; }
                if (valid && (accept == null || accept(new Vector2I(x, y), z))) return new Vector2I(x, y);
            }
        throw new InvalidDataException("The RGB-D fixture has no suitable measured depth patch.");
    }

    private async void Run()
    {
        var clock = Stopwatch.StartNew();
        CompositeSceneRenderHost? host = null;
        string scenePath = "user://cgi_real_fixture_" + ActorData.new_id() + ".tres";
        string surfaceScenePath = scenePath.Replace(".tres", "_catchers.tres");
        string depthPath = scenePath.Replace(".tres", "_depth.res");
        string secondDepthPath = scenePath.Replace(".tres", "_depth2.res");
        try
        {
            string fixture = OS.GetEnvironment("KIWI_CGI_FIXTURE_DIR");
            if (fixture.Length == 0)
                throw new InvalidOperationException("KIWI_CGI_FIXTURE_DIR must point to the staged real recordings.");
            if (RenderingServer.GetCurrentRenderingMethod() != "forward_plus")
                throw new InvalidOperationException("This fixture requires the native Forward+ depth pass.");
            var size = new Vector2I(640, 480);
            byte[] measured = File.ReadAllBytes(Path.Combine(fixture, "depth0.raw"));
            if (measured.Length != size.X * size.Y * 2)
                throw new InvalidDataException("Expected a 640x480 uint16 millimeter depth map.");
            var values = new float[size.X * size.Y];
            byte[] depthBytes = new byte[values.Length * sizeof(float)];
            for (int i = 0; i < values.Length; i++)
                values[i] = BinaryPrimitives.ReadUInt16LittleEndian(measured.AsSpan(i * 2, 2)) * .001f;
            System.Buffer.BlockCopy(values, 0, depthBytes, 0, depthBytes.Length);
            var poses = ReadRedwoodPoses(fixture);
            var measuredLens = new FootageCameraCalibration.Intrinsics(
                2 * Math.Atan(240.0 / 525) * 180 / Math.PI, 4.0 / 3, new Vector2(.5f, .5f));
            byte[] secondMeasured = File.ReadAllBytes(Path.Combine(fixture, "depth2.raw"));
            if (secondMeasured.Length != measured.Length)
                throw new InvalidDataException("Expected another aligned 640x480 uint16 depth map.");
            var secondValues = new float[values.Length];
            int witnessIndex = -1;
            for (int i = 0; i < values.Length; i++)
            {
                float z = BinaryPrimitives.ReadUInt16LittleEndian(secondMeasured.AsSpan(i * 2, 2)) * .001f;
                secondValues[i] = z;
                if (witnessIndex < 0 && z > 0 && values[i] > 0 && Math.Abs(z - values[i]) > .02f)
                    witnessIndex = i;
            }
            // Choose independently observed witnesses that remain in frame
            // and well separated from real depth discontinuities after camera
            // movement. Selection uses measurements, not rendered results.
            bool StableWitness(Vector2I point, float firstZ, float scale, Vector2I? avoid = null)
            {
                if (!ProjectedWitness(measuredLens, poses[2], WorldPoint(point, firstZ * scale),
                    size, out var projected, out float z)) return false;
                if (avoid is { } previous && ((Vector2)projected).DistanceTo(previous) < 50) return false;
                float recorded = secondValues[projected.Y * size.X + projected.X];
                if (recorded < .35f || Math.Abs(recorded - z) < Math.Max(.1f, z * .12f)) return false;
                for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    if (Math.Abs(secondValues[(projected.Y + dy) * size.X + projected.X + dx] - recorded) > .07f)
                        return false;
                return true;
            }
            Vector2I nearPoint = FindDepth(values, 140, 270, (p, z) => StableWitness(p, z, .65f));
            ProjectedWitness(measuredLens, poses[2], WorldPoint(nearPoint,
                values[nearPoint.Y * size.X + nearPoint.X] * .65f), size, out var nearSecond, out _);
            Vector2I farPoint = FindDepth(values, 370, 500, (p, z) => StableWitness(p, z, 1.4f, nearSecond));
            float nearZ = values[nearPoint.Y * size.X + nearPoint.X] * .65f;
            float farZ = values[farPoint.Y * size.X + farPoint.X] * 1.4f;
            using var scene = new ActorSceneData();
            void AddActor(ActorData actor)
            {
                scene.actors.Add(actor);
                scene.clips.Add(ActorClip.create(actor, 0, 2));
            }
            // Redwood PrimeSense calibration: fx=fy=525, cx=319.5, cy=239.5.
            // The centered normalized principal point uses pixel centers.
            var camera = new ActorData { id = ActorData.new_id(), type_id = "camera_3d", display_name = "RGB-D calibrated camera" };
            camera.set_value("position", Vector3.Zero);
            camera.set_value("rotation", Vector3.Zero);
            camera.set_value("fov", 2 * Math.Atan(240.0 / 525) * 180 / Math.PI);
            camera.set_value("lens_center", new Vector2(.5f, .5f));
            AddActor(camera);
            using var materialOperations = new ActorDataOperations();
            void AddSubject(Vector2I p, float z, Color tint, float metal, float roughness)
            {
                var actor = new ActorData { id = ActorData.new_id(), type_id = "basic_shape", display_name = "Calibrated CGI" };
                actor.set_value("position", WorldPoint(p, z));
                actor.set_value("box_size", Vector3.One * (z * .055f));
                // The scene owns this embedded resource until serialization.
                // Disposing its managed wrapper here invalidates the exported reference.
                var material = new ActorObjectData { type_id = "material" };
                material.set_value("metallic", metal);
                material.set_value("roughness", roughness);
                material.set_value("emission_enabled", true);
                material.set_value("emission_color", tint);
                material.set_value("emission_energy", 3.0);
                actor.set_value("material", materialOperations.from_object(material));
                AddActor(actor);
            }
            AddSubject(nearPoint, nearZ, new Color(1, .02f, .03f), 0, .8f);
            AddSubject(farPoint, farZ, new Color(.03f, .8f, 1), .8f, .2f);
            var lamp = new ActorData { id = ActorData.new_id(), type_id = "directional_light", display_name = "CGI key" };
            lamp.set_value("energy", 2.0);
            lamp.set_value("rotation", new Vector3(-35, -25, 0));
            AddActor(lamp);
            if (ResourceSaver.Save(scene, scenePath) != Error.Ok)
                throw new IOException("Could not save the temporary native CGI scene.");
            host = new CompositeSceneRenderHost();
            AddChild(host);
            using var evaluator = new CompositingEvaluator { SceneRenderer = host };
            using var document = new CompositingDocument { canvas_size = size, duration = 2, frame_rate = 5 };
            using var graph = new CompositeGraph();
            var plateLayer = (CompositeLayer)document.add_layer((int)CompositeLayer.Kind.Video, "Recorded indoor plate");
            plateLayer.source_path = Path.Combine(fixture, "indoor.mp4");
            var cgiLayer = (CompositeLayer)document.add_layer((int)CompositeLayer.Kind.Cgi, "Native CGI");
            cgiLayer.source_path = scenePath;
            cgiLayer.settings["live_scene"] = true;
            var plate = NodeFor(graph, "Layer Source", new Settings { ["layer_id"] = plateLayer.id });
            var beauty = NodeFor(graph, "Layer Source", new Settings { ["layer_id"] = cgiLayer.id });
            var nativeDepth = NodeFor(graph, "Scene Depth", new Settings { ["layer_id"] = cgiLayer.id, ["camera_reference"] = "redwood-frame0" });
            using var measuredImage = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, depthBytes);
            using var texture = ImageTexture.CreateFromImage(measuredImage);
            var realDepth = NodeFor(graph, "Depth Map", new Settings { ["texture"] = texture, ["camera_reference"] = "redwood-frame0" });
            var compare = NodeFor(graph, "Depth Compare", new Settings { ["softness"] = 0.0, ["hide_unknown"] = true });
            var over = NodeFor(graph, "Over", new Settings());
            var output = NodeFor(graph, "Output", new Settings());
            Link(graph, beauty, "image", compare, "image");
            Link(graph, realDepth, "depth", compare, "depth");
            Link(graph, nativeDepth, "depth", compare, "foreground_depth");
            Link(graph, compare, "image", over, "foreground");
            Link(graph, plate, "image", over, "background");
            Link(graph, over, "image", output, "image");
            graph.output_node = output.id;
            Check(graph.compile_errors().Length == 0, "Real footage graph has compatible typed ports");
            using (var decoded = await Render(evaluator, document, graph, plate, 0))
            using (var rendered = await Render(evaluator, document, graph, beauty, 0))
            using (var depth = await Render(evaluator, document, graph, nativeDepth, 0))
            using (var masked = await Render(evaluator, document, graph, compare, 0))
            using (var composite = await Render(evaluator, document, graph, output, 0))
            {
                var src = decoded.image!;
                var b = rendered.image!;
                var d = depth.image!;
                var m = masked.image!;
                var c = composite.image!;
                Check(src.GetSize() == size && Math.Abs(decoded.FootageTime) < .001,
                    "Recorded indoor frame decodes at source resolution and indexed PTS");
                Check(b.GetPixelv(nearPoint).A > .8f && b.GetPixelv(farPoint).A > .8f &&
                    b.GetPixel(0, 0).A < .05f, "Calibrated native camera projects both CGI subjects onto their measured pixels");
                Check(depth.depth_units == "meters" && Math.Abs(d.GetPixelv(nearPoint).R - nearZ) < nearZ * .09f &&
                    Math.Abs(d.GetPixelv(farPoint).R - farZ) < farZ * .09f,
                    "Native scene depth matches the metric camera placement at both surfaces");
                Check(m.GetPixelv(nearPoint).A > .8f && m.GetPixelv(farPoint).A < .02f,
                    "Measured real depth keeps front CGI visible and hides CGI behind real surfaces");
                Check(Difference(c.GetPixelv(nearPoint), src.GetPixelv(nearPoint)) > .1f &&
                    Difference(c.GetPixelv(farPoint), src.GetPixelv(farPoint)) < .005f &&
                    Difference(c.GetPixel(0, 0), src.GetPixel(0, 0)) < .005f,
                    "Final composite changes only visible CGI and preserves occluded and untouched real plate pixels");
            }
            // An aligned depth resource is valid only at the recorded frame.
            var depthAsset = new KiwiFootageDepthMap
            {
                Samples = measuredImage, SourceMethod = KiwiFootageDepthMap.Method.Stereo,
                FootagePath = plateLayer.source_path, SourceTime = 0, ValidFraction = .8,
                DepthUnits = 1, HasAlignedCamera = true, CameraPose = Transform3D.Identity,
                VerticalFov = 2 * Math.Atan(240.0 / 525) * 180 / Math.PI,
                LensAspect = 4.0 / 3, Principal = new Vector2(.5f, .5f)
            };
            if (ResourceSaver.Save(depthAsset, depthPath) != Error.Ok)
                throw new IOException("Could not store the measured aligned depth fixture.");
            await VerifyRecoveredMetricCamera(plateLayer.source_path, depthAsset, poses);
            var aligned = NodeFor(graph, "Depth Map", new Settings
                { ["path"] = depthPath, ["layer_id"] = plateLayer.id });
            using (var firstDepth = await Render(evaluator, document, graph, aligned, 0))
                Check(Math.Abs(firstDepth.image!.GetPixelv(nearPoint).R - values[nearPoint.Y * size.X + nearPoint.X]) < .001,
                    "Aligned depth asset uses the measured source frame");
            using (var staleDepth = await Render(evaluator, document, graph, aligned, .41))
                Check(staleDepth.image!.GetPixelv(nearPoint).R == 0,
                    "Aligned depth never claims the first-frame geometry at a later recorded camera frame");

            // Independently recorded second-frame sensor data, with its
            // actual reference camera pose in the first-frame world.
            byte[] secondBytes = new byte[depthBytes.Length];
            if (witnessIndex < 0) throw new InvalidDataException("The recorded depth frames have no changed valid witness.");
            var witness = new Vector2I(witnessIndex % size.X, witnessIndex / size.X);
            float firstWitness = values[witnessIndex], secondWitness = secondValues[witnessIndex];
            System.Buffer.BlockCopy(secondValues, 0, secondBytes, 0, secondBytes.Length);
            using var secondImage = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, secondBytes);
            // Construct an independent scripted resource rather than duplicating
            // a live, already saved object with an embedded Image reference.
            using (var secondAsset = new KiwiFootageDepthMap
            {
                Samples = secondImage, SourceMethod = KiwiFootageDepthMap.Method.Stereo,
                FootagePath = plateLayer.source_path, SourceTime = .4, ValidFraction = .8,
                DepthUnits = 1, HasAlignedCamera = true, CameraPose = poses[2],
                VerticalFov = depthAsset.VerticalFov, LensAspect = depthAsset.LensAspect,
                Principal = depthAsset.Principal
            })
                if (ResourceSaver.Save(secondAsset, secondDepthPath) != Error.Ok)
                    throw new IOException("Could not save the temporal depth fixture.");
            using var sequence = CompositeDepthSequence.Build(new[]{secondDepthPath,depthPath},out string sequenceError);
            Check(sequence!=null, "Build a sorted, lightweight measured-depth manifest: "+sequenceError);
            if(sequence==null)throw new InvalidOperationException(sequenceError);
            var sequenceNode=NodeFor(graph,"Depth Map",new Settings
                { [CompositeDepthSequence.Property]=sequence, ["layer_id"]=plateLayer.id });
            using(var first=await Render(evaluator,document,graph,sequenceNode,0))
            using(var gap=await Render(evaluator,document,graph,sequenceNode,.21))
            using(var next=await Render(evaluator,document,graph,sequenceNode,.41))
                Check(Math.Abs(first.image!.GetPixelv(witness).R-firstWitness)<.001 &&
                    gap.image!.GetPixelv(witness).R==0 &&
                    Math.Abs(next.image!.GetPixelv(witness).R-secondWitness)<.001,
                    "Depth sequence selects changing source measurements and never holds depth across an unmeasured frame");
            plateLayer.playback_speed=2;
            using(var retimed=await Render(evaluator,document,graph,sequenceNode,.21))
                Check(Math.Abs(retimed.image!.GetPixelv(witness).R-secondWitness)<.001,
                    "Depth sequence follows footage retiming rather than composition frame numbers");
            plateLayer.playback_speed=1;
            using(var rewind=await Render(evaluator,document,graph,sequenceNode,0))
                Check(Math.Abs(rewind.image!.GetPixelv(witness).R-firstWitness)<.001,
                    "Depth sequence rewinds without stale cached foreground geometry");

            // Exercise the production preset with actual footage and native scene.
            var calibration = new MotionTrackingDocument
            {
                footage = plateLayer.source_path, metric_scale_known = true,
                camera_fov = depthAsset.VerticalFov, camera_aspect = 4.0 / 3,
                camera_principal = new Vector2(.5f, .5f), source_frame_rate = 5
            };
            calibration.camera_samples.Add(new Settings { ["time"] = 0.0, ["pose"] = Transform3D.Identity });
            plateLayer.settings["tracking_document"] = calibration;
            // A depth raster remains tied to its measured projection. Edit
            // the solved focal length without touching the depth file and
            // verify the cached aligned depth is not silently reused.
            calibration.camera_fov += 6;
            using (var mismatched = evaluator.evaluate_node_output(document, graph, aligned.id, 0))
                Check(mismatched == null && evaluator.last_error.Contains("calibration does not match"),
                    "Aligned measured depth rejects a changed camera projection");
            calibration.camera_fov = depthAsset.VerticalFov;
            using (var corrected = await Render(evaluator, document, graph, aligned, 0))
                Check(Math.Abs(corrected.image!.GetPixelv(nearPoint).R - values[nearPoint.Y * size.X + nearPoint.X]) < .001,
                    "Restoring the matching calibration restores the measured depth");
            // The scene's authored camera remains fixed. Only the tracked
            // camera changes; the render and its cached geometry must follow.
            beauty.settings[CompositeCgiShot.Plate] = plateLayer.id;
            beauty.settings[CompositeCgiShot.Scene] = cgiLayer.id;
            nativeDepth.settings[CompositeCgiShot.Plate] = plateLayer.id;
            nativeDepth.settings[CompositeCgiShot.Scene] = cgiLayer.id;
            calibration.camera_samples[0]["pose"] = new Transform3D(Basis.Identity, new Vector3(30, 0, 0));
            using (var displaced = await Render(evaluator, document, graph, beauty, 0))
            using (var displacedDepth = await Render(evaluator, document, graph, nativeDepth, 0))
                Check(displaced.image!.GetPixelv(nearPoint).A < .01f &&
                    displacedDepth.image!.GetPixelv(nearPoint).R == 0,
                    "Solved camera overrides the unrelated authored camera for both color and depth");
            calibration.camera_samples[0]["pose"] = Transform3D.Identity;
            using (var restored = await Render(evaluator, document, graph, beauty, 0))
                Check(restored.image!.GetPixelv(nearPoint).A > .8f,
                    "Editing the solved pose invalidates the render cache and restores the projected object");
            var matteLayer = (CompositeLayer)document.add_layer((int)CompositeLayer.Kind.Mask, "Original foreground holdout");
            using var matteRaster = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8);
            matteRaster.Fill(Colors.Transparent);
            matteRaster.FillRect(new Rect2I(nearPoint - new Vector2I(20, 20), new Vector2I(41, 41)), Colors.White);
            matteLayer.source_image = ImageTexture.CreateFromImage(matteRaster);
            matteLayer.position = (Vector2)size * .5f;
            matteLayer.settings[CompositeSubjectMatte.CanvasMatte] = true;
            matteLayer.settings[CompositeRotoTiming.Property] = plateLayer.id;
            var preset = System.Linq.Enumerable.Single(CompositeGraphPresets.Library,
                entry => entry.Kind == CompositeGraphPresets.Kind.CalibratedMeasuredShotMatte);
            using var shot = CompositeGraphPresets.Build(preset, new[] { cgiLayer.id, plateLayer.id, matteLayer.id }, sequence);
            // Exercise the actual artist-facing graph preset, including typed
            // rectification and proxy/measurement merging. No manual rewiring.
            var shotOutput = (CompositeGraphNode)shot.node(shot.output_node)!;
            Check(shot.compile_errors().Length == 0, "The full calibrated shot accepts a measured real-world depth asset");
            var shotPlateNode = System.Linq.Enumerable.Single(
                System.Linq.Enumerable.OfType<CompositeGraphNode>(shot.nodes),
                n => n.kind == "Layer Source" && n.settings.GetValueOrDefault("layer_id", "").AsString() == plateLayer.id);
            var mergeDepth = System.Linq.Enumerable.Single(
                System.Linq.Enumerable.OfType<CompositeGraphNode>(shot.nodes), n => n.kind == CompositeDepthNodes.Merge);
            using (var original = await Render(evaluator, document, graph, plate, 0))
            using (var canvasPlate = await Render(evaluator, document, shot, shotPlateNode, 0))
                Check(original.coordinate_domain == "source" && canvasPlate.coordinate_domain == "canvas" &&
                    canvasPlate.image!.GetSize() == size && Math.Abs(canvasPlate.FootageTime - original.FootageTime) < .001 &&
                    Difference(canvasPlate.image.GetPixelv(nearPoint), original.image!.GetPixelv(nearPoint)) < .00001f,
                    "Tagged CGI plate preserves exact native pixels and indexed time while aligning its coordinate domain");
            // The native proxy pass has not yet been captured for this graph.
            // Explicitly exercise the asynchronous state before waiting on it.
            using (var queuedMerge = evaluator.evaluate_node_output(document, shot, mergeDepth.id, 0))
                Check(queuedMerge == null && CompositeSceneRenderHost.Pending(evaluator.last_error),
                    "Depth Merge preserves the pending native capture instead of reporting an invalid depth input");
            using (var mergedDepth = await Render(evaluator, document, shot, mergeDepth, 0))
                Check(mergedDepth.coordinate_domain == "canvas" && mergedDepth.image!.GetSize() == size &&
                    Math.Abs(mergedDepth.image.GetPixelv(nearPoint).R - values[nearPoint.Y * size.X + nearPoint.X]) < .001,
                    "Measured and native proxy depth merge in the same composition raster");
            using (var original = await Render(evaluator, document, graph, plate, 0))
            using (var held = await Render(evaluator, document, shot, shotOutput, 0))
                Check(Difference(held.image!.GetPixelv(nearPoint), original.image!.GetPixelv(nearPoint)) < .005f &&
                    Difference(held.image.GetPixelv(farPoint), original.image.GetPixelv(farPoint)) < .005f,
                    "Original-plate holdout restores foreground pixels over the complete calibrated CGI graph");
            matteLayer.opacity = 0;
            using (var original = await Render(evaluator, document, graph, plate, 0))
            using (var visible = await Render(evaluator, document, shot, shotOutput, 0))
                Check(Difference(visible.image!.GetPixelv(nearPoint), original.image!.GetPixelv(nearPoint)) > .1f &&
                    Difference(visible.image.GetPixelv(farPoint), original.image.GetPixelv(farPoint)) < .005f,
                    "Editing foreground coverage reveals the visible CGI without exposing the measured occluded CGI");
            // Verify the actual preset's screen-space emission holdout before
            // applying a blur to the visible emission. The hidden material
            // must not create a glow through the measured foreground.
            var emission = System.Linq.Enumerable.Single(
                System.Linq.Enumerable.OfType<CompositeGraphNode>(shot.nodes), n => n.kind == "Scene Emission");
            var emissionConnection = System.Linq.Enumerable.Single(
                System.Linq.Enumerable.OfType<CompositeGraphConnection>(shot.connections),
                c => c.from_node == emission.id && c.to_port == "image");
            var emissionHoldout = (CompositeGraphNode)shot.node(emissionConnection.to_node)!;
            using (var emissive = await Render(evaluator, document, shot, emissionHoldout, 0))
                Check(emissionHoldout.kind == "Depth Compare" &&
                    emissive.image!.GetPixelv(nearPoint).A > .5f &&
                    emissive.image.GetPixelv(farPoint).A < .02f,
                    "Measured foreground occludes the emissive contribution before shutter sampling and screen-space spill");
            // Test off-center native camera projection independently of the
            // photographed plate (the edited intrinsics are a test witness,
            // not a claim about the real lens).
            calibration.camera_principal = new Vector2(.57f, .44f);
            var shiftedLens = MotionTrackingWorkspace.Lens(calibration);
            ProjectedWitness(shiftedLens, Transform3D.Identity, WorldPoint(nearPoint, nearZ),
                size, out var shifted, out _);
            using (var offCenter = await Render(evaluator, document, graph, beauty, 0))
            using (var offCenterDepth = await Render(evaluator, document, graph, nativeDepth, 0))
                Check(shifted.X >= 0 && shifted.X < size.X && shifted.Y >= 0 && shifted.Y < size.Y &&
                    offCenter.image!.GetPixelv(shifted).A > .8f &&
                    Math.Abs(offCenterDepth.image!.GetPixelv(shifted).R - nearZ) < nearZ * .09f,
                    "Native off-center calibrated camera aligns beauty and metric depth with the numerical projection");
            calibration.camera_principal = measuredLens.Principal;

            // Drive the same graph with the supplied real camera trajectory.
            // Only the original source-time camera changes; virtual geometry
            // remains fixed in the first-frame world. Reference poses and
            // sensor depth are independent of native render results.
            for (int i = 1; i < poses.Length; i++)
                calibration.camera_samples.Add(new Settings { ["time"] = i / 5.0, ["pose"] = poses[i] });
            var worldNear = WorldPoint(nearPoint, nearZ);
            var worldFar = WorldPoint(farPoint, farZ);
            bool nearInFrame = ProjectedWitness(measuredLens, poses[2], worldNear, size, out var movingNear, out float movingNearZ);
            bool farInFrame = ProjectedWitness(measuredLens, poses[2], worldFar, size, out var movingFar, out float movingFarZ);
            Check(nearInFrame && farInFrame &&
                Math.Max(((Vector2)movingNear).DistanceTo(nearPoint), ((Vector2)movingFar).DistanceTo(farPoint)) > 2,
                "Recorded camera odometry gives a measurable change in both authored world anchors");
            if (!nearInFrame || !farInFrame) throw new InvalidDataException("Recorded camera witnesses fell outside the image.");
            var shotBeautySource = shot.nodes.OfType<CompositeGraphNode>().Single(n =>
                n.kind == "Layer Source" && n.settings.GetValueOrDefault("layer_id", "").AsString() == cgiLayer.id);
            var beautyConnection = shot.connections.OfType<CompositeGraphConnection>().Single(c =>
                c.from_node == shotBeautySource.id && c.to_port == "image");
            var beautyHoldout = (CompositeGraphNode)shot.node(beautyConnection.to_node)!;
            using (var actualBeauty = await Render(evaluator, document, graph, beauty, .41))
            using (var actualDepth = await Render(evaluator, document, graph, nativeDepth, .41))
            using (var measuredMerge = await Render(evaluator, document, shot, mergeDepth, .41))
            using (var visibility = await Render(evaluator, document, shot, beautyHoldout, .41))
            using (var realPlate = await Render(evaluator, document, shot, shotPlateNode, .41))
            using (var realComposite = await Render(evaluator, document, shot, shotOutput, .41))
            {
                Check(Math.Abs(realPlate.FootageTime - .4) < .001 &&
                    actualBeauty.image!.GetPixelv(movingNear).A > .8f && actualBeauty.image.GetPixelv(movingFar).A > .8f &&
                    Math.Abs(actualDepth.image!.GetPixelv(movingNear).R - movingNearZ) < movingNearZ * .09f &&
                    Math.Abs(actualDepth.image.GetPixelv(movingFar).R - movingFarZ) < movingFarZ * .09f,
                    "Real camera movement keeps static CGI anchored in the camera projection and native metric depth");
                void VerifyWitness(Vector2I point, float centerZ, string label)
                {
                    float recorded = secondValues[point.Y * size.X + point.X];
                    float nativeZ = actualDepth.image!.GetPixelv(point).R;
                    float merged = measuredMerge.image!.GetPixelv(point).R;
                    var nativeColor = actualBeauty.image!.GetPixelv(point);
                    var maskedColor = visibility.image!.GetPixelv(point);
                    var background = realPlate.image!.GetPixelv(point);
                    var composited = realComposite.image!.GetPixelv(point);
                    bool expectedVisible = recorded > centerZ;
                    float expectedAlpha = expectedVisible ? nativeColor.A : 0;
                    // Both sources use straight scene-linear color and the
                    // decoded video plate is opaque. Check the actual Over
                    // equation, not whether two unrelated colors differ by
                    // an arbitrary minimum contrast.
                    Color expected = background.Lerp(nativeColor, expectedAlpha);
                    string detail = $"{label} {point}: sensor={recorded:F4}, merged={merged:F4}, center={centerZ:F4}, native={nativeZ:F4}, " +
                        $"expectedVisible={expectedVisible}, nativeAlpha={nativeColor.A:F4}, maskAlpha={maskedColor.A:F4}, " +
                        $"plate={background}, nativeColor={nativeColor}, output={composited}, expected={expected}";
                    Check(Math.Abs(merged - recorded) < .001f && nativeZ > 0 && Math.Abs(recorded - nativeZ) > .04f &&
                        expectedVisible == (recorded > nativeZ), "Independent moving-frame metric depth matches the merged raster · " + detail);
                    Check(beautyHoldout.kind == "Depth Compare" && Math.Abs(maskedColor.A - expectedAlpha) < .01f,
                        "Moving-frame CGI visibility matches the sensor measurement · " + detail);
                    Check(Difference(composited, expected) < .015f && Math.Abs(composited.A - 1) < .01f,
                        "Moving-frame final composite matches the expected linear Over equation · " + detail);
                }
                VerifyWitness(movingNear, movingNearZ, "near");
                VerifyWitness(movingFar, movingFarZ, "far");
            }
            using (var rewindCamera = await Render(evaluator, document, graph, beauty, 0))
                Check(rewindCamera.image!.GetPixelv(nearPoint).A > .8f,
                    "Reverse seek restores the first measured camera pose without stale geometry");

            // Compare a real plate composite with and without an authored
            // exposure while the solved camera moves. Retain only the small
            // witness patch while rendering the second result.
            var exposureControl = shot.nodes.OfType<CompositeGraphNode>().Single(n =>
                n.settings.GetValueOrDefault(CompositeCgiShot.ShutterControl, "").AsString() == "exposure");
            const int radius = 24;
            const int diameter = radius * 2 + 1;
            var patchOrigin = new Vector2I(Math.Clamp(movingNear.X - radius, 0, size.X - diameter),
                Math.Clamp(movingNear.Y - radius, 0, size.Y - diameter));
            var unblurred = new Color[diameter * diameter];
            using (var sharp = await Render(evaluator, document, shot, shotOutput, .41))
            {
                for (int y = 0; y < diameter; y++)
                for (int x = 0; x < diameter; x++)
                    unblurred[y * diameter + x] = sharp.image!.GetPixel(patchOrigin.X + x, patchOrigin.Y + y);
            }
            exposureControl.settings["value"] = .18;
            try
            {
                using var blurred = await Render(evaluator, document, shot, shotOutput, .41);
                float largestChange = 0;
                for (int y = 0; y < diameter; y++)
                for (int x = 0; x < diameter; x++)
                    largestChange = Math.Max(largestChange, Difference(unblurred[y * diameter + x],
                        blurred.image!.GetPixel(patchOrigin.X + x, patchOrigin.Y + y)));
                using var plateFrame = await Render(evaluator, document, shot, shotPlateNode, .41);
                Check(largestChange > .01f &&
                    Difference(blurred.image!.GetPixel(4, 4), plateFrame.image!.GetPixel(4, 4)) < .005f &&
                    Math.Abs(plateFrame.FootageTime - .4) < .001,
                    $"Active physical shutter changes the CGI on a moving real plate and preserves the indexed background ({largestChange:F4})");
            }
            finally
            {
                exposureControl.settings["value"] = 0.0;
                evaluator.clear_cache();
                host.InvalidateSceneCaptures();
            }

            // Exercise larger output rasters sequentially without keeping
            // multiple high-resolution composites alive. These are 4:3
            // compositions at 720/1080 lines, not native HD source footage.
            foreach (var outputSize in new[] { new Vector2I(960, 720), new Vector2I(1440, 1080) })
            {
                document.canvas_size = outputSize;
                evaluator.clear_cache();
                host.InvalidateSceneCaptures();
                var scaledNear = new Vector2I((int)((nearPoint.X + .5) * outputSize.X / size.X),
                    (int)((nearPoint.Y + .5) * outputSize.Y / size.Y));
                var scaledFar = new Vector2I((int)((farPoint.X + .5) * outputSize.X / size.X),
                    (int)((farPoint.Y + .5) * outputSize.Y / size.Y));
                Color nearPlate, farPlate;
                using (var fitted = await Render(evaluator, document, shot, shotPlateNode, 0))
                {
                    using var fittedImage = fitted.image!;
                    Check(fittedImage.GetSize() == outputSize && fitted.coordinate_domain == "canvas" &&
                        Math.Abs(fitted.FootageTime) < .001,
                        $"Calibrated plate retains presentation time at {outputSize.X}x{outputSize.Y}");
                    nearPlate = fittedImage.GetPixelv(scaledNear);
                    farPlate = fittedImage.GetPixelv(scaledFar);
                }
                var watch = Stopwatch.StartNew();
                using (var composite = await Render(evaluator, document, shot, shotOutput, 0))
                {
                    using var pixels = composite.image!;
                    Check(pixels.GetSize() == outputSize &&
                        Difference(pixels.GetPixelv(scaledNear), nearPlate) > .1f &&
                        Difference(pixels.GetPixelv(scaledFar), farPlate) < .005f,
                        $"Full calibrated shot preserves alignment and measured occlusion at {outputSize.X}x{outputSize.Y}");
                }
                using var process = Process.GetCurrentProcess();
                GD.Print($"CGI_REAL output={outputSize.X}x{outputSize.Y} elapsed_ms={watch.ElapsedMilliseconds} scene_cache_bytes={host.CachedBytes} footage_cache_bytes={host.Footage.CachedBytes} peak_rss_bytes={process.PeakWorkingSet64}");
                foreach (var timing in host.PassTimings)
                    GD.Print($"CGI_REAL pass={timing.Key} ms={timing.Value.Milliseconds:F2}");
                evaluator.clear_cache();
                host.InvalidateSceneCaptures();
            }
            document.canvas_size = size;
            // The five recorded RGB frames are a fixture montage at 5 fps,
            // not a claim about the original capture cadence or a camera solve.
            using (var later = await Render(evaluator, document, graph, plate, .41))
                Check(Math.Abs(later.FootageTime - .4) < .001, "Recorded indoor seek selects the correct indexed source frame");
            using (var seekBack = await Render(evaluator, document, graph, plate, 0))
                Check(Math.Abs(seekBack.FootageTime) < .001, "Reverse seek restores the first recorded frame");

            // Author a receiving surface and a visible subject on this
            // calibrated real plate, then render the native surface passes
            // and the preset output from the same scene and source frame.
            float receiverZ = nearZ * .70f;
            var receiverSubject = new Vector2I(370, 232);
            AddSubject(receiverSubject, receiverZ, new Color(.12f, .8f, .3f), .25f, .42f);
            foreach (string kind in new[] { "shadow_catcher", "reflection_catcher" })
            {
                var receiver = new ActorData { id = ActorData.new_id(), type_id = kind, display_name = kind };
                // Include both the contact shadow below the subject and the
                // reflected ray intersection roughly halfway to the camera.
                receiver.set_value("position", new Vector3(receiverZ * .1f, -receiverZ * .10f, -receiverZ * .76f));
                receiver.set_value("plane_size", new Vector2(receiverZ * .75f, receiverZ * 1.25f));
                AddActor(receiver);
            }
            lamp.set_value("shadows", true);
            lamp.set_value("rotation", new Vector3(-63, -20, 0));
            lamp.set_value("shadow_normal_bias", 0.0);
            lamp.set_value("shadow_bias", .001);
            if (ResourceSaver.Save(scene, surfaceScenePath) != Error.Ok)
                throw new IOException("Could not save the real-plate catcher fixture.");
            cgiLayer.source_path = surfaceScenePath;
            evaluator.clear_cache();
            host.InvalidateSceneCaptures();
            bool HasContribution(Image image)
            {
                var extent = image.GetSize();
                for (int y = 0; y < extent.Y; y++)
                for (int x = 0; x < extent.X; x++)
                    if (image.GetPixel(x, y).A > .025f) return true;
                return false;
            }
            foreach (string kind in new[] { "Scene Shadows", "Scene Reflections" })
            {
                var pass = shot.nodes.OfType<CompositeGraphNode>().Single(n => n.kind == kind);
                using var contribution = await Render(evaluator, document, shot, pass, 0);
                Check(HasContribution(contribution.image!), $"{kind} contributes pixels in the calibrated recorded shot");
            }
            using (var inserted = await Render(evaluator, document, shot, shotOutput, 0))
            using (var original = await Render(evaluator, document, shot, shotPlateNode, 0))
                Check(Difference(inserted.image!.GetPixelv(receiverSubject), original.image!.GetPixelv(receiverSubject)) > .03f,
                    "The recorded-shot preset combines native surfaces and the inserted material over the real plate");

            // A separately recorded outdoor pedestrian clip exercises source
            // trim and retime independently of the RGB-D capture.
            plateLayer.source_path = Path.Combine(fixture, "outdoor.avi");
            plateLayer.start_time = .2;
            plateLayer.source_time_offset = .2;
            plateLayer.playback_speed = 2;
            document.canvas_size = new Vector2I(768, 576);
            evaluator.clear_cache();
            using (var outdoor = await Render(evaluator, document, graph, plate, .5))
            {
                Check(outdoor.image!.GetSize() == document.canvas_size &&
                    Math.Abs(outdoor.FootageTime - .8) < .101 &&
                    Math.Abs(evaluator.source_time_for_layer(plateLayer, .5) - .8) < .001,
                    "Real outdoor video uses its own source dimensions, trim and playback speed");
            }
            Check(host.Footage.CachedBytes <= CompositeFootageFrames.Budget, "Recorded footage cache remains within its byte budget");
            Check(host.CachedBytes <= CompositeSceneRenderHost.FrameCacheBudget && host.CachedCaptureCount <= 12,
                "Repeated CGI captures stay within the native cache's byte and entry budgets");
            GD.Print($"CGI_REAL native_cache_hits={host.CaptureCacheHits} native_cache_evictions={host.CaptureEvictions}");
            GD.Print($"CGI_REAL elapsed_ms={clock.ElapsedMilliseconds} footage_cache_bytes={host.Footage.CachedBytes} scene_cache_bytes={host.CachedBytes} peak_rss_bytes={Process.GetCurrentProcess().PeakWorkingSet64}");
            evaluator.clear_cache();
        }
        catch (Exception ex)
        {
            _failures++;
            GD.Print("FAIL CGI real footage: ", ex);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(host))
            {
                // Release detached editor resources while its viewport and
                // runtime children are still valid, before tree teardown.
                host!.InvalidateSceneCaptures();
                host.QueueFree();
            }
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Godot.DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(scenePath));
            Godot.DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(surfaceScenePath));
            Godot.DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(depthPath));
            Godot.DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(secondDepthPath));
            GD.Print($"CGI_REAL checks={_checks} failures={_failures}");
            GetTree().Quit(_failures == 0 ? 0 : 1);
        }
    }
}
