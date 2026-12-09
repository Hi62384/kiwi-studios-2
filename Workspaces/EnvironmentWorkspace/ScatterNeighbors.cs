using Godot;
using System;
using System.Collections.Generic;

internal sealed class ScatterNeighbors
{
    private sealed class Bucket
    {
        internal readonly List<Vector3> Points = new();
        internal float MaxDepth = float.NegativeInfinity;
    }

    private readonly Dictionary<(long X, long Y), Bucket> _cells = new();
    private readonly float _radius;
    private readonly Vector3 _u;
    private readonly Vector3 _v;
    private readonly Vector3 _towardSun;
    private readonly bool _castShadows;

    internal ScatterNeighbors(IEnumerable<Vector3> positions, float radius, Vector3 towardSun = default)
    {
        _radius = radius;
        _towardSun = towardSun.Normalized();
        _castShadows = !_towardSun.IsZeroApprox();
        _u = !_castShadows ? Vector3.Right :
            _towardSun.Cross(Math.Abs(_towardSun.Z) < .9f ? Vector3.Back : Vector3.Up).Normalized();
        _v = !_castShadows ? Vector3.Back : _towardSun.Cross(_u);
        foreach (var point in positions)
        {
            if (!point.IsFinite()) continue;
            var planar = Project(point);
            if (!TryCell(planar, out var cell)) continue;
            if (!_cells.TryGetValue(cell, out var bucket)) _cells[cell] = bucket = new();
            float depth = _towardSun.Dot(point);
            bucket.Points.Add(new Vector3(planar.X, planar.Y, depth));
            bucket.MaxDepth = Math.Max(bucket.MaxDepth, depth);
        }
    }

    private Vector2 Project(Vector3 point) => new(_u.Dot(point), _v.Dot(point));
    private bool TryCell(Vector2 point, out (long X, long Y) cell)
    {
        cell = default;
        if (!point.IsFinite() || !float.IsFinite(_radius) || _radius <= 0) return false;
        double x = Math.Floor((double)point.X / _radius), y = Math.Floor((double)point.Y / _radius);
        // Leave room for neighboring cells without wrapping at the bounds.
        if (!double.IsFinite(x) || !double.IsFinite(y) || x <= long.MinValue + 2048.0 || x >= long.MaxValue - 2048.0 ||
            y <= long.MinValue + 2048.0 || y >= long.MaxValue - 2048.0) return false;
        cell = ((long)x, (long)y);
        return true;
    }

    internal bool HasNearby(Vector3 point)
    {
        if (!point.IsFinite()) return false;
        var planar = Project(point);
        float depth = _towardSun.Dot(point);
        if (!TryCell(planar, out var cell)) return false;
        float limit = _radius * _radius;
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            if (!_cells.TryGetValue((cell.X + x, cell.Y + y), out var bucket)) continue;
            if (_castShadows && bucket.MaxDepth <= depth) continue;
            foreach (var other in bucket.Points)
            {
                if (_castShadows && other.Z <= depth) continue;
                if (planar.DistanceSquaredTo(new Vector2(other.X, other.Y)) < limit) return true;
            }
        }
        return false;
    }

    internal float RootPressure(Vector3 point)
    {
        if (!point.IsFinite()) return 0;
        var planar = Project(point);
        if (!TryCell(planar, out var cell)) return 0;
        float limit = _radius * _radius;
        float pressure = 0;
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            var key = (cell.X + x, cell.Y + y);
            if (!_cells.TryGetValue(key, out var bucket)) continue;
            foreach (var root in bucket.Points)
            {
                float distance = planar.DistanceSquaredTo(new Vector2(root.X, root.Y));
                if (distance >= limit) continue;
                float weight = 1 - distance / limit;
                pressure += weight * weight;
                if (pressure >= 1) return 1;
            }
        }
        return pressure;
    }
}
