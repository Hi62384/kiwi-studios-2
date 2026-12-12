using Godot;
using System;
using System.Threading;

internal static class FootageDepthSweep
{
    internal sealed record View(Transform3D Camera, byte[] Pixels, byte[]? Rgba = null, byte[]? AnalysisMask = null);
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
        float near, float far, int steps, CancellationToken cancellation)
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
        return new Result(values, confidence, valid);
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
