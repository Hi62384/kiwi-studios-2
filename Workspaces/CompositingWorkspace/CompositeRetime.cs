using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal const string RetimeNode = "Retime";
    internal const string FrameDelayNode = "Frame Delay";

    private CompositeBuffer? FrameDelay(Resource document, Settings settings, double time, Func<double, CompositeBuffer?> sample, bool mask = false)
    {
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0) return Fail("Frame Delay needs a valid composition frame rate.");
        int frames = Math.Clamp(Value(settings, "frames", 1).AsInt32(), 1, 2400);
        double mapped = time - frames / fps;
        if (mapped < -1e-8 && Value(settings, "transparent_preroll", true).AsBool())
            return EmptyRetime(document, time, mask);
        return SampleRetime(time, Math.Max(0, mapped), sample);
    }

    private CompositeBuffer? Retime(Resource document, Settings settings, double time, Func<double, CompositeBuffer?> sample, bool mask = false)
    {
        int mode = Value(settings, "mode", 0).AsInt32();
        double anchor = Value(settings, "anchor", 0d).AsDouble();
        double source = Value(settings, "source_time", 0d).AsDouble();
        double speed = Value(settings, "speed", 1d).AsDouble();
        double offset = Value(settings, "offset", 0d).AsDouble();
        double fps = Number(document, "frame_rate");
        double mapped = mode switch
        {
            0 => time + offset,
            2 => source,
            3 when fps > 0 => Value(settings, "frame", 0).AsInt32() / fps,
            _ => source + (time - anchor) * speed
        };
        if (!double.IsFinite(mapped)) return Fail("Retime needs a finite sample time.");

        double end = Number(document, "duration");
        if (!double.IsFinite(end) || end < 0) return Fail("The composition needs a valid duration.");
        if (mode is 4 or 5)
        {
            double first = Value(settings, "range_start", 0d).AsDouble();
            double last = Value(settings, "range_end", 1d).AsDouble();
            double period = last - first;
            if (!double.IsFinite(period) || first < 0 || last > end || period <= 1e-8)
                return Fail("The loop range must be inside the composition and have a positive duration.");

            double cycle = mode == 5 ? period * 2 : period;
            double remainder = (mapped - first) % cycle;
            if (remainder < 0) remainder += cycle;
            if (mode == 5 && remainder > period) remainder = cycle - remainder;
            mapped = first + remainder;
        }
        else if (mapped < 0 || mapped > end)
        {
            if (Value(settings, "transparent_outside", false).AsBool()) return EmptyRetime(document, time, mask);
            mapped = Math.Clamp(mapped, 0, end);
        }

        return SampleRetime(time, mapped, sample);
    }

    private CompositeBuffer EmptyRetime(Resource document, double time, bool mask)
    {
        var result = Transparent(document, time);
        if (mask) result.channel_layout = "mask_coverage";
        return result;
    }

    private static CompositeBuffer? SampleRetime(double time, double mapped, Func<double, CompositeBuffer?> sample)
    {
        var value = sample(mapped);
        if (value?.image == null) return null;
        if (mapped == time) return value;
        var result = value.WithImage(value.image);
        result.frame_time = time;
        return result;
    }
}
