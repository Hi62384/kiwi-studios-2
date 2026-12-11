using Godot;
using System;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentClimateOperations
{
    public Settings apply_environment(Resource source,Godot.Environment? environment,double sceneTime,Vector3 position,Settings overrides)
    {
        if (environment == null || source is not EnvironmentClimate climate) return new Settings();
        var state = Evaluate(climate, position, sceneTime, double.NaN, overrides);
        ApplyEnvironmentState(climate, environment, state);
        return state;
    }

    internal static void ApplyEnvironmentState(EnvironmentClimate source, Godot.Environment environment, Settings state)
    {
        if(!environment.HasMeta("kiwi_climate_base")){using var baseline=new Settings {["background_mode"]=(int)environment.BackgroundMode,["fog_enabled"]=environment.FogEnabled,["fog_density"]=environment.FogDensity,["fog_light_color"]=environment.FogLightColor,["ambient_light_color"]=environment.AmbientLightColor,["ambient_light_energy"]=environment.AmbientLightEnergy};if(environment.Sky?.SkyMaterial is ProceduralSkyMaterial procedural)baseline["sky_colors"]=new GArray {procedural.SkyTopColor,procedural.SkyHorizonColor,procedural.GroundBottomColor,procedural.GroundHorizonColor};environment.SetMeta("kiwi_climate_base",baseline);}using var authored=environment.GetMeta("kiwi_climate_base").AsGodotDictionary();double elevation=state["sun_elevation"].AsDouble();float night=(float)Math.Clamp(-elevation/.8,0,1),clouds=(float)state["cloud_coverage"].AsDouble();
        EnvironmentSkyModes.Prepare(source,environment,authored);
        var proceduralSky = EnvironmentCelestialSky.Procedural(environment);
        if(source.sky_control_mode is 0 or 1 && environment.BackgroundMode==Godot.Environment.BGMode.Sky&&proceduralSky is { } material)
        {
            using var colors=Get(authored,"sky_colors",new GArray {new Color(.12f,.2f,.38f),new Color(.55f,.68f,.8f),new Color(.08f,.1f,.14f),new Color(.35f,.38f,.4f)}).AsGodotArray();
            Color zenith=source.sky_palette_enabled?source.sky_zenith:colors[0].AsColor();
            Color horizonColor=source.sky_palette_enabled?source.sky_horizon:colors[1].AsColor();
            Color ground=source.sky_palette_enabled?source.sky_ground:colors[2].AsColor();
            Color groundHorizon=source.sky_palette_enabled?source.sky_ground_horizon:colors[3].AsColor();
            float twilight=(float)Math.Clamp(1-Math.Abs(elevation)/.24,0,1);
            var top=zenith.Lerp(new Color(.006f,.012f,.035f),night).Lerp(new Color(.38f,.2f,.12f),twilight*.4f);
            var horizon=horizonColor.Lerp(new Color(.025f,.035f,.08f),night).Lerp(new Color(.95f,.36f,.12f),twilight*.65f);
            var overcast=new Color(.43f,.48f,.53f);
            float brightness=(float)Math.Clamp(source.sky_brightness,0,4);
            Color Bright(Color color)=>new(color.R*brightness,color.G*brightness,color.B*brightness,color.A);
            material.SkyTopColor=Bright(top.Lerp(overcast,clouds*.68f));
            material.SkyHorizonColor=Bright(horizon.Lerp(overcast,clouds*.78f));
            material.GroundBottomColor=Bright(ground.Lerp(new Color(.015f,.019f,.028f),night));
            material.GroundHorizonColor=Bright(groundHorizon.Lerp(new Color(.17f,.19f,.21f),clouds*.45f));
        }
        if(source.sky_control_mode is 0 or 1)EnvironmentCelestialSky.Apply(source,environment,proceduralSky,state);
        else if(source.sky_control_mode==3)EnvironmentSkyModes.ApplyCustom(source,environment,state);
        double fog = state["weather_fog_density"].AsDouble();
        double baselineDensity = Get(authored,"fog_density",0.0).AsDouble();
        bool baselineFog = Get(authored,"fog_enabled",false).AsBool();
        environment.FogEnabled = baselineFog || fog > .00001;
        environment.FogDensity = (float)Math.Max(baselineFog ? baselineDensity : 0, fog);
        var baseFogColor = Get(authored,"fog_light_color",Colors.White).AsColor();
        var weatherColor = new Color(.48f,.54f,.62f).Lerp(new Color(.65f,.49f,.30f), state["dust"].AsSingle()).Lerp(new Color(.26f,.3f,.36f),night);
        float weatherBlend = fog <= 0 ? 0 : (float)(fog / Math.Max(1e-8, fog + (baselineFog ? baselineDensity : 0)));
        float tint=(float)Math.Clamp(source.atmospheric_tint_strength,0,1);
        environment.FogLightColor = baseFogColor.Lerp(weatherColor, weatherBlend).Lerp(source.atmospheric_tint,tint);
        environment.AmbientLightColor = Get(authored,"ambient_light_color",Colors.White).AsColor().Lerp(new Color(.2f,.27f,.4f),night*.65f).Lerp(new Color(.48f,.51f,.54f),clouds*.35f).Lerp(source.atmospheric_tint,tint*.5f);
        double daylight = Math.Clamp(Math.Sin(elevation), 0, 1);
        environment.AmbientLightEnergy = (float)(Get(authored,"ambient_light_energy",1.0).AsDouble() * Mathf.Lerp(.32,1.0,daylight) * (1 - .30 * clouds));
    }
    public Godot.Environment make_environment(Resource source,double sceneTime)
    {var environment=new Godot.Environment {BackgroundMode=Godot.Environment.BGMode.Sky,AmbientLightSource=Godot.Environment.AmbientSource.Color,AmbientLightColor=Colors.White,AmbientLightEnergy=1};using var sky=new Sky();using var material=new ProceduralSkyMaterial();sky.SkyMaterial=material;environment.Sky=sky;using var overrides=new Settings();using var state=apply_environment(source,environment,sceneTime,Vector3.Zero,overrides);return environment;}
}
