using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal static class CompositePaintedMatte
{
    internal const string Enabled = "painted_matte";
    internal const string BlendFrames = "painted_matte_interpolate";
    internal const string Align = "painted_matte_align";
    internal const string TransparentBefore = "painted_matte_transparent_before";
    internal const string Luminance = "painted_matte_luminance";
    internal const string Prefix = "painted_matte_at_";
    // Generated mattes are authored on actual source presentation timestamps,
    // not composition-frame indices or the mask layer's independent clock.
    internal const string SourceIdentity = "painted_matte_source_footage";
    internal const string SourceStart = "painted_matte_source_start";
    internal const string SourceEnd = "painted_matte_source_end";
    internal const string RasterSize = "painted_matte_raster_size";
    internal const string SourceModified = "painted_matte_source_modified";
    internal const string SourceLength = "painted_matte_source_length";
    internal const string SourceFields = "painted_matte_source_fields";

    internal static bool SourceBound(Settings settings) =>
        settings.GetValueOrDefault(SourceIdentity, "").AsString().Length > 0;

    internal static bool TrySourceClock(Resource document, Settings settings, double time,
        out double sourceTime, out bool active)
    {
        sourceTime = double.NaN;
        active = false;
        string id = settings.GetValueOrDefault(CompositeRotoTiming.Property, "").AsString();
        string path = settings.GetValueOrDefault(SourceIdentity, "").AsString();
        if (id.Length == 0 || path.Length == 0 ||
            !CompositeRotoTiming.TryResolve(document, id, out var timing)) return false;
        using var layers = document.Get("layers").AsGodotArray();
        foreach (var value in layers)
        {
            if (value.As<Resource>() is not { } video || video.Get("id").AsString() != id) continue;
            string currentPath = video.Get("source_path").AsString();
            if (!CompositeFootageRelink.SameSource(path, currentPath)) return false;
            // Older manually linked/generated mattes have only a path binding.
            // New inference results also reject an in-place source replacement.
            if (settings.ContainsKey(SourceModified) || settings.ContainsKey(SourceLength))
            {
                string resolved = CompositeSourceAssets.Resolve(currentPath, ProjectAssetReference.Root());
                var stamp = CompositingEvaluator.TrackingFileStamp(resolved);
                if (stamp.Modified == 0 || stamp.Length <= 0 ||
                    (long)stamp.Modified != settings.GetValueOrDefault(SourceModified, -1L).AsInt64() ||
                    stamp.Length != settings.GetValueOrDefault(SourceLength, -1L).AsInt64()) return false;
            }
            if (settings.ContainsKey(SourceFields))
            {
                using var options = video.Get("settings").AsGodotDictionary();
                int fields = Math.Clamp(options.GetValueOrDefault("deinterlace_fields", 0).AsInt32(), 0, 3);
                if (fields != settings[SourceFields].AsInt32()) return false;
            }
            double start = settings.GetValueOrDefault(SourceStart, double.NaN).AsDouble();
            double end = settings.GetValueOrDefault(SourceEnd, double.NaN).AsDouble();
            if (!double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start) return false;
            sourceTime = timing.SourceTime(time);
            if (!double.IsFinite(sourceTime)) return false;
            active = timing.Contains(time) && sourceTime >= start - .0000005 && sourceTime < end - .0000005;
            return true;
        }
        return false;
    }
    internal const int MaximumFrames = 4096;
    internal readonly record struct Frame(string Key, double Time, string Path);

    internal static string At(double seconds) =>
        Prefix + Math.Max(0, seconds).ToString("0.000000", CultureInfo.InvariantCulture);

    internal static bool TryFrame(string key, string path, out Frame frame)
    {
        frame = default;
        if (!key.StartsWith(Prefix, StringComparison.Ordinal) || path.Length == 0 ||
            !double.TryParse(key.AsSpan(Prefix.Length), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) ||
            !double.IsFinite(seconds) || seconds < 0) return false;
        frame = new Frame(key, seconds, path);
        return true;
    }

    // Playback needs only the two adjacent paths, not a sorted list of every
    // correction in the sequence. Scan metadata without allocating a frame list.
    internal static (Frame? Previous, Frame? Next) Bracket(Settings settings, double at)
    {
        Frame? previous = null, next = null;
        double boundary = at + .0000005;
        foreach (var key in settings.Keys)
        {
            string property = key.AsString();
            if (!property.StartsWith(Prefix, StringComparison.Ordinal) ||
                !TryFrame(property, settings[key].AsString(), out var frame)) continue;
            if (frame.Time <= boundary)
            {
                if (previous == null || frame.Time > previous.Value.Time) previous = frame;
            }
            else if (next == null || frame.Time < next.Value.Time) next = frame;
        }
        return (previous, next);
    }

    internal static List<Frame> Frames(Settings settings)
    {
        var frames = new List<Frame>();
        foreach (var key in settings.Keys)
        {
            string property = key.AsString();
            if (property.StartsWith(Prefix, StringComparison.Ordinal) &&
                TryFrame(property, settings[key].AsString(), out var frame)) frames.Add(frame);
        }
        frames.Sort(static (a, b) => a.Time.CompareTo(b.Time));
        return frames;
    }
}

public partial class CompositingEvaluator
{
    private readonly record struct PaintedFrameKey(string Path, ulong Modified, long Length, Vector2I Size, bool Luminance);
    private readonly Dictionary<PaintedFrameKey, float[]> _paintedCoverage = new();
    private long _paintedCoverageBytes;
    private const long PaintedCoverageBudget = 24L * 1024 * 1024;

    private CompositeBuffer? RenderPaintedMatte(Resource document, Resource layer, Settings settings, double time,
        Vector2I? extent = null)
    {
        var size = extent ?? Canvas(document);
        double at = source_time_for_layer(layer, time);
        bool sourceBound = CompositePaintedMatte.SourceBound(settings);
        bool active = true;
        if (sourceBound && !CompositePaintedMatte.TrySourceClock(document, settings, time, out at, out active))
            return Fail("This subject matte belongs to missing or different footage. Restore the source or generate a new matte.");
        if (!double.IsFinite(at)) return Fail("The painted matte time is invalid.");
        var (previous, next) = active ? CompositePaintedMatte.Bracket(settings, at) : (null, null);
        var left = previous ?? next;
        string identity = "painted matte:" + Text(layer, "id");
        // Never hold the last inference into a range that has not been analyzed.
        // Likewise, an edited/deleted key may not hold across a source shot cut.
        var plate = sourceBound ? _documents.layer_resource(document,
            Value(settings, CompositeRotoTiming.Property, "").AsString()) : null;
        var shot = plate != null ? SourceShotBounds(plate, at) : (Start: double.NegativeInfinity, End: double.PositiveInfinity);
        if (!active || left == null ||
            previous == null && Value(settings, CompositePaintedMatte.TransparentBefore, false).AsBool() ||
            left.Value.Time < shot.Start - .0000005)
        {
            var clear = Buffer(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8), time, identity, document);
            clear.channel_layout = "mask_coverage";
            return clear;
        }
        bool luminance = Value(settings, CompositePaintedMatte.Luminance, false).AsBool();
        var leftFrame = left.Value;
        var coverage = PaintedCoverage(leftFrame, size, luminance);
        if (coverage == null) return null;
        float[]? target = null;
        float weight = 0;
        bool interpolate = previous != null && next != null && Value(settings, CompositePaintedMatte.BlendFrames, false).AsBool() &&
            at > leftFrame.Time && next.Value.Time < shot.End;
        double[]? leftMotion = null, rightMotion = null;
        string detail = sourceBound ? "Subject matte · source presentation time" : "";
        // The source-framed renderer already follows the video's transform and
        // stabilization. Applying a second linked planar warp would double it.
        if (!sourceBound && Value(settings, CompositePaintedMatte.Align, false).AsBool())
        {
            if (TryPaintedMotion(document, layer, settings, time, leftFrame.Time,
                interpolate ? next?.Time : null, out leftMotion, out rightMotion))
            {
                interpolate &= rightMotion != null;
                detail = "Painted matte · aligned to the linked plane";
            }
            else
            {
                interpolate = false;
                detail = "Painted matte · holding coverage because linked alignment is unavailable";
            }
        }
        if (interpolate && next is { } rightFrame)
        {
            target = PaintedCoverage(rightFrame, size, luminance);
            if (target == null) return null;
            weight = (float)Math.Clamp((at - leftFrame.Time) / (rightFrame.Time - leftFrame.Time), 0, 1);
        }
        var bytes = new byte[checked(coverage.Length * 16)];
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int pixel = y * size.X + x;
            FindNeighborCoverage(coverage, size, x, y, leftMotion, out float alpha);
            if (target != null)
            {
                FindNeighborCoverage(target, size, x, y, rightMotion, out float endAlpha);
                alpha = Mathf.Lerp(alpha, endAlpha, weight);
            }
            pixels[pixel] = new Vector4(1, 1, 1, alpha);
        }
        var result = Buffer(Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes), time, identity, document);
        result.channel_layout = "mask_coverage";
        result.InputInterpretation = detail;
        return result;
    }

    private bool TryPaintedMotion(Resource document, Resource layer, Settings settings, double time, double left, double? right,
        out double[]? leftMotion, out double[]? rightMotion)
    {
        leftMotion = rightMotion = null;
        if (Value(settings, "tracking_mode", 0).AsInt32() != 0 || ResolveTracking(settings) is not { } tracking)
            return false;
        double speed = Number(layer, "playback_speed"), start = Number(layer, "start_time");
        double offset = Number(layer, "source_time_offset");
        if (!double.IsFinite(speed) || speed <= 0) return false;
        double current = TrackingTime(document, layer, tracking, time);
        double tolerance = 1.1 / TrackingFrameRate(tracking);
        var shot = FootageShotCuts.Bounds(tracking.shot_cuts, current);
        if (MotionTrackingWorkspace.ProjectionAt(tracking, current, tolerance, shot.Start, shot.End) is not { } projection ||
            FootagePlanarSolver.Inverse(projection) is not { } inverse) return false;
        double[]? Reference(double sample)
        {
            double position = start + (sample - offset) / speed;
            double at = TrackingTime(document, layer, tracking, position);
            if (at < shot.Start || at >= shot.End) return null;
            var reference = MotionTrackingWorkspace.ProjectionAt(tracking, at, tolerance, shot.Start, shot.End);
            return reference == null ? null : FootagePlanarSolver.Multiply(reference, inverse);
        }
        leftMotion = Reference(left);
        if (leftMotion == null) return false;
        if (right is { } end) rightMotion = Reference(end);
        return true;
    }

    private float[]? PaintedCoverage(CompositePaintedMatte.Frame frame, Vector2I size, bool luminance)
    {
        string path = CompositeSourceAssets.Resolve(frame.Path, ProjectAssetReference.Root());
        var (modified, length) = TrackingFileStamp(path);
        var key = new PaintedFrameKey(path, modified, length, size, luminance);
        if (_paintedCoverage.TryGetValue(key, out var saved)) return saved;
        using var image = length > 0
            ? Image.LoadFromFile(ProjectSettings.GlobalizePath(path)) : null;
        if (image == null || image.IsEmpty())
        {
            last_error = $"Could not open painted matte “{frame.Path.GetFile()}” at {frame.Time:F3} s.";
            return null;
        }
        if (image.HasMipmaps()) image.ClearMipmaps();
        if (image.GetSize() != size)
            image.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
        var coverage = new float[checked(size.X * size.Y)];
        if (path.GetExtension().Equals("exr", StringComparison.OrdinalIgnoreCase))
        {
            image.Convert(Image.Format.Rgbaf);
            var pixels = MemoryMarshal.Cast<byte, Vector4>(image.GetData());
            for (int pixel = 0; pixel < coverage.Length; pixel++)
            {
                var color = pixels[pixel];
                coverage[pixel] = Coverage(color.W) *
                    (luminance ? Coverage(.2126f * color.X + .7152f * color.Y + .0722f * color.Z) : 1);
            }
        }
        else
        {
            image.Convert(Image.Format.Rgba8);
            var pixels = image.GetData();
            const float unit = 1f / 255;
            for (int pixel = 0; pixel < coverage.Length; pixel++)
            {
                int p = pixel * 4;
                coverage[pixel] = pixels[p + 3] * unit *
                    (luminance ? (.2126f * pixels[p] + .7152f * pixels[p + 1] + .0722f * pixels[p + 2]) * unit : 1);
            }
        }
        long bytes = (long)coverage.Length * sizeof(float);
        if (bytes <= PaintedCoverageBudget)
        {
            while (_paintedCoverageBytes + bytes > PaintedCoverageBudget || _paintedCoverage.Count >= 8)
            {
                using var entries = _paintedCoverage.GetEnumerator();
                if (!entries.MoveNext()) break;
                _paintedCoverageBytes -= (long)entries.Current.Value.Length * sizeof(float);
                _paintedCoverage.Remove(entries.Current.Key);
            }
            _paintedCoverage.Add(key, coverage);
            _paintedCoverageBytes += bytes;
        }
        return coverage;
    }
}
