using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;

internal sealed class RoadRouteCrossings : IDisposable
{
    private readonly record struct Segment(int Road, Vector3 Start, Vector3 End);
    private readonly WorldSpatialIndex _index = new();
    private readonly List<Segment> _segments = new();
    private readonly Vector2 _start, _end;

    internal RoadRouteCrossings(GArray roads, int ignore, Vector3 start, Vector3 end)
    {
        _start = Flat(start);
        _end = Flat(end);
        for (int i = 0; i < roads.Count; i++)
        {
            if (i == ignore || roads[i].VariantType != Variant.Type.Dictionary) continue;
            using var road = roads[i].AsGodotDictionary();
            if (!road.GetValueOrDefault("enabled", true).AsBool()) continue;
            var points = road.GetValueOrDefault("points", Array.Empty<Vector3>()).AsVector3Array();
            for (int p = 1; p < points.Length; p++)
            {
                var a = points[p - 1];
                var b = points[p];
                if (!a.IsFinite() || !b.IsFinite() || Flat(a).IsEqualApprox(Flat(b))) continue;
                _index.add(Bounds(Flat(a), Flat(b)), _segments.Count);
                _segments.Add(new Segment(i, a, b));
            }
        }
    }

    internal int Count(Vector3 first, Vector3 last)
    {
        if (!first.IsFinite() || !last.IsFinite()) return 0;
        var a = Flat(first);
        var b = Flat(last);
        if (a.IsEqualApprox(b)) return 0;
        using var nearby = _index.query(Bounds(a, b));
        if (nearby.Count == 0) return 0;
        var roads = new HashSet<int>();
        foreach (var item in nearby)
        {
            var segment = _segments[item.AsInt32()];
            if (roads.Contains(segment.Road)) continue;
            var c = Flat(segment.Start);
            var d = Flat(segment.End);
            using var hit = Geometry2D.SegmentIntersectsSegment(a, b, c, d);
            Vector2 point;
            if (hit.VariantType == Variant.Type.Vector2) point = hit.AsVector2();
            else if (!CollinearOverlap(a, b, c, d, out point)) continue;
            if (point.DistanceSquaredTo(_start) < .25f || point.DistanceSquaredTo(_end) < .25f) continue;
            float clearance = Math.Abs(Height(first, last, a, b, point) - Height(segment.Start, segment.End, c, d, point));
            if (clearance < WorldRoadOverpasses.DeckClearance) roads.Add(segment.Road);
        }
        return roads.Count;
    }

    private static Vector2 Flat(Vector3 point) => new(point.X, point.Z);
    internal static bool CollinearOverlap(Vector2 a, Vector2 b, Vector2 c, Vector2 d, out Vector2 point)
    {
        point = default;
        var axis = b - a;
        float length = axis.Length();
        if (!float.IsFinite(length) || length < .001f) return false;
        var direction = axis / length;
        // A small world-space tolerance accounts for floating-point fitting
        // without treating neighboring parallel roads as overlapping.
        if (Math.Abs(direction.Cross(c - a)) > .01f || Math.Abs(direction.Cross(d - a)) > .01f) return false;
        float first = (c - a).Dot(direction), last = (d - a).Dot(direction);
        float low = Math.Max(0, Math.Min(first, last)), high = Math.Min(length, Math.Max(first, last));
        if (high - low < .02f) return false;
        point = a + direction * ((low + high) * .5f);
        return point.IsFinite();
    }
    // Horizontal or vertical segments otherwise have a zero-area rectangle,
    // which can be dropped by the spatial index's intersection checks.
    private static Rect2 Bounds(Vector2 a, Vector2 b) => new Rect2(a.Min(b), (b - a).Abs()).Grow(.001f);
    private static float Height(Vector3 a, Vector3 b, Vector2 start, Vector2 end, Vector2 position) =>
        Mathf.Lerp(a.Y, b.Y, start.DistanceTo(position) / start.DistanceTo(end));
    public void Dispose() => _index.Dispose();
}
