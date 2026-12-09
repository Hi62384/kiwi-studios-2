using Godot;
using System;
using Items = Godot.Collections.Array;

internal readonly record struct CompositeRotoTiming(double Start, double End, double Offset, double Speed)
{
    internal const string Property = "roto_timing_layer";
    internal bool Contains(double time) => time >= Start && time < End;
    internal double SourceTime(double time) => Offset + (time - Start) * Speed;
    internal double CompositionTime(double time) => Start + (time - Offset) / Speed;

    internal static bool TryResolve(Resource document, string layer, out CompositeRotoTiming timing)
    {
        double duration = document.Get("duration").AsDouble();
        timing = new CompositeRotoTiming(0, duration, 0, 1);
        if (layer.Length == 0) return true;
        using var layers = document.Get("layers").AsGodotArray();
        foreach (var value in layers)
        {
            if (value.As<Resource>() is not { } source || source.Get("id").AsString() != layer ||
                source.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video) continue;
            double start = source.Get("start_time").AsDouble(), end = source.Get("end_time").AsDouble();
            double offset = source.Get("source_time_offset").AsDouble(), speed = source.Get("playback_speed").AsDouble();
            if (end < 0) end = duration;
            if (double.IsFinite(start + end + offset + speed) && speed > 0 && end >= start)
            {
                timing = new CompositeRotoTiming(start, end, offset, speed);
                return true;
            }
            break;
        }
        return false;
    }

    internal static void Rebase(Items entries, CompositeRotoTiming previous, CompositeRotoTiming next, bool includeGroups = true)
    {
        foreach (var value in entries)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var shape = value.AsGodotDictionary();
            if (CompositeRoto.IsGroup(shape))
            {
                if (!includeGroups) continue;
                using var children = shape["children"].AsGodotArray();
                Rebase(children, previous, next, includeGroups: false);
                continue;
            }
            using var keys = shape.GetValueOrDefault("keys", new Items()).AsGodotArray();
            foreach (var marker in keys)
            {
                using var key = marker.AsGodotDictionary();
                key["time"] = next.SourceTime(previous.CompositionTime(key["time"].AsDouble()));
            }
        }
    }
}
