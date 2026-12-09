using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? SpatialDenoise(CompositeBuffer source, Settings settings, Image? mask, bool draft, bool maskPremultiplied = false)
    {
        if (source.image is not { } frame || frame.IsEmpty()) return null;
        float Setting(string key,float fallback,float minimum,float maximum)
        {float value=Value(settings,key,fallback).AsSingle();return float.IsFinite(value)?Math.Clamp(value,minimum,maximum):fallback;}
        float lumaMix = Setting("luma_strength",.65f,0,1);
        float chromaMix = Setting("chroma_strength",.85f,0,1);
        float amount = Setting("strength",1,0,1);
        float detail = Setting("detail",0,0,1);
        if (amount <= 0 || lumaMix <= 0 && chromaMix <= 0) return source;
        float threshold = Setting("edge_threshold",.09f,.005f,.5f);
        bool invertMask=Value(settings,"invert_mask",false).AsBool();
        var coverage = mask is { } && !mask.IsEmpty() ? ReadTemporalCoverage(mask, maskPremultiplied) : null;
        if(coverage!=null&&!Array.Exists(coverage,value=>invertMask?value<1:value>0))return source;
        int radius = Math.Clamp(Value(settings, "radius", 2).AsInt32(), 1, draft ? 2 : 6);
        Span<float> window = stackalloc float[radius + 1];
        float sigma = Math.Max(1, radius * .65f);
        for (int offset = 0; offset <= radius; offset++)
            window[offset] = MathF.Exp(-.5f * offset * offset / (sigma * sigma));

        using var linear = StraightLinearCopy(source, frame);
        var bytes = TemporalPixels(linear ?? frame);
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        int width = frame.GetWidth(), height = frame.GetHeight();
        int rows = Math.Min(height, radius * 2 + 1);
        var scratch = new Vector4[rows * width];
        var guide = new float[width * height];
        for (int i = 0; i < guide.Length; i++)
        {
            float light = Math.Max(0, SpatialLuma(pixels[i]));
            guide[i] = float.IsFinite(light) ? MathF.Sqrt(light / (1 + light)) : float.NaN;
        }
        var maskSize = coverage == null ? Vector2I.Zero : mask!.GetSize();
        int loaded = 0;
        for (int y = 0; y < height; y++)
        {
            while (loaded < height && loaded <= y + radius)
            {
                int scratchRow = loaded % rows * width, sourceRow = loaded * width;
                for (int x = 0; x < width; x++)
                    scratch[scratchRow + x] = GuidedSample(pixels, guide, sourceRow + x, sourceRow + x,
                        x, width, 1, window, threshold, wrap: false);
                loaded++;
            }
            for (int x = 0; x < width; x++)
            {
                int pixel = y * width + x, scratchPixel = y % rows * width + x;
                var original = pixels[pixel];
                if (original.W <= .005f || !original.IsFinite()) continue;
                float strength = amount;
                if (coverage != null)
                {
                    float selection=SampleTemporalCoverage(coverage,maskSize,x,y,new Vector2I(width,height));
                    strength *= invertMask?1-selection:selection;
                    if (strength <= 0) continue;
                }
                var filtered = GuidedSample(scratch, guide, scratchPixel, pixel, y, height, width, window, threshold, wrap: true);
                float luminance = lumaMix;
                if (detail > 0)
                {
                    var horizontal = guide[y * width + Math.Max(0, x - 1)] - guide[y * width + Math.Min(width - 1, x + 1)];
                    var vertical = guide[Math.Max(0, y - 1) * width + x] - guide[Math.Min(height - 1, y + 1) * width + x];
                    float gradient = Math.Max(Math.Abs(horizontal), Math.Abs(vertical));
                    if (float.IsFinite(gradient))
                        luminance *= 1 - detail * Mathf.SmoothStep(threshold * .25f, threshold, gradient);
                }
                float light = (SpatialLuma(filtered) - SpatialLuma(original)) * (luminance - chromaMix);
                pixels[pixel] = new Vector4(
                    original.X + strength * ((filtered.X - original.X) * chromaMix + light),
                    original.Y + strength * ((filtered.Y - original.Y) * chromaMix + light),
                    original.Z + strength * ((filtered.Z - original.Z) * chromaMix + light),
                    original.W);
            }
        }
        var result = ProcessStraightColor(source, Image.CreateFromData(width, height, false, Image.Format.Rgbaf, bytes),
            "spatial-denoise:" + source.source_identity);
        result.color_space = "linear_srgb";
        return result;
    }

    private static Vector4 GuidedSample(ReadOnlySpan<Vector4> input, ReadOnlySpan<float> guide, int pixel, int guidePixel,
        int axis, int extent, int stride, ReadOnlySpan<float> kernel, float threshold, bool wrap)
    {
        var center = input[pixel];
        float light = guide[guidePixel];
        if (center.W <= .005f || !center.IsFinite() || !float.IsFinite(light)) return center;
        int radius = kernel.Length - 1;
        float total = 1;
        var value = new Vector3(center.X, center.Y, center.Z);
        for (int offset = Math.Max(-radius, -axis); offset <= Math.Min(radius, extent - axis - 1); offset++)
        {
            if (offset == 0) continue;
            int neighbor = pixel + offset * stride;
            if (wrap)
            {
                if (neighbor < 0) neighbor += input.Length;
                else if (neighbor >= input.Length) neighbor -= input.Length;
            }
            var sample = input[neighbor];
            if (sample.W <= .005f || Math.Abs(center.W - sample.W) > .12f || !sample.IsFinite()) continue;
            float distance = Math.Abs(light - guide[guidePixel + offset * stride]) / threshold;
            if (!float.IsFinite(distance) || distance >= 1) continue;
            float agreement = 1 - distance * distance;
            float weight = kernel[Math.Abs(offset)] * agreement * agreement;
            total += weight;
            value += new Vector3(sample.X, sample.Y, sample.Z) * weight;
        }
        value /= total;
        return new Vector4(value.X, value.Y, value.Z, center.W);
    }

    private static float SpatialLuma(Vector4 pixel) => .2126f * pixel.X + .7152f * pixel.Y + .0722f * pixel.Z;
}
