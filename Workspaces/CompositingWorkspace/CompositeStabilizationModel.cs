using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal readonly record struct CompositeStabilizationModel(int Kind, double Translation, double Rotation,
    double Scale, double Depth, double Maximum, bool Locked)
{
    internal const string Property = "stabilize_model";
    internal const int CameraPath = 5, Custom = 6, RotationOnly = 7;
    internal static readonly string[] Labels =
        ["Perspective", "Translation", "Translation + rotation", "Similarity", "Affine", "3D camera path", "Custom similarity", "Rotation only"];

    internal static CompositeStabilizationModel Read(Settings settings)
    {
        double Range(string key, double fallback, double maximum)
        {
            double value = settings.GetValueOrDefault(key, fallback).AsDouble();
            return double.IsFinite(value) ? Math.Clamp(value, 0, maximum) : fallback;
        }
        return new(Math.Clamp(settings.GetValueOrDefault(Property, 0).AsInt32(), 0, Labels.Length - 1),
            Range("stabilize_translation_weight", 1, 1), Range("stabilize_rotation_weight", 1, 1),
            Range("stabilize_scale_weight", 1, 1), Range("stabilize_reference_depth", 0, 100_000),
            Range("stabilize_max_correction", 0, 2), settings.GetValueOrDefault("stabilize_lock_reference", false).AsBool());
    }

    internal double[] Simplify(double[] projection, double aspect)
    {
        if (Kind is 0 or CameraPath) return projection;
        if (!double.IsFinite(aspect) || aspect is < .05 or > 20) aspect = 1;
        var center = Vector2.One / 2;
        var middle = FootagePlanarSolver.Map(projection, center);
        if (!middle.IsFinite()) return Identity();
        if (Kind == 1) return [1, 0, middle.X - .5, 0, 1, middle.Y - .5, 0, 0, 1];
        var x = (FootagePlanarSolver.Map(projection, center + Vector2.Right * .05f) -
            FootagePlanarSolver.Map(projection, center - Vector2.Right * .05f)) * 10;
        var y = (FootagePlanarSolver.Map(projection, center + Vector2.Down * .05f) -
            FootagePlanarSolver.Map(projection, center - Vector2.Down * .05f)) * 10;
        if (!x.IsFinite() || !y.IsFinite() || x.Cross(y) <= 1e-6f) return Identity();
        double a = x.X, b = y.X, c = x.Y, d = y.Y;
        if (Kind != 4)
        {
            double direct = a + d, cross = c / aspect - b * aspect;
            double gain = Kind is 2 or RotationOnly ? 1 : Math.Clamp(Math.Sqrt(direct * direct + cross * cross) / 2, .15, 8);
            double angle = Math.Atan2(cross, direct);
            if (Kind == Custom)
            {
                angle *= Rotation;
                gain = Math.Pow(gain, Scale);
                middle = center.Lerp(middle, (float)Translation);
            }
            if (Kind == RotationOnly) middle = center;
            a = d = Math.Cos(angle) * gain;
            b = -Math.Sin(angle) * gain / aspect;
            c = Math.Sin(angle) * gain * aspect;
        }
        return [a, b, middle.X - .5 * (a + b), c, d, middle.Y - .5 * (c + d), 0, 0, 1];
    }

    internal static double[]? FromCameraPath(MotionTrackingDocument track, double at, double fps,
        double window, double shotStart, double shotEnd, double depth, bool locked)
    {
        var lens = MotionTrackingWorkspace.Lens(track);
        if (!FootageCameraCalibration.Valid(lens) || lens.HasDistortion ||
            MotionTrackingWorkspace.CameraAt(track, at, 1.1 / fps) is not { } current || !current.IsFinite()) return null;
        if (!locked && (!double.IsFinite(window) || window <= 0)) return Identity();
        var target = current;
        if (locked)
        {
            int first = 0, end = track.camera_samples.Count;
            while (first < end)
            {
                int index = (first + end) / 2;
                if (track.camera_samples[index]["time"].AsDouble() < shotStart) first = index + 1;
                else end = index;
            }
            if (first >= track.camera_samples.Count) return null;
            using var reference = track.camera_samples[first];
            if (reference["time"].AsDouble() >= shotEnd) return null;
            target = reference["pose"].AsTransform3D();
            if (!target.IsFinite()) return null;
        }
        else
        {
            double total = 1;
            double step = Math.Max(1 / fps, window / 24);
            for (int tick = 1; tick <= 24 && tick * step <= window + .000001; tick++)
            {
                double offset = tick * step;
                double weight = Math.Exp(-2 * offset * offset / (window * window));
                for (int direction = -1; direction <= 1; direction += 2)
                {
                    double sample = at + direction * offset;
                    if (sample < shotStart || sample >= shotEnd ||
                        MotionTrackingWorkspace.CameraAt(track, sample, 1.1 / fps) is not { } pose || !pose.IsFinite()) continue;
                    total += weight;
                    target = target.InterpolateWith(pose, (float)(weight / total));
                }
            }
        }
        return BetweenCameraPoses(lens, current, target, depth);
    }

    internal static double[]? BetweenCameraPoses(FootageCameraCalibration.Intrinsics lens, Transform3D current,
        Transform3D target, double depth)
    {
        if (depth <= 0) target.Origin = current.Origin;
        float distance = depth > 0 ? (float)depth : 1;
        var corners = CompositeWarpNodes.UnitCorners;
        var pairs = new FootagePlanarSolver.PointPair[4];
        for (int i = 0; i < corners.Length; i++)
        {
            var ray = FootageCameraCalibration.WorldRay(lens, target, corners[i]);
            float forward = ray.Dot(-target.Basis.Z.Normalized());
            if (!float.IsFinite(forward) || forward <= 1e-5) return null;
            var world = target.Origin + ray * (distance / forward);
            var point = FootageCameraCalibration.Project(lens, current, world);
            if (!point.IsFinite()) return null;
            pairs[i] = new(corners[i], point);
        }
        return FootagePlanarSolver.Solve(pairs) is { } fit ? fit.Matrix : null;
    }

    private static double[] Identity() => [1, 0, 0, 0, 1, 0, 0, 0, 1];
}
