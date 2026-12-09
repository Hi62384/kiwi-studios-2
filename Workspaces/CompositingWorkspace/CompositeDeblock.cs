using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal CompositeBuffer? Deblock(CompositeBuffer source, Settings settings)
    {
        if (source.image is not { } frame || frame.IsEmpty()) return null;
        float strength = Math.Clamp(Value(settings, "strength", .8f).AsSingle(), 0, 1);
        float dering = Math.Clamp(Value(settings, "dering", 0f).AsSingle(), 0, 1);
        float chroma = Math.Clamp(Value(settings, "chroma", 0f).AsSingle(), 0, 1);
        float deband = Math.Clamp(Value(settings, "deband", 0f).AsSingle(), 0, 1);
        if (strength <= 0 && dering <= 0 && chroma <= 0 && deband <= 0) return source;
        int block = Math.Clamp(Value(settings, "block_size", 8).AsInt32(), 4, 64);
        int phaseX = Math.Clamp(Value(settings, "offset_x", 0).AsInt32(), 0, block - 1);
        int phaseY = Math.Clamp(Value(settings, "offset_y", 0).AsInt32(), 0, block - 1);
        float limit = Math.Clamp(Value(settings, "edge_threshold", .07f).AsSingle(), .001f, 1);
        float detail = Math.Clamp(Value(settings, "detail", .7f).AsSingle(), 0, 1);
        using var linear = StraightLinearCopy(source, frame);
        var bytes = TemporalPixels(linear ?? frame);
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        int width = frame.GetWidth(), height = frame.GetHeight();
        bool changed = false;
        if (strength > 0)
        {
            changed = DeblockBoundaries(pixels, width, height, 1, width, block, phaseX, strength, limit, detail);
            changed |= DeblockBoundaries(pixels, height, width, width, 1, block, phaseY, strength, limit, detail);
        }
        if ((dering > 0 || chroma > 0) && width >= 3 && height >= 3)
            changed |= FilterCodecResidue(pixels, width, height, dering, chroma, limit);
        if (deband > 0)
        {
            int radius = Math.Clamp(Value(settings, "deband_radius", 5).AsInt32(), 1, 12);
            changed |= SmoothGradientBands(pixels, width, height, radius, deband, Math.Min(.08f, limit));
        }
        if (!changed) return source;
        var output = ProcessStraightColor(source, Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes),
            "deblock:" + source.source_identity);
        output.color_space = "linear_srgb";
        return output;
    }

    private static bool DeblockBoundaries(Span<Vector4> pixels, int length, int lines, int step, int rowStep,
        int block, int phase, float strength, float limit, float detail)
    {
        bool changed = false;
        for (int border = phase < 2 ? phase + block : phase; border < length - 1; border += block)
        for (int line = 0; line < lines; line++)
        {
            int right = line * rowStep + border * step;
            int left = right - step;
            var p1 = pixels[left - step];
            var p0 = pixels[left];
            var q0 = pixels[right];
            var q1 = pixels[right + step];
            if (Math.Min(Math.Min(p1.W, p0.W), Math.Min(q0.W, q1.W)) < .01f ||
                Math.Abs(p0.W - q0.W) > .03f || Math.Abs(p1.W - p0.W) > .03f || Math.Abs(q1.W - q0.W) > .03f)
                continue;
            var edge = q0 - p0;
            var leftSlope = p0 - p1;
            var rightSlope = q1 - q0;
            var error = edge - (leftSlope + rightSlope) * .5f;
            float reference = Math.Max(1, Math.Max(RgbMagnitude(p0), RgbMagnitude(q0)));
            float jump = RgbMagnitude(edge) / reference;
            float texture = Math.Max(RgbMagnitude(leftSlope), RgbMagnitude(rightSlope)) / reference;
            if (!float.IsFinite(jump) || !float.IsFinite(texture) ||
                jump < .0001f || jump >= limit || jump <= texture * Mathf.Lerp(1, 3, detail))
                continue;
            float weight = (1 - Mathf.SmoothStep(limit * .55f, limit, jump)) * strength;
            // Move the samples equally to preserve their mean and leave coverage untouched.
            var change = new Vector4(error.X, error.Y, error.Z, 0) * (weight * .4f);
            pixels[left] = p0 + change;
            pixels[right] = q0 - change;
            changed = true;
        }
        return changed;
    }

    private static float RgbMagnitude(Vector4 value) =>
        Math.Max(Math.Abs(value.X), Math.Max(Math.Abs(value.Y), Math.Abs(value.Z)));

    private static bool SmoothGradientBands(Span<Vector4> pixels, int width, int height, int radius, float strength, float limit)
    {
        int capacity = Math.Min(height, radius * 2 + 1), loaded = 0;
        var rows = new Vector4[capacity][];
        for (int index = 0; index < rows.Length; index++) rows[index] = new Vector4[width];
        bool changed = false;
        for (int y = 0; y < height; y++)
        {
            while (loaded < height && loaded <= y + radius)
            {
                pixels.Slice(loaded * width, width).CopyTo(rows[loaded % capacity]);
                loaded++;
            }
            var line = rows[y % capacity];
            for (int x = 0; x < width; x++)
            {
                var center = line[x];
                if (center.W <= .01f || !center.IsFinite()) continue;
                float gate = limit * Math.Max(1, RgbMagnitude(center));
                float light = CodecLuma(center), weights = 0;
                var sum = Vector3.Zero;

                int horizontal = Math.Min(radius, Math.Min(x, width - x - 1));
                if (horizontal > 0)
                    AddBandSample(center, line[x - horizontal], line[x + horizontal], light, gate, ref sum, ref weights);
                int vertical = Math.Min(radius, Math.Min(y, height - y - 1));
                if (vertical > 0)
                    AddBandSample(center, rows[(y - vertical) % capacity][x], rows[(y + vertical) % capacity][x],
                        light, gate, ref sum, ref weights);
                int diagonal = Math.Min(horizontal, vertical);
                if (diagonal > 0)
                {
                    var top = rows[(y - diagonal) % capacity];
                    var bottom = rows[(y + diagonal) % capacity];
                    AddBandSample(center, top[x - diagonal], bottom[x + diagonal], light, gate, ref sum, ref weights);
                    AddBandSample(center, top[x + diagonal], bottom[x - diagonal], light, gate, ref sum, ref weights);
                }
                if (weights <= 0) continue;
                var original = new Vector3(center.X, center.Y, center.Z);
                var rgb = original + sum * (strength / Math.Max(1, weights));
                if (!rgb.IsFinite() || rgb.IsEqualApprox(original)) continue;
                pixels[y * width + x] = new Vector4(rgb.X, rgb.Y, rgb.Z, center.W);
                changed = true;
            }
        }
        return changed;
    }

    private static void AddBandSample(Vector4 center, Vector4 a, Vector4 b, float light, float gate,
        ref Vector3 sum, ref float weights)
    {
        if (!a.IsFinite() || !b.IsFinite() || Math.Abs(a.W - center.W) > .025f || Math.Abs(b.W - center.W) > .025f)
            return;
        float span = Math.Max(RgbMagnitude(a - b), Math.Max(RgbMagnitude(center - a), RgbMagnitude(center - b)));
        if (span < .00001f || span >= gate) return;
        float first = CodecLuma(a), second = CodecLuma(b);
        if (light < Math.Min(first, second) - .00001f || light > Math.Max(first, second) + .00001f) return;
        float weight = 1 - Mathf.SmoothStep(gate * .45f, gate, span);
        var correction = (a + b) * .5f - center;
        sum += new Vector3(correction.X, correction.Y, correction.Z) * weight;
        weights += weight;
    }

    private static bool FilterCodecResidue(Span<Vector4> pixels, int width, int height, float dering, float chroma, float limit)
    {
        var previous = pixels[..width].ToArray();
        var row = pixels.Slice(width, width).ToArray();
        var next = new Vector4[width];
        bool changed = false;
        for (int y = 1; y < height - 1; y++)
        {
            pixels.Slice((y + 1) * width, width).CopyTo(next);
            for (int x = 1; x < width - 1; x++)
            {
                var center = row[x];
                if (center.W <= .01f) continue;
                float luminance = CodecLuma(center);
                float gate = limit * Math.Max(1, RgbMagnitude(center));
                if (!float.IsFinite(luminance) || !float.IsFinite(gate)) continue;
                float correction = 0;
                if (dering > 0)
                {
                    float horizontal = RingCorrection(center, row[x - 1], row[x + 1], luminance, gate);
                    float vertical = RingCorrection(center, previous[x], next[x], luminance, gate);
                    correction = (Math.Abs(horizontal) >= Math.Abs(vertical) ? horizontal : vertical) * dering;
                }
                var originalRgb = new Vector3(center.X, center.Y, center.Z);
                var chromaCenter = originalRgb - Vector3.One * luminance;
                var chromaSum = chromaCenter;
                float samples = 1;
                if (chroma > 0)
                {
                    AccumulateCodecChroma(row[x - 1], center.W, luminance, gate, ref chromaSum, ref samples);
                    AccumulateCodecChroma(row[x + 1], center.W, luminance, gate, ref chromaSum, ref samples);
                    AccumulateCodecChroma(previous[x], center.W, luminance, gate, ref chromaSum, ref samples);
                    AccumulateCodecChroma(next[x], center.W, luminance, gate, ref chromaSum, ref samples);
                }
                var rgb = originalRgb + (chromaSum / samples - chromaCenter) * chroma + Vector3.One * correction;
                if (rgb == originalRgb) continue;
                pixels[y * width + x] = new Vector4(rgb.X, rgb.Y, rgb.Z, center.W);
                changed = true;
            }
            (previous, row, next) = (row, next, previous);
        }
        return changed;
    }

    private static float RingCorrection(Vector4 center, Vector4 a, Vector4 b, float luminance, float gate)
    {
        if (Math.Abs(center.W - a.W) > .03f || Math.Abs(center.W - b.W) > .03f) return 0;
        float low = Math.Min(CodecLuma(a), CodecLuma(b)), high = Math.Max(CodecLuma(a), CodecLuma(b));
        float delta = Mathf.Clamp(luminance, low, high) - luminance;
        // Isolated points on a flat area and larger edge detail are outside the halo model.
        return high - low > gate * .2f && Math.Abs(delta) < gate ? delta : 0;
    }

    private static void AccumulateCodecChroma(Vector4 pixel, float alpha, float luminance, float gate, ref Vector3 sum, ref float weight)
    {
        float value = CodecLuma(pixel);
        float distance = Math.Abs(value - luminance);
        if (!float.IsFinite(distance) || Math.Abs(pixel.W - alpha) > .03f || distance >= gate) return;
        float contribution = 1 - Mathf.SmoothStep(0, gate, distance);
        sum += (new Vector3(pixel.X, pixel.Y, pixel.Z) - Vector3.One * value) * contribution;
        weight += contribution;
    }

    private static float CodecLuma(Vector4 pixel) => .2126f * pixel.X + .7152f * pixel.Y + .0722f * pixel.Z;
}
