using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static class FootageDepthConsistency
{
    private static readonly Vector2[] RaySamples =
        { Vector2.Zero, Vector2.One, Vector2.Right, Vector2.Down, Vector2.One * .5f };

    internal static FootageDepthSweep.Result Verify(FootageDepthSweep.Result estimate, FootageDepthSweep.View reference,
        FootageDepthSweep.View[] supports, Vector2I size, FootageCameraCalibration.Intrinsics lens, float near, float far,
        int steps, CancellationToken cancellation)
    {
        if (estimate.ValidPixels == 0) return estimate;
        var witnesses = SolvePeers(reference, supports, size, lens, near, far, steps, cancellation);
        return VerifyView(estimate, reference, witnesses, size, lens, cancellation);
    }

    internal sealed record DepthView(FootageDepthSweep.View View, FootageDepthSweep.Result Result, float InverseStep,
        Vector2I? PixelSize = null, FootageCameraCalibration.Intrinsics? Calibration = null, byte[]? ProjectionMask = null)
    {
        internal Transform3D Camera => View.Camera;
        internal Transform3D Inverse { get; } = View.Camera.AffineInverse();
    }

    internal static DepthView[] SolvePeers(FootageDepthSweep.View reference, FootageDepthSweep.View[] supports,
        Vector2I size, FootageCameraCalibration.Intrinsics lens, float near, float far, int steps,
        CancellationToken cancellation)
    {
        var witnesses = new List<DepthView>(2);
        for (int index = 0; index < Math.Min(2, supports.Length); index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var peer = supports[index];
            var range = PeerRange(reference.Camera, peer.Camera.AffineInverse(), lens, near, far);
            var inputs = supports.Where((_, slot) => slot != index).Prepend(reference).ToArray();
            if (FootageDepthSweep.Estimate(peer, inputs, size, lens, range.X, range.Y, steps, cancellation) is { ValidPixels: > 0 } solved)
                witnesses.Add(new DepthView(peer, solved, (1 / range.X - 1 / range.Y) / Math.Max(1, steps - 1),
                    ProjectionMask: peer.AnalysisMask));
        }
        return witnesses.ToArray();
    }

    internal static FootageDepthSweep.Result VerifyView(FootageDepthSweep.Result estimate,
        FootageDepthSweep.View reference, IReadOnlyList<DepthView> witnesses, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, CancellationToken cancellation) =>
        VerifyView(new DepthView(reference, estimate, 0), witnesses, size, lens, cancellation);

    internal static FootageDepthSweep.Result VerifyView(DepthView referenceView, IReadOnlyList<DepthView> witnesses, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, CancellationToken cancellation)
    {
        var estimate = referenceView.Result;
        var reference = referenceView.View;
        var referenceSize = referenceView.PixelSize ?? size;
        var referenceLens = referenceView.Calibration ?? lens;
        var depth = new float[estimate.Depth.Length];
        var confidence = new byte[estimate.Depth.Length];
        int valid = 0;
        var dimensions = (Vector2)referenceSize;
        var referenceForward = -reference.Camera.Basis.Z;
        for (int y = 0; y < referenceSize.Y; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < referenceSize.X; x++)
            {
                int pixel = y * referenceSize.X + x;
                float measured = estimate.Depth[pixel];
                if (!float.IsFinite(measured) || measured <= 0 || estimate.Confidence[pixel] == 0) continue;
                var ray = FootageCameraCalibration.WorldRay(referenceLens, reference.Camera, (new Vector2(x, y) + Vector2.One * .5f) / dimensions);
                float angle = ray.Dot(referenceForward);
                if (!ray.IsFinite() || angle <= .00001f) continue;
                var world = reference.Camera.Origin + ray * (measured / angle);
                int agreeing = 0, conflicts = 0;
                byte confidenceOfBestWitness = 0;
                foreach (var witness in witnesses)
                {
                    float expected = -(witness.Inverse * world).Z;
                    if (!float.IsFinite(expected) || expected <= 0) continue;
                    var uv = FootageCameraCalibration.Project(witness.Calibration ?? lens, witness.Camera, world);
                    if (!uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) continue;
                    var peerSize = witness.PixelSize ?? size;
                    int slot = (int)(uv.Y * peerSize.Y) * peerSize.X + (int)(uv.X * peerSize.X);
                    float peerDepth = witness.Result.Depth[slot];
                    if (!float.IsFinite(peerDepth) || peerDepth <= 0 || witness.Result.Confidence[slot] == 0) continue;
                    float allowance = Math.Max(.002f, Math.Max(expected * .035f, expected * expected * witness.InverseStep * 1.1f));
                    if (Math.Abs(peerDepth - expected) <= allowance)
                    {
                        agreeing++;
                        confidenceOfBestWitness = Math.Max(confidenceOfBestWitness, witness.Result.Confidence[slot]);
                    }
                    // A closer surface in the other view may occlude this point.
                    else if (peerDepth > expected + allowance) conflicts++;
                }
                // A single noisy view should not veto several agreeing views.
                // Keep ties conservative: they still lack a clear majority.
                if (agreeing == 0 || conflicts >= agreeing) continue;
                depth[pixel] = measured;
                // Preserve the confidence of unanimous support, while making
                // a retained point with conflicting observations less certain.
                int supportConfidence = Math.Min(estimate.Confidence[pixel], confidenceOfBestWitness);
                confidence[pixel] = (byte)Math.Max(1,
                    supportConfidence * agreeing / (agreeing + conflicts));
                valid++;
            }
        }
        return new FootageDepthSweep.Result(depth, confidence, valid);
    }

    private static Vector2 PeerRange(Transform3D camera, Transform3D peerInverse, FootageCameraCalibration.Intrinsics lens,
        float near, float far)
    {
        float first = float.PositiveInfinity, last = 0;
        foreach (Vector2 pixel in RaySamples)
        {
            Vector3 ray = FootageCameraCalibration.WorldRay(lens, camera, pixel);
            float component = ray.Dot(-camera.Basis.Z);
            if (!ray.IsFinite() || component <= .00001f) continue;
            Vector3 direction = ray / component;
            float a = -(peerInverse * (camera.Origin + direction * near)).Z;
            float b = -(peerInverse * (camera.Origin + direction * far)).Z;
            if (!float.IsFinite(a) || !float.IsFinite(b) || Math.Max(a, b) <= 0) continue;
            first = Math.Min(first, Math.Max(near * .25f, Math.Min(a, b)));
            last = Math.Max(last, Math.Max(a, b));
        }
        return first < last ? new Vector2(first * .95f, last * 1.05f) : new Vector2(near, far);
    }
}
