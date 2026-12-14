using Godot;
using System;
using System.Linq;
using System.Threading;

internal static class FootageLearnedReconstruction
{
    internal readonly record struct Observation(int Slot, float Depth, Vector2 Pixel);
    internal sealed record CalibratedView(FootageDepthConsistency.DepthView View, FootageMonocularDepthCalibration.Fit Fit);

    internal static CalibratedView? Calibrate(float[] inverse, byte[] rgba, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, Transform3D camera, Observation[] observations,
        byte[]? mask, CancellationToken cancellation)
    {
        long count = (long)size.X * size.Y;
        if (size.X <= 0 || size.Y <= 0 || count > FootageDepthFusion.MaxInputPixels ||
            inverse.LongLength != count || rgba.LongLength != count * 4 ||
            (mask != null && mask.LongLength != count) || !FootageCameraCalibration.Valid(lens) ||
            !FootageCameraCalibration.ValidCamera(camera)) return null;
        var anchors = CalibrationAnchors(inverse, size, observations, mask);
        var fit = FootageMonocularDepthCalibration.Estimate(anchors, cancellation);
        if (!fit.HasValue) return null;
        var depth = new float[inverse.Length];
        var confidence = new byte[inverse.Length];
        int valid = 0;
        // This is a conservative heuristic weight, not an inferred model probability.
        byte weight = (byte)Math.Clamp((int)Math.Round(128 * (1 - fit.Value.RelativeRms)), 32, 128);
        for (int i = 0; i < depth.Length; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            if (mask != null && mask[i] <= 127) continue;
            float z = fit.Value.DepthAt(inverse[i]);
            if (!float.IsFinite(z) || z <= 0) continue;
            depth[i] = z;
            confidence[i] = weight;
            valid++;
        }
        if (valid == 0) return null;
        return new CalibratedView(new FootageDepthConsistency.DepthView(
            new FootageDepthSweep.View(camera, Array.Empty<byte>(), rgba, mask),
            new FootageDepthSweep.Result(depth, confidence, valid), 0, size, lens, mask), fit.Value);
    }

    internal static FootageMonocularDepthCalibration.Anchor[] CalibrationAnchors(float[] inverse, Vector2I size,
        Observation[] observations, byte[]? mask = null)
    {
        if (size.X <= 0 || size.Y <= 0 || (long)size.X * size.Y != inverse.LongLength ||
            (mask != null && mask.Length != inverse.Length)) return [];
        var used = new System.Collections.Generic.HashSet<int>();
        var anchors = new System.Collections.Generic.List<FootageMonocularDepthCalibration.Anchor>(128);
        foreach (var observation in observations)
        {
            if (observation.Slot < 0 || observation.Slot >= inverse.Length ||
                !float.IsFinite(observation.Depth) || observation.Depth <= .0001f ||
                !observation.Pixel.IsFinite() || observation.Pixel.X < 0 || observation.Pixel.X >= 1 ||
                observation.Pixel.Y < 0 || observation.Pixel.Y >= 1 ||
                FootageDepthConsistency.PixelIndex(observation.Pixel, size) != observation.Slot ||
                (mask != null && mask[observation.Slot] <= 127) ||
                !FootageMonocularDepth.TrySamplePrediction(inverse, size, observation.Pixel, out float value) ||
                !used.Add(observation.Slot)) continue;
            anchors.Add(new FootageMonocularDepthCalibration.Anchor(value, observation.Depth, observation.Pixel));
            if (anchors.Count == 128) break;
        }
        return anchors.ToArray();
    }

    internal static FootageDepthFusion.Cloud? Fuse(CalibratedView[] views, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float spacing, bool surface, CancellationToken cancellation)
        => FuseWithEvidence(views, size, lens, spacing, surface, cancellation).Cloud;

    internal static (FootageDepthFusion.Cloud? Cloud, Transform3D[] Verified) FuseWithEvidence(CalibratedView[] views, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float spacing, bool surface, CancellationToken cancellation)
    {
        if (views.Length < 2 || views.Length > FootageDepthFusion.MaxViews) return (null, []);
        var usable = views.Where(view => views.Any(other =>
            other.View.Camera.Origin.DistanceTo(view.View.Camera.Origin) >
            .002f * view.Fit.DepthAt((view.Fit.Minimum + view.Fit.Maximum) * .5f))).ToArray();
        if (usable.Length < 2) return (null, []);
        var verified = FootageDepthFusion.VerifyViews(usable.Select(v => v.View).ToArray(), size, lens, cancellation);
        var cloud = FootageDepthFusion.Fuse(verified, size, lens, spacing, cancellation);
        if (cloud == null) return (null, []);
        if (surface) cloud = FootageSurfaceFusion.Build(cloud, verified, size, lens, spacing, cancellation);
        return (cloud, verified.Where(view => view.Result.ValidPixels > 0).Select(view => view.Camera).ToArray());
    }
}
