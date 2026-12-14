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
        int steps, CancellationToken cancellation, bool recoverStereo = false)
    {
        if (estimate.ValidPixels == 0) return estimate;
        var witnesses = SolvePeers(reference, supports, size, lens, near, far, steps, cancellation, recoverStereo);
        return VerifyView(estimate, reference, witnesses, size, lens, cancellation);
    }

    internal sealed record DepthView(FootageDepthSweep.View View, FootageDepthSweep.Result Result, float InverseStep,
        Vector2I? PixelSize = null, FootageCameraCalibration.Intrinsics? Calibration = null, byte[]? ProjectionMask = null)
    {
        internal Transform3D Camera => View.Camera;
        internal Transform3D Inverse { get; } = FootageCameraCalibration.ValidCamera(View.Camera)
            ? View.Camera.AffineInverse() : Transform3D.Identity;
    }

    internal static bool ValidDepthView(DepthView view, Vector2I fallbackSize,
        FootageCameraCalibration.Intrinsics fallbackLens)
    {
        var size = view.PixelSize ?? fallbackSize;
        long count = (long)size.X * size.Y;
        return size.X > 0 && size.Y > 0 && count <= int.MaxValue &&
            view.Result.Depth.LongLength == count && view.Result.Confidence.LongLength == count &&
            view.Result.ValidPixels >= 0 && view.Result.ValidPixels <= count &&
            float.IsFinite(view.InverseStep) && view.InverseStep >= 0 &&
            FootageCameraCalibration.ValidCamera(view.Camera) &&
            FootageCameraCalibration.Valid(view.Calibration ?? fallbackLens);
    }

    // Pixel-center convention is shared by unprojection and nearest depth lookup.
    // Clamp the last pixel against float rounding of a UV just below one.
    internal static int PixelIndex(Vector2 uv, Vector2I size) =>
        Math.Min(size.Y - 1, (int)(uv.Y * size.Y)) * size.X +
        Math.Min(size.X - 1, (int)(uv.X * size.X));

    // Sample inverse camera-Z on continuous surfaces, as reciprocal depth
    // is affine in image space for a projected plane. Never average across
    // a depth discontinuity or manufacture a sample in an unknown pixel.
    internal static bool TrySampleDepth(FootageDepthSweep.Result result, Vector2I size, Vector2 uv,
        out float depth, out byte confidence)
    {
        depth = 0;
        confidence = 0;
        long count = (long)size.X * size.Y;
        if (size.X <= 0 || size.Y <= 0 || count > int.MaxValue ||
            result.Depth.LongLength != count || result.Confidence.LongLength != count ||
            !uv.IsFinite() || uv.X < 0 || uv.X >= 1 || uv.Y < 0 || uv.Y >= 1) return false;
        int nearest = PixelIndex(uv, size);
        float measured = result.Depth[nearest];
        byte quality = result.Confidence[nearest];
        if (!float.IsFinite(measured) || measured <= 0 || quality == 0) return false;
        depth = measured;
        confidence = quality;
        float px = uv.X * size.X - .5f, py = uv.Y * size.Y - .5f;
        int x = (int)Math.Floor(px), y = (int)Math.Floor(py);
        if (x < 0 || y < 0 || x >= size.X - 1 || y >= size.Y - 1) return true;
        int i = y * size.X + x;
        int j = i + size.X;
        float a = result.Depth[i], b = result.Depth[i + 1], d = result.Depth[j], e = result.Depth[j + 1];
        if (!float.IsFinite(a) || !float.IsFinite(b) || !float.IsFinite(d) || !float.IsFinite(e)) return true;
        float min = Math.Min(Math.Min(a, b), Math.Min(d, e)), max = Math.Max(Math.Max(a, b), Math.Max(d, e));
        if (min <= 0 || max - min > min * .08f) return true;
        byte q = Math.Min(Math.Min(result.Confidence[i], result.Confidence[i + 1]),
            Math.Min(result.Confidence[j], result.Confidence[j + 1]));
        if (q == 0) return true;
        float u = px - x, v = py - y;
        double inverse = (1 - v) * ((1 - u) / (double)a + u / (double)b) +
            v * ((1 - u) / (double)d + u / (double)e);
        if (inverse > 0 && double.IsFinite(inverse))
        {
            depth = (float)(1 / inverse);
            confidence = q;
        }
        return true;
    }

    internal static DepthView[] SolvePeers(FootageDepthSweep.View reference, FootageDepthSweep.View[] supports,
        Vector2I size, FootageCameraCalibration.Intrinsics lens, float near, float far, int steps,
        CancellationToken cancellation, bool recoverStereo = false)
    {
        if (!FootageCameraCalibration.Valid(lens) || !FootageDepthSweep.ValidView(reference, size))
            return Array.Empty<DepthView>();
        supports = FootageDepthSweep.SupportingViews(reference, supports, size, near, far);
        if (supports.Length < 2) return Array.Empty<DepthView>();
        // Solve each distinct supporting camera (at most four). A later
        // viewpoint may see surfaces occluded in the first two. Each solve
        // is sequential; the temporary cost volume is not retained.
        var witnesses = new List<DepthView>(supports.Length);
        for (int index = 0; index < supports.Length; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var peer = supports[index];
            var range = PeerRange(reference.Camera, peer.Camera.AffineInverse(), lens, near, far);
            var inputs = supports.Where((_, slot) => slot != index).Prepend(reference).ToArray();
            if (FootageDepthSweep.Estimate(peer, inputs, size, lens, range.X, range.Y, steps, cancellation, recoverStereo) is { ValidPixels: > 0 } solved)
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
        cancellation.ThrowIfCancellationRequested();
        if (!ValidDepthView(referenceView, size, lens))
            return new FootageDepthSweep.Result(Array.Empty<float>(), Array.Empty<byte>(), 0);
        var estimate = referenceView.Result;
        var reference = referenceView.View;
        // Repeated samples from a single camera center are not independent
        // witnesses. Ignore malformed peers instead of indexing their arrays.
        var peers = new List<DepthView>(Math.Min(witnesses.Count, FootageDepthFusion.MaxViews));
        foreach (var witness in witnesses.Where(view => ValidDepthView(view, size, lens) && view.Result.ValidPixels > 0)
            .OrderByDescending(view => view.Result.ValidPixels / (double)view.Result.Depth.Length))
        {
            if (witness.Camera.Origin.DistanceSquaredTo(reference.Camera.Origin) <= 1e-12f ||
                peers.Any(other => other.Camera.Origin.DistanceSquaredTo(witness.Camera.Origin) <= 1e-12f))
                continue;
            peers.Add(witness);
            if (peers.Count == FootageDepthFusion.MaxViews) break;
        }
        var referenceSize = referenceView.PixelSize ?? size;
        var referenceLens = referenceView.Calibration ?? lens;
        // Large registrations may contain several rooms or distant camera
        // clusters. Rank witnesses by actual overlap, not input row order.
        if (peers.Count > 8)
        {
            var probes = new List<Vector3>(64);
            for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                int px = (2 * x + 1) * referenceSize.X / 16;
                int py = (2 * y + 1) * referenceSize.Y / 16;
                int slot = py * referenceSize.X + px;
                float measured = estimate.Depth[slot];
                if (!float.IsFinite(measured) || measured <= 0 || estimate.Confidence[slot] == 0) continue;
                var ray = FootageCameraCalibration.WorldRay(referenceLens, reference.Camera,
                    new Vector2((px + .5f) / referenceSize.X, (py + .5f) / referenceSize.Y));
                float axial = ray.Dot(-reference.Camera.Basis.Z);
                if (ray.IsFinite() && axial > .00001f)
                    probes.Add(reference.Camera.Origin + ray * (measured / axial));
            }
            int Overlap(DepthView peer)
            {
                cancellation.ThrowIfCancellationRequested();
                int visible = 0;
                var peerSize = peer.PixelSize ?? size;
                var peerLens = peer.Calibration ?? lens;
                foreach (var world in probes)
                {
                    var uv = FootageCameraCalibration.ProjectCameraSpace(peerLens, peer.Inverse * world);
                    if (!uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) continue;
                    int slot = PixelIndex(uv, peerSize);
                    if (peer.Result.Confidence[slot] != 0 && float.IsFinite(peer.Result.Depth[slot]) &&
                        peer.Result.Depth[slot] > 0) visible++;
                }
                return visible;
            }
            peers = peers.OrderByDescending(Overlap)
                .ThenBy(peer => peer.Camera.Origin.DistanceSquaredTo(reference.Camera.Origin)).Take(8).ToList();
        }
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
                foreach (var witness in peers)
                {
                    var cameraPoint = witness.Inverse * world;
                    float expected = -cameraPoint.Z;
                    if (!float.IsFinite(expected) || expected <= 0) continue;
                    var uv = FootageCameraCalibration.ProjectCameraSpace(witness.Calibration ?? lens, cameraPoint);
                    if (!uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) continue;
                    var peerSize = witness.PixelSize ?? size;
                    if (!TrySampleDepth(witness.Result, peerSize, uv, out float peerDepth, out byte peerConfidence)) continue;
                    float allowance = Math.Max(.002f, Math.Max(expected * .035f, expected * expected * witness.InverseStep * 1.1f));
                    if (Math.Abs(peerDepth - expected) <= allowance)
                    {
                        agreeing++;
                        confidenceOfBestWitness = Math.Max(confidenceOfBestWitness, peerConfidence);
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
