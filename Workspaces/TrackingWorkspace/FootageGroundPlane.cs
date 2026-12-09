using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

internal static class FootageGroundPlane
{
    internal readonly record struct Plane(Vector3 Normal, float Offset, int Inliers, double Rms);

    internal static Plane? Find(Vector3[] points, float tolerance, float maxTilt, float minTilt = 0, int minimumInliers = 4,
        float minimumFraction = .25f)
    {
        points = points.Where(point => point.IsFinite()).Distinct().ToArray();
        if (points.Length < 4 || !float.IsFinite(tolerance) || tolerance <= 0 ||
            !float.IsFinite(maxTilt) || maxTilt is <= 0 or > 90 ||
            !float.IsFinite(minTilt) || minTilt < 0 || minTilt > maxTilt) return null;
        float minUp = Mathf.Cos(Mathf.DegToRad(maxTilt));
        float maxUp = Mathf.Cos(Mathf.DegToRad(minTilt));
        var random = new Random(531);
        Plane? best = null;
        for (int i = 0; i < 512; i++)
        {
            Vector3 a = points[random.Next(points.Length)], b = points[random.Next(points.Length)],
                c = points[random.Next(points.Length)];
            Vector3 first = b - a, second = c - a;
            Vector3 cross = first.Cross(second);
            if (cross.LengthSquared() < Math.Max(1e-24f, first.LengthSquared() * second.LengthSquared() * 1e-6f))
                continue;
            Vector3 normal = cross.Normalized();
            if (Math.Abs(normal.Y) < minUp || Math.Abs(normal.Y) > maxUp + .000001f) continue;
            if (normal.Y < 0) normal = -normal;
            var candidate = Measure(normal, normal.Dot(a));
            if (best is not { } current || candidate.Inliers > current.Inliers ||
                (candidate.Inliers == current.Inliers && candidate.Rms < current.Rms)) best = candidate;
        }
        if (best is not { } plane || plane.Inliers < Math.Max(4, minimumInliers) ||
            plane.Inliers < points.Length * minimumFraction) return null;
        for (int pass = 0; pass < 2; pass++)
        {
            var inliers = points.Where(point => Math.Abs(plane.Normal.Dot(point) - plane.Offset) <= tolerance).ToArray();
            var center = inliers.Aggregate(Vector3.Zero, (sum, point) => sum + point) / inliers.Length;
            var scatter = new double[3, 3];
            foreach (var point in inliers)
            {
                var delta = point - center;
                for (int row = 0; row < 3; row++)
                    for (int col = row; col < 3; col++) scatter[row, col] += (double)delta[row] * delta[col];
            }
            for (int row = 0; row < 3; row++)
                for (int col = row + 1; col < 3; col++) scatter[col, row] = scatter[row, col];
            var axes = FootageRelativePose.Eigenvectors(scatter, out var order);
            int narrow = order[0];
            int middle = order[1];
            double spread = 0;
            for (int row = 0; row < 3; row++)
                for (int col = 0; col < 3; col++)
                    spread += axes[row, middle] * scatter[row, col] * axes[col, middle];
            if (spread <= tolerance * tolerance) return null;
            var normal = new Vector3((float)axes[0, narrow], (float)axes[1, narrow], (float)axes[2, narrow]);
            if (normal.Y < 0) normal = -normal;
            if (normal.Y < minUp || normal.Y > maxUp + .000001f) break;
            var refined = Measure(normal, normal.Dot(center));
            if (refined.Inliers < plane.Inliers || (refined.Inliers == plane.Inliers && refined.Rms > plane.Rms)) break;
            plane = refined;
        }
        return plane;

        Plane Measure(Vector3 normal, float offset)
        {
            int matches = 0;
            double error = 0;
            foreach (var point in points)
            {
                float residual = normal.Dot(point) - offset;
                if (Math.Abs(residual) > tolerance) continue;
                matches++;
                error += (double)residual * residual;
            }
            return new Plane(normal, offset, matches, Math.Sqrt(error / Math.Max(1, matches)));
        }
    }

    internal sealed record Surface(Plane Fit, Vector3[] Points);

    internal static Surface[] FindSurfaces(Vector3[] points, float tolerance, int minimumInliers, float minimumArea,
        float minimumTilt, float maximumTilt, float mergeAngle = 0)
    {
        var remaining = points.Where(point => point.IsFinite()).Distinct().ToArray();
        var surfaces = new List<Surface>();
        for (int attempt = 0; attempt < 8 && remaining.Length >= minimumInliers; attempt++)
        {
            if (Find(remaining, tolerance, maximumTilt, minimumTilt, minimumInliers, 0) is not { } plane) break;
            var matched = new List<Vector3>(plane.Inliers);
            var outside = new List<Vector3>(remaining.Length - plane.Inliers);
            var right = plane.Normal.Cross(Math.Abs(plane.Normal.Y) > .9f ? Vector3.Back : Vector3.Up).Normalized();
            var up = plane.Normal.Cross(right);
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = -min;
            foreach (var point in remaining)
            {
                if (Math.Abs(plane.Normal.Dot(point) - plane.Offset) > tolerance) { outside.Add(point); continue; }
                matched.Add(point);
                var flat = new Vector2(right.Dot(point), up.Dot(point));
                min = min.Min(flat);
                max = max.Max(flat);
            }
            var size = max - min;
            if (matched.Count >= minimumInliers && size.X * size.Y >= minimumArea)
                surfaces.Add(new Surface(plane, matched.ToArray()));
            if (outside.Count == remaining.Length) break;
            remaining = outside.ToArray();
        }
        if (mergeAngle > 0)
        {
            float cosine = Mathf.Cos(Mathf.DegToRad(mergeAngle));
            for (int first = 0; first < surfaces.Count; first++)
            for (int second = surfaces.Count - 1; second > first; second--)
            {
                var a = surfaces[first];
                var b = surfaces[second];
                float alignment = a.Fit.Normal.Dot(b.Fit.Normal);
                if (Math.Abs(alignment) < cosine ||
                    Math.Abs(a.Fit.Offset - b.Fit.Offset * Math.Sign(alignment)) > tolerance * 2) continue;
                var combined = a.Points.Concat(b.Points).ToArray();
                if (Find(combined, tolerance, maximumTilt, minimumTilt, minimumInliers, .9f) is not { } fit) continue;
                var inliers = combined.Where(point => Math.Abs(fit.Normal.Dot(point) - fit.Offset) <= tolerance).ToArray();
                surfaces[first] = new Surface(fit, inliers);
                surfaces.RemoveAt(second);
            }
        }
        return surfaces.ToArray();
    }
}
