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
        for (int face = 0; face + 2 < _faces.Length; face += 3)
        {
            int a = _faces[face], b = _faces[face + 1], c = _faces[face + 2];
            if ((uint)a >= (uint)_pointCount || (uint)b >= (uint)_pointCount || (uint)c >= (uint)_pointCount ||
                a == b || b == c || a == c || !points[a].IsFinite() || !points[b].IsFinite() || !points[c].IsFinite() ||
                !previous[a].IsFinite() || !previous[b].IsFinite() || !previous[c].IsFinite()) continue;
            var low = points[a].Min(points[b]).Min(points[c])
                .Min(previous[a]).Min(previous[b]).Min(previous[c]) - margin;
            var high = points[a].Max(points[b]).Max(points[c])
                .Max(previous[a]).Max(previous[b]).Max(previous[c]) + margin;
            float wa = pinned[a] ? 0f : 1f, wb = pinned[b] ? 0f : 1f, wc = pinned[c] ? 0f : 1f;
            for (int index = 0; index < _pointCount; index++)
            {
                if (index == a || index == b || index == c || pinned[index] && wa + wb + wc == 0)
                    continue;
                if (Neighbor(index, a) || Neighbor(index, b) || Neighbor(index, c))
                    continue;
                var current = points[index];
                var start = previous[index];
                if (!current.IsFinite() || !start.IsFinite()) continue;
                var pointLow = current.Min(start);
                var pointHigh = current.Max(start);
                if (pointHigh.X < low.X || pointHigh.Y < low.Y || pointHigh.Z < low.Z ||
                    pointLow.X > high.X || pointLow.Y > high.Y || pointLow.Z > high.Z)
                    continue;

                if (!SweptContact(start, current, previous[a], previous[b], previous[c],
                    points[a], points[b], points[c], _thickness, out var weights, out var normal))
                    continue;

                var separation = current - points[a] - (points[b] - points[a]) * weights.Y - (points[c] - points[a]) * weights.Z;
                float penetration = _thickness - separation.Dot(normal);
                if (!float.IsFinite(penetration) || penetration <= 0) continue;
                float pointWeight = pinned[index] ? 0 : 1;
                float denominator = pointWeight + wa * weights.X * weights.X
                    + wb * weights.Y * weights.Y + wc * weights.Z * weights.Z;
                if (denominator <= .000001f) continue;
                var correction = normal * (penetration / denominator);
                points[index] += correction * pointWeight;
                points[a] -= correction * (wa * weights.X);
                points[b] -= correction * (wb * weights.Y);
                points[c] -= correction * (wc * weights.Z);
            }
        }
    }

    // The distance to a moving triangle is Lipschitz bounded by the largest
    // relative vertex displacement. Advancing by gap / speed avoids missing
    // contact just because the triangle rotates or its endpoint planes agree.
    // Bounded iterations, no temporal sample buffers.
    private static bool SweptContact(Vector3 p0, Vector3 p1, Vector3 a0, Vector3 b0, Vector3 c0,
        Vector3 a1, Vector3 b1, Vector3 c1, float thickness, out Vector3 weights, out Vector3 normal)
        => SweptContactFraction(p0,p1,a0,b0,c0,a1,b1,c1,thickness,out weights,out normal,out _);

    internal static bool SweptContactFraction(Vector3 p0, Vector3 p1, Vector3 a0, Vector3 b0, Vector3 c0,
        Vector3 a1, Vector3 b1, Vector3 c1, float thickness, out Vector3 weights, out Vector3 normal,out float fraction)
    {
        weights = default;
        normal = default;
        fraction = 1;
        var dp = p1 - p0;
        var da = a1 - a0;
        var db = b1 - b0;
        var dc = c1 - c0;
        float speed = Math.Max((dp - da).Length(), Math.Max((dp - db).Length(), (dp - dc).Length()));
        if (!float.IsFinite(speed)) return false;
        float t = 0;
        float tolerance = Math.Max(1e-7f, thickness * .001f);
        for (int iteration = 0; iteration < 32; iteration++)
        {
            var p = p0 + dp * t;
            var a = a0 + da * t;
            var b = b0 + db * t;
            var c = c0 + dc * t;
            weights = ClosestWeights(p, a, b, c);
            var delta = p - a - (b - a) * weights.Y - (c - a) * weights.Z;
            float distance = delta.Length();
            if (!float.IsFinite(distance)) return false;
            if (distance <= thickness + tolerance)
            {
                normal = distance > 1e-7f ? delta / distance : (b - a).Cross(c - a).Normalized();
                if (distance <= 1e-7f)
                {
                    var relative = dp - (da * weights.X + db * weights.Y + dc * weights.Z);
                    if (relative.Dot(normal) > 0) normal = -normal;
                }
                fraction=t;
                return normal.IsFinite() && !normal.IsZeroApprox();
            }
            if (speed <= 1e-7f || t >= 1) return false;
            float next = t + (distance - thickness) / speed;
            if (next <= t) break;
            t = Math.Min(1, next);
        }
        // Bounded fallback for slowly converging grazing contacts.
        weights = ClosestWeights(p1, a1, b1, c1);
        var endDelta = p1 - a1 - (b1 - a1) * weights.Y - (c1 - a1) * weights.Z;
        float endDistance = endDelta.Length();
        if (!float.IsFinite(endDistance) || endDistance >= thickness) return false;
        normal = endDistance > 1e-7f ? endDelta / endDistance : (b1 - a1).Cross(c1 - a1).Normalized();
        return normal.IsFinite() && !normal.IsZeroApprox();
    }

    private static double Dot(Vector3 a, Vector3 b) =>
        (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;

    private static Vector3 ClosestWeights(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var offset = point - a;
        double aa = Dot(ab, ab), cc = Dot(ac, ac), cross = Dot(ab, ac);
        double determinant = aa * cc - cross * cross;
        if (determinant > aa * cc * 1e-12 && determinant > 0)
        {
            double d = Dot(offset, ab), e = Dot(offset, ac);
            double y = (cc * d - cross * e) / determinant;
            double z = (aa * e - cross * d) / determinant;
            if (y >= 0 && z >= 0 && y + z <= 1)
                return new Vector3((float)(1 - y - z), (float)y, (float)z);
        }

        // Degenerate or outside the face: use the closest boundary segment.
        Vector3 best = Vector3.Right;
        double bestDistance = double.PositiveInfinity;
        void Segment(Vector3 from, Vector3 to, Vector3 fromWeight, Vector3 toWeight)
        {
            var direction = to - from;
            double length = Dot(direction, direction);
            float t = length > 0 ? (float)Math.Clamp(Dot(point - from, direction) / length, 0, 1) : 0;
            var difference = point - from - direction * t;
            double distance = Dot(difference, difference);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = fromWeight.Lerp(toWeight, t);
            }
        }

        var wa = new Vector3(1, 0, 0);
        var wb = new Vector3(0, 1, 0);
        var wc = new Vector3(0, 0, 1);
        Segment(a, b, wa, wb);
        Segment(b, c, wb, wc);
        Segment(c, a, wc, wa);
        return best;
    }
}
