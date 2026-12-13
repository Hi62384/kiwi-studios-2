using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public partial class MotionTrackingTest
{
    private void CheckLongPointRecovery()
    {
        var dimensions = new Vector2(Width, Height);
        var start = new MotionTrackingWorkspace.Sample(0, Feature / dimensions, 1, true, false);
        var blank = new FootageLumaFrame(Width, Height, new byte[Width * Height]);
        var images = new[] { Frame(0, 0), Frame(2, 1) }
            .Concat(Enumerable.Repeat(blank, 13))
            .Concat(new[] { Frame(8, 4), Frame(8, 4), Frame(8, 4), Frame(8, 4), Frame(8, 4) }).ToArray();
        var frames = images.Select((image, index) => new FootageTrackingDecode.TimedFrame(index * .1, image)).ToArray();
        var tracked = MotionTrackingWorkspace.TrackFrames(frames, 0, 1, start, Array.Empty<MotionTrackingWorkspace.Sample>(),
            dimensions, 12, 18, .7, true, default);
        Check(tracked.Count == frames.Length && tracked.Skip(2).Take(13).All(sample => sample.Lost) &&
            !tracked[^1].Lost && (tracked[^1].Point * dimensions).DistanceTo(Feature + new Vector2(8, 4)) < .5f,
            "Point recovery continues after a long occlusion with explicit lost markers");
        var correction = new MotionTrackingWorkspace.Sample(frames[15].Seconds + .012,
            (Feature + new Vector2(8, 4)) / dimensions, 1, true, false);
        var repaired = MotionTrackingWorkspace.TrackFrames(frames, 0, 1, start, new[] { correction },
            dimensions, 12, 18, .7, true, default);
        Check(repaired.Count == frames.Length && repaired[15] == correction && !repaired[16].Lost,
            "A subframe manual correction resumes tracking even during a long loss");
        var offGrid = start with { Time = .012 };
        var anchored = MotionTrackingWorkspace.TrackFrames(frames, 0, 1, offGrid, Array.Empty<MotionTrackingWorkspace.Sample>(),
            dimensions, 12, 18, .7, false, default);
        Check(anchored[0] == offGrid, "A manually authored source time is retained without a duplicate decoded key");
        var variable = new[] { 0d, .1, .4, .45 };
        var late = start with { Time = .22 };
        var anchors = MotionTrackingWorkspace.ManualFrameAnchors(variable, new[] { late }, Array.Empty<double>());
        Check(anchors.TryGetValue(1, out var preserved) && preserved == late,
            "Variable-rate manual keys use the appropriate adjacent frame midpoint");
        var across = MotionTrackingWorkspace.ManualFrameAnchors(variable, new[] { late }, new[] { .2 });
        Check(across.Count == 0, "A correction cannot attach to a neighboring frame across a shot boundary");
        // The same continuation must preserve trusted templates and lost
        // counts across window boundaries, in both directions.
        async Task CompareWindows()
        {
            var times = frames.Select(frame => frame.Seconds).ToArray();
            Task<List<FootageTrackingDecode.TimedFrame>> Read(int at,int count,System.Threading.CancellationToken token)
                => Task.FromResult(frames.Skip(at).Take(count).ToList());
            var split = await MotionTrackingWorkspace.TrackIndexedPoint(times,1,3,start,Array.Empty<MotionTrackingWorkspace.Sample>(),
                dimensions,12,18,.7,true,false,false,Array.Empty<double>(),Read,default);
            Check(split.Samples.SequenceEqual(tracked) && split.Times.SequenceEqual(times),
                "Bounded-window tracking retains the trusted reference and recovery cadence across a long loss");
            var reverse = MotionTrackingWorkspace.TrackFrames(frames,frames.Length-1,-1,tracked[^1],
                Array.Empty<MotionTrackingWorkspace.Sample>(),dimensions,12,18,.7,true,default);
            var reverseSplit = await MotionTrackingWorkspace.TrackIndexedPoint(times,-1,4,tracked[^1],
                Array.Empty<MotionTrackingWorkspace.Sample>(),dimensions,12,18,.7,true,false,false,Array.Empty<double>(),Read,default);
            Check(reverseSplit.Samples.SequenceEqual(reverse), "Reverse window tracking matches the contiguous solver");
        }
        CompareWindows().GetAwaiter().GetResult();
        CheckPlanarSafety();
        CheckLocalModelPreferences();
        var malformed = new FootageLumaFrame(Width, Height, new byte[3]);
        Check(!FootagePointTracker.Track(malformed, images[0], Feature, Feature, 12, 18, .7).Found &&
            FootagePointTracker.Detect(malformed, 10).Length == 0 &&
            !FootagePointTracker.Track(images[0], images[0], Feature, Feature, 12, 18, double.NaN).Found,
            "Malformed frame buffers and invalid confidence thresholds cannot produce matches");
        var sourceRaster = MotionTrackingWorkspace.TrackingRaster(3840,2160,2);
        Check(sourceRaster == new Vector2I(3840,2160) &&
            (long)sourceRaster.X*sourceRaster.Y*4 <= FootageTrackingDecode.MemoryBudget &&
            MotionTrackingWorkspace.TrackingRaster(1920,1080,0).X == 720,
            "Source-detail tracking retains 4K luma when four frames fit in the fixed image budget");
    }

    private void CheckLocalModelPreferences()
    {
        string root = "user://tracking_model_fixture_" + Guid.NewGuid().ToString("N");
        string config = root + "/models.cfg";
        string installed = root + "/movenet_singlepose.onnx";
        string custom = root + "/custom.onnx";
        DirAccess.MakeDirRecursiveAbsolute(root);
        try
        {
            using (var output = Godot.FileAccess.Open(installed, Godot.FileAccess.ModeFlags.Write)) output.Store8(1);
            using (var output = Godot.FileAccess.Open(custom, Godot.FileAccess.ModeFlags.Write)) output.Store8(1);
            Check(TrackingLocalModels.Resolve("body", config, root) == ProjectSettings.GlobalizePath(installed) &&
                TrackingLocalModels.Resolve("face", config, root).Length == 0, "Installed local models resolve by explicit model role");
            Check(TrackingLocalModels.Remember("body", custom, config) == Error.Ok &&
                TrackingLocalModels.Resolve("body", config, root) == custom, "A chosen model persists in local preferences");
            DirAccess.RemoveAbsolute(custom);
            Check(TrackingLocalModels.Resolve("body", config, root) == ProjectSettings.GlobalizePath(installed) &&
                TrackingLocalModels.Remember("body", "", config) == Error.Ok &&
                TrackingLocalModels.Resolve("body", config, root).Length == 0, "Missing files fall back safely; clearing disables automatic selection");
        }
        finally
        {
            DirAccess.RemoveAbsolute(installed);
            DirAccess.RemoveAbsolute(custom);
            DirAccess.RemoveAbsolute(config);
            DirAccess.RemoveAbsolute(root);
        }
    }

    private void CheckPlanarSafety()
    {
        var region = new Rect2(.1f, .1f, .8f, .8f);
        var identity = new[] { 1d, 0, 0, 0, 1, 0, 0, 0, 1 };
        var scaled = identity.Select(value => value * 1e-14).ToArray();
        var horizon = new[] { 1d, 0, 0, 0, 1, 0, 2, 0, -1 };
        Check(FootagePlanarSolver.Inverse(scaled) != null &&
            FootagePlanarSolver.Map(scaled, region.GetCenter()).DistanceTo(region.GetCenter()) < .0001f &&
            FootagePlanarSolver.ProjectRegion(region, scaled).Length == 4,
            "Homography validity is independent of the arbitrary coefficient scale");
        Check(FootagePlanarSolver.Inverse(horizon) != null && MotionTrackingWorkspace.ObjectCorners(region, horizon).Length == 0,
            "A projective horizon crossing a tracked rectangle is rejected");
        var project = new MotionTrackingDocument { planar_reference = region };
        project.planar_samples.Add(new Godot.Collections.Dictionary { ["time"] = 0d, ["matrix"] = identity, ["rms"] = 0d });
        project.planar_samples.Add(new Godot.Collections.Dictionary { ["time"] = .1, ["valid"] = false });
        project.planar_samples.Add(new Godot.Collections.Dictionary { ["time"] = .2, ["matrix"] = identity, ["rms"] = 0d });
        Check(MotionTrackingWorkspace.ProjectionAt(project, .1, .15) == null &&
            MotionTrackingWorkspace.ProjectionAt(project, .09, .15) == null &&
            MotionTrackingWorkspace.ProjectionAt(project, .11, .15) == null &&
            MotionTrackingWorkspace.ProjectionAt(project, .2, .15) != null,
            "Planar playback cannot interpolate or hold through an explicit failed frame");
        using var json = System.Text.Json.JsonDocument.Parse(MotionTrackingWorkspace.ExportTrackingJson(project));
        var row = json.RootElement.GetProperty("plane").GetProperty("samples")[1];
        Check(!row.GetProperty("valid").GetBoolean() && row.GetProperty("matrix").ValueKind == System.Text.Json.JsonValueKind.Null,
            "Tracking JSON preserves planar failures without a fictitious transform");
    }

    // CI supplies a pinned, unmodified OpenCV sample of real outdoor footage.
    // This is a consistency smoke test, not an annotated accuracy benchmark.
    private async Task CheckRealTrackingFootage()
    {
        string? path = System.Environment.GetEnvironmentVariable("KIWI_TRACKING_REAL_FOOTAGE");
        if (string.IsNullOrWhiteSpace(path))
        {
            GD.Print("SKIP real tracking fixture (KIWI_TRACKING_REAL_FOOTAGE not set)");
            return;
        }
        const int width = 320, height = 240;
        string decoder = ActorVideo.executable("ffmpeg");
        var frames = await FootageTrackingDecode.Read(decoder, path, width, height, 0, 2, default, lowResource: true);
        Check(frames.Count >= 8 && frames.Zip(frames.Skip(1), (a, b) => a.Seconds < b.Seconds).All(valid => valid) &&
            frames.Sum(frame => (long)frame.Image.Pixels.Length) <= FootageTrackingDecode.MemoryBudget,
            "Real footage decodes in source timestamp order inside the bounded image budget");
        if (frames.Count < 8) return;
        var dimensions = new Vector2(width, height);
        var points = FootagePointTracker.Detect(frames[0].Image, 18)
            .Where(point => point.X > 12 && point.Y > 12 && point.X < width - 13 && point.Y < height - 13).Take(12);
        int consistent = 0;
        List<MotionTrackingWorkspace.Sample>? measured = null;
        foreach (var point in points)
        {
            var seed = new MotionTrackingWorkspace.Sample(frames[0].Seconds, point / dimensions, 1, true, false);
            var forward = MotionTrackingWorkspace.TrackFrames(frames, 0, 1, seed,
                Array.Empty<MotionTrackingWorkspace.Sample>(), dimensions, 8, 12, .76, false, default);
            if (forward.Count < frames.Count || forward[^1].Lost) continue;
            var backward = MotionTrackingWorkspace.TrackFrames(frames, frames.Count - 1, -1, forward[^1],
                Array.Empty<MotionTrackingWorkspace.Sample>(), dimensions, 8, 12, .76, false, default);
            if (backward.Count == frames.Count && !backward[^1].Lost &&
                (backward[^1].Point * dimensions).DistanceTo(point) < 2)
            {
                consistent++;
                measured ??= forward;
            }
        }
        Check(consistent >= 3, $"Real outdoor footage retains at least three cycle-consistent feature tracks ({consistent})");
        if (measured != null)
        {
            // Edit a real decoded feature, rerun the tracker around the key,
            // and restore the exact original observation and source time.
            int middle = measured.FindIndex(1, sample => sample.Observed && sample.Time < measured[^1].Time);
            Check(middle > 0, "Real-footage track has an observed interior correction frame");
            if (middle > 0)
            {
                var original = measured[middle];
                var track = new Godot.Collections.Dictionary
                {
                    ["times"] = measured.Select(sample => sample.Time).ToArray(),
                    ["points"] = measured.Select(sample => sample.Point).ToArray(),
                    ["quality"] = measured.Select(sample => sample.Quality).ToArray(),
                    ["flags"] = measured.Select(sample => (sample.Manual ? 1 : 0) | (sample.Lost ? 2 : 0) |
                        (sample.Uncertain ? 4 : 0) | (sample.Estimated ? 8 : 0)).ToArray(),
                    ["fb_error"] = measured.Select(sample => sample.ForwardBackwardError).ToArray()
                };
                var correction = original with { Manual = true, Point = original.Point + new Vector2(1f / width, 0) };
                MotionTrackingWorkspace.ApplyPointOverride(track, correction, .00001);
                var edited = MotionTrackingWorkspace.ReadSamples(track);
                var rerun = MotionTrackingWorkspace.TrackFrames(frames, 0, 1, measured[0],
                    new[] { correction }, dimensions, 8, 12, .76, true, default);
                MotionTrackingWorkspace.MergeTrackingResult(track, edited, rerun, frames.Select(frame => frame.Seconds).ToArray(), Array.Empty<double>());
                Check(MotionTrackingWorkspace.ReadSamples(track).Contains(correction) &&
                    MotionTrackingWorkspace.RestorePointOverride(track, original.Time, .00001) &&
                    MotionTrackingWorkspace.ReadSamples(track).Contains(original),
                    "Real-footage manual key survives retracking and restores the original measured observation");
            }
        }
        // Exercise the actual seekable decoder at non-zero source times,
        // not only the synthetic continuation state.
        var presentation = await CompositeFootageDecoder.ReadIndex(ActorVideo.executable("ffprobe"), path, default);
        var times = presentation.Times.Take(Math.Min(8, frames.Count)).ToArray();
        var seedPoint = points.FirstOrDefault();
        var start = new MotionTrackingWorkspace.Sample(times[0], seedPoint / dimensions, 1, true, false);
        var rasterSize = new Vector2I(width, height);
        var direct = MotionTrackingWorkspace.TrackFrames(frames.Take(times.Length).ToArray(), 0, 1, start,
            Array.Empty<MotionTrackingWorkspace.Sample>(), dimensions, 8, 12, .76, true, default);
        var split = await MotionTrackingWorkspace.TrackIndexedPoint(times, 1, 3, start,
            Array.Empty<MotionTrackingWorkspace.Sample>(), dimensions, 8, 12, .76, true, false, false, Array.Empty<double>(),
            (first, count, token) => MotionTrackingWorkspace.ReadIndexedPointWindow(decoder,path,rasterSize,
                presentation.Times,first,count,presentation.Times[^1]+.1,token), default);
        Check(split.Samples.Count == direct.Count && split.Times.SequenceEqual(times) &&
            split.Samples.Zip(direct, (a,b) => a.Lost == b.Lost && a.Point.DistanceTo(b.Point) < .0001f).All(ok => ok),
            "Real footage tracking across separately decoded windows agrees with contiguous tracking");
        using var media = ActorVideo.info(path);
        int originalWidth=media.GetValueOrDefault("width",0).AsInt32(),originalHeight=media.GetValueOrDefault("height",0).AsInt32();
        var raster=MotionTrackingWorkspace.TrackingRaster(originalWidth,originalHeight,2);
        var detail=await FootageTrackingDecode.Read(decoder,path,raster.X,raster.Y,0,.35,default,lowResource:true);
        Check(originalWidth>720&&raster==new Vector2I(originalWidth,originalHeight)&&detail.Count>=2&&
            detail.All(frame=>frame.Image.Width==originalWidth&&frame.Image.Height==originalHeight)&&
            detail.Sum(frame=>(long)frame.Image.Pixels.Length)<=FootageTrackingDecode.MemoryBudget,
            $"Real source-resolution frames decode at {raster.X} × {raster.Y} without a 720-pixel preview limit");
    }
}
