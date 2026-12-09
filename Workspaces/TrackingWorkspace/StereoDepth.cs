using Godot;
using System;
using System.Threading;

internal static class StereoDepth
{
    internal sealed record Result(float[] Depth, int ValidPixels);

    internal static Result? Estimate(byte[] left, byte[] right, Vector2I size, double focalPixels, double baseline,
        int maximumDisparity, float uniqueness, CancellationToken cancellation)
    {
        int width = size.X, height = size.Y;
        if (width < 16 || height < 12 || (long)width * height > 1_200_000 ||
            left.Length != width * height || right.Length != left.Length || !double.IsFinite(focalPixels * baseline) ||
            focalPixels <= 0 || baseline <= 0) return null;
        maximumDisparity = Math.Clamp(maximumDisparity, 1, Math.Min(128, width - 7));
        uniqueness = Math.Clamp(uniqueness, .05f, 4);
        var leftCensus = Census(left, size);
        var rightCensus = Census(right, size);
        var primary = Match(left, right, leftCensus, rightCensus, size, maximumDisparity, uniqueness, 1, cancellation);
        var reverse = Match(right, left, rightCensus, leftCensus, size, maximumDisparity, uniqueness, -1, cancellation);
        var depths = new float[left.Length];
        int valid = 0;
        for (int row = 0; row < height; row++) for (int x = 0; x < width; x++)
        {
            int i = row * width + x, disparity = primary[i];
            if (disparity == 0 || x < disparity) continue;
            int witness = reverse[i - disparity];
            if (witness == 0 || Math.Abs(witness - disparity) > 1) continue;
            depths[i] = (float)(focalPixels * baseline / disparity);
            valid++;
        }
        return new Result(depths, valid);
    }

    private static uint[] Census(byte[] image, Vector2I size)
    {
        var descriptors = new uint[image.Length];
        for (int y = 2; y < size.Y - 2; y++) for (int x = 2; x < size.X - 2; x++)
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
        return descriptors;
    }

    private static byte[] Match(byte[] source, byte[] target, uint[] a, uint[] b, Vector2I size, int range,
        float uniqueness, int direction, CancellationToken cancellation)
    {
        const int radius = 2, border = 4;
        int width = size.X, height = size.Y, pitch = width + 1;
        var integral = new int[checked(pitch * (height + 1))];
        var best = new int[source.Length];
        var second = new int[source.Length];
        Array.Fill(best, int.MaxValue);
        Array.Fill(second, int.MaxValue);
        var matches = new byte[source.Length];
        for (int disparity = 1; disparity <= range; disparity++)
        {
            cancellation.ThrowIfCancellationRequested();
            int shift = disparity * direction;
            for (int y = 0; y < height; y++)
            {
                int row = y * width, upper = y * pitch, lower = upper + pitch;
                int sum = 0;
                for (int x = 0; x < width; x++)
                {
                    int other = x - shift, from = row + x, to = row + other;
                    int cost = 40;
                    if (other >= 2 && other < width - 2)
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
                    if (score < best[pixel])
                    {
                        second[pixel] = best[pixel];
                        best[pixel] = score;
                        matches[pixel] = (byte)disparity;
                    }
                    else if (score < second[pixel]) second[pixel] = score;
                }
            }
        }
        float margin = uniqueness * (radius * 2 + 1) * (radius * 2 + 1);
        for (int i = 0; i < matches.Length; i++)
            if (matches[i] == 0 || second[i] == int.MaxValue || second[i] - best[i] < margin)
                matches[i] = 0;
        return matches;
    }
}
