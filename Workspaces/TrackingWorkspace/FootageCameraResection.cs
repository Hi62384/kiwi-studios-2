using Godot;
using System;
using System.Linq;
using System.Threading;

internal static class FootageCameraResection
{
    internal readonly record struct Observation(Vector3 World, Vector2 Pixel);
    internal readonly record struct Result(Transform3D Camera, int Inliers, double Error);

    internal static Result? Solve(FootageCameraCalibration.Intrinsics lens, Observation[] points,
        Transform3D initial, double tolerance, CancellationToken cancellation)
    {
        if (!FootageCameraCalibration.Valid(lens) || !FootageCameraCalibration.ValidCamera(initial) ||
            !double.IsFinite(tolerance) || tolerance <= 0) return null;
        points = points.Where(point => point.World.IsFinite() && point.Pixel.IsFinite()).ToArray();
        if (points.Length < 6) return null;
        var camera = initial;
        float sceneScale = 0;
        foreach (var point in points) sceneScale += camera.Origin.DistanceTo(point.World);
        sceneScale /= points.Length;
        if (!(sceneScale > .00001f) || !float.IsFinite(sceneScale)) return null;
        var jacobian = new Vector2[6];
        var shifted = new Transform3D[6];
        var fitting = points;
        const int refinementStart = 10;
        const double epsilon = .0002;
        for (int iteration = 0; iteration < 28; iteration++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (iteration == refinementStart)
            {
                var candidates = points.Where(point =>
                    FootageCameraCalibration.Project(lens, camera, point.World).DistanceTo(point.Pixel) <= 2 * tolerance).ToArray();
                if (candidates.Length >= Math.Max(6, (points.Length + 1) / 2)) fitting = candidates;
            }
            double robustLimit = (iteration < 6 ? 4 : 1.5) * tolerance;
            double cost = Cost(camera, robustLimit);
            for (int axis = 0; axis < shifted.Length; axis++)
            {
                var offset = Vector3.Zero;
                offset[axis % 3] = (float)epsilon;
                shifted[axis] = axis < 3
                    ? new Transform3D(camera.Basis, camera.Origin + offset * sceneScale)
                    : new Transform3D(Basis.FromEuler(offset) * camera.Basis, camera.Origin);
            }
            var system = new double[6, 7];
            int visible = 0;
            foreach (var point in fitting)
            {
                var pixel = FootageCameraCalibration.Project(lens, camera, point.World);
                if (!pixel.IsFinite()) continue;
                var residual = point.Pixel - pixel;
                double distance = residual.Length();
                double weight = distance <= robustLimit ? 1 : robustLimit / distance;
                bool valid = true;
                for (int axis = 0; axis < shifted.Length; axis++)
                {
                    var projection = FootageCameraCalibration.Project(lens, shifted[axis], point.World);
                    if (!projection.IsFinite()) { valid = false; break; }
                    jacobian[axis] = (projection - pixel) / (float)epsilon;
                }
                if (!valid) continue;
                visible++;
                for (int row = 0; row < 6; row++)
                {
                    for (int column = 0; column < 6; column++)
                        system[row, column] += jacobian[row].Dot(jacobian[column]) * weight;
                    system[row, 6] += jacobian[row].Dot(residual) * weight;
                }
            }
            if (visible < 6 || !Eliminate(system)) return null;
            var translation = new Vector3((float)system[0, 6], (float)system[1, 6], (float)system[2, 6]);
            var rotation = new Vector3((float)system[3, 6], (float)system[4, 6], (float)system[5, 6]);
            if (!translation.IsFinite() || !rotation.IsFinite()) return null;
            if (translation.LengthSquared() + rotation.LengthSquared() < 1e-12f && iteration >= refinementStart) break;
            bool advanced = false;
            for (float step = 1; step >= .03125f; step *= .5f)
            {
                var candidate = new Transform3D((Basis.FromEuler(rotation * step) * camera.Basis).Orthonormalized(),
                    camera.Origin + translation * (sceneScale * step));
                double candidateCost = Cost(candidate, robustLimit);
                if (candidateCost >= cost) continue;
                camera = candidate;
                advanced = true;
                break;
            }
            if (!advanced && iteration >= refinementStart) break;
        }

        int inliers = 0;
        double squaredError = 0;
        Vector2 mean = Vector2.Zero;
        foreach (var point in points)
        {
            double distance = FootageCameraCalibration.Project(lens, camera, point.World).DistanceTo(point.Pixel);
            if (!double.IsFinite(distance) || distance > tolerance) continue;
            inliers++;
            mean += point.Pixel;
            squaredError += distance * distance;
        }
        if (inliers < Math.Max(6, (points.Length + 1) / 2)) return null;
        mean /= inliers;
        double xx = 0, yy = 0, xy = 0;
        foreach (var point in points)
        {
            double distance = FootageCameraCalibration.Project(lens, camera, point.World).DistanceTo(point.Pixel);
            if (!double.IsFinite(distance) || distance > tolerance) continue;
            var offset = point.Pixel - mean;
            xx += offset.X * offset.X;
            yy += offset.Y * offset.Y;
            xy += offset.X * offset.Y;
        }
        double minorVariance = (xx + yy - Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy)) / (2 * inliers);
        return minorVariance >= 4 * tolerance * tolerance && FootageCameraCalibration.ValidCamera(camera)
            ? new Result(camera, inliers, Math.Sqrt(squaredError / inliers))
            : null;

        double Cost(Transform3D pose, double limit)
        {
            double total = 0;
            foreach (var point in fitting)
            {
                double distance = FootageCameraCalibration.Project(lens, pose, point.World).DistanceTo(point.Pixel);
                if (!double.IsFinite(distance)) distance = 1;
                total += distance <= limit ? .5 * distance * distance : limit * (distance - .5 * limit);
            }
            return total;
        }
    }

    internal static bool Eliminate(double[,] system)
    {
        int size = system.GetLength(0);
        for (int column = 0; column < size; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < size; row++)
                if (Math.Abs(system[row, column]) > Math.Abs(system[pivot, column])) pivot = row;
            double value = system[pivot, column];
            if (Math.Abs(value) < 1e-10 || !double.IsFinite(value)) return false;
            for (int k = column; k <= size; k++)
                (system[column, k], system[pivot, k]) = (system[pivot, k], system[column, k]);
            for (int k = column; k <= size; k++) system[column, k] /= value;
            for (int row = 0; row < size; row++)
            {
                if (row == column) continue;
                double factor = system[row, column];
                for (int k = column; k <= size; k++) system[row, k] -= factor * system[column, k];
            }
        }
        return true;
    }
}
