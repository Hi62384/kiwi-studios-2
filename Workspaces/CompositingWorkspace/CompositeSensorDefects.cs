using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? RepairSensorPixels(Resource document, Resource graph, double time, Settings settings,
        Func<double, CompositeBuffer?> sample)
    {
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0) return sample(time);
        float strength = Mathf.Clamp(Value(settings, "strength", 1f).AsSingle(), 0, 1);
        float threshold = Mathf.Clamp(Value(settings, "threshold", .28f).AsSingle(), .02f, 1);
        float stability = Mathf.Clamp(Value(settings, "stability", .035f).AsSingle(), .002f, .15f);
        int distance = Math.Clamp(Value(settings, "distance", 2).AsInt32(), 1, 12);
        bool highlight = Value(settings, "highlight", false).AsBool();
        var (start, end, layer) = TemporalClipBounds(document, graph, time, settings);

        _temporalDepth++;
        try
        {
            var source = sample(time);
            if (source?.image is not { } frame || frame.GetWidth() < 3 || frame.GetHeight() < 3 ||
                (!highlight && strength <= 0)) return source;
            double pastTime = TemporalSampleTime(layer, time, -distance, fps);
            double futureTime = TemporalSampleTime(layer, time, distance, fps);
            if (!double.IsFinite(pastTime) || !double.IsFinite(futureTime) || pastTime < start || futureTime > end) return source;
            using var converted = LinearRepairCopy(source, frame);
            var image = converted ?? frame;
            var size = image.GetSize();
            var bytes = image.GetData();
            var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
            bool hasCandidate = false;
            for (int y = 1; y < size.Y - 1; y++)
            {
            for (int x = 1; x < size.X - 1; x++)
            {
                int index = y * size.X + x;
                if (SensorImpulse(pixels, index, size.X, threshold, out _) == 0) continue;
                hasCandidate = true;
                break;
            }
                if (hasCandidate) break;
            }
            if (!hasCandidate) return source;

            var before = sample(pastTime);
            if (before?.image is not { } priorFrame) return null;
            var after = sample(futureTime);
            if (after?.image is not { } nextFrame) return null;
            if (priorFrame.GetSize() != size || nextFrame.GetSize() != size) return source;
            if (source.FootagePath.Length > 0)
            {
                if (!CompositeFootageRelink.SameSource(before.FootagePath, source.FootagePath) ||
                    !CompositeFootageRelink.SameSource(after.FootagePath, source.FootagePath)) return source;
                if (before.FootageTime == source.FootageTime || after.FootageTime == source.FootageTime ||
                    before.FootageTime == after.FootageTime) return source;
            }
            using var convertedBefore = LinearRepairCopy(before, priorFrame);
            using var convertedAfter = LinearRepairCopy(after, nextFrame);
            var prior = MemoryMarshal.Cast<byte, Vector4>((convertedBefore ?? priorFrame).GetData());
            var next = MemoryMarshal.Cast<byte, Vector4>((convertedAfter ?? nextFrame).GetData());
            byte[]? repairs = null;
            // Rescan rather than storing every candidate: noisy high-resolution
            // footage can otherwise allocate an additional image-sized list.
            for (int y = 1; y < size.Y - 1; y++)
            for (int x = 1; x < size.X - 1; x++)
            {
                int index = y * size.X + x;
                int sign = SensorImpulse(pixels, index, size.X, threshold, out var nearby);
                float value = CodecLuma(pixels[index]);
                float tolerance = stability * Math.Max(1, Math.Abs(value));
                if (sign == 0 || Math.Abs(CodecLuma(prior[index]) - value) > tolerance ||
                    Math.Abs(CodecLuma(next[index]) - value) > tolerance) continue;
                if (SensorImpulse(prior, index, size.X, threshold, out var priorNearby) != sign ||
                    SensorImpulse(next, index, size.X, threshold, out var nextNearby) != sign) continue;
                // Demand changing surroundings, so an ordinary stationary highlight is left alone.
                float a = CodecLuma(priorNearby), b = CodecLuma(nearby), c = CodecLuma(nextNearby);
                if (Math.Max(a, Math.Max(b, c)) - Math.Min(a, Math.Min(b, c)) < threshold * .15f) continue;
                nearby.W = pixels[index].W;
                repairs ??= (byte[])bytes.Clone();
                var edited = MemoryMarshal.Cast<byte, Vector4>(repairs);
                edited[index] = highlight ? new Vector4(1, .12f, .24f, nearby.W) : pixels[index].Lerp(nearby, strength);
            }
            if (repairs == null) return source;
            var output = Process(source, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, repairs),
                "sensor_repair:" + source.source_identity);
            output.color_space = "linear_srgb";
            return output;
        }
        finally { _temporalDepth--; }
    }

    private static int SensorImpulse(ReadOnlySpan<Vector4> pixels, int index, int width, float threshold, out Vector4 mean)
    {
        var center = pixels[index];
        var left = pixels[index - 1];
        var right = pixels[index + 1];
        var top = pixels[index - width];
        var bottom = pixels[index + width];
        mean = (left + right + top + bottom) * .25f;
        if (center.W <= .05f || Math.Abs(center.W - left.W) > .04f || Math.Abs(center.W - right.W) > .04f ||
            Math.Abs(center.W - top.W) > .04f || Math.Abs(center.W - bottom.W) > .04f) return 0;
        float leftY = CodecLuma(left), rightY = CodecLuma(right), topY = CodecLuma(top), bottomY = CodecLuma(bottom);
        float low = Math.Min(Math.Min(leftY, rightY), Math.Min(topY, bottomY));
        float high = Math.Max(Math.Max(leftY, rightY), Math.Max(topY, bottomY));
        float centerY = CodecLuma(center);
        float limit = threshold * Math.Max(1, Math.Abs(CodecLuma(mean)));
        if (!float.IsFinite(low) || !float.IsFinite(high) || !float.IsFinite(centerY) || high - low > limit * .65f) return 0;
        return centerY > high + limit ? 1 : centerY < low - limit ? -1 : 0;
    }
}
