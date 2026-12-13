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
        var anchors = observations.Where(a => a.Slot >= 0 && a.Slot < inverse.Length &&
                (mask == null || mask[a.Slot] > 127))
            .Select(a => new FootageMonocularDepthCalibration.Anchor(inverse[a.Slot], a.Depth, a.Pixel)).ToArray();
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

    internal static FootageDepthFusion.Cloud? Fuse(CalibratedView[] views, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float spacing, bool surface, CancellationToken cancellation)
    {
        if (views.Length < 2 || views.Length > FootageDepthFusion.MaxViews) return null;
        // Pure rotation and negligible translation do not provide independent depth evidence.
        var usable = views.Where(view => views.Any(other =>
            other.View.Camera.Origin.DistanceTo(view.View.Camera.Origin) >
            .002f * view.Fit.DepthAt((view.Fit.Minimum + view.Fit.Maximum) * .5f))).ToArray();
        if (usable.Length < 2) return null;
        var verified = FootageDepthFusion.VerifyViews(usable.Select(v => v.View).ToArray(), size, lens, cancellation);
        var cloud = FootageDepthFusion.Fuse(verified, size, lens, spacing, cancellation);
        if (cloud == null || !surface) return cloud;
        return FootageSurfaceFusion.Build(cloud, verified, size, lens, spacing, cancellation);
    }
}
