using Godot;
using System;
using System.Threading;

internal static class FootageStereoRectification
{
    // Rectification is temporary; output remains in the original left
    // raster and camera-Z convention, including its lens distortion.
    internal static StereoDepth.Result? Estimate(FootageDepthSweep.View left, FootageDepthSweep.View right,
        Vector2I size, FootageCameraCalibration.Intrinsics leftLens, FootageCameraCalibration.Intrinsics rightLens,
        int maximumDisparity, float uniqueness, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        long count = (long)size.X * size.Y;
        if (size.X < 24 || size.Y < 24 || count > 1_200_000 ||
            !FootageDepthSweep.ValidView(left, size) || !FootageDepthSweep.ValidView(right, size) ||
            !FootageCameraCalibration.Valid(leftLens) || !FootageCameraCalibration.Valid(rightLens)) return null;

        Vector3 baseline = right.Camera.Origin - left.Camera.Origin;
        float distance = baseline.Length();
        if (!float.IsFinite(distance) || distance < .00001f) return null;
        Vector3 xAxis = baseline / distance;
        Vector3 back = (left.Camera.Basis.Z + right.Camera.Basis.Z).Normalized();
        Vector3 projected = back - xAxis * back.Dot(xAxis);
        if (projected.LengthSquared() < .12f) return null;
        Vector3 zAxis = projected.Normalized();
        if (zAxis.Dot(left.Camera.Basis.Z) < .55f || zAxis.Dot(right.Camera.Basis.Z) < .55f) return null;
        Vector3 yAxis = zAxis.Cross(xAxis).Normalized();
        var basis = new Basis(xAxis, yAxis, xAxis.Cross(yAxis));
        var rectified = new Transform3D(basis, left.Camera.Origin);
        if (!FootageCameraCalibration.ValidCamera(rectified)) return null;

        double fx = Math.Min(leftLens.Fx, rightLens.Fx), fy = Math.Min(leftLens.Fy, rightLens.Fy);
        var lens = new FootageCameraCalibration.Intrinsics(2 * Math.Atan(.5 / fy) * 180 / Math.PI,
            fy / fx, Vector2.One * .5f);
        if (!FootageCameraCalibration.Valid(lens)) return null;
        var a = Warp(left, leftLens);
        var b = Warp(right, rightLens);
        if (a.Valid < count / 10 || b.Valid < count / 10) return null;
        var depth = StereoDepth.Estimate(a.Pixels, b.Pixels, size, StereoDepth.HorizontalFocal(lens, size), distance,
            maximumDisparity, uniqueness, cancellation, a.Mask, b.Mask);
        if (depth == null || depth.ValidPixels == 0) return null;

        var measured = new FootageDepthSweep.Result(depth.Depth, depth.Confidence, depth.ValidPixels);
        var result = new float[(int)count];
        var confidence = new byte[(int)count];
        int valid = 0;
        var toRect = basis.Transposed();
        for (int y = 0; y < size.Y; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < size.X; x++)
            {
                int slot = y * size.X + x;
                if (left.AnalysisMask != null && left.AnalysisMask[slot] < 128) continue;
                var uv = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
                Vector3 ray = FootageCameraCalibration.WorldRay(leftLens, left.Camera, uv);
                Vector3 rectRay = toRect * ray;
                float component = -rectRay.Z, sourceComponent = ray.Dot(-left.Camera.Basis.Z);
                if (!ray.IsFinite() || component <= .00001f || sourceComponent <= .00001f) continue;
                var mapped = FootageCameraCalibration.ProjectCameraSpace(lens, rectRay);
                if (!FootageDepthConsistency.TrySampleDepth(measured, size, mapped, out float z, out byte quality)) continue;
                float sourceZ = z * sourceComponent / component;
                if (!float.IsFinite(sourceZ) || sourceZ <= 0) continue;
                result[slot] = sourceZ;
                confidence[slot] = quality;
                valid++;
            }
        }
        return valid > 0 ? new StereoDepth.Result(result, valid, confidence) : null;

        (byte[] Pixels, byte[] Mask, int Valid) Warp(FootageDepthSweep.View source,
            FootageCameraCalibration.Intrinsics calibration)
        {
            var pixels = new byte[(int)count];
            var mask = new byte[(int)count];
            int kept = 0;
            var inverse = source.Camera.Basis.Transposed();
            for (int y = 0; y < size.Y; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 0; x < size.X; x++)
                {
                    var uv = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
                    var ray = FootageCameraCalibration.WorldRay(lens, rectified, uv);
                    var projectedUv = FootageCameraCalibration.ProjectCameraSpace(calibration, inverse * ray);
                    if (!projectedUv.IsFinite()) continue;
                    float px = projectedUv.X * size.X - .5f, py = projectedUv.Y * size.Y - .5f;
                    if (px < 0 || py < 0 || px >= size.X - 1 || py >= size.Y - 1) continue;
                    int ix = (int)px, iy = (int)py, i = iy * size.X + ix, j = i + size.X;
                    var sourceMask = source.AnalysisMask;
                    if (sourceMask != null && (sourceMask[i] < 128 || sourceMask[i + 1] < 128 ||
                        sourceMask[j] < 128 || sourceMask[j + 1] < 128)) continue;
                    float upper = Mathf.Lerp(source.Pixels[i], source.Pixels[i + 1], px - ix);
                    float lower = Mathf.Lerp(source.Pixels[j], source.Pixels[j + 1], px - ix);
                    int output = y * size.X + x;
                    pixels[output] = (byte)Math.Clamp(Mathf.RoundToInt(Mathf.Lerp(upper, lower, py - iy)), 0, 255);
                    mask[output] = 255;
                    kept++;
                }
            }
            return (pixels, mask, kept);
        }
    }
}
