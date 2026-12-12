using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using Regions = Godot.Collections.Array;

internal enum EnvironmentPrecipitationKind { Rain, Snow, Hail }

internal sealed class EnvironmentPrecipitationField
{
    internal readonly record struct Region(EnvironmentClimateRegion Shape, int Priority, string Id,
        Vector3? Amount, float? Temperature, float? Humidity, Vector3? Wind, EnvironmentWindField Field,
        float? CloudOverride, Vector3? WeatherAtmosphere, float? IntensityMultiplier);
    internal readonly record struct SurfaceSample(Vector3 Amount, float Temperature, float Humidity, Vector3 Wind, Vector3 Atmosphere);
    private readonly List<Region> _regions = new();
    private readonly List<Region> _near = new();
    private int? _regionsHash;
    private (Vector4 Base, Vector3 Thermal, Aabb Bounds, double Time)? _sample;
    private bool _moving;
    private Vector3 _maximum;
    internal int Revision { get; private set; }
    internal bool Spatial => _sample is { } sample && (sample.Thermal.Z > 0 || _near.Count > 0);

    internal static void ReadRegions(Regions regions, List<Region> output, bool surface = false, EnvironmentClimate? solarClimate = null)
    {
        output.Clear();
        foreach (var value in regions)
        {
            using var region = value.AsGodotDictionary();
            if (!region.GetValueOrDefault("enabled", true).AsBool()) continue;
            using var local = region.TryGetValue("overrides", out var options) ? options.AsGodotDictionary() : new Settings();
            Vector3? amount = null;
            float? cloudOverride = solarClimate != null && local.TryGetValue("cloud_coverage", out var clouds) ? clouds.AsSingle() : null;
            Vector3? weatherAtmosphere = null;
            if (local.TryGetValue("weather", out var kind))
            {
                float strength = Math.Clamp(local.GetValueOrDefault("weather_intensity", 1f).AsSingle(), 0, 1);
                if (solarClimate != null)
                {
                    int weatherIndex = Array.IndexOf(EnvironmentClimate.weather_options(), kind.AsString());
                    if (weatherIndex >= 0)
                    {
                        using var target = solarClimate._scaled_weather(weatherIndex, strength);
                        weatherAtmosphere = new Vector3(target["cloud_coverage"].AsSingle(), target["fog"].AsSingle(), target["dust"].AsSingle());
                    }
                }
                amount = kind.AsString() switch
                {
                    "Rain" or "Storm" => new Vector3(strength, 0, 0),
                    "Snow" => new Vector3(0, strength, 0),
                    "Hail" => new Vector3(0, 0, strength),
                    "Clear" or "Cloudy" or "Fog" or "Dust" => Vector3.Zero,
                    _ => null
                };
            }
            float? multiplier = amount == null && local.TryGetValue("weather_intensity", out var inherited)
                ? Math.Clamp(inherited.AsSingle(), 0, 1) : null;
            float? temperature = local.TryGetValue("temperature", out var configured) ? configured.AsSingle() : null;
            float? humidity = surface && local.TryGetValue("humidity", out var wet) ? wet.AsSingle() : null;
            Vector3? wind = surface && local.TryGetValue("wind_velocity", out var velocity) ? velocity.AsVector3() : null;
            var field = surface ? EnvironmentWindField.Read(region) : default;
            if (amount != null || multiplier != null || temperature != null || humidity != null || wind != null || field.Mode > 0 || cloudOverride != null || weatherAtmosphere != null)
                output.Add(new Region(EnvironmentClimateRegion.Read(region), region.GetValueOrDefault("priority", 0).AsInt32(),
                    region.GetValueOrDefault("id", "").AsString(), amount, temperature, humidity, wind, field, cloudOverride, weatherAtmosphere, multiplier));
        }
        output.Sort((left, right) => left.Priority != right.Priority
            ? left.Priority.CompareTo(right.Priority) : string.CompareOrdinal(left.Id, right.Id));
    }

    internal static Vector3 Thermal(EnvironmentClimate climate) => new((float)climate.altitude_temperature_lapse,
        (float)climate.snow_line_temperature, climate.temperature_precipitation ? Math.Max(.05f, (float)climate.sleet_range / 2) : 0);

    internal void Prepare(Regions regions, Aabb bounds, Vector4 global, EnvironmentClimate climate,double time=0)
    {
        int regionHash = GD.Hash(regions);
        bool changed = regionHash != _regionsHash;
        if (changed)
        {
            _regionsHash = regionHash;
            ReadRegions(regions, _regions);
            _moving=_regions.Exists(region=>region.Shape.Moving);
        }
        var thermal = Thermal(climate);
        double sampleTime=_moving?time:0;
        var input = (global, thermal, bounds,sampleTime);
        if (!changed && _sample == input) return;
        _sample = input;
        Revision++;
        if (changed || bounds != _lastBounds || _moving)
        {
            _lastBounds = bounds;
            _near.Clear();
            foreach (var region in _regions)
                if (region.Shape.Intersects(bounds,sampleTime)) _near.Add(region);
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

    internal static SurfaceSample Sample(Vector4 global, Vector3 thermal, IReadOnlyList<Region> regions, Vector3 point,
        float humidity = 0, Vector3 wind = default, double time = 0, Vector3 atmosphere = default)
    {
        var amount = new Vector3(global.X, global.Y, global.Z);
        float temperature = global.W - thermal.X * point.Y;
        for (int i = 0; i < regions.Count; i++)
        {
            var region = regions[i];
            float strength = region.Shape.Weight(point,time);
            if (strength <= 0) continue;
            if (region.Amount is { } overrideAmount) amount = amount.Lerp(overrideAmount, strength);
            if (region.IntensityMultiplier is { } multiplier)
            {
                float factor = Mathf.Lerp(1, multiplier, strength);
                amount *= factor;
                atmosphere.Y *= factor; atmosphere.Z *= factor;
            }
            if (region.Temperature is { } overrideTemperature) temperature = Mathf.Lerp(temperature, overrideTemperature, strength);
            if (region.Humidity is { } overrideHumidity) humidity = Mathf.Lerp(humidity, overrideHumidity, strength);
            if (region.Wind is { } overrideWind) wind = wind.Lerp(overrideWind, strength);
            if (region.Field.Mode > 0) wind += region.Field.At(point, time).Velocity * strength;
            if (region.WeatherAtmosphere is { } weatherAtmosphere) atmosphere = atmosphere.Lerp(weatherAtmosphere, strength);
            if (region.CloudOverride is { } cloud) atmosphere.X = Mathf.Lerp(atmosphere.X, cloud, strength);
        }
        if (thermal.Z > 0)
        {
            float total = amount.X + amount.Y;
            float liquid = Mathf.SmoothStep(thermal.Y - thermal.Z, thermal.Y + thermal.Z, temperature);
            amount.X = total * liquid;
            amount.Y = total * (1 - liquid);
        }
        return new SurfaceSample(amount, temperature, humidity, wind, atmosphere);
    }

    internal float Amount(Vector3 point, EnvironmentPrecipitationKind kind)
        => _sample is { } sample ? Sample(sample.Base, sample.Thermal, _near, point,time:sample.Time).Amount[(int)kind] : 0;
}
