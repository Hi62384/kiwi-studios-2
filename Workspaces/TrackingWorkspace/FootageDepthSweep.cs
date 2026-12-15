using Godot;
using System;
using System.Threading;

internal static class FootageDepthSweep
{
    internal sealed record View(Transform3D Camera, byte[] Pixels, byte[]? Rgba = null, byte[]? AnalysisMask = null)
    {
        internal double PresentationTime { get; init; } = double.NaN;
    }
    internal sealed record Result(float[] Depth, byte[] Confidence, int ValidPixels);
    private const int Radius = 2, Width = 2 * Radius + 1, Area = Width * Width;

    internal static bool ValidView(View view, Vector2I size)
    {
        long count = (long)size.X * size.Y;
        return count > 0 && count <= int.MaxValue &&
            view.Pixels.LongLength == count &&
            (view.AnalysisMask == null || view.AnalysisMask.LongLength == count) &&
            FootageCameraCalibration.ValidCamera(view.Camera);
    }

    // Count distinct translated viewpoints, not frames of a stationary camera.
    internal static View[] SupportingViews(View reference, View[] matches, Vector2I size, float near, float far)
    {
        if (!float.IsFinite(near) || !float.IsFinite(far) || near <= 0 || far <= near)
            return Array.Empty<View>();
        float minimum = Math.Max(1e-7f, MathF.Sqrt(near) * MathF.Sqrt(far) * .001f);
        float separation = minimum * minimum;
        var distinct = new System.Collections.Generic.List<View>(4);
        foreach (var match in matches)
        {
            if (!ValidView(match, size) ||
                match.Camera.Origin.DistanceSquaredTo(reference.Camera.Origin) <= separation ||
                distinct.Exists(other => other.Camera.Origin.DistanceSquaredTo(match.Camera.Origin) <= separation))
                continue;
            distinct.Add(match);
            if (distinct.Count == 4) break;
        }
        return distinct.ToArray();
    }

    internal static Result? Estimate(View reference, View[] matches, Vector2I size, FootageCameraCalibration.Intrinsics lens,
        float near, float far, int steps, CancellationToken cancellation, bool recoverStereo = false)
    {
        int width = size.X, height = size.Y, count = width * height;
        if (width < 24 || height < 24 || width > 384 || height > 384 || matches.Length is < 2 or > 4 ||
            !FootageCameraCalibration.Valid(lens) || !ValidView(reference, size) ||
            !float.IsFinite(near) || !float.IsFinite(far) || near <= 0 || far <= near) return null;
        matches = SupportingViews(reference, matches, size, near, far);
        if (matches.Length < 2) return null;
        steps = Math.Clamp(steps, 16, 96);
        float nearInverse = 1 / near, farInverse = 1 / far;
        if (!float.IsFinite(nearInverse) || nearInverse <= farInverse) return null;
        var focal = new Vector2((float)lens.Fx, (float)lens.Fy);
        var rays = new Vector3[count];
        for (int y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                var pixel = new Vector2((x + .5f) / width, (y + .5f) / height);
                var undistorted = (FootageCameraCalibration.Undistort(lens, pixel) - lens.Principal) / focal;
                rays[y * width + x] = new Vector3(undistorted.X, -undistorted.Y, -1);
            }
        }
        var candidates = new ViewMatcher[matches.Length];
        for (int i = 0; i < matches.Length; i++)
            candidates[i] = new ViewMatcher(matches[i].Camera.AffineInverse() * reference.Camera, matches[i].Pixels, size,
                matches[i].AnalysisMask);
        var costs = new byte[count * steps];
        Array.Fill(costs, byte.MaxValue);
        var textured = Textured(reference.Pixels, size, reference.AnalysisMask);
        for (int level = 0; level < steps; level++)
        {
            cancellation.ThrowIfCancellationRequested();
            float depth = 1 / Mathf.Lerp(nearInverse, farInverse, (float)level / (steps - 1));
            foreach (var candidate in candidates)
                candidate.Match(reference.Pixels, rays, focal, lens, depth, cancellation);
            int offset = level * count;
            for (int y = Radius; y < height - Radius; y++)
                for (int x = Radius; x < width - Radius; x++)
                {
                    int index = y * width + x;
                    if (!textured[index]) continue;
                    int best = int.MaxValue, next = int.MaxValue;
                    foreach (var candidate in candidates)
                    {
                        int score = candidate.Score(x, y);
                        if (score < best) { next = best; best = score; }
                        else if (score < next) next = score;
                    }
                    if (next >= 64 * Area) continue;
                    costs[offset + index] = (byte)Mathf.Round((best + next) * 2f / Area);
                }
        }
        var values = new float[count];
        var confidence = new byte[count];
        int valid = 0;
        for (int pixel = 0; pixel < count; pixel++)
        {
            if (pixel % width == 0) cancellation.ThrowIfCancellationRequested();
            if (!textured[pixel]) continue;
            int best = -1, score = 255;
            for (int level = 0; level < steps; level++)
            {
                int candidate = costs[level * count + pixel];
                if (candidate < score) { best = level; score = candidate; }
            }
            if (best <= 0 || best >= steps - 1 || score >= 84) continue;
            int competitor = 255;
            for (int level = 0; level < steps; level++)
                if (Math.Abs(level - best) > 2) competitor = Math.Min(competitor, costs[level * count + pixel]);
            int margin = competitor - score;
            if (margin < 8 || (competitor != 255 && score > competitor * .86f)) continue;
            float left = costs[(best - 1) * count + pixel], right = costs[(best + 1) * count + pixel];
            float curvature = left + right - 2 * score;
            float fractional = curvature > 0 && left < 255 && right < 255 ? .5f * (left - right) / curvature : 0;
            values[pixel] = 1 / Mathf.Lerp(nearInverse, farInverse, (best + fractional) / (steps - 1));
            confidence[pixel] = (byte)Math.Clamp(margin * 5, 1, 255);
            valid++;
        }
        var measured = new Result(values, confidence, valid);
        return recoverStereo ? SupplementStereo(reference, matches, size, lens, near, far, steps, measured, cancellation) : measured;
    }

    // The plane sweep remains the primary measurement. Rectification can
    // recover additional correspondences at grazing angles and near surface
    // boundaries, but only after two independent stereo pairs agree on depth.
    // Do not overwrite an existing sweep measurement or extrapolate holes.
    internal static Result SupplementStereo(View reference, View[] supports, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float near, float far, int steps, Result measured,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        int count = size.X * size.Y;
        if (size.X < 24 || size.Y < 24 || size.X > 384 || size.Y > 384 ||
            measured.Depth.Length != count || measured.Confidence.Length != count ||
            !FootageCameraCalibration.Valid(lens) || !ValidView(reference, size) ||
            !float.IsFinite(near) || !float.IsFinite(far) || near <= 0 || far <= near ||
            measured.ValidPixels > count * .85f) return measured;
        supports = SupportingViews(reference, supports, size, near, far);
        var candidates = new System.Collections.Generic.List<Result>(4);
        float middle = MathF.Sqrt(near) * MathF.Sqrt(far);
        foreach (var peer in supports)
        {
            cancellation.ThrowIfCancellationRequested();
            Vector3 delta = peer.Camera.Origin - reference.Camera.Origin;
            float length = delta.Length(), lateral = delta.Cross(reference.Camera.Basis.Z).Length();
            if (!float.IsFinite(length) || length <= 0 || lateral < .55f * length ||
                lateral < middle * .002f || length > middle * .9f ||
                peer.Camera.Basis.Z.Dot(reference.Camera.Basis.Z) < .75f) continue;
            // Keep pair matching bounded. The maximum rectified displacement
            // may be larger than the requested depth range for very near points.
            int disparity = Math.Clamp((int)Math.Ceiling(lens.Fx * size.X * length / near * 1.25), 8, 128);
            var stereo = FootageStereoRectification.Estimate(reference, peer, size, lens, lens, disparity,
                .45f, cancellation);
            if (stereo is not { ValidPixels: > 0 }) continue;
            // Reject the almost-infinite range of tiny disparity and all
            // measurements outside the explicitly selected scene depth interval.
            float focalBaseline = (float)(lens.Fx * size.X * lateral);
            for (int i = 0; i < count; i++)
            {
                float z = stereo.Depth[i];
                if (!float.IsFinite(z) || z < near || z > far || focalBaseline / z < 1.5f || stereo.Confidence[i] < 12)
                {
                    stereo.Depth[i] = 0;
                    stereo.Confidence[i] = 0;
                }
            }
            candidates.Add(new Result(stereo.Depth, stereo.Confidence, stereo.ValidPixels));
        }
        if (candidates.Count < 2) return measured;
        return RecoverAgreement(measured, candidates.ToArray(), Textured(reference.Pixels, size, reference.AnalysisMask),
            near, far, steps, cancellation);
    }

    internal static Result RecoverAgreement(Result measured, Result[] stereo, bool[] textured,
        float near, float far, int steps, CancellationToken cancellation)
    {
        int count = measured.Depth.Length;
        if (textured.Length != count || measured.Confidence.Length != count || stereo.Length < 2 ||
            stereo.Length > 4 || !float.IsFinite(near) || !float.IsFinite(far) || near <= 0 || far <= near)
            return measured;
        if (System.Array.Exists(stereo, view => view.Depth.Length != count || view.Confidence.Length != count)) return measured;
        var depth = (float[])measured.Depth.Clone();
        var quality = (byte[])measured.Confidence.Clone();
        float inverseStep = (1 / near - 1 / far) / Math.Max(1, steps - 1);
        int valid = 0;
        Span<float> values = stackalloc float[4];
        Span<byte> scores = stackalloc byte[4];
        for (int i = 0; i < count; i++)
        {
            if ((i & 2047) == 0) cancellation.ThrowIfCancellationRequested();
            if (float.IsFinite(depth[i]) && depth[i] > 0 && quality[i] > 0) { valid++; continue; }
            depth[i] = 0; quality[i] = 0;
            if (!textured[i]) continue;
            int n = 0;
            foreach (var view in stereo)
            {
                float z = view.Depth[i];
                byte q = view.Confidence[i];
                if (!float.IsFinite(z) || z < near || z > far || q < 12) continue;
                values[n] = z; scores[n++] = q;
            }
            if (n < 2) continue;
            int bestSupport = 0;
            double bestError = double.PositiveInfinity, bestInverse = 0, bestWeight = 0;
            byte bestQuality = 0;
            for (int a = 0; a < n; a++)
            {
                int support = 0; double error = 0, weight = 0, sum = 0;
                byte weakest = byte.MaxValue;
                float tolerance = Math.Max(values[a] * .04f, values[a] * values[a] * inverseStep * .55f);
                tolerance = Math.Min(tolerance, values[a] * .065f);
                for (int b = 0; b < n; b++)
                {
                    float difference = Math.Abs(values[a] - values[b]);
                    if (difference > tolerance) continue;
                    support++; error += difference / tolerance;
                    weight += scores[b]; sum += scores[b] / (double)values[b];
                    weakest = Math.Min(weakest, scores[b]);
                }
                if (support < bestSupport || support == bestSupport && error >= bestError) continue;
                bestSupport = support; bestError = error; bestWeight = weight; bestInverse = sum;
                bestQuality = weakest;
            }
            // A tie between two incompatible surfaces is unknown, not an
            // averaged surface. Require a majority of valid independent pairs.
            if (bestSupport < 2 || bestSupport * 2 <= n || bestInverse <= 0) continue;
            float zf = (float)(bestWeight / bestInverse);
            if (!float.IsFinite(zf) || zf <= 0) continue;
            depth[i] = zf;
            quality[i] = (byte)Math.Clamp((int)bestQuality, 1, 128);
            valid++;
        }
        return new Result(depth, quality, valid);
    }

    private static bool[] Textured(byte[] pixels, Vector2I size, byte[]? mask)
    {
        var result = new bool[pixels.Length];
        int width = size.X;
        for (int y = Radius; y < size.Y - Radius; y++)
            for (int x = Radius; x < width - Radius; x++)
            {
                int minimum = 255, maximum = 0;
                bool visible = true;
                for (int dy = -Radius; dy <= Radius; dy++)
                    for (int dx = -Radius; dx <= Radius; dx++)
                    {
                        int sample = (y + dy) * width + x + dx;
                        if (mask?[sample] == 0) visible = false;
                        int value = pixels[sample];
                        minimum = Math.Min(minimum, value);
                        maximum = Math.Max(maximum, value);
                    }
                result[y * width + x] = visible && maximum - minimum >= 14;
            }
        return result;
    }

    private sealed class ViewMatcher(Transform3D fromReference, byte[] pixels, Vector2I size, byte[]? mask)
    {
        private const int InvalidCost = 2048;
        private readonly int[] _integral = new int[(size.X + 1) * (size.Y + 1)];
        // Local additive exposure correction without a second cost volume.
        private readonly int[] _signed = new int[(size.X + 1) * (size.Y + 1)];
        private readonly long[] _squared = new long[(size.X + 1) * (size.Y + 1)];

        internal void Match(byte[] source, Vector3[] rays, Vector2 focal, FootageCameraCalibration.Intrinsics lens,
            float depth, CancellationToken cancellation)
        {
            int width = size.X, height = size.Y, pitch = width + 1;
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                int sum = 0, signed = 0, row = y * width;
                long squared = 0;
                for (int x = 0; x < width; x++)
                {
                    Vector3 position = fromReference * (rays[row + x] * depth);
                    int cost = InvalidCost, residual = 0;
                    if (position.IsFinite() && position.Z < -.00001f)
                    {
                        var normalized = new Vector2(-position.X / position.Z, position.Y / position.Z);
                        var uv = lens.Principal + normalized * focal;
                        if (lens.HasDistortion) uv = FootageCameraCalibration.Distort(lens, uv);
                        float px = uv.X * width - .5f, py = uv.Y * height - .5f;
                        if (px >= 0 && px < width - 1 && py >= 0 && py < height - 1)
                        {
                            int tx = (int)px, ty = (int)py, index = ty * width + tx;
                            if (mask == null || mask[index] != 0 && mask[index + 1] != 0 &&
                                mask[index + width] != 0 && mask[index + width + 1] != 0)
                            {
                                float above = Mathf.Lerp(pixels[index], pixels[index + 1], px - tx);
                                float below = Mathf.Lerp(pixels[index + width], pixels[index + width + 1], px - tx);
                                residual = Mathf.RoundToInt(source[row + x] - Mathf.Lerp(above, below, py - ty));
                                cost = Math.Min(63, Math.Abs(residual));
                            }
                        }
                    }
                    sum += cost;
                    signed += residual;
                    squared += residual * residual;
                    int at = (y + 1) * pitch + x + 1, previous = y * pitch + x + 1;
                    _integral[at] = _integral[previous] + sum;
                    _signed[at] = _signed[previous] + signed;
                    _squared[at] = _squared[previous] + squared;
                }
            }
        }

        internal int Score(int x, int y)
        {
            int pitch = size.X + 1;
            int top = (y - Radius) * pitch, bottom = (y + Radius + 1) * pitch;
            int left = x - Radius, right = x + Radius + 1;
            int raw = _integral[bottom + right] - _integral[top + right] - _integral[bottom + left] + _integral[top + left];
            if (raw >= InvalidCost) return raw; // Do not compensate missing or masked pixels.
            int signed = _signed[bottom + right] - _signed[top + right] - _signed[bottom + left] + _signed[top + left];
            long squared = _squared[bottom + right] - _squared[top + right] - _squared[bottom + left] + _squared[top + left];
            float mean = signed / (float)Area;
            float deviation = MathF.Sqrt(Math.Max(0, squared / (float)Area - mean * mean));
            // Prefer ordinary SAD when it is already a good match.
            int corrected = Mathf.RoundToInt((deviation + Math.Min(8f, Math.Abs(mean) * .15f)) * Area);
            return Math.Min(raw, corrected);
        }
    }
}
