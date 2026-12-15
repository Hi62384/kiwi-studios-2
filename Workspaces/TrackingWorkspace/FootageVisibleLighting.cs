using Godot;
using System;
using System.Runtime.InteropServices;

internal static class FootageVisibleLighting
{
    internal readonly record struct Match(Vector2 Source, Color Tint, double Energy, float Spread);

    // A compact, unusually bright region is a candidate visible emitter.
    // Bright reflections and bright surfaces can produce the same image cue.
    internal static Match? Estimate(byte[] frame, Vector2I size, bool linearHalf, double ambientEnergy)
    {
        int stride = linearHalf ? 8 : 4;
        if (size.X < 16 || size.Y < 16 || (long)size.X * size.Y * stride != frame.LongLength ||
            !double.IsFinite(ambientEnergy) || ambientEnergy <= 0) return null;
        int width = Math.Min(96, size.X), height = Math.Min(96, size.Y);
        Span<float> values = stackalloc float[width * height];
        int usable = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var rgb = Read(x, y);
            if (rgb.IsFinite()) values[usable++] = Luma(rgb);
        }
        if (usable < values.Length * .9) return null;
        values[..usable].Sort();
        float floor = values[usable / 2], high = values[(int)(usable * .995)], peak = values[usable - 1];
        if (floor < .004f || high < .18f || high < floor * 3 || peak > high * 4) return null;

        float threshold = Mathf.Lerp(floor, high, .72f);
        var weightedCenter = Vector2.Zero;
        var weightedSquares = Vector2.Zero;
        var color = Vector3.Zero;
        float total = 0;
        int count = 0, clipped = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var rgb = Read(x, y);
            if (!rgb.IsFinite()) continue;
            float weight = Luma(rgb) - threshold;
            if (weight <= 0) continue;
            var uv = new Vector2((x + .5f) / width, (y + .5f) / height);
            weightedCenter += uv * weight;
            weightedSquares += uv * uv * weight;
            color += rgb * weight;
            total += weight;
            count++;
            if (!linearHalf && Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z)) >= .95f) clipped++;
        }
        if (count < 4 || count > usable * .06 || total <= 0) return null;
        Vector2 source = weightedCenter / total;
        var variance = (weightedSquares / total - source * source).Max(Vector2.Zero);
        float spread = MathF.Sqrt(variance.X + variance.Y);
        if (spread > .065f || source.X is < .02f or > .98f || source.Y is < .02f or > .98f) return null;
        color /= total;
        float maximum = Math.Max(color.X, Math.Max(color.Y, color.Z));
        var tint = Colors.White;
        if (clipped * 4 < count && maximum > 0)
            tint = new Color(color.X / maximum, color.Y / maximum, color.Z / maximum).LinearToSrgb();
        return new Match(source, tint, Math.Clamp(ambientEnergy * (Luma(color) - floor) / floor, 0, 16), spread);

        Vector3 Read(int x, int y)
        {
            int px = (int)((x + .5) * size.X / width), py = (int)((y + .5) * size.Y / height);
            int offset = (py * size.X + px) * stride;
            if (linearHalf)
            {
                var channels = MemoryMarshal.Cast<byte, Half>(frame.AsSpan(offset, 8));
                var rgb = new Vector3((float)channels[0], (float)channels[1], (float)channels[2]);
                return (float)channels[3] >= .95f && rgb.X >= 0 && rgb.Y >= 0 && rgb.Z >= 0
                    ? rgb : new Vector3(float.NaN, 0, 0);
            }
            if (frame[offset + 3] < 242) return new Vector3(float.NaN, 0, 0);
            var c = new Color(frame[offset] / 255f, frame[offset + 1] / 255f, frame[offset + 2] / 255f).SrgbToLinear();
            return new Vector3(c.R, c.G, c.B);
        }
    }

    private static float Luma(Vector3 rgb) => rgb.Dot(new Vector3(.2126f, .7152f, .0722f));
}
