using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? Sharpen(CompositeBuffer source, Settings settings, bool draft = false)
    {
        if (source.image is not { } image) return null;
        float strength = Math.Clamp(Value(settings, "strength", .5f).AsSingle(), 0, 3);
        if (strength <= 0) return source;
        int radius = Math.Clamp(Value(settings, "radius", 2).AsInt32(), 1, 12);
        float threshold = Math.Clamp(Value(settings, "threshold", .005f).AsSingle(), 0, .25f);
        float suppress = Math.Clamp(Value(settings, "halo", .8f).AsSingle(), 0, 1);
        bool directional = Value(settings, "directional", false).AsBool();
        bool deconvolution = Value(settings, "deconvolution", false).AsBool();
        using var normalized = StraightLinearCopy(source, image);
        var frame = normalized ?? image;
        int width = frame.GetWidth(), height = frame.GetHeight();
        byte[] input = TemporalPixels(frame), output = (byte[])input.Clone();
        var original = MemoryMarshal.Cast<byte, Vector4>(input);
        var resultPixels = MemoryMarshal.Cast<byte, Vector4>(output);
        using var blurred = directional || deconvolution ? null : _pixels.blur(frame, radius);
        var soft = MemoryMarshal.Cast<byte, Vector4>(blurred?.GetData() ?? Array.Empty<byte>());
        var offsets = directional ? SharpenOffsets(radius, Value(settings, "angle", 0f).AsSingle()) : Array.Empty<Vector2I>();
        if (deconvolution)
        {
            int iterations = Math.Clamp(Value(settings, "deconvolution_passes", 2).AsInt32(), 1, draft ? 2 : 5);
            RefineBlur(original, resultPixels, new Vector2I(width, height), radius, offsets, iterations);
        }
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = y * width + x;
            var center = original[index];
            if (center.W <= .00001f) continue;
            var color = new Vector3(center.X, center.Y, center.Z);
            Vector3 low = color, high = color;
            var average = Vector3.Zero;
            if (deconvolution)
            {
                var estimate = resultPixels[index];
                resultPixels[index] = center;
                average = new Vector3(estimate.X, estimate.Y, estimate.Z);
            }
            else if (directional)
            {
                float coverage = 0;
                foreach (var offset in offsets)
                {
                    int sx = Math.Clamp(x + offset.X, 0, width - 1);
                    int sy = Math.Clamp(y + offset.Y, 0, height - 1);
                    var neighbor = original[sy * width + sx];
                    var rgb = new Vector3(neighbor.X, neighbor.Y, neighbor.Z);
                    float alpha = Mathf.Clamp(neighbor.W, 0, 1);
                    average += rgb * alpha;
                    coverage += alpha;
                }
                average = coverage > .00001f ? average / coverage : color;
            }
            else
            {
                var sample = soft[index];
                average = new Vector3(sample.X, sample.Y, sample.Z);
            }
            var detail = deconvolution ? average - color : color - average;
            float energy = Math.Max(Math.Abs(detail.X), Math.Max(Math.Abs(detail.Y), Math.Abs(detail.Z)));
            if (!float.IsFinite(energy) || energy <= threshold || energy <= .000001f) continue;
            if (suppress > 0)
            {
                SharpenBounds(original[y * width + Math.Max(0, x - 1)], center.W, ref low, ref high);
                SharpenBounds(original[y * width + Math.Min(width - 1, x + 1)], center.W, ref low, ref high);
                SharpenBounds(original[Math.Max(0, y - 1) * width + x], center.W, ref low, ref high);
                SharpenBounds(original[Math.Min(height - 1, y + 1) * width + x], center.W, ref low, ref high);
            }
            var enhanced = color + detail * (strength * (1 - threshold / energy));
            enhanced = enhanced.Lerp(enhanced.Clamp(low, high), suppress);
            resultPixels[index] = new Vector4(enhanced.X, enhanced.Y, enhanced.Z, center.W);
        }
        var result = Process(source, Image.CreateFromData(width, height, false, Image.Format.Rgbaf, output),
            "sharpen:" + source.source_identity);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        return result;
    }

    private static void RefineBlur(ReadOnlySpan<Vector4> observed, Span<Vector4> output, Vector2I size, int radius,
        Vector2I[] direction, int iterations)
    {
        const int tile = 96;
        int halo = radius * iterations, pitch = tile + halo * 2;
        var current = new Vector3[pitch * pitch];
        var next = new Vector3[current.Length];
        var kernel = direction.Length > 0
            ? new[] { (Vector2I.Zero, 6f), (direction[radius / 2], 4f), (direction[direction.Length - 1 - radius / 2], 4f),
                (direction[0], 1f), (direction[^1], 1f) }
            : new[] { (Vector2I.Zero, 8f), (new Vector2I(radius, 0), 2f), (new Vector2I(-radius, 0), 2f),
                (new Vector2I(0, radius), 2f), (new Vector2I(0, -radius), 2f) };
        var frame = new Rect2I(Vector2I.Zero, size);
        for (int y = 0; y < size.Y; y += tile)
        for (int x = 0; x < size.X; x += tile)
        {
            var center = new Rect2I(x, y, Math.Min(tile, size.X - x), Math.Min(tile, size.Y - y));
            var sample = center.Grow(halo).Intersection(frame);
            int At(int u, int v) => (sample.Position.Y + v) * size.X + sample.Position.X + u;
            for (int v = 0; v < sample.Size.Y; v++)
            for (int u = 0; u < sample.Size.X; u++)
                current[v * pitch + u] = Rgb(observed[At(u, v)]);
            for (int pass = 0; pass < iterations; pass++)
            {
                for (int v = 0; v < sample.Size.Y; v++)
                for (int u = 0; u < sample.Size.X; u++)
                {
                    int cell = v * pitch + u;
                    var pixel = observed[At(u, v)];
                    var color = Rgb(pixel);
                    if (pixel.W <= .00001f) { next[cell] = color; continue; }
                    var blurred = Vector3.Zero;
                    float total = 0;
                    foreach (var (offset, coefficient) in kernel)
                    {
                        int sx = Math.Clamp(u + offset.X, 0, sample.Size.X - 1);
                        int sy = Math.Clamp(v + offset.Y, 0, sample.Size.Y - 1);
                        float weight = coefficient * Coverage(observed[At(sx, sy)].W);
                        blurred += current[sy * pitch + sx] * weight;
                        total += weight;
                    }
                    var change = color - blurred / Math.Max(.000001f, total);
                    var estimate = current[cell] + change * .55f + (color - current[cell]) * .12f;
                    next[cell] = estimate.IsFinite() ? estimate : color;
                }
                (current, next) = (next, current);
            }
            for (int py = center.Position.Y; py < center.End.Y; py++)
            for (int px = center.Position.X; px < center.End.X; px++)
            {
                int index = py * size.X + px;
                var estimate = current[(py - sample.Position.Y) * pitch + px - sample.Position.X];
                output[index] = new Vector4(estimate.X, estimate.Y, estimate.Z, observed[index].W);
            }
        }

        static Vector3 Rgb(Vector4 pixel) => new(pixel.X, pixel.Y, pixel.Z);
    }

    private static void SharpenBounds(Vector4 value, float alpha, ref Vector3 low, ref Vector3 high)
    {
        if (value.W <= .00001f || Math.Abs(alpha - value.W) > .1f) return;
        var color = new Vector3(value.X, value.Y, value.Z);
        if (!color.IsFinite()) return;
        low = low.Min(color);
        high = high.Max(color);
    }

    private static Vector2I[] SharpenOffsets(int radius, float degrees)
    {
        float angle = Mathf.DegToRad(float.IsFinite(degrees) ? degrees : 0);
        var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
        var offsets = new Vector2I[radius * 2 + 1];
        for (int i = -radius; i <= radius; i++) offsets[i + radius] = (Vector2I)(direction * i).Round();
        return offsets;
    }
}
