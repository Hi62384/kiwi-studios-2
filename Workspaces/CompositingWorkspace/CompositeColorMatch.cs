using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private readonly record struct ColorStats(Vector3 Mean, Vector3 Spread, double Weight);

    private CompositeBuffer? ColorMatch(CompositeBuffer source, CompositeBuffer reference, Settings settings)
    {
        float strength = Value(settings, "strength", 1f).AsSingle();
        if (!float.IsFinite(strength)) return Fail("Color Match needs a finite strength.");
        strength = Math.Clamp(strength, 0, 1);
        if (strength == 0) return source;
        float toneStrength = Coverage(Value(settings, "tone_strength", 1f).AsSingle());
        float colorStrength = Coverage(Value(settings, "color_strength", 1f).AsSingle());
        if (toneStrength == 0 && colorStrength == 0) return source;
        if (source.image == null || reference.image == null || source.color_space == "data" || reference.color_space == "data")
            return Fail("Color Match needs two color images.");
        using var original = _pixels.normalize(source.image, source.color_space == "srgb", source.alpha_association == "premultiplied");
        using var palette = _pixels.normalize(reference.image, reference.color_space == "srgb", reference.alpha_association == "premultiplied");
        byte[] bytes = original.GetData();
        var values = MemoryMarshal.Cast<byte, float>(bytes);
        var from = MeasureColor(values, original.GetSize());
        var to = MeasureColor(MemoryMarshal.Cast<byte, float>(palette.GetData()), palette.GetSize());
        if (!(to.Weight > 0) || !to.Mean.IsFinite() || !to.Spread.IsFinite())
            return Fail("Color Match found no usable color samples in its reference.");
        if (!(from.Weight > 0)) return source;
        if (!from.Mean.IsFinite() || !from.Spread.IsFinite())
            return Fail("Color Match could not measure the input image.");
        var gain = Vector3.One;
        if (Value(settings, "match_contrast", true).AsBool())
            for (int channel = 0; channel < 3; channel++)
                if (from.Spread[channel] > .001f)
                    gain[channel] = Math.Clamp(to.Spread[channel] / from.Spread[channel], .25f, 4);
        for (int i = 0; i < values.Length; i += 4)
        {
            if (!(values[i + 3] > 0)) continue;
            var color = new Vector3(values[i], values[i + 1], values[i + 2]);
            if (!color.IsFinite()) continue;
            var difference = (color - from.Mean) * gain + to.Mean - color;
            float luminance = difference.Dot(new Vector3(.2126f, .7152f, .0722f));
            var tone = Vector3.One * luminance;
            var matched = color + (tone * toneStrength + (difference - tone) * colorStrength) * strength;
            values[i] = matched.X;
            values[i + 1] = matched.Y;
            values[i + 2] = matched.Z;
        }
        var result = Process(source, Image.CreateFromData(original.GetWidth(), original.GetHeight(), false,
            Image.Format.Rgbaf, bytes), "match:" + source.source_identity + ":" + reference.source_identity);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        return result;
    }

    private static ColorStats MeasureColor(ReadOnlySpan<float> pixels, Vector2I size)
    {
        int columns = Math.Min(64, size.X), rows = Math.Min(64, size.Y);
        Vector3 totals = Vector3.Zero, squares = Vector3.Zero;
        double weight = 0;
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            int pixelX = ((2 * x + 1) * size.X) / (2 * columns);
            int pixelY = ((2 * y + 1) * size.Y) / (2 * rows);
            int i = (pixelX + pixelY * size.X) * 4;
            float alpha = Math.Clamp(pixels[i + 3], 0, 1);
            var rgb = new Vector3(pixels[i], pixels[i + 1], pixels[i + 2]);
            if (!(alpha > .001f) || !rgb.IsFinite()) continue;
            totals += rgb * alpha;
            squares += rgb * rgb * alpha;
            weight += alpha;
        }
        if (!(weight > 0)) return default;
        var mean = totals / (float)weight;
        var variance = squares / (float)weight - mean * mean;
        return new ColorStats(mean, new Vector3(Mathf.Sqrt(Math.Max(0, variance.X)),
            Mathf.Sqrt(Math.Max(0, variance.Y)), Mathf.Sqrt(Math.Max(0, variance.Z))), weight);
    }
}
