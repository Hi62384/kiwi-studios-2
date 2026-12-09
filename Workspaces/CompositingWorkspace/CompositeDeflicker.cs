using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private static readonly int[][] DeflickerWeights = { new[] { 2, 1 }, new[] { 6, 4, 1 }, new[] { 20, 15, 6, 1 } };
    private static readonly Vector3 ExposureLuminance = new(.2126f, .7152f, .0722f);

    internal CompositeBuffer? Deflicker(Resource document, Resource graph, double time, Settings settings,
        Func<double, CompositeBuffer?> sample, Image? mask, Image? referenceMask, Image? protect = null,
        bool maskPremultiplied = false, bool referencePremultiplied = false, bool protectPremultiplied = false)
    {
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0) return Fail("Deflicker needs a valid frame rate.");
        var (start, end, layer) = TemporalClipBounds(document, graph, time, settings);
        int radius = Math.Clamp(Value(settings, "radius", 2).AsInt32(), 1, _temporalDepth == 0 ? 3 : 1);
        if (DraftTemporal(document)) radius = 1;
        float Setting(string key,float fallback,float minimum,float maximum)
        {float value=Value(settings,key,fallback).AsSingle();return float.IsFinite(value)?Math.Clamp(value,minimum,maximum):fallback;}
        float strength = Setting("strength",1,0,1);
        float colorStrength = Setting("color_strength",0,0,1);
        float maxStops = Setting("max_stops",.85f,.05f,3);
        float minimum = Setting("min_stops",0,0,.25f);
        float cut = Setting("cut_sensitivity",.22f,.02f,1);
        int directionMode=Math.Clamp(Value(settings,"temporal_direction",0).AsInt32(),0,2);
        var weights = DeflickerWeights[radius - 1];
        if (protect?.IsEmpty() == true) protect = null;

        _temporalDepth++;
        try
        {
            var reference = sample(time);
            if (reference?.image is not { } frame || (strength == 0 && colorStrength == 0)) return reference;
            var size = frame.GetSize();
            var probeSize = new Vector2I(Math.Min(size.X, 48), Math.Min(size.Y, 48));
            var current = ExposureProbe(reference, probeSize);
            var referenceCoverage = new float[current.Length];
            for (int i = 0; i < referenceCoverage.Length; i++)
            {
                int x = i % probeSize.X, y = i / probeSize.X;
                referenceCoverage[i] = ExposureMask(referenceMask, x, y, probeSize, referencePremultiplied) *
                    (protect == null ? 1 : 1 - ExposureMask(protect, x, y, probeSize, protectPremultiplied));
            }
            var correction = Vector3.Zero;
            int total = weights[0];
            foreach (int direction in new[] { -1, 1 })
            {
                if(directionMode==1&&direction>0 || directionMode==2&&direction<0)continue;
                string lastPath = reference.FootagePath;
                for (int offset = 1; offset <= radius; offset++)
                {
                    double at = TemporalSampleTime(layer, time, direction * offset, fps);
                    if (!double.IsFinite(at) || at < start - .000001 || at > end + .000001) break;
                    at = Math.Clamp(at, start, end);
                    var neighbor = sample(at);
                    if (neighbor?.image is not { } other) return null;
                    if (other.GetSize() != size) break;
                    if (neighbor.FootagePath.Length > 0)
                    {
                        if (lastPath.Length > 0 && !CompositeFootageRelink.SameSource(lastPath, neighbor.FootagePath)) break;
                        lastPath = neighbor.FootagePath;
                    }
                    var candidate = ExposureProbe(neighbor, probeSize);
                    if (!ExposureDelta(current, candidate, referenceCoverage, cut, maxStops, strength, colorStrength, out var stops))
                        break;
                    correction += stops * weights[offset];
                    total += weights[offset];
                }
            }
            if (correction.LengthSquared() < 1e-10f) return reference;
            correction /= total;
            if (minimum > 0)
            {
                float magnitude = correction.Abs().Length() / Mathf.Sqrt(3);
                correction *= Mathf.SmoothStep(minimum, minimum * 2, magnitude);
            }
            var gain = new Vector3(MathF.Pow(2, correction.X), MathF.Pow(2, correction.Y), MathF.Pow(2, correction.Z));
            using var linear = StraightLinearCopy(reference, frame);
            var bytes = TemporalPixels(linear ?? frame);
            var pixels = MemoryMarshal.Cast<byte, float>(bytes);
            var maskPixels = mask is { } && !mask.IsEmpty() ? ReadTemporalCoverage(mask, maskPremultiplied) : null;
            var protection = protect is { } && !protect.IsEmpty() ? ReadTemporalCoverage(protect, protectPremultiplied) : null;
            var maskSize = mask?.GetSize() ?? Vector2I.Zero;
            var protectSize = protect?.GetSize() ?? Vector2I.Zero;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 3] <= 0) continue;
                int pixel = i / 4;
                float blend = (maskPixels == null ? 1 : ReadCoverage(maskPixels, maskSize, pixel)) *
                    (protection == null ? 1 : 1 - ReadCoverage(protection, protectSize, pixel));
                pixels[i] *= Mathf.Lerp(1, gain.X, blend);
                pixels[i + 1] *= Mathf.Lerp(1, gain.Y, blend);
                pixels[i + 2] *= Mathf.Lerp(1, gain.Z, blend);
            }
            var result = ProcessStraightColor(reference, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes),
                "deflicker:" + reference.source_identity);
            result.color_space = "linear_srgb";
            result.InputInterpretation = $"Deflicker correction · {correction.Dot(ExposureLuminance):+0.00;-0.00;0.00} stops";
            return result;

            float ReadCoverage(float[] coverage, Vector2I extent, int pixel)
            {
                return SampleTemporalCoverage(coverage,extent,pixel%size.X,pixel/size.X,size);
            }
        }
        finally { _temporalDepth--; }
    }

    private static Color[] ExposureProbe(CompositeBuffer buffer, Vector2I size)
    {
        var frame = buffer.image!;
        var values = new Color[size.X * size.Y];
        bool srgb = buffer.color_space == "srgb";
        bool associated = buffer.alpha_association == "premultiplied";
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            var color = frame.GetPixel((int)((x + .5) * frame.GetWidth() / size.X), (int)((y + .5) * frame.GetHeight() / size.Y));
            if (associated)
            {
                float inverse = color.A > 1e-6f ? 1 / color.A : 0;
                color = new Color(color.R * inverse, color.G * inverse, color.B * inverse, color.A);
            }
            if (srgb) color = color.SrgbToLinear();
            if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A))
                color = Colors.Transparent;
            values[y * size.X + x] = color;
        }
        return values;
    }

    private static float ExposureMask(Image? mask, int x, int y, Vector2I size, bool premultiplied)
    {
        if (mask == null || mask.IsEmpty()) return 1;
        return ExposureCoverage(mask.GetPixel((int)((x + .5) * mask.GetWidth() / size.X), (int)((y + .5) * mask.GetHeight() / size.Y)), premultiplied);
    }

    private static float ExposureCoverage(Color color, bool premultiplied)
    {
        float coverage = color.Luminance * (premultiplied ? 1 : color.A);
        return float.IsFinite(coverage) ? Mathf.Clamp(coverage, 0, 1) : 0;
    }

    private static bool ExposureDelta(Color[] current, Color[] candidate, float[] coverage, float cut, float maxStops,
        float strength, float colorStrength, out Vector3 stops)
    {
        var before = Vector3.Zero;
        var after = Vector3.Zero;
        float total = 0;
        stops = Vector3.Zero;
        for (int i = 0; i < current.Length; i++)
        {
            float weight = coverage[i] * Mathf.Clamp(Math.Min(current[i].A, candidate[i].A), 0, 1);
            before += ExposureRgb(current[i]) * weight;
            after += ExposureRgb(candidate[i]) * weight;
            total += weight;
        }
        float beforeY = before.Dot(ExposureLuminance), afterY = after.Dot(ExposureLuminance);
        if (total < Math.Min(3, current.Length) * .25f || Math.Min(beforeY, afterY) <= total * .001f) return false;
        float exposure = MathF.Log2(afterY / beforeY);
        if (!float.IsFinite(exposure) || Math.Abs(exposure) > maxStops) return false;
        float scale = afterY / beforeY;
        var channelScale = new Vector3(
            SafeChannelGain(before.X, after.X, total, scale),
            SafeChannelGain(before.Y, after.Y, total, scale),
            SafeChannelGain(before.Z, after.Z, total, scale));
        float residual = 0;
        for (int i = 0; i < current.Length; i++)
        {
            float weight = coverage[i] * Mathf.Clamp(Math.Min(current[i].A, candidate[i].A), 0, 1);
            var predicted = ExposureRgb(current[i]) * (colorStrength > 0 ? channelScale : Vector3.One * scale);
            var difference = (predicted - ExposureRgb(candidate[i])).Abs();
            residual += weight * (difference.X + difference.Y + difference.Z) / 3;
        }
        if (residual / Math.Max(total * .04f, afterY) > cut) return false;
        stops = Vector3.One * (exposure * strength) + new Vector3(
            Mathf.Clamp(MathF.Log2(channelScale.X) - exposure, -maxStops, maxStops),
            Mathf.Clamp(MathF.Log2(channelScale.Y) - exposure, -maxStops, maxStops),
            Mathf.Clamp(MathF.Log2(channelScale.Z) - exposure, -maxStops, maxStops)) * colorStrength;
        return true;
    }

    private static Vector3 ExposureRgb(Color pixel) =>
        new(Math.Max(0, pixel.R), Math.Max(0, pixel.G), Math.Max(0, pixel.B));

    private static float SafeChannelGain(float before, float after, float weight, float fallback) =>
        Math.Min(before, after) > weight * .001f ? after / before : fallback;
}
