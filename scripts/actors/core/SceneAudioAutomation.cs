using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

internal static class SceneAudioAutomation
{
    private readonly record struct Segment(double Start, double End, double From, double To);

    internal static string? Expression(ActorData actor, string property, double sourceStart, double speed,
        double duration, double fallback, bool discrete = false)
    {
        var keys = actor.animation_track(new[] { property })?.keys
            .Where(key => double.IsFinite(key.time)).OrderBy(key => key.time).ToArray();
        if (keys is not { Length: > 0 }) return null;
        double Value(ActorKeyframe key)
        {
            double value = discrete ? (key.value.AsBool() ? 1 : 0) : key.value.AsDouble();
            return double.IsFinite(value) ? value : fallback;
        }
        double Time(ActorKeyframe key) => (key.time - sourceStart) / speed;
        var segments = new List<Segment> { new(double.MinValue, Time(keys[0]), Value(keys[0]), Value(keys[0])) };
        for (int i = 1; i < keys.Length; i++)
        {
            var left = keys[i - 1];
            var right = keys[i];
            double start = Time(left), end = Time(right), from = Value(left), to = Value(right);
            if (end <= start || end <= 0 || start >= duration) continue;
            if (discrete || left.interpolation == ActorKeyframe.Interpolation.STEP) to = from;
            if (discrete || left.interpolation == ActorKeyframe.Interpolation.STEP ||
                (left.value_curve == null && left.interpolation != ActorKeyframe.Interpolation.EASE))
            {
                segments.Add(new Segment(start, end, from, to));
                continue;
            }
            var weights = new SortedSet<float> { 0, 1 };
            for (int step = 1; step < 32; step++) weights.Add(step / 32f);
            if (left.value_curve is { } curve)
                for (int index = 0; index < curve.PointCount; index++)
                    weights.Add(Math.Clamp(curve.GetPointPosition(index).X, 0, 1));
            double Sample(float weight)
            {
                double amount = left.value_curve?.Sample(weight) ?? Mathf.Ease(weight, (float)left.attenuation);
                return Mathf.Lerp(from, to, amount);
            }
            float previous = 0;
            double previousValue = Sample(0);
            foreach (float weight in weights.Skip(1))
            {
                double next = Sample(weight);
                double low = Mathf.Lerp(start, end, previous), high = Mathf.Lerp(start, end, weight);
                if (high > 0 && low < duration) segments.Add(new Segment(low, high, previousValue, next));
                previous = weight;
                previousValue = next;
            }
        }
        segments.Add(new Segment(Time(keys[^1]), double.MaxValue, Value(keys[^1]), Value(keys[^1])));
        var relevant = segments.Where(segment => segment.End > 0 && segment.Start < duration).ToArray();
        return Build(0, relevant.Length - 1);

        string Build(int first, int last)
        {
            if (first > last) return Number(Value(keys[0]));
            if (first == last)
            {
                var segment = relevant[first];
                return segment.From == segment.To ? Number(segment.From)
                    : $"({Number(segment.From)}+({Number(segment.To - segment.From)})*(t-({Number(segment.Start)}))/{Number(segment.End - segment.Start)})";
            }
            int middle = (first + last) / 2;
            return $"if(lt(t,{Number(relevant[middle + 1].Start)}),{Build(first, middle)},{Build(middle + 1, last)})";
        }
    }

    internal static string Number(double value) => value.ToString("G", CultureInfo.InvariantCulture);

    internal static void AppendFilters(List<string> filters, string gain, string pan, string? mute)
    {
        string multiplier = "pow(10,(" + gain + ")/20)";
        if (mute != null) multiplier = "if(" + mute + ",0," + multiplier + ")";
        string balance = "clip((" + pan + "),-1,1)";
        filters.Add("aformat=sample_fmts=fltp:channel_layouts=stereo");
        filters.Add($"aeval='val(0)*({multiplier})*min(1,1-{balance})|val(1)*({multiplier})*min(1,1+{balance})'");
        filters.Add("aformat=channel_layouts=stereo");
    }
}
