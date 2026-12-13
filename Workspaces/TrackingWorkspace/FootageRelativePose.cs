using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static class FootageRelativePose
{
    internal readonly record struct Pair(string Id, Vector2 First, Vector2 Second);
    internal readonly record struct ScenePoint(string Id, Vector3 World, double Error);
    internal readonly record struct Result(Transform3D Camera, ScenePoint[] Points, double Error);
    internal readonly record struct Frame(double Time, Dictionary<string, Vector2> Points);
    internal readonly record struct ViewPair(double First, double Second, Result Solution);
    private readonly record struct Calibrated(Pair Source, Vector3 First, Vector3 Second);

    internal static ViewPair? FindViews(FootageCameraCalibration.Intrinsics lens, Frame[] ordered, double baseline,
        double tolerance, CancellationToken cancellation)
    {
        if (ordered.Length < 2) return null;
        int count = Math.Min(12, ordered.Length);
        var sampled = Enumerable.Range(0, count).Select(index => ordered[index * (ordered.Length - 1) / (count - 1)]).ToArray();
        var candidates = new List<(double First, double Second, Pair[] Pairs)>();
        for (int i = 0; i < sampled.Length; i++)
        for (int j = i + 1; j < sampled.Length; j++)
        {
            var a = sampled[i];
            var b = sampled[j];
            if (b.Time - a.Time <= .00001) continue;
            var pairs = a.Points.Where(point => b.Points.ContainsKey(point.Key))
                .Select(point => new Pair(point.Key, point.Value, b.Points[point.Key])).ToArray();
            if (pairs.Length >= 8) candidates.Add((a.Time, b.Time, pairs));
        }
        ViewPair? best = null;
        foreach (var candidate in candidates.OrderByDescending(pair => pair.Pairs.Length)
            .ThenByDescending(pair => pair.Second - pair.First).Take(16))
        {
            cancellation.ThrowIfCancellationRequested();
            if (best is { } current && candidate.Pairs.Length < current.Solution.Points.Length) break;
            if (Solve(lens, candidate.Pairs, baseline, tolerance, cancellation) is not { } solution) continue;
            if (best == null || solution.Points.Length > best.Value.Solution.Points.Length ||
                solution.Points.Length == best.Value.Solution.Points.Length && solution.Error < best.Value.Solution.Error)
                best = new ViewPair(candidate.First, candidate.Second, solution);
        }
        return best;
    }

    internal static Result? Solve(FootageCameraCalibration.Intrinsics lens, IEnumerable<Pair> source,
        double baseline, double tolerance, CancellationToken cancellation = default)
    {
        if (!FootageCameraCalibration.Valid(lens) || !double.IsFinite(baseline) || baseline <= 0 ||
            !double.IsFinite(tolerance) || tolerance <= 0) return null;
        static Vector3 Homogeneous(Vector3 ray) => new(ray.X / -ray.Z, ray.Y / -ray.Z, 1);
        var pairs = source.Where(pair => pair.First.IsFinite() && pair.Second.IsFinite() && !string.IsNullOrEmpty(pair.Id))
            .DistinctBy(pair => pair.Id).Take(128).Select(pair => new Calibrated(pair,
            Homogeneous(FootageCameraCalibration.WorldRay(lens, Transform3D.Identity, pair.First)),
            Homogeneous(FootageCameraCalibration.WorldRay(lens, Transform3D.Identity, pair.Second))))
            .Where(pair => pair.First.IsFinite() && pair.Second.IsFinite()).ToArray();
        if (pairs.Length < 8) return null;
        // An uncalibrated scene plane or pure camera rotation can explain
        // the same correspondences with a homography. Do not invent depth.
        cancellation.ThrowIfCancellationRequested();
        if (HomographyDominated(pairs, lens, tolerance)) return null;
        int required = Math.Max(8, (int)Math.Ceiling(pairs.Length * .6));
        double angularTolerance = tolerance * Math.Tan(Mathf.DegToRad(lens.VerticalFov) / 2) * Math.Max(2, lens.Aspect * 2);
        double outlierCost = angularTolerance * angularTolerance;
        var random = new Random(314159);
        Calibrated[] best = Array.Empty<Calibrated>();
        double bestError = double.PositiveInfinity;
        int[] positions = Enumerable.Range(0, pairs.Length).ToArray();
        for (int iteration = 0; iteration < (pairs.Length == 8 ? 1 : 128); iteration++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int index = 0; index < 8; index++)
            {
                int pick = random.Next(index, positions.Length);
                (positions[index], positions[pick]) = (positions[pick], positions[index]);
            }
            if (Fit(positions.Take(8).Select(index => pairs[index]).ToArray()) is not { } guess) continue;
            var matching = new List<Calibrated>();
            double total = 0;
            foreach (var pair in pairs)
            {
                var nextLine = guess * pair.First;
                var previousLine = guess.Transposed() * pair.Second;
                double distance = nextLine.Dot(pair.Second);
                double error = distance * distance / Math.Max(1e-12,
                    nextLine.X * nextLine.X + nextLine.Y * nextLine.Y + previousLine.X * previousLine.X + previousLine.Y * previousLine.Y);
                total += Math.Min(error, outlierCost);
                if (error > outlierCost) continue;
                matching.Add(pair);
            }
            if (matching.Count < required || total >= bestError) continue;
            best = matching.ToArray();
            bestError = total;
        }
        if (best.Length < required || Fit(best) is not { } essential) return null;
        cancellation.ThrowIfCancellationRequested();
        if (best.Length != pairs.Length && HomographyDominated(best, lens, tolerance)) return null;

        var covariance = essential.Transposed() * essential;
        var rows = new double[3, 3];
        for (int col = 0; col < 3; col++)
            for (int row = 0; row < 3; row++) rows[row, col] = covariance[col][row];
        var vectors = Eigenvectors(rows, out var order);
        Vector3 Axis(int axis) => new((float)vectors[0, order[axis]], (float)vectors[1, order[axis]], (float)vectors[2, order[axis]]);
        var v1 = Axis(2).Normalized();
        var v2 = Axis(1).Normalized();
        var u1 = (essential * v1).Normalized();
        var second = essential * v2;
        var u2 = (second - u1 * second.Dot(u1)).Normalized();
        if (u1.IsZeroApprox() || u2.IsZeroApprox()) return null;
        var u3 = u1.Cross(u2);
        var u = new Basis(u1, u2, u3);
        var vt = new Basis(v1, v2, v1.Cross(v2)).Transposed();
        var turn = new Basis(Vector3.Up, Vector3.Left, Vector3.Back);
        var flip = new Basis(Vector3.Right, Vector3.Up, Vector3.Forward);
        Result? result = null;
        foreach (var rotation in new[] { u * turn * vt, u * turn.Transposed() * vt })
        foreach (float sign in new[] { -1f, 1f })
        {
            var inverse = rotation.Transposed();
            var camera = new Transform3D(flip * inverse * flip, flip * (inverse * (-u3 * (sign * (float)baseline))));
            var cloud = new List<ScenePoint>();
            foreach (var pair in best)
            {
                var a = FootageCameraCalibration.WorldRay(lens, Transform3D.Identity, pair.Source.First);
                var b = FootageCameraCalibration.WorldRay(lens, camera, pair.Source.Second);
                float cosine = a.Dot(b);
                float denominator = 1 - cosine * cosine;
                if (denominator < .000025f) continue;
                float p = a.Dot(camera.Origin), q = b.Dot(camera.Origin);
                float distanceA = (p - cosine * q) / denominator, distanceB = (cosine * p - q) / denominator;
                if (distanceA <= 0 || distanceB <= 0) continue;
                var point = (a * distanceA + camera.Origin + b * distanceB) * .5f;
                double error = Math.Max(FootageCameraCalibration.Project(lens, Transform3D.Identity, point).DistanceTo(pair.Source.First),
                    FootageCameraCalibration.Project(lens, camera, point).DistanceTo(pair.Source.Second));
                if (double.IsFinite(error) && error <= tolerance) cloud.Add(new ScenePoint(pair.Source.Id, point, error));
            }
            if (cloud.Count < required) continue;
            double errorMean = cloud.Average(point => point.Error);
            if (result == null || cloud.Count > result.Value.Points.Length ||
                cloud.Count == result.Value.Points.Length && errorMean < result.Value.Error)
                result = new Result(camera, cloud.ToArray(), errorMean);
        }
        return result;
    }

    private static bool HomographyDominated(Calibrated[] sample, FootageCameraCalibration.Intrinsics lens, double tolerance)
    {
        if (sample.Length < 8) return false;
        // Compare in ideal image coordinates, not distorted pixels.
        float height = (float)(2 * Math.Tan(Mathf.DegToRad(lens.VerticalFov) / 2));
        float width = height * (float)lens.Aspect;
        Vector2 Normalize(Vector3 point) => new(point.X / width, point.Y / height);
        int count = Math.Min(sample.Length, 64);
        var points = Enumerable.Range(0, count).Select(i => sample[i * sample.Length / count])
            .Select(pair => new FootagePlanarSolver.PointPair(Normalize(pair.First), Normalize(pair.Second))).ToArray();
        double threshold = Math.Clamp(tolerance * .75, .00005, .1);
        var fit = FootagePlanarSolver.Solve(points, threshold);
        int minimum = Math.Max(8, (int)Math.Ceiling(count * .9));
        if (fit is not { } plane || plane.Inliers < minimum ||
            FootagePlanarSolver.Inverse(plane.Matrix) is not { } inverse) return false;
        // Verify the refined solution in both directions.
        return points.Count(pair =>
            FootagePlanarSolver.Map(plane.Matrix, pair.Reference).DistanceTo(pair.Observed) <= threshold &&
            FootagePlanarSolver.Map(inverse, pair.Observed).DistanceTo(pair.Reference) <= threshold) >= minimum;
    }

    private static Basis? Fit(Calibrated[] sample)
    {
        static Basis Normalization(Vector3[] points)
        {
            var center = points.Aggregate(Vector3.Zero, (sum, next) => sum + next) / points.Length;
            float deviation = points.Average(point => (point - center).Length());
            float scale = Mathf.Sqrt(2) / Math.Max(1e-6f, deviation);
            return new Basis(Vector3.Right * scale, Vector3.Up * scale, new Vector3(-center.X * scale, -center.Y * scale, 1));
        }
        var first = Normalization(sample.Select(pair => pair.First).ToArray());
        var second = Normalization(sample.Select(pair => pair.Second).ToArray());
        double[,] gram = new double[9, 9];
        var products = new double[9];
        foreach (var pair in sample)
        {
            var a = first * pair.First;
            var b = second * pair.Second;
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++) products[y * 3 + x] = (double)b[y] * a[x];
            for (int i = 0; i < 9; i++)
                for (int j = 0; j < 9; j++) gram[i, j] += products[i] * products[j];
        }
        var vectors = Eigenvectors(gram, out var order);
        if (gram[order[1], order[1]] < Math.Max(1e-9, gram[order[^1], order[^1]] * 1e-8)) return null;
        int index = order[0];
        Vector3 Column(int column) => new((float)vectors[column, index], (float)vectors[column + 3, index], (float)vectors[column + 6, index]);
        return second.Transposed() * new Basis(Column(0), Column(1), Column(2)) * first;
    }

    internal static double[,] Eigenvectors(double[,] matrix, out int[] order)
    {
        int size = matrix.GetLength(0);
        var vectors = new double[size, size];
        for (int i = 0; i < size; i++) vectors[i, i] = 1;
        for (int iteration = 0; iteration < size * size * 16; iteration++)
        {
            double largest = 1e-11;
            int p = -1, q = -1;
            for (int i = 0; i < size; i++)
                for (int j = i + 1; j < size; j++)
                    if (Math.Abs(matrix[i, j]) > largest) { largest = Math.Abs(matrix[i, j]); p = i; q = j; }
            if (p < 0) break;
            double app = matrix[p, p], aqq = matrix[q, q], apq = matrix[p, q];
            double theta = .5 * Math.Atan2(2 * apq, aqq - app), c = Math.Cos(theta), s = Math.Sin(theta);
            for (int row = 0; row < size; row++)
            {
                double a = vectors[row, p], b = vectors[row, q];
                vectors[row, p] = c * a - s * b;
                vectors[row, q] = s * a + c * b;
                if (row == p || row == q) continue;
                a = matrix[row, p]; b = matrix[row, q];
                matrix[row, p] = matrix[p, row] = c * a - s * b;
                matrix[row, q] = matrix[q, row] = s * a + c * b;
            }
            matrix[p, p] = c * c * app - 2 * s * c * apq + s * s * aqq;
            matrix[q, q] = s * s * app + 2 * s * c * apq + c * c * aqq;
            matrix[p, q] = matrix[q, p] = 0;
        }
        order = Enumerable.Range(0, size).OrderBy(index => matrix[index, index]).ToArray();
        return vectors;
    }
}
