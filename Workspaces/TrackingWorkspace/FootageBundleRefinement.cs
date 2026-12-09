using Godot;
using System;
using System.Linq;
using System.Threading;

internal static class FootageBundleRefinement
{
    internal readonly record struct Observation(int Camera, int Landmark, Vector2 Pixel);
    internal readonly record struct Result(Transform3D[] Cameras, Vector3[] Landmarks,
        FootageCameraCalibration.Intrinsics Lens, double Before, double After);

    internal static Result? Solve(FootageCameraCalibration.Intrinsics lens, Transform3D[] poses, Vector3[] points,
        bool[] anchors, Observation[] observations, double threshold, CancellationToken cancellation,
        bool refineTangential = false, bool refineIntrinsics = false)
    {
        if (poses.Length < 3 || points.Length < 6 || anchors.Length != poses.Length || anchors.Count(anchor => anchor) < 2 ||
            observations.Length == 0 || !(threshold > 0) || !double.IsFinite(threshold)) return null;
        var cameras = (Transform3D[])poses.Clone();
        var landmarks = (Vector3[])points.Clone();
        var atCamera = observations.ToLookup(row => row.Camera);
        var atLandmark = observations.ToLookup(row => row.Landmark);
        double cutoff = threshold * threshold * 4;
        double Residual(Transform3D camera, Vector3 point, Vector2 observed)
        {
            double distance = FootageCameraCalibration.Project(lens, camera, point).DistanceSquaredTo(observed);
            return double.IsFinite(distance) ? Math.Min(distance, cutoff) : cutoff;
        }
        double Score() => observations.Average(row => Residual(cameras[row.Camera], landmarks[row.Landmark], row.Pixel));
        double initial = Score(), previous = initial;

        for (int iteration = 0; iteration < 5; iteration++)
        {
            if (refineIntrinsics)
            {
                cancellation.ThrowIfCancellationRequested();
                if (IntrinsicStep(lens, cameras, landmarks, observations, threshold, cancellation) is { } correction)
                {
                    var original = lens;
                    double lensError = Score();
                    for (double rate = 1; rate >= .125; rate *= .5)
                    {
                        double focal = original.Fy * Math.Exp(rate * correction[0]);
                        var candidate = original with
                        {
                            VerticalFov = Math.Clamp(360 / Math.PI * Math.Atan(.5 / focal), 5, 170),
                            Principal = original.Principal + new Vector2((float)(rate * correction[1]), (float)(rate * correction[2])),
                            K1 = Math.Clamp(original.K1 + rate * correction[3], -1, 1),
                            K2 = Math.Clamp(original.K2 + rate * correction[4], -1, 1)
                        };
                        if (!UsableLens(candidate)) continue;
                        lens = candidate;
                        if (Score() < lensError - 1e-10) break;
                        lens = original;
                    }
                }
            }
            if (refineTangential)
            {
                cancellation.ThrowIfCancellationRequested();
                var correction = TangentialStep(lens, cameras, landmarks, observations, threshold, cancellation);
                var original = lens;
                double initialLens = Score();
                for (double rate = 1; rate >= .125; rate *= .5)
                {
                    var candidate = original with
                    {
                        P1 = Math.Clamp(original.P1 + correction.X * rate, -.15, .15),
                        P2 = Math.Clamp(original.P2 + correction.Y * rate, -.15, .15)
                    };
                    if (candidate == original) break;
                    if (refineIntrinsics && !UsableLens(candidate)) continue;
                    lens = candidate;
                    if (Score() < initialLens - 1e-10) break;
                    lens = original;
                }
            }
            for (int i = 0; i < landmarks.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var measurements = atLandmark[i].ToArray();
                if (measurements.Length < 3) continue;
                var position = landmarks[i];
                double Cost(Vector3 point) => measurements.Sum(row => Residual(cameras[row.Camera], point, row.Pixel));
                var rays = measurements.Select(row => new FootageTriangulation.Observation(cameras[row.Camera], row.Pixel)).ToArray();
                if (FootageTriangulation.Solve(lens, rays, (float)(2 * threshold), cancellation) is { } triangulated &&
                    Cost(triangulated.World) < Cost(position)) position = triangulated.World;
                for (int step = 0; step < 4; step++)
                {
                    Vector3 delta = LandmarkStep(lens, cameras, measurements, position, cutoff);
                    if (!delta.IsFinite() || delta.IsZeroApprox()) break;
                    double cost = Cost(position);
                    bool changed = false;
                    for (float rate = 1; rate >= .125f; rate *= .5f)
                    {
                        var test = position + delta * rate;
                        if (Cost(test) >= cost) continue;
                        position = test;
                        changed = true;
                        break;
                    }
                    if (!changed) break;
                }
                landmarks[i] = position;
            }
            for (int i = 0; i < cameras.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (anchors[i]) continue;
                var measurements = atCamera[i].Select(row =>
                    new FootageCameraResection.Observation(landmarks[row.Landmark], row.Pixel)).ToArray();
                if (measurements.Length < 6) continue;
                if (FootageCameraResection.Solve(lens, measurements, cameras[i], threshold, cancellation) is not { } candidate) continue;
                double Cost(Transform3D pose) => measurements.Sum(row => Residual(pose, row.World, row.Pixel));
                if (Cost(candidate.Camera) < Cost(cameras[i])) cameras[i] = candidate.Camera;
            }
            double error = Score();
            if (previous - error < 1e-10) break;
            previous = error;
        }
        double final = Score();
        return final < initial - 1e-10 ? new Result(cameras, landmarks, lens, Math.Sqrt(initial), Math.Sqrt(final)) : null;
    }

    private static bool UsableLens(FootageCameraCalibration.Intrinsics lens)
    {
        if (lens.Principal.X is < .05f or > .95f || lens.Principal.Y is < .05f or > .95f) return false;
        for (int y = 0; y <= 2; y++)
        for (int x = 0; x <= 2; x++)
            if (!FootageCameraCalibration.Undistort(lens, new Vector2(x * .5f, y * .5f)).IsFinite()) return false;
        return true;
    }

    private static double[]? IntrinsicStep(FootageCameraCalibration.Intrinsics lens, Transform3D[] cameras,
        Vector3[] points, Observation[] observations, double threshold, CancellationToken cancellation)
    {
        const int dimensions = 5;
        var normal = new double[dimensions, dimensions + 1];
        var inverse = cameras.Select(camera => camera.AffineInverse()).ToArray();
        Span<Vector2> jacobian = stackalloc Vector2[dimensions];
        Vector2 minimum = Vector2.Inf, maximum = -Vector2.Inf;
        var frames = new bool[cameras.Length];
        int count = 0;
        foreach (var observation in observations)
        {
            cancellation.ThrowIfCancellationRequested();
            Vector3 local = inverse[observation.Camera] * points[observation.Landmark];
            Vector2 predicted = FootageCameraCalibration.ProjectCameraSpace(lens, local);
            Vector2 residual = observation.Pixel - predicted;
            float error = residual.Length();
            if (!float.IsFinite(error) || error > threshold * 6) continue;
            double x = -local.X / local.Z, y = local.Y / local.Z, radius = x * x + y * y;
            var focalRay = new Vector2((float)(lens.Fx * x), (float)(lens.Fy * y));
            jacobian[0] = predicted - lens.Principal;
            jacobian[1] = Vector2.Right;
            jacobian[2] = Vector2.Down;
            jacobian[3] = focalRay * (float)radius;
            jacobian[4] = focalRay * (float)(radius * radius);
            double weight = Math.Min(1, threshold / Math.Max(1e-8, error));
            for (int row = 0; row < dimensions; row++)
            {
                for (int col = 0; col < dimensions; col++)
                    normal[row, col] += jacobian[row].Dot(jacobian[col]) * weight;
                normal[row, dimensions] += jacobian[row].Dot(residual) * weight;
            }
            minimum = minimum.Min(observation.Pixel);
            maximum = maximum.Max(observation.Pixel);
            frames[observation.Camera] = true;
            count++;
        }
        if (count < 24 || frames.Count(used => used) < 3 || (maximum - minimum).X < .25f || (maximum - minimum).Y < .25f)
            return null;

        var scale = new double[dimensions];
        for (int row = 0; row < dimensions; row++)
        {
            if (normal[row, row] < 1e-8 || !double.IsFinite(normal[row, row])) return null;
            scale[row] = Math.Sqrt(normal[row, row]);
        }
        for (int row = 0; row < dimensions; row++)
        {
            for (int col = 0; col < dimensions; col++) normal[row, col] /= scale[row] * scale[col];
            normal[row, dimensions] /= scale[row];
        }
        if (!FootageCameraResection.Eliminate(normal)) return null;
        var result = new double[dimensions];
        double[] maximumStep = { .08, .025, .025, .1, .1 };
        double step = 1;
        for (int row = 0; row < dimensions; row++)
        {
            result[row] = normal[row, dimensions] / scale[row];
            if (!double.IsFinite(result[row])) return null;
            if (Math.Abs(result[row]) > maximumStep[row]) step = Math.Min(step, maximumStep[row] / Math.Abs(result[row]));
        }
        for (int row = 0; row < dimensions; row++) result[row] *= step;
        return result;
    }

    private static Vector2 TangentialStep(FootageCameraCalibration.Intrinsics lens, Transform3D[] cameras,
        Vector3[] points, Observation[] observations, double threshold, CancellationToken cancellation)
    {
        double xx = 0, xy = 0, yy = 0, zx = 0, zy = 0;
        int count = 0;
        var inverses = cameras.Select(camera => camera.AffineInverse()).ToArray();
        foreach (var row in observations)
        {
            cancellation.ThrowIfCancellationRequested();
            var point = points[row.Landmark];
            var local = inverses[row.Camera] * point;
            if (!local.IsFinite() || local.Z >= -.00001f) continue;
            var predicted = FootageCameraCalibration.Project(lens, cameras[row.Camera], point);
            var residual = row.Pixel - predicted;
            float error = residual.Length();
            if (!float.IsFinite(error) || error > threshold * 6) continue;
            double x = -local.X / local.Z, y = local.Y / local.Z, radius = x * x + y * y;
            if (radius < .001) continue;
            double u1 = lens.Fx * 2 * x * y, v1 = lens.Fy * (radius + 2 * y * y);
            double u2 = lens.Fx * (radius + 2 * x * x), v2 = lens.Fy * 2 * x * y;
            double weight = Math.Min(1, threshold / Math.Max(1e-8, error));
            count++;
            xx += weight * (u1 * u1 + v1 * v1);
            xy += weight * (u1 * u2 + v1 * v2);
            yy += weight * (u2 * u2 + v2 * v2);
            zx += weight * (u1 * residual.X + v1 * residual.Y);
            zy += weight * (u2 * residual.X + v2 * residual.Y);
        }
        double determinant = xx * yy - xy * xy;
        if (count < 18 || determinant <= (xx + yy) * (xx + yy) * 1e-4 || determinant < 1e-8) return Vector2.Zero;
        return new Vector2((float)((yy * zx - xy * zy) / determinant), (float)((xx * zy - xy * zx) / determinant))
            .LimitLength(.05f);
    }

    private static Vector3 LandmarkStep(FootageCameraCalibration.Intrinsics lens, Transform3D[] cameras,
        Observation[] observations, Vector3 point, double cutoff)
    {
        var normal = new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero);
        Vector3 rhs = Vector3.Zero;
        float epsilon = Math.Max(.00001f, .0002f * observations.Average(row => cameras[row.Camera].Origin.DistanceTo(point)));
        foreach (var row in observations)
        {
            var camera = cameras[row.Camera];
            var predicted = FootageCameraCalibration.Project(lens, camera, point);
            var residual = row.Pixel - predicted;
            if (!residual.IsFinite() || residual.LengthSquared() >= cutoff) continue;
            Vector2 Derivative(Vector3 axis) => (FootageCameraCalibration.Project(lens, camera, point + axis * epsilon) - predicted) / epsilon;
            var x = Derivative(Vector3.Right);
            var y = Derivative(Vector3.Up);
            var z = Derivative(Vector3.Back);
            if (!x.IsFinite() || !y.IsFinite() || !z.IsFinite()) continue;
            var u = new Vector3(x.X, y.X, z.X);
            var v = new Vector3(x.Y, y.Y, z.Y);
            normal.X += u * u.X + v * v.X;
            normal.Y += u * u.Y + v * v.Y;
            normal.Z += u * u.Z + v * v.Z;
            rhs += u * residual.X + v * residual.Y;
        }
        return Mathf.Abs(normal.Determinant()) > 1e-12f ? normal.Inverse() * rhs : Vector3.Zero;
    }
}
