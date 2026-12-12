using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed class EnvironmentFoliageRuntime
{
    private sealed record Target(GeometryInstance3D Geometry)
    {
        internal Vector4 Wind;
        internal float Season;
    }

    private readonly List<Target> _targets = new();
    private readonly Dictionary<Vector3, Vector3> _windByCell = new();
    private bool _dirty = true;
    private static bool FoliageMaterial(Material? material) => material is ShaderMaterial shader &&
        shader.GetMeta("kiwi_natural_foliage", false).AsBool();

    internal void Invalidate() => _dirty = true;

    // A native road upload cannot change existing plant targets unless the
    // road itself was deliberately given a foliage shader. Avoid repeatedly
    // rebuilding/resetting every forest batch as static road tiles arrive.
    internal static bool HasFoliage(Node3D node)
    {
        foreach(var child in node.GetChildren())
            if(child is MeshInstance3D {Mesh:{ } mesh} visual)
                for(int surface=0;surface<mesh.GetSurfaceCount();surface++)
                    if(FoliageMaterial(visual.GetActiveMaterial(surface)))return true;
        return false;
    }

    private void Refresh(KiwiEnvironmentRuntime owner)
    {
        Reset();
        _dirty = false;
        foreach (var node in owner.FindChildren("*", "GeometryInstance3D", true, false))
        {
            if (node is not GeometryInstance3D geometry) continue;
            Mesh? mesh = geometry switch
            {
                MeshInstance3D visual => visual.Mesh,
                MultiMeshInstance3D instances => instances.Multimesh?.Mesh,
                _ => null
            };
            if (mesh != null && Enumerable.Range(0, mesh.GetSurfaceCount()).Any(index => FoliageMaterial(
                geometry is MeshInstance3D meshNode ? meshNode.GetActiveMaterial(index) :
                geometry.MaterialOverride ?? mesh.SurfaceGetMaterial(index))))
                _targets.Add(new Target(geometry));
        }
    }

    internal void Update(KiwiEnvironmentRuntime owner, Settings state, Transform3D worldToLocal)
    {
        if (owner.document?.climate is not { } climate || (!climate.foliage_follows_seasons && !climate.foliage_follows_wind))
        {
            if (_targets.Count > 0) Reset();
            return;
        }
        if (_dirty) Refresh(owner);
        if (_targets.Count == 0) return;
        float season = climate.foliage_follows_seasons ? state.GetValueOrDefault("season_phase", climate.season).AsSingle() + 1 : 0;
        double time = state.GetValueOrDefault("precipitation_time", 0.0).AsDouble();
        var basis = owner.GlobalBasis.Orthonormalized();
        var wind = state.GetValueOrDefault("wind_velocity", Vector3.Zero).AsVector3();
        bool regional = climate.foliage_follows_wind && (climate.wind_turbulence > 0 || climate.terrain_wind_influence > 0 || climate.building_wind_influence > 0 ||
            climate.forest_wind_influence > 0 || climate.regions.Any(HasWind));
        using var overrides = regional && state.TryGetValue("climate_overrides", out var authored)
            ? authored.AsGodotDictionary() : new Settings();
        _windByCell.Clear();
        foreach (var target in _targets)
        {
            if (!GodotObject.IsInstanceValid(target.Geometry) || !target.Geometry.IsInsideTree() || !target.Geometry.IsVisibleInTree()) continue;
            var velocity = wind;
            if (regional)
            {
                var cell = (worldToLocal * target.Geometry.GlobalPosition).Snapped(Vector3.One * 12);
                if (!_windByCell.TryGetValue(cell, out velocity))
                {
                    using var local = climate.evaluate(cell, time, double.NaN, overrides);
                    velocity = owner.TerrainWind.Sample(owner, owner.ToGlobal(cell), local["wind_velocity"].AsVector3());
                    _windByCell.Add(cell, velocity);
                }
            }
            var horizontal = basis * velocity;
            var direction = new Vector2(horizontal.X, horizontal.Z);
            float strength = climate.foliage_follows_wind ? Math.Clamp(direction.Length() / 12 * (float)climate.foliage_wind_strength, 0, 4) : 0;
            var unit = direction.Normalized();
            var amount = strength > 0 ? new Vector4(unit.X, unit.Y, strength, (float)time) : Vector4.Zero;
            if(amount!=target.Wind||season!=target.Season)Apply(target,amount,season);
            target.Wind = amount;
            target.Season = season;
        }
    }

    private static void Apply(Target target,Vector4 wind,float season)
    {
        if(target.Geometry is MultiMeshInstance3D batch&&batch.Multimesh is {UseCustomData:true,Mesh:{ } mesh} multi&&
            mesh.GetMeta(ScatterFoliageClimate.CustomTag,false).AsBool())
        {
            // MultiMesh custom data is per plant, not a scarce geometry-instance
            // uniform allocation. The cluster still samples local weather as before.
            var packed=ScatterFoliageClimate.Pack(wind,season);
            for(int i=0;i<multi.InstanceCount;i++)multi.SetInstanceCustomData(i,packed);
            return;
        }
        if(wind!=target.Wind)target.Geometry.SetInstanceShaderParameter("climate_wind",wind);
        if(season!=target.Season)target.Geometry.SetInstanceShaderParameter("climate_season",season);
    }

    private static bool HasWind(Settings region)
    {
        if (!region.GetValueOrDefault("enabled", true).AsBool()) return false;
        if (region.GetValueOrDefault("wind_block", 0f).AsSingle() > 0 || region.GetValueOrDefault("wind_field_mode", 0).AsInt32() > 0) return true;
        if (!region.TryGetValue("overrides", out var data)) return false;
        using var settings = data.AsGodotDictionary();
        return settings.ContainsKey("wind_velocity");
    }

    internal void Reset()
    {
        foreach (var target in _targets)
        {
            if (!GodotObject.IsInstanceValid(target.Geometry)) continue;
            if(target.Wind!=Vector4.Zero||target.Season!=0)Apply(target,Vector4.Zero,0);
        }
        _targets.Clear();
        _windByCell.Clear();
        _dirty = true;
    }
}
