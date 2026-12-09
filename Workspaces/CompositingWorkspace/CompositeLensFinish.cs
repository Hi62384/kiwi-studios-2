using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer Vignette(CompositeBuffer source, Settings settings)
    {
        float strength = Math.Clamp(Value(settings, "strength", .4f).AsSingle(), 0, 1);
        if (!(strength > 0)) return source;
        float radius = Math.Clamp(Value(settings, "radius", .55f).AsSingle(), 0, 2);
        float feather = Math.Clamp(Value(settings, "feather", .55f).AsSingle(), .001f, 2);
        float roundness = Math.Clamp(Value(settings, "roundness", 0f).AsSingle(), 0, 1);
        var center = LensCenter(settings);
        using var original = _pixels.normalize(source.image!, source.color_space == "srgb", source.alpha_association == "premultiplied");
        byte[] bytes = original.GetData();
        var pixels = MemoryMarshal.Cast<byte, float>(bytes);
        int width = original.GetWidth(), height = original.GetHeight();
        var scale = new Vector2(2, 2).Lerp(new Vector2(width, height) * (2f / Math.Min(width, height)), roundness);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            if (pixels[index + 3] <= 0) continue;
            var offset = (new Vector2((x + .5f) / width, (y + .5f) / height) - center) * scale;
            float exposure = 1 - strength * Mathf.SmoothStep(radius, radius + feather, offset.Length());
            pixels[index] *= exposure;
            pixels[index + 1] *= exposure;
            pixels[index + 2] *= exposure;
        }
        var result = ProcessStraightColor(source, Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes), "vignette:" + source.source_identity);
        result.color_space = "linear_srgb";
        return result;
    }

    private static Vector2 LensCenter(Settings settings)
    {
        var center = new Vector2(Value(settings, "center_x", .5f).AsSingle(), Value(settings, "center_y", .5f).AsSingle());
        return center.IsFinite() ? center.Clamp(Vector2.Zero, Vector2.One) : new Vector2(.5f, .5f);
    }

    private CompositeBuffer ColorFringing(CompositeBuffer source, Settings settings)
    {
        float shift = Math.Clamp(Value(settings, "shift", 1.5f).AsSingle(), -30, 30);
        if (!float.IsFinite(shift) || Mathf.IsZeroApprox(shift)) return source;
        var center = LensCenter(settings);
        using var original = _pixels.normalize(source.image!, source.color_space == "srgb", source.alpha_association == "premultiplied");
        byte[] originalBytes = original.GetData(), bytes = (byte[])originalBytes.Clone();
        var input = MemoryMarshal.Cast<byte, float>(originalBytes);
        var result = MemoryMarshal.Cast<byte, float>(bytes);
        int width = original.GetWidth(), height = original.GetHeight();
        var opticalCenter = center * new Vector2(width, height) - Vector2.One / 2;
        float scale = shift * 2 / Math.Max(width, height);
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            if (input[index + 3] <= 0) continue;
            var pixel = new Vector2(x, y);
            var radialShift = (pixel - opticalCenter) * scale;
            result[index] = SampleChannel(input, width, height, pixel + radialShift, 0, input[index]);
            result[index + 2] = SampleChannel(input, width, height, pixel - radialShift, 2, input[index + 2]);
        }
        var output = ProcessStraightColor(source, Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes), "fringe:" + source.source_identity);
        output.color_space = "linear_srgb";
        return output;
    }

    private static float SampleChannel(ReadOnlySpan<float> pixels, int width, int height, Vector2 point, int channel, float fallback)
    {
        point = point.Clamp(Vector2.Zero, new Vector2(width - 1, height - 1));
        int x = (int)point.X, y = (int)point.Y;
        int left = x * 4, right = Math.Min(x + 1, width - 1) * 4;
        int top = y * width * 4, bottom = Math.Min(y + 1, height - 1) * width * 4;
        float dx = point.X - x, dy = point.Y - y;
        float a = (1 - dx) * (1 - dy) * pixels[top + left + 3];
        float b = dx * (1 - dy) * pixels[top + right + 3];
        float c = (1 - dx) * dy * pixels[bottom + left + 3];
        float d = dx * dy * pixels[bottom + right + 3];
        float weight = a + b + c + d;
        return weight <= 1e-6f ? fallback : (a * pixels[top + left + channel] + b * pixels[top + right + channel] +
            c * pixels[bottom + left + channel] + d * pixels[bottom + right + channel]) / weight;
    }
}
