using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal static class FootagePlanarSolver
{
    internal readonly record struct PointPair(Vector2 Reference, Vector2 Observed);
    internal readonly record struct Result(double[] Matrix, int Inliers, double Rms);

    public static Vector2 Map(double[] matrix, Vector2 point)
    {
        if (matrix.Length != 9 || !point.IsFinite()) return new Vector2(float.NaN, float.NaN);
        double x = matrix[6] * point.X, y = matrix[7] * point.Y, w = x + y + matrix[8];
        double denominatorScale = Math.Abs(x) + Math.Abs(y) + Math.Abs(matrix[8]);
        return !double.IsFinite(w) || denominatorScale == 0 || Math.Abs(w) <= denominatorScale * 1e-12
            ? new Vector2(float.NaN, float.NaN)
            : new Vector2((float)((matrix[0] * point.X + matrix[1] * point.Y + matrix[2]) / w),
                (float)((matrix[3] * point.X + matrix[4] * point.Y + matrix[5]) / w));
    }

    public static double[]? Inverse(double[] m)
    {
        if (m.Length != 9 || m.Any(value => !double.IsFinite(value))) return null;
        // Homographies are homogeneous: arbitrary coefficient scaling must
        // not change their validity. Normalize before evaluating cofactors.
        double scale = m.Max(value => Math.Abs(value));
        if (scale == 0) return null;
        m = m.Select(value => value / scale).ToArray();
        double[] inverse =
        {
            m[4] * m[8] - m[5] * m[7], m[2] * m[7] - m[1] * m[8], m[1] * m[5] - m[2] * m[4],
            m[5] * m[6] - m[3] * m[8], m[0] * m[8] - m[2] * m[6], m[2] * m[3] - m[0] * m[5],
            m[3] * m[7] - m[4] * m[6], m[1] * m[6] - m[0] * m[7], m[0] * m[4] - m[1] * m[3]
        };
        double determinant = m[0] * inverse[0] + m[1] * inverse[3] + m[2] * inverse[6];
        double magnitude = Math.Abs(m[0] * inverse[0]) + Math.Abs(m[1] * inverse[3]) + Math.Abs(m[2] * inverse[6]);
        if (!double.IsFinite(determinant) || magnitude == 0 || Math.Abs(determinant) <= magnitude * 1e-12) return null;
        for (int i = 0; i < 9; i++) inverse[i] = inverse[i] / determinant / scale;
        return inverse.All(double.IsFinite) ? inverse : null;
    }

    // A projective horizon inside the authored rectangle makes a finite
    // center meaningless. Reject folded, collapsed or unbounded quadrilaterals.
    internal static Vector2[] ProjectRegion(Rect2 region, double[] matrix)
    {
        if (!region.HasArea() || !region.Position.IsFinite() || !region.Size.IsFinite() ||
            matrix.Length != 9 || matrix.Any(value => !double.IsFinite(value))) return Array.Empty<Vector2>();
        Vector2[] corners = { region.Position, new(region.End.X, region.Position.Y),
            region.End, new(region.Position.X, region.End.Y) };
        int sign = 0;
        for (int i = 0; i < corners.Length; i++)
        {
            var p = corners[i];
            double w = matrix[6] * p.X + matrix[7] * p.Y + matrix[8];
            if (!double.IsFinite(w) || w == 0 || sign != 0 && Math.Sign(w) != sign) return Array.Empty<Vector2>();
            sign = Math.Sign(w);
            corners[i] = Map(matrix, p);
            if (!corners[i].IsFinite()) return Array.Empty<Vector2>();
        }
        sign = 0;
        for (int i = 0; i < corners.Length; i++)
        {
            var a = corners[(i + 1) % 4] - corners[i];
            var b = corners[(i + 2) % 4] - corners[(i + 1) % 4];
            double cross = a.Cross(b);
            double edgeScale = (double)a.Length() * b.Length();
            if (!double.IsFinite(cross) || !double.IsFinite(edgeScale) || edgeScale == 0 ||
                Math.Abs(cross) <= edgeScale * 1e-6 || sign != 0 && Math.Sign(cross) != sign)
                return Array.Empty<Vector2>();
            sign = Math.Sign(cross);
        }
        return corners;
    }

    public static Result? Solve(IEnumerable<PointPair> pairs, double tolerance = .006)
    {
        if (!double.IsFinite(tolerance) || tolerance <= 0) return null;
        var valid = pairs.Where(pair => pair.Reference.IsFinite() && pair.Observed.IsFinite()).Take(64).ToArray();
        if (valid.Length < 4) return null;
        tolerance = Math.Clamp(tolerance, .00005, .1);
        double toleranceSquared = tolerance * tolerance;
        PointPair[] chosen = Array.Empty<PointPair>();
        double residual = double.PositiveInfinity;
        var random = new Random(38143);
        for (int trial = 0; trial < (valid.Length == 4 ? 1 : 96); trial++)
        {
            var subset = new PointPair[4];
            var indices = new HashSet<int>();
            for (int i = 0; i < subset.Length; i++)
            {
                int at;
                do { at = trial == 0 ? i : random.Next(valid.Length); } while (!indices.Add(at));
                subset[i] = valid[at];
            }
            var matrix = Fit(subset);
            if (matrix == null || Inverse(matrix) == null) continue;
            var inliers = new List<PointPair>();
            double error = 0;
            foreach (var pair in valid)
            {
                var mapped = Map(matrix, pair.Reference);
                double distance = mapped.DistanceSquaredTo(pair.Observed);
                if (!mapped.IsFinite() || distance > toleranceSquared) continue;
                inliers.Add(pair);
                error += distance;
            }
            if (inliers.Count < chosen.Length || inliers.Count == chosen.Length && error >= residual) continue;
            chosen = inliers.ToArray();
            residual = error;
            if (chosen.Length == valid.Length && error < 1e-12) break;
        }
        if (chosen.Length < 4) return null;
        var refined = Fit(chosen);
        if (refined == null || Inverse(refined) == null) return null;
        double rms = Math.Sqrt(chosen.Average(pair => Map(refined, pair.Reference).DistanceSquaredTo(pair.Observed)));
        return double.IsFinite(rms) && rms <= tolerance ? new Result(refined, chosen.Length, rms) : null;
    }

    internal static double[]? Fit(PointPair[] points)
    {
        if (points.Length < 4 || points.Any(pair => !pair.Reference.IsFinite() || !pair.Observed.IsFinite())) return null;
        Vector2 from = Vector2.Zero, to = Vector2.Zero;
        foreach (var pair in points) { from += pair.Reference; to += pair.Observed; }
        from /= points.Length;
        to /= points.Length;
        double scaleFrom = points.Average(pair => pair.Reference.DistanceTo(from));
        double scaleTo = points.Average(pair => pair.Observed.DistanceTo(to));
        if (scaleFrom < 1e-5 || scaleTo < 1e-5) return null;

        var a = new double[8, 9];
        void Row(double[] coefficients, double output)
        {
            for (int r = 0; r < 8; r++)
            {
                for (int c = r; c < 8; c++) a[r, c] += coefficients[r] * coefficients[c];
                a[r, 8] += coefficients[r] * output;
            }
        }
        foreach (var pair in points)
        {
            double x = (pair.Reference.X - from.X) / scaleFrom, y = (pair.Reference.Y - from.Y) / scaleFrom;
            double u = (pair.Observed.X - to.X) / scaleTo, v = (pair.Observed.Y - to.Y) / scaleTo;
            Row(new[] { x, y, 1, 0, 0, 0, -x * u, -y * u }, u);
            Row(new[] { 0, 0, 0, x, y, 1, -x * v, -y * v }, v);
        }
        for (int r = 1; r < 8; r++)
            for (int c = 0; c < r; c++)
                a[r, c] = a[c, r];

        for (int k = 0; k < 8; k++)
        {
            int pivot = k;
            for (int r = k + 1; r < 8; r++) if (Math.Abs(a[r, k]) > Math.Abs(a[pivot, k])) pivot = r;
            if (Math.Abs(a[pivot, k]) < 1e-9) return null;
            for (int c = k; c <= 8; c++) (a[k, c], a[pivot, c]) = (a[pivot, c], a[k, c]);
            double divisor = a[k, k];
            for (int c = k; c <= 8; c++) a[k, c] /= divisor;
            for (int r = 0; r < 8; r++)
            {
                if (r == k) continue;
                double factor = a[r, k];
                for (int c = k; c <= 8; c++) a[r, c] -= factor * a[k, c];
            }
        }

        double[] normalized = { a[0, 8], a[1, 8], a[2, 8], a[3, 8], a[4, 8], a[5, 8], a[6, 8], a[7, 8], 1 };
        double[] normalize = { 1 / scaleFrom, 0, -from.X / scaleFrom, 0, 1 / scaleFrom, -from.Y / scaleFrom, 0, 0, 1 };
        double[] denormalize = { scaleTo, 0, to.X, 0, scaleTo, to.Y, 0, 0, 1 };
        return Multiply(denormalize, Multiply(normalized, normalize));
    }

    internal static double[] Multiply(double[] a, double[] b)
    {
        var result = new double[9];
        for (int row = 0; row < 3; row++)
            for (int column = 0; column < 3; column++)
                for (int k = 0; k < 3; k++)
                    result[row * 3 + column] += a[row * 3 + k] * b[k * 3 + column];
        return result;
    }
}
