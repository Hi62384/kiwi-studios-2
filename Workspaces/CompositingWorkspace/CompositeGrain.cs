using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer Grain(CompositeBuffer source, Settings settings, double time, double frameRate)
    {
        float strength = Math.Clamp(Value(settings, "strength", .08f).AsSingle(), 0, 1);
        if (!(strength > 0)) return source;
        int size = Math.Clamp(Value(settings, "size", 1).AsInt32(), 1, 12);
        float chroma = Math.Clamp(Value(settings, "chroma", 0f).AsSingle(), 0, 1);
        uint baseSeed = unchecked((uint)Value(settings, "seed", 0).AsInt32());
        uint seed = baseSeed;
        float variation = Coverage(Value(settings, "temporal_variation", 1f).AsSingle());
        if (Value(settings, "animate", true).AsBool() && double.IsFinite(time * frameRate))
            seed ^= unchecked((uint)(long)Math.Floor(time * frameRate + 1e-7) * 0x9E3779B9u);

        using var original = _pixels.normalize(source.image!, source.color_space == "srgb", source.alpha_association == "premultiplied");
        byte[] bytes = original.GetData();
        var values = MemoryMarshal.Cast<byte, float>(bytes);
        int width = original.GetWidth(), height = original.GetHeight();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int index = (y * width + x) * 4;
            if (values[index + 3] <= 0) continue;
            float luminance = .2126f * values[index] + .7152f * values[index + 1] + .0722f * values[index + 2];
            float amplitude = MathF.Sqrt(Math.Max(0, luminance) + .015f) * strength;
            float mono = Noise(x, y, 0);
            for (int channel = 0; channel < 3; channel++)
            {
                float noise = chroma > 0
                    ? Mathf.Lerp(mono, Noise(x, y, unchecked((uint)(channel + 1) * 0x85EBCA6Bu)), chroma)
                    : mono;
                values[index + channel] += noise * amplitude;
            }
        }
        var result = Process(source, Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes),
            "grain:" + seed + ":" + source.source_identity);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        return result;

        float Noise(int x, int y, uint offset)
        {
            if (variation <= 0) return SampleGrain(x, y, size, unchecked(baseSeed + offset));
            float animated = SampleGrain(x, y, size, unchecked(seed + offset));
            return variation >= 1 || seed == baseSeed ? animated :
                Mathf.Lerp(SampleGrain(x, y, size, unchecked(baseSeed + offset)), animated, variation);
        }
    }

    private static float SampleGrain(int x, int y, int size, uint seed)
    {
        if (size == 1) return GrainNoise(x, y, seed);
        int column = x / size, row = y / size;
        float fx = (x % size) / (float)size, fy = (y % size) / (float)size;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        return Mathf.Lerp(
            Mathf.Lerp(GrainNoise(column, row, seed), GrainNoise(column + 1, row, seed), fx),
            Mathf.Lerp(GrainNoise(column, row + 1, seed), GrainNoise(column + 1, row + 1, seed), fx), fy);
    }

    private static float GrainNoise(int x, int y, uint seed)
    {
        unchecked
        {
            uint value = (uint)x * 0x1F123BB5u ^ (uint)y * 0x05491333u ^ seed;
            value ^= value >> 16;
            value *= 0x7FEB352Du;
            value ^= value >> 15;
            value *= 0x846CA68Bu;
            value ^= value >> 16;
            return (value >> 8) * (2f / 16777215f) - 1f;
        }
    }
}
