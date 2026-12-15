using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class SceneReconstructionTest : Node
{
    private int _checks, _failures, _trackedLearnedSuccesses;
    public override void _Ready() => Callable.From(Run).CallDeferred();
    private void Check(bool result, string message)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", message);
    }

    private async void Run()
    {
        var elapsed = Stopwatch.StartNew();
        try
        {
            string? meshMemory = System.Environment.GetEnvironmentVariable("KIWI_RECONSTRUCTION_MESH_MEMORY");
            if (meshMemory is "direct" or "buffered")
                CheckDepthMeshMemory(meshMemory == "buffered");
            else await RunChecks();
        }
        catch (Exception error) { Check(false, error.ToString()); }
        using var process = Process.GetCurrentProcess();
        GD.Print($"Reconstruction metrics: elapsed_ms={elapsed.ElapsedMilliseconds} peak_working_set_bytes={process.PeakWorkingSet64}");
        GD.Print($"Scene reconstruction checks={_checks} failures={_failures}");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    private async Task RunChecks()
    {
        CheckValidation();
        CheckStereoPrecision();
        CheckCalibratedStereo();
        CheckIndependentStereoPose();
        CheckStereoDepthProvenance();
        CheckConfidenceSurface();
        CheckDirectDepthRaster();
        CheckReconstructionOverlay();
        CheckExposure();
        CheckLargeRegistration();
        CheckSurfaceConsensus();
        CheckShotRange();
        CheckAxialShotRange();
        CheckDepthSampling();
        CheckStereoRecoveryConsensus();
        CheckSubjectExclusion();
        CheckLensGeometry();
        CheckUnknownBoardIntrinsics();
        CheckSweepPresentation();
        CheckAlignedSourceIdentity();
        CheckAlignedFusionEvidence();
        CheckDepthEditIdentity();
        CheckSimplification();
        CheckReconstructedCollisionProxy();
        CheckReconstructionPersistence();
        CheckMonocularCalibration();
        CheckLearnedPredictionSampling();
        CheckLearnedMultiview();
        if (System.Environment.GetEnvironmentVariable("KIWI_RECONSTRUCTION_HIGH_RES") == "1")
            await CheckHighResolutionSources();
        string? fixtures = System.Environment.GetEnvironmentVariable("KIWI_RECONSTRUCTION_FIXTURES");
        if (!string.IsNullOrEmpty(fixtures))
        {
            foreach (string name in new[] { "cones", "teddy" })
                await CheckCapturedSequence(fixtures, name);
            if (!string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable("KIWI_RECONSTRUCTION_MODEL")))
                Check(_trackedLearnedSuccesses >= 1,
                    $"Actual learned models and footage-solved landmarks produced independently cross-checked geometry in {_trackedLearnedSuccesses}/2 captured scenes");
        }
        else GD.Print("Captured sequence benchmarks not requested.");
        string? tum = System.Environment.GetEnvironmentVariable("KIWI_TUM_FIXTURES");
        if (!string.IsNullOrEmpty(tum)) await CheckMovingSequence(tum);
    }

    private void CheckDepthMeshMemory(bool buffered)
    {
        var size = new Vector2I(3840, 2160);
        using var image = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgbf);
        image.Fill(new Color(3, .95f, 0));
        var lens = new FootageCameraCalibration.Intrinsics(55, size.Aspect(), Vector2.One * .5f);
        var options = new FootageDepthMesher.RasterOptions(true, .25f, false, false, false, 0, 0, null, true);
        var elapsed = Stopwatch.StartNew();
        FootageDepthMesher.Geometry? mesh;
        if (buffered)
        {
            using var copy = (Image)image.Duplicate();
            byte[] bytes = copy.GetData();
            mesh = FootageDepthMesher.Build(MemoryMarshal.Cast<byte, float>(bytes), size, lens,
                Transform3D.Identity, 160, .2f, raster: options);
            GC.KeepAlive(bytes);
        }
        else
        {
            mesh = FootageDepthMesher.Build(image, lens, Transform3D.Identity, 160, .2f, false, false, options, 0, default);
        }
        Check(mesh is { Vertices.Length: > 0, Indices.Length: > 0 },
            $"{(buffered ? "Buffered" : "Direct")} depth mesh at 3840×2160 · {mesh?.Vertices.Length} points · " +
            $"{mesh?.Indices.Length / 3} triangles · meshing_ms={elapsed.ElapsedMilliseconds}");
    }

    private void CheckDirectDepthRaster()
    {
        var size = new Vector2I(29, 23);
        var lens = new FootageCameraCalibration.Intrinsics(52, 1.3, new Vector2(.42f, .56f));
        var samples = new float[size.X * size.Y * 3];
        var provenance = new byte[size.X * size.Y];
        Array.Fill(provenance, FootageDepthEdits.Measured);
        for (int i = 0; i < provenance.Length; i++)
        {
            samples[3 * i] = 3 + i % size.X * .005f;
            samples[3 * i + 1] = i % size.X == 11 ? 0 : .75f;
        }
        samples[0] = float.NaN;
        provenance[11] = FootageDepthEdits.Authored;
        byte[] bytes = new byte[samples.Length * sizeof(float)];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbf, bytes);
        var options = new FootageDepthMesher.RasterOptions(true, .25f, true, false, false, 0, 0, provenance, true);
        foreach (bool points in new[] { false, true })
        {
            var span = FootageDepthMesher.Build(samples, size, lens, Transform3D.Identity, 13, .2f,
                points, false, options);
            var direct = FootageDepthMesher.Build(image, lens, Transform3D.Identity, 13, .2f,
                points, false, options, 0, default);
            Check(span != null && direct != null && direct.Vertices.SequenceEqual(span.Vertices) &&
                direct.UV.SequenceEqual(span.UV) && direct.Indices.SequenceEqual(span.Indices) &&
                direct.Normals.SequenceEqual(span.Normals) &&
                (direct.Confidence ?? []).SequenceEqual(span.Confidence ?? []),
                $"Direct depth image sampling matches buffered {(points ? "points" : "surface")} with confidence, invalid pixels, and narrow holes");
        }
    }

    private void CheckReconstructionOverlay()
    {
        var behind = new Vector3(-1, 0, 1);
        var visible = new Vector3(1, 0, -1);
        var start = behind;
        var end = visible;
        var lens = new FootageCameraCalibration.Intrinsics(52, 1.3, new Vector2(.42f, .56f));
        Check(MotionTrackingWorkspace.ClipOverlayNearPlane(ref start, ref end) && end == visible &&
            FootageCameraCalibration.Project(lens, Transform3D.Identity, start).IsFinite() && start.X > 0,
            "Overlay retains the visible portion of an edge crossing the calibrated camera");
        start = behind;
        end = behind + Vector3.Right;
        Check(!MotionTrackingWorkspace.ClipOverlayNearPlane(ref start, ref end),
            "Overlay rejects edges entirely behind the camera");

        using var mesh = new ArrayMesh();
        using var source = new Godot.Collections.Dictionary { ["local_pair_frame"] = true };
        using var sources = new Godot.Collections.Array { source };
        mesh.SetMeta("reconstruction_sources", sources);
        Check(MotionTrackingWorkspace.IsLocalReconstructionMesh(mesh),
            "Overlay rejects a saved depth mesh in local stereo coordinates");
        source["local_pair_frame"] = false;
        Check(!MotionTrackingWorkspace.IsLocalReconstructionMesh(mesh),
            "World-aligned depth meshes remain eligible for the overlay");
    }

    private void CheckValidation()
    {
        var size = new Vector2I(32, 24);
        int count = size.X * size.Y;
        var lens = new FootageCameraCalibration.Intrinsics(50, size.X / (double)size.Y, Vector2.One * .5f);
        var camera = Transform3D.Identity;
        var other = new Transform3D(Basis.Identity, Vector3.Right * .25f);
        var rotation = new Transform3D(Basis.FromEuler(new Vector3(0, .3f, 0)), Vector3.Zero);
        var scaled = new Transform3D(Basis.FromScale(new Vector3(1, 1, 2)), Vector3.Zero);
        var singular = new Transform3D(Basis.FromScale(new Vector3(1, 0, 1)), Vector3.Zero);
        var reference = new FootageDepthSweep.View(camera, new byte[count]);
        var peer = reference with { Camera = other };
        Check(FootageCameraCalibration.ValidCamera(camera) && !FootageCameraCalibration.ValidCamera(scaled) &&
            !FootageCameraCalibration.ValidCamera(singular), "Calibrated depth rejects non-rigid and singular poses");
        Check(FootageDepthSweep.Estimate(reference, new[] { reference, reference with { Camera = rotation } },
            size, lens, 1, 5, 32, default) == null, "Pure rotation cannot produce multiview depth");
        Check(FootageDepthSweep.Estimate(reference, new[] { peer, peer }, size, lens, 1, 5, 32, default) == null,
            "Duplicate camera centers cannot satisfy independent-view requirements");
        Check(FootageDepthSweep.Estimate(reference, new[] { peer, peer with { Camera = scaled } },
            size, lens, 1, 5, 32, default) == null, "A non-rigid view cannot supply depth evidence");

        FootageDepthConsistency.DepthView DepthView(Transform3D pose, float value = 4)
        {
            var rgba = Enumerable.Repeat((byte)255, count * 4).ToArray();
            return new(new FootageDepthSweep.View(pose, Array.Empty<byte>(), rgba),
                new FootageDepthSweep.Result(Enumerable.Repeat(value, count).ToArray(),
                    Enumerable.Repeat((byte)255, count).ToArray(), count), 0, size, lens);
        }
        var first = DepthView(camera);
        var second = DepthView(other);
        // The same measured surface has different exposure in the two
        // source frames. Test the real point-fusion path and its opt-out.
        FootageDepthConsistency.DepthView Tint(FootageDepthConsistency.DepthView view, byte value)
        {
            var pixels = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                pixels[i * 4] = pixels[i * 4 + 1] = pixels[i * 4 + 2] = value;
                pixels[i * 4 + 3] = 255;
            }
            return view with { View = view.View with { Rgba = pixels } };
        }
        var exposureViews = new[] { Tint(first, 120), Tint(second, 150) };
        var balanced = FootageDepthFusion.Fuse(exposureViews, size, lens, .12f, default);
        var unbalanced = FootageDepthFusion.Fuse(exposureViews, size, lens, .12f, default,
            balance: FootageTextureAtlas.Balance.Off);
        Check(balanced != null && unbalanced != null &&
            balanced.Geometry.Vertices.SequenceEqual(unbalanced.Geometry.Vertices) &&
            balanced.Colors.All(color => Math.Abs(color.R * 255 - 120) < 1.5f) &&
            unbalanced.Colors.Any(color => color.R * 255 > 135),
            "Point fusion balances overlapping exposure without changing geometry; Off preserves source colors");
        if (balanced != null && unbalanced != null)
        {
            var correctedSurface = FootageSurfaceFusion.Build(balanced, exposureViews, size, lens, .12f, default);
            var rawSurface = FootageSurfaceFusion.Build(unbalanced, exposureViews, size, lens, .12f, default);
            Check(correctedSurface != null && rawSurface != null &&
                correctedSurface.Geometry.Vertices.SequenceEqual(rawSurface.Geometry.Vertices) &&
                correctedSurface.Colors.All(color => Math.Abs(color.R * 255 - 120) < 1.5f) &&
                rawSurface.Colors.Any(color => color.R * 255 > 132),
                "Fused surfaces reuse point-cloud exposure gains without modifying measured geometry");
        }
        var invalid = DepthView(singular);
        var malformed = second with { Result = new FootageDepthSweep.Result(new float[1], new byte[1], 1) };
        var verified = FootageDepthConsistency.VerifyView(first, new[] { malformed, invalid, second }, size, lens, default);
        Check(verified.ValidPixels > count / 2, "Malformed witnesses are ignored without losing valid overlap");
        var rejected = FootageDepthConsistency.VerifyView(first, new[] { first }, size, lens, default);
        Check(rejected.ValidPixels == 0, "Self-witnesses cannot validate depth");
        var conflict = DepthView(new Transform3D(Basis.Identity, Vector3.Left * .25f), 5);
        var tie = FootageDepthConsistency.VerifyView(first, new[] { second, second, conflict }, size, lens, default);
        Check(tie.Depth[(size.Y / 2) * size.X + size.X / 2] == 0, "Duplicate views cannot outvote contradictory depth");

        bool budget = false;
        try { FootageDepthFusion.Fuse(new[] { first, second }, size, lens, .001f, default, voxelBudget: 8); }
        catch (InvalidOperationException error) { budget = error.Message.Contains("voxel budget"); }
        Check(budget, "Fusion aborts cleanly before exceeding its explicit voxel budget");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        bool stopped = false;
        try { FootageDepthFusion.Fuse(new[] { first, second }, size, lens, .1f, cancelled.Token); }
        catch (OperationCanceledException) { stopped = true; }
        Check(stopped, "Fusion respects cancellation before allocating geometry");

        var channels = new float[count * 3];
        for (int i = 0; i < count; i++) { channels[3 * i] = 4; channels[3 * i + 1] = .7f; }
        channels[1] = 0;
        channels[4] = float.NaN;
        channels[6] = float.PositiveInfinity;
        using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbf, FootageMonocularDepth.ToBytes(channels));
        var (_, depth) = MotionTrackingWorkspace.ReadDepthChannels(image, "confidence fixture", 32, 0, true);
        Check(depth.ValidPixels == count - 3 && depth.Confidence.Take(3).All(value => value == 0),
            "Zero-confidence, non-finite confidence and non-finite depth remain invalid at threshold zero");

        var pairs = new[] { new Vector3(-2, 0, 0), new Vector3(2, 0, 0), new Vector3(0, -2, 0), new Vector3(0, 2, 0) }
            .Select((point, i) => new FootageShotAlignment.Pair(point, point * 2 + Vector3.Back * (i < 2 ? .3f : -.3f))).ToArray();
        var alignment = FootageShotAlignment.Match(pairs, true, .4);
        Check(alignment is { } fit && Math.Abs(fit.Scale - 2) < .001 && fit.Rms < .31,
            "Shot registration uses least-squares scale instead of inflating scale from orthogonal noise");
    }

    private void CheckStereoPrecision()
    {
        var size = new Vector2I(112, 72);
        var lens = new FootageCameraCalibration.Intrinsics(55, 1.45, new Vector2(.47f, .52f));
        Check(Math.Abs(StereoDepth.HorizontalFocal(lens, size) - lens.Fx * size.X) < 1e-8 &&
            Math.Abs(StereoDepth.HorizontalFocal(lens, size) - lens.Fy * size.Y) > 1,
            "Stereo uses calibrated horizontal focal pixels instead of vertical focal pixels");
        const float shift = 7.35f;
        byte Sample(float x, float y)
        {
            double signal = 128 + 32 * Math.Sin(x * .49 + y * .25) +
                31 * Math.Cos(x * .91 - y * .32) + 29 * Math.Sin(x * .23 + y * .77) +
                24 * Math.Cos(x * 1.16 + y * .41);
            return (byte)Math.Clamp((int)Math.Round(signal), 0, 255);
        }
        var left = new byte[size.X * size.Y];
        var right = new byte[left.Length];
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            left[y * size.X + x] = Sample(x, y);
            right[y * size.X + x] = Sample(x + shift, y);
        }
        var stereo = StereoDepth.Estimate(left, right, size, 100, .2, 24, .25f, default);
        var errors = stereo?.Depth.Where(z => z > 0).Select(z => Math.Abs(20 / z - shift)).Order().ToArray() ?? [];
        Check(errors.Length > left.Length / 5 && errors[errors.Length / 2] < .35f &&
            stereo!.Depth.Select((z, i) => (z > 0) == (stereo.Confidence[i] > 0)).All(x => x),
            "Fractional disparity is refined and quality is only emitted for valid stereo depth");
        var blank = new byte[left.Length];
        Check(StereoDepth.Estimate(blank, blank, size, 100, .2, 24, .7f, default) is { ValidPixels: 0 },
            "Textureless stereo pairs do not manufacture measured depth");
    }

    private void CheckCalibratedStereo()
    {
        var size = new Vector2I(144, 108);
        var lens = new FootageCameraCalibration.Intrinsics(54, 4.0 / 3, new Vector2(.48f, .52f), -.035, .01);
        var peerLens = lens with { Principal = new Vector2(.52f, .47f), VerticalFov = 57 };
        var left = Transform3D.Identity;
        var right = new Transform3D(Basis.FromEuler(new Vector3(.02f, -.08f, .025f)), new Vector3(.4f, .035f, .02f));
        FootageDepthSweep.View View(Transform3D camera, FootageCameraCalibration.Intrinsics calibration, bool masked)
        {
            var pixels = new byte[size.X * size.Y];
            var mask = Enumerable.Repeat((byte)255, pixels.Length).ToArray();
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                var ray = FootageCameraCalibration.WorldRay(calibration, camera, new Vector2((x + .5f) / size.X, (y + .5f) / size.Y));
                var hit = camera.Origin + ray * ((-4 - camera.Origin.Z) / ray.Z);
                double signal = 128 + 32 * Math.Sin(hit.X * 14 + hit.Y * 7) + 31 * Math.Cos(hit.X * 24 - hit.Y * 9) +
                    29 * Math.Sin(hit.X * 7 + hit.Y * 21) + 24 * Math.Cos(hit.X * 31 + hit.Y * 11);
                int slot = y * size.X + x;
                pixels[slot] = (byte)Math.Clamp((int)Math.Round(signal), 0, 255);
                if (masked && x >= 65 && x < 80 && y >= 45 && y < 60) mask[slot] = 0;
            }
            return new FootageDepthSweep.View(camera, pixels, AnalysisMask: mask);
        }
        var reference = View(left, lens, true);
        var support = View(right, peerLens, false);
        var stereo = FootageStereoRectification.Estimate(reference, support, size, lens, peerLens, 48, .25f, default);
        var errors = stereo?.Depth.Where(z => z > 0).Select(z => Math.Abs(z - 4)).Order().ToArray() ?? [];
        Check(errors.Length > size.X * size.Y / 8 && errors[errors.Length / 2] < .3f &&
            stereo!.Depth[50 * size.X + 70] == 0 && stereo.Confidence[50 * size.X + 70] == 0,
            $"Calibrated rotated and distorted stereo remaps into the original camera with masked holes ({errors.Length} samples)");
        Check(FootageStereoRectification.Estimate(reference, reference, size, lens, lens, 48, .25f, default) == null &&
            FootageStereoRectification.Estimate(reference, support with { Camera = new Transform3D(Basis.Identity, Vector3.Forward) },
                size, lens, peerLens, 48, .25f, default) == null,
            "Calibrated stereo rejects coincident centers and unusable purely axial rectification");
    }

    private void CheckStereoDepthProvenance()
    {
        using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rf);
        image.Fill(new Color(2, 0, 0));
        using var pair = new KiwiFootageDepthMap
        {
            Samples = image, SourceMethod = KiwiFootageDepthMap.Method.Stereo,
            SecondaryImage = "right.png", HasAlignedCamera = true, LocalPairFrame = true,
            HasSecondaryCamera = true, HasSecondaryLens = true, SecondarySourceTime = 0,
            SecondaryCameraPose = new Transform3D(Basis.Identity, Vector3.Right * .1f)
        };
        Check(pair.IsUsable && pair.IsLocalStereoFrame,
            "Declared rectified still pair preserves its local frame without invented pose inliers");
        pair.PairPoseEstimated = true;
        Check(!pair.IsUsable, "Estimated pair requires verified feature support");
        pair.PairInlierCount = 20;
        pair.PairReprojectionRms = .4;
        Check(pair.IsUsable, "Estimated pair retains verified pose provenance");
        pair.SecondaryCameraPose = Transform3D.Identity;
        Check(!pair.IsUsable, "Zero baseline cannot certify a local stereo pair");
        pair.LocalPairFrame = false;
        pair.HasSecondaryCamera = false;
        pair.HasAlignedCamera = false;
        Check(pair.IsLocalStereoFrame, "Legacy still-pair depth never inherits the active shot camera");
        pair.HasAlignedCamera = true;
        Check(!pair.IsLocalStereoFrame, "Aligned footage depth retains its world camera");
    }

    private void CheckIndependentStereoPose()
    {
        var size = new Vector2I(320, 240);
        var lens = new FootageCameraCalibration.Intrinsics(57, 4.0 / 3, new Vector2(.47f, .53f), -.03, .01);
        var other = lens with { VerticalFov = 62, Principal = new Vector2(.52f, .48f), K1 = -.05 };
        var camera = new Transform3D(Basis.FromEuler(new Vector3(.02f, -.08f, .015f)), new Vector3(.4f, .015f, .03f));
        var points = new List<FootageRelativePose.Pair>();
        var random = new Random(908);
        for (int y = 0; y < 7; y++)
        for (int x = 0; x < 9; x++)
        {
            var point = new Vector3((x - 4) * .28f, (y - 3) * .26f, -3 - (float)random.NextDouble() * 3);
            var a = FootageCameraCalibration.Project(lens, Transform3D.Identity, point);
            var b = FootageCameraCalibration.Project(other, camera, point);
            points.Add(new FootageRelativePose.Pair(points.Count.ToString(), a, b));
        }
        var solved = FootageStereoPairCalibration.Solve(lens, other, points.ToArray(), size, camera.Origin.Length(), default);
        Check(solved is { Inliers: >= 40 } fit && fit.RightCamera.Origin.DistanceTo(camera.Origin) < .025f &&
            fit.RightCamera.Basis.Z.Dot(camera.Basis.Z) > .995f && fit.ReprojectionRms < 1,
            "Independent stereo camera pose preserves distinct calibrated lenses and known baseline");
        // Near-parallel cameras with short baseline, different lenses and
        // a few mismatches: a plausible epipolar fit must not trade actual
        // translation direction for an invented large rotation.
        var parallelPose = new Transform3D(Basis.Identity, new Vector3(.18f, .016f, .007f));
        var noisy = new List<FootageRelativePose.Pair>();
        for (int i = 0; i < 70; i++)
        {
            var p = new Vector3(((i % 10) - 4.5f) * .24f, ((i / 10) - 3) * .25f,
                -2.5f - (float)random.NextDouble() * 3);
            var first = FootageCameraCalibration.Project(lens, Transform3D.Identity, p);
            var second = FootageCameraCalibration.Project(other, parallelPose, p);
            second += new Vector2((float)(random.NextDouble() - .5) / size.X,
                (float)(random.NextDouble() - .5) / size.Y);
            if (i % 13 == 0) second += new Vector2(.08f, -.05f);
            noisy.Add(new FootageRelativePose.Pair(i.ToString(), first, second));
        }
        var weak = FootageStereoPairCalibration.Solve(lens, other, noisy.ToArray(), size, parallelPose.Origin.Length(), default);
        Check(weak is { Inliers: >= 50 } weakFit &&
            weakFit.RightCamera.Origin.Normalized().Dot(parallelPose.Origin.Normalized()) > .96f &&
            weakFit.RightCamera.Basis.Z.Dot(Vector3.Back) > .995f && weakFit.ReprojectionRms < 1,
            "Short-baseline pose refinement rejects mismatches and preserves observed translation");
        var clustered = points.Select((p, i) => p with { First = new Vector2(.5f + i * .0001f, .5f) }).ToArray();
        Check(FootageStereoPairCalibration.Solve(lens, other, clustered, size, .4, default) == null &&
            FootageStereoPairCalibration.Estimate(new byte[size.X * size.Y], new byte[size.X * size.Y], size, lens, lens, .4, default) == null,
            "Independent stereo calibration rejects degenerate or identical image pairs");
    }

    private void CheckConfidenceSurface()
    {
        var size = new Vector2I(12, 12);
        var lens = new FootageCameraCalibration.Intrinsics(50, 1, Vector2.One * .5f);
        var raster = new float[size.X * size.Y * 3];
        for (int i = 0; i < size.X * size.Y; i++)
        {
            raster[i * 3] = 4;
            raster[i * 3 + 1] = i % size.X < 6 ? 1 : 0;
        }
        var options = new FootageDepthMesher.RasterOptions(true, 0, false, false, false, 0, 0, null);
        var geometry = FootageDepthMesher.Build(raster, size, lens, Transform3D.Identity, 12, .1f, raster: options);
        Check(geometry is { Indices.Length: > 0 } && geometry.UV.All(uv => uv.X < .5f),
            "Zero measured confidence remains invalid even with the surface confidence cutoff set to zero");
        var provenance = Enumerable.Repeat(FootageDepthEdits.Measured, size.X * size.Y).ToArray();
        provenance[6] = FootageDepthEdits.Authored;
        var points = FootageDepthMesher.Build(raster, size, lens, Transform3D.Identity, 12, .1f,
            pointCloud: true, raster: options with { Provenance = provenance });
        Check(points != null && points.Vertices.Length == 73,
            "An explicitly authored depth sample may remain editable without pretending to have measured confidence");
    }

    private void CheckExposure()
    {
        var size = new Vector2I(96, 72);
        int count = size.X * size.Y;
        var lens = new FootageCameraCalibration.Intrinsics(50, size.X / (double)size.Y, Vector2.One * .5f);
        FootageDepthSweep.View View(float offset, int exposure)
        {
            var camera = new Transform3D(Basis.Identity, Vector3.Right * offset);
            var luma = new byte[count];
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                var ray = FootageCameraCalibration.WorldRay(lens, camera, new Vector2((x + .5f) / size.X, (y + .5f) / size.Y));
                var hit = camera.Origin - ray * (4 / ray.Z);
                double value = 128 + 42 * Math.Sin(hit.X * 15 + hit.Y * 11) +
                    30 * Math.Sin(hit.X * 23 - hit.Y * 17) + 18 * Math.Cos(hit.Y * 25) + exposure;
                luma[y * size.X + x] = (byte)Math.Clamp((int)Math.Round(value), 0, 255);
            }
            return new FootageDepthSweep.View(camera, luma);
        }
        var result = FootageDepthSweep.Estimate(View(0, 0), new[] { View(-.42f, 28), View(.48f, -28) },
            size, lens, 2.5f, 6.5f, 64, default);
        var errors = result?.Depth.Where(value => value > 0).Select(value => Math.Abs(value - 4)).Order().ToArray()
            ?? Array.Empty<float>();
        Check(errors.Length > count / 6 && errors[errors.Length / 2] < .18f,
            $"Depth with opposing exposure offsets: {errors.Length}/{count} measured, median error {(errors.Length == 0 ? float.NaN : errors[errors.Length / 2]):F3}");
    }

    private void CheckLargeRegistration()
    {
        var size = new Vector2I(36, 32);
        int count = size.X * size.Y;
        var lens = new FootageCameraCalibration.Intrinsics(42, size.X / (double)size.Y, Vector2.One * .5f);
        // Six widely separated camera clusters, each with two overlapping views.
        // Dense allocation over the whole AABB would exceed the old lattice cap.
        var views = new List<FootageDepthConsistency.DepthView>();
        foreach (float x in new[] { 0f, 35f, 70f, 105f, 140f, 175f })
        foreach (float offset in new[] { -.2f, .2f })
        {
            var pose = new Transform3D(Basis.Identity, new Vector3(x + offset, x * .25f, 0));
            views.Add(new(new FootageDepthSweep.View(pose, Array.Empty<byte>(),
                    Enumerable.Repeat((byte)255, count * 4).ToArray()),
                new FootageDepthSweep.Result(Enumerable.Repeat(4f, count).ToArray(),
                    Enumerable.Repeat((byte)240, count).ToArray(), count), 0, size, lens));
        }
        var verified = FootageDepthFusion.VerifyViews(views.ToArray(), size, lens, default);
        Check(verified.All(view => view.Result.ValidPixels > count / 2),
            "More than eight aligned views find overlapping witnesses in the correct spatial cluster");
        var cloud = FootageDepthFusion.Fuse(verified, size, lens, .12f, default);
        Check(cloud is { ViewsUsed: 12, Geometry.Vertices.Length: > 500 }, "Twelve-view registration fuses a shared point cloud");
        var mesh = cloud == null ? null : FootageSurfaceFusion.Build(cloud, verified, size, lens, .12f, default);
        Check(mesh is { Geometry.Indices.Length: > 120 } &&
            mesh.Geometry.Vertices.All(point => Math.Abs(point.Z + 4) < .1f) &&
            mesh.Geometry.Vertices.Any(point => point.X > 170) &&
            mesh.Geometry.Vertices.Any(point => point.X < 2) &&
            Enumerable.Range(0, mesh.Geometry.Indices.Length / 3).All(i =>
            {
                var a = mesh.Geometry.Vertices[mesh.Geometry.Indices[3 * i]];
                var b = mesh.Geometry.Vertices[mesh.Geometry.Indices[3 * i + 1]];
                var c = mesh.Geometry.Vertices[mesh.Geometry.Indices[3 * i + 2]];
                return a.DistanceTo(b) < .3f && a.DistanceTo(c) < .3f;
            }), "Sparse tiled meshing keeps distant observed surfaces without bridging the gaps");
        Check(FootageDepthFusion.BoundedSide(512, 24) <= 354, "Multi-shot analysis stays within the total raster budget");
    }

    private void CheckSurfaceConsensus()
    {
        var size = new Vector2I(48, 36);
        int count = size.X * size.Y;
        var lens = new FootageCameraCalibration.Intrinsics(55, size.X / (double)size.Y, Vector2.One * .5f);
        FootageDepthConsistency.DepthView View(float x, float z, double fov = 55) =>
            new(new FootageDepthSweep.View(new Transform3D(Basis.Identity, Vector3.Right * x), Array.Empty<byte>(),
                    Enumerable.Repeat((byte)255, count * 4).ToArray()),
                new FootageDepthSweep.Result(Enumerable.Repeat(z, count).ToArray(),
                    Enumerable.Repeat((byte)200, count).ToArray(), count), 0, size, lens with { VerticalFov = fov });
        var first = View(-.15f, 4);
        var second = View(.15f, 4);
        var pair = new[] { first, second };
        var cloud = FootageDepthFusion.Fuse(pair, size, lens, .15f, default, balance: FootageTextureAtlas.Balance.Off);
        var duplicate = FootageDepthFusion.Fuse(new[] { first, first, second }, size, lens, .15f, default,
            balance: FootageTextureAtlas.Balance.Off);
        Check(cloud != null && duplicate != null && duplicate.ViewsUsed == 2 &&
            cloud.Geometry.Vertices.SequenceEqual(duplicate.Geometry.Vertices),
            "Repeated identical depth views do not change fused geometry or independent view count");
        Check(FootageDepthFusion.Fuse(new[] { first, first }, size, lens, .15f, default) == null,
            "A stationary repeated camera cannot create a fused point cloud");
        if (cloud == null) return;
        Check(FootageSurfaceFusion.Build(cloud, new[] { first, first }, size, lens, .15f, default) == null,
            "Duplicate camera centers cannot create a two-view surface");
        var surface = FootageSurfaceFusion.Build(cloud, pair, size, lens, .15f, default);
        Check(surface is { Geometry.Indices.Length: > 100 }, "Independent views reconstruct the measured plane");
        FootageDepthConsistency.DepthView Strip(FootageDepthConsistency.DepthView source)
        {
            var depth = (float[])source.Result.Depth.Clone();
            var quality = (byte[])source.Result.Confidence.Clone();
            int valid = 0;
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                int i = y * size.X + x;
                if (x >= 22 && x <= 25) { valid++; continue; }
                depth[i] = 0;
                quality[i] = 0;
            }
            return source with { Result = new FootageDepthSweep.Result(depth, quality, valid) };
        }
        var stripViews = new[] { Strip(View(-.015f, 4)), Strip(View(.015f, 4)) };
        var stripCloud = FootageDepthFusion.Fuse(stripViews, size, lens, .08f, default);
        var stripSurface = stripCloud == null ? null : FootageSurfaceFusion.Build(stripCloud, stripViews, size, lens, .4f, default);
        Check(stripSurface is { Geometry.Indices.Length: > 0 } &&
            stripSurface.Geometry.Vertices.All(p => Math.Abs(p.X) < .6f && Math.Abs(p.Z + 4) < .4f),
            "Bounded sparse surface refinement preserves the measured strip and leaves unknown regions open");
        var occluded = FootageSurfaceFusion.Build(cloud, new[] { first, second, View(0, 2, 90) }, size, lens, .15f, default);
        Check(occluded is { Geometry.Indices.Length: > 100 }, "A nearer occluder does not veto a surface independently visible in two other views");
        var contradicted = FootageSurfaceFusion.Build(cloud,
            new[] { first, second, View(-.05f, 7, 100), View(.05f, 7, 100) }, size, lens, .15f, default);
        Check(contradicted == null || !contradicted.Geometry.Vertices.Any(p =>
            Math.Abs(p.X) < .5f && Math.Abs(p.Y) < .5f && Math.Abs(p.Z + 4) < .3f),
            "Independent free-space contradictions reject unsupported surfaces rather than filling them");
    }

    private void CheckShotRange()
    {
        var frames = Enumerable.Range(0, 100).Select(i => new MotionTrackingWorkspace.SweepFrame(
            i * .1, new Transform3D(Basis.Identity, Vector3.Right * (i * .08f)))).ToArray();
        var groups = MotionTrackingWorkspace.PlanShotSweeps(frames, frames[40], new[] { 6.0 },
            4, 2, 12, 8);
        Check(groups.Length >= 4 && groups.Length <= 8 && groups.SelectMany(g => g).DistinctBy(f => f.Time).Count() <= 24 &&
            groups.All(g => g.Length == 3 && g.All(f => f.Time < 6) && g.Select(f => f.Camera.Origin).Distinct().Count() == 3),
            "Shot range selects distinct overlapping regions without crossing a cut or the raster budget");
        var rotationOnly = frames.Select(f => f with { Camera = Transform3D.Identity }).ToArray();
        Check(MotionTrackingWorkspace.PlanShotSweeps(rotationOnly, rotationOnly[40], Array.Empty<double>(), 4, 2, 12, 8).Length == 0,
            "Shot range cannot invent geometry from stationary camera centers");
    }

    private void CheckAxialShotRange()
    {
        var dolly = Enumerable.Range(0, 81).Select(i => new MotionTrackingWorkspace.SweepFrame(i * .1,
            new Transform3D(Basis.Identity, Vector3.Forward * (i * .025f)))).ToArray();
        var groups = MotionTrackingWorkspace.PlanShotSweeps(dolly, dolly[40], Array.Empty<double>(), 4, 3, 8, 5);
        Check(groups.Length >= 3 && groups.All(group => group.Length == 3 &&
            group.Select(frame => frame.Time).Distinct().Count() == 3),
            "Forward/backward camera translation can supply multiple independent depth groups");
        var stationary = dolly.Select(frame => frame with { Camera = Transform3D.Identity }).ToArray();
        Check(MotionTrackingWorkspace.PlanShotSweeps(stationary, stationary[40], Array.Empty<double>(), 4, 3, 8, 5).Length == 0,
            "Stationary footage remains ineligible for geometric depth");
        var invalid = dolly[40] with { Camera = new Transform3D(Basis.FromScale(new Vector3(1, 0, 1)), Vector3.Zero) };
        Check(MotionTrackingWorkspace.PlanShotSweeps(dolly, invalid, Array.Empty<double>(), 4, 3, 8, 5).Length == 0,
            "Invalid reference camera cannot seed a shot-range reconstruction");
    }

    private void CheckDepthSampling()
    {
        var size = new Vector2I(2, 2);
        var uv = Vector2.One * .5f;
        var smooth = new FootageDepthSweep.Result(new[] { 4f, 4.2f, 4f, 4.2f }, new byte[] { 220, 200, 240, 250 }, 4);
        float expected = (float)(2 / (1 / 4.0 + 1 / 4.2));
        Check(FootageDepthConsistency.TrySampleDepth(smooth, size, uv, out float value, out byte confidence) &&
            Math.Abs(value - expected) < .0001f && confidence == 200,
            "Subpixel witness depth interpolates inverse Z on smooth surfaces and preserves conservative confidence");
        var edge = smooth with { Depth = new[] { 2f, 6f, 2f, 6f } };
        Check(FootageDepthConsistency.TrySampleDepth(edge, size, uv, out value, out _) && value == 6,
            "Subpixel verification does not blend foreground/background depth");
        var missing = smooth with { Confidence = new byte[] { 220, 200, 240, 0 }, ValidPixels = 3 };
        Check(!FootageDepthConsistency.TrySampleDepth(missing, size, uv, out _, out _),
            "Neighboring valid observations cannot manufacture a missing witness pixel");
        var corner = new Vector2(.999999f, .999999f);
        Check(FootageDepthConsistency.TrySampleDepth(smooth, size, corner, out value, out _) && value == 4.2f,
            "Depth sampling safely preserves the last valid pixel at the raster boundary");
        var lens = new FootageCameraCalibration.Intrinsics(50, 1, uv);
        var camera = Transform3D.Identity;
        var peer = new Transform3D(Basis.Identity, Vector3.Right * .01f);
        var reference = new FootageDepthConsistency.DepthView(new FootageDepthSweep.View(camera, Array.Empty<byte>()),
            smooth, 0, size, lens);
        var empty = new FootageDepthConsistency.DepthView(new FootageDepthSweep.View(peer, Array.Empty<byte>()),
            smooth with { Depth = new float[4], Confidence = new byte[4], ValidPixels = 0 }, 0, size, lens);
        var valid = empty with { Result = smooth };
        var verified = FootageDepthConsistency.VerifyView(reference, new[] { empty, valid }, size, lens, default);
        Check(verified.ValidPixels > 0, "An empty duplicate witness cannot suppress measured depth from the same camera");
    }

    private void CheckStereoRecoveryConsensus()
    {
        var primary = new FootageDepthSweep.Result(new[] { 3f, 0f, 0f, 0f, 0f, 0f },
            new byte[] { 220, 0, 0, 0, 0, 0 }, 1);
        var a = new FootageDepthSweep.Result(new[] { 9f, 4f, 4f, 4f, 4f, 4f },
            new byte[] { 200, 180, 180, 180, 180, 180 }, 6);
        var b = new FootageDepthSweep.Result(new[] { 9f, 4.05f, 6f, 4.05f, 4.05f, 0f },
            new byte[] { 200, 160, 160, 160, 160, 0 }, 5);
        var c = new FootageDepthSweep.Result(new[] { 9f, 0f, 7f, 9f, 4.04f, 9f },
            new byte[] { 200, 0, 160, 160, 160, 160 }, 5);
        var recovered = FootageDepthSweep.RecoverAgreement(primary, new[] { a, b, c },
            new[] { true, true, true, true, false, true }, 1, 10, 96, default);
        Check(recovered.Depth[0] == 3 && recovered.Confidence[0] == 220 &&
            recovered.Depth[1] is > 3.99f and < 4.06f && recovered.Confidence[1] <= 128 &&
            recovered.Depth[2] == 0 && recovered.Depth[3] is > 3.99f and < 4.06f &&
            recovered.Depth[4] == 0 && recovered.Depth[5] == 0 && primary.Depth[1] == 0,
            "Stereo recovery preserves original measured depth and accepts only textured independent consensus");
    }

    private void CheckSubjectExclusion()
    {
        var size = new Vector2I(12, 9);
        var scores = new float[size.X * size.Y];
        scores[4 * size.X + 5] = 1;
        scores[7 * size.X + 10] = float.NaN;
        var authored = Enumerable.Repeat((byte)255, scores.Length).ToArray();
        authored[0] = 0;
        var prediction = new CompositeSubjectMatte.Result(scores, size.X, size.Y, 1);
        var mask = FootageSubjectExclusion.Apply(prediction, size, authored, .65f, 1, default);
        Check(mask != null && mask[0] == 0 && mask[4 * size.X + 5] == 0 &&
            mask[3 * size.X + 4] == 0 && mask[6 * size.X + 9] == 0 &&
            mask[1 * size.X + 1] == 255 && authored[4 * size.X + 5] == 255,
            "Subject exclusion combines authored masks, protects silhouette edges and never mutates shared inputs");
        var first = new float[6]; first[0] = 1;
        var second = new float[6]; second[5] = 1;
        var a = FootageSubjectExclusion.Apply(new CompositeSubjectMatte.Result(first, 3, 2, 1), size, null, .65f, 0, default);
        var b = FootageSubjectExclusion.Apply(new CompositeSubjectMatte.Result(second, 3, 2, 1), size, null, .65f, 0, default);
        Check(a != null && b != null && a[0] == 0 && b[0] == 255 && a[^1] == 255 && b[^1] == 0,
            "Per-frame subject masks move with their prediction in the original analysis raster");
        var empty = FootageSubjectExclusion.Apply(new CompositeSubjectMatte.Result(new float[6], 3, 2, 0), size,
            authored, .65f, 1, default);
        Check(ReferenceEquals(empty, authored), "No subject detection preserves the authored exclusion mask");
    }

    private void CheckLensGeometry()
    {
        using var preset = new KiwiCameraCalibrationPreset
        {
            VerticalFov = 57, LensAspect = 1.43, Principal = new Vector2(.47f, .53f),
            FrameSize = new Vector2I(640, 480), FramePixelAspect = 1
        };
        Check(preset.IsValid() && preset.MatchesFrame(new Vector2I(1280, 960), 1),
            "Calibrated unequal focal lengths survive isotropic source resizing");
        Check(!preset.MatchesFrame(new Vector2I(480, 640), 1) &&
            !preset.MatchesFrame(new Vector2I(640, 480), 1.2) &&
            !preset.MatchesFrame(new Vector2I(1280, 720), 1),
            "Lens preset rejects incompatible orientation, pixel aspect and crop");
        using var project = new MotionTrackingDocument();
        var resolved = MotionTrackingWorkspace.RelativeSolveLens(project, 4.0 / 3, 57, preset.Lens);
        Check(Math.Abs(resolved.Aspect - 1.43) < 1e-9 &&
            Math.Abs(resolved.Fx - preset.Lens.Fx) < 1e-9 &&
            resolved.Principal == preset.Principal,
            "Relative camera solve preserves the full calibrated focal ratio and principal point");
        var camera = new Transform3D(Basis.FromScale(new Vector3(1, 1, 1.1f)), Vector3.Zero);
        var points = Enumerable.Range(0, 8).Select(slot =>
        {
            var world = new Vector3((slot % 4 - 1.5f) * .3f, (slot / 4 - .5f) * .4f, -3 - slot * .1f);
            return new FootageCameraResection.Observation(world,
                FootageCameraCalibration.Project(preset.Lens, Transform3D.Identity, world));
        }).ToArray();
        Check(FootageCameraResection.Solve(preset.Lens, points, camera, .01, default) == null,
            "Camera resection rejects a scaled, non-rigid pose seed");
    }

    private void CheckUnknownBoardIntrinsics()
    {
        var truth = new FootageCameraCalibration.Intrinsics(61, 1.51, new Vector2(.44f, .54f));
        var initial = new FootageCameraCalibration.Intrinsics(43, 4.0 / 3, Vector2.One * .5f);
        var dimensions = new Vector2(1.8f, 1.2f);
        var half = dimensions * .5f;
        Vector2[] corners = [new(-half.X, half.Y), half, new(half.X, -half.Y), -half];
        var cameras = new[]
        {
            new Transform3D(Basis.FromEuler(new Vector3(-.22f, -.26f, .04f)), new Vector3(-.5f, .4f, 2.9f)),
            new Transform3D(Basis.FromEuler(new Vector3(.27f, .18f, -.08f)), new Vector3(.45f, -.55f, 3.1f)),
            new Transform3D(Basis.FromEuler(new Vector3(-.32f, .21f, .14f)), new Vector3(.4f, .55f, 3.4f)),
            new Transform3D(Basis.FromEuler(new Vector3(.16f, -.35f, -.12f)), new Vector3(-.55f, -.4f, 2.8f)),
            new Transform3D(Basis.FromEuler(new Vector3(.33f, -.09f, .09f)), new Vector3(-.1f, -.65f, 3.3f)),
            new Transform3D(Basis.FromEuler(new Vector3(-.11f, .32f, -.15f)), new Vector3(.6f, .25f, 3.6f)),
            new Transform3D(Basis.FromEuler(new Vector3(.08f, -.19f, .18f)), new Vector3(-.3f, -.25f, 3.0f)),
            new Transform3D(Basis.FromEuler(new Vector3(-.19f, .14f, -.06f)), new Vector3(.2f, .4f, 3.2f))
        };
        Vector2[] Project(Transform3D camera, Vector2[] board) => board.Select(point =>
            FootageCameraCalibration.Project(truth, camera, new Vector3(point.X, point.Y, 0))).ToArray();
        var observations = cameras.Take(7).Select(camera => Project(camera, corners)).ToArray();
        var fitted = FootageBoardLens.Fit(initial, dimensions, observations, default, estimateAspect: true);
        Check(fitted is { } lens && Math.Abs(lens.VerticalFov - truth.VerticalFov) < .8 &&
            Math.Abs(lens.Aspect - truth.Aspect) < .025 && lens.Principal.DistanceTo(truth.Principal) < .012f,
            $"Unknown board intrinsics recover both focal lengths and lens center ({fitted?.VerticalFov:F2} deg, aspect {fitted?.Aspect:F3})");
        var heldOut = Project(cameras[^1], corners);
        Check(fitted is { } recovered && FootageCameraCalibration.Solve(recovered, dimensions, heldOut) is { } held &&
            held.ReprojectionError < .001 && held.Camera.Origin.DistanceTo(cameras[^1].Origin) < .07f,
            "Unknown-intrinsics calibration predicts a held-out metric board pose");
        Vector2[] grid = Enumerable.Range(0, 7 * 5).Select(i =>
            new Vector2((i % 7 - 3) * .3f, (2 - i / 7) * .3f)).ToArray();
        var gridViews = cameras.Take(7).Select(camera =>
            new FootagePlanarIntrinsicSeed.Observation(grid, Project(camera, grid))).ToArray();
        var gridSeed = FootagePlanarIntrinsicSeed.Fit(initial, gridViews, default);
        Check(gridSeed is { } full && Math.Abs(full.Aspect - truth.Aspect) < .015 &&
            Math.Abs(full.VerticalFov - truth.VerticalFov) < .5,
            "All detected board intersections constrain the independent focal lengths");
        var flatViews = Enumerable.Range(0, 6).Select(i => Project(
            new Transform3D(Basis.Identity, new Vector3(i * .025f, 0, 3 + i * .1f)), corners)).ToArray();
        Check(FootageBoardLens.Fit(initial, dimensions, flatViews, default, estimateAspect: true) == null,
            "Fronto-parallel board motion does not falsely certify unknown focal aspect");
    }

    private void CheckSweepPresentation()
    {
        var cuts = new[] { .5 };
        Check(MotionTrackingWorkspace.AcceptSweepPresentation(.48, .49, .03, cuts) &&
            !MotionTrackingWorkspace.AcceptSweepPresentation(.49, .51, .03, cuts) &&
            !MotionTrackingWorkspace.AcceptSweepPresentation(.1, .2, .03, cuts) &&
            !MotionTrackingWorkspace.AcceptSweepPresentation(.1, double.NaN, .03, cuts),
            "Sweep source-time selection accepts only finite in-shot presentation frames within tolerance");
    }

    private void CheckAlignedSourceIdentity()
    {
        var times = new[] { 0.0, .04, .08, .2 };
        Check(MotionTrackingWorkspace.ResolveAlignedPresentation(times, .039999) == .04 &&
            MotionTrackingWorkspace.ResolveAlignedPresentation(times, .201) == .2 &&
            MotionTrackingWorkspace.ResolveAlignedPresentation(times, .06) == null &&
            MotionTrackingWorkspace.ResolveAlignedPresentation(times, 8) == null,
            "Aligned depth resolves rounded presentation timestamps but rejects unrelated source frames");
        string path = Path.Combine(Path.GetTempPath(), $"kiwi_reconstruction_stamp_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(path, "original source");
            var stamp = MotionTrackingWorkspace.AlignedSourceStamp.Capture(path);
            Check(stamp.Current(), "Aligned depth source stamp recognizes unchanged files");
            File.AppendAllText(path, " modified");
            Check(!stamp.Current(), "Changed depth or footage input invalidates an in-progress save");
        }
        finally { File.Delete(path); }
    }

    private void CheckAlignedFusionEvidence()
    {
        var size = new Vector2I(32, 32);
        int count = size.X * size.Y;
        var lens = new FootageCameraCalibration.Intrinsics(50, 1, new Vector2(.48f, .52f));
        FootageDepthConsistency.DepthView View(float x, bool red, bool hidden)
        {
            var pose = new Transform3D(Basis.Identity, new Vector3(x, 0, 0));
            var rgba = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                rgba[i * 4 + (red ? 0 : 2)] = 255;
                rgba[i * 4 + 3] = 255;
            }
            return new FootageDepthConsistency.DepthView(new FootageDepthSweep.View(pose, Array.Empty<byte>(), rgba),
                new FootageDepthSweep.Result(Enumerable.Repeat(4f, count).ToArray(),
                    Enumerable.Repeat((byte)255, count).ToArray(), count), 0, size, lens,
                hidden ? new byte[count] : null);
        }
        var views = new[] { View(100, true, false), View(-.3f, true, true), View(.3f, false, false) };
        var fused = MotionTrackingWorkspace.FuseAlignedViewsWithEvidence(views, .15f, false, false, default,
            FootageTextureAtlas.Balance.Off);
        Check(fused.Cloud != null && fused.Verified.SequenceEqual(new[] { false, true, true }) &&
            fused.Cloud.Geometry.Vertices.All(p => Math.Abs(p.X) < 3),
            "Aligned fusion excludes nonoverlapping cameras and identifies independently verified source frames");
        Check(fused.Cloud != null && fused.Cloud.Colors.Any(c => c.B > .9f && c.A > 0) &&
            fused.Cloud.Colors.All(c => c.R < .01f),
            "Projection-only masks preserve depth but exclude masked color from an aligned point cloud");
        var inputs = views.Select((view, i) => new MotionTrackingWorkspace.AlignedDepthInput(
            $"map-{i}.exr", $"shot-{i}.mkv", i, view.Camera, lens, DepthUnits: 1)).ToArray();
        var sources = MotionTrackingWorkspace.AlignedFusionSources(inputs, new[] { 0d, 1d, 2d }, fused.Verified);
        using var project = new MotionTrackingDocument { footage = "unrelated.mkv", camera_fov = 90 };
        project.RecordReconstructionAsset("aligned", "user://aligned.res", "Aligned", "point_cloud", 1, 42,
            MotionTrackingWorkspace.AlignedFusionUnits(inputs), sources);
        var entry = project.reconstruction_assets[0];
        Check(entry["footage"].AsString() == "shot-1.mkv" && entry["fov"].AsDouble() == 50 &&
            entry["principal"].AsVector2() == lens.Principal && !sources[0]["verified_depth"].AsBool() &&
            sources[1]["primary"].AsBool() && !sources[2]["primary"].AsBool(),
            "Aligned asset provenance retains the verified source camera and excludes failed inputs from primary status");
        Check(MotionTrackingWorkspace.AlignedFusionUnits(inputs) == 1 &&
            MotionTrackingWorkspace.AlignedFusionUnits(new[] { inputs[0] with { DepthUnits = 0 }, inputs[1] }) == 2 &&
            MotionTrackingWorkspace.AlignedFusionUnits(new[] { inputs[0] with { DepthUnits = 3 } }) == 3,
            "Aligned fusion does not promote approximate or unspecified depth to measured metric units");
    }

    private void CheckDepthEditIdentity()
    {
        using var project = new MotionTrackingDocument { footage = "user://active.mkv", camera_fov = 70 };
        using var original = new KiwiFootageDepthMap
        {
            FootagePath = "user://original.mkv", SourceTime = 1.5, VerticalFov = 52,
            DepthUnits = 1, LensAspect = 1.3, HasAlignedCamera = true
        };
        original.SetMeta("reconstruction_asset_id", "original-id");
        using var copy = (KiwiFootageDepthMap)original.Duplicate(false);
        copy.OriginalDepthPath = "user://original-depth.res";
        project.RecordReconstructionAsset("original-id", copy.OriginalDepthPath, "Original", "depth", 1.5, 42, 1);
        project.AssignEditedDepthIdentity(copy, original, "edited-id");
        project.RecordEditedDepthAsset("edited-id", "user://edited-depth.res", copy.OriginalDepthPath, copy);
        Check(original.GetMeta("reconstruction_asset_id").AsString() == "original-id" &&
            copy.GetMeta("reconstruction_asset_id").AsString() == "edited-id" &&
            copy.GetMeta("reconstruction_parent_asset_id").AsString() == "original-id",
            "Non-destructive edited copies retain a distinct identity and link to the original");
        var entry = project.reconstruction_assets[1];
        Check(project.reconstruction_assets.Count == 2 && entry["source_signature"].AsInt64() == 42 &&
            entry["footage"].AsString() == original.FootagePath && entry["fov"].AsDouble() == original.VerticalFov,
            "Edited depth library retains the original camera and source signature instead of the active shot");
    }

    private void CheckSimplification()
    {
        const int side = 14;
        var points = Enumerable.Range(0, side * side).Select(i =>
            new Vector3(i % side * .1f, i / side * .1f, -4)).ToArray();
        var triangles = new List<int>();
        for (int y = 0; y < side - 1; y++)
        for (int x = 0; x < side - 1; x++)
        {
            if (x is >= 5 and <= 7 && y is >= 5 and <= 7) continue;
            int a = y * side + x, b = a + 1, c = a + side, d = c + 1;
            triangles.AddRange(new[] { a, c, b, b, c, d });
        }
        var g = new FootageDepthMesher.Geometry(points, Enumerable.Repeat(Vector3.Back, points.Length).ToArray(),
            new Vector2[points.Length], triangles.ToArray());
        var cloud = new FootageDepthFusion.Cloud(g, Enumerable.Repeat(Colors.White, points.Length).ToArray(), 2);
        var simplified = FootageSurfaceSimplifier.Simplify(cloud, .36f, default).Geometry;
        Check(simplified.Indices.Length < g.Indices.Length && simplified.Indices.Length > 0 &&
            simplified.Vertices.All(p => Math.Abs(p.Z + 4) < .0001f) &&
            points.Where((p, i) => i % side == 0 || i % side == side - 1 || i / side == 0 || i / side == side - 1)
                .All(p => simplified.Vertices.Contains(p)),
            $"Error-bounded simplification reduces planar triangles ({g.Indices.Length / 3} to {simplified.Indices.Length / 3}) and preserves the outer boundary");
        Check(!simplified.Indices.Chunk(3).Any(triangle =>
        {
            var center = (simplified.Vertices[triangle[0]] + simplified.Vertices[triangle[1]] + simplified.Vertices[triangle[2]]) / 3;
            return center.X is > .501f and < .799f && center.Y is > .501f and < .799f;
        }), "Mesh simplification does not bridge the measured hole");
        Check(ReferenceEquals(FootageSurfaceSimplifier.Simplify(cloud, 0, default), cloud),
            "Zero simplification error preserves the original reconstruction");
    }

    private void CheckReconstructedCollisionProxy()
    {
        var size = new Vector2I(32, 32);
        var lens = new FootageCameraCalibration.Intrinsics(50, 1, Vector2.One * .5f);
        var camera = new Transform3D(new Basis(Vector3.Right, -Mathf.Pi / 2), Vector3.Up * 4);
        var depth = Enumerable.Repeat(4f, size.X * size.Y).ToArray();
        for (int y = 11; y <= 20; y++)
        for (int x = 11; x <= 20; x++) depth[y * size.X + x] = 0;
        var measured = FootageDepthMesher.Build(depth, size, lens, camera, 32, .05f);
        if (measured == null)
        { Check(false, "Measured floor collision source"); return; }
        var cloud = new FootageDepthFusion.Cloud(measured,
            Enumerable.Repeat(Colors.White, measured.Vertices.Length).ToArray(), 2);
        // A 50-degree lens at depth 4 has a measured pixel spacing of about
        // 0.117 units. A 0.2 error budget produces 0.115-unit cells, so it
        // cannot collapse this grid. Use a budget that actually exercises
        // simplification, while keeping the same opening/contact assertions.
        var floor = FootageSurfaceSimplifier.Simplify(cloud, .36f, default).Geometry;
        Check(floor.Indices.Length > 0 && floor.Indices.Length < measured.Indices.Length &&
            floor.Vertices.All(vertex => Math.Abs(vertex.Y) < .001f),
            $"Reconstructed floor produces a simplified planar collision mesh ({measured.Indices.Length / 3} to {floor.Indices.Length / 3} triangles)");
        using var mesh = floor.Mesh();
        mesh.SetMeta("reconstruction_role", "Collision Proxy");
        string path = $"user://reconstruction_collision_{Guid.NewGuid():N}.res";
        try
        {
            if (ResourceSaver.Save(mesh, path) != Error.Ok)
            { Check(false, "Collision proxy resource save"); return; }
            using var restored = ResourceLoader.Load<ArrayMesh>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            if (restored == null) { Check(false, "Collision proxy resource reload"); return; }
            using var values = ActorFileImportOperations.MeshImportValues(path, restored);
            if (!values.TryGetValue("physics", out var rawPhysics))
            { Check(false, "Collision proxy role import"); return; }
            using var physics = rawPhysics.AsGodotDictionary();
            Check(physics["enabled"].AsBool() && physics["body_mode"].AsInt32() == 1 &&
                physics["shape"].AsInt32() == 6 && physics["collision_only"].AsBool(),
                "Saved collision role imports as an editable static concave collider, not visible render geometry");
            using var arrays = restored.SurfaceGetArrays(0);
            using var item = new Godot.Collections.Dictionary
            {
                ["local"] = Transform3D.Identity, ["surfaces"] = new Godot.Collections.Array { arrays }
            };
            using var geometry = new Godot.Collections.Dictionary
            {
                ["bounds"] = restored.GetAabb(), ["points"] = floor.Vertices,
                ["meshes"] = new Godot.Collections.Array { item }
            };
            using var collider = KiwiPhysicsGeometry.collider(geometry, physics);
            using var shapeValue = collider["shape"];
            using var shape = shapeValue.As<Shape3D>();
            Check(shape is ConcavePolygonShape3D, "Collision proxy uses the measured triangle topology rather than an enclosing box");
            using var sphere = new SphereShape3D { Radius = .12f };
            using var world = new KiwiPhysicsCollisionWorld();
            try
            {
                world.create();
                world.add("floor", shape, collider["offset"].AsTransform3D(), 1, 1);
                world.place("floor", Transform3D.Identity);
                world.add("probe", sphere, Transform3D.Identity, 0, 1);
                world.place("probe", new Transform3D(Basis.Identity, new Vector3(1, 2, 0)));
                using var onFloor = world.move("probe", new Transform3D(Basis.Identity, new Vector3(1, 2, 0)), Vector3.Down * 4);
                using var hits = onFloor["hits"].AsGodotArray();
                Check(hits.Count > 0 && hits.Any(hit => hit.AsGodotDictionary()["actor"].AsString() == "floor") &&
                    onFloor["travel"].AsVector3().Y > -3,
                    "Kiwi physics actor motion collides with the reconstructed floor");
                using var throughGap = world.move("probe", new Transform3D(Basis.Identity, new Vector3(0, 2, 0)), Vector3.Down * 4);
                using var gapHits = throughGap["hits"].AsGodotArray();
                Check(gapHits.Count == 0 && throughGap["travel"].AsVector3().Y < -3.9f,
                    "Reconstructed collision proxy preserves an unobserved opening instead of sealing it");
            }
            finally { world.reset(); collider.Clear(); }
            restored.SetMeta("reconstruction_role", "Reference Only");
            using var reference = ActorFileImportOperations.MeshImportValues(path, restored);
            Check(!reference.ContainsKey("physics"), "Reference-only reconstruction does not enable physics on import");
        }
        finally { DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path)); }
    }

    private void CheckReconstructionPersistence()
    {
        using var project = new MotionTrackingDocument { footage = "user://unavailable_source.mkv" };
        const string mesh = "user://saved_reconstruction.res";
        string id = project.ReconstructionAssetId(mesh);
        project.RecordReconstructionAsset(id, mesh, "Room", "mesh", 1.25, 42, 1);
        project.RecordReconstructionAsset(project.ReconstructionAssetId(mesh), mesh, "Room revised", "mesh", 1.5, 43, 1);
        using var snapshot = project.Snapshot();
        Check(snapshot.reconstruction_id == project.reconstruction_id && snapshot.reconstruction_assets.Count == 1 &&
            snapshot.reconstruction_assets[0]["id"].AsString() == id &&
            snapshot.reconstruction_assets[0]["title"].AsString() == "Room revised",
            "Reconstruction asset identities survive snapshots and updating the same output");
        string path = $"user://reconstruction_manifest_{Guid.NewGuid():N}.tres";
        try
        {
            if (ResourceSaver.Save(project, path) != Error.Ok) { Check(false, "Reconstruction manifest save"); return; }
            using var reopened = ResourceLoader.Load<MotionTrackingDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened != null && reopened.reconstruction_id == project.reconstruction_id &&
                reopened.reconstruction_assets.Count == 1 && reopened.reconstruction_assets[0]["path"].AsString() == mesh &&
                reopened.reconstruction_assets[0]["source_signature"].AsInt64() == 43 &&
                reopened.reconstruction_assets[0]["depth_units"].AsInt32() == 1,
                "Manifest reopens with stable saved references even when footage and output files are offline");
            snapshot.reconstruction_assets.Clear();
            Check(project.reconstruction_assets.Count == 1, "Reference editing does not mutate prior reconstruction snapshots");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }


    private void CheckLearnedMultiview()
    {
        var size = new Vector2I(64, 48);
        var lens = new FootageCameraCalibration.Intrinsics(58, 64.0 / 48, new Vector2(.5f, .5f), 0, 0, 0, 0);
        var views = new List<FootageLearnedReconstruction.CalibratedView>();
        foreach (float offset in new[] { -.3f, .3f, .6f })
        {
            var camera = new Transform3D(Basis.Identity, new Vector3(offset, 0, 0));
            var normal = new Vector3(.65f, .12f, 1);
            var z = new float[size.X * size.Y];
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                var ray = FootageCameraCalibration.WorldRay(lens, camera, new Vector2((x + .5f) / size.X, (y + .5f) / size.Y));
                float distance = normal.Dot(new Vector3(0, 0, -4) - camera.Origin) / normal.Dot(ray);
                z[y * size.X + x] = -(camera.AffineInverse() * (camera.Origin + ray * distance)).Z;
            }
            float min = z.Min(d => 1 / d), max = z.Max(d => 1 / d);
            var inverse = z.Select(d => .1f + .8f * (1 / d - min) / (max - min)).ToArray();
            var anchors = new List<FootageLearnedReconstruction.Observation>();
            for (int y = 6; y < size.Y - 4; y += 10)
            for (int x = 5; x < size.X - 4; x += 10)
                anchors.Add(new FootageLearnedReconstruction.Observation(y * size.X + x, z[y * size.X + x],
                    new Vector2((x + .5f) / size.X, (y + .5f) / size.Y)));
            var mask = Enumerable.Repeat((byte)255, z.Length).ToArray();
            mask[z.Length / 2] = 0;
            var view = FootageLearnedReconstruction.Calibrate(inverse, Enumerable.Repeat((byte)220, z.Length * 4).ToArray(),
                size, lens, camera, anchors.ToArray(), mask, CancellationToken.None);
            Check(view != null && view.View.Result.Depth[z.Length / 2] == 0 &&
                view.View.Result.Confidence.Max() <= 128 && view.View.Result.ValidPixels > z.Length / 2,
                "Learned depth fits separate view scales, masks exclusions and limits heuristic confidence");
            if (view != null) views.Add(view);
        }
        if (views.Count >= 2)
        {
            var cloud = FootageLearnedReconstruction.Fuse(views.ToArray(), size, lens, .05f, false, CancellationToken.None);
            Check(cloud != null && cloud.Geometry.Vertices.Length > 100,
                "Independently calibrated learned views produce a cross-checked world-space cloud");
            Check(FootageLearnedReconstruction.Fuse(new[] { views[0], views[0] }, size, lens, .05f, false,
                CancellationToken.None) == null, "Learned fusion rejects duplicate viewpoints");
        }
    }

    private void CheckLearnedPredictionSampling()
    {
        var size = new Vector2I(2, 2);
        var source = new[] { .4f, .45f, .5f, .48f };
        Check(FootageMonocularDepth.TrySamplePrediction(source, size, Vector2.One * .5f, out float smooth) &&
            Math.Abs(smooth - .4575f) < .0001f, "Smooth learned prediction uses a consistent subpixel sample");
        var edge = new[] { .1f, .9f, .1f, .9f };
        Check(FootageMonocularDepth.TrySamplePrediction(edge, size, Vector2.One * .5f, out float atEdge) && atEdge == .9f,
            "Learned depth sampling preserves foreground/background discontinuities");
        var invalid = new[] { 0f, .5f, 1f, float.NaN };
        var resized = FootageMonocularDepth.Normalize(invalid, size, new Vector2I(4, 4), default);
        Check(float.IsNaN(resized[15]) && float.IsFinite(resized[0]) && float.IsFinite(resized[2]),
            "Resizing learned output does not fill invalid regions or contaminate valid neighbors");
        var observations = new[]
        {
            new FootageLearnedReconstruction.Observation(0, 4, new Vector2(.25f, .25f)),
            new FootageLearnedReconstruction.Observation(0, 2, new Vector2(.24f, .24f)),
            new FootageLearnedReconstruction.Observation(1, 3, new Vector2(.25f, .25f)),
            new FootageLearnedReconstruction.Observation(3, 3, new Vector2(.75f, .75f))
        };
        var anchors = FootageLearnedReconstruction.CalibrationAnchors(invalid, size, observations);
        Check(anchors.Length == 1 && anchors[0].Depth == 4, "Only independent valid raster samples can contribute learned scale anchors");
        bool rejected = false;
        try { FootageMonocularDepth.Normalize(source, size, new Vector2I(4096, 4096), default); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "Oversized learned depth targets fail before allocating the output buffer");
    }

    private void CheckMonocularCalibration()
    {
        var anchors = Enumerable.Range(0, 12).Select(i =>
        {
            float model = .1f + i * .065f;
            float depth = 1 / (.2f + .6f * model);
            if (i is 2 or 9) depth *= 2.2f;
            return new FootageMonocularDepthCalibration.Anchor(model, depth,
                new Vector2(.1f + .25f * (i % 4), .1f + .35f * (i / 4)));
        }).ToArray();
        var fit = FootageMonocularDepthCalibration.Estimate(anchors, default);
        Check(fit is { Anchors: 10 } result && Math.Abs(result.Slope - .6) < .0001 &&
            Math.Abs(result.Offset - .2) < .0001 && result.RelativeRms < .001,
            "Robust inverse-depth calibration recovers scale and shift despite bad landmark matches");
        Check(fit is { } solution && Math.Abs(solution.DepthAt(.5f) - 2) < .001f &&
            solution.DepthAt(0) == 0 && solution.DepthAt(1) == 0 && solution.DepthAt(float.NaN) == 0,
            "Calibrated learned depth refuses unsupported extrapolation and non-finite model output");
        var flat = anchors.Select(a => a with { Inverse = .5f }).ToArray();
        Check(FootageMonocularDepthCalibration.Estimate(flat, default) == null,
            "A flat model prediction cannot establish scene scale");
        var clustered = anchors.Select((a, i) => a with { Pixel = new Vector2(.4f + i * .001f, .4f) }).ToArray();
        Check(FootageMonocularDepthCalibration.Estimate(clustered, default) == null,
            "Clustered landmarks cannot certify full-image scale");
        var mapped = FootageMonocularDepth.ToApproximateDepth(new[] { float.NaN, 0f, 1f }, 2, 10);
        Check(mapped[0] == 0 && mapped[1] == 10 && mapped[2] == 2, "Invalid model pixels stay unknown even in manual-range depth");
    }

    // Middlebury 2003: real rectified nine-view sequences. View 2 and 6 are
    // separated by four equal translations; GT encodes quarter-pixel disparity.
    // Focal and baseline here set an arbitrary similarity scale only.
    private async Task CheckCapturedSequence(string folder, string name)
    {
        var size = new Vector2I(288, 240);
        int count = size.X * size.Y;
        const float focal = 450, baseline = 1;
        var lens = new FootageCameraCalibration.Intrinsics(2 * Math.Atan(375 / (2.0 * focal)) * 180 / Math.PI,
            450.0 / 375, Vector2.One * .5f);
        using var truth = Image.LoadFromFile(Path.Combine(folder, name + "-disp2.png"));
        if (truth == null || truth.GetSize() != new Vector2I(450, 375))
            throw new InvalidDataException("Missing captured disparity fixture: " + name);
        truth.Convert(Image.Format.L8);
        var gt = truth.GetData();
        var disparity = new float[count];
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
            disparity[y * size.X + x] = gt[(int)((y + .5f) * 375 / size.Y) * 450 + (int)((x + .5f) * 450 / size.X)] / 4f;
        var known = disparity.Where(d => d > 0).Order().ToArray();
        if (known.Length < count / 2) throw new InvalidDataException("Insufficient real ground truth.");
        float near = focal * baseline / (known[(known.Length - 1) * 99 / 100] * 1.15f);
        float far = focal * baseline / Math.Max(.5f, known[(known.Length - 1) / 100] * .8f);
        if (near >= far) throw new InvalidDataException("Invalid captured disparity range.");

        string path = Path.Combine(folder, name + ".mkv");
        string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var index = await CompositeFootageDecoder.ReadIndex(ffprobe, path, limit.Token);
        if (index.Times.Length != 9) throw new InvalidDataException("Expected nine real captured views.");
        var views = new List<FootageDepthSweep.View>();
        foreach (int ordinal in new[] { 2, 0, 4, 6 })
        {
            var pose = new Transform3D(Basis.Identity, Vector3.Right * ((ordinal - 2) * baseline / 4));
            var raw = await CompositeFootageDecoder.Decode(ffmpeg, path, index.Times[ordinal], size.X, size.Y, limit.Token, index.Color);
            var rgba = index.Color.LinearDecode ? MotionTrackingWorkspace.LinearProjectionBytes(raw, size.X, size.Y, limit.Token) : raw;
            var luma = new byte[count];
            for (int i = 0; i < count; i++)
                luma[i] = (byte)((54 * rgba[i * 4] + 183 * rgba[i * 4 + 1] + 19 * rgba[i * 4 + 2] + 128) >> 8);
            views.Add(new FootageDepthSweep.View(pose, luma, rgba));
        }
        var reference = views[0];
        var supports = views.Skip(1).ToArray();
        var stereo = await Task.Run(() => StereoDepth.Estimate(reference.Pixels, views[2].Pixels, size,
            focal * size.X / 450, baseline * .5, 128, .25f, limit.Token), limit.Token);
        var stereoErrors = Enumerable.Range(0, count)
            .Where(i => stereo != null && stereo.Confidence[i] > 0 && disparity[i] > 0 && stereo.Depth[i] > 0)
            .Select(i => Math.Abs(focal * baseline / stereo!.Depth[i] - disparity[i])).Order().ToArray();
        float stereoMedian = stereoErrors.Length == 0 ? float.PositiveInfinity : stereoErrors[stereoErrors.Length / 2];
        Check(stereoErrors.Length > known.Length * .1 && stereoMedian < 4,
            $"{name}: captured rectified stereo measured {stereoErrors.Length}/{known.Length}, median disparity error {stereoMedian:F3}px (original raster)");
        var automaticStereo = await Task.Run(() => FootageStereoRectification.Estimate(reference, views[2], size,
            lens, lens, 128, .25f, limit.Token), limit.Token);
        var remapErrors = Enumerable.Range(0, count).Where(i => automaticStereo != null && automaticStereo.Confidence[i] > 0 &&
                disparity[i] > 0 && automaticStereo.Depth[i] > 0)
            .Select(i => Math.Abs(focal * baseline / automaticStereo!.Depth[i] - disparity[i])).Order().ToArray();
        float remapMedian = remapErrors.Length == 0 ? float.PositiveInfinity : remapErrors[remapErrors.Length / 2];
        Check(remapErrors.Length > known.Length * .08 && remapMedian < 4,
            $"{name}: automatic calibrated stereo remapped {remapErrors.Length}/{known.Length} measured pixels, median disparity error {remapMedian:F3}px");
        var pairFit = await Task.Run(() => FootageStereoPairCalibration.Estimate(reference.Pixels, views[2].Pixels, size,
            lens, lens, baseline * .5, limit.Token), limit.Token);
        float pairDirection = pairFit?.RightCamera.Origin.Normalized().Dot(Vector3.Right) ?? float.NaN;
        float pairOrientation = pairFit?.RightCamera.Basis.Z.Dot(Vector3.Back) ?? float.NaN;
        Check(pairFit is { Inliers: >= 12 } && pairDirection > .8f && pairOrientation > .97f,
            $"{name}: independent image-pair pose estimated {pairFit?.Inliers ?? 0} static matches, direction {pairDirection:F3}, orientation {pairOrientation:F3}, RMS {pairFit?.ReprojectionRms:F3}px");
        var solved = await Task.Run(() => FootageDepthSweep.Estimate(reference, supports, size, lens, near, far, 96, limit.Token), limit.Token);
        if (solved == null) { Check(false, name + " captured sweep failed"); return; }
        var errors = Enumerable.Range(0, count)
            .Where(i => disparity[i] > 0 && solved.Confidence[i] > 0 && solved.Depth[i] > 0)
            .Select(i => Math.Abs(focal * baseline / solved.Depth[i] - disparity[i])).Order().ToArray();
        float median = errors.Length == 0 ? float.PositiveInfinity : errors[errors.Length / 2];
        float p80 = errors.Length == 0 ? float.PositiveInfinity : errors[(errors.Length - 1) * 4 / 5];
        Check(errors.Length > known.Length * .18 && median < 2.5f && p80 < 6,
            $"{name}: measured {errors.Length}/{known.Length}, median disparity error {median:F3}px, p80 {p80:F3}px (original raster)");
        var peers = await Task.Run(() => FootageDepthConsistency.SolvePeers(reference, supports, size, lens, near, far, 96, limit.Token), limit.Token);
        var first = new FootageDepthConsistency.DepthView(reference, solved, (1 / near - 1 / far) / 95);
        var verified = FootageDepthFusion.VerifyViews(peers.Prepend(first).ToArray(), size, lens, limit.Token);
        // Compare recovery to the original measured sweep using the same
        // actual captured frames and independent disparity ground truth.
        var hybrid = await Task.Run(() =>
        {
            var all = peers.Prepend(first).ToArray();
            return all.Select(view => view with
            {
                Result = FootageDepthSweep.SupplementStereo(view.View,
                    views.Where(other => other.Camera != view.Camera).ToArray(),
                    size, lens, near, far, 96, view.Result, limit.Token)
            }).ToArray();
        }, limit.Token);
        var recoveredViews = FootageDepthFusion.VerifyViews(hybrid, size, lens, limit.Token);
        var recovered = recoveredViews[0].Result;
        var hybridErrors = Enumerable.Range(0, count).Where(i => disparity[i] > 0 && recovered.Confidence[i] > 0 && recovered.Depth[i] > 0)
            .Select(i => Math.Abs(focal * baseline / recovered.Depth[i] - disparity[i])).Order().ToArray();
        float hybridMedian = hybridErrors.Length == 0 ? float.PositiveInfinity : hybridErrors[hybridErrors.Length / 2];
        float hybridP80 = hybridErrors.Length == 0 ? float.PositiveInfinity : hybridErrors[(hybridErrors.Length - 1) * 4 / 5];
        var originalVerified = verified[0].Result;
        int originalKnown = Enumerable.Range(0, count).Count(i => disparity[i] > 0 && originalVerified.Confidence[i] > 0 && originalVerified.Depth[i] > 0);
        Check(hybridErrors.Length >= originalKnown && hybridMedian < 2.5f && hybridP80 < 6,
            $"{name}: stereo-assisted verified coverage {hybridErrors.Length}/{known.Length} vs {originalKnown} original; median {hybridMedian:F3}px, p80 {hybridP80:F3}px");
        if (hybridErrors.Length >= originalKnown && hybridMedian < 2.5f && hybridP80 < 6) verified = recoveredViews;
        float spacing = focal * baseline / known[known.Length / 2] * .05f;
        var cloud = FootageDepthFusion.Fuse(verified, size, lens, spacing, limit.Token);
        Check(cloud is { ViewsUsed: >= 2, Geometry.Vertices.Length: > 100 } &&
            cloud.Geometry.Vertices.All(point => point.IsFinite()) && cloud.Colors.Length == cloud.Geometry.Vertices.Length,
            $"{name}: real captured depth fuses into {cloud?.Geometry.Vertices.Length ?? 0} finite colored world points");
        if (cloud == null) return;
        var surface = FootageSurfaceFusion.Build(cloud, verified, size, lens, spacing, limit.Token);
        Check(surface is { Geometry.Indices.Length: > 120 } &&
            surface.Geometry.Indices.All(i => (uint)i < (uint)surface.Geometry.Vertices.Length) &&
            surface.Geometry.Normals.All(n => n.IsFinite()),
            $"{name}: real captured depth produces {surface?.Geometry.Indices.Length / 3 ?? 0} valid surface triangles");

        if (surface != null && string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("KIWI_TUM_FIXTURES")))
            await CaptureReconstruction(name, reference, surface, verified, size, lens, spacing, limit.Token);

        // No supplied camera direction, orientation, 3D landmarks or depth
        // samples enter this separate test. Only the calibrated lens and a
        // chosen scalar baseline are supplied to the native camera solver.
        using var trackLimit = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var tracked = await Task.Run(() => CheckTrackedCapturedCameras(name, reference, views[2], views[3], size, lens,
            focal, baseline, disparity, known.Length, trackLimit.Token), trackLimit.Token);
        string? learnedModel = System.Environment.GetEnvironmentVariable("KIWI_RECONSTRUCTION_MODEL");
        if (!string.IsNullOrWhiteSpace(learnedModel))
        {
            using var modelLimit = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            await Task.Run(() => CheckCapturedLearnedModel(name, learnedModel, reference, views[2], size, lens,
                focal * baseline, disparity, tracked, modelLimit.Token), modelLimit.Token);
        }
    }

    private void CheckCapturedLearnedModel(string name, string modelPath, FootageDepthSweep.View reference,
        FootageDepthSweep.View peer, Vector2I size, FootageCameraCalibration.Intrinsics lens, float focalBaseline,
        float[] truth, TrackedCapture? tracked, CancellationToken token)
    {
        using var session = new LocalOnnxSession(modelPath);
        var estimate = FootageMonocularDepth.Estimate(reference.Rgba!, size, session, token);
        var second = FootageMonocularDepth.Estimate(peer.Rgba!, size, session, token);
        Check(estimate.Length == truth.Length && second.Length == truth.Length &&
            estimate.Count(float.IsFinite) > truth.Length * .98 && second.Count(float.IsFinite) > truth.Length * .98 &&
            !estimate.SequenceEqual(second),
            $"{name}: real Depth Anything model produces two distinct finite predictions using one local session");
        if (tracked != null)
        {
            var third = FootageMonocularDepth.Estimate(tracked.Views[2].Rgba!, size, session, token);
            if (CheckTrackedLearnedFusion(name, tracked, new[] { estimate, second, third }, size, lens,
                focalBaseline, truth, token)) _trackedLearnedSuccesses++;
        }

        // Independent relative-depth ordering, without knowing the model scale.
        var test = new List<int>();
        var anchors = new List<FootageLearnedReconstruction.Observation>();
        for (int y = 12; y < size.Y - 12; y += 12)
        for (int x = 12; x < size.X - 12; x += 12)
        {
            int slot = y * size.X + x;
            float d = truth[slot];
            if (d <= 0 || !float.IsFinite(estimate[slot])) continue;
            bool smooth = true;
            for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                if (Math.Abs(truth[(y + dy) * size.X + x + dx] - d) > Math.Max(.75f, d * .07f)) smooth = false;
            if (smooth && ((x / 12 + y / 12) % 3 == 0) && anchors.Count < 128)
                anchors.Add(new FootageLearnedReconstruction.Observation(slot, focalBaseline / d,
                    new Vector2((x + .5f) / size.X, (y + .5f) / size.Y)));
            else if ((x / 12 + y / 12) % 3 != 0) test.Add(slot);
        }
        int comparisons = 0, agreement = 0;
        for (int i = 0; i < test.Count; i++)
        for (int j = i + 1; j < test.Count; j++)
        {
            int a = test[i], b = test[j];
            if (Math.Abs(truth[a] - truth[b]) < Math.Max(1.5f, .12f * Math.Max(truth[a], truth[b]))) continue;
            comparisons++;
            if ((truth[a] - truth[b]) * (estimate[a] - estimate[b]) > 0) agreement++;
        }
        double ordering = agreement / (double)Math.Max(1, comparisons);
        Check(comparisons > 100 && ordering > .65,
            $"{name}: real learned inverse-depth ordering agrees with independent disparity for {ordering:P1} of {comparisons} separated pairs");
        var calibrated = FootageLearnedReconstruction.Calibrate(estimate, reference.Rgba!, size, lens, reference.Camera,
            anchors.ToArray(), null, token);
        if (calibrated == null)
        {
            // Rejection is not a successful metric reconstruction.
            GD.Print($"{name}: real model scale calibration rejected ({anchors.Count} candidate anchors)");
            return;
        }
        var result = calibrated.View.Result;
        var errors = test.Where(slot => result.Confidence[slot] > 0 && result.Depth[slot] > 0)
            .Select(slot => Math.Abs(result.Depth[slot] * truth[slot] / focalBaseline - 1)).Order().ToArray();
        float median = errors.Length == 0 ? float.PositiveInfinity : errors[errors.Length / 2];
        Check(errors.Length >= test.Count * .15 && median < .30f && result.Confidence.Max() <= 128,
            $"{name}: learned scale fits {calibrated.Fit.Anchors} sparse anchors, held-out relative error {median:P1}, {errors.Length}/{test.Count} supported");
    }

    private sealed record TrackedCapture(FootageDepthSweep.View[] Views, FootageLearnedReconstruction.Observation[][] Anchors);

    private bool CheckTrackedLearnedFusion(string name, TrackedCapture tracked, float[][] predictions,
        Vector2I size, FootageCameraCalibration.Intrinsics lens, float focalBaseline, float[] truth, CancellationToken token)
    {
        // No ground-truth depth, supplied camera poses or scale-fit reference
        // samples are used here. The solver's observed 3D feature tracks and
        // recovered camera poses supply each view's calibration.
        var fitted = new List<FootageLearnedReconstruction.CalibratedView>();
        for (int i = 0; i < tracked.Views.Length; i++)
        {
            var view = tracked.Views[i];
            var result = FootageLearnedReconstruction.Calibrate(predictions[i], view.Rgba!, size, lens, view.Camera,
                tracked.Anchors[i], null, token);
            if (result != null) fitted.Add(result);
        }
        if (fitted.Count < 2)
        {
            GD.Print($"{name}: footage-solved learned fusion rejected scale fits ({fitted.Count}/3 views)");
            return false;
        }
        var sparse = tracked.Anchors[0].Select(a => a.Depth).Order().ToArray();
        if (sparse.Length < 6) return false;
        float spacing = sparse[sparse.Length / 2] * .035f;
        var verified = FootageDepthFusion.VerifyViews(fitted.Select(v => v.View).ToArray(), size, lens, token);
        var cloud = FootageDepthFusion.Fuse(verified, size, lens, spacing, token);
        if (cloud == null)
        {
            GD.Print($"{name}: footage-solved learned fusion rejected inconsistent views");
            return false;
        }
        var errors = new List<float>();
        foreach (var point in cloud.Geometry.Vertices)
        {
            var uv = FootageCameraCalibration.Project(lens, Transform3D.Identity, point);
            if (!uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1 || point.Z >= 0) continue;
            int slot = FootageDepthConsistency.PixelIndex(uv, size);
            if (truth[slot] > 0) errors.Add(Math.Abs(-point.Z * truth[slot] / focalBaseline - 1));
        }
        errors.Sort();
        float median = errors.Count == 0 ? float.PositiveInfinity : errors[errors.Count / 2];
        var mesh = FootageSurfaceFusion.Build(cloud, verified, size, lens, spacing, token);
        bool valid = cloud.ViewsUsed >= 2 && errors.Count > 100 && median < .25f &&
            mesh is { Geometry.Indices.Length: > 120 } &&
            mesh.Geometry.Vertices.All(point => point.IsFinite()) &&
            mesh.Geometry.Indices.All(index => (uint)index < (uint)mesh.Geometry.Vertices.Length);
        GD.Print($"{name}: footage-solved learned fusion {(valid ? "accepted" : "insufficient")}: {fitted.Count}/3 scale fits, " +
            $"{cloud.Geometry.Vertices.Length} world points, {mesh?.Geometry.Indices.Length / 3 ?? 0} surface triangles, " +
            $"held-out relative error {median:P1} ({errors.Count} evaluated points)");
        return valid;
    }

    private TrackedCapture? CheckTrackedCapturedCameras(string name, FootageDepthSweep.View first,
        FootageDepthSweep.View middle, FootageDepthSweep.View last, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float focal, float baseline, float[] truth,
        int known, CancellationToken token)
    {
        var a = new FootageLumaFrame(size.X, size.Y, first.Pixels);
        var b = new FootageLumaFrame(size.X, size.Y, middle.Pixels);
        var c = new FootageLumaFrame(size.X, size.Y, last.Pixels);
        var dimensions = (Vector2)size;
        var points = FootagePointTracker.Detect(a, 80, cancellation: token,
            accept: p => p.X >= 15 && p.Y >= 15 && p.X < size.X - 15 && p.Y < size.Y - 15);
        var matches = new List<FootageRelativePose.Pair>();
        var observations = new Dictionary<string, Vector2>();
        foreach (var point in points)
        {
            token.ThrowIfCancellationRequested();
            var m = FootagePointTracker.Track(a, b, point, point, 12, 48, .78, token);
            if (!m.Found) continue;
            var n = FootagePointTracker.Track(b, c, m.Position, m.Position * 2 - point, 12, 32, .78, token);
            if (!n.Found) continue;
            var direct = FootagePointTracker.Track(a, c, point, n.Position, 12, 8, .78, token);
            if (!direct.Found || direct.Position.DistanceTo(n.Position) > 2) continue;
            string id = matches.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            matches.Add(new FootageRelativePose.Pair(id, point / dimensions, direct.Position / dimensions));
            observations[id] = m.Position / dimensions;
        }
        var estimate = FootageRelativePose.Solve(lens, matches, baseline, .007, token);
        bool solved = estimate is { } pose && pose.Points.Length >= 8 &&
            FootageCameraCalibration.ValidCamera(pose.Camera);
        Check(solved, $"{name}: captured frames yielded {matches.Count} tracked correspondences and {estimate?.Points.Length ?? 0} solved static points without imported camera poses");
        if (!solved || estimate is not { } solution) return null;
        // The calibrated capture direction is used for evaluation only.
        var actual = first.Camera.AffineInverse() * last.Camera;
        float direction = solution.Camera.Origin.Normalized().Dot(actual.Origin.Normalized());
        float orientation = solution.Camera.Basis.Z.Dot(actual.Basis.Z);
        Check(direction > .85f && orientation > .97f,
            $"{name}: camera solve direction agreement {direction:F3}, optical-axis agreement {orientation:F3}");
        var world = solution.Points.Select(point =>
            new FootageCameraResection.Observation(point.World, observations[point.Id])).ToArray();
        var mid = FootageCameraResection.Solve(lens, world, Transform3D.Identity.InterpolateWith(solution.Camera, .5f),
            .008, token);
        var actualMiddle = first.Camera.AffineInverse() * middle.Camera;
        Check(mid is { Inliers: >= 6 } recovered && recovered.Camera.Origin.DistanceTo(actualMiddle.Origin) < baseline * .3f &&
            recovered.Camera.Basis.Z.Dot(actualMiddle.Basis.Z) > .97f,
            $"{name}: tracked intermediate camera resection retained {mid?.Inliers ?? 0} measured landmarks");
        if (mid is not { } recoveredMid || direction <= .85f || orientation <= .97f) return null;
        var sparseDepth = solution.Points.Select(point => -point.World.Z).Where(z => float.IsFinite(z) && z > .01f).Order().ToArray();
        if (sparseDepth.Length < 8) { Check(false, name + ": insufficient solved depth bounds"); return null; }
        float near = Math.Max(.01f, sparseDepth[sparseDepth.Length / 10] * .55f);
        float far = sparseDepth[(sparseDepth.Length - 1) * 9 / 10] * 1.8f;
        var input = first with { Camera = Transform3D.Identity };
        var supports = new[] { middle with { Camera = recoveredMid.Camera }, last with { Camera = solution.Camera } };
        var dense = FootageDepthSweep.Estimate(input, supports, size, lens, near, far, 96, token);
        if (dense == null) { Check(false, name + ": dense solve using tracked cameras returned no result"); return null; }
        var errors = Enumerable.Range(0, truth.Length).Where(i => truth[i] > 0 && dense.Confidence[i] > 0 && dense.Depth[i] > 0)
            .Select(i => Math.Abs(focal * baseline / dense.Depth[i] - truth[i])).Order().ToArray();
        float median = errors.Length == 0 ? float.PositiveInfinity : errors[errors.Length / 2];
        Check(errors.Length > known * .025 && median < 6,
            $"{name}: camera-solved depth measured {errors.Length}/{known} pixels, median disparity error {median:F3}px");
        var frames = supports.Prepend(input).ToArray();
        var byId = matches.ToDictionary(pair => pair.Id);
        var anchors = new FootageLearnedReconstruction.Observation[frames.Length][];
        for (int i = 0; i < frames.Length; i++)
        {
            var list = new List<FootageLearnedReconstruction.Observation>();
            var inverse = frames[i].Camera.AffineInverse();
            foreach (var point in solution.Points)
            {
                var pair = byId[point.Id];
                var pixel = i == 0 ? pair.First : i == 1 ? observations[point.Id] : pair.Second;
                var local = inverse * point.World;
                var projected = FootageCameraCalibration.ProjectCameraSpace(lens, local);
                if (local.Z >= 0 || !projected.IsFinite() || projected.DistanceTo(pixel) > .008f ||
                    pixel.X is < 0 or >= 1 || pixel.Y is < 0 or >= 1) continue;
                list.Add(new FootageLearnedReconstruction.Observation(
                    FootageDepthConsistency.PixelIndex(pixel, size), -local.Z, pixel));
            }
            anchors[i] = list.ToArray();
        }
        return new TrackedCapture(frames, anchors);
    }
}
