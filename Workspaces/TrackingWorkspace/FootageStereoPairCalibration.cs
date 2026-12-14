using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static class FootageStereoPairCalibration
{
    internal sealed record Fit(Transform3D RightCamera, int Matches, int Inliers, double ReprojectionRms);

    // Relative pose uses a common undistorted camera ray convention. The
    // two original lenses remain independent when judging pixel residuals.
    internal static Fit? Solve(FootageCameraCalibration.Intrinsics leftLens,
        FootageCameraCalibration.Intrinsics rightLens, FootageRelativePose.Pair[] pairs,
        Vector2I size, double baseline, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (size.X < 24 || size.Y < 24 || !double.IsFinite(baseline) || baseline <= 0 ||
            !FootageCameraCalibration.Valid(leftLens) || !FootageCameraCalibration.Valid(rightLens)) return null;
        bool Inside(Vector2 p) => p.IsFinite() && p.X is >= 0 and < 1 && p.Y is >= 0 and < 1;
        var raw = pairs.Where(p => !string.IsNullOrEmpty(p.Id) && Inside(p.First) && Inside(p.Second))
            .DistinctBy(p => p.Id).Take(128).ToArray();
        if (raw.Length < 12) return null;
        var common = leftLens with { K1 = 0, K2 = 0, P1 = 0, P2 = 0,
            Model = FootageCameraCalibration.ProjectionModel.Rectilinear };
        Vector2 Unify(FootageCameraCalibration.Intrinsics lens, Vector2 p) =>
            FootageCameraCalibration.ProjectCameraSpace(common,
                FootageCameraCalibration.WorldRay(lens, Transform3D.Identity, p));
        var normalized = raw.Select(p => new FootageRelativePose.Pair(p.Id,
            Unify(leftLens, p.First), Unify(rightLens, p.Second))).ToArray();
        double tolerance = Math.Clamp(2.0 / Math.Min(size.X, size.Y), .002, .009);
        var solved = FootageRelativePose.Solve(common, normalized, baseline, tolerance, cancellation);
        if (solved is not { } result || !FootageCameraCalibration.ValidCamera(result.Camera)) return null;
        var lookup = raw.ToDictionary(pair => pair.Id);
        var accepted = new List<(Vector2 First, Vector2 Second, double Error)>();
        var dimensions = (Vector2)size;
        foreach (var point in result.Points)
        {
            var pair = lookup[point.Id];
            var first = FootageCameraCalibration.Project(leftLens, Transform3D.Identity, point.World);
            var second = FootageCameraCalibration.Project(rightLens, result.Camera, point.World);
            double error = Math.Max(((first - pair.First) * dimensions).Length(), ((second - pair.Second) * dimensions).Length());
            if (!double.IsFinite(error) || error > 3.5) continue;
            accepted.Add((pair.First, pair.Second, error));
        }
        if (accepted.Count < Math.Max(12, (int)Math.Ceiling(raw.Length * .6))) return null;
        bool Spread(IEnumerable<Vector2> points)
        {
            var p = points.ToArray();
            return p.Max(v => v.X) - p.Min(v => v.X) >= .25f && p.Max(v => v.Y) - p.Min(v => v.Y) >= .25f;
        }
        if (!Spread(accepted.Select(p => p.First)) || !Spread(accepted.Select(p => p.Second))) return null;
        double rms = Math.Sqrt(accepted.Average(p => p.Error * p.Error));
        return rms <= 2.5 ? new Fit(result.Camera, raw.Length, accepted.Count, rms) : null;
    }

    internal static Fit? Estimate(byte[] left, byte[] right, Vector2I size,
        FootageCameraCalibration.Intrinsics leftLens, FootageCameraCalibration.Intrinsics rightLens,
        double baseline, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (size.X < 32 || size.Y < 32 || Math.Max(size.X, size.Y) > 512 ||
            left.LongLength != (long)size.X * size.Y || right.Length != left.Length ||
            !FootageCameraCalibration.Valid(leftLens) || !FootageCameraCalibration.Valid(rightLens) ||
            left.AsSpan().SequenceEqual(right)) return null;
        var a = new FootageLumaFrame(size.X, size.Y, left);
        var b = new FootageLumaFrame(size.X, size.Y, right);
        var dimensions = (Vector2)size;
        int search = Math.Clamp(Math.Max(size.X, size.Y) / 3, 24, 160);
        var points = FootagePointTracker.Detect(a, 80, cancellation: cancellation,
            accept: p => p.X >= 16 && p.Y >= 16 && p.X < size.X - 16 && p.Y < size.Y - 16);
        var pairs = new List<FootageRelativePose.Pair>(points.Length);
        var used = new List<Vector2>(points.Length);
        foreach (var point in points)
        {
            cancellation.ThrowIfCancellationRequested();
            Vector2 first = (point + Vector2.One * .5f) / dimensions;
            var predicted = FootageCameraCalibration.ProjectCameraSpace(rightLens,
                FootageCameraCalibration.WorldRay(leftLens, Transform3D.Identity, first));
            if (!predicted.IsFinite()) continue;
            var match = FootagePointTracker.Track(a, b, point, predicted * dimensions - Vector2.One * .5f,
                12, search, .8, cancellation);
            if (!match.Found || used.Any(p => p.DistanceSquaredTo(match.Position) < 9)) continue;
            used.Add(match.Position);
            pairs.Add(new FootageRelativePose.Pair(pairs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                first, (match.Position + Vector2.One * .5f) / dimensions));
        }
        return Solve(leftLens, rightLens, pairs.ToArray(), size, baseline, cancellation);
    }
}
