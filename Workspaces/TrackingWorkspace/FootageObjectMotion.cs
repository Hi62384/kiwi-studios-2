using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Pair = FootagePlanarSolver.PointPair;
using Result = FootagePlanarSolver.Result;

internal static class FootageObjectMotion
{
    internal enum Model { Translation, Scale, Similarity, Affine, Perspective }

    internal static int Minimum(Model model) => model switch
    {
        Model.Translation => 1, Model.Scale or Model.Similarity => 2, Model.Affine => 3, _ => 4
    };

    internal static Result? Solve(Pair[] source, Model model, double tolerance)
    {
        if (!double.IsFinite(tolerance) || tolerance <= 0) return null;
        var pairs = source.Where(pair => pair.Reference.IsFinite() && pair.Observed.IsFinite()).Take(32).ToArray();
        int minimum = Minimum(model);
        // An even split between two different motions is ambiguous. Do not
        // let a single feature out of two (or half of a larger set) steer the
        // object just because its hypothesis was encountered first.
        int required = Math.Max(minimum, pairs.Length / 2 + 1);
        if (pairs.Length < minimum) return null;
        if (model == Model.Perspective)
        {
            float scale = Math.Max(1, pairs.Max(pair => Math.Max(pair.Reference.Length(), pair.Observed.Length())));
            var normalized = pairs.Select(pair => new Pair(pair.Reference / scale, pair.Observed / scale));
            if (FootagePlanarSolver.Solve(normalized, tolerance / scale) is not { } projective ||
                projective.Inliers < required) return null;
            var projection = projective.Matrix;
            projection[2] *= scale;
            projection[5] *= scale;
            projection[6] /= scale;
            projection[7] /= scale;
            return new Result(projection, projective.Inliers, projective.Rms * scale);
        }

        double threshold = tolerance * tolerance;
        var random = new Random(8219);
        var indices = Enumerable.Range(0, pairs.Length).ToArray();
        var subset = new Pair[minimum];
        var best = Array.Empty<Pair>();
        double error = double.PositiveInfinity;
        for (int trial = 0; trial < (pairs.Length == minimum ? 1 : 56); trial++)
        {
            for (int i = 0; i < minimum; i++)
            {
                int chosen = random.Next(i, pairs.Length);
                (indices[i], indices[chosen]) = (indices[chosen], indices[i]);
                subset[i] = pairs[indices[i]];
            }
            if (Fit(subset, model) is not { } candidate) continue;
            var inliers = new List<Pair>();
            double total = 0;
            foreach (var pair in pairs)
            {
                double distance = FootagePlanarSolver.Map(candidate, pair.Reference).DistanceSquaredTo(pair.Observed);
                if (!double.IsFinite(distance) || distance > threshold) continue;
                inliers.Add(pair);
                total += distance;
            }
            if (inliers.Count > best.Length || inliers.Count == best.Length && total < error)
            {
                error = total;
                best = inliers.ToArray();
                if (best.Length == pairs.Length && total < 1e-9) break;
            }
        }

        if (best.Length < required || Fit(best, model) is not { } matrix) return null;
        double rms = Math.Sqrt(best.Average(pair => FootagePlanarSolver.Map(matrix, pair.Reference).DistanceSquaredTo(pair.Observed)));
        return double.IsFinite(rms) && rms <= tolerance ? new Result(matrix, best.Length, rms) : null;
    }

    private static double[]? Fit(Pair[] pairs, Model model)
    {
        Vector2 from = Vector2.Zero, to = Vector2.Zero;
        foreach (var pair in pairs) { from += pair.Reference; to += pair.Observed; }
        from /= pairs.Length;
        to /= pairs.Length;
        double ax = 1, ay = 0, bx = 0, by = 1;
        if (model != Model.Translation)
        {
            double xx = 0, yy = 0, xy = 0, ux = 0, uy = 0, vx = 0, vy = 0;
            foreach (var pair in pairs)
            {
                var a = pair.Reference - from;
                var b = pair.Observed - to;
                xx += a.X * a.X; yy += a.Y * a.Y; xy += a.X * a.Y;
                ux += b.X * a.X; uy += b.X * a.Y; vx += b.Y * a.X; vy += b.Y * a.Y;
            }
            if (xx + yy < 1e-6) return null;
            if (model == Model.Affine)
            {
                double det = xx * yy - xy * xy;
                if (det <= (xx + yy) * (xx + yy) * .00001) return null;
                ax = (ux * yy - uy * xy) / det;
                ay = (uy * xx - ux * xy) / det;
                bx = (vx * yy - vy * xy) / det;
                by = (vy * xx - vx * xy) / det;
            }
            else
            {
                ax = by = (ux + vy) / (xx + yy);
                if (model == Model.Similarity) { bx = (vx - uy) / (xx + yy); ay = -bx; }
                if (model == Model.Scale && ax <= 0) return null;
            }
        }
        double determinant = ax * by - ay * bx;
        if (!double.IsFinite(determinant) || determinant is < .005 or > 200) return null;
        return new[] { ax, ay, to.X - ax * from.X - ay * from.Y,
            bx, by, to.Y - bx * from.X - by * from.Y, 0, 0, 1 };
    }
}
