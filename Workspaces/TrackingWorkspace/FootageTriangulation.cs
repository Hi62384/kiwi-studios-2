using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static class FootageTriangulation
{
    internal readonly record struct Observation(Transform3D Camera, Vector2 Image);
    internal readonly record struct Point(Vector3 World, int Inliers, double Error);

    internal static Point? Solve(FootageCameraCalibration.Intrinsics lens, Observation[] input, float maximumError,
        CancellationToken cancellation = default)
    {
        if (input.Length < 3 || !float.IsFinite(maximumError) || maximumError <= 0) return null;
        var usable = input.Where(frame => frame.Camera.IsFinite() && frame.Image.IsFinite() &&
            Math.Abs(frame.Camera.Basis.Determinant()) > 1e-8f).ToArray();
        if (usable.Length < 3) return null;
        var observations = SelectViews(usable, cancellation);
        var rays = observations.Select(frame => FootageCameraCalibration.WorldRay(lens, frame.Camera, frame.Image)).ToArray();
        float limit = maximumError * maximumError;
        var inliers = new List<int>();
        int required = Math.Max(3, (int)Math.Ceiling(observations.Length * .65));
        int[] best = Array.Empty<int>();
        double bestError = double.PositiveInfinity;
        double Score(Vector3 position)
        {
            inliers.Clear();
            double error = 0;
            for (int i = 0; i < observations.Length; i++)
            {
                var pixel = FootageCameraCalibration.Project(lens, observations[i].Camera, position);
                if (!pixel.IsFinite()) continue;
                float difference = pixel.DistanceSquaredTo(observations[i].Image);
                if (!float.IsFinite(difference) || difference > limit) continue;
                inliers.Add(i);
                error += difference;
            }
            return error;
        }

        for (int a = 0; a < observations.Length - 1; a++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int b = a + 1; b < observations.Length; b++)
            {
                var u = rays[a];
                var v = rays[b];
                if (!u.IsFinite() || !v.IsFinite()) continue;
                var delta = observations[a].Camera.Origin - observations[b].Camera.Origin;
                if (delta.LengthSquared() < .000001f) continue;
                float c = u.Dot(v), denominator = 1 - c * c;
                if (denominator < .0003f) continue;
                float d = u.Dot(delta), e = v.Dot(delta);
                float s = (c * e - d) / denominator, t = (e - c * d) / denominator;
                if (s <= .001f || t <= .001f) continue;
                var point = (observations[a].Camera.Origin + u * s + observations[b].Camera.Origin + v * t) / 2;
                double error = Score(point);
                if (inliers.Count < required || inliers.Count < best.Length || inliers.Count == best.Length && error >= bestError) continue;
                best = inliers.ToArray();
                bestError = error;
            }
        }
        if (best.Length < required) return null;

        var matrix = new Basis(Vector3.Zero, Vector3.Zero, Vector3.Zero);
        var rhs = Vector3.Zero;
        foreach (int i in best)
        {
            var r = rays[i];
            var contribution = new Basis(Vector3.Right - r * r.X, Vector3.Up - r * r.Y, Vector3.Back - r * r.Z);
            matrix.X += contribution.X;
            matrix.Y += contribution.Y;
            matrix.Z += contribution.Z;
            rhs += contribution * observations[i].Camera.Origin;
        }
        if (Math.Abs(matrix.Determinant()) < .000001f) return null;
        var world = matrix.Inverse() * rhs;
        if (!world.IsFinite()) return null;
        double residual = Score(world);
        return inliers.Count < required ? null : new Point(world, inliers.Count, Math.Sqrt(residual / inliers.Count));
    }

    private static Observation[] SelectViews(Observation[] input, CancellationToken cancellation)
    {
        const int limit = 32;
        if (input.Length <= limit) return input;
        // Favor different camera centers rather than equally spaced timestamps:
        // a slow or stationary section should not displace the views with
        // parallax needed for reliable depth. Keep endpoints for continuity.
        var chosen = new bool[input.Length];
        var distance = new float[input.Length];
        Array.Fill(distance, float.PositiveInfinity);
        var selected = new List<int>(limit);
        void Add(int index)
        {
            chosen[index] = true;
            selected.Add(index);
            var center = input[index].Camera.Origin;
            for (int i = 0; i < input.Length; i++)
                distance[i] = Math.Min(distance[i], center.DistanceSquaredTo(input[i].Camera.Origin));
        }
        Add(0);
        Add(input.Length - 1);
        while (selected.Count < limit)
        {
            cancellation.ThrowIfCancellationRequested();
            int best = -1;
            float farthest = -1;
            for (int i = 0; i < input.Length; i++)
                if (!chosen[i] && distance[i] > farthest)
                {
                    best = i;
                    farthest = distance[i];
                }
            if (best < 0) break;
            Add(best);
        }
        selected.Sort();
        return selected.Select(index => input[index]).ToArray();
    }
}
