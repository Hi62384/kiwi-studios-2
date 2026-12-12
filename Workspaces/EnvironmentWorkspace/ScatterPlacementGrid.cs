using Godot;
using System;
using System.Collections.Generic;

// Sparse, bounded neighborhood index. No dense world-sized allocation.
// Multiple entries per cell are retained even for manually authored positions.
internal sealed class ScatterPlacementGrid
{
    private readonly double _spacing;
    private readonly bool _threeDimensional;
    private readonly Dictionary<(long X,long Y,long Z), List<Vector3>> _cells = new();

    internal ScatterPlacementGrid(double spacing, bool threeDimensional)
    {
        _spacing = spacing;
        _threeDimensional = threeDimensional;
    }

    private bool TryCell(Vector3 point, out (long X,long Y,long Z) cell)
    {
        cell = default;
        if (!point.IsFinite() || !double.IsFinite(_spacing) || _spacing <= 0) return false;
        double x = Math.Floor(point.X / _spacing);
        double y = _threeDimensional ? Math.Floor(point.Y / _spacing) : 0;
        double z = Math.Floor(point.Z / _spacing);
        bool Valid(double value) => double.IsFinite(value) && value > long.MinValue + 4096.0 && value < long.MaxValue - 4096.0;
        if (!Valid(x) || !Valid(y) || !Valid(z)) return false;
        cell = ((long)x, (long)y, (long)z);
        return true;
    }

    internal bool CanPlace(Vector3 point)
    {
        if (!TryCell(point, out var cell)) return false;
        int vertical = _threeDimensional ? 1 : 0;
        double limit = _spacing * _spacing;
        for (int y = -vertical; y <= vertical; y++)
        for (int z = -1; z <= 1; z++)
        for (int x = -1; x <= 1; x++)
        {
            if (!_cells.TryGetValue((cell.X+x,cell.Y+y,cell.Z+z), out var points)) continue;
            foreach (var other in points)
            {
                double dx = (double)point.X - other.X, dz = (double)point.Z - other.Z;
                double dy = _threeDimensional ? (double)point.Y - other.Y : 0;
                if (dx*dx + dy*dy + dz*dz < limit) return false;
            }
        }
        return true;
    }

    internal void Add(Vector3 point)
    {
        if (!TryCell(point, out var cell)) return;
        if (!_cells.TryGetValue(cell, out var points)) _cells[cell] = points = new();
        points.Add(point);
    }
}
