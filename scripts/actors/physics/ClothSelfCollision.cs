using Godot;
using System.Collections.Generic;

internal sealed class ClothSelfCollision
{
    private readonly float _separation;
    private readonly float _separationSquared;
    private readonly HashSet<(int, int)> _excluded = new();
    private readonly Dictionary<(long X, long Y, long Z), int> _heads = new();
    private readonly int[] _next;
    private readonly (long X, long Y, long Z)[] _cells;
    private readonly bool[] _valid;
    private readonly int[]? _groups;

    internal ClothSelfCollision(int count, float separation, IEnumerable<(int, int)> neighbors, int[]? groups = null)
    {
        _separation = Mathf.Clamp(separation, .002f, 10);
        _separationSquared = _separation * _separation;
        _next = new int[count];
        _cells = new (long, long, long)[count];
        _valid = new bool[count];
        _groups = groups?.Length == count ? groups : null;
        foreach (var (a, b) in neighbors)
            _excluded.Add(a < b ? (a, b) : (b, a));
    }

    internal void Project(Vector3[] points, Vector3[] previous, bool[] pinned)
    {
        _heads.Clear();
        for (int i = points.Length - 1; i >= 0; i--)
        {
            if (!TryCell(points[i], out var key)) { _valid[i] = false; _next[i] = -1; continue; }
            _valid[i] = true;
            _cells[i] = key;
            _next[i] = _heads.GetValueOrDefault(key, -1);
            _heads[key] = i;
        }

        for (int i = 0; i < points.Length; i++)
        {
            if (!_valid[i]) continue;
            var cell = _cells[i];
            for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                if (!_heads.TryGetValue((cell.X + x, cell.Y + y, cell.Z + z), out int top))
                    continue;
                for (int j = top; j >= 0; j = _next[j])
                {
                    if (j <= i || (pinned[i] && pinned[j]) || (_groups != null && _groups[i] == _groups[j]) || _excluded.Contains((i, j)))
                        continue;
                    Vector3 delta = points[j] - points[i];
                    float distanceSquared = delta.LengthSquared();
                    if (distanceSquared >= _separationSquared)
                        continue;

                    float distance = Mathf.Sqrt(distanceSquared);
                    Vector3 normal = distance > .000001f ? delta / distance : (previous[j] - previous[i]).Normalized();
                    if (!normal.IsFinite() || normal.IsZeroApprox())
                        normal = Vector3.Right;
                    Vector3 correction = normal * (_separation - distance);
                    if (!pinned[i])
                        points[i] -= correction * (pinned[j] ? 1 : .5f);
                    if (!pinned[j])
                        points[j] += correction * (pinned[i] ? 1 : .5f);
                }
            }
        }
    }

    private bool TryCell(Vector3 point, out (long X, long Y, long Z) cell)
    {
        cell = default;
        if (!point.IsFinite() || !float.IsFinite(_separation) || _separation <= 0) return false;
        double x = System.Math.Floor((double)point.X / _separation);
        double y = System.Math.Floor((double)point.Y / _separation);
        double z = System.Math.Floor((double)point.Z / _separation);
        const double margin = 4096;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) ||
            x <= long.MinValue + margin || x >= long.MaxValue - margin ||
            y <= long.MinValue + margin || y >= long.MaxValue - margin ||
            z <= long.MinValue + margin || z >= long.MaxValue - margin) return false;
        cell = ((long)x, (long)y, (long)z);
        return true;
    }
}
