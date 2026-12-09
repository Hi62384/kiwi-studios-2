using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeMatteNodes
{
    internal const string Combine = "Matte Combine", Refine = "Matte Refine", Transform = "Matte Transform";
    internal static readonly string[] Names = [Combine, Refine, Transform];
    internal static readonly string[] Operations =
        ["Union (maximum)", "Intersect (minimum)", "Subtract (linear)", "Multiply", "Add", "Replace with B", "Exclude", "Subtract (alpha erase)", "Alpha over"];
    internal static readonly string[] Channels = ["Alpha", "Luminance × alpha", "Red × alpha", "Green × alpha", "Blue × alpha"];
    internal static readonly string[] Refinements = ["Invert", "Feather", "Expand", "Contract", "Clamp Range", "Levels", "Smooth Levels", "Edge Contrast", "Remove Speckles"];
    internal static bool Contains(string kind) => kind is Combine or Refine or Transform;
    internal static string[] Inputs(string kind) => kind == Combine ? ["mask", "matte_b"] : ["mask"];
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? EvaluateMatteNode(string kind, Settings settings, Func<string, CompositeBuffer?> input)
    {
        var source = input("mask");
        if (source?.image is not { } frame || frame.IsEmpty()) return null;
        var size = frame.GetSize();
        var values = ReadTemporalCoverage(frame, source.alpha_association == "premultiplied");
        if (kind == CompositeMatteNodes.Combine)
        {
            var second = input("matte_b");
            if (second?.image is not { } otherFrame || !AlignedRaster(source, second))
                return Fail("Matte Combine needs matching matte dimensions and coordinates.");
            var other = ReadTemporalCoverage(otherFrame, second.alpha_association == "premultiplied");
            int op = Value(settings, "operation", 0).AsInt32();
            bool invertA = Value(settings, "invert_a", false).AsBool();
            bool invertB = Value(settings, "invert_b", false).AsBool();
            float mix = Coverage(Value(settings, "mix", 1f).AsSingle());
            for (int i = 0; i < values.Length; i++)
            {
                float a = invertA ? 1 - values[i] : values[i];
                float b = invertB ? 1 - other[i] : other[i];
                float combined = op switch
                {
                    1 => Math.Min(a, b),
                    2 => Math.Max(0, a - b),
                    3 => a * b,
                    4 => Math.Min(1, a + b),
                    5 => b,
                    6 => a * (1 - b) + b * (1 - a),
                    7 => a * (1 - b),
                    8 => a + (1 - a) * b,
                    _ => Math.Max(a, b)
                };
                values[i] = Mathf.Lerp(a, combined, mix);
            }
        }
        else if (kind == CompositeMatteNodes.Transform)
        {
            var shift = new Vector2(Value(settings, "offset_x", 0f).AsSingle(), Value(settings, "offset_y", 0f).AsSingle());
            var scale = new Vector2(Value(settings, "scale_x", 1f).AsSingle(), Value(settings, "scale_y", 1f).AsSingle());
            var anchor = new Vector2(Value(settings, "pivot_x", .5f).AsSingle(), Value(settings, "pivot_y", .5f).AsSingle());
            float angle = Mathf.DegToRad(Value(settings, "rotation", 0f).AsSingle());
            if (!shift.IsFinite() || !scale.IsFinite() || !anchor.IsFinite() || !float.IsFinite(angle) ||
                Math.Abs(scale.X) < 1e-5f || Math.Abs(scale.Y) < 1e-5f)
                return Fail("Matte Transform needs finite settings and nonzero scale.");
            var pivot = (Vector2)size * anchor;
            if (!pivot.IsFinite()) return Fail("Matte Transform pivot is outside the supported range.");
            var pose = new Transform2D(angle, pivot + shift);
            pose.X *= scale.X;
            pose.Y *= scale.Y;
            var inverse = pose.AffineInverse();
            var transformed = new float[values.Length];
            bool extendEdges = Value(settings, "extend_edges", false).AsBool();
            bool nearest = Value(settings, "sampling", 0).AsInt32() == 1;
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                var local = inverse * (new Vector2(x, y) + Vector2.One * .5f) + pivot - Vector2.One * .5f;
                if (!local.IsFinite()) continue;
                if (extendEdges) local = local.Clamp(Vector2.Zero, (Vector2)size - Vector2.One);
                else if (local.X <= -1 || local.Y <= -1 || local.X >= size.X || local.Y >= size.Y) continue;
                if (nearest)
                {
                    transformed[y * size.X + x] = MatteAt(values, size, Mathf.FloorToInt(local.X + .5f), Mathf.FloorToInt(local.Y + .5f));
                    continue;
                }
                int x0 = Mathf.FloorToInt(local.X), y0 = Mathf.FloorToInt(local.Y);
                float top = Mathf.Lerp(MatteAt(values, size, x0, y0), MatteAt(values, size, x0 + 1, y0), local.X - x0);
                float bottom = Mathf.Lerp(MatteAt(values, size, x0, y0 + 1), MatteAt(values, size, x0 + 1, y0 + 1), local.X - x0);
                transformed[y * size.X + x] = Mathf.Lerp(top, bottom, local.Y - y0);
            }
            values = transformed;
        }
        else
        {
            int op = Value(settings, "operation", 0).AsInt32();
            if (op is >= 1 and <= 3)
            {
                int radius = Math.Clamp(Value(settings, "radius", 4).AsInt32(), 0, 128);
                if (radius > 0)
                {
                    bool preserveEdges = Value(settings, "preserve_edges", false).AsBool();
                    // Repeated smaller box filters approximate a smoother
                    // Gaussian feather without changing existing projects.
                    int passes = op == 1 ? Math.Clamp(Value(settings, "feather_passes", 1).AsInt32(), 1, 3) : 1;
                    int passRadius = Math.Max(1, (int)Math.Round(radius / Math.Sqrt(passes)));
                    var scratch = new float[values.Length];
                    for (int pass = 0; pass < passes; pass++)
                        FilterMatte(values, size, passRadius, op, normalizeEdges: preserveEdges, scratch: scratch);
                }
            }
            else if (op == 7)
            {
                float contrast = Value(settings, "edge_contrast", 1f).AsSingle();
                float center = Value(settings, "edge_center", .5f).AsSingle();
                contrast = float.IsFinite(contrast) ? Math.Clamp(contrast, .05f, 20) : 1;
                center = float.IsFinite(center) ? Math.Clamp(center, .005f, .995f) : .5f;
                for (int i = 0; i < values.Length; i++)
                {
                    float value = Math.Clamp(values[i], 0, 1);
                    values[i] = value < center
                        ? center * Mathf.Pow(value / center, contrast)
                        : 1 - (1 - center) * Mathf.Pow((1 - value) / (1 - center), contrast);
                }
            }
            else if (op == 8)
            {
                int passes = Math.Clamp(Value(settings, "speckle_passes", 1).AsInt32(), 1, 5);
                float strength = Value(settings, "speckle_strength", 1f).AsSingle();
                float threshold = Value(settings, "speckle_threshold", 0f).AsSingle();
                strength = float.IsFinite(strength) ? Math.Clamp(strength, 0, 1) : 1;
                threshold = float.IsFinite(threshold) ? Math.Clamp(threshold, 0, 1) : 0;
                if (strength > 0 && threshold < 1)
                {
                    var filtered = new float[values.Length];
                    var window = new float[9];
                    for (int pass = 0; pass < passes; pass++)
                    {
                        for (int y = 0; y < size.Y; y++)
                        for (int x = 0; x < size.X; x++)
                        {
                            int count = 0;
                            for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int sx = Math.Clamp(x + dx, 0, size.X - 1);
                                int sy = Math.Clamp(y + dy, 0, size.Y - 1);
                                float value = values[sy * size.X + sx];
                                int at = count++;
                                while (at > 0 && window[at - 1] > value) { window[at] = window[at - 1]; at--; }
                                window[at] = value;
                            }
                            int pixel = y * size.X + x;
                            float original = values[pixel];
                            filtered[pixel] = Math.Abs(window[4] - original) > threshold
                                ? Mathf.Lerp(original, window[4], strength) : original;
                        }
                        (values, filtered) = (filtered, values);
                    }
                }
            }
            else
            {
                float floor = Coverage(Value(settings, "black", 0f).AsSingle());
                float ceil = Coverage(Value(settings, "white", 1f).AsSingle());
                float low = Math.Min(floor, ceil), high = Math.Max(floor, ceil);
                float gamma = Value(settings, "gamma", 1f).AsSingle();
                gamma = float.IsFinite(gamma) ? Math.Clamp(gamma, .05f, 20f) : 1f;
                float exponent = 1f / gamma;
                bool adjustGamma = !Mathf.IsEqualApprox(gamma, 1f);
                for (int i = 0; i < values.Length; i++)
                {
                    if (op == 4) values[i] = Math.Clamp(values[i], low, high);
                    else if (op is 5 or 6)
                    {
                        float level = high - low < 1e-6f ? (values[i] >= high ? 1 : 0) : Math.Clamp((values[i] - low) / (high - low), 0, 1);
                        if (adjustGamma) level = Mathf.Pow(level, exponent);
                        values[i] = op == 6 ? level * level * (3 - 2 * level) : level;
                    }
                    else values[i] = 1 - values[i];
                }
            }
        }

        var bytes = new byte[checked(values.Length * 16)];
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int i = 0; i < values.Length; i++)
        {
            float coverage = Coverage(values[i]);
            pixels[i] = new Vector4(coverage, coverage, coverage, 1);
        }
        return ChannelResult(source, size, bytes, "mask_coverage");
    }

    private CompositeBuffer ReadImageMatte(CompositeBuffer source, Resource document, double time, bool match, int channel)
    {
        var image = source.image!;
        var size = match ? image.GetSize() : Canvas(document);
        var matte = _pixels.ExtractMatte(image, size.X, size.Y, channel,
            source.color_space == "srgb", source.alpha_association == "premultiplied");
        var result = Buffer(matte, time, "alpha:" + source.source_identity, document);
        result.channel_layout = "mask_coverage";
        if (match)
        {
            result.coordinate_domain = source.coordinate_domain;
            result.pixel_aspect_ratio = source.pixel_aspect_ratio;
            result.FootagePath = source.FootagePath;
            result.FootageTime = source.FootageTime;
        }
        return result;
    }

    private static float MatteAt(float[] values, Vector2I size, int x, int y) =>
        (uint)x < (uint)size.X && (uint)y < (uint)size.Y ? values[y * size.X + x] : 0;

    internal static void FilterMatte(float[] values, Vector2I size, int radius, int operation, bool normalizeEdges = false,
        float preserveDetail = 0, float[]? scratch = null)
    {
        // Both passes are linear in raster size. Pixels outside the raster have zero coverage.
        var horizontal = scratch is { Length: var length } && length == values.Length && !ReferenceEquals(scratch, values)
            ? scratch : new float[values.Length];
        var queue = operation == 1 ? Array.Empty<int>() : new int[Math.Max(size.X, size.Y)];
        for (int y = 0; y < size.Y; y++)
            FilterLine(values, horizontal, y * size.X, 1, size.X, radius, operation, queue, normalizeEdges);
        for (int x = 0; x < size.X; x++)
            FilterLine(horizontal, values, x, size.X, size.Y, radius, operation, queue, normalizeEdges, preserveDetail);
    }

    private static void FilterLine(float[] input, float[] output, int first, int stride, int length,
        int radius, int operation, int[] queue, bool normalizeEdges, float preserveDetail = 0)
    {
        if (operation == 1)
        {
            double sum = 0;
            for (int i = 0; i < Math.Min(radius, length); i++) sum += input[first + i * stride];
            float inverseWidth = 1f / (2 * radius + 1);
            for (int i = 0; i < length; i++)
            {
                int add = i + radius, remove = i - radius - 1;
                if (add < length) sum += input[first + add * stride];
                if (remove >= 0) sum -= input[first + remove * stride];
                int pixel = first + i * stride;
                float filtered = normalizeEdges
                    ? (float)(sum / (Math.Min(i + radius, length - 1) - Math.Max(i - radius, 0) + 1))
                    : (float)(sum * inverseWidth);
                if (preserveDetail > 0)
                {
                    float original = output[pixel];
                    float detail = Mathf.SmoothStep(.025f, .3f, Math.Abs(filtered - original));
                    filtered = Mathf.Lerp(filtered, original, detail * preserveDetail);
                }
                output[pixel] = filtered;
            }
            return;
        }

        bool expand = operation == 2;
        int head = 0, tail = 0, next = 0;
        for (int i = 0; i < length; i++)
        {
            int end = Math.Min(i + radius, length - 1);
            while (next <= end)
            {
                float value = input[first + next * stride];
                while (tail > head)
                {
                    float previous = input[first + queue[tail - 1] * stride];
                    if (expand ? previous > value : previous < value) break;
                    tail--;
                }
                queue[tail++] = next++;
            }
            while (tail > head && queue[head] < i - radius) head++;
            output[first + i * stride] = !normalizeEdges && !expand && (i < radius || i + radius >= length)
                ? 0 : input[first + queue[head] * stride];
        }
    }
}
