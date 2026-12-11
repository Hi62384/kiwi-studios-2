using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed class EnvironmentGroundWetness
{
    private sealed record Slot(MeshInstance3D Mesh, int Surface, Material? OriginalOverride, BaseMaterial3D Source, BaseMaterial3D Wet)
    {
        internal Vector2I Amount = new(-1, -1);
        internal long Response = -1;
    }

    private readonly Dictionary<(ulong, int), Slot> _slots = new();
    private readonly HashSet<(ulong, int)> _active = new();
    private readonly EnvironmentRoofSnow _roofs = new();
    private readonly EnvironmentShaderWetness _materialWetness = new();
    private readonly Dictionary<ulong, (MeshInstance3D Mesh, Vector3 Response)> _wetShaderMeshes = new();
    private readonly HashSet<ulong> _wetShaderMeshesActive = new();
    private (long Clock, long Climate, int Overrides)? _lastSample;
    private readonly Dictionary<Vector3, Vector2> _weatherByPosition = new();
    private double[] _sampleBoundaries = Array.Empty<double>();

    internal void Update(KiwiEnvironmentRuntime runtime, Settings state, Transform3D worldToLocal,
        IReadOnlyList<EnvironmentPrecipitationShelters.Shelter> shelters, EnvironmentPrecipitationSurfaces? surfaces,
        PhysicsDirectSpaceState3D? space, PhysicsRayQueryParameters3D? query)
    {
        if (runtime.document?.climate is not { } climate ||
            (!climate.ground_wetness_enabled && !climate.ground_snow_enabled) || !state.ContainsKey("precipitation_time"))
        {
            Reset();
            return;
        }
        double time = state["precipitation_time"].AsDouble();
        using var overrides = state.TryGetValue("climate_overrides", out var config) ? config.AsGodotDictionary() : new Settings();
        long clock = double.IsFinite(time) ? (long)Math.Floor(Math.Clamp(time, 0, 1e7) * 24) : 0;
        var sample = (clock, climate.signature(), GD.Hash(overrides));
        if (sample != _lastSample)
        {
            _lastSample = sample;
            _weatherByPosition.Clear();
            _sampleBoundaries = Boundaries(climate, clock / 24.0);
        }
        bool regional = climate.temperature_precipitation || climate.ground_snow_enabled && climate.altitude_temperature_lapse > 0 ||
            climate.regions.Any(HasLocalPrecipitation);

        _active.Clear();
        _wetShaderMeshesActive.Clear();
        _roofs.Begin();
        _materialWetness.Begin();
        bool roofSnow = climate.ground_snow_enabled && climate.roof_snow_enabled;
        bool roofRain = climate.ground_wetness_enabled && climate.roof_wetness_enabled;
        foreach (var component in SurfaceComponents(runtime, roofSnow || roofRain))
        {
            if (!component.IsVisibleInTree()) continue;
            bool road = component.GetMeta("kiwi_road_wetness", false).AsBool();
            bool roof = (roofSnow || roofRain) &&
                component.GetMeta(EnvironmentRoofSnow.RoofTag, false).AsBool();
            if (!roof && !road && component.GetMeta("environment_kind", "").AsString() != "terrain") continue;
            foreach (var child in component.GetChildren())
            {
                if (child is not MeshInstance3D { Mesh: { } mesh, Visible: true } chunk ||
                    !roof && !road && !chunk.HasMeta("terrain_key")) continue;
                var center = chunk.GlobalTransform * chunk.GetAabb().GetCenter();
                var localCenter = worldToLocal * center;
                float exposure = 1;
                foreach (var shelter in shelters) exposure = Math.Min(exposure, 1 - shelter.Weight(localCenter));
                var probe = roof ? EnvironmentRoofSnow.ExposureProbe(chunk, center) : center + Vector3.Up;
                if (space != null && query != null && surfaces!.IsCovered(probe, space, query)) exposure = 0;
                var cell = regional ? localCenter.Snapped(Vector3.One * 8) : Vector3.Zero;
                if (!_weatherByPosition.TryGetValue(cell, out var weather))
                {
                    weather = Integrate(climate, cell, _sampleBoundaries, overrides);
                    _weatherByPosition.Add(cell, weather);
                }
                var amount = new Vector2I(Mathf.RoundToInt(exposure * weather.X * 100), Mathf.RoundToInt(exposure * weather.Y * 100));
                if (roof)
                {
                    if (roofSnow) _roofs.Apply(chunk, mesh, amount.Y, climate);
                    amount = new Vector2I(roofRain ? amount.X : 0, 0);
                }
                for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                {
                    if (amount.X > 0 && chunk.GetActiveMaterial(surface) is ShaderMaterial material &&
                        material.Shader?.GetMeta("kiwi_weather_wetting", false).AsBool() == true)
                    {
                        if(material.Shader.GetMeta("kiwi_weather_material_uniform",false).AsBool())
                            _materialWetness.Apply(chunk,surface,new Vector3(amount.X/100f,(float)Math.Clamp(climate.ground_wet_darkening,0,1),(float)Math.Clamp(climate.ground_wet_roughness,0,1)));
                        else ApplyShaderWetness(chunk, amount.X, climate);
                    }
                    if (amount == Vector2I.Zero || !Apply(chunk, surface, amount, climate)) continue;
                    _active.Add((chunk.GetInstanceId(), surface));
                }
            }
        }
        _roofs.Trim();
        _materialWetness.Trim();
        TrimShaderWetness();
        foreach (var key in _slots.Keys.Where(key => !_active.Contains(key)).ToArray())
        {
            Release(_slots[key]);
            _slots.Remove(key);
        }
    }

    private static IEnumerable<Node3D> SurfaceComponents(KiwiEnvironmentRuntime runtime, bool includeStreamedRoofs)
    {
        foreach (var entry in runtime.nodes)
            if (entry.Value.AsGodotObject() is Node3D component) yield return component;
        if (!includeStreamedRoofs) yield break;
        foreach (var building in runtime.building_stream.entries)
        {
            using var entry = building.Value.AsGodotDictionary();
            if (!entry.TryGetValue("detail", out var detail) || detail.VariantType != Variant.Type.Object ||
                detail.AsGodotObject() is not KiwiEnvironmentRuntime streamed || !GodotObject.IsInstanceValid(streamed) ||
                !streamed.IsVisibleInTree()) continue;
            foreach (var node in streamed.nodes)
                if (node.Value.AsGodotObject() is Node3D part &&
                    part.GetMeta(EnvironmentRoofSnow.RoofTag, false).AsBool()) yield return part;
        }
    }

    private void ApplyShaderWetness(MeshInstance3D mesh, int amount, EnvironmentClimate climate)
    {
        ulong id = mesh.GetInstanceId();
        if (!_wetShaderMeshesActive.Add(id)) return;
        var response = new Vector3(amount / 100f, (float)Math.Clamp(climate.ground_wet_darkening, 0, 1),
            (float)Math.Clamp(climate.ground_wet_roughness, 0, 1));
        if (_wetShaderMeshes.TryGetValue(id, out var previous) && previous.Response == response) return;
        mesh.SetInstanceShaderParameter("kiwi_wet_surface", response);
        _wetShaderMeshes[id] = (mesh, response);
    }

    private void TrimShaderWetness()
    {
        foreach (ulong id in _wetShaderMeshes.Keys.Where(id => !_wetShaderMeshesActive.Contains(id)).ToArray())
        {
            var mesh = _wetShaderMeshes[id].Mesh;
            if (GodotObject.IsInstanceValid(mesh)) mesh.SetInstanceShaderParameter("kiwi_wet_surface", default);
            _wetShaderMeshes.Remove(id);
        }
    }

    private static bool HasLocalPrecipitation(Settings region)
    {
        if (!region.GetValueOrDefault("enabled", true).AsBool() || !region.TryGetValue("overrides", out var settings)) return false;
        using var weather = settings.AsGodotDictionary();
        return weather.ContainsKey("weather") || weather.ContainsKey("temperature");
    }

    private bool Apply(MeshInstance3D mesh, int surface, Vector2I amount, EnvironmentClimate climate)
    {
        var key = (mesh.GetInstanceId(), surface);
        var current = mesh.GetSurfaceOverrideMaterial(surface);
        if (_slots.TryGetValue(key, out var slot) && current != slot.Wet)
        {
            Release(slot);
            _slots.Remove(key);
            slot = null;
        }
        if (slot == null)
        {
            if (mesh.GetActiveMaterial(surface) is not BaseMaterial3D source) return false;
            var wet = (BaseMaterial3D)source.Duplicate();
            slot = new Slot(mesh, surface, current, source, wet);
            _slots.Add(key, slot);
            mesh.SetSurfaceOverrideMaterial(surface, wet);
        }
        long response = _lastSample?.Climate ?? 0;
        if (slot.Amount == amount && slot.Response == response) return true;
        float water = amount.X / 100f, snow = amount.Y / 100f;
        Color tint = slot.Source.AlbedoColor;
        float brightness = 1 - (float)Math.Clamp(climate.ground_wet_darkening, 0, 1) * water;
        var powder = climate.ground_snow_color;
        slot.Wet.AlbedoColor = new Color(tint.R * brightness, tint.G * brightness, tint.B * brightness, tint.A)
            .Lerp(new Color(powder.R, powder.G, powder.B, tint.A), snow);
        float wetRoughness = Mathf.Lerp(slot.Source.Roughness, (float)Math.Clamp(climate.ground_wet_roughness, 0, 1), water);
        slot.Wet.Roughness = Mathf.Lerp(wetRoughness, (float)Math.Clamp(climate.ground_snow_roughness, 0, 1), snow);
        slot.Wet.MetallicSpecular = Mathf.Lerp(Mathf.Lerp(slot.Source.MetallicSpecular, .85f, water), .25f, snow);
        slot.Amount = amount;
        slot.Response = response;
        return true;
    }

    internal static double[] Boundaries(EnvironmentClimate climate, double time)
    {
        if (time <= 0 || climate.schedule.Count == 0 && !climate.procedural_weather) return new[] { 0.0, time };
        if (!climate.procedural_weather && climate.schedule.Count <= 32)
        {
            var boundaries = new SortedSet<double> { 0, time };
            foreach (var entry in climate.schedule)
            {
                double start = entry.GetValueOrDefault("time", 0.0).AsDouble();
                double length = entry.GetValueOrDefault("duration", 1.0).AsDouble();
                foreach (double point in new[] { start, start + length * .5, start + length })
                    if (point > 0 && point < time) boundaries.Add(point);
            }
            return boundaries.ToArray();
        }
        int steps = Math.Clamp((int)Math.Ceiling(time * 4), 1, 96);
        return Enumerable.Range(0, steps + 1).Select(step => time * step / steps).ToArray();
    }

    private static Vector2 Integrate(EnvironmentClimate climate, Vector3 position, double[] boundaries, Settings overrides)
    {
        double wetness = climate.ground_wetness_enabled ? Math.Clamp(climate.ground_initial_wetness, 0, 1) : 0;
        double snow = climate.ground_snow_enabled ? Math.Clamp(climate.ground_initial_snow, 0, 1) : 0;
        double wetRate = Math.Clamp(climate.ground_wetting_rate, 0, 5);
        double dryRate = Math.Clamp(climate.ground_drying_rate, 0, 5);
        for (int i = 1; i < boundaries.Length; i++)
        {
            double interval = boundaries[i] - boundaries[i - 1];
            if (interval <= 0) continue;
            using var state = climate.evaluate(position, boundaries[i - 1] + interval * .5, double.NaN, overrides);
            double melt = 0;
            if (climate.ground_snow_enabled)
            {
                double gain = Math.Clamp(state["snow"].AsDouble(), 0, 1) * Math.Clamp(climate.ground_snowfall_rate, 0, 5);
                double warm = Math.Clamp(state["temperature"].AsDouble(), 0, 20);
                double loss = warm * Math.Clamp(climate.ground_melt_rate, 0, 5);
                double previous = snow;
                snow = Advance(snow, gain, loss, interval);
                melt = (previous + snow) * .5 * loss;
            }
            if (climate.ground_wetness_enabled)
            {
                double rain = Math.Clamp(state["rain"].AsDouble(), 0, 1);
                wetness = Advance(wetness, rain * wetRate + melt, (1 - rain) * dryRate, interval);
            }
        }
        return new Vector2((float)wetness, (float)snow);
    }

    internal static double Advance(double previous, double gain, double loss, double interval)
    {
        double rate = gain + loss;
        if (rate <= 0) return previous;
        double equilibrium = gain / rate;
        return equilibrium + (previous - equilibrium) * Math.Exp(-rate * interval);
    }

    internal void Reset()
    {
        foreach (var slot in _slots.Values) Release(slot);
        _slots.Clear();
        _active.Clear();
        _wetShaderMeshesActive.Clear();
        TrimShaderWetness();
        _materialWetness.Reset();
        _roofs.Reset();
        _weatherByPosition.Clear();
        _sampleBoundaries = Array.Empty<double>();
        _lastSample = null;
    }

    private static void Release(Slot slot)
    {
        if (GodotObject.IsInstanceValid(slot.Mesh) && slot.Surface < slot.Mesh.Mesh?.GetSurfaceCount() &&
            slot.Mesh.GetSurfaceOverrideMaterial(slot.Surface) == slot.Wet)
            slot.Mesh.SetSurfaceOverrideMaterial(slot.Surface, slot.OriginalOverride);
        slot.Wet.Dispose();
    }
}
