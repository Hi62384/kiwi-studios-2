using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

internal sealed class EnvironmentWaterWeather
{
    private readonly Dictionary<ulong,(MeshInstance3D Mesh,Vector4 Value,Variant Original)> _active=new();
    private readonly HashSet<ulong> _seen=new();
    internal static float Ice(EnvironmentClimate climate,double temperature)
        =>climate.water_follows_weather&&double.IsFinite(temperature)?
            (float)((1-Mathf.SmoothStep(climate.water_freezing_temperature-4,climate.water_freezing_temperature+1,temperature))*Math.Clamp(climate.water_weather_strength,0,1)):0;

    internal void Update(KiwiEnvironmentRuntime runtime,Settings state,Transform3D worldToLocal)
    {
        if(runtime.document?.climate is not { water_follows_weather:true } climate || !state.ContainsKey("precipitation_time"))
        {Reset();return;}
        _seen.Clear();
        double time=state["precipitation_time"].AsDouble();
        using var overrides=state.TryGetValue("climate_overrides",out var raw)?raw.AsGodotDictionary():new Settings();
        foreach(var entry in runtime.nodes)
        {
            if(entry.Value.AsGodotObject() is not Node3D component || !component.IsVisibleInTree())continue;
            var mesh=component.GetNodeOrNull<MeshInstance3D>("Water");
            if(mesh is not {Visible:true,Mesh:{}} || mesh.MaterialOverride is not ShaderMaterial material ||
                !material.GetMeta("terrain_water",false).AsBool())continue;
            var center=mesh.GlobalTransform*mesh.GetAabb().GetCenter();
            using var local=climate.evaluate(worldToLocal*center,time,double.NaN,overrides);
            var velocity=runtime.TerrainWind.Sample(runtime,center,local["wind_velocity"].AsVector3());
            var world=runtime.GlobalBasis.Orthonormalized()*velocity;
            var wind=mesh.GlobalBasis.Orthonormalized().Inverse()*world;
            var horizontal=new Vector2(wind.X,wind.Z).LimitLength(40)*(float)Math.Clamp(climate.water_weather_strength,0,1);
            var value=new Vector4(horizontal.X,horizontal.Y,local["rain"].AsSingle()*(float)climate.water_weather_strength,
                Ice(climate,local["temperature"].AsDouble()));
            ulong id=mesh.GetInstanceId();_seen.Add(id);
            bool existing=_active.TryGetValue(id,out var old);if(existing&&old.Value==value)continue;
            var original=existing?old.Original:mesh.GetInstanceShaderParameter("kiwi_water_weather");
            mesh.SetInstanceShaderParameter("kiwi_water_weather",value);
            _active[id]=(mesh,value,original);
        }
        Trim();
    }
    private void Trim()
    {
        foreach(ulong id in _active.Keys.Where(id=>!_seen.Contains(id)).ToArray())
        {
            var old=_active[id];
            if(GodotObject.IsInstanceValid(old.Mesh))old.Mesh.SetInstanceShaderParameter("kiwi_water_weather",old.Original);
            _active.Remove(id);
        }
    }
    internal void Reset(){_seen.Clear();Trim();}
}
