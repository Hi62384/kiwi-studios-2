using Godot;
using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeImageSequence
{
    internal const string Kind = "Image Sequence";
    internal const string DepthOutput = "sequence_depth_output";
    internal const string BakedDepthUnits = "baked_depth_units";
    internal const string BakedDepthConvention = "baked_depth_convention";
    private const string MotionUnits = "baked_motion_units";
    private const string MotionDirection = "baked_motion_direction";
    private const string MotionInterval = "baked_motion_interval";
    private const string MotionSourceInterval = "baked_motion_source_interval";
    private const string MotionDomain = "baked_motion_domain";
    private const string MotionBakeRate = "baked_motion_frame_rate";
    private const string VolumeDomain = "baked_volume_domain";

    internal readonly record struct BakeSource(string Path, long Modified, long Length)
    {
        internal static bool IsProjectResource(string path)
        {
            int separator = path.IndexOf("://", StringComparison.Ordinal);
            return (path.StartsWith("res://", StringComparison.Ordinal) || ProjectAssetReference.IsProjectRelative(path)) &&
                !path.Contains('\\') && path[(separator + 3)..].Split('/').All(part => part.Length > 0 && part != "." && part != "..") &&
                path.GetExtension() is "tres" or "res";
        }

        internal static string PortablePath(string path)
        {
            if (path.Length == 0 || IsProjectResource(path)) return path;
            string relative = ProjectAssetReference.Encode(path, ProjectAssetReference.Root());
            return IsProjectResource(relative) ? relative : "";
        }

        internal static BakeSource Capture(string path)
        {
            string portable = PortablePath(path);
            if (portable.Length == 0) return new("", 0, 0);
            string resolved = ProjectAssetReference.IsProjectRelative(portable)
                ? ProjectAssetReference.Resolve(portable, ProjectAssetReference.Root()) : portable;
            var (modified, length) = CompositingEvaluator.TrackingFileStamp(resolved);
            return modified > 0 ? new(portable, (long)modified, length) : new("", 0, 0);
        }
    }

    internal readonly record struct BakeInfo(int First, int Last, double Rate, float Aspect, int Width, int Height,
        string Layout, string ColorSpace, string Alpha, string DepthUnits, string DepthConvention,
        BakeSource Source, CompositeBakeDependencies.Stamp[] Dependencies, MotionInfo Motion = default);

    internal readonly record struct MotionInfo(string Units, string Direction, double Interval, double SourceInterval, string Domain)
    {
        internal static MotionInfo Read(JsonElement row, double rate)
        {
            return new MotionInfo(Text("motion_units", "pixels"), Text("motion_direction", "current_to_previous"),
                Positive("motion_interval_seconds", 1 / rate), Positive("motion_source_interval_seconds", 0),
                Text("coordinate_domain", "canvas"));

            string Text(string name, string fallback) => row.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : fallback;
            double Positive(string name, double fallback) => row.TryGetProperty(name, out var value) &&
                value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number) &&
                double.IsFinite(number) && number > 0 ? number : fallback;
        }
    }

    internal static bool IsMotion(Settings settings) => !settings.GetValueOrDefault(DepthOutput, false).AsBool() &&
        settings.GetValueOrDefault("baked_layout", "").AsString() == "motion_xy";

    internal static bool IsVolume(Settings settings) => !settings.GetValueOrDefault(DepthOutput, false).AsBool() &&
        settings.GetValueOrDefault("baked_layout", "").AsString() == CompositeSurfaceNodes.VolumetricLayout;

    internal static void ApplyVolume(CompositeBuffer buffer, Settings settings)
    {
        buffer.channel_layout = CompositeSurfaceNodes.VolumetricLayout;
        buffer.color_space = "linear_srgb";
        buffer.coordinate_domain = settings.GetValueOrDefault(VolumeDomain, "canvas").AsStringName();
        buffer.alpha_association = settings.GetValueOrDefault("premultiplied", false).AsBool() ? "premultiplied" : "straight";
    }

    internal static void ApplyMotion(CompositeBuffer buffer, Settings settings)
    {
        buffer.channel_layout = "motion_xy";
        buffer.color_space = "data";
        buffer.coordinate_domain = settings.GetValueOrDefault(MotionDomain, "canvas").AsStringName();
        buffer.motion_units = settings.GetValueOrDefault(MotionUnits, "pixels").AsString();
        buffer.motion_direction = settings.GetValueOrDefault(MotionDirection, "current_to_previous").AsString();
        buffer.motion_interval = settings.GetValueOrDefault(MotionInterval, 0d).AsDouble();
        buffer.motion_source_interval = settings.GetValueOrDefault(MotionSourceInterval, 0d).AsDouble();
        double originalRate = settings.GetValueOrDefault(MotionBakeRate, 0d).AsDouble();
        double declaredRate = settings.GetValueOrDefault("fps", 0d).AsDouble();
        if (double.IsFinite(originalRate) && originalRate > 0 && double.IsFinite(declaredRate) && declaredRate > 0)
            buffer.motion_interval *= originalRate / declaredRate;
    }

    internal static void ClearBakeInfo(Settings settings)
    {
        settings.Remove(CompositeNamedExrSequence.Layer);
        settings.Remove(BakedDepthUnits);
        settings.Remove(BakedDepthConvention);
        settings.Remove(MotionUnits);
        settings.Remove(MotionDirection);
        settings.Remove(MotionInterval);
        settings.Remove(MotionSourceInterval);
        settings.Remove(MotionDomain);
        settings.Remove(MotionBakeRate);
        settings.Remove(VolumeDomain);
        settings.Remove("baked_extent");
        settings.Remove("baked_layout");
        settings.Remove("bake_origin");
        settings.Remove("bake_modified");
        settings.Remove("bake_bytes");
        settings.Remove(CompositeBakeDependencies.Property);
    }

    internal static bool SetPattern(Settings settings, string pattern, int first, bool preserveRange = false)
    {
        string previousLayer = settings.GetValueOrDefault(CompositeNamedExrSequence.Layer, "").AsString();
        int previousFirst = settings.GetValueOrDefault("first", 0).AsInt32();
        int previousLast = settings.GetValueOrDefault("last", -1).AsInt32();
        settings["pattern"] = pattern;
        settings["first"] = first;
        if (preserveRange && previousLast >= previousFirst)
            settings["last"] = (int)Math.Min(int.MaxValue, (long)first + previousLast - previousFirst);
        else if (previousLast >= 0 && previousLast < first)
            settings["last"] = -1;
        ClearBakeInfo(settings);
        if (CompositeNamedExrSequence.TryLayout(pattern, first, out var layers))
        {
            string layer = preserveRange && layers.Layers.Contains(previousLayer) ? previousLayer : layers.Layers[0];
            CompositeNamedExrSequence.ApplyLayer(settings, layer, layers, applyTiming: true);
            return true;
        }
        if (!TryBakeInfo(pattern, first, out var bake)) return false;
        ApplyBakeInfo(settings, bake, applyTiming: true);
        return true;
    }

    internal static void ApplyBakeInfo(Settings settings, BakeInfo bake, bool applyTiming)
    {
        if (applyTiming)
        {
            settings["first"] = bake.First;
            settings["last"] = bake.Last;
            settings["fps"] = bake.Rate;
            settings["source_aspect"] = bake.Aspect;
        }
        settings["baked_extent"] = new Vector2I(bake.Width, bake.Height);
        settings["baked_layout"] = bake.Layout;
        if (bake.Layout == CompositeSurfaceNodes.VolumetricLayout)
            settings[VolumeDomain] = bake.Motion.Domain ?? "canvas";
        if (bake.Layout == "depth")
        {
            settings[BakedDepthUnits] = bake.DepthUnits;
            settings[BakedDepthConvention] = bake.DepthConvention;
        }
        if (bake.Layout == "motion_xy")
        {
            settings[MotionUnits] = bake.Motion.Units ?? "pixels";
            settings[MotionDirection] = bake.Motion.Direction ?? "current_to_previous";
            settings[MotionInterval] = bake.Motion.Interval > 0 ? bake.Motion.Interval : 1 / bake.Rate;
            settings[MotionSourceInterval] = bake.Motion.SourceInterval;
            settings[MotionDomain] = bake.Motion.Domain ?? "canvas";
            settings[MotionBakeRate] = bake.Rate;
        }
        if (bake.Source.Path.Length > 0)
        {
            settings["bake_origin"] = bake.Source.Path;
            settings["bake_modified"] = bake.Source.Modified;
            settings["bake_bytes"] = bake.Source.Length;
        }
        var color = bake.Layout == "RGBA" ? bake.ColorSpace switch
        {
            "linear" or "linear_srgb" => CompositeInputColor.Profile.LinearSrgb,
            "srgb" => CompositeInputColor.Profile.Srgb,
            "data" => CompositeInputColor.Profile.RawData,
            _ => CompositeInputColor.Profile.Auto
        } : CompositeInputColor.Profile.RawData;
        settings[CompositeInputColor.Property] = (int)color;
        settings["premultiplied"] = bake.Alpha == "premultiplied";
        CompositeBakeDependencies.Attach(settings, bake.Dependencies);
    }

    internal static bool TryBakeInfo(string pattern, int selectedFrame, out BakeInfo info)
    {
        info = default;
        int marks = pattern.LastIndexOf('#');
        if (marks < 0) return false;
        int start = marks;
        while (start > 0 && pattern[start - 1] == '#') start--;
        string manifest = pattern[..start] + "frames.json";
        if (!Godot.FileAccess.FileExists(manifest)) return false;
        using var file = Godot.FileAccess.Open(manifest, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() > CompositeBakeDependencies.MaxManifestBytes) return false;
        try
        {
            using var json = JsonDocument.Parse(file.GetAsText());
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                Text("format") is not ("kiwi-exr-pass-1" or "kiwi-png-matte-1") ||
                !Int("first_index", out int first) || !Int("frame_count", out int count) ||
                !Int("width", out int width) || !Int("height", out int height) ||
                first < 0 || count <= 0 || width <= 0 || height <= 0 || (long)first + count - 1 > int.MaxValue)
                return false;
            int last = first + (count - 1);
            if (selectedFrame < first || selectedFrame > last ||
                !TryFrame(pattern, first, last, 1, 0, out string firstPath) ||
                !string.Equals(firstPath.GetFile(), Text("first_frame"), StringComparison.OrdinalIgnoreCase))
                return false;
            double rate = Number("frames_per_second"), aspect = Number("pixel_aspect_ratio");
            if (!double.IsFinite(rate) || rate <= 0 || !double.IsFinite(aspect) || aspect <= 0 || aspect > float.MaxValue)
                return false;
            string path = Text("source_composition");
            long modified = Long("source_modified"), length = Long("source_bytes");
            var source = BakeSource.IsProjectResource(path) && modified > 0 && length >= 0
                ? new BakeSource(path, modified, length) : new BakeSource("", 0, 0);
            info = new BakeInfo(first, last, rate, (float)aspect, width, height, Text("channel_layout"),
                Text("color_space"), Text("alpha_association"), Text("depth_units"), Text("depth_convention"),
                source, CompositeBakeDependencies.ReadManifest(root), MotionInfo.Read(root, rate));
            return true;

            string Text(string key) => root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String
                ? item.GetString() ?? "" : "";
            bool Int(string key, out int value)
            {
                value = 0;
                return root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number &&
                    item.TryGetInt32(out value);
            }
            long Long(string key) => root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number &&
                item.TryGetInt64(out long value) ? value : -1;
            double Number(string key) => root.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number &&
                item.TryGetDouble(out double value) ? value : double.NaN;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryPattern(string sample, out string pattern, out int first)
    {
        pattern = "";
        first = 0;
        int slash = Math.Max(sample.LastIndexOf('/'), sample.LastIndexOf('\\'));
        int extension = sample.LastIndexOf('.');
        if (extension <= slash + 1) return false;
        int start = extension;
        while (start > slash + 1 && char.IsAsciiDigit(sample[start - 1])) start--;
        int padding = extension - start;
        if (padding is < 1 or > 12 ||
            !int.TryParse(sample.AsSpan(start, padding), NumberStyles.None, CultureInfo.InvariantCulture, out first))
            return false;
        pattern = sample[..start] + new string('#', padding) + sample[extension..];
        return true;
    }

    internal static bool TryFrame(string pattern, int first, int last, double fps, double localTime, out string path)
    {
        path = "";
        int slash = Math.Max(pattern.LastIndexOf('/'), pattern.LastIndexOf('\\'));
        int start = pattern.IndexOf('#', slash + 1);
        if (start < 0 || first < 0 || last < -1 || last >= 0 && last < first ||
            !double.IsFinite(localTime) || !double.IsFinite(fps) || fps <= 0) return false;
        int end = start;
        while (end < pattern.Length && pattern[end] == '#') end++;
        int padding = end - start;
        if (padding > 12 || pattern.IndexOf('#', end) >= 0 || end == pattern.Length) return false;
        if (localTime < 0) return true;
        double frame = first + Math.Floor(localTime * fps + 1e-8);
        if (frame > int.MaxValue || last >= 0 && frame > last) return true;
        path = pattern[..start] + ((int)frame).ToString("D" + padding, CultureInfo.InvariantCulture) + pattern[end..];
        return true;
    }

    internal static (long Count, string Example) CountMissingFrames(string pattern, int first, int last,
        System.Threading.CancellationToken cancellation)
    {
        if (last < first || !TryFrame(pattern, first, last, 1, 0, out _)) return (-1, "");
        long expected = (long)last - first + 1;
        int sampleCount = (int)Math.Min(expected, 4096);
        var present = new System.Collections.BitArray(sampleCount);
        long files = 0;
        try
        {
            foreach (var (_, frame) in ExistingFrames(pattern, first, last, cancellation))
            {
                long offset = (long)frame - first;
                if (offset < sampleCount)
                {
                    if (present[(int)offset]) continue;
                    present[(int)offset] = true;
                }
                ++files;
            }
        }
        catch (System.IO.DirectoryNotFoundException)
        {
            TryFrame(pattern, first, last, 1, 0, out string example);
            return (expected, example);
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
        {
            return (-1, "");
        }
        long missing = Math.Max(0, expected - files);
        if (missing > 0)
            for (int index = 0; index < sampleCount; index++)
                if (!present[index])
                {
                    TryFrame(pattern, first + index, last, 1, 0, out string example);
                    return (missing, example);
                }
        return (missing, "");
    }

    internal static System.Collections.Generic.IEnumerable<(string Path, int Frame)> ExistingFrames(
        string pattern, int first, int last, System.Threading.CancellationToken cancellation = default)
    {
        if (!TryFrame(pattern, first, last, 1, 0, out _)) yield break;
        int slash = Math.Max(pattern.LastIndexOf('/'), pattern.LastIndexOf('\\'));
        string filePattern = pattern[(slash + 1)..];
        int marks = filePattern.IndexOf('#');
        int tail = marks;
        while (tail < filePattern.Length && filePattern[tail] == '#') tail++;
        string prefix = filePattern[..marks], suffix = filePattern[tail..];
        int padding = tail - marks;
        string directory = slash < 0 ? "." : pattern[..(slash + 1)];
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string path in System.IO.Directory.EnumerateFiles(directory))
        {
            cancellation.ThrowIfCancellationRequested();
            string file = System.IO.Path.GetFileName(path);
            if (!file.StartsWith(prefix, comparison) || !file.EndsWith(suffix, comparison)) continue;
            int digits = file.Length - prefix.Length - suffix.Length;
            if (digits < padding || digits > 12 ||
                !ParseFrameNumber(file, prefix.Length, digits, out int frame) ||
                frame < first || last >= 0 && frame > last) continue;
            if (digits > padding && file[prefix.Length] == '0') continue;
            yield return (path, frame);
        }
    }

    private static bool ParseFrameNumber(string filename, int offset, int count, out int number) =>
        int.TryParse(filename.AsSpan(offset, count), NumberStyles.None, CultureInfo.InvariantCulture, out number);
}

public partial class CompositingEvaluator
{
    private static bool SequenceFrame(Settings settings, double time, out string path) =>
        CompositeImageSequence.TryFrame(Value(settings, "pattern", "").AsString(),
            Value(settings, "first", 0).AsInt32(), Value(settings, "last", -1).AsInt32(),
            Value(settings, "fps", 24d).AsDouble(),
            time - Value(settings, "start", 0d).AsDouble(), out path);

    private CompositeBuffer? ImageSequence(Resource document, Settings settings, double time)
    {
        if (!SequenceFrame(settings, time, out string path))
            return Fail("Image Sequence needs a valid numbered filename pattern, frame range, and positive frame rate.");
        if (path.Length == 0) return MissingSequenceFrame(document, settings, time);
        string namedLayer = Value(settings, CompositeNamedExrSequence.Layer, "").AsString();
        bool named = namedLayer.Length > 0;
        bool depthOutput = Value(settings, CompositeImageSequence.DepthOutput, false).AsBool();
        float embeddedAspect = 1;
        Image? image = !Godot.FileAccess.FileExists(path) ? null : named
            ? CompositeNamedExrReader.ReadLayer(path, namedLayer, out embeddedAspect, redOnly: depthOutput)
            : Image.LoadFromFile(ProjectSettings.GlobalizePath(path));
        if (image == null || image.IsEmpty())
        {
            image?.Dispose();
            return Value(settings, "transparent_missing", false).AsBool()
                ? MissingSequenceFrame(document, settings, time) : Fail(named ? $"Image Sequence cannot read layer '{namedLayer}' in {path}."
                    : "Image Sequence cannot read: " + path);
        }

        bool motionOutput = CompositeImageSequence.IsMotion(settings);
        bool volumeOutput = CompositeImageSequence.IsVolume(settings);
        var profile = motionOutput || volumeOutput ? CompositeInputColor.Profile.RawData :
            CompositeInputColor.Still(CompositeInputColor.Read(Value(settings, CompositeInputColor.Property, 0)), path);
        bool premultiplied = !motionOutput && Value(settings, "premultiplied", false).AsBool();
        bool keepDecoded = depthOutput || volumeOutput || named && !premultiplied &&
            profile is CompositeInputColor.Profile.LinearSrgb or CompositeInputColor.Profile.RawData;
        using var input = keepDecoded ? null : image;
        CompositeBuffer result;
        if (depthOutput)
        {
            if (image.HasMipmaps()) image.ClearMipmaps();
            if (image.GetFormat() != Image.Format.Rf) image.Convert(Image.Format.Rf);
            result = SequenceDepthBuffer(image, settings, time, path + ":" + namedLayer);
            result.InputInterpretation = "Input · View-space depth from the red channel";
        }
        else if (keepDecoded)
        {
            result = Buffer(image, time, path + ":" + namedLayer);
            result.InputInterpretation = DescribeInputColor(profile, false);
        }
        else result = InterpretedSource(image, profile, premultiplied, time, path);
        if (named)
        {
            result.InputInterpretation += " · EXR layer " + namedLayer;
            if (!depthOutput && profile == CompositeInputColor.Profile.RawData)
            {
                result.color_space = "data";
                string layout = Value(settings, "baked_layout", "").AsString();
                if (layout.Length > 0) result.channel_layout = new StringName(layout);
                result.depth_units = Value(settings, CompositeImageSequence.BakedDepthUnits, "").AsStringName();
                result.depth_convention = Value(settings, CompositeImageSequence.BakedDepthConvention, "").AsStringName();
            }
        }
        float aspect = Value(settings, "source_aspect", embeddedAspect).AsSingle();
        result.pixel_aspect_ratio = float.IsFinite(aspect) && aspect > 0 ? aspect : embeddedAspect;
        result.coordinate_domain = "source";
        if (motionOutput) CompositeImageSequence.ApplyMotion(result, settings);
        if (volumeOutput) CompositeImageSequence.ApplyVolume(result, settings);
        var baked = Value(settings, "baked_extent", Vector2I.Zero).AsVector2I();
        if (baked.X > 0 && baked.Y > 0)
        {
            result.InputInterpretation += " · Baked sequence";
            if (baked != image.GetSize())
                result.InputInterpretation += $"\nBake warning · frame is {image.GetWidth()} × {image.GetHeight()}, metadata says {baked.X} × {baked.Y}";
        }
        string origin = Value(settings, "bake_origin", "").AsString();
        if (CompositeImageSequence.BakeSource.PortablePath(origin).Length > 0)
        {
            var saved = CompositeImageSequence.BakeSource.Capture(origin);
            string postfix = saved.Modified == 0 ? " · source composition missing"
                : saved.Modified != Value(settings, "bake_modified", 0L).AsInt64() ||
                  saved.Length != Value(settings, "bake_bytes", 0L).AsInt64() ? " · source changed since bake" : "";
            result.InputInterpretation += "\nBaked from " + origin + postfix;
        }
        var dependencyCheck = CheckBakeDependencies(settings);
        if (dependencyCheck.Notice.Length > 0) result.InputInterpretation += "\n" + dependencyCheck.Notice;
        return result;
    }

    private CompositeBuffer MissingSequenceFrame(Resource document, Settings settings, double time)
    {
        bool motionOutput = CompositeImageSequence.IsMotion(settings);
        bool volumeOutput = CompositeImageSequence.IsVolume(settings);
        if (motionOutput || volumeOutput)
        {
            var extent = Value(settings, "baked_extent", Vector2I.Zero).AsVector2I();
            if (extent.X <= 0 || extent.Y <= 0 || (long)extent.X * extent.Y > 16_777_216) extent = Canvas(document);
            var missing = Buffer(Image.CreateEmpty(extent.X, extent.Y, false, Image.Format.Rgbaf), time, "missing render pass frame", document);
            if (motionOutput) CompositeImageSequence.ApplyMotion(missing, settings);
            else CompositeImageSequence.ApplyVolume(missing, settings);
            float aspect = Value(settings, "source_aspect", 1f).AsSingle();
            missing.pixel_aspect_ratio = float.IsFinite(aspect) && aspect > 0 ? aspect : 1;
            return missing;
        }
        if (!Value(settings, CompositeImageSequence.DepthOutput, false).AsBool())
            return Transparent(document, time);
        var size = Value(settings, "baked_extent", Vector2I.Zero).AsVector2I();
        if (size.X <= 0 || size.Y <= 0 || (long)size.X * size.Y > 32 * 1024 * 1024) size = Canvas(document);
        return SequenceDepthBuffer(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rf), settings, time, "");
    }

    private static CompositeBuffer SequenceDepthBuffer(Image image, Settings settings, double time, string identity)
    {
        var result = DepthBuffer(image, time, identity, Value(settings, "camera_reference", "").AsString());
        float aspect = Value(settings, "source_aspect", 1f).AsSingle();
        result.pixel_aspect_ratio = float.IsFinite(aspect) && aspect > 0 ? aspect : 1;
        result.coordinate_domain = "source";
        var convention = Value(settings, CompositeImageSequence.BakedDepthConvention, "").AsStringName();
        if (!convention.IsEmpty) result.depth_convention = convention;
        int unitMode = Value(settings, "sequence_depth_units", 0).AsInt32();
        if (unitMode == 2) result.depth_units = "approximate";
        else if (unitMode == 0)
        {
            var units = Value(settings, CompositeImageSequence.BakedDepthUnits, "").AsStringName();
            if (!units.IsEmpty) result.depth_units = units;
        }
        return result;
    }
}
