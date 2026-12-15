using Godot;
using System;
using System.Collections.Generic;

public partial class CompositingEvaluator
{
    internal const int FollowObject = 3;
    internal const string TrackingTimingLayer = "tracking_timing_layer";
    private readonly Dictionary<string, (ulong Modified, long Length, MotionTrackingDocument? Document)> _tracking =
        new(StringComparer.OrdinalIgnoreCase);

    internal static (ulong Modified, long Length) TrackingFileStamp(string path)
    {
        if (path.Length == 0 || !Godot.FileAccess.FileExists(path)) return (0, 0);
        var disk = new System.IO.FileInfo(ProjectSettings.GlobalizePath(path));
        try { if (disk.Exists) return ((ulong)disk.LastWriteTimeUtc.Ticks, disk.Length); }
        catch (System.IO.IOException) { }
        using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        return (Godot.FileAccess.GetModifiedTime(path), file == null ? 0 : (long)file.GetLength());
    }

    internal double[]? TrackingProjection(Resource composition, Resource layer, double time) =>
        TrackingProjection(composition, layer, time, out _);

    private (double Start, double End) SourceShotBounds(Resource layer, double time)
    {
        using var options = Options(layer);
        double[] cuts = CompositeFootageRelink.CutsMatch(layer, options)
            ? Value(options, "shot_cuts", System.Array.Empty<double>()).AsFloat64Array() : System.Array.Empty<double>();
        var (start, end) = FootageShotCuts.Bounds(cuts, time);
        var track = ResolveTracking(options);
        if (track == null || !CompositeFootageRelink.SameSource(track.footage, Text(layer, "source_path")))
            return (start, end);
        var (linkedStart, linkedEnd) = FootageShotCuts.Bounds(track.shot_cuts, time);
        return (Math.Max(start, linkedStart), Math.Min(end, linkedEnd));
    }

    internal double[]? TrackingProjection(Resource composition, Resource layer, double time, out bool hidden)
    {
        hidden = false;
        using var settings = Options(layer);
        int mode = Value(settings, "tracking_mode", 0).AsInt32();
        if (mode == 0) return null;
        bool video = layer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video;
        bool attachment = mode is 1 or FollowObject;
        var document = ResolveTracking(settings);
        if (document == null || video &&
            !CompositeFootageRelink.SameSource(document.footage, Text(layer, "source_path")))
        {
            // Never show a tracked CGI layer at its untracked authored
            // transform when the tracking resource is missing.
            hidden = attachment && !video;
            return null;
        }

        double at = TrackingTime(composition, layer, document, time, out var timingLayer);
        if (!double.IsFinite(at))
        {
            hidden = attachment && !video;
            return null;
        }
        double fps = TrackingFrameRate(document);
        if (mode == FollowObject)
        {
            var observed = MotionTrackingWorkspace.ObjectProjectionAt(document, at, 1.1 / fps,
                Value(settings, "tracking_object_id", "").AsString());
            var projection = observed == null ? null : FootagePlanarSolver.Inverse(observed);
            hidden = projection == null;
            return projection;
        }
        var model = CompositeStabilizationModel.Read(settings);
        if (document.planar_samples.Count == 0 && (mode != 2 || model.Kind != CompositeStabilizationModel.CameraPath))
        {
            hidden = attachment && !video;
            return null;
        }
        var shot = SourceShotBounds(timingLayer ?? layer, at);
        var trackingShot = FootageShotCuts.Bounds(document.shot_cuts, at);
        shot = (Math.Max(shot.Start, trackingShot.Start), Math.Min(shot.End, trackingShot.End));
        double window = Value(settings, "stabilize_window", 0.0).AsDouble();
        double zoom = Value(settings, "stabilize_zoom", 1.0).AsDouble();
        double strength = ReadStabilizationStrength(Value(settings, "stabilize_strength", 1.0).AsDouble());
        double maximum = Value(settings, "stabilize_crop_max_zoom", 0.0).AsDouble();
        bool autoCrop = Value(settings, "stabilize_auto_crop", false).AsBool();
        if (mode == 2 && autoCrop && Value(settings, "stabilize_shot_crop", false).AsBool())
            return ShotProjection(document, at, fps, window, zoom, maximum, shot.Start, shot.End, strength, model);
        Vector2? center = null;
        if (mode == 2 && !autoCrop)
        {
            var point = new Vector2(Value(settings, "stabilize_center_x", .5).AsSingle(),
                Value(settings, "stabilize_center_y", .5).AsSingle());
            if (point.IsFinite()) center = point.Clamp(Vector2.Zero, Vector2.One);
        }
        var tracked = StabilizedProjection(document, at, fps, mode,
            window, zoom, autoCrop,
            Value(settings, "stabilize_crop_window", 0.0).AsDouble(),
            maximum, shot.Start, shot.End, center, strength, model);
        hidden = attachment && !video && tracked == null;
        return tracked;
    }

    internal MotionTrackingDocument? ResolveTracking(Godot.Collections.Dictionary settings)
    {
        string path = Value(settings, "tracking_path", "").AsString();
        MotionTrackingDocument? document = null;
        if (Value(settings, "tracking_document").AsGodotObject() is MotionTrackingDocument embedded) document = embedded;
        else if (path.Length > 0)
        {
            path = ResolveTrackingPath(path);
            var stamp = TrackingFileStamp(path);
            if (stamp.Length > 0)
            {
                if (!_tracking.TryGetValue(path, out var cached) || cached.Modified != stamp.Modified || cached.Length != stamp.Length)
                {
                    if (_tracking.Count >= 12) _tracking.Clear();
                    cached = (stamp.Modified, stamp.Length,
                        ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore) as MotionTrackingDocument);
                    _tracking[path] = cached;
                }
                document = cached.Document;
            }
        }
        return document;
    }

    internal static string ResolveTrackingPath(string path)
    {
        if (path.Length == 0) return "";
        if (!ProjectAssetReference.IsProjectRelative(path) && !path.StartsWith("uid://", StringComparison.Ordinal))
            return ProjectSettings.LocalizePath(path);
        string resolved = CompositeSourceAssets.Resolve(path, ProjectAssetReference.Root());
        return resolved.Length == 0 ? "" : ProjectSettings.LocalizePath(resolved);
    }

    private static string TrackingDependencyError(Godot.Collections.Dictionary settings, string fallback)
    {
        string path = Value(settings, "tracking_path", "").AsString();
        return path.Length == 0 ? fallback : "Could not load tracking project “" + path.GetFile() + "”.";
    }

    private static double TrackingFrameRate(MotionTrackingDocument document)
    {
        using var video = ActorVideo.info(document.footage);
        double rate = Value(video, "fps", 0.0).AsDouble();
        if (!double.IsFinite(rate) || rate <= 0) rate = document.source_frame_rate;
        return double.IsFinite(rate) && rate > 0 ? Math.Clamp(rate, 1, 240) : 24;
    }

    // Existing depth and matte consumers need the timestamp only. Keep
    // their shared timing semantics rather than duplicating the calculation.
    private double TrackingTime(Resource composition, Resource layer, MotionTrackingDocument document, double time) =>
        TrackingTime(composition, layer, document, time, out _);

    private double TrackingTime(Resource composition, Resource layer, MotionTrackingDocument document, double time, out Resource? timingLayer)
    {
        timingLayer = layer;
        double at = source_time_for_layer(layer, time);
        string footage = Text(layer, "source_path");
        if (layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
        {
            footage = "";
            using var binding = Options(layer);
            string selected = Value(binding, TrackingTimingLayer, "").AsString();
            if (selected.Length > 0)
            {
                // An explicit clip reference must never silently retime to
                // another instance of the same recording, even after deletion.
                var plate = _documents.layer_resource(composition, selected);
                if (plate == null || plate.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video ||
                    !CompositeFootageRelink.SameSource(Text(plate, "source_path"), document.footage) ||
                    !CompositeRotoTiming.TryResolve(composition, selected, out var clock) ||
                    !clock.Contains(time))
                    return double.NaN;
                timingLayer = plate;
                at = clock.SourceTime(time);
                footage = Text(plate, "source_path");
                return double.IsFinite(at) && FootageReader?.ReadyIndex(footage) is { } selectedIndex
                    ? selectedIndex.At(at) : at;
            }
            double nearestStart = double.NegativeInfinity;
            bool matchingPlate = false;
            using var candidates = composition.Get("layers").AsGodotArray();
            foreach (var candidate in candidates)
            {
                var video = candidate.As<Resource>();
                if (video == null || video.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video) continue;
                string path = Text(video, "source_path");
                if (!CompositeFootageRelink.SameSource(path, document.footage)) continue;
                matchingPlate = true;
                double start = Number(video, "start_time"), end = Number(video, "end_time");
                if (time < start || end >= 0 && time >= end || start <= nearestStart) continue;
                at = source_time_for_layer(video, time);
                footage = path;
                timingLayer = video;
                nearestStart = start;
            }
            // A linked plate exists, but is not active at this composition
            // time. Using the CGI layer clock would leak the attachment
            // into a different shot or gap between clips.
            if (matchingPlate && double.IsNegativeInfinity(nearestStart)) return double.NaN;
        }
        return double.IsFinite(at) && footage.Length > 0 && FootageReader?.ReadyIndex(footage) is { } index
            ? index.At(at) : at;
    }

    internal static double[]? StabilizedProjection(MotionTrackingDocument document, double at, double fps, int mode,
        double window, double zoom, bool automaticCrop = false, double cropWindow = 0, double cropMaxZoom = 0,
        double shotStart = double.NegativeInfinity, double shotEnd = double.PositiveInfinity, Vector2? manualCenter = null,
        double strength = 1, CompositeStabilizationModel model = default)
    {
        var trackedShot = FootageShotCuts.Bounds(document.shot_cuts, at);
        shotStart = Math.Max(shotStart, trackedShot.Start);
        shotEnd = Math.Min(shotEnd, trackedShot.End);
        var projection = StabilizedCameraProjection(document, at, fps, mode, window, zoom, shotStart, shotEnd,
            automaticCrop ? null : manualCenter, strength, model);
        if (projection == null || mode != 2 || !automaticCrop || CropBounds(projection) is not { } current) return projection;
        double half = current.Half;
        if (double.IsFinite(cropWindow) && cropWindow > 0)
        {
            cropWindow = Math.Min(4, cropWindow);
            double step = Math.Max(1 / fps, cropWindow / 5);
            foreach (int direction in new[] { -1, 1 })
                for (double offset = step; offset <= cropWindow + .000001; offset += step)
                {
                    double sampleTime = at + direction * offset;
                    if (sampleTime < shotStart || sampleTime >= shotEnd) break;
                    var sample = StabilizedCameraProjection(document, sampleTime, fps, mode, window, zoom, shotStart, shotEnd,
                        strength: strength, model: model);
                    if (sample == null || CropBounds(sample) is not { } bounds) break;
                    // Expand gradually toward the local safe crop as we move away from a tight frame.
                    double relax = Mathf.SmoothStep(0, 1, offset / cropWindow);
                    half = Math.Min(half, bounds.Half + (.5 - bounds.Half) * relax);
                }
        }
        if (double.IsFinite(cropMaxZoom) && cropMaxZoom > 0)
        {
            double maximum = Math.Max(1, cropMaxZoom);
            double manual = double.IsFinite(zoom) ? Math.Max(1, zoom) : 1;
            half = Math.Max(half, .5 * Math.Min(1, manual / maximum));
        }
        return ApplyCrop(projection, current.Center, half);
    }

    private static double[]? StabilizedCameraProjection(MotionTrackingDocument document, double at, double fps, int mode,
        double window, double zoom, double shotStart, double shotEnd, Vector2? manualCenter = null, double strength = 1,
        CompositeStabilizationModel model = default)
    {
        double tolerance = 1.1 / fps;
        bool camera = mode == 2 && model.Kind == CompositeStabilizationModel.CameraPath;
        var projection = camera
            ? CompositeStabilizationModel.FromCameraPath(document, at, fps, window, shotStart, shotEnd, model.Depth, model.Locked)
            : MotionTrackingWorkspace.ProjectionAt(document, at, tolerance, shotStart, shotEnd);
        if (projection == null || mode == 1) return projection == null ? null : FootagePlanarSolver.Inverse(projection);
        strength = ReadStabilizationStrength(strength);
        if (!camera && model.Locked && double.IsFinite(shotStart))
        {
            var reference = LockedPlanarReference(document, shotStart, shotEnd);
            if (reference == null || FootagePlanarSolver.Inverse(reference) is not { } inverse) return null;
            projection = FootagePlanarSolver.Multiply(projection, inverse);
        }
        if (!camera && !model.Locked && strength > 0 && double.IsFinite(window) && window > 0)
        {
            var corners = new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down };
            var sums = System.Array.ConvertAll(corners, point => FootagePlanarSolver.Map(projection, point));
            var moments = new Vector2[4];
            double total = 1, firstMoment = 0, secondMoment = 0;
            double step = Math.Max(1 / fps, window / 24);
            foreach (int direction in new[] { -1, 1 })
                for (double offset = step; offset <= window + .000001; offset += step)
                {
                    double sampleTime = at + offset * direction;
                    if (sampleTime < shotStart || sampleTime >= shotEnd) break;
                    var sample = MotionTrackingWorkspace.ProjectionAt(document, sampleTime, tolerance, shotStart, shotEnd);
                    if (sample == null) break;
                    var points = System.Array.ConvertAll(corners, point => FootagePlanarSolver.Map(sample, point));
                    if (System.Array.Exists(points, point => !point.IsFinite())) break;
                    double weight = Math.Exp(-2 * offset * offset / (window * window));
                    double t = offset * direction / window;
                    for (int index = 0; index < 4; index++)
                    {
                        sums[index] += points[index] * (float)weight;
                        moments[index] += points[index] * (float)(weight * t);
                    }
                    total += weight;
                    firstMoment += weight * t;
                    secondMoment += weight * t * t;
                }
            var pairs = new FootagePlanarSolver.PointPair[4];
            double determinant = total * secondMoment - firstMoment * firstMoment;
            for (int i = 0; i < 4; i++)
            {
                // The local trend retains steady pans and zoom even beside a cut with one-sided samples.
                var trend = determinant > 1e-8
                    ? (sums[i] * (float)secondMoment - moments[i] * (float)firstMoment) / (float)determinant
                    : sums[i] / (float)total;
                pairs[i] = new(corners[i], trend);
            }
            if (FootagePlanarSolver.Solve(pairs) is { } smoothed &&
                FootagePlanarSolver.Inverse(smoothed.Matrix) is { } destination)
                projection = FootagePlanarSolver.Multiply(projection, destination);
        }
        if (!camera) projection = model.Simplify(projection, document.camera_aspect);
        if (model.Maximum > 0)
        {
            float displacement = 0;
            foreach (var point in CompositeWarpNodes.UnitCorners)
                displacement = Math.Max(displacement, FootagePlanarSolver.Map(projection, point).DistanceTo(point));
            if (!float.IsFinite(displacement)) return null;
            if (displacement > model.Maximum) strength = Math.Min(strength, model.Maximum / displacement);
        }
        if (strength < 1) projection = BlendCorrection(projection, (float)strength);
        double half = double.IsFinite(zoom) && zoom > 1 ? .5 / zoom : .5;
        return ApplyCrop(projection, manualCenter ?? Vector2.One * .5f, half);
    }

    private static double[]? LockedPlanarReference(MotionTrackingDocument document, double start, double end)
    {
        var samples = document.planar_samples;
        int first = 0, last = samples.Count;
        while (first < last)
        {
            int middle = (first + last) / 2;
            using var sample = samples[middle];
            if (sample["time"].AsDouble() < start) first = middle + 1;
            else last = middle;
        }
        for (int i = first; i < samples.Count; i++)
        {
            using var sample = samples[i];
            double time = sample["time"].AsDouble();
            if (time >= end) break;
            if (MotionTrackingWorkspace.ProjectionAt(document, time, 0, start, end) is { } reference) return reference;
        }
        return null;
    }

    private static double ReadStabilizationStrength(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 1;

    private static double[] BlendCorrection(double[] projection, float amount)
    {
        if (amount <= 0) return [1, 0, 0, 0, 1, 0, 0, 0, 1];
        var corners = CompositeWarpNodes.UnitCorners;
        var pairs = new FootagePlanarSolver.PointPair[4];
        var adjusted = new Vector2[4];
        for (int i = 0; i < corners.Length; i++)
        {
            adjusted[i] = corners[i].Lerp(FootagePlanarSolver.Map(projection, corners[i]), amount);
            pairs[i] = new(corners[i], adjusted[i]);
        }
        if (CompositeWarpNodes.ValidCornerLayout(adjusted) &&
            FootagePlanarSolver.Solve(pairs) is { } fit) return fit.Matrix;
        return [1, 0, 0, 0, 1, 0, 0, 0, 1];
    }

    internal static double[] CropStabilizedFrame(double[] projection) =>
        CropBounds(projection) is { } crop ? ApplyCrop(projection, crop.Center, crop.Half) : projection;

    private static double[] ApplyCrop(double[] projection, Vector2 center, double half)
    {
        if (half >= .5 && center == new Vector2(.5f, .5f)) return projection;
        return FootagePlanarSolver.Multiply(projection, new[] { 2 * half, 0, center.X - half, 0, 2 * half, center.Y - half, 0, 0, 1 });
    }

    private static (Vector2 Center, double Half)? CropBounds(double[] projection)
    {
        var center = new Vector2(.5f, .5f);
        bool Inside(Vector2 point) => point.IsFinite() && point.X is > 0 and < 1 && point.Y is > 0 and < 1;
        if (!Inside(FootagePlanarSolver.Map(projection, center)))
        {
            if (FootagePlanarSolver.Inverse(projection) is not { } inverse) return null;
            center = FootagePlanarSolver.Map(inverse, center);
            if (!center.IsFinite()) return null;
        }
        double w = projection[6] * center.X + projection[7] * center.Y + projection[8];
        if (!double.IsFinite(w) || Math.Abs(w) < 1e-10) return null;
        int sign = Math.Sign(w);
        double half = .5;
        bool Limit(double a, double b, double c)
        {
            // A homography maps the valid frame to linear half-planes in output
            // coordinates once the sign of its denominator is fixed.
            double room = sign * (a * center.X + b * center.Y + c);
            if (room < 0 || !double.IsFinite(room)) return false;
            double slope = Math.Abs(a) + Math.Abs(b);
            if (slope > 1e-12) half = Math.Min(half, room / slope);
            return true;
        }
        if (!Limit(projection[6], projection[7], projection[8] - sign * 1e-10) ||
            !Limit(projection[0], projection[1], projection[2]) ||
            !Limit(projection[6] - projection[0], projection[7] - projection[1], projection[8] - projection[2]) ||
            !Limit(projection[3], projection[4], projection[5]) ||
            !Limit(projection[6] - projection[3], projection[7] - projection[4], projection[8] - projection[5]) ||
            half <= 1e-6)
            return null;
        return (center, half < .5 ? half * .9999 : half);
    }
}
