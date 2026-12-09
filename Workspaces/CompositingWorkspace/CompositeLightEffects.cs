using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal CompositeBuffer Glow(CompositeBuffer source, Settings settings)
    {
        float strength = Math.Clamp(Value(settings, "strength", .5f).AsSingle(), 0, 4);
        if (strength <= 0) return source;
        float cutoff = Math.Clamp(Value(settings, "threshold", 1f).AsSingle(), 0, 16);
        float knee = Math.Clamp(Value(settings, "knee", .25f).AsSingle(), .001f, 4);
        int radius = Math.Clamp(Value(settings, "radius", 8).AsInt32(), 1, 32);
        using var original = _pixels.normalize(source.image!, source.color_space == "srgb", source.alpha_association == "premultiplied");
        var bytes = original.GetData();
        byte[] emission = (byte[])bytes.Clone();
        var highlights = MemoryMarshal.Cast<byte, float>(emission);
        for (int i = 0; i < highlights.Length; i += 4)
        {
            float luminance = .2126f * highlights[i] + .7152f * highlights[i + 1] + .0722f * highlights[i + 2];
            highlights[i + 3] *= Mathf.SmoothStep(cutoff, cutoff + knee, luminance);
        }
        var size = original.GetSize();
        using var emitter = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, emission);
        using var spread = _pixels.blur(emitter, radius);
        using var softened = _pixels.blur(spread, Math.Max(1, radius / 2));
        var glow = MemoryMarshal.Cast<byte, float>(softened.GetData());
        var output = MemoryMarshal.Cast<byte, float>(bytes);
        for (int i = 0; i < output.Length; i += 4)
        {
            float alpha = output[i + 3];
            float energy = Math.Max(0, glow[i + 3] * strength);
            if (energy <= .000001f) continue;
            float coverage = alpha + Math.Min(1, energy) * (1 - alpha);
            for (int c = 0; c < 3; c++)
                output[i + c] = (output[i + c] * alpha + glow[i + c] * energy) / Math.Max(.000001f, coverage);
            output[i + 3] = coverage;
        }
        var result = ProcessStraightColor(source, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes),
            "glow:" + source.source_identity);
        result.color_space = "linear_srgb";
        return result;
    }

    internal CompositeBuffer LightWrap(CompositeBuffer foreground, CompositeBuffer backdrop, Settings settings,
        Image? edgeMask = null, float rasterScale = 1, bool maskPremultiplied = false)
    {
        float strength = Coverage(Value(settings, "strength", .5f).AsSingle());
        if (strength <= 0 || foreground.image is not { } subject || backdrop.image is not { } background ||
            subject.IsEmpty() || background.IsEmpty()) return foreground;
        int radius = Math.Clamp(Mathf.RoundToInt(Math.Clamp(Value(settings, "radius", 5).AsInt32(), 1, 32) * rasterScale), 1, 32);
        bool premultiplied = foreground.alpha_association == "premultiplied";
        bool srgb = foreground.color_space == "srgb";
        var extent = subject.GetSize();
        var bytes = TemporalPixels(subject);
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        var edge = new float[checked(extent.X * extent.Y)];
        for (int i = 0; i < edge.Length; i++) edge[i] = Coverage(pixels[i].W);
        FilterMatte(edge, extent, radius, operation: 1, normalizeEdges: true);

        using var plate = _pixels.normalize(background, backdrop.color_space == "srgb",
            backdrop.alpha_association == "premultiplied");
        if (plate.GetSize() != extent) plate.Resize(extent.X, extent.Y, Image.Interpolation.Bilinear);
        using var lightMap = _pixels.blur(plate, radius);
        var light = MemoryMarshal.Cast<byte, Vector4>(lightMap.GetData());
        var mask = edgeMask != null && !edgeMask.IsEmpty() ? ReadTemporalCoverage(edgeMask, maskPremultiplied) : null;
        var maskSize = edgeMask?.GetSize() ?? Vector2I.Zero;
        float influence = Coverage(Value(settings, "background_influence", 1f).AsSingle());
        var tint = Value(settings, "tint", Colors.White).AsColor().SrgbToLinear();
        strength *= Coverage(tint.A);
        var tintRgb = new Vector3(tint.R, tint.G, tint.B);
        bool add = Value(settings, "add_light", false).AsBool();
        for (int y = 0; y < extent.Y; y++)
        {
            int my = mask == null ? 0 : Math.Min(maskSize.Y - 1, (int)((y + .5) * maskSize.Y / extent.Y)) * maskSize.X;
            for (int x = 0; x < extent.X; x++)
            {
                int i = y * extent.X + x;
                var subjectColor = StraightLinear(pixels[i], srgb, premultiplied);
                float weight = Coverage((subjectColor.W - edge[i]) * 2) * strength;
                if (mask != null)
                    weight *= mask[my + Math.Min(maskSize.X - 1, (int)((x + .5) * maskSize.X / extent.X))];
                var backgroundColor = light[i];
                weight *= Mathf.Lerp(1, Coverage(backgroundColor.W), influence);
                if (weight > 0)
                {
                    var lightRgb = tintRgb.Lerp(new Vector3(backgroundColor.X, backgroundColor.Y, backgroundColor.Z) * tintRgb, influence);
                    var foregroundRgb = new Vector3(subjectColor.X, subjectColor.Y, subjectColor.Z);
                    var wrapped = add ? foregroundRgb + lightRgb * weight : foregroundRgb.Lerp(lightRgb, weight);
                    subjectColor.X = wrapped.X;
                    subjectColor.Y = wrapped.Y;
                    subjectColor.Z = wrapped.Z;
                }
                pixels[i] = subjectColor;
            }
        }
        var output = ChannelResult(foreground, extent, bytes, "RGBA");
        output.source_identity = "wrap:" + foreground.source_identity + ":" + backdrop.source_identity;
        return output;
    }
}
