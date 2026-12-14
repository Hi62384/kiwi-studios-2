using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class SceneReconstructionTest
{
    private readonly record struct TimedImage(double Time, string Path);
    private readonly record struct TimedPose(double Time, Transform3D Pose);
    private readonly record struct CapturedFrame(TimedImage Color, TimedPose Camera);

    private static string[][] ReadRows(string file) => File.ReadLines(file)
        .Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith("#"))
        .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToArray();

    private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

    private static int Closest<T>(T[] sorted, double time, Func<T, double> timestamp)
    {
        int lo = 0, hi = sorted.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (timestamp(sorted[mid]) < time) lo = mid + 1; else hi = mid;
        }
        if (lo == 0) return 0;
        if (lo == sorted.Length) return lo - 1;
        return Math.Abs(timestamp(sorted[lo - 1]) - time) < Math.Abs(timestamp(sorted[lo]) - time) ? lo - 1 : lo;
    }

    private async Task CheckMovingSequence(string folder)
    {
        // TUM RGB-D Freiburg 3: continuous real RGB images, registered
        // independent depth sensor and motion-capture camera trajectory.
        string name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
        var rgb = ReadRows(Path.Combine(folder, "rgb.txt")).Select(row => new TimedImage(Number(row[0]), row[1])).OrderBy(x => x.Time).ToArray();
        var depths = ReadRows(Path.Combine(folder, "depth.txt")).Select(row => new TimedImage(Number(row[0]), row[1])).OrderBy(x => x.Time).ToArray();
        var opticalToGodot = new Basis(Vector3.Right, Vector3.Down, Vector3.Forward);
        var poses = ReadRows(Path.Combine(folder, "groundtruth.txt")).Select(row =>
        {
            var position = new Vector3((float)Number(row[1]), (float)Number(row[2]), (float)Number(row[3]));
            var orientation = new Quaternion((float)Number(row[4]), (float)Number(row[5]), (float)Number(row[6]), (float)Number(row[7])).Normalized();
            return new TimedPose(Number(row[0]), new Transform3D(new Basis(orientation) * opticalToGodot, position));
        }).Where(p => FootageCameraCalibration.ValidCamera(p.Pose)).OrderBy(p => p.Time).ToArray();
        if (rgb.Length < 30 || depths.Length < 30 || poses.Length < 30) throw new InvalidDataException("Incomplete RGB-D fixture.");
        var samples = new List<CapturedFrame>();
        // Subsample the actual camera stream, not the ground-truth geometry.
        // Interpolate the motion-capture pose at each RGB timestamp.
        for (int i = 0; i < rgb.Length; i += Math.Max(1, rgb.Length / 160))
        {
            var frame = rgb[i];
            int k = Closest(poses, frame.Time, p => p.Time);
            if (Math.Abs(poses[k].Time - frame.Time) > .025) continue;
            int left = poses[k].Time <= frame.Time ? k : k - 1;
            int right = left + 1;
            if (left < 0 || right >= poses.Length || poses[right].Time - poses[left].Time > .06) continue;
            float amount = (float)((frame.Time - poses[left].Time) / (poses[right].Time - poses[left].Time));
            var pose = poses[left].Pose.InterpolateWith(poses[right].Pose, Math.Clamp(amount, 0, 1));
            samples.Add(new CapturedFrame(frame, new TimedPose(frame.Time, pose)));
        }
        if (samples.Count < 6) throw new InvalidDataException("Not enough synchronized RGB/camera frames.");

        CapturedFrame reference = default;
        CapturedFrame[] peers = Array.Empty<CapturedFrame>();
        TimedImage truthFrame = default;
        foreach (var frame in samples.OrderBy(f => Math.Abs(f.Color.Time - samples[samples.Count / 2].Color.Time)))
        {
            int depthIndex = Closest(depths, frame.Color.Time, d => d.Time);
            if (Math.Abs(depths[depthIndex].Time - frame.Color.Time) > .035) continue;
            var camera = frame.Camera.Pose;
            var candidates = samples.Where(f => Math.Abs(f.Color.Time - frame.Color.Time) is > .05 and < 4 &&
                    f.Camera.Pose.Basis.Z.Dot(camera.Basis.Z) > .85f)
                .Select(f => (Frame: f, Baseline: (f.Camera.Pose.Origin - camera.Origin).Cross(camera.Basis.Z).Length()))
                .Where(f => f.Baseline is > .055f and < .5f).OrderBy(f => Math.Abs(f.Baseline - .18f));
            var distinct = new List<CapturedFrame>(3);
            foreach (var candidate in candidates)
            {
                if (distinct.Any(f => f.Camera.Pose.Origin.DistanceTo(candidate.Frame.Camera.Pose.Origin) < .04f)) continue;
                distinct.Add(candidate.Frame);
                if (distinct.Count == 3) break;
            }
            if (distinct.Count < 3) continue;
            reference = frame; peers = distinct.ToArray(); truthFrame = depths[depthIndex]; break;
        }
        if (peers.Length < 3) throw new InvalidDataException("No overlapping translated real camera group found.");

        var size = new Vector2I(240, 180);
        int count = size.X * size.Y;
        // Dataset intrinsics in the original 640x480 image. Pixel centers
        // follow Kiwi's normalized coordinates; Freiburg 3 images are rectified.
        double fx = 535.4, fy = 539.2;
        var lens = new FootageCameraCalibration.Intrinsics(2 * Math.Atan(480 / (2 * fy)) * 180 / Math.PI,
            (fy / 480) / (fx / 640), new Vector2(320.6f / 640, 248.1f / 480));
        var inverse = reference.Camera.Pose.AffineInverse();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var views = new List<FootageDepthSweep.View>();
        bool dynamicScene = name.Contains("walking_xyz", StringComparison.OrdinalIgnoreCase);
        string? matteModel = System.Environment.GetEnvironmentVariable("KIWI_RECONSTRUCTION_SUBJECT_MODEL");
        var subject = new FootageSubjectExclusion.Options(dynamicScene ? matteModel ?? "" : "", .65f, 3);
        if (dynamicScene && !subject.Enabled) throw new InvalidDataException("The dynamic fixture requires the local subject model.");
        using var subjectSession = subject.Open();
        foreach (var frame in peers.Prepend(reference))
        {
            var bytes = await CompositeFootageDecoder.Decode(ActorVideo.executable("ffmpeg"), Path.Combine(folder, frame.Color.Path),
                0, size.X, size.Y, limit.Token, default);
            var luma = new byte[count];
            for (int i = 0; i < count; i++)
                luma[i] = (byte)((54 * bytes[i * 4] + 183 * bytes[i * 4 + 1] + 19 * bytes[i * 4 + 2] + 128) >> 8);
            var mask = FootageSubjectExclusion.Predict(subjectSession, subject, bytes, size, null, limit.Token);
            views.Add(new FootageDepthSweep.View(inverse * frame.Camera.Pose, luma, bytes, mask));
        }

        if (dynamicScene)
        {
            int[] excluded = views.Select(view => view.AnalysisMask?.Count(value => value == 0) ?? 0).ToArray();
            Check(excluded.Count(pixels => pixels > count / 100 && pixels < count * .9f) >= 2,
                $"{name}: actual local subject model produces nontrivial independent frame masks ({string.Join(",", excluded)})");
            string report = ProjectSettings.GlobalizePath("res://.godot/verification/reconstruction_visual");
            Directory.CreateDirectory(report);
            for (int i = 0; i < views.Count; i++)
            {
                using var sourceImage = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgba8, views[i].Rgba!);
                sourceImage.SavePng(Path.Combine(report, $"{name}_source_{i}.png"));
                using var maskImage = Image.CreateFromData(size.X, size.Y, false, Image.Format.L8,
                    views[i].AnalysisMask ?? Enumerable.Repeat((byte)255, count).ToArray());
                maskImage.SavePng(Path.Combine(report, $"{name}_mask_{i}.png"));
            }
        }

        // Retain the independent depth sensor's full 16 bits. Never feed
        // its samples into the matching algorithm (only broad search bounds).
        var start = new System.Diagnostics.ProcessStartInfo(ActorVideo.executable("ffmpeg"))
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { "-nostdin", "-v", "error", "-i", Path.Combine(folder, truthFrame.Path),
                     "-frames:v", "1", "-pix_fmt", "gray16le", "-f", "rawvideo", "-threads", "1", "pipe:1" })
            start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Cannot read RGB-D ground truth.");
        byte[] raw = new byte[640 * 480 * 2];
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardOutput.BaseStream.ReadExactlyAsync(raw, limit.Token);
            await process.WaitForExitAsync(limit.Token);
            if (process.ExitCode != 0) throw new InvalidDataException(await stderr);
        }
        finally { if (!process.HasExited) process.Kill(true); }
        var gt = new float[count];
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int index = ((int)((y + .5) * 480 / size.Y) * 640 + (int)((x + .5) * 640 / size.X)) * 2;
            gt[y * size.X + x] = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(index, 2)) / 5000f;
        }
        int known = gt.Count(d => d > 0);
        if (known < count / 4) throw new InvalidDataException("Insufficient independent ground truth.");
        var ordered = gt.Where(d => d > 0).Order().ToArray();
        float near = Math.Max(.25f, ordered[ordered.Length / 100] * .75f);
        float far = Math.Min(12, ordered[ordered.Length * 99 / 100] * 1.35f);
        var first = views[0];
        var supports = views.Skip(1).ToArray();
        var initial = await Task.Run(() => FootageDepthSweep.Estimate(first, supports, size, lens, near, far, 96, limit.Token), limit.Token);
        if (initial == null) { Check(false, name + ": no moving-camera depth result"); return; }
        var witnesses = await Task.Run(() => FootageDepthConsistency.SolvePeers(first, supports, size, lens, near, far, 96, limit.Token), limit.Token);
        var verified = FootageDepthFusion.VerifyViews(witnesses.Prepend(new FootageDepthConsistency.DepthView(first,
            initial, (1 / near - 1 / far) / 95)).ToArray(), size, lens, limit.Token);
        var measured = verified[0].Result;
        if (dynamicScene)
        {
            Check(verified.All(view => view.View.AnalysisMask == null ||
                Enumerable.Range(0, count).All(i => view.View.AnalysisMask[i] >= 128 ||
                    view.Result.Depth[i] == 0 && view.Result.Confidence[i] == 0)),
                $"{name}: subject exclusions remain unknown in all independently verified depth maps");
            // The independent RGB-D sensor includes moving people. Evaluate
            // only pixels outside the authored/model exclusion, not the
            // apparent depth of a moving subject that was intentionally removed.
            known = Enumerable.Range(0, count).Count(i => gt[i] > 0 &&
                (first.AnalysisMask == null || first.AnalysisMask[i] >= 128));
        }
        var errors = Enumerable.Range(0, count).Where(i => gt[i] > 0 && measured.Confidence[i] > 0 && measured.Depth[i] > 0)
            .Select(i => Math.Abs(measured.Depth[i] - gt[i]) / gt[i]).Order().ToArray();
        double coverage = errors.Length / (double)known;
        float median = errors.Length == 0 ? float.PositiveInfinity : errors[errors.Length / 2];
        float p80 = errors.Length == 0 ? float.PositiveInfinity : errors[(errors.Length - 1) * 4 / 5];
        bool textureless = name.Contains("notexture", StringComparison.OrdinalIgnoreCase);
        Check(textureless ? coverage < .12 || median < .20f && p80 < .40f
            : dynamicScene ? known > count / 10 && coverage > .015 && median < .20f && p80 < .40f
            : coverage > .04 && median < .15f && p80 < .35f,
            $"{name}: synchronized moving-camera metric depth coverage {coverage:P1}, median relative error {median:P1}, p80 {p80:P1}");
        if (!textureless)
        {
            float spacing = Math.Clamp(ordered[ordered.Length / 2] * .025f, .025f, .1f);
            var cloud = FootageDepthFusion.Fuse(verified, size, lens, spacing, limit.Token);
            Check(cloud is { ViewsUsed: >= 2, Geometry.Vertices.Length: > 100 } &&
                cloud.Geometry.Vertices.All(p => p.IsFinite()), $"{name}: metric colored point cloud has {cloud?.Geometry.Vertices.Length ?? 0} vertices");
            if (cloud != null)
            {
                var mesh = FootageSurfaceFusion.Build(cloud, verified, size, lens, spacing, limit.Token);
                Check(mesh is { Geometry.Indices.Length: > 120 } &&
                    mesh.Geometry.Indices.All(i => (uint)i < (uint)mesh.Geometry.Vertices.Length),
                    $"{name}: measured surfaces yield {mesh?.Geometry.Indices.Length / 3 ?? 0} triangles");
                if (mesh != null) await CaptureReconstruction(name, first, mesh, verified, size, lens, spacing, limit.Token);
            }
        }
    }
}
