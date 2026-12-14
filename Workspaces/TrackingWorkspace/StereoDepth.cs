using Godot;
using System;
using System.Threading;

internal static class StereoDepth
{
    internal sealed record Result(float[] Depth, int ValidPixels, byte[] Confidence);
    private sealed record Disparities(float[] Values, byte[] Confidence);

    internal static double HorizontalFocal(FootageCameraCalibration.Intrinsics lens, Vector2I size) =>
        lens.Fx * size.X;

    internal static Result? Estimate(byte[] left, byte[] right, Vector2I size, double focalPixels, double baseline,
        int maximumDisparity, float uniqueness, CancellationToken cancellation, byte[]? leftMask = null, byte[]? rightMask = null)
    {
        int width = size.X, height = size.Y;
        if (width < 16 || height < 12 || (long)width * height > 1_200_000 ||
            left.Length != width * height || right.Length != left.Length || !double.IsFinite(focalPixels * baseline) ||
            focalPixels <= 0 || baseline <= 0 || !float.IsFinite(uniqueness) ||
            leftMask != null && leftMask.Length != left.Length || rightMask != null && rightMask.Length != right.Length) return null;
        cancellation.ThrowIfCancellationRequested();
        maximumDisparity = Math.Clamp(maximumDisparity, 1, Math.Min(128, width - 7));
        uniqueness = Math.Clamp(uniqueness, .05f, 4);
        var leftCensus = Census(left, size, cancellation);
        var rightCensus = Census(right, size, cancellation);
        var leftValid = CensusValidity(leftMask, size, cancellation);
        var rightValid = CensusValidity(rightMask, size, cancellation);
        var primary = Match(left, right, leftCensus, rightCensus, size, maximumDisparity, uniqueness, 1, cancellation, leftValid, rightValid);
        var reverse = Match(right, left, rightCensus, leftCensus, size, maximumDisparity, uniqueness, -1, cancellation, rightValid, leftValid);
        var depths = new float[left.Length];
        var confidence = new byte[left.Length];
        int valid = 0;
        for (int row = 0; row < height; row++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int i = row * width + x;
                float disparity = primary.Values[i];
                if (!(disparity > 0) || x < disparity) continue;
                int witnessIndex = row * width + Math.Clamp(Mathf.RoundToInt(x - disparity), 0, width - 1);
                float witness = reverse.Values[witnessIndex];
                float disagreement = Math.Abs(witness - disparity);
                if (!(witness > 0) || disagreement > 1.25f) continue;
                float depth = (float)(focalPixels * baseline / disparity);
                if (!float.IsFinite(depth) || depth <= 0) continue;
                depths[i] = depth;
                // Match separation and left/right agreement are heuristic
                // quality measures, not probabilities of correct depth.
                int quality = Math.Min(primary.Confidence[i], reverse.Confidence[witnessIndex]);
                confidence[i] = (byte)Math.Clamp(Mathf.RoundToInt(quality * (1 - .6f * disagreement / 1.25f)), 1, 255);
                valid++;
            }
        }
        return new Result(depths, valid, confidence);
    }

    private static uint[] Census(byte[] image, Vector2I size, CancellationToken cancellation)
    {
        var descriptors = new uint[image.Length];
        for (int y = 2; y < size.Y - 2; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 2; x < size.X - 2; x++)
            {
            int center = y * size.X + x, pivot = image[center];
            uint bits = 0;
            for (int dy = -2; dy <= 2; dy++) for (int dx = -2; dx <= 2; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                bits = bits << 1 | (image[center + dy * size.X + dx] < pivot ? 1u : 0u);
            }
                descriptors[center] = bits;
            }
        }
        return descriptors;
    }

    private static bool[]? CensusValidity(byte[]? mask, Vector2I size, CancellationToken cancellation)
    {
        if (mask == null) return null;
        var valid = new bool[mask.Length];
        for (int y = 2; y < size.Y - 2; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 2; x < size.X - 2; x++)
            {
                bool usable = true;
                for (int dy = -2; dy <= 2 && usable; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    if (mask[(y + dy) * size.X + x + dx] < 128) { usable = false; break; }
                valid[y * size.X + x] = usable;
            }
        }
        return valid;
    }

    private static Disparities Match(byte[] source, byte[] target, uint[] a, uint[] b, Vector2I size, int range,
        float uniqueness, int direction, CancellationToken cancellation, bool[]? sourceValid, bool[]? targetValid)
    {
        const int radius = 2, border = 4, invalidCost = 1024;
        int width = size.X, height = size.Y, pitch = width + 1;
        var integral = new int[checked(pitch * (height + 1))];
        // Streaming disparity slices: each patch cost fits in 16 bits.
        // Retain the minimum, runner-up and adjacent costs for subpixel
        // refinement rather than allocating a width*height*range volume.
        const ushort unknown = ushort.MaxValue;
        var best = new ushort[source.Length];
        var second = new ushort[source.Length];
        var previous = new ushort[source.Length];
        var below = new ushort[source.Length];
        var above = new ushort[source.Length];
        Array.Fill(best, unknown);
        Array.Fill(second, unknown);
        Array.Fill(previous, unknown);
        Array.Fill(below, unknown);
        Array.Fill(above, unknown);
        var matches = new byte[source.Length];
        for (int disparity = 1; disparity <= range; disparity++)
        {
            cancellation.ThrowIfCancellationRequested();
            int shift = disparity * direction;
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                int row = y * width, upper = y * pitch, lower = upper + pitch;
                int sum = 0;
                for (int x = 0; x < width; x++)
                {
                    int other = x - shift, from = row + x, to = row + other;
                    int cost = invalidCost;
                    if (other >= 2 && other < width - 2 &&
                        (sourceValid == null || sourceValid[from]) && (targetValid == null || targetValid[to]))
                        cost = System.Numerics.BitOperations.PopCount(a[from] ^ b[to]) + Math.Abs(source[from] - target[to]) / 24;
                    sum += cost;
                    integral[lower + x + 1] = integral[upper + x + 1] + sum;
                }
            }
            int first = Math.Max(border, border + shift), last = Math.Min(width - border, width - border + shift);
            for (int y = border; y < height - border; y++)
            {
                int top = (y - radius) * pitch, bottom = (y + radius + 1) * pitch, offset = y * width;
                for (int x = first; x < last; x++)
                {
                    int start = x - radius, end = x + radius + 1;
                    int score = integral[bottom + end] - integral[top + end] - integral[bottom + start] + integral[top + start];
                    int pixel = offset + x;
                    ushort cost = score >= invalidCost ? unknown : (ushort)score;
                    if (matches[pixel] == disparity - 1 && disparity > 1)
                        above[pixel] = cost;
                    if (cost < best[pixel])
                    {
                        second[pixel] = best[pixel];
                        best[pixel] = cost;
                        matches[pixel] = (byte)disparity;
                        below[pixel] = previous[pixel];
                        above[pixel] = unknown;
                    }
                    else if (cost < second[pixel]) second[pixel] = cost;
                    previous[pixel] = cost;
                }
            }
        }
        float margin = uniqueness * (radius * 2 + 1) * (radius * 2 + 1);
        var values = new float[matches.Length];
        var confidence = new byte[matches.Length];
        for (int i = 0; i < matches.Length; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            if (matches[i] == 0 || second[i] == unknown || second[i] - best[i] < margin) continue;
            float subpixel = 0;
            // A perfect integer match must remain exact. Otherwise fit the
            // three costs around the minimum where both neighbors exist.
            if (best[i] != 0 && below[i] != unknown && above[i] != unknown)
            {
                float curvature = below[i] + above[i] - 2 * best[i];
                if (curvature > 0)
                    subpixel = Math.Clamp(.5f * (below[i] - above[i]) / curvature, -.5f, .5f);
            }
            values[i] = matches[i] + subpixel;
            confidence[i] = (byte)Math.Clamp(Mathf.RoundToInt(255f * (second[i] - best[i]) /
                Math.Max(1f, second[i] + margin)), 1, 255);
        }
        return new Disparities(values, confidence);
    }
}
