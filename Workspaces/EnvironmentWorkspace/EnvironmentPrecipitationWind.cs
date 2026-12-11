using Godot;
using System;
using System.Collections.Generic;

internal sealed class EnvironmentPrecipitationWind
{
    // Fixed 27-vector field. Weather instances share these samples instead of
    // evaluating climate volumes, terrain and building wakes for each drop.
    private static readonly Vector3 Half = EnvironmentWeatherBatch.Extent * .5f;
    private readonly Vector3[] _samples = new Vector3[27];
    private readonly List<Region> _regions = new();
    private readonly List<Block> _blocks = new();
    private int? _regionHash;
    private Vector3 _center;
    internal int Revision { get; private set; }

    private readonly record struct Region(EnvironmentClimateRegion Shape, int Priority, string Id, Vector3? Wind, EnvironmentWindField Field);
    private readonly record struct Block(EnvironmentClimateRegion Shape, Vector3 Half, float Strength, float Length);

    internal bool Prepare(KiwiEnvironmentRuntime owner, EnvironmentClimate climate, Vector3 center,
        Vector3 globalWind, Transform3D worldToLocal, double time = 0)
    {
        int hash = GD.Hash(climate.regions);
        if (_regionHash != hash)
        {
            _regionHash = hash;
            _regions.Clear();
            _blocks.Clear();
            foreach (var region in climate.regions)
            {
                if (!region.GetValueOrDefault("enabled", true).AsBool()) continue;
                var shape = EnvironmentClimateRegion.Read(region);
                Vector3? velocity = null;
                if (region.TryGetValue("overrides", out var options))
                {
                    using var local = options.AsGodotDictionary();
                    if (local.TryGetValue("wind_velocity", out var value) && value.AsVector3().IsFinite())
                        velocity = value.AsVector3();
                }
                var field = EnvironmentWindField.Read(region);
                if (velocity != null || field.Mode > 0)
                    _regions.Add(new Region(shape, region.GetValueOrDefault("priority", 0).AsInt32(),
                        region.GetValueOrDefault("id", "").AsString(), velocity, field));
                float strength = region.GetValueOrDefault("wind_block", 0f).AsSingle();
                if (shape.Shape == "Box" && strength > 0)
                    _blocks.Add(new Block(shape, shape.Size.Abs() * .5f, strength,
                        region.GetValueOrDefault("wind_wake_length", 30f).AsSingle()));
            }
            _regions.Sort((left, right) => left.Priority != right.Priority ? left.Priority.CompareTo(right.Priority)
                : string.CompareOrdinal(left.Id, right.Id));
        }
        if (_regions.Count == 0 && _blocks.Count == 0 && !(climate.wind_turbulence > 0 || climate.terrain_wind_influence > 0 ||
            climate.building_wind_influence > 0 || climate.forest_wind_influence > 0)) return false;
        var basis = owner.GlobalBasis.Orthonormalized();
        bool changed = center != _center;
        _center = center;
        for (int z = 0; z < 3; z++)
        for (int y = 0; y < 3; y++)
        for (int x = 0; x < 3; x++)
        {
            var world = center + new Vector3((x - 1) * Half.X, (y - 1) * Half.Y, (z - 1) * Half.Z);
            var local = worldToLocal * world;
            var wind = globalWind + EnvironmentWindField.Turbulence(local, time, (float)climate.wind_turbulence,
                (float)climate.gust_period, (float)climate.wind_turbulence_scale, climate.weather_seed).Velocity;
            foreach (var region in _regions)
            {
                float weight = region.Shape.Weight(local,time);
                if (weight <= 0) continue;
                if (region.Wind is { } velocity) wind = wind.Lerp(velocity, weight);
                if (region.Field.Mode > 0) wind += region.Field.At(local, time).Velocity * weight;
            }
            var wake = new EnvironmentWindWake(wind);
            foreach (var block in _blocks)
                wake.Consider(local - block.Shape.CenterAt(time), block.Half, block.Strength, block.Length);
            wind = wake.Shape(wind);
            wind = basis * owner.TerrainWind.Sample(owner, world, wind, wind);
            int index = x + y * 3 + z * 9;
            if (!wind.IsFinite()) wind = Vector3.Zero;
            if (_samples[index] != wind) changed = true;
            _samples[index] = wind;
        }
        if (changed) Revision++;
        return true;
    }

    internal Vector3 Sample(Vector3 world)
    {
        var grid = ((world - _center) / Half + Vector3.One).Clamp(Vector3.Zero, Vector3.One * 2);
        int x = Math.Min((int)grid.X, 1), y = Math.Min((int)grid.Y, 1), z = Math.Min((int)grid.Z, 1);
        float tx = grid.X - x, ty = grid.Y - y, tz = grid.Z - z;
        int i = x + y * 3 + z * 9;
        var front = _samples[i].Lerp(_samples[i + 1], tx).Lerp(
            _samples[i + 3].Lerp(_samples[i + 4], tx), ty);
        var back = _samples[i + 9].Lerp(_samples[i + 10], tx).Lerp(
            _samples[i + 12].Lerp(_samples[i + 13], tx), ty);
        return front.Lerp(back, tz);
    }
}
