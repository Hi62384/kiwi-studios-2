using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Intrinsics = FootageCameraCalibration.Intrinsics;

internal static class FootageCheckerboardCalibration
{
    internal readonly record struct Grid(int Columns, int Rows, float SquareMeters, float MinimumContrast = 16)
    {
        internal bool Valid => Columns is >= 3 and <= 18 && Rows is >= 3 and <= 18 &&
            float.IsFinite(SquareMeters) && SquareMeters >= .001f && SquareMeters <= 1 && MinimumContrast is >= 8 and <= 80;
        internal Vector2 Size => new((Columns - 1) * SquareMeters, (Rows - 1) * SquareMeters);
    }

    internal sealed record View(double Time, Vector2[] Board, Vector2[] Pixels, Vector2[] Anchors);
    internal readonly record struct Fit(Intrinsics Lens, Dictionary<double, FootageCameraCalibration.Calibration> Frames,
        double MeanError);

    internal static View? Detect(FootageLumaFrame frame, double time, Grid grid, Vector2[] anchors,
        Intrinsics initial, CancellationToken token)
    {
        if (!grid.Valid || anchors.Length != 4) return null;
        Vector2[] unit = [Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down];
        var seed = FootagePlanarSolver.Solve(unit.Zip(anchors, (position, pixel) =>
            new FootagePlanarSolver.PointPair(position, FootageCameraCalibration.Undistort(initial, pixel))));
        if (seed is not { } projection) return null;
        var raster = new Vector2(frame.Width, frame.Height);
        Vector2 Map(Vector2 gridPoint) => FootageCameraCalibration.Distort(initial,
            FootagePlanarSolver.Map(projection.Matrix, gridPoint)) * raster - Vector2.One * .5f;
        var board = new List<Vector2>();
        var pixels = new List<Vector2>();
        var rowHits = new HashSet<int>();
        var columnHits = new HashSet<int>();
        float spacingX = 1f / (grid.Columns - 1), spacingY = 1f / (grid.Rows - 1);
        Vector2 extent = grid.Size;
        for (int y = 0; y < grid.Rows; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < grid.Columns; x++)
            {
                var uv = new Vector2(x * spacingX, y * spacingY);
                var center = Map(uv);
                var u = Map(uv + Vector2.Right * spacingX * .5f) - Map(uv - Vector2.Right * spacingX * .5f);
                var v = Map(uv + Vector2.Down * spacingY * .5f) - Map(uv - Vector2.Down * spacingY * .5f);
                if (FindCorner(frame, center, u, v, grid.MinimumContrast) is not { } measured) continue;
                board.Add(new Vector2((uv.X - .5f) * extent.X, (.5f - uv.Y) * extent.Y));
                pixels.Add((measured + Vector2.One * .5f) / raster);
                rowHits.Add(y);
                columnHits.Add(x);
            }
        }
        if (board.Count < Math.Max(7, grid.Rows * grid.Columns * 3 / 5) ||
            rowHits.Count < grid.Rows * .7 || columnHits.Count < grid.Columns * .7) return null;
        return new View(time, board.ToArray(), pixels.ToArray(), anchors);
    }

    private static Vector2? FindCorner(FootageLumaFrame frame, Vector2 center, Vector2 u, Vector2 v, float minimumContrast)
    {
        if (!center.IsFinite() || !u.IsFinite() || !v.IsFinite()) return null;
        float spacing = Math.Min(u.Length(), v.Length());
        if (spacing < 6 || Math.Abs(u.Normalized().Cross(v.Normalized())) < .22f) return null;
        int radius = Math.Clamp((int)(spacing * .33f), 2, 15);
        var probeU = u * .22f;
        var probeV = v * .22f;
        var edgeU = u.Normalized() * 1.25f;
        var edgeV = v.Normalized() * 1.25f;
        var best = center;
        float bestScore = 0;
        for (int y = -radius; y <= radius; y++)
        for (int x = -radius; x <= radius; x++)
        {
            if (x * x + y * y > radius * radius) continue;
            var point = center + new Vector2(x, y);
            float score = Score(point);
            if (score <= bestScore) continue;
            bestScore = score;
            best = point;
        }
        if (bestScore < minimumContrast) return null;

        var integerBest = best;
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            var point = integerBest + new Vector2(x, y) * .5f;
            float score = Score(point);
            if (score <= bestScore) continue;
            bestScore = score;
            best = point;
        }
        return best;

        float Score(Vector2 p)
        {
            float a = Sample(p + probeU + probeV), b = Sample(p - probeU + probeV);
            float c = Sample(p - probeU - probeV), d = Sample(p + probeU - probeV);
            float saddle = Math.Max(Math.Min(a, c) - Math.Max(b, d), Math.Min(b, d) - Math.Max(a, c));
            if (!float.IsFinite(saddle) || saddle < 12) return 0;
            float top = Sample(p - probeV + edgeU) - Sample(p - probeV - edgeU);
            float bottom = Sample(p + probeV + edgeU) - Sample(p + probeV - edgeU);
            float left = Sample(p - probeU + edgeV) - Sample(p - probeU - edgeV);
            float right = Sample(p + probeU + edgeV) - Sample(p + probeU - edgeV);
            if (!(top * bottom < 0 && left * right < 0)) return 0;
            float edges = Math.Min(Math.Min(Math.Abs(top), Math.Abs(bottom)), Math.Min(Math.Abs(left), Math.Abs(right)));
            return .32f * saddle + .68f * edges - p.DistanceTo(center) * .7f;
        }

        float Sample(Vector2 point)
        {
            int x = Mathf.FloorToInt(point.X), y = Mathf.FloorToInt(point.Y);
            if (x < 0 || y < 0 || x >= frame.Width - 1 || y >= frame.Height - 1) return float.NaN;
            float dx = point.X - x, dy = point.Y - y;
            return Mathf.Lerp(Mathf.Lerp(frame.Read(x, y), frame.Read(x + 1, y), dx),
                Mathf.Lerp(frame.Read(x, y + 1), frame.Read(x + 1, y + 1), dx), dy);
        }
    }

    internal static Fit? Estimate(Intrinsics initial, Grid grid, IReadOnlyList<View> views, Vector2I raster, CancellationToken token, bool estimateAspect = false)
    {
        if (views.Count < 5) return null;
        var best = initial;
        double minimum = Score(initial);
        if (estimateAspect && initial.Model == FootageCameraCalibration.ProjectionModel.Rectilinear)
        {
            var seed = FootagePlanarIntrinsicSeed.Fit(initial,
                views.Select(view => new FootagePlanarIntrinsicSeed.Observation(view.Board, view.Pixels)).ToArray(), token);
            if (seed is not { } recovered) return null;
            Try(recovered);
        }
        if (FootageBoardLens.Fit(initial, grid.Size, views.Select(view => view.Anchors).ToArray(), token, estimateAspect) is { } cornerSeed)
            Try(cornerSeed);
        for (int stage = 0; stage < 7; stage++)
        {
            double step = Math.Pow(.55, stage);
            for (int pass = 0; pass < 3; pass++)
            {
                var lens = best;
                foreach (int direction in new[] { -1, 1 })
                {
                    double delta = step * direction;
                    Try(lens with { VerticalFov = Math.Clamp(lens.VerticalFov + delta * 10, 5, 170) });
                    if (estimateAspect)
                        Try(lens with { Aspect = Math.Clamp(lens.Aspect * Math.Exp(delta * .12), .05, 20) });
                    Try(lens with { Principal = (lens.Principal + new Vector2((float)delta * .045f, 0)).Clamp(new Vector2(.1f, .1f), new Vector2(.9f, .9f)) });
                    Try(lens with { Principal = (lens.Principal + new Vector2(0, (float)delta * .045f)).Clamp(new Vector2(.1f, .1f), new Vector2(.9f, .9f)) });
                    Try(lens with { K1 = Math.Clamp(lens.K1 + delta * .12, -.9, .9) });
                    Try(lens with { K2 = Math.Clamp(lens.K2 + delta * .08, -.55, .55) });
                    if (lens.Model == FootageCameraCalibration.ProjectionModel.Rectilinear)
                    {
                        Try(lens with { P1 = Math.Clamp(lens.P1 + delta * .009, -.1, .1) });
                        Try(lens with { P2 = Math.Clamp(lens.P2 + delta * .009, -.1, .1) });
                    }
                }
                if (best == lens) break;
            }
        }
        var accepted = new Dictionary<double, FootageCameraCalibration.Calibration>();
        var errors = new List<double>();
        foreach (var view in views)
        {
            token.ThrowIfCancellationRequested();
            if (FootageCameraCalibration.SolveGrid(best, view.Board, view.Pixels) is not { } camera) continue;
            double error = FrameError(best, camera.Camera, view, raster);
            if (error > 3.25 || !double.IsFinite(error)) continue;
            accepted[view.Time] = camera;
            errors.Add(error);
        }
        if (accepted.Count < Math.Max(5, views.Count * 3 / 4) ||
            !accepted.Values.Any(a => accepted.Values.Any(b => a.Camera.Basis.Z.Dot(b.Camera.Basis.Z) < .97f))) return null;
        return new Fit(best, accepted, errors.Average());

        void Try(Intrinsics lens)
        {
            if (lens == best) return;
            double error = Score(lens);
            if (error >= minimum - 1e-5) return;
            minimum = error;
            best = lens;
        }
        double Score(Intrinsics lens)
        {
            double sum = 0;
            foreach (var view in views)
            {
                token.ThrowIfCancellationRequested();
                double error = FootageCameraCalibration.SolveGrid(lens, view.Board, view.Pixels) is { } camera
                    ? FrameError(lens, camera.Camera, view, raster) : 12;
                sum += Math.Min(error * error, 144);
            }
            return sum / views.Count + 2 * Math.Pow(lens.K2 - initial.K2, 2) + 8 *
                (Math.Pow(lens.P1 - initial.P1, 2) + Math.Pow(lens.P2 - initial.P2, 2));
        }
    }

    internal static double FrameError(Intrinsics lens, Transform3D camera, View view, Vector2 raster)
    {
        var inverse = camera.AffineInverse();
        double sum = 0;
        for (int i = 0; i < view.Board.Length; i++)
        {
            var point = view.Board[i];
            var actual = FootageCameraCalibration.ProjectCameraSpace(lens, inverse * new Vector3(point.X, point.Y, 0));
            if (!actual.IsFinite()) return double.PositiveInfinity;
            sum += ((actual - view.Pixels[i]) * raster).LengthSquared();
        }
        return Math.Sqrt(sum / view.Board.Length);
    }
}
