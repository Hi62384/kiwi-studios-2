using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

internal static class CompositeTemporalAlignment
{
    internal static FootageLumaFrame Proxy(Image source, bool premultiplied = false)
    {
        if (source.GetFormat() == Image.Format.Rgbaf && !source.HasMipmaps())
            return FloatProxy(source, premultiplied);
        using var image = (Image)source.Duplicate();
        image.Convert(Image.Format.Rgbaf);
        // Resize associated color so invisible RGB cannot bleed into the proxy
        // around transparent edges. Other callers pass straight linear images.
        if (!premultiplied) image.PremultiplyAlpha();
        int width = image.GetWidth(), height = image.GetHeight();
        double scale = Math.Min(1, 320.0 / Math.Max(width, height));
        if (scale < 1)
        {
            width = Math.Max(1, (int)Math.Round(width * scale));
            height = Math.Max(1, (int)Math.Round(height * scale));
            image.Resize(width, height, Image.Interpolation.Bilinear);
        }
        var channels = MemoryMarshal.Cast<byte, float>(image.GetData());
        var pixels = new byte[width * height];
        for (int p = 0; p < pixels.Length; p++)
        {
            int i = p * 4;
            // Hidden RGB is not image content: retaining it makes transparent
            // borders generate arbitrary features and unreliable motion fits.
            float luma = Math.Max(0, .2126f * channels[i] + .7152f * channels[i + 1] + .0722f * channels[i + 2]);
            if (float.IsFinite(luma)) pixels[p] = (byte)Mathf.Round(255 * Mathf.Sqrt(luma / (1 + luma)));
        }
        return new FootageLumaFrame(width, height, pixels);
    }

    private static FootageLumaFrame FloatProxy(Image source, bool premultiplied)
    {
        int sw = source.GetWidth(), sh = source.GetHeight();
        double scale = Math.Min(1, 320.0 / Math.Max(1, Math.Max(sw, sh)));
        int width = Math.Max(1, (int)Math.Round(sw * scale)), height = Math.Max(1, (int)Math.Round(sh * scale));
        var pixels = new byte[checked(width * height)];
        if (sw < 1 || sh < 1) return new FootageLumaFrame(width, height, pixels);
        // Interpolate associated luma directly from the existing float raster.
        // This avoids a full-resolution duplicate, premultiplication pass and
        // second image allocation just to produce the small motion proxy.
        var channels = MemoryMarshal.Cast<byte, float>(source.GetData());
        for (int y = 0; y < height; y++)
        {
            float v = Math.Clamp((y + .5f) * sh / height - .5f, 0, sh - 1);
            int y0 = (int)v, y1 = Math.Min(y0 + 1, sh - 1);
            for (int x = 0; x < width; x++)
            {
                float u = Math.Clamp((x + .5f) * sw / width - .5f, 0, sw - 1);
                int x0 = (int)u, x1 = Math.Min(x0 + 1, sw - 1);
                float top = Mathf.Lerp(AssociatedLuma(channels, (y0 * sw + x0) * 4, premultiplied),
                    AssociatedLuma(channels, (y0 * sw + x1) * 4, premultiplied), u - x0);
                float bottom = Mathf.Lerp(AssociatedLuma(channels, (y1 * sw + x0) * 4, premultiplied),
                    AssociatedLuma(channels, (y1 * sw + x1) * 4, premultiplied), u - x0);
                float luma = Math.Max(0, Mathf.Lerp(top, bottom, v - y0));
                if (float.IsFinite(luma)) pixels[y * width + x] = (byte)Mathf.Round(255 * Mathf.Sqrt(luma / (1 + luma)));
            }
        }
        return new FootageLumaFrame(width, height, pixels);
    }

    private static float AssociatedLuma(ReadOnlySpan<float> pixels, int i, bool premultiplied)
    {
        float alpha = float.IsFinite(pixels[i + 3]) ? Math.Clamp(pixels[i + 3], 0, 1) : 0;
        if (alpha <= 0) return 0;
        float luma = .2126f * pixels[i] + .7152f * pixels[i + 1] + .0722f * pixels[i + 2];
        return float.IsFinite(luma) ? premultiplied ? luma : luma * alpha : 0;
    }

    internal static double[]? Match(FootageLumaFrame reference, Vector2[] features, FootageLumaFrame neighbor, int search)
    {
        if (features.Length < 4 || reference.Width != neighbor.Width || reference.Height != neighbor.Height) return null;
        var size = new Vector2(reference.Width, reference.Height);
        var offsets = new List<Vector2>();
        var pairs = new List<FootagePlanarSolver.PointPair>();
        foreach (var point in features)
        {
            var match = FootagePointTracker.Track(reference, neighbor, point, point, 8, search, .72);
            if (!match.Found) continue;
            offsets.Add(match.Position - point);
            pairs.Add(new FootagePlanarSolver.PointPair((point + Vector2.One * .5f) / size,
                (match.Position + Vector2.One * .5f) / size));
        }
        if (pairs.Count < Math.Max(4, features.Length / 3)) return null;
        if (pairs.Count >= 7 && FootagePlanarSolver.Solve(pairs, 1.05 / Math.Max(size.X, size.Y)) is { } plane &&
            plane.Inliers >= Math.Max(6, (int)Math.Ceiling(pairs.Count * .65)) && WellConditioned(plane.Matrix))
            return plane.Matrix;

        float Median(IEnumerable<float> values)
        {
            var sorted = values.OrderBy(value => value).ToArray();
            return (sorted[sorted.Length / 2] + sorted[(sorted.Length - 1) / 2]) * .5f;
        }
        var median = new Vector2(Median(offsets.Select(v => v.X)), Median(offsets.Select(v => v.Y)));
        var inliers = offsets.Where(offset => offset.DistanceTo(median) <= 1.25f).ToArray();
        if (inliers.Length < Math.Max(4, (int)Math.Ceiling(offsets.Count * .65))) return null;
        var displacement = (inliers.Aggregate(Vector2.Zero, (sum, value) => sum + value) / inliers.Length) / size;
        return new[] { 1d, 0, (double)displacement.X, 0, 1, displacement.Y, 0, 0, 1 };

        bool WellConditioned(double[] map)
        {
            // Reject a local feature cluster extrapolating into an implausible full-frame warp.
            var corners = new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down };
            var projected = corners.Select(corner => FootagePlanarSolver.Map(map, corner)).ToArray();
            float maximum = search * 2.5f;
            return projected.All(point => point.IsFinite()) &&
                projected.Zip(corners).All(pair => ((pair.First - pair.Second) * size).Length() <= maximum) &&
                (projected[1] - projected[0]).Cross(projected[3] - projected[0]) is > .5f and < 2f;
        }
    }

    internal static Func<Vector2, Vector2>? LocalResidual(FootageLumaFrame before, FootageLumaFrame after,
        double[] global, float time, int search, bool draft)
    {
        var size = new Vector2(before.Width, before.Height);
        var matches = new List<(Vector2 Position, Vector2 Offset, float Quality)>();
        foreach (var point in FootagePointTracker.Detect(before, draft ? 18 : 42))
        {
            var start = (point + Vector2.One * .5f) / size;
            var predicted = FootagePlanarSolver.Map(global, start);
            if (!predicted.IsFinite()) continue;
            var candidate = FootagePointTracker.Track(before, after, point, predicted * size - Vector2.One * .5f,
                6, Math.Clamp(search / 2, 4, 18), .81);
            if (!candidate.Found) continue;
            var actual = (candidate.Position + Vector2.One * .5f) / size;
            var delta = actual - predicted;
            if ((delta * size).LengthSquared() > 324) continue;
            matches.Add((start.Lerp(actual, time), delta, (float)candidate.Quality));
        }
        if (matches.Count < 4) return null;

        const int cells = 12;
        float reach = Math.Min(52, Math.Max(before.Width, before.Height) * .25f);
        var grid = new Vector2[(cells + 1) * (cells + 1)];
        int Index(int x, int y) => y * (cells + 1) + x;
        for (int y = 0; y <= cells; y++)
        for (int x = 0; x <= cells; x++)
        {
            var point = new Vector2(x / (float)cells, y / (float)cells);
            float best = reach * reach;
            Vector2 expected = default;
            foreach (var match in matches)
            {
                float distance = ((point - match.Position) * size).LengthSquared();
                if (distance >= best) continue;
                best = distance;
                expected = match.Offset;
            }
            var sum = Vector2.Zero;
            float weight = 0;
            foreach (var match in matches)
            {
                if (((expected - match.Offset) * size).LengthSquared() > 16) continue;
                float distance = ((point - match.Position) * size).Length() / reach;
                float contribution = (1 - Mathf.SmoothStep(0, 1, distance)) * match.Quality;
                sum += match.Offset * contribution;
                weight += contribution;
            }
            // Uncertain regions fade back to camera motion.
            grid[Index(x, y)] = sum / Math.Max(weight, 1.6f);
        }
        return uv =>
        {
            var p = uv.Clamp(Vector2.Zero, Vector2.One) * cells;
            int x = Math.Min((int)p.X, cells - 1), y = Math.Min((int)p.Y, cells - 1);
            var top = grid[Index(x, y)].Lerp(grid[Index(x + 1, y)], p.X - x);
            var bottom = grid[Index(x, y + 1)].Lerp(grid[Index(x + 1, y + 1)], p.X - x);
            return top.Lerp(bottom, p.Y - y);
        };
    }
}
