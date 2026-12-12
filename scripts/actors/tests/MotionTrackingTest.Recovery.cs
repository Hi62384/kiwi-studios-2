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
        var malformed = new FootageLumaFrame(Width, Height, new byte[3]);
        Check(!FootagePointTracker.Track(malformed, images[0], Feature, Feature, 12, 18, .7).Found &&
            FootagePointTracker.Detect(malformed, 10).Length == 0 &&
            !FootagePointTracker.Track(images[0], images[0], Feature, Feature, 12, 18, double.NaN).Found,
            "Malformed frame buffers and invalid confidence thresholds cannot produce matches");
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
        foreach (var point in points)
        {
            var seed = new MotionTrackingWorkspace.Sample(frames[0].Seconds, point / dimensions, 1, true, false);
            var forward = MotionTrackingWorkspace.TrackFrames(frames, 0, 1, seed,
                Array.Empty<MotionTrackingWorkspace.Sample>(), dimensions, 8, 12, .76, false, default);
            if (forward.Count < frames.Count || forward[^1].Lost) continue;
            var backward = MotionTrackingWorkspace.TrackFrames(frames, frames.Count - 1, -1, forward[^1],
                Array.Empty<MotionTrackingWorkspace.Sample>(), dimensions, 8, 12, .76, false, default);
            if (backward.Count == frames.Count && !backward[^1].Lost &&
                (backward[^1].Point * dimensions).DistanceTo(point) < 2) consistent++;
        }
        Check(consistent >= 3, $"Real outdoor footage retains at least three cycle-consistent feature tracks ({consistent})");
    }
}
