using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentClimateOperations : RefCounted
{
    private static readonly string[] Weather={"Clear","Cloudy","Rain","Storm","Snow","Fog","Dust","Hail"};
    private static readonly string[] Seasons={"Spring","Summer","Autumn","Winter"};

    private static double CalendarSeason(double day, double latitude)
    {
        double phase = (day - 80) * (4 / 365.25) + (latitude < 0 ? 2 : 0);
        return phase - 4 * Math.Floor(phase / 4);
    }
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static double D(Resource source,string key)=>source.Get(key).AsDouble();
    private static int I(Resource source,string key)=>source.Get(key).AsInt32();
    private static bool B(Resource source,string key)=>source.Get(key).AsBool();
    private static double Mod(double value,double modulus){double result=value%modulus;return result<0?result+modulus:result;}
    private static Vector3 SolarDirection(double hourAngle, double latitude, double declination, double elevation)
    {
        double east = -Math.Cos(declination) * Math.Sin(hourAngle);
        double north = Math.Cos(latitude) * Math.Sin(declination) -
            Math.Sin(latitude) * Math.Cos(declination) * Math.Cos(hourAngle);
        return new Vector3((float)east, (float)Math.Sin(elevation), (float)-north).Normalized();
    }

    internal static Basis SunBasis(Vector3 direction) =>
        Basis.LookingAt(-direction, Math.Abs(direction.Y) > .99f ? Vector3.Right : Vector3.Up);
    public Resource copy_climate(Resource source)
    {var result=source.Duplicate(false);foreach(string key in new[]{"schedule","regions"})result.Set(key,source.Get(key).AsGodotArray().Duplicate(true));return result;}
    // The persistent surface solver has a narrower dependency set than the
    // rendered world. Keep unrelated sky/material edits out of bake identity.
    private static readonly string[] SurfaceFields =
    {
        "version", "time_mode", "time_of_day", "day_length_seconds", "time_speed", "start_time", "time_paused",
        "latitude", "date_day", "season", "seasons_follow_calendar", "calendar_advances_with_time",
        "season_progress", "season_year_length_seconds", "season_transition_fraction",
        "season_temperature_profile", "season_humidity_profile", "season_precipitation_profile",
        "manual_sun_enabled", "sun_elevation", "sun_azimuth", "north_orientation",
        "temperature", "humidity", "cloud_coverage", "visibility", "atmospheric_extinction",
        "weather", "weather_intensity", "custom_weather_enabled", "custom_precipitation",
        "custom_fog", "custom_dust", "custom_storm", "schedule_enabled", "schedule",
        "procedural_weather", "weather_seed", "weather_interval", "weather_max_interval", "weather_transition", "weather_transition_curve",
        "storm_probability", "rain_probability", "snow_probability", "hail_probability",
        "wind_direction", "wind_speed", "gust_strength", "gust_period", "wind_turbulence", "wind_turbulence_scale",
        "altitude_temperature_lapse", "snow_line_temperature", "sleet_range", "temperature_precipitation",
        "precipitation_geometry_occlusion", "regions",
        "ground_wetness_enabled", "ground_initial_wetness", "ground_wetting_rate", "ground_drying_rate",
        "surface_evaporation_influence", "ground_snow_enabled", "ground_initial_snow",
        "ground_snowfall_rate", "ground_melt_rate", "surface_solar_melt_influence", "surface_rain_melt_influence",
        "puddles_enabled", "puddle_fill_rate", "puddle_drain_rate"
    };

    public long surface_signature(Resource source)
    {
        using var values = new GArray();
        foreach (string field in SurfaceFields) values.Add(source.Get(field));
        return unchecked((long)GD.Hash(values));
    }

    public long signature(Resource source)
    {using var values=new GArray();foreach(string field in new[]{"version","time_mode","time_of_day","day_length_seconds","time_speed","start_time","time_paused","latitude","date_day","season","seasons_follow_calendar","temperature","humidity","cloud_coverage","cloud_sky_enabled","cloud_sky_scale","cloud_sky_drift","weather","weather_intensity","wind_direction","wind_speed","gust_strength","gust_period","visibility","altitude_temperature_lapse","procedural_weather","weather_seed","weather_interval","weather_transition","weather_transition_curve","storm_probability","rain_probability","snow_probability","hail_probability","lightning_enabled","lightning_interval","lightning_duration","lightning_intensity","lightning_color","lightning_bolt","lightning_height","lightning_spread","thunder_audio","thunder_delay","thunder_gain","temperature_precipitation","precipitation_geometry_occlusion","rain_splash_strength","ground_wetness_enabled","roof_wetness_enabled","ground_initial_wetness","ground_wetting_rate","ground_drying_rate","ground_wet_darkening","ground_wet_roughness","puddles_enabled","puddle_fill_rate","puddle_drain_rate","puddle_maximum_depth","ground_snow_enabled","roof_snow_enabled","ground_initial_snow","ground_snowfall_rate","ground_melt_rate","ground_snow_color","ground_snow_roughness","night_sky_enabled","star_brightness","star_density","moon_azimuth","moon_elevation","moon_phase","moon_size","moonlight_energy","foliage_follows_seasons","foliage_follows_wind","foliage_wind_strength","snow_line_temperature","sleet_range","schedule","regions"})values.Add(source.Get(field));foreach(string field in new[]{"hail_impact_strength","dust_particle_density","dust_particle_size","dust_wind_influence","puddle_volume_levels","sky_control_mode","sky_palette_enabled","sky_zenith","sky_horizon","sky_ground","sky_ground_horizon","sky_brightness","season_progress","season_year_length_seconds","season_transition_fraction","season_temperature_profile","season_humidity_profile","season_precipitation_profile","weather_max_interval","atmospheric_extinction","atmospheric_tint_strength","atmospheric_tint","north_orientation","sun_disk_diameter","sun_disk_brightness","sun_disk_color","stars_enabled","moon_enabled","star_seed","star_color_variation","star_twinkle","moon_brightness","moon_color","moonlight_color"})values.Add(source.Get(field));double terrainWind=D(source,"terrain_wind_influence");if(terrainWind!=0)values.Add(terrainWind);double buildingWind=D(source,"building_wind_influence");if(buildingWind!=0){values.Add("building_wind_influence");values.Add(buildingWind);}double forestWind=D(source,"forest_wind_influence");if(forestWind!=0){values.Add("forest_wind_influence");values.Add(forestWind);}if(B(source,"road_puddles_enabled"))values.Add("road_puddles_enabled");foreach(string field in new[]{"rain_drop_size","rain_fall_speed","rain_wind_influence","snow_flake_size","snow_fall_speed","snow_wind_influence","snow_flutter","hail_pellet_size","hail_fall_speed","hail_wind_influence","precipitation_density","precipitation_path_samples","precipitation_water_impacts","rain_particle_color","snow_particle_color","hail_particle_color","dust_particle_color","precipitation_unshaded"})values.Add(source.Get(field));if(!B(source,"schedule_enabled"))values.Add("schedule_disabled");if(B(source,"custom_weather_enabled")){values.Add("custom_weather");foreach(string field in new[]{"custom_precipitation","custom_fog","custom_dust","custom_storm"})values.Add(source.Get(field));}if(B(source,"terrain_follows_seasons")){values.Add("terrain_seasons");values.Add(D(source,"terrain_season_strength"));}if(B(source,"water_follows_weather")){values.Add("water_weather");values.Add(D(source,"water_weather_strength"));values.Add(D(source,"water_freezing_temperature"));}if(D(source,"material_weather_influence")!=0){values.Add("material_weather_influence");values.Add(D(source,"material_weather_influence"));}if(D(source,"wind_turbulence")!=0){values.Add("wind_turbulence");values.Add(D(source,"wind_turbulence"));values.Add(D(source,"wind_turbulence_scale"));}if(D(source,"surface_evaporation_influence")!=0)values.Add(D(source,"surface_evaporation_influence"));foreach(string field in new[]{"surface_solar_melt_influence","surface_rain_melt_influence"})if(D(source,field)!=0){values.Add(field);values.Add(D(source,field));}if(D(source,"puddle_runoff_influence")!=0)values.Add(D(source,"puddle_runoff_influence"));if(D(source,"snow_shell_thickness")!=0)values.Add(D(source,"snow_shell_thickness"));foreach(string flag in new[]{"calendar_advances_with_time","asset_wetness_enabled","asset_snow_enabled"})if(B(source,flag))values.Add(flag);if(B(source,"manual_sun_enabled")){values.Add("manual_sun_enabled");values.Add(D(source,"sun_azimuth"));values.Add(D(source,"sun_elevation"));}return unchecked((uint)GD.Hash(values));}
    public string[] validate(Resource source)
    {
        var errors=new List<string>();if(B(source,"manual_sun_enabled")&&(!double.IsFinite(D(source,"sun_azimuth"))||!double.IsFinite(D(source,"sun_elevation"))||Math.Abs(D(source,"sun_azimuth"))>180||Math.Abs(D(source,"sun_elevation"))>90))errors.Add("Manual sun angles are outside their valid range.");if(I(source,"version")!=1)errors.Add("Unsupported climate resource version.");foreach(string field in new[]{"time_of_day","day_length_seconds","time_speed","start_time","latitude","temperature","humidity","cloud_coverage","cloud_sky_scale","cloud_sky_drift","weather_intensity","wind_speed","gust_strength","gust_period","visibility","altitude_temperature_lapse","weather_interval","weather_transition","storm_probability","rain_probability","snow_probability","hail_probability","lightning_interval","lightning_duration","lightning_intensity"})if(!double.IsFinite(D(source,field))){errors.Add("Climate values must be finite.");break;}
        if(I(source,"time_mode")<0||I(source,"time_mode")>2||I(source,"weather")<0||I(source,"weather")>=Weather.Length||I(source,"season")<0||I(source,"season")>=Seasons.Length)errors.Add("Choose a supported time, weather and seasonal mode.");if(D(source,"day_length_seconds")<=0||D(source,"time_speed")<0||D(source,"time_of_day")<0||D(source,"time_of_day")>=24||D(source,"latitude")< -90||D(source,"latitude")>90||I(source,"date_day")<1||I(source,"date_day")>366)errors.Add("Time, date and latitude are outside their supported ranges.");
        if(I(source,"sky_control_mode") is <0 or >3)errors.Add("Unknown sky control mode.");
        foreach (var (field, minimum, maximum) in new[] { ("sky_brightness",0.0,4.0),("season_progress",0.0,1.0),("season_year_length_seconds",0.0,1000000.0),
            ("season_transition_fraction",.01,1.0),("weather_max_interval",0.0,86400.0),
            ("atmospheric_extinction",0.0,1.0),("atmospheric_tint_strength",0.0,1.0) })
            if(!double.IsFinite(D(source,field))||D(source,field)<minimum||D(source,field)>maximum)
                errors.Add("Invalid climate control: "+field);
        if(D(source,"weather_max_interval")>0&&D(source,"weather_max_interval")<D(source,"weather_interval"))
            errors.Add("Maximum weather duration must be at least the minimum duration (or zero for fixed duration).");
        foreach(var (field,minimum,maximum) in new[]{("season_temperature_profile",-100f,100f),("season_humidity_profile",-1f,1f),("season_precipitation_profile",0f,4f)})
        {
            var profile=source.Get(field).AsVector4();
            for(int axis=0;axis<4;axis++)if(!float.IsFinite(profile[axis])||profile[axis]<minimum||profile[axis]>maximum)
            {errors.Add("Invalid seasonal profile: "+field);break;}
        }
        foreach (var (field, minimum, maximum) in new[] { ("north_orientation",-180.0,180.0),
            ("sun_disk_diameter",0.0,12.0), ("sun_disk_brightness",0.0,8.0), ("star_color_variation",0.0,1.0),
            ("star_twinkle",0.0,1.0), ("moon_brightness",0.0,8.0) })
            if (!double.IsFinite(D(source,field)) || D(source,field) < minimum || D(source,field) > maximum)
                errors.Add("Celestial setting is outside its supported range: "+field);
        foreach (string field in new[]{"sun_disk_color","moon_color","moonlight_color","atmospheric_tint","sky_zenith","sky_horizon","sky_ground","sky_ground_horizon"})
        {
            var color=source.Get(field).AsColor();
            if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B))
                errors.Add("Celestial colors must be finite: "+field);
        }
        foreach(string field in new[]{"rain_particle_color","snow_particle_color","hail_particle_color","dust_particle_color"})
        {
            var color=source.Get(field).AsColor();
            if(!float.IsFinite(color.R)||!float.IsFinite(color.G)||!float.IsFinite(color.B)||!float.IsFinite(color.A)||color.A<0||color.A>1)
                errors.Add("Invalid precipitation color: "+field);
        }
        if(D(source,"cloud_sky_scale") is < .1 or > 8 || D(source,"cloud_sky_drift") is < 0 or > 8)errors.Add("Cloud scale and drift are outside their supported ranges.");
        if(D(source,"humidity")<0||D(source,"humidity")>1||D(source,"cloud_coverage")<0||D(source,"cloud_coverage")>1||D(source,"weather_intensity")<0||D(source,"weather_intensity")>1||D(source,"wind_speed")<0||D(source,"gust_strength")<0||D(source,"gust_strength")>1||D(source,"gust_period")<=0||D(source,"visibility")<1||D(source,"altitude_temperature_lapse")<0)errors.Add("Humidity, weather, wind and atmosphere values are outside their supported ranges.");if(B(source,"procedural_weather")&&(D(source,"weather_interval")<1||D(source,"weather_transition")>D(source,"weather_interval")||D(source,"storm_probability")+D(source,"rain_probability")+D(source,"snow_probability")+D(source,"hail_probability")>1.0001||D(source,"hail_probability")<0))errors.Add("Procedural weather probabilities and transition duration must fit within one interval.");var regions=source.Get("regions").AsGodotArray();var schedule=source.Get("schedule").AsGodotArray();if(schedule.Count>4096||regions.Count>4096)errors.Add("Climate schedules and local regions are limited to 4096 entries.");var ids=new HashSet<string>();foreach(var value in regions)
        {var region=value.AsGodotDictionary();string id=Get(region,"id", "").AsString(),shape=Get(region,"shape","Sphere").AsString();var size=Get(region,"size",Vector3.One).AsVector3();var polygon=Get(region,"polygon",Array.Empty<Vector2>()).AsVector2Array();if(id.Length==0||!ids.Add(id))errors.Add("Weather regions need unique stable IDs.");if(shape is not ("Sphere" or "Box" or "Ellipsoid" or "Polygon" or "PaintedMask" or "CustomVolume")||!Get(region,"center",Vector3.Zero).AsVector3().IsFinite()||!size.IsFinite()||size.X<=0||size.Y<=0||size.Z<=0||Get(region,"blend_distance",0.0).AsDouble()<0)errors.Add("A weather region has invalid shape or dimensions.");if(shape=="Polygon"&&(polygon.Length<3||Geometry2D.TriangulatePolygon(polygon).Length==0))errors.Add("Polygon weather regions need a closed simple outline.");}
        if(I(source,"weather_transition_curve") is <0 or >3)errors.Add("Weather transition curve is invalid.");
        foreach(var value in schedule)
        {
            using var entry=value.AsGodotDictionary();
            double time=Get(entry,"time",0.0).AsDouble(),duration=Get(entry,"duration",0.0).AsDouble(),intensity=Get(entry,"intensity",1.0).AsDouble();
            if(!double.IsFinite(time)||!double.IsFinite(duration)||duration<=0||!double.IsFinite(intensity)||intensity is <0 or >1||
                Get(entry,"curve",I(source,"weather_transition_curve")).AsInt32() is <0 or >3||
                !Weather.Contains(Get(entry,"weather",Weather[0]).AsString()))
                errors.Add("Weather schedule entries need valid times, durations, curves, intensity and states.");
        }
        foreach (var value in regions)
        {
            using var region = value.AsGodotDictionary();
            string shape = Get(region, "shape", "Sphere").AsString();
            if(region.TryGetValue("overrides",out var regionalValues))
            {
                using var local=regionalValues.AsGodotDictionary();
                foreach(var (key,min,max) in new[]{("temperature_offset",-100.0,100.0),("humidity_offset",-1.0,1.0),("fog",0.0,1.0),("dust",0.0,1.0)})
                    if(local.TryGetValue(key,out var raw)&&(!double.IsFinite(raw.AsDouble())||raw.AsDouble()<min||raw.AsDouble()>max))
                        errors.Add("Invalid regional climate override: "+key);
                if(local.TryGetValue("precipitation",out var localAmount))
                {
                    var amount=localAmount.AsVector3();
                    if(localAmount.VariantType!=Variant.Type.Vector3||!amount.IsFinite()||amount.X is <0 or >1||amount.Y is <0 or >1||amount.Z is <0 or >1)
                        errors.Add("Regional precipitation must contain normalized rain, snow and hail components.");
                }
            }
            if (shape is "PaintedMask" or "CustomVolume" &&
                !EnvironmentClimateRegion.ValidCoverage(shape, Get(region, "coverage_side", 5).AsInt32(),
                    Get(region, "coverage_values", Array.Empty<float>()).AsFloat32Array()))
                errors.Add("Painted weather masks and custom volumes require a finite normalized 2–16 scalar grid.");
            if(Get(region,"region_motion_enabled",false).AsBool())
            {
                var motion=Get(region,"region_motion_offset",Vector3.Zero).AsVector3();
                double start=Get(region,"region_motion_start",0.0).AsDouble(),end=Get(region,"region_motion_end",1.0).AsDouble();
                if(!motion.IsFinite()||!double.IsFinite(start)||!double.IsFinite(end)||start<0||end<=start||end>100000)
                    errors.Add("Weather region motion requires finite travel and an increasing scene-time interval.");
            }
            double shelter = Get(region, "precipitation_shelter", 0.0).AsDouble();
            if (!double.IsFinite(shelter) || shelter is < 0 or > 1 || shelter > 0 && Get(region, "shape", "Sphere").AsString() != "Box")
                errors.Add("Precipitation shelter requires a box region and strength from 0 to 1.");
            if (Get(region, "shelter_motion_enabled", false).AsBool())
            {
                double start = Get(region, "shelter_motion_start", 0.0).AsDouble(), end = Get(region, "shelter_motion_end", 1.0).AsDouble();
                if (!Get(region, "shelter_motion_offset", Vector3.Zero).AsVector3().IsFinite() ||
                    !double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end <= start || end > 100000 ||
                    Get(region, "shape", "Sphere").AsString() != "Box")
                    errors.Add("Moving precipitation shelters require a box, finite travel and an increasing scene-time interval.");
            }
            double windBlock = Get(region, "wind_block", 0.0).AsDouble();
            double wake = Get(region, "wind_wake_length", 30.0).AsDouble();
            if (!double.IsFinite(windBlock) || windBlock is < 0 or > 1 || windBlock > 0 &&
                (Get(region, "shape", "Sphere").AsString() != "Box" || !double.IsFinite(wake) || wake is < .1 or > 1000))
                errors.Add("Wind shelter requires a box region, strength from 0 to 1, and a wake length from 0.1 to 1,000 m.");
        }
        foreach(string field in new[]{"rain_drop_size","rain_fall_speed","snow_flake_size","snow_fall_speed","hail_pellet_size","hail_fall_speed","dust_particle_size"})
            if(!double.IsFinite(D(source,field))||D(source,field) is < .1 or >4)errors.Add("Invalid precipitation size or speed: "+field);
        foreach(string field in new[]{"rain_wind_influence","snow_wind_influence","hail_wind_influence"})
            if(!double.IsFinite(D(source,field))||D(source,field) is < 0 or >2)errors.Add("Invalid precipitation wind influence: "+field);
        if(!double.IsFinite(D(source,"snow_flutter"))||D(source,"snow_flutter") is <0 or >4 ||
            !double.IsFinite(D(source,"precipitation_density"))||D(source,"precipitation_density") is <.1 or >1 ||
            I(source,"precipitation_path_samples") is <1 or >4)errors.Add("Invalid precipitation quality settings.");
        var custom = source.Get("custom_precipitation").AsVector3();
        if (!custom.IsFinite() || custom.X is < 0 or > 1 || custom.Y is < 0 or > 1 || custom.Z is < 0 or > 1)
            errors.Add("Custom precipitation components must be between zero and one.");
        foreach (string field in new[]{"custom_fog","custom_dust","custom_storm","terrain_season_strength","water_weather_strength","material_weather_influence","surface_solar_melt_influence","surface_rain_melt_influence"})
            if (!double.IsFinite(D(source,field)) || D(source,field) is < 0 or > 1) errors.Add("Environmental effect strength must be between zero and one: "+field);
        if(!double.IsFinite(D(source,"water_freezing_temperature")) || D(source,"water_freezing_temperature") is < -20 or > 10)
            errors.Add("Water freezing temperature must be between -20 and 10 °C.");
        if (!double.IsFinite(D(source,"wind_turbulence")) || D(source,"wind_turbulence") is < 0 or > 50 ||
            !double.IsFinite(D(source,"wind_turbulence_scale")) || D(source,"wind_turbulence_scale") is < .1 or > 10000)
            errors.Add("Global turbulence strength or scale is outside its supported range.");
        foreach (var value in regions)
        {
            using var region = value.AsGodotDictionary();
            int mode = Get(region,"wind_field_mode",0).AsInt32();
            if (mode == 0) continue;
            double speed = Get(region,"wind_field_speed",10.0).AsDouble();
            double period = Get(region,"wind_field_period",5.0).AsDouble();
            double scale = Get(region,"wind_field_scale",10.0).AsDouble();
            if (mode is < 1 or > 7 || !double.IsFinite(speed) || speed is < 0 or > 250 ||
                !double.IsFinite(period) || period is < .05 or > 3600 ||
                !double.IsFinite(scale) || scale is < .1 or > 10000 ||
                !Get(region,"wind_field_direction",Vector3.Right).AsVector3().IsFinite())
                errors.Add("A local wind field has invalid mode, strength, direction, period or scale.");
            if (mode == 7)
            {
                int side = Get(region,"wind_field_grid_side",3).AsInt32();
                var paint = Get(region,"wind_field_grid",Array.Empty<Vector3>()).AsVector3Array();
                if (side is < 2 or > 16 || paint.Length != side * side || paint.Any(v => !v.IsFinite() || v.Length() > 1.001f))
                    errors.Add("Painted wind fields require a finite 2–16 square vector grid with normalized values.");
            }
        }
        Color flash = source.Get("lightning_color").AsColor();
        double thunderDelay = D(source, "thunder_delay"), thunderGain = D(source, "thunder_gain");
        double lightningHeight = D(source, "lightning_height"), lightningSpread = D(source, "lightning_spread");
        if (D(source, "lightning_interval") is < 1 or > 120 || D(source, "lightning_duration") is < .06 or > 1.5 ||
            D(source, "lightning_intensity") is < 0 or > 12 ||
            !double.IsFinite(lightningHeight) || !double.IsFinite(lightningSpread) ||
            lightningHeight is < 3 or > 300 || lightningSpread is < 0 or > 300 ||
            !double.IsFinite(thunderDelay) || thunderDelay is < 0 or > 30 ||
            !double.IsFinite(thunderGain) || thunderGain is < -60 or > 12 ||
            !float.IsFinite(flash.R) || !float.IsFinite(flash.G) || !float.IsFinite(flash.B))
            errors.Add("Lightning settings are outside their supported ranges.");
        if (!double.IsFinite(D(source,"snow_shell_thickness")) || D(source,"snow_shell_thickness") is < 0 or > .5) errors.Add("Snow shell thickness must be between 0 and 0.5 m.");
        if (!double.IsFinite(D(source,"puddle_runoff_influence")) || D(source,"puddle_runoff_influence") is < 0 or > 1) errors.Add("Puddle runoff influence must be between zero and one.");
        if (!double.IsFinite(D(source,"surface_evaporation_influence")) || D(source,"surface_evaporation_influence") is < 0 or > 1) errors.Add("Weather-driven evaporation influence must be between zero and one.");
        double snowLine = D(source, "snow_line_temperature"), sleet = D(source, "sleet_range");
        if (!double.IsFinite(snowLine) || !double.IsFinite(sleet) || snowLine is < -10 or > 10 || sleet is < .1 or > 12)
            errors.Add("Temperature-driven precipitation uses an invalid snow line or sleet range.");
        if (!double.IsFinite(D(source, "puddle_fill_rate")) || D(source, "puddle_fill_rate") is < 0 or > 5 ||
            !double.IsFinite(D(source, "puddle_drain_rate")) || D(source, "puddle_drain_rate") is < 0 or > 5 ||
            !double.IsFinite(D(source, "puddle_maximum_depth")) || D(source, "puddle_maximum_depth") is < .01 or > 2)
            errors.Add("Rain puddle settings are outside their supported ranges.");
        foreach (var (field, maximum) in new[] { ("hail_impact_strength",1),("dust_particle_density",1),("dust_wind_influence",2),("rain_splash_strength", 1), ("ground_initial_wetness", 1), ("ground_wetting_rate", 5),
            ("ground_drying_rate", 5), ("ground_wet_darkening", 1), ("ground_wet_roughness", 1),
            ("ground_initial_snow", 1), ("ground_snowfall_rate", 5), ("ground_melt_rate", 5), ("ground_snow_roughness", 1) })
        {
            double value = D(source, field);
            if (!double.IsFinite(value) || value < 0 || value > maximum)
            {
                errors.Add("Ground wetness and snow settings are outside their supported ranges.");
                break;
            }
        }
        foreach (var (field, minimum, maximum) in new[] { ("star_brightness", 0.0, 4.0), ("star_density", 0, 1),
            ("moon_azimuth", -180, 180), ("moon_elevation", -89, 89), ("moon_phase", 0, 1),
            ("moon_size", .1, 12), ("moonlight_energy", 0, 1), ("foliage_wind_strength", 0, 4), ("terrain_wind_influence", 0, 1), ("building_wind_influence", 0, 1), ("forest_wind_influence", 0, 1) })
        {
            double value = D(source, field);
            if (double.IsFinite(value) && value >= minimum && value <= maximum) continue;
            errors.Add("Night sky or foliage settings are outside their supported ranges.");
            break;
        }
        return errors.ToArray();
    }
    public Settings evaluate(Resource source, Vector3 position, double sceneTime, double altitude, Settings overrides) =>
        source is EnvironmentClimate climate ? Evaluate(climate, position, sceneTime, altitude, overrides) : new Settings();

    internal Settings Evaluate(EnvironmentClimate source, Vector3 position, double sceneTime, double altitude, Settings overrides)
    {
        double clock = source.time_of_day;
        int timeMode = source.time_mode;
        if (timeMode != 0 && !source.time_paused)
            clock = Mod(source.start_time + sceneTime / Math.Max(.1, source.day_length_seconds) * 24 * source.time_speed, 24);
        if (timeMode == 0) clock = Mod(clock, 24);
        double timeOverride = Get(overrides, "climate_time", -1.0).AsDouble();
        if (timeOverride >= 0) clock = Mod(timeOverride, 24);

        double date = Get(overrides, "climate_date", 0.0).AsDouble();
        if (!double.IsFinite(date) || date is < 1 or > 366) date = source.date_day;
        if (source.calendar_advances_with_time && timeMode != 0 && !source.time_paused && Get(overrides, "climate_date", 0.0).AsDouble() <= 0)
            date = 1 + Mod(date - 1 + sceneTime / Math.Max(.1, source.day_length_seconds) * source.time_speed, 365.25);
        double dayPhase = clock / 24, sunAngle = (dayPhase - .5) * Math.Tau;
        double latitude = Mathf.DegToRad(source.latitude);
        double declination = Math.Sin((date - 80) / 365.25 * Math.Tau) * Mathf.DegToRad(23.44);
        double sunElevation = Math.Asin(Math.Clamp(Math.Sin(latitude) * Math.Sin(declination) +
            Math.Cos(latitude) * Math.Cos(declination) * Math.Cos(sunAngle), -1, 1));
        var sunDirection = SolarDirection(sunAngle, latitude, declination, sunElevation);
        if (double.IsFinite(source.north_orientation))
            sunDirection = sunDirection.Rotated(Vector3.Up, -Mathf.DegToRad((float)source.north_orientation));
        if (source.manual_sun_enabled)
        {
            double azimuth = Mathf.DegToRad(source.sun_azimuth);
            sunElevation = Mathf.DegToRad(Math.Clamp(source.sun_elevation, -90, 90));
            double horizontal = Math.Cos(sunElevation);
            sunDirection = new Vector3((float)(Math.Sin(azimuth) * horizontal), (float)Math.Sin(sunElevation), (float)(-Math.Cos(azimuth) * horizontal));
        }
        double height = double.IsNaN(altitude) ? position.Y : altitude;
        int authoredSeason = Get(overrides, "climate_season", 0).AsInt32();
        double seasonPhase = source.seasons_follow_calendar
            ? CalendarSeason(date, latitude) : Mod(Math.Clamp(source.season,0,3)+Math.Clamp(source.season_progress,0,1),4);
        if (!source.seasons_follow_calendar && source.season_year_length_seconds > 0 && !source.time_paused)
            seasonPhase = Mod(seasonPhase+sceneTime/source.season_year_length_seconds*4,4);
        if (authoredSeason is > 0 and <= 4) seasonPhase = authoredSeason - 1;
        double phaseOverride = Get(overrides,"climate_season_phase",-1.0).AsDouble();
        if(double.IsFinite(phaseOverride)&&phaseOverride>=0)seasonPhase=Mod(phaseOverride,4);
        int season = (int)seasonPhase;
        double transition = Math.Clamp(source.season_transition_fraction,.01,1);
        double seasonBlend = Math.Clamp((seasonPhase-season-(1-transition))/transition,0,1);
        // Preserve the original linear calendar progression by default. An
        // authored shorter transition holds the season before blending.
        if(transition<1)seasonBlend=Mathf.SmoothStep(0.0,1.0,seasonBlend);
        double appearancePhase=season+seasonBlend;
        double Profile(Vector4 profile)=>Mathf.Lerp((double)profile[season],profile[(season+1)%4],seasonBlend);
        double thermalOffset = Profile(source.season_temperature_profile);
        double temperature = source.temperature + thermalOffset - height * source.altitude_temperature_lapse +
            Get(overrides, "climate_temperature_offset", 0.0).AsDouble();

        int weatherOverride = Get(overrides, "climate_weather", 0).AsInt32() - 1;
        int selected = weatherOverride >= 0 ? weatherOverride : source.weather;
        double intensityOverride = Get(overrides, "climate_intensity", -1.0).AsDouble();
        double intensity = intensityOverride >= 0 ? intensityOverride : source.weather_intensity;
        using var rain = weatherOverride < 0 ? BaseWeather(source, intensity) : ScaledWeather(source, selected, intensity);
        var directionOverride=Get(overrides,"climate_wind_direction",Vector3.Zero).AsVector3();
        var wind=directionOverride.IsFinite()&&!directionOverride.IsZeroApprox()
            ?directionOverride.Normalized():source.wind_direction.Normalized();
        double speed = Override("climate_wind_speed", source.wind_speed, 250);
        double gust = Override("climate_gust", source.gust_strength, 1);
        double humidity = Override("climate_humidity", Math.Clamp(source.humidity+Profile(source.season_humidity_profile),0,1), 1);
        double Override(string key, double fallback, double maximum)
        {
            double value = Get(overrides, key, -1.0).AsDouble();
            return double.IsFinite(value) && value >= 0 ? Math.Clamp(value, 0, maximum) : fallback;
        }
        var windAdd = Get(overrides, "climate_wind_add", Vector3.Zero).AsVector3();
        var state = new Settings
        {
            ["time_of_day"] = clock,
            ["day_phase"] = dayPhase,
            ["date_day"] = date,
            ["sun_elevation"] = sunElevation,
            ["sun_direction"] = sunDirection,
            ["sunlight_energy"] = Math.Clamp(Math.Sin(sunElevation) * 1.3, 0, 1.3),
            ["temperature"] = temperature,
            ["season"] = Seasons[season],
            ["season_index"] = season,
            ["season_phase"] = appearancePhase,
            ["season_progress"] = seasonPhase-season,
            ["humidity"] = humidity,
            ["cloud_coverage"] = rain["cloud_coverage"],
            ["weather"] = rain["weather"],
            ["weather_intensity"] = rain["weather_intensity"],
            ["precipitation"] = rain["precipitation"],
            ["rain"] = rain["rain"],
            ["snow"] = rain["snow"],
            ["hail"] = rain["hail"],
            ["storm"] = rain["storm"],
            ["fog"] = rain["fog"],
            ["dust"] = rain["dust"],
            ["wind_velocity"] = wind * (float)speed + windAdd,
            ["gust_strength"] = gust,
            ["visibility"] = source.visibility
        };
        state["precipitation_time"] = sceneTime;
        state["precipitation_seed"] = source.weather_seed;
        state["precipitation_regions"] = source.regions;
        state["precipitation_geometry_occlusion"] = source.precipitation_geometry_occlusion;
        state["rain_splash_strength"] = source.rain_splash_strength;
        if (source.ground_wetness_enabled || source.ground_snow_enabled ||
            source.puddles_enabled || source.foliage_follows_wind || source.water_follows_weather)
            state["climate_overrides"] = overrides;
        if (weatherOverride < 0)
        {
            using var weather = source.procedural_weather ? ProceduralState(source, sceneTime)
                : source.schedule_enabled && source.schedule.Count > 0 ? ScheduledState(source, sceneTime) : null;
            if (weather != null) BlendAtmosphere(state, weather, 1);
        }
        double cloudOverride = Get(overrides, "climate_clouds", -1.0).AsDouble();
        double frequency = Math.Tau / Math.Max(.05, source.gust_period);
        double offset = (source.weather_seed % 997) * .013;
        double phase = sceneTime * frequency + offset;
        state["wind_velocity"] = wind * (float)(speed * (1 + gust * .5 * (Math.Sin(phase) + 1))) + windAdd;
        double travel = speed * ((1 + gust * .5) * sceneTime + gust * .5 * (Math.Cos(offset) - Math.Cos(phase)) / frequency);
        state["precipitation_wind_travel"] = wind * (float)travel + windAdd * (float)sceneTime;
        state["precipitation_global_wind"] = state["wind_velocity"];
        state["precipitation_global_humidity"] = humidity;
        state["precipitation_gust_period"] = source.gust_period;
        state["precipitation_global_travel"] = state["precipitation_wind_travel"];
        var turbulence = EnvironmentWindField.Turbulence(position, sceneTime, (float)source.wind_turbulence,
            (float)source.gust_period, (float)source.wind_turbulence_scale, source.weather_seed);
        state["wind_velocity"] = state["wind_velocity"].AsVector3() + turbulence.Velocity;
        state["precipitation_wind_travel"] = state["precipitation_wind_travel"].AsVector3() + turbulence.Travel;
        if (intensityOverride >= 0 && weatherOverride < 0)
        {
            // Scale the blended state, not the dominant discrete weather label.
            // Otherwise authored intensity keys destroy smooth transitions.
            double original = state["weather_intensity"].AsDouble();
            if (original > 1e-8)
            {
                double ratio = Math.Clamp(intensity, 0, 1) / original;
                foreach (string key in new[] {"rain","snow","hail","storm","fog","dust","precipitation"})
                    state[key] = Math.Clamp(state[key].AsDouble() * ratio, 0, 1);
            }
            state["weather_intensity"] = Math.Clamp(intensity, 0, 1);
        }
        // An explicitly authored weather type or intensity takes precedence
        // over seasonal automatic modulation. Regions can override it later.
        if(weatherOverride<0&&intensityOverride<0)
        {
            double multiplier=Math.Clamp(Profile(source.season_precipitation_profile),0,4);
            if(multiplier!=1)
            {
                foreach(string key in new[]{"rain","snow","hail","precipitation"})
                    state[key]=Math.Clamp(state[key].AsDouble()*multiplier,0,1);
            }
        }
        if (cloudOverride >= 0) state["cloud_coverage"] = Math.Clamp(cloudOverride, 0, 1);
        double fogOverride=Get(overrides,"climate_fog",-1.0).AsDouble();
        if(double.IsFinite(fogOverride)&&fogOverride>=0)state["fog"]=Math.Clamp(fogOverride,0,1);
        if (source.surface_solar_melt_influence > 0)
        {
            // Keep the pre-region coefficients separate from camera-local sky state.
            state["precipitation_global_solar"] = Math.Clamp(state["sunlight_energy"].AsDouble() / 1.3 * Override("climate_sun_energy", 1, 8), 0, 1) * Math.Exp(-Math.Clamp(source.atmospheric_extinction,0,1)*4);
            state["precipitation_global_atmosphere"] = new Vector3(state["cloud_coverage"].AsSingle(), state["fog"].AsSingle(), state["dust"].AsSingle());
        }
        state["precipitation_global_dust"]=state["dust"];
        state["precipitation_base"] = new Vector4(state["rain"].AsSingle(), state["snow"].AsSingle(), state["hail"].AsSingle(),
            (float)(state["temperature"].AsDouble() + height * source.altitude_temperature_lapse));
        foreach(var region in source.regions.OrderBy(region=>Get(region,"priority",0).AsInt32()).ThenBy(region=>Get(region,"id", "").AsString(),StringComparer.Ordinal))
        {double weight=Get(region,"enabled",true).AsBool()?EnvironmentClimateRegion.Read(region).Weight(position,sceneTime):0;if(weight<=0)continue;using var local=Get(region,"overrides",new Settings()).AsGodotDictionary();foreach(string key in new[]{"temperature","humidity","visibility","gust_strength"})if(local.TryGetValue(key,out var value))state[key]=Mathf.Lerp(state[key].AsDouble(),value.AsDouble(),weight);if(local.TryGetValue("wind_velocity",out var velocity))
            {
                var localWind = velocity.AsVector3();
                state["wind_velocity"] = state["wind_velocity"].AsVector3().Lerp(localWind, (float)weight);
                state["precipitation_wind_travel"] = state["precipitation_wind_travel"].AsVector3().Lerp(localWind * (float)sceneTime, (float)weight);
            }
            if (Get(region,"wind_field_mode",0).AsInt32() > 0)
            {
                var field = EnvironmentWindField.Read(region).At(position, sceneTime);
                state["wind_velocity"] = state["wind_velocity"].AsVector3() + field.Velocity * (float)weight;
                state["precipitation_wind_travel"] = state["precipitation_wind_travel"].AsVector3() + field.Travel * (float)weight;
            }
            int index = local.TryGetValue("weather",out var weather) ? Array.IndexOf(Weather,weather.AsString()) : -1;
            if(index>=0)
            {
                using var target = ScaledWeather(source, index, Get(local, "weather_intensity", 1.0).AsDouble());
                BlendAtmosphere(state, target, weight);
                if (weight > .01 && index == 3) state["storm_center"] = EnvironmentClimateRegion.Read(region).CenterAt(sceneTime);
            }
            else if(local.TryGetValue("weather_intensity", out var inheritedIntensity))
            {
                double multiplier = Mathf.Lerp(1, Math.Clamp(inheritedIntensity.AsDouble(),0,1), weight);
                foreach (string key in WeatherAmounts) state[key] = state[key].AsDouble() * multiplier;
                state["weather_intensity"] = state["weather_intensity"].AsDouble() * multiplier;
            }
            state["temperature"]=state["temperature"].AsDouble()+Get(local,"temperature_offset",0.0).AsDouble()*weight;
            state["humidity"]=Math.Clamp(state["humidity"].AsDouble()+Get(local,"humidity_offset",0.0).AsDouble()*weight,0,1);
            foreach(string key in new[]{"cloud_coverage","fog","dust"})
                if(local.TryGetValue(key,out var localValue))
                    state[key]=Mathf.Lerp(state[key].AsDouble(),Math.Clamp(localValue.AsDouble(),0,1),weight);
            if(local.TryGetValue("precipitation",out var explicitAmount)&&explicitAmount.VariantType==Variant.Type.Vector3)
            {
                var amount=explicitAmount.AsVector3().Clamp(Vector3.Zero,Vector3.One);
                state["rain"]=Mathf.Lerp(state["rain"].AsDouble(),amount.X,weight);
                state["snow"]=Mathf.Lerp(state["snow"].AsDouble(),amount.Y,weight);
                state["hail"]=Mathf.Lerp(state["hail"].AsDouble(),amount.Z,weight);
                state["precipitation"]=Math.Clamp(state["rain"].AsDouble()+state["snow"].AsDouble()+state["hail"].AsDouble(),0,1);
                if(weight>=.5)state["weather"]="Custom";
            }
        }
        ApplyWindShelters(source, position, state, sceneTime);
        ApplyTemperaturePrecipitation(source, state);
        double cloud = Math.Clamp(state["cloud_coverage"].AsDouble(), 0, 1);
        double dust = Math.Clamp(state["dust"].AsDouble(), 0, 1);
        double fog = Math.Clamp(state["fog"].AsDouble(), 0, 1);
        double visibility = Math.Max(1, state["visibility"].AsDouble());
        double haze = Math.Max(0, Math.Log(50) / visibility - Math.Log(50) / 10000) + Math.Clamp(source.atmospheric_extinction,0,1);
        double transmission = DirectTransmission(cloud, fog, dust) * Math.Exp(-Math.Clamp(source.atmospheric_extinction,0,1)*4);
        state["direct_sun_transmission"] = transmission;
        state["sunlight_energy"] = state["sunlight_energy"].AsDouble() * transmission * Override("climate_sun_energy", 1, 8);
        state["sunlight_tint"] = Get(overrides, "climate_sun_tint", Colors.White).AsColor();
        state["climate_moon_energy"] = Override("climate_moon_energy", 1, 8);
        state["weather_fog_density"] = Math.Clamp(haze + .035 * (fog + .12 * state["rain"].AsDouble() + .65 * dust)
            + Override("climate_haze", 0, 1), 0, 1);
        EnvironmentCelestialSky.Evaluate(source, state);
        EvaluateLightning(source, state, sceneTime);
        return state;
    }

    internal static double DirectTransmission(double cloud, double fog, double dust)
    {
        cloud = Math.Clamp(cloud, 0, 1); fog = Math.Clamp(fog, 0, 1); dust = Math.Clamp(dust, 0, 1);
        return Math.Clamp((1 - .78 * cloud * cloud) * (1 - .65 * dust) * (1 - .35 * fog), 0, 1);
    }

    private static void ApplyWindShelters(EnvironmentClimate source, Vector3 position, Settings state, double time)
    {
        if (source.regions.Count == 0 || !position.IsFinite()) return;
        var velocity = state["wind_velocity"].AsVector3();
        if (!velocity.IsFinite()) return;
        var wake = new EnvironmentWindWake(velocity);
        foreach (var region in source.regions)
        {
            if (!Get(region, "enabled", true).AsBool() || Get(region, "shape", "").AsString() != "Box") continue;
            float strength = Get(region, "wind_block", 0f).AsSingle();
            if (!(strength > 0)) continue;
            var half = Get(region, "size", Vector3.Zero).AsVector3().Abs() * .5f;
            var offset = position - EnvironmentClimateRegion.Read(region).CenterAt(time);
            wake.Consider(offset, half, strength, Get(region, "wind_wake_length", 30f).AsSingle());
        }
        state["wind_velocity"] = wake.Shape(velocity);
        state["precipitation_wind_travel"] = wake.Shape(state["precipitation_wind_travel"].AsVector3());
    }
}
