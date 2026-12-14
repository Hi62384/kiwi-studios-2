using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static class FootageStereoPairCalibration
{
    internal sealed record Fit(Transform3D RightCamera, int Matches, int Inliers, double ReprojectionRms);
    private readonly record struct Match(FootageRelativePose.Pair Source, Vector3 LeftRay, Vector3 RightRay);
    private readonly record struct ScoredFit(Fit Fit, double Cost);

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
        var matches = raw.Select(pair => new Match(pair,
            FootageCameraCalibration.WorldRay(leftLens, Transform3D.Identity, pair.First),
            FootageCameraCalibration.WorldRay(rightLens, Transform3D.Identity, pair.Second)))
            .Where(pair => pair.LeftRay.IsFinite() && pair.RightRay.IsFinite() &&
                pair.LeftRay.Z < -.00001f && pair.RightRay.Z < -.00001f).ToArray();
        if (matches.Length < 12) return null;
        float scale = (float)baseline;
        if (!float.IsFinite(scale) || scale <= 0) return null;
        var dimensions = (Vector2)size;
        double leftFx = leftLens.Fx * size.X, leftFy = leftLens.Fy * size.Y;
        double rightFx = rightLens.Fx * size.X, rightFy = rightLens.Fy * size.Y;
        const double cutoff = 3.5;

        // Optimize the calibrated essential geometry on the five actual pose
        // degrees of freedom. Eight-point algebraic fitting is an initializer,
        // not the final metric pose estimate, especially for small baselines.
        double Residual(Match match, Basis rotation, Vector3 translation)
        {
            Vector3 a = match.LeftRay / -match.LeftRay.Z;
            Vector3 b = rotation * (match.RightRay / -match.RightRay.Z);
            Vector3 da = b.Cross(translation), db = translation.Cross(a);
            double ax = da.X / leftFx, ay = da.Y / leftFy;
            double bx = db.Dot(rotation.X) / rightFx, by = db.Dot(rotation.Y) / rightFy;
            double variance = ax * ax + ay * ay + bx * bx + by * by;
            if (!double.IsFinite(variance) || variance < 1e-16) return 1000;
            return a.Dot(da) / Math.Sqrt(variance);
        }

        double Cost(Basis rotation, Vector3 direction)
        {
            double sum = 0;
            foreach (var match in matches)
            {
                double r = Residual(match, rotation, direction);
                sum += double.IsFinite(r) ? Math.Min(r * r, 2 * cutoff * cutoff) : 2 * cutoff * cutoff;
            }
            return sum;
        }

        Transform3D Optimize(Transform3D seed, bool fixedRotation)
        {
            Basis rotation = seed.Basis;
            Vector3 direction = seed.Origin.Normalized();
            if (direction.IsZeroApprox()) return seed;
            int n = fixedRotation ? 2 : 5;
            const float epsilon = .0002f;
            for (int iteration = 0; iteration < 24; iteration++)
            {
                cancellation.ThrowIfCancellationRequested();
                var axis = Math.Abs(direction.Y) < .85f ? Vector3.Up : Vector3.Right;
                Vector3 u = direction.Cross(axis).Normalized(), v = direction.Cross(u).Normalized();
                (Basis Rotation, Vector3 Direction) Perturb(double[] delta, double rate)
                {
                    var shift = (u * (float)(delta[0] * rate) + v * (float)(delta[1] * rate));
                    var next = (direction + shift).Normalized();
                    var turn = fixedRotation ? Vector3.Zero : new Vector3(
                        (float)(delta[2] * rate), (float)(delta[3] * rate), (float)(delta[4] * rate));
                    return ((Basis.FromEuler(turn) * rotation).Orthonormalized(), next);
                }
                var plus = new (Basis Rotation, Vector3 Direction)[n];
                var minus = new (Basis Rotation, Vector3 Direction)[n];
                for (int i = 0; i < n; i++)
                {
                    var unit = new double[n]; unit[i] = epsilon;
                    plus[i] = Perturb(unit, 1);
                    minus[i] = Perturb(unit, -1);
                }
                var system = new double[n, n + 1];
                var jacobian = new double[n];
                int supported = 0;
                foreach (var match in matches)
                {
                    double error = Residual(match, rotation, direction);
                    if (!double.IsFinite(error) || Math.Abs(error) > 4 * cutoff) continue;
                    double weight = Math.Min(1, 1.5 / Math.Max(.00001, Math.Abs(error)));
                    for (int i = 0; i < n; i++)
                        jacobian[i] = (Residual(match, plus[i].Rotation, plus[i].Direction) -
                            Residual(match, minus[i].Rotation, minus[i].Direction)) / (2 * epsilon);
                    if (jacobian.Any(value => !double.IsFinite(value))) continue;
                    supported++;
                    for (int i = 0; i < n; i++)
                    {
                        system[i, n] -= jacobian[i] * error * weight;
                        for (int j = 0; j < n; j++) system[i, j] += jacobian[i] * jacobian[j] * weight;
                    }
                }
                if (supported < 12) break;
                for (int i = 0; i < n; i++) system[i, i] += Math.Max(1e-6, system[i, i] * .0001);
                if (!FootageCameraResection.Eliminate(system)) break;
                var step = Enumerable.Range(0, n).Select(i => Math.Clamp(system[i, n], -.2, .2)).ToArray();
                if (step.Any(value => !double.IsFinite(value)) || step.Sum(value => value * value) < 1e-12) break;
                double oldCost = Cost(rotation, direction);
                bool improved = false;
                for (double rate = 1; rate >= .03125; rate *= .5)
                {
                    var next = Perturb(step, rate);
                    if (!next.Direction.IsFinite() || Cost(next.Rotation, next.Direction) >= oldCost - 1e-8) continue;
                    rotation = next.Rotation; direction = next.Direction;
                    improved = true;
                    break;
                }
                if (!improved) break;
            }
            return new Transform3D(rotation, direction * scale);
        }

        ScoredFit? Evaluate(Transform3D camera)
        {
            if (!FootageCameraCalibration.ValidCamera(camera)) return null;
            var accepted = new List<(Vector2 First, Vector2 Second, double Error)>(matches.Length);
            double cost = 0;
            foreach (var match in matches)
            {
                Vector3 a = match.LeftRay, b = camera.Basis * match.RightRay;
                float cosine = a.Dot(b), denominator = 1 - cosine * cosine;
                double error = cutoff;
                if (denominator > .000025f)
                {
                    float p = a.Dot(camera.Origin), q = b.Dot(camera.Origin);
                    float distanceA = (p - cosine * q) / denominator;
                    float distanceB = (cosine * p - q) / denominator;
                    if (distanceA > 0 && distanceB > 0)
                    {
                        Vector3 point = (a * distanceA + camera.Origin + b * distanceB) * .5f;
                        var first = FootageCameraCalibration.Project(leftLens, Transform3D.Identity, point);
                        var second = FootageCameraCalibration.Project(rightLens, camera, point);
                        double measured = Math.Max(((first - match.Source.First) * dimensions).Length(),
                            ((second - match.Source.Second) * dimensions).Length());
                        if (double.IsFinite(measured) && measured <= cutoff)
                        {
                            error = measured;
                            accepted.Add((match.Source.First, match.Source.Second, measured));
                        }
                    }
                }
                cost += error * error;
            }
            if (accepted.Count < Math.Max(12, (int)Math.Ceiling(raw.Length * .6))) return null;
            bool Spread(IEnumerable<Vector2> points)
            {
                var p = points.ToArray();
                return p.Max(v => v.X) - p.Min(v => v.X) >= .25f && p.Max(v => v.Y) - p.Min(v => v.Y) >= .25f;
            }
            if (!Spread(accepted.Select(p => p.First)) || !Spread(accepted.Select(p => p.Second))) return null;
            double rms = Math.Sqrt(accepted.Average(p => p.Error * p.Error));
            return rms <= 2.5 ? new ScoredFit(new Fit(camera, raw.Length, accepted.Count, rms), cost) : null;
        }

        ScoredFit? best = null, parallel = null;
        void Consider(Transform3D pose, bool fixedRotation = false)
        {
            foreach (var camera in new[] { pose, new Transform3D(pose.Basis, -pose.Origin) })
            {
                var candidate = Evaluate(camera);
                if (candidate is not { } fit) continue;
                if (best == null || fit.Cost < best.Value.Cost) best = fit;
                if (fixedRotation && (parallel == null || fit.Cost < parallel.Value.Cost)) parallel = fit;
            }
        }
        if (solved is { } result && FootageCameraCalibration.ValidCamera(result.Camera))
        {
            Consider(result.Camera);
            Consider(Optimize(result.Camera, false));
        }

        // A translation-only hypothesis is identifiable even when the
        // eight-point solve has weak rotation/translation conditioning. Fit
        // it from the actual bearing planes; never assume horizontal motion.
        var normals = matches.Select(match => match.LeftRay.Cross(match.RightRay))
            .Where(normal => normal.LengthSquared() > 1e-7f).Select(normal => normal.Normalized()).ToArray();
        if (normals.Length >= 12)
        {
            var random = new Random(1729);
            Vector3 direction = Vector3.Zero;
            double lowest = double.PositiveInfinity;
            for (int i = 0; i < 128; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                int a = random.Next(normals.Length), b = random.Next(normals.Length);
                var candidate = normals[a].Cross(normals[b]);
                if (candidate.LengthSquared() < .00001f) continue;
                candidate = candidate.Normalized();
                double cost = Cost(Basis.Identity, candidate);
                if (cost >= lowest) continue;
                lowest = cost; direction = candidate;
            }
            if (!direction.IsZeroApprox())
            {
                var seed = new Transform3D(Basis.Identity, direction * scale);
                var translated = Optimize(seed, true);
                Consider(translated, true);
                Consider(Optimize(translated, false));
            }
        }
        // Prefer the nested translation-only model only if independently
        // observed pixels already support it to subpixel accuracy and a
        // more complex rotation explains essentially no additional evidence.
        if (parallel is { } simple && (best == null ||
            simple.Fit.ReprojectionRms <= .75 && simple.Fit.Inliers >= best.Value.Fit.Inliers * .9 &&
            simple.Cost <= best.Value.Cost + matches.Length * .12))
            return simple.Fit;
        return best?.Fit;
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
