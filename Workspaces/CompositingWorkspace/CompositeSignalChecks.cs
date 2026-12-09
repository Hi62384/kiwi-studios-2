using Godot;
using System;
using System.Collections.Generic;

internal static class CompositeSignalChecks
{
    private const float Tolerance = .001f;
    private const int SamplesPerAxis = 64;

    internal static string Describe(CompositeBuffer? buffer, Resource document)
    {
        if (buffer?.image is not { } image || image.IsEmpty()) return "No output to check.";
        if (buffer.channel_layout == "depth") return Depth(buffer, image);
        if (buffer.color_space == "data" || buffer.channel_layout != "RGBA")
            return $"Color checks are unavailable for {buffer.channel_layout}.";

        int count = 0, visible = 0, opaque = 0, partial = 0, invalid = 0, hdr = 0, clipped = 0, hidden = 0;
        bool premultiplied = buffer.alpha_association == "premultiplied";
        bool encoded = buffer.color_space == "srgb";
        using var output = document.Get("output_color_settings").AsGodotDictionary();
        string mode = output.GetValueOrDefault("view_tone_map", "Clip").AsString();
        float stops = output.GetValueOrDefault("view_exposure", 0f).AsSingle();
        float exposure = float.IsFinite(stops) ? MathF.Pow(2, Math.Clamp(stops, -12, 12)) : 1;
        foreach (var point in Grid(image.GetSize()))
        {
            count++;
            var color = image.GetPixelv(point);
            var rgb = new Vector3(color.R, color.G, color.B);
            float alpha = color.A;
            if (!rgb.IsFinite() || !float.IsFinite(alpha) || alpha < -Tolerance || alpha > 1 + Tolerance)
            {
                invalid++;
                continue;
            }
            if (alpha <= Tolerance)
            {
                if (rgb.LengthSquared() > Tolerance * Tolerance) hidden++;
                continue;
            }
            visible++;
            if (alpha >= 1 - Tolerance) opaque++;
            else partial++;
            if (premultiplied) rgb /= alpha;
            if (encoded) rgb = CompositeInputColor.ToLinear(rgb, CompositeInputColor.Profile.Srgb);
            if (Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z)) > 1 + Tolerance) hdr++;
            var exposed = rgb * exposure;
            exposed *= CompositeOutputColor.SdrToneScale(new Color(exposed.X, exposed.Y, exposed.Z).Luminance, mode);
            if (!exposed.IsFinite() || Math.Min(exposed.X, Math.Min(exposed.Y, exposed.Z)) < -Tolerance ||
                Math.Max(exposed.X, Math.Max(exposed.Y, exposed.Z)) > 1 + Tolerance)
                clipped++;
        }

        string coverage = invalid == count ? "No valid samples" : invalid == 0 && visible == 0 ? "Transparent" : opaque == count ? "Fully opaque" :
            $"{count - visible - invalid:N0} clear · {partial:N0} translucent · {opaque:N0} opaque";
        var lines = new List<string>
        {
            $"{coverage} · {count:N0} samples",
            $"{buffer.color_space} · {buffer.alpha_association} alpha · {hdr:N0} above reference white · {clipped:N0} clipped by viewer"
        };
        if (invalid > 0) lines.Add($"{invalid:N0} samples contain nonfinite color or invalid alpha.");
        if (hidden > 0)
            lines.Add(premultiplied
                ? $"{hidden:N0} near-transparent samples carry color with premultiplied metadata."
                : $"{hidden:N0} transparent samples retain RGB for straight alpha.");
        if (encoded && premultiplied) lines.Add("This output carries display-encoded RGB with associated alpha. Check the input interpretation.");
        if (buffer.InputInterpretation.Length > 0) lines.Add(buffer.InputInterpretation);
        return string.Join("\n", lines);
    }

    private static string Depth(CompositeBuffer buffer, Image image)
    {
        var mask = buffer.validity;
        bool maskMatches = mask != null && mask.GetSize() == image.GetSize();
        int covered = 0, invalid = 0, uncovered = 0;
        foreach (var point in Grid(image.GetSize()))
        {
            float depth = image.GetPixelv(point).R;
            float weight = maskMatches ? mask!.GetPixelv(point).R : depth > 0 ? 1 : 0;
            if (!float.IsFinite(weight) || weight < -Tolerance || weight > 1 + Tolerance ||
                !float.IsFinite(depth) || weight > Tolerance && buffer.depth_units == "meters" && depth <= 0)
                invalid++;
            else if (weight > Tolerance) covered++;
            else uncovered++;
        }
        return $"{buffer.depth_convention} · {buffer.depth_units} · {covered:N0} covered / {uncovered:N0} uncovered / {invalid:N0} invalid samples\n" +
            (mask == null ? "Coverage inferred from positive depth." : maskMatches ? "Coverage from the depth validity mask." :
                "The validity mask dimensions differ from the depth image. Coverage inferred from positive depth.");
    }

    private static IEnumerable<Vector2I> Grid(Vector2I size)
    {
        int columns = Math.Min(size.X, SamplesPerAxis), rows = Math.Min(size.Y, SamplesPerAxis);
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
            yield return new Vector2I((2 * x + 1) * size.X / (2 * columns), (2 * y + 1) * size.Y / (2 * rows));
    }
}
