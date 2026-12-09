using Godot;
using System;
using System.Collections.Generic;

public partial class CompositingEvaluator
{
    private readonly record struct ShotCropKey(ulong Tracking, int Samples, double Start, double End,
        double Fps, double Window, double Zoom, double Maximum, double Strength, CompositeStabilizationModel Model);
    private readonly record struct FrameCrop(Vector2 Center, double Half);
    private readonly record struct CropPlane(double X, double Y, double Offset)
    {
        internal double Room(Vector2 point, double half) =>
            X * point.X + Y * point.Y + Offset - half * (Math.Abs(X) + Math.Abs(Y));
    }

    private readonly Dictionary<ShotCropKey, FrameCrop?> _shotCrops = new();

    private double[]? ShotProjection(MotionTrackingDocument document, double at, double fps, double window,
        double zoom, double maximum, double start, double end, double strength, CompositeStabilizationModel model)
    {
        var (shotStart, shotEnd) = FootageShotCuts.Bounds(document.shot_cuts, at);
        start = Math.Max(start, shotStart);
        end = Math.Min(end, shotEnd);
        var projection = StabilizedCameraProjection(document, at, fps, 2, window, zoom, start, end, strength: strength, model: model);
        if (projection == null) return null;
        var samples = model.Kind == CompositeStabilizationModel.CameraPath ? document.camera_samples : document.planar_samples;
        var key = new ShotCropKey(document.GetInstanceId(), samples.Count, start, end, fps, window, zoom, maximum, strength, model);
        if (!_shotCrops.TryGetValue(key, out var crop))
        {
            if (_shotCrops.Count >= 12) _shotCrops.Clear();
            crop = FitShotCrop(document, fps, window, zoom, start, end, strength, model);
            _shotCrops.Add(key, crop);
        }
        if (crop is not { } fixedCrop) return projection;
        double half = fixedCrop.Half;
        if (double.IsFinite(maximum) && maximum > 0)
        {
            double manual = double.IsFinite(zoom) ? Math.Max(1, zoom) : 1;
            half = Math.Max(half, .5 * Math.Min(1, manual / Math.Max(1, maximum)));
        }
        return ApplyCrop(projection, fixedCrop.Center, half);
    }

    private static FrameCrop? FitShotCrop(MotionTrackingDocument document, double fps, double window, double zoom,
        double start, double end, double strength, CompositeStabilizationModel model)
    {
        const int sampleLimit = 180;
        var samples = model.Kind == CompositeStabilizationModel.CameraPath ? document.camera_samples : document.planar_samples;
        int first = LowerBound(start);
        int last = LowerBound(end);
        int available = last - first;
        if (available <= 0) return null;
        int checks = Math.Min(sampleLimit, available);
        var planes = new List<CropPlane>(checks * 5);
        for (int i = 0; i < checks; i++)
        {
            int sample = first + (int)(i * (long)(available - 1) / Math.Max(1, checks - 1));
            double time = Time(sample);
            if (!double.IsFinite(time)) continue;
            var projection = StabilizedCameraProjection(document, time, fps, 2, window, zoom, start, end, strength: strength, model: model);
            if (projection == null || FootagePlanarSolver.Inverse(projection) is not { } inverse)
                continue;
            var center = FootagePlanarSolver.Map(inverse, Vector2.One * .5f);
            if (!center.IsFinite()) continue;
            double w = projection[6] * center.X + projection[7] * center.Y + projection[8];
            if (!double.IsFinite(w) || Math.Abs(w) < 1e-10) continue;
            int sign = Math.Sign(w);
            Add(projection[0], projection[1], projection[2]);
            Add(projection[6] - projection[0], projection[7] - projection[1], projection[8] - projection[2]);
            Add(projection[3], projection[4], projection[5]);
            Add(projection[6] - projection[3], projection[7] - projection[4], projection[8] - projection[5]);
            Add(projection[6], projection[7], projection[8] - sign * 1e-10);

            void Add(double x, double y, double offset)
            {
                double scale = Math.Abs(x) + Math.Abs(y);
                if (double.IsFinite(scale) && scale > 1e-12 && double.IsFinite(offset))
                    planes.Add(new CropPlane(sign * x / scale, sign * y / scale, sign * offset / scale));
            }
        }
        if (planes.Count == 0) return null;

        // A crop is valid when all four of its corners satisfy every frame's
        // projective bounds. Shrinking the feasible half-planes finds valid centers.
        var a = new List<Vector2>(12);
        var b = new List<Vector2>(12);
        var middle = Vector2.One * .5f;
        if (planes.TrueForAll(plane => plane.Room(middle, .5) >= 0))
            return new FrameCrop(middle, .5);
        Vector2 bestCenter = middle;
        double low = 0, high = .5;
        for (int iteration = 0; iteration < 16; iteration++)
        {
            double half = (low + high) * .5;
            float edge = (float)half;
            a.Clear();
            a.Add(new Vector2(edge, edge));
            a.Add(new Vector2(1 - edge, edge));
            a.Add(new Vector2(1 - edge, 1 - edge));
            a.Add(new Vector2(edge, 1 - edge));
            bool centerValid = true;
            foreach (var plane in planes)
            {
                ClipCrop(a, b, plane, half);
                (a, b) = (b, a);
                if (a.Count == 0) break;
                if (plane.Room(middle, half) < 0) centerValid = false;
            }
            if (a.Count == 0)
            {
                high = half;
                continue;
            }
            low = half;
            var sum = Vector2.Zero;
            foreach (var point in a) sum += point;
            bestCenter = centerValid ? middle : sum / a.Count;
        }
        return low > .0001 ? new FrameCrop(bestCenter, low * .9999) : null;

        double Time(int index)
        {
            using var entry = samples[index];
            return entry.GetValueOrDefault("time", double.NaN).AsDouble();
        }
        int LowerBound(double time)
        {
            int left = 0, right = samples.Count;
            while (left < right)
            {
                int index = left + (right - left) / 2;
                if (Time(index) < time) left = index + 1;
                else right = index;
            }
            return left;
        }
    }

    private static void ClipCrop(List<Vector2> input, List<Vector2> output, CropPlane plane, double half)
    {
        output.Clear();
        Vector2 previous = input[^1];
        double lastRoom = plane.Room(previous, half);
        foreach (var point in input)
        {
            double room = plane.Room(point, half);
            if ((room >= 0) != (lastRoom >= 0))
                output.Add(previous.Lerp(point, (float)(lastRoom / (lastRoom - room))));
            if (room >= 0) output.Add(point);
            previous = point;
            lastRoom = room;
        }
    }
}
