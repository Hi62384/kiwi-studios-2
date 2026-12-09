using Godot;
using System;
using System.Collections.Generic;

internal sealed class EnvironmentBuildingWind
{
    private const float CellSize = 96f;
    private readonly record struct Building(Vector3 Center, Vector3 Half, float WakeLength);
    private readonly Dictionary<Vector2I, List<Building>> _cells = new();
    private readonly List<Building> _largeBuildings = new();

    internal void Clear()
    {
        _cells.Clear();
        _largeBuildings.Clear();
    }

    internal void Add(Transform3D pose, BuildingSource source)
    {
        var bounds = new Aabb();
        bool hasBounds = false;
        foreach (var floor in source.floors)
        {
            var footprint = floor.TryGetValue("footprint", out var outline) ? outline.AsVector2Array() : source.footprint;
            if (footprint.Length < 3) continue;
            float elevation = floor.GetValueOrDefault("elevation", 0f).AsSingle();
            float height = floor.GetValueOrDefault("height", 3f).AsSingle();
            if (!float.IsFinite(elevation) || !float.IsFinite(height) || height <= 0) continue;
            foreach (var corner in footprint)
            {
                if (!corner.IsFinite()) continue;
                var bottom = new Vector3(corner.X, elevation, corner.Y);
                var top = bottom + Vector3.Up * height;
                bounds = hasBounds ? bounds.Expand(bottom).Expand(top) : new Aabb(bottom, top - bottom);
                hasBounds = true;
            }
        }
        if (!hasBounds) return;

        bounds = pose * bounds;
        if (!bounds.Position.IsFinite() || !bounds.Size.IsFinite() ||
            bounds.Size[(int)bounds.Size.MinAxisIndex()] <= .01f) return;

        float length = Math.Clamp(3 * bounds.Size.Y, 3, 96);
        var building = new Building(bounds.GetCenter(), bounds.Size * .5f, length);
        // The wake can extend in any direction and grows laterally as it travels.
        float margin = (bounds.Size.X + bounds.Size.Z) * .5f + length * 1.2f + 1;
        var minimum = Cell(building.Center - Vector3.One * margin);
        var maximum = Cell(building.Center + Vector3.One * margin);
        if ((long)maximum.X - minimum.X >= 8 || (long)maximum.Y - minimum.Y >= 8)
        {
            _largeBuildings.Add(building);
            return;
        }

        for (long z = minimum.Y; z <= maximum.Y; z++)
        for (long x = minimum.X; x <= maximum.X; x++)
        {
            var key = new Vector2I((int)x, (int)z);
            if (!_cells.TryGetValue(key, out var entries)) _cells[key] = entries = new List<Building>();
            entries.Add(building);
        }
    }

    internal Vector3 Sample(Vector3 position, Vector3 wind, Vector3 direction, float strength)
    {
        var wake = new EnvironmentWindWake(direction);
        if (_cells.TryGetValue(Cell(position), out var nearby))
            foreach (var building in nearby)
                wake.Consider(position - building.Center, building.Half, strength, building.WakeLength);
        foreach (var building in _largeBuildings)
            wake.Consider(position - building.Center, building.Half, strength, building.WakeLength);
        return wake.Shape(wind);
    }

    private static Vector2I Cell(Vector3 position) =>
        new(Mathf.FloorToInt(position.X / CellSize), Mathf.FloorToInt(position.Z / CellSize));
}
