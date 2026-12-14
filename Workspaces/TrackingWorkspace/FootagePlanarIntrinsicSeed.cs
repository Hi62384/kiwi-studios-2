using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Intrinsics = FootageCameraCalibration.Intrinsics;

internal static class FootagePlanarIntrinsicSeed
{
    internal readonly record struct Observation(Vector2[] Board, Vector2[] Pixels);
    private sealed record Constraints(double[] Orthogonal, double[] EqualLength);

    // With zero skew, B = K^-T K^-1 has five independent coefficients.
    // The two metric rotation columns of each planar homography impose
    // h1^T B h2 = 0 and h1^T B h1 = h2^T B h2. This recovers separate
    // normalized focal lengths and principal point without a sensor-aspect
    // guess. The result is a seed; the original distorted pixels must
    // subsequently pass the camera solve's reprojection acceptance.
    internal static Intrinsics? Fit(Intrinsics initial, IReadOnlyList<Observation> observations,
        CancellationToken token)
    {
        if (!FootageCameraCalibration.Valid(initial) || initial.Model != FootageCameraCalibration.ProjectionModel.Rectilinear ||
            observations.Count < 5) return null;
        var rows = new List<Constraints>(16);
        int count = Math.Min(16, observations.Count);
        for (int k = 0; k < count; k++)
        {
            token.ThrowIfCancellationRequested();
            var view = observations[k * (observations.Count - 1) / (count - 1)];
            if (view.Board.Length != view.Pixels.Length || view.Board.Length < 4 || view.Board.Length > 324) continue;
            var points = view.Board.Zip(view.Pixels, (p, q) => new FootagePlanarSolver.PointPair(p,
                FootageCameraCalibration.Undistort(initial, q))).ToArray();
            var h = FootagePlanarSolver.Fit(points);
            if (h == null) continue;
            double[] a = [h[0], h[3], h[6]], b = [h[1], h[4], h[7]];
            var ab = Products(a, b);
            var aa = Products(a, a);
            var bb = Products(b, b);
            for (int i = 0; i < aa.Length; i++) aa[i] -= bb[i];
            if (!Normalize(ab) || !Normalize(aa)) continue;
            rows.Add(new Constraints(ab, aa));
        }
        if (rows.Count < 5) return null;
        var all = Enumerable.Range(0, rows.Count).ToArray();
        Intrinsics? best = null;
        double bestScore = double.PositiveInfinity;
        Consider(all);
        // At most 48 small five-dimensional solves. This lets a noisy or
        // mistracked board frame lose influence without keeping full rasters.
        var random = new Random(68119);
        for (int trial = 0; trial < 48 && rows.Count > 5; trial++)
        {
            token.ThrowIfCancellationRequested();
            int[] indices = (int[])all.Clone();
            for (int i = 0; i < 5; i++)
            {
                int next = random.Next(i, indices.Length);
                (indices[i], indices[next]) = (indices[next], indices[i]);
            }
            Consider(indices.Take(5).ToArray());
        }
        return best;

        void Consider(int[] indices)
        {
            var gram = new double[5, 5];
            foreach (int index in indices)
            {
                Add(rows[index].Orthogonal);
                Add(rows[index].EqualLength);
            }
            void Add(double[] row)
            {
                for (int i = 0; i < 5; i++)
                for (int j = 0; j < 5; j++) gram[i, j] += row[i] * row[j];
            }
            var vectors = FootageRelativePose.Eigenvectors(gram, out int[] order);
            // The second eigenvalue must be separated from zero: repeated
            // fronto-parallel or otherwise degenerate views do not constrain K.
            double largest = gram[order[4], order[4]];
            if (!double.IsFinite(largest) || largest <= 0 ||
                gram[order[1], order[1]] <= largest * 1e-7) return;
            var coefficients = Enumerable.Range(0, 5).Select(i => vectors[i, order[0]]).ToArray();
            if (coefficients[0] < 0) for (int i = 0; i < 5; i++) coefficients[i] = -coefficients[i];
            double x = coefficients[0], y = coefficients[1], u = coefficients[2], v = coefficients[3];
            if (x <= 1e-10 || y <= 1e-10) return;
            double cx = -u / x, cy = -v / y;
            double scale = coefficients[4] - u * u / x - v * v / y;
            if (!(scale > 0)) return;
            double fx = Math.Sqrt(scale / x), fy = Math.Sqrt(scale / y);
            var lens = initial with
            {
                VerticalFov = 360 / Math.PI * Math.Atan(.5 / fy),
                Aspect = fy / fx, Principal = new Vector2((float)cx, (float)cy)
            };
            if (!FootageCameraCalibration.Valid(lens) || cx is < .05 or > .95 || cy is < .05 or > .95) return;
            double score = 0;
            foreach (var row in rows)
            {
                double a = Dot(row.Orthogonal, coefficients), b = Dot(row.EqualLength, coefficients);
                score += Math.Min(a * a + b * b, .0004);
            }
            if (score < bestScore) { bestScore = score; best = lens; }
        }
    }

    private static double[] Products(double[] a, double[] b) =>
        [a[0] * b[0], a[1] * b[1], a[0] * b[2] + a[2] * b[0], a[1] * b[2] + a[2] * b[1], a[2] * b[2]];

    private static double Dot(double[] a, double[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    private static bool Normalize(double[] values)
    {
        double norm = Math.Sqrt(Dot(values, values));
        if (!double.IsFinite(norm) || norm < 1e-12) return false;
        for (int i = 0; i < values.Length; i++) values[i] /= norm;
        return true;
    }
}
