using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Settings = Godot.Collections.Dictionary;

internal sealed class EnvironmentGroundWetness
{
    private sealed record Slot(MeshInstance3D Mesh, int Surface, Material? OriginalOverride, BaseMaterial3D Source, BaseMaterial3D Wet)
    {
        internal Vector2I Amount = new(-1, -1);
        internal long Response = -1;
        internal Vector4 Season;
    }

    private readonly Dictionary<(ulong, int), Slot> _slots = new();
    private readonly HashSet<(ulong, int)> _active = new();
    private readonly EnvironmentRoofSnow _roofs = new();
    private readonly EnvironmentShaderWetness _materialWetness = new();
    private readonly EnvironmentRoofSnow _objectSnow = new();
    private const int ObjectMeshBudget = 256;
    private readonly Dictionary<ulong, (MeshInstance3D Mesh, Vector3 Response, Variant Original)> _wetShaderMeshes = new();
    private sealed record ShaderContract(Shader Shader, Action Invalidate, bool Wet, bool Snow);
    private const int ShaderContractBudget = 128;
    private readonly Dictionary<ulong, ShaderContract> _shaderContracts = new();
    private static readonly Regex ShaderComments = new(@"/\*[\s\S]*?\*/|//[^\r\n]*", RegexOptions.CultureInvariant);
    private static readonly Regex WetUniform = new(@"\binstance\s+uniform\s+vec3\s+kiwi_wet_surface\b", RegexOptions.CultureInvariant);
    private static readonly Regex SnowUniform = new(@"\binstance\s+uniform\s+vec4\s+kiwi_snow_surface\b", RegexOptions.CultureInvariant);
    private static readonly Regex SnowRoughnessUniform = new(@"\binstance\s+uniform\s+float\s+kiwi_snow_roughness\b", RegexOptions.CultureInvariant);
    private readonly HashSet<ulong> _wetShaderMeshesActive = new();
    private readonly Dictionary<ulong, (MeshInstance3D Mesh, Vector4 Response, float Roughness, Variant Original, Variant OriginalRoughness)> _snowShaderMeshes = new();
    private readonly HashSet<ulong> _snowShaderMeshesActive = new();
    private readonly Dictionary<ulong,(MeshInstance3D Mesh,Vector4 Value,Variant Original)> _seasonShaderMeshes=new();
    private readonly HashSet<ulong> _seasonShaderMeshesActive=new();
    internal void Update(KiwiEnvironmentRuntime runtime, Settings state, Transform3D worldToLocal,
        IReadOnlyList<EnvironmentPrecipitationShelters.Shelter> shelters, EnvironmentPrecipitationSurfaces? surfaces,
        PhysicsDirectSpaceState3D? space, PhysicsRayQueryParameters3D? query)
    {
        if (runtime.document?.climate is not { } climate ||
            (!climate.ground_wetness_enabled && !climate.ground_snow_enabled && !climate.terrain_follows_seasons) || !state.ContainsKey("precipitation_time"))
        {
            Reset();
            return;
        }
        var history = runtime.AccumulationHistory;
        long appearance = HashCode.Combine(climate.ground_wet_darkening, climate.ground_wet_roughness,
            climate.ground_snow_color, climate.ground_snow_roughness, climate.material_weather_influence);
        bool regional = climate.temperature_precipitation || climate.surface_evaporation_influence > 0 ||
            climate.altitude_temperature_lapse > 0 || climate.regions.Any(HasLocalPrecipitation);

        _active.Clear();
        _wetShaderMeshesActive.Clear();
        _snowShaderMeshesActive.Clear();
        _seasonShaderMeshesActive.Clear();
        _roofs.Begin();
        _objectSnow.Begin();
        _materialWetness.Begin();
        int objectMeshes = 0;
        bool roofSnow = climate.ground_snow_enabled && climate.roof_snow_enabled;
        bool roofRain = climate.ground_wetness_enabled && climate.roof_wetness_enabled;
        foreach (var component in SurfaceComponents(runtime, roofSnow || roofRain))
        {
            if (!component.IsVisibleInTree()) continue;
            bool road = component.GetMeta("kiwi_road_wetness", false).AsBool();
            bool roof = (roofSnow || roofRain) &&
                component.GetMeta(EnvironmentRoofSnow.RoofTag, false).AsBool();
            bool asset = !component.GetMeta(EnvironmentRoofSnow.RoofTag, false).AsBool() &&
                component.GetMeta("environment_kind", "").AsString() == "asset" &&
                (climate.asset_wetness_enabled || climate.asset_snow_enabled);
            bool terrain=component.GetMeta("environment_kind","").AsString()=="terrain";
            if (!roof && !road && !asset && !terrain) continue;
            var season=terrain?EnvironmentSeasonTerrain.Sample(climate,state.GetValueOrDefault("season_phase",climate.season).AsSingle()):Vector4.Zero;
            foreach (var child in component.GetChildren())
            {
                if (child is not MeshInstance3D { Mesh: { } mesh, Visible: true } chunk ||
                    !roof && !road && !asset && !chunk.HasMeta("terrain_key")) continue;
                if (asset && objectMeshes++ >= ObjectMeshBudget) continue;
                var center = chunk.GlobalTransform * chunk.GetAabb().GetCenter();
                var localCenter = worldToLocal * center;
                float exposure = 1;
                var probe = roof || asset ? EnvironmentRoofSnow.ExposureProbe(chunk, center) : center + Vector3.Up;
                if (space != null && query != null && surfaces!.IsCovered(probe, space, query)) exposure = 0;
                // Use the real chunk/mesh location: narrow weather regions must not vanish
                // when their center lies between the old eight-metre cache cells.
                var cell = regional ? localCenter : Vector3.Zero;
                var weather = climate.ground_wetness_enabled || climate.ground_snow_enabled ? history.Sample(climate, cell, exposure, localCenter, worldToLocal * probe) : Vector3.Zero;
                var amount = new Vector2I(Mathf.RoundToInt(weather.X * 100), Mathf.RoundToInt(weather.Y * 100));
                if (roof)
                {
                    if (roofSnow) _roofs.Apply(chunk, mesh, amount.Y, climate);
                    amount = new Vector2I(roofRain ? amount.X : 0, 0);
                }
                if (asset)
                {
                    if (climate.asset_snow_enabled && climate.ground_snow_enabled)
                        _objectSnow.Apply(chunk, mesh, amount.Y, climate);
                    amount = new Vector2I(climate.asset_wetness_enabled ? amount.X : 0, 0);
                }
                if (chunk.MaterialOverride is BaseMaterial3D)
                {
                    if ((amount != Vector2I.Zero || season.W>0) && Apply(chunk, -1, amount, climate, appearance, season))
                        _active.Add((chunk.GetInstanceId(), -1));
                    continue;
                }
                for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                {
                    if ((chunk.MaterialOverride ?? chunk.GetActiveMaterial(surface)) is ShaderMaterial material && material.Shader is { } shader)
                    {
                        if(season.W>0 && shader.GetMeta("kiwi_weather_snow",false).AsBool()) ApplySeason(chunk,season);
                        if (amount != Vector2I.Zero)
                        {
                            var contract = Contract(shader);
                            if (amount.X > 0 && contract.Wet)
                            {
                                // Built-in procedural materials share ordinary-uniform
                                // variants. Keep per-instance opt-in shaders (including
                                // terrain snow and seasons) on their original path.
                                if(shader.GetMeta("kiwi_weather_material_uniform",false).AsBool())
                                {
                                    if(chunk.MaterialOverride==null||surface==0)
                                        _materialWetness.Apply(chunk,chunk.MaterialOverride!=null?-1:surface,
                                            new Vector3(amount.X/100f,(float)Math.Clamp(climate.ground_wet_darkening,0,1),
                                                (float)Math.Clamp(climate.ground_wet_roughness,0,1)));
                                }
                                else ApplyShaderWetness(chunk, amount.X, climate);
                            }
                            if (amount.Y > 0 && contract.Snow) ApplyShaderSnow(chunk, amount.Y, climate);
                        }
                    }
                    if (amount == Vector2I.Zero && season.W<=0 || !Apply(chunk, surface, amount, climate, appearance, season)) continue;
                    _active.Add((chunk.GetInstanceId(), surface));
                }
            }
        }
        _roofs.Trim();
        _objectSnow.Trim();
        _materialWetness.Trim();
        TrimShaderWetness();
        TrimShaderSnow();
        TrimSeason();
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

    private (bool Wet, bool Snow) Contract(Shader shader)
    {
        bool wet = shader.GetMeta("kiwi_weather_wetting", false).AsBool();
        bool snow = shader.GetMeta("kiwi_weather_snow", false).AsBool();
        if (wet && snow) return (true, true);
        ulong id = shader.GetInstanceId();
        if (_shaderContracts.TryGetValue(id, out var cached))
            return (wet || cached.Wet, snow || cached.Snow);
        // Custom shaders opt in by declaring the instance uniforms; do not
        // rewrite arbitrary shader code or duplicate shared material resources.
        string source = shader.Code;
        if (source.Length <= 262144)
        {
            source = ShaderComments.Replace(source, " ");
            wet |= WetUniform.IsMatch(source);
            snow |= SnowUniform.IsMatch(source) && SnowRoughnessUniform.IsMatch(source);
        }
        if (_shaderContracts.Count >= ShaderContractBudget)
            ForgetContract(_shaderContracts.Keys.First());
        Action invalidate = () => ForgetContract(id);
        _shaderContracts[id] = new ShaderContract(shader, invalidate, wet, snow);
        shader.Changed += invalidate;
        return (wet, snow);
    }

    private void ForgetContract(ulong id)
    {
        if (_shaderContracts.Remove(id, out var contract) && GodotObject.IsInstanceValid(contract.Shader))
            contract.Shader.Changed -= contract.Invalidate;
    }

    private void ApplyShaderWetness(MeshInstance3D mesh, int amount, EnvironmentClimate climate)
    {
        ulong id = mesh.GetInstanceId();
        if (!_wetShaderMeshesActive.Add(id)) return;
        var response = new Vector3(amount / 100f, (float)Math.Clamp(climate.ground_wet_darkening, 0, 1),
            (float)Math.Clamp(climate.ground_wet_roughness, 0, 1));
        bool existing = _wetShaderMeshes.TryGetValue(id, out var previous);
        if (existing && previous.Response == response) return;
        var original = existing ? previous.Original : mesh.GetInstanceShaderParameter("kiwi_wet_surface");
        mesh.SetInstanceShaderParameter("kiwi_wet_surface", response);
        _wetShaderMeshes[id] = (mesh, response, original);
    }

    private void TrimShaderWetness()
    {
        foreach (ulong id in _wetShaderMeshes.Keys.Where(id => !_wetShaderMeshesActive.Contains(id)).ToArray())
        {
            var mesh = _wetShaderMeshes[id].Mesh;
            if (GodotObject.IsInstanceValid(mesh))
                mesh.SetInstanceShaderParameter("kiwi_wet_surface", _wetShaderMeshes[id].Original);
            _wetShaderMeshes.Remove(id);
        }
    }

    private void ApplyShaderSnow(MeshInstance3D mesh, int amount, EnvironmentClimate climate)
    {
        ulong id = mesh.GetInstanceId();
        if (!_snowShaderMeshesActive.Add(id)) return;
        var color = climate.ground_snow_color;
        var response = new Vector4(color.R, color.G, color.B, amount / 100f);
        float roughness = (float)Math.Clamp(climate.ground_snow_roughness, 0, 1);
        bool existing = _snowShaderMeshes.TryGetValue(id, out var old);
        if (existing && old.Response == response && old.Roughness == roughness) return;
        var original = existing ? old.Original : mesh.GetInstanceShaderParameter("kiwi_snow_surface");
        var originalRoughness = existing ? old.OriginalRoughness : mesh.GetInstanceShaderParameter("kiwi_snow_roughness");
        mesh.SetInstanceShaderParameter("kiwi_snow_surface", new Color(response.X, response.Y, response.Z, response.W));
        mesh.SetInstanceShaderParameter("kiwi_snow_roughness", roughness);
        _snowShaderMeshes[id] = (mesh, response, roughness, original, originalRoughness);
    }

    private void TrimShaderSnow()
    {
        foreach (ulong id in _snowShaderMeshes.Keys.Where(id => !_snowShaderMeshesActive.Contains(id)).ToArray())
        {
            var mesh = _snowShaderMeshes[id].Mesh;
            if (GodotObject.IsInstanceValid(mesh))
            {
                mesh.SetInstanceShaderParameter("kiwi_snow_surface", _snowShaderMeshes[id].Original);
                mesh.SetInstanceShaderParameter("kiwi_snow_roughness", _snowShaderMeshes[id].OriginalRoughness);
            }
            _snowShaderMeshes.Remove(id);
        }
    }

    private void ApplySeason(MeshInstance3D mesh,Vector4 value)
    {
        ulong id=mesh.GetInstanceId();if(!_seasonShaderMeshesActive.Add(id))return;
        bool existing=_seasonShaderMeshes.TryGetValue(id,out var previous);
        if(existing&&previous.Value==value)return;
        var original=existing?previous.Original:mesh.GetInstanceShaderParameter("kiwi_terrain_season");
        mesh.SetInstanceShaderParameter("kiwi_terrain_season",value);
        _seasonShaderMeshes[id]=(mesh,value,original);
    }
    private void TrimSeason()
    {
        foreach(ulong id in _seasonShaderMeshes.Keys.Where(id=>!_seasonShaderMeshesActive.Contains(id)).ToArray())
        {
            var old=_seasonShaderMeshes[id];if(GodotObject.IsInstanceValid(old.Mesh))
                old.Mesh.SetInstanceShaderParameter("kiwi_terrain_season",old.Original);
            _seasonShaderMeshes.Remove(id);
        }
    }
    private static bool HasLocalPrecipitation(Settings region)
    {
        if (!region.GetValueOrDefault("enabled", true).AsBool() || !region.TryGetValue("overrides", out var settings)) return false;
        using var weather = settings.AsGodotDictionary();
        return weather.ContainsKey("weather") || weather.ContainsKey("weather_intensity") || weather.ContainsKey("temperature") ||
            weather.ContainsKey("temperature_offset") || weather.ContainsKey("precipitation") || weather.ContainsKey("cloud_coverage") || weather.ContainsKey("fog") || weather.ContainsKey("dust");
    }

    private bool Apply(MeshInstance3D mesh, int surface, Vector2I amount, EnvironmentClimate climate, long response, Vector4 season)
    {
        var key = (mesh.GetInstanceId(), surface);
        var current = surface < 0 ? mesh.MaterialOverride : mesh.GetSurfaceOverrideMaterial(surface);
        if (_slots.TryGetValue(key, out var slot) && current != slot.Wet)
        {
            Release(slot);
            _slots.Remove(key);
            slot = null;
        }
        if (slot == null)
        {
            if ((surface < 0 ? mesh.MaterialOverride : mesh.GetActiveMaterial(surface)) is not BaseMaterial3D source) return false;
            var wet = (BaseMaterial3D)source.Duplicate();
            slot = new Slot(mesh, surface, current, source, wet);
            _slots.Add(key, slot);
            if (surface < 0) mesh.MaterialOverride = wet;
            else mesh.SetSurfaceOverrideMaterial(surface, wet);
        }
        float water = amount.X / 100f, snow = amount.Y / 100f;
        float variation=(float)Math.Clamp(climate.material_weather_influence,0,1);
        float porosity=Mathf.SmoothStep(.35f,.95f,slot.Source.Roughness)*(1-slot.Source.Metallic);
        float absorption=slot.Source.GetMeta("kiwi_weather_absorption",porosity).AsSingle();
        if(!float.IsFinite(absorption))absorption=porosity;
        absorption=Math.Clamp(absorption,0,1);
        response = HashCode.Combine(response, slot.Source.AlbedoColor, slot.Source.Roughness,
            slot.Source.Metallic, slot.Source.MetallicSpecular, absorption);
        if (slot.Amount == amount && slot.Response == response && slot.Season == season) return true;
        Color tint = EnvironmentSeasonTerrain.Apply(slot.Source.AlbedoColor,season);
        float brightness = 1 - (float)Math.Clamp(climate.ground_wet_darkening, 0, 1) * water * Mathf.Lerp(1,.55f+.75f*absorption,variation);
        var powder = climate.ground_snow_color;
        slot.Wet.AlbedoColor = new Color(tint.R * brightness, tint.G * brightness, tint.B * brightness, tint.A)
            .Lerp(new Color(powder.R, powder.G, powder.B, tint.A), snow);
        float wetRoughness = Mathf.Lerp(slot.Source.Roughness, (float)Math.Clamp(climate.ground_wet_roughness, 0, 1), water*Mathf.Lerp(1,1-.55f*absorption,variation));
        slot.Wet.Roughness = Mathf.Lerp(wetRoughness, (float)Math.Clamp(climate.ground_snow_roughness, 0, 1), snow);
        slot.Wet.MetallicSpecular = Mathf.Lerp(Mathf.Lerp(slot.Source.MetallicSpecular, .85f, water), .25f, snow);
        slot.Amount = amount;
        slot.Response = response;
        slot.Season = season;
        return true;
    }

    internal static double[] Boundaries(EnvironmentClimate climate, double time) =>
        EnvironmentAccumulationHistory.Boundaries(climate, 0, time);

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
        _snowShaderMeshesActive.Clear();
        TrimShaderWetness();
        TrimShaderSnow();
        _seasonShaderMeshesActive.Clear();
        TrimSeason();
        foreach (ulong id in _shaderContracts.Keys.ToArray()) ForgetContract(id);
        _roofs.Reset();
        _objectSnow.Reset();
        _materialWetness.Reset();
    }

    private static void Release(Slot slot)
    {
        if (GodotObject.IsInstanceValid(slot.Mesh))
        {
            if (slot.Surface < 0)
            {
                if (slot.Mesh.MaterialOverride == slot.Wet) slot.Mesh.MaterialOverride = slot.OriginalOverride;
            }
            else if (slot.Surface < slot.Mesh.Mesh?.GetSurfaceCount() && slot.Mesh.GetSurfaceOverrideMaterial(slot.Surface) == slot.Wet)
                slot.Mesh.SetSurfaceOverrideMaterial(slot.Surface, slot.OriginalOverride);
        }
        slot.Wet.Dispose();
    }
}
