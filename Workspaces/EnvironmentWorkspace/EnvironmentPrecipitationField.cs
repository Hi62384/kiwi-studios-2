using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using Regions = Godot.Collections.Array;

internal enum EnvironmentPrecipitationKind { Rain, Snow, Hail }

internal sealed class EnvironmentPrecipitationField
{
    private readonly record struct Region(EnvironmentClimateRegion Shape, int Priority, string Id, Vector3? Amount, float? Temperature);
    private readonly List<Region> _regions = new();
    private readonly List<Region> _near = new();
    private int? _regionsHash;
    private (Vector4 Base, Vector3 Thermal, Aabb Bounds)? _sample;
    private Vector3 _maximum;
    internal int Revision { get; private set; }
    internal bool Spatial => _sample is { } sample && (sample.Thermal.Z > 0 || _near.Count > 0);

    internal void Prepare(Regions regions, Aabb bounds, Vector4 global, EnvironmentClimate climate)
    {
        int regionHash = GD.Hash(regions);
        bool changed = regionHash != _regionsHash;
        if (changed)
        {
            _regionsHash = regionHash;
            _regions.Clear();
            foreach (var value in regions)
            {
                using var region = value.AsGodotDictionary();
                if (!region.GetValueOrDefault("enabled", true).AsBool() || !region.TryGetValue("overrides", out var options)) continue;
                using var local = options.AsGodotDictionary();
                Vector3? amount = null;
                if (local.TryGetValue("weather", out var kind))
                {
                    float strength = Math.Clamp(local.GetValueOrDefault("weather_intensity", 1f).AsSingle(), 0, 1);
                    amount = kind.AsString() switch
                    {
                        "Rain" or "Storm" => new Vector3(strength, 0, 0),
                        "Snow" => new Vector3(0, strength, 0),
                        "Hail" => new Vector3(0, 0, strength),
                        "Clear" or "Cloudy" or "Fog" or "Dust" => Vector3.Zero,
                        _ => null
                    };
                }
                float? temperature = local.TryGetValue("temperature", out var configured) ? configured.AsSingle() : null;
                if (amount != null || temperature != null)
                    _regions.Add(new Region(EnvironmentClimateRegion.Read(region), region.GetValueOrDefault("priority", 0).AsInt32(),
                        region.GetValueOrDefault("id", "").AsString(), amount, temperature));
            }
            _regions.Sort((left, right) => left.Priority != right.Priority
                ? left.Priority.CompareTo(right.Priority) : string.CompareOrdinal(left.Id, right.Id));
        }

        var thermal = new Vector3((float)climate.altitude_temperature_lapse, (float)climate.snow_line_temperature,
            climate.temperature_precipitation ? Math.Max(.05f, (float)climate.sleet_range / 2) : 0);
        var input = (global, thermal, bounds);
        if (!changed && _sample == input) return;
        _sample = input;
        Revision++;
        if (changed || _near.Count == 0 || bounds != _lastBounds)
        {
            _lastBounds = bounds;
            _near.Clear();
            foreach (var region in _regions)
                if (region.Shape.Intersects(bounds)) _near.Add(region);
        }
        _maximum = new Vector3(global.X, global.Y, global.Z);
        float total = _maximum.X + _maximum.Y;
        foreach (var region in _near)
        {
            if (region.Amount is not { } amount) continue;
            _maximum = _maximum.Max(amount);
            total = Math.Max(total, amount.X + amount.Y);
        }
        if (thermal.Z > 0) _maximum = new Vector3(total, total, _maximum.Z);
    }

    private Aabb _lastBounds;
    internal float Maximum(EnvironmentPrecipitationKind kind) => _maximum[(int)kind];

    internal float Amount(Vector3 point, EnvironmentPrecipitationKind kind)
    {
        if (_sample is not { } sample) return 0;
        var amount = new Vector3(sample.Base.X, sample.Base.Y, sample.Base.Z);
        float temperature = sample.Base.W - sample.Thermal.X * point.Y;
        foreach (var region in _near)
        {
            float strength = region.Shape.Weight(point);
            if (strength <= 0) continue;
            if (region.Amount is { } overrideAmount) amount = amount.Lerp(overrideAmount, strength);
            if (region.Temperature is { } overrideTemperature) temperature = Mathf.Lerp(temperature, overrideTemperature, strength);
        }
        if (sample.Thermal.Z <= 0 || kind == EnvironmentPrecipitationKind.Hail) return amount[(int)kind];
        float liquid = Mathf.SmoothStep(sample.Thermal.Y - sample.Thermal.Z, sample.Thermal.Y + sample.Thermal.Z, temperature);
        return (amount.X + amount.Y) * (kind == EnvironmentPrecipitationKind.Rain ? liquid : 1 - liquid);
    }
}
