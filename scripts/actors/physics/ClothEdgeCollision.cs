using Godot;
using System;
using System.Collections.Generic;

internal sealed class ClothEdgeCollision
{
    private const int PairBudget = 8192;
    private readonly (int A, int B)[] _edges;
    private readonly HashSet<(int, int)> _adjacent = new();
    private readonly SweptEdge[] _sweep;
    private readonly float _thickness;

    private readonly record struct SweptEdge(int Index, Vector3 Low, Vector3 High);
    private readonly record struct Closest(float A, float B, Vector3 Delta);

    internal ClothEdgeCollision(int count, int[] faces, float thickness)
        : this(count, TriangleEdges(faces), thickness) { }

    private static IEnumerable<(int A, int B)> TriangleEdges(int[] faces)
    {
        for (int index = 0; index + 2 < faces.Length; index += 3)
        {
            int a = faces[index], b = faces[index + 1], c = faces[index + 2];
            yield return (a, b);
            yield return (b, c);
            yield return (c, a);
        }
    }

    // Guide chains use the same swept segment contact solver as cloth,
    // without manufacturing degenerate triangle faces.
    internal ClothEdgeCollision(int count, IEnumerable<(int A, int B)> links, float thickness)
    {
        _thickness = float.IsFinite(thickness) ? Math.Clamp(thickness, .002f, 10) : .04f;
        var edges = new List<(int, int)>();
        foreach (var (a, b) in links) Add(a, b);
        _edges = edges.ToArray();
        _sweep = new SweptEdge[_edges.Length];
        return;

        void Add(int a, int b)
        {
            if (a == b || (uint)a >= (uint)count || (uint)b >= (uint)count) return;
            if (!_adjacent.Add(a < b ? (a, b) : (b, a))) return;
            edges.Add((a, b));
        }
    }

    private bool Adjacent(int a, int b) => a == b || _adjacent.Contains(a < b ? (a, b) : (b, a));

    internal void Project(Vector3[] points, Vector3[] previous, bool[] pinned)
    {
        int count = 0;
        for (int index = 0; index < _edges.Length; index++)
        {
            var (a, b) = _edges[index];
            if (!points[a].IsFinite() || !points[b].IsFinite() || !previous[a].IsFinite() || !previous[b].IsFinite()) continue;
            _sweep[count++] = new SweptEdge(index,
                points[a].Min(points[b]).Min(previous[a]).Min(previous[b]),
                points[a].Max(points[b]).Max(previous[a]).Max(previous[b]));
        }
        Array.Sort(_sweep, 0, count, Comparer<SweptEdge>.Create(static (a, b) =>
        {
            int order = a.Low.X.CompareTo(b.Low.X);
            return order == 0 ? a.Index.CompareTo(b.Index) : order;
        }));
        int tested = 0;
        for (int left = 0; left < count; left++)
        {
            var first = _sweep[left];
            var (a, b) = _edges[first.Index];
            for (int right = left + 1; right < count; right++)
            {
                var second = _sweep[right];
                if (second.Low.X > first.High.X + _thickness) break;
                if (second.High.Y < first.Low.Y - _thickness || second.Low.Y > first.High.Y + _thickness ||
                    second.High.Z < first.Low.Z - _thickness || second.Low.Z > first.High.Z + _thickness)
                    continue;
                var (c, d) = _edges[second.Index];
                if (pinned[a] && pinned[b] && pinned[c] && pinned[d] ||
                    Adjacent(a, c) || Adjacent(a, d) || Adjacent(b, c) || Adjacent(b, d))
                    continue;
                SolvePair(a, b, c, d, points, previous, pinned, _thickness);
                if (++tested >= PairBudget) return;
            }
        }
    }

    internal static void SolvePair(int a, int b, int c, int d, Vector3[] points, Vector3[] previous, bool[] pinned, float thickness)
    {
        var va = points[a] - previous[a];
        var vb = points[b] - previous[b];
        var vc = points[c] - previous[c];
        var vd = points[d] - previous[d];
        float speed = Math.Max(Math.Max((va - vc).Length(), (va - vd).Length()),
            Math.Max((vb - vc).Length(), (vb - vd).Length()));
        if (!float.IsFinite(speed)) return;
        Closest At(float time)
        {
            var start = previous[a] + va * time;
            var otherStart = previous[c] + vc * time;
            var first = previous[b] + vb * time - start;
            var second = previous[d] + vd * time - otherStart;
            RopeSelfCollision.ClosestParameters(start - otherStart, first, second, out float t, out float u);
            return new Closest(t, u, start - otherStart + first * t - second * u);
        }

        float time = 0;
        Closest before = At(0);
        Closest hit = before;
        float startDistance = before.Delta.Length();
        bool swept = startDistance is > .000001f && startDistance < thickness &&
            (va.Lerp(vb, before.A) - vc.Lerp(vd, before.B)).Dot(before.Delta) < 0;
        if (speed > .000001f && startDistance >= thickness)
        {
            // Relative endpoint motion bounds how fast segment separation can shrink.
            for (int step = 0; step < 24 && time < 1; step++)
            {
                float gap = hit.Delta.Length() - thickness;
                if (gap <= thickness * .001f)
                {
                    swept = true;
                    break;
                }
                time += gap / speed;
                if (time >= 1) break;
                hit = At(time);
            }
        }
        if (!swept)
        {
            hit = At(1);
            if (hit.Delta.LengthSquared() >= thickness * thickness) return;
        }

        var normal = hit.Delta.Normalized();
        if (normal.IsZeroApprox()) normal = before.Delta.Normalized();
        if (normal.IsZeroApprox()) normal = (points[b] - points[a]).Cross(points[d] - points[c]).Normalized();
        if (normal.IsZeroApprox())
        {
            var direction = (points[b] - points[a]).Normalized();
            var axis = Math.Abs(direction.Dot(Vector3.Up)) < .9f ? Vector3.Up : Vector3.Right;
            normal = direction.Cross(axis).Normalized();
            if (normal.IsZeroApprox()) normal = Vector3.Right;
        }
        if (!normal.IsFinite()) return;
        var separation = points[a].Lerp(points[b], hit.A) - points[c].Lerp(points[d], hit.B);
        float correction = thickness - separation.Dot(normal);
        if (!float.IsFinite(correction) || correction <= 0) return;
        float wa = pinned[a] ? 0 : 1 - hit.A, wb = pinned[b] ? 0 : hit.A;
        float wc = pinned[c] ? 0 : 1 - hit.B, wd = pinned[d] ? 0 : hit.B;
        float denominator = wa * wa + wb * wb + wc * wc + wd * wd;
        if (denominator <= .000001f) return;
        var push = normal * (correction / denominator);
        points[a] += push * wa;
        points[b] += push * wb;
        points[c] -= push * wc;
        points[d] -= push * wd;
    }
}
