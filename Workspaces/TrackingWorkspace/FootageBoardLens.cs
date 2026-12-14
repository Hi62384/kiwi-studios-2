using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Intrinsics = FootageCameraCalibration.Intrinsics;

internal static class FootageBoardLens
{
    internal static Intrinsics? Fit(Intrinsics initial, Vector2 dimensions, IReadOnlyList<Vector2[]> frames, CancellationToken token, bool estimateAspect = false)
    {
        var distinct = frames.Where(ValidFrame).ToArray();
        if (distinct.Length < 5 || !dimensions.IsFinite() || dimensions.X <= .001f || dimensions.Y <= .001f ||
            !FootageCameraCalibration.Valid(initial)) return null;
        int count = Math.Min(16, distinct.Length);
        var views = Enumerable.Range(0, count).Select(i => distinct[i * (distinct.Length - 1) / (count - 1)]).ToArray();
        var current = initial;
        double best = Score(current);
        if (estimateAspect && initial.Model == FootageCameraCalibration.ProjectionModel.Rectilinear)
        {
            var half = dimensions * .5f;
            Vector2[] board = [new(-half.X, half.Y), half, new(half.X, -half.Y), -half];
            var seed = FootagePlanarIntrinsicSeed.Fit(initial,
                views.Select(view => new FootagePlanarIntrinsicSeed.Observation(board, view)).ToArray(), token);
            if (seed is not { } recovered) return null;
            Try(recovered);
        }
        foreach (double offset in new[] { -30.0, -15.0, 15.0, 30.0 })
            Try(current with { VerticalFov = Math.Clamp(initial.VerticalFov + offset, 10, 160) });
        for (int iteration = 0; iteration < 7; iteration++)
        {
            double angle = 10 * Math.Pow(.55, iteration);
            float center = .08f * MathF.Pow(.55f, iteration);
            for (int pass = 0; pass < 3; pass++)
            {
                var previous = current;
                foreach (int sign in new[] { -1, 1 })
                {
                    Try(previous with { VerticalFov = Math.Clamp(previous.VerticalFov + angle * sign, 5, 170) });
                    if (estimateAspect)
                        Try(previous with { Aspect = Math.Clamp(previous.Aspect * Math.Exp(sign * angle * .012), .05, 20) });
                    Try(previous with { Principal = (previous.Principal + Vector2.Right * (center * sign)).Clamp(Vector2.One * .05f, Vector2.One * .95f) });
                    Try(previous with { Principal = (previous.Principal + Vector2.Down * (center * sign)).Clamp(Vector2.One * .05f, Vector2.One * .95f) });
                }
                if (current == previous) break;
            }
        }

        var cameras = views.Select(view => FootageCameraCalibration.Solve(current, dimensions, view))
            .Where(solution => solution.HasValue).Select(solution => solution!.Value).ToArray();
        if (cameras.Length < Math.Max(5, count * 3 / 4) || best > .00012) return null;
        // Near-identical board tilts cannot constrain a shared lens reliably.
        if (!cameras.Any(a => cameras.Any(b => a.Camera.Basis.Z.Dot(b.Camera.Basis.Z) < .97f))) return null;
        return current;

        void Try(Intrinsics lens)
        {
            if (lens == current) return;
            double score = Score(lens);
            if (score >= best - 1e-12) return;
            best = score;
            current = lens;
        }

        double Score(Intrinsics lens)
        {
            double total = 0;
            foreach (var view in views)
            {
                token.ThrowIfCancellationRequested();
                double error = FootageCameraCalibration.Solve(lens, dimensions, view)?.ReprojectionError ?? .025;
                total += Math.Min(error * error, .000625);
            }
            return total / views.Length;
        }
    }

    private static bool ValidFrame(Vector2[] corners)
    {
        if (corners.Length != 4 || corners.Any(corner => !corner.IsFinite())) return false;
        float area = 0;
        float winding = 0;
        for (int i = 0; i < 4; i++)
        {
            Vector2 a = corners[i], b = corners[(i + 1) % 4], c = corners[(i + 2) % 4];
            float turn = (b - a).Cross(c - b);
            if (Math.Abs(turn) < .0001f || i > 0 && turn * winding <= 0) return false;
            winding = turn;
            area += a.Cross(b);
        }
        return Math.Abs(area) > .012f;
    }
}
