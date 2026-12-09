using Godot;
using System;
using System.Collections.Generic;

internal sealed class ClothSurfaceCollision
{
    // Dense meshes can generate many overlapping triangles when mapped to the simulation points.
    internal const int FaceLimit = 512;
    private readonly int[] _faces;
    private readonly HashSet<(int, int)> _neighbors = new();
    private readonly int _pointCount;
    private readonly float _thickness;

    public ClothSurfaceCollision(int pointCount, int[] faces, IEnumerable<(int A, int B)> edges, float thickness)
    {
        _pointCount = pointCount;
        _faces = faces;
        _thickness = float.IsFinite(thickness) ? Math.Clamp(thickness, .002f, 10f) : .04f;
        foreach (var (a, b) in edges)
        {
            if ((uint)a >= (uint)pointCount || (uint)b >= (uint)pointCount || a == b) continue;
            _neighbors.Add(a < b ? (a, b) : (b, a));
        }
    }

    private bool Neighbor(int a, int b) => _neighbors.Contains(a < b ? (a, b) : (b, a));

    public void Project(Vector3[] points, Vector3[] previous, bool[] pinned)
    {
        var margin = Vector3.One * _thickness;
        for (int face = 0; face < _faces.Length; face += 3)
        {
            int a = _faces[face], b = _faces[face + 1], c = _faces[face + 2];
            var low = points[a].Min(points[b]).Min(points[c])
                .Min(previous[a]).Min(previous[b]).Min(previous[c]) - margin;
            var high = points[a].Max(points[b]).Max(points[c])
                .Max(previous[a]).Max(previous[b]).Max(previous[c]) + margin;
            var oldNormal = (previous[b] - previous[a]).Cross(previous[c] - previous[a]).Normalized();
            float wa = pinned[a] ? 0f : 1f, wb = pinned[b] ? 0f : 1f, wc = pinned[c] ? 0f : 1f;
            for (int index = 0; index < _pointCount; index++)
            {
                if (index == a || index == b || index == c || pinned[index] && wa + wb + wc == 0)
                    continue;
                if (Neighbor(index, a) || Neighbor(index, b) || Neighbor(index, c))
                    continue;
                var current = points[index];
                var start = previous[index];
                var pointLow = current.Min(start);
                var pointHigh = current.Max(start);
                if (pointHigh.X < low.X || pointHigh.Y < low.Y || pointHigh.Z < low.Z ||
                    pointLow.X > high.X || pointLow.Y > high.Y || pointLow.Z > high.Z)
                    continue;

                var origin = points[a];
                var ab = points[b] - origin;
                var ac = points[c] - origin;
                var normal = ab.Cross(ac).Normalized();
                if (!normal.IsFinite() || normal.IsZeroApprox())
                    continue;
                float distance = (current - origin).Dot(normal);
                // A triangle can be temporarily degenerate in the previous
                // frame. Use its current orientation rather than treating its
                // old signed distance as zero for every point.
                var previousNormal = oldNormal.IsFinite() && !oldNormal.IsZeroApprox() ? oldNormal : normal;
                float oldDistance = (start - previous[a]).Dot(previousNormal);
                if (!float.IsFinite(distance) || !float.IsFinite(oldDistance)) continue;
                bool crossed = oldDistance * distance < 0;
                if (!crossed && Math.Abs(distance) >= _thickness)
                    continue;

                Vector3 weights;
                if (crossed)
                {
                    // Estimate the crossing against the moving triangle, so a point that
                    // crossed its plane far from the triangle does not get pulled back.
                    float t = oldDistance / (oldDistance - distance);
                    var at = previous[a].Lerp(points[a], t);
                    var bt = previous[b].Lerp(points[b], t);
                    var ct = previous[c].Lerp(points[c], t);
                    if (!Barycentric(start.Lerp(current, t) - at, bt - at, ct - at, out weights))
                        continue;
                }
                else if (!Barycentric(current - origin, ab, ac, out weights))
                    continue;

                float side = crossed ? Math.Sign(oldDistance) : Math.Sign(distance);
                if (side == 0)
                    side = oldDistance < 0 ? -1 : 1;
                float pointWeight = pinned[index] ? 0 : 1;
                float denominator = pointWeight + wa * weights.X * weights.X
                    + wb * weights.Y * weights.Y + wc * weights.Z * weights.Z;
                if (denominator <= 0)
                    continue;
                var correction = normal * ((_thickness * side - distance) / denominator);
                points[index] += correction * pointWeight;
                points[a] -= correction * (wa * weights.X);
                points[b] -= correction * (wb * weights.Y);
                points[c] -= correction * (wc * weights.Z);
            }
        }
    }

    private static bool Barycentric(Vector3 offset, Vector3 ab, Vector3 ac, out Vector3 weights)
    {
        float aa = ab.LengthSquared(), bb = ac.LengthSquared(), cross = ab.Dot(ac);
        float determinant = aa * bb - cross * cross;
        weights = default;
        if (determinant <= aa * bb * .000001f || determinant <= 0)
            return false;
        float alongAb = offset.Dot(ab), alongAc = offset.Dot(ac);
        float b = (bb * alongAb - cross * alongAc) / determinant;
        float c = (aa * alongAc - cross * alongAb) / determinant;
        float a = 1 - b - c;
        weights = new Vector3(a, b, c);
        return a >= 0 && b >= 0 && c >= 0;
    }
}
