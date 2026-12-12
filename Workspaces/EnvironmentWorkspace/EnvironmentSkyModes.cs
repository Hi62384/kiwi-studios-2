using Godot;
using System;
using Settings=Godot.Collections.Dictionary;

// Only runtime skies are substituted. The authored resource remains reachable
// and is restored when the mode changes; custom shader code is never rewritten.
internal static class EnvironmentSkyModes
{
    private const string Mode="_kiwi_weather_sky_mode";
    private const string Original="_kiwi_weather_sky_selection";
    private const string Custom="_kiwi_weather_custom_sky";
    private const string Uniforms="_kiwi_weather_sky_uniforms";

    internal static void Prepare(EnvironmentClimate source,Godot.Environment environment,Settings baseline)
    {
        int next=Math.Clamp(source.sky_control_mode,0,3);
        if(environment.GetMeta(Mode,-1).AsInt32()==next)return;
        EnvironmentCelestialSky.Restore(environment);
        if(environment.HasMeta(Original))
        {
            using var prior=environment.GetMeta(Original).AsGodotDictionary();
            environment.Sky=prior["sky"].As<Sky>();
            environment.BackgroundMode=(Godot.Environment.BGMode)prior["background"].AsInt32();
            environment.RemoveMeta(Original);
        }
        environment.SetMeta(Mode,next);
        if(next>=2 && environment.Sky?.SkyMaterial is ProceduralSkyMaterial procedural &&
            baseline.TryGetValue("sky_colors",out var colorValues))
        {
            using var colors=colorValues.AsGodotArray();
            if(colors.Count==4)
            {
                procedural.SkyTopColor=colors[0].AsColor();procedural.SkyHorizonColor=colors[1].AsColor();
                procedural.GroundBottomColor=colors[2].AsColor();procedural.GroundHorizonColor=colors[3].AsColor();
            }
        }
        if(next==1&&(environment.BackgroundMode!=Godot.Environment.BGMode.Sky||environment.Sky?.SkyMaterial is not ProceduralSkyMaterial))
        {
            Remember(environment);
            using var material=new ProceduralSkyMaterial();
            using var sky=new Sky{SkyMaterial=material};
            environment.BackgroundMode=Godot.Environment.BGMode.Sky;
            environment.Sky=sky;
        }
        else if(next==3&&environment.BackgroundMode==Godot.Environment.BGMode.Sky&&
            environment.Sky?.SkyMaterial is ShaderMaterial authored&&authored.Shader!=null)
        {
            Remember(environment);
            using var sky=(Sky)environment.Sky.Duplicate(false);
            using var material=(ShaderMaterial)authored.Duplicate(false);
            material.SetMeta(Custom,true);
            using var uniforms=new Settings();
            foreach(var uniform in authored.Shader.GetShaderUniformList())
            {
                using var entry=uniform.AsGodotDictionary();
                string name=entry.GetValueOrDefault("name","").AsString();
                if(name.StartsWith("kiwi_env_",StringComparison.Ordinal))
                    uniforms[name]=entry.GetValueOrDefault("type",0);
            }
            material.SetMeta(Uniforms,uniforms);
            sky.SkyMaterial=material;environment.Sky=sky;
        }
    }

    private static void Remember(Godot.Environment environment)
    {
        using var saved=new Settings{["sky"]=environment.Sky,["background"]=(int)environment.BackgroundMode};
        environment.SetMeta(Original,saved);
    }

    private static void Set(ShaderMaterial program,Settings uniforms,string name,Variant value)
    {
        if(!uniforms.TryGetValue(name,out var type))return;
        var expected=(Variant.Type)type.AsInt32();
        if(expected==Variant.Type.Vector4&&value.VariantType==Variant.Type.Color)
        {
            var c=value.AsColor();value=new Vector4(c.R,c.G,c.B,c.A);
        }
        else if(expected==Variant.Type.Color&&value.VariantType==Variant.Type.Vector4)
        {
            var v=value.AsVector4();value=new Color(v.X,v.Y,v.Z,v.W);
        }
        if(expected!=value.VariantType)return;
        program.SetShaderParameter(name,value);
    }

    internal static void ApplyCustom(EnvironmentClimate source,Godot.Environment environment,Settings state)
    {
        if(environment.Sky?.SkyMaterial is not ShaderMaterial program||!program.HasMeta(Custom))return;
        using var uniforms=program.GetMeta(Uniforms).AsGodotDictionary();
        Set(program,uniforms,"kiwi_env_time",state["precipitation_time"].AsSingle());
        Set(program,uniforms,"kiwi_env_time_of_day",state["time_of_day"].AsSingle());
        Set(program,uniforms,"kiwi_env_sun_direction",state["sun_direction"].AsVector3());
        Set(program,uniforms,"kiwi_env_moon_direction",state.GetValueOrDefault("moon_direction",Vector3.Up).AsVector3());
        Set(program,uniforms,"kiwi_env_cloud_coverage",state["cloud_coverage"].AsSingle());
        Set(program,uniforms,"kiwi_env_wind",state["wind_velocity"].AsVector3());
        Set(program,uniforms,"kiwi_env_rain",state["rain"].AsSingle());
        Set(program,uniforms,"kiwi_env_snow",state["snow"].AsSingle());
        Set(program,uniforms,"kiwi_env_fog",state["fog"].AsSingle());
        Set(program,uniforms,"kiwi_env_temperature",state["temperature"].AsSingle());
        Set(program,uniforms,"kiwi_env_humidity",state["humidity"].AsSingle());
        Set(program,uniforms,"kiwi_env_season",state["season_phase"].AsSingle());
        Set(program,uniforms,"kiwi_env_sun_energy",state["sunlight_energy"].AsSingle());
        Set(program,uniforms,"kiwi_env_moon_energy",state.GetValueOrDefault("moon_energy",0f).AsSingle());
        Set(program,uniforms,"kiwi_env_air_tint",source.atmospheric_tint);
        Set(program,uniforms,"kiwi_env_sky_brightness",(float)source.sky_brightness);
    }

    internal static void OrientCustom(Godot.Environment environment,Settings state,Basis environmentBasis)
    {
        if(environment.Sky?.SkyMaterial is not ShaderMaterial program||!program.HasMeta(Custom)||
            !environmentBasis.IsFinite()||Math.Abs(environmentBasis.Determinant())<1e-8f)return;
        using var uniforms=program.GetMeta(Uniforms).AsGodotDictionary();
        var toSky=Basis.FromEuler(environment.SkyRotation).Inverse()*environmentBasis.Orthonormalized();
        foreach(string key in new[]{"sun_direction","moon_direction"})
        {
            var direction=state.GetValueOrDefault(key,Vector3.Zero).AsVector3();
            if(direction.IsFinite()&&!direction.IsZeroApprox())
                Set(program,uniforms,"kiwi_env_"+key,(toSky*direction).Normalized());
        }
    }
}
