using Godot;
using System;
using System.Linq;

internal static class FootageShotAlignment
{
    internal readonly record struct Pair(Vector3 Source, Vector3 Reference);
    internal readonly record struct Result(Basis Rotation, Vector3 SourceCenter, Vector3 ReferenceCenter,
        double Scale, double Rms, int Inliers)
    {
        internal Vector3 Map(Vector3 source) => Rotation * (source - SourceCenter) * (float)Scale + ReferenceCenter;
    }

    internal static Result? Match(Pair[] pairs, bool estimateScale, double tolerance)
    {
        if (!double.IsFinite(tolerance) || tolerance <= 0) return null;
        if (Solve(pairs, estimateScale) is { } complete &&
            pairs.All(pair => complete.Map(pair.Source).DistanceTo(pair.Reference) <= tolerance))
            return complete;
        if (pairs.Length < 5 || pairs.Length > 12) return null;

        int required = Math.Max(4, pairs.Length / 2 + 1);
        Result? best = null;
        for (int a = 0; a < pairs.Length - 2; a++)
        for (int b = a + 1; b < pairs.Length - 1; b++)
        for (int c = b + 1; c < pairs.Length; c++)
        {
            if (Solve(new[] { pairs[a], pairs[b], pairs[c] }, estimateScale) is not { } seed) continue;
            var inliers = pairs.Where(pair => seed.Map(pair.Source).DistanceTo(pair.Reference) <= tolerance).ToArray();
            if (inliers.Length < required || inliers.Length < (best?.Inliers ?? 0) ||
                Solve(inliers, estimateScale) is not { } refined ||
                !inliers.All(pair => refined.Map(pair.Source).DistanceTo(pair.Reference) <= tolerance))
                continue;
            if (best == null || refined.Inliers > best.Value.Inliers || refined.Rms < best.Value.Rms)
                best = refined;
        }
        return best;
    }

    private static Result? Solve(Pair[] pairs, bool estimateScale)
    {
        if (pairs.Length < 3 || pairs.Any(pair => !pair.Source.IsFinite() || !pair.Reference.IsFinite()))
            return null;

        Vector3 sourceCenter = pairs.Aggregate(Vector3.Zero, (sum, pair) => sum + pair.Source) / pairs.Length;
        Vector3 referenceCenter = pairs.Aggregate(Vector3.Zero, (sum, pair) => sum + pair.Reference) / pairs.Length;
        Vector3[] source = pairs.Select(pair => pair.Source - sourceCenter).ToArray();
        Vector3[] reference = pairs.Select(pair => pair.Reference - referenceCenter).ToArray();
        double sourceSpread = source.Sum(point => (double)point.LengthSquared());
        double referenceSpread = reference.Sum(point => (double)point.LengthSquared());
        if (!SpansPlane(source) || !SpansPlane(reference) || !double.IsFinite(sourceSpread * referenceSpread))
            return null;

        // Horn's quaternion fit. Normalize the covariance before the symmetric
        // eigen solve so the same tolerance works at small and large scales.
        double norm = Math.Sqrt(sourceSpread * referenceSpread);
        var covariance = new double[3, 3];
        for (int i = 0; i < source.Length; i++)
            for (int row = 0; row < 3; row++)
                for (int col = 0; col < 3; col++)
                    covariance[row, col] += (double)source[i][row] * reference[i][col] / norm;

        double xx = covariance[0, 0], xy = covariance[0, 1], xz = covariance[0, 2];
        double yx = covariance[1, 0], yy = covariance[1, 1], yz = covariance[1, 2];
        double zx = covariance[2, 0], zy = covariance[2, 1], zz = covariance[2, 2];
        var symmetric = new double[,]
        {
            { xx + yy + zz, yz - zy, zx - xz, xy - yx },
            { yz - zy, xx - yy - zz, xy + yx, xz + zx },
            { zx - xz, xy + yx, -xx + yy - zz, yz + zy },
            { xy - yx, xz + zx, yz + zy, -xx - yy + zz }
        };
        var vectors = FootageRelativePose.Eigenvectors(symmetric, out var order);
        int column = order[^1];
        if (symmetric[column, column] - symmetric[order[^2], order[^2]] < 1e-6) return null;
        var rotation = new Basis(new Quaternion((float)vectors[1, column], (float)vectors[2, column],
            (float)vectors[3, column], (float)vectors[0, column]).Normalized());
        // Optimal least-squares scale for the fitted rotation. The ratio
        // of spreads is biased upward by measurement noise in the reference.
        double correlation = 0;
        for (int i = 0; i < source.Length; i++)
            correlation += (rotation * source[i]).Dot(reference[i]);
        double scale = estimateScale ? correlation / sourceSpread : 1;
        if (!double.IsFinite(scale) || scale is < 1e-6 or > 1e6) return null;
        double errors = 0;
        for (int i = 0; i < source.Length; i++)
            errors += (rotation * source[i] * (float)scale).DistanceSquaredTo(reference[i]);
        double rms = Math.Sqrt(errors / source.Length);
        return double.IsFinite(rms) ? new Result(rotation, sourceCenter, referenceCenter, scale, rms, pairs.Length) : null;
    }

    private static bool SpansPlane(Vector3[] points)
    {
        Vector3 longest = points.MaxBy(point => point.LengthSquared());
        float length = longest.LengthSquared();
        return length > 1e-12f && points.Any(point => longest.Cross(point).LengthSquared() > length * length * 1e-6f);
    }
}
