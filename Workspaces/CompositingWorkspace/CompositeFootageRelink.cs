using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeFootageRelink
{
    internal const string Notice = "footage_relink_notice";
    internal const string ShotCutSource = "shot_cuts_footage";

    internal static bool SameSource(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0) return false;
        if (string.Equals(left, right, ProjectAssetReference.Comparison)) return true;
        string first = SourcePath(left), second = SourcePath(right);
        return first.Length > 0 && string.Equals(first, second, ProjectAssetReference.Comparison);
    }

    private static string SourcePath(string path) => ProjectAssetReference.IsProjectRelative(path) ||
        path.StartsWith("uid://", StringComparison.Ordinal) ? CompositeSourceAssets.Resolve(path, ProjectAssetReference.Root())
        : ProjectAssetReference.Normalize(path);

    internal static bool Replace(Resource document, Resource layer, string destination, out string error)
    {
        error = "";
        string original = layer.Get("source_path").AsString();
        if (SameSource(original, destination)) return false;
        using var next = ActorVideo.info(destination);
        double duration = next.GetValueOrDefault("duration", 0d).AsDouble();
        if (!double.IsFinite(duration) || duration <= 0)
        {
            error = "Could not read the replacement video.";
            return false;
        }

        using var options = layer.Get("settings").AsGodotDictionary();
        using var previous = ActorVideo.info(original.Length > 0 ? SourcePath(original) : "");
        var messages = new List<string>();
        if (previous.Count > 0)
        {
            var before = CompositeFootageGeometry.Read(previous);
            var after = CompositeFootageGeometry.Read(next);
            if (before.Size != after.Size)
                messages.Add($"Oriented dimensions changed from {before.Size.X} × {before.Size.Y} to {after.Size.X} × {after.Size.Y}. Review masks, warps, and lens calibration.");
            if (!Mathf.IsEqualApprox(before.PixelAspect, after.PixelAspect))
                messages.Add("Pixel aspect ratio changed. Review layer framing and camera calibration.");
            if (previous.GetValueOrDefault("rotation", 0).AsInt32() != next.GetValueOrDefault("rotation", 0).AsInt32())
                messages.Add("Source orientation changed. Review tracked points and masks.");
        }

        double oldRate = previous.GetValueOrDefault("fps", 0d).AsDouble();
        double newRate = next.GetValueOrDefault("fps", 0d).AsDouble();
        double oldDuration = previous.GetValueOrDefault("duration", 0d).AsDouble();
        double frame = newRate > 0 && double.IsFinite(newRate) ? 1 / newRate : 1.0 / 24;
        if ((oldRate > 0 && newRate > 0 && Math.Abs(oldRate - newRate) > .001) ||
            (oldDuration > 0 && Math.Abs(oldDuration - duration) > frame / 2))
            messages.Add("Source timing changed. Review the trim, retiming, and time-based effects.");
        double start = layer.Get("start_time").AsDouble(), end = layer.Get("end_time").AsDouble();
        if (end < 0) end = document.Get("duration").AsDouble();
        double offset = layer.Get("source_time_offset").AsDouble(), speed = layer.Get("playback_speed").AsDouble();
        if (offset + Math.Max(0, end - start) * speed > duration + frame / 2)
            messages.Add("The current clip extends past the replacement footage.");
        if (options.GetValueOrDefault("tracking_path", "").AsString().Length > 0 ||
            options.GetValueOrDefault("tracking_document", default(Variant)).VariantType == Variant.Type.Object)
            messages.Add("Review the tracking source. Tracking from a different clip is ignored.");
        if (options.GetValueOrDefault("shot_cuts", Array.Empty<double>()).AsFloat64Array().Length > 0)
        {
            if (options.GetValueOrDefault(ShotCutSource, "").AsString().Length == 0 && original.Length > 0)
                options[ShotCutSource] = original;
            if (!SameSource(options.GetValueOrDefault(ShotCutSource, "").AsString(), destination))
                messages.Add("Review and apply the saved shot cuts before using them on this clip.");
        }
        if (messages.Count > 0) options[Notice] = string.Join("\n", messages);
        else options.Remove(Notice);
        layer.Set("settings", options);
        layer.Set("source_path", destination);
        return true;
    }

    internal static bool CutsMatch(Resource layer, Settings options)
    {
        string bound = options.GetValueOrDefault(ShotCutSource, "").AsString();
        return bound.Length == 0 || SameSource(bound, layer.Get("source_path").AsString());
    }
}
