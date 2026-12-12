using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class EnvironmentClimate : Resource
{
    [Export(PropertyHint.Enum, "Manual,Scene timeline,Automatic")] public int time_mode { get; set; } = 1;
    [Export(PropertyHint.Range, "0.,24.,.01")] public double time_of_day { get; set; } = 9.0;
    [Export(PropertyHint.Range, ".1,86400.,.1")] public double day_length_seconds { get; set; } = 600.0;
    [Export] public double time_speed { get; set; } = 1.0;
    [Export] public double start_time { get; set; } = 8.0;
    [Export] public bool time_paused { get; set; } = false;
    [Export] public double latitude { get; set; } = 45.0;
    [Export(PropertyHint.Range,"-180,180,.1")] public double north_orientation { get; set; }
    [Export(PropertyHint.Range,"0,12,.01")] public double sun_disk_diameter { get; set; }
    [Export(PropertyHint.Range,"0,8,.01")] public double sun_disk_brightness { get; set; } = 1;
    [Export] public Color sun_disk_color { get; set; } = new(1f,.89f,.7f);
    [Export] public int date_day { get; set; } = 172;
    [Export(PropertyHint.Enum, "Spring,Summer,Autumn,Winter")] public int season { get; set; } = 1;
    [Export] public bool seasons_follow_calendar { get; set; }
    [Export(PropertyHint.Range,"0,1,.001")] public double season_progress { get; set; }
    // Zero preserves the authored/static or calendar-linked behavior.
    [Export(PropertyHint.Range,"0,1000000,.1")] public double season_year_length_seconds { get; set; }
    [Export(PropertyHint.Range,".01,1,.01")] public double season_transition_fraction { get; set; } = 1;
    [Export] public Vector4 season_temperature_profile { get; set; } = new(4,10,-1,-12);
    [Export] public Vector4 season_humidity_profile { get; set; } = Vector4.Zero;
    [Export] public Vector4 season_precipitation_profile { get; set; } = Vector4.One;
    [Export] public bool calendar_advances_with_time { get; set; }
    [Export] public bool manual_sun_enabled { get; set; }
    [Export(PropertyHint.Range, "-180,180,.1")] public double sun_azimuth { get; set; }
    [Export(PropertyHint.Range, "-90,90,.1")] public double sun_elevation { get; set; } = 45;
    [Export] public double temperature { get; set; } = 18.0;
    [Export(PropertyHint.Range, "0.,1.,.001")] public double humidity { get; set; } = .45;
    [Export(PropertyHint.Range, "0.,1.,.001")] public double cloud_coverage { get; set; } = .15;
    // Automatic is the legacy mode: drive procedural skies and protect custom shaders.
    [Export(PropertyHint.Enum,"Automatic,Dynamic procedural,Preserve authored,Compatible custom")] public int sky_control_mode { get; set; }
    [Export] public bool sky_palette_enabled { get; set; }
    [Export] public Color sky_zenith { get; set; } = new(.12f,.2f,.38f);
    [Export] public Color sky_horizon { get; set; } = new(.55f,.68f,.8f);
    [Export] public Color sky_ground { get; set; } = new(.08f,.1f,.14f);
    [Export] public Color sky_ground_horizon { get; set; } = new(.35f,.38f,.4f);
    [Export(PropertyHint.Range,"0,4,.01")] public double sky_brightness { get; set; } = 1;
    [Export] public bool cloud_sky_enabled { get; set; }
    [Export(PropertyHint.Range, ".1,8,.01")] public double cloud_sky_scale { get; set; } = 1;
    [Export(PropertyHint.Range, "0,8,.01")] public double cloud_sky_drift { get; set; } = 1;
    [Export(PropertyHint.Enum, "Clear,Cloudy,Rain,Storm,Snow,Fog,Dust,Hail")] public int weather { get; set; } = 0;
    [Export(PropertyHint.Range, "0.,1.,.001")] public double weather_intensity { get; set; } = 0.0;
    [Export] public Vector3 wind_direction { get; set; } = new Vector3(1.0f,0.0f,0.0f);
    [Export(PropertyHint.Range, "0.,250.,.01")] public double wind_speed { get; set; } = 2.0;
    [Export(PropertyHint.Range, "0,1,.01")] public double terrain_wind_influence { get; set; }
    [Export(PropertyHint.Range, "0,1,.01")] public double building_wind_influence { get; set; }
    [Export(PropertyHint.Range, "0,1,.01")] public double forest_wind_influence { get; set; }
    [Export(PropertyHint.Range, "0.,1.,.001")] public double gust_strength { get; set; } = .15;
    [Export(PropertyHint.Range, ".05,3600.,.05")] public double gust_period { get; set; } = 7.0;
    [Export(PropertyHint.Range, "0,50,.1")] public double wind_turbulence { get; set; }
    [Export(PropertyHint.Range, ".1,10000,.1")] public double wind_turbulence_scale { get; set; } = 15;
    [Export] public double visibility { get; set; } = 10000.0;
    [Export(PropertyHint.Range,"0,1,.0001")] public double atmospheric_extinction { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double atmospheric_tint_strength { get; set; }
    [Export] public Color atmospheric_tint { get; set; } = Colors.White;
    [Export] public double altitude_temperature_lapse { get; set; } = .0065;
    [Export] public bool custom_weather_enabled { get; set; }
    [Export] public Vector3 custom_precipitation { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double custom_fog { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double custom_dust { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double custom_storm { get; set; }
    [Export] public bool schedule_enabled { get; set; } = true;
    [Export] public bool procedural_weather { get; set; } = false;
    [Export] public int weather_seed { get; set; } = 1;
    [Export(PropertyHint.Range, "1.,86400.,1.")] public double weather_interval { get; set; } = 900.0;
    // Zero means fixed duration. Otherwise these two bounds constrain a
    // deterministic, random-access sequence of weather interval lengths.
    [Export(PropertyHint.Range,"0,86400,1")] public double weather_max_interval { get; set; }
    [Export(PropertyHint.Range, "0.,3600.,.1")] public double weather_transition { get; set; } = 120.0;
    [Export(PropertyHint.Enum,"Smooth,Linear,Ease in,Ease out")] public int weather_transition_curve { get; set; }
    [Export(PropertyHint.Range, "0.,1.,.001")] public double storm_probability { get; set; } = .08;
    [Export(PropertyHint.Range, "0.,1.,.001")] public double rain_probability { get; set; } = .3;
    [Export(PropertyHint.Range, "0.,1.,.001")] public double snow_probability { get; set; } = .12;
    [Export(PropertyHint.Range, "0.,1.,.001")] public double hail_probability { get; set; }
    [Export] public bool lightning_enabled { get; set; } = true;
    [Export(PropertyHint.Range, "1.,120.,.1")] public double lightning_interval { get; set; } = 8;
    [Export(PropertyHint.Range, ".06,1.5,.01")] public double lightning_duration { get; set; } = .28;
    [Export(PropertyHint.Range, "0.,12.,.1")] public double lightning_intensity { get; set; } = 3;
    [Export] public Color lightning_color { get; set; } = new(.78f, .87f, 1f);
    [Export] public bool lightning_bolt { get; set; }
    [Export(PropertyHint.Range, "3.,300.,1.")] public double lightning_height { get; set; } = 28;
    [Export(PropertyHint.Range, "0.,300.,1.")] public double lightning_spread { get; set; } = 22;
    [Export] public string thunder_audio { get; set; } = "";
    [Export(PropertyHint.Range, "0,30,.01")] public double thunder_delay { get; set; } = 1.2;
    [Export(PropertyHint.Range, "-60,12,.1")] public double thunder_gain { get; set; } = -12;
    [Export] public bool temperature_precipitation { get; set; }
    [Export] public bool precipitation_geometry_occlusion { get; set; }
    [Export(PropertyHint.Range,".1,4,.05")] public double rain_drop_size { get; set; }=1;
    [Export(PropertyHint.Range,".1,4,.05")] public double rain_fall_speed { get; set; }=1;
    [Export(PropertyHint.Range,"0,2,.05")] public double rain_wind_influence { get; set; }=.35f;
    [Export(PropertyHint.Range,".1,4,.05")] public double snow_flake_size { get; set; }=1;
    [Export(PropertyHint.Range,".1,4,.05")] public double snow_fall_speed { get; set; }=1;
    [Export(PropertyHint.Range,"0,2,.05")] public double snow_wind_influence { get; set; }=.9f;
    [Export(PropertyHint.Range,"0,4,.05")] public double snow_flutter { get; set; }=1;
    [Export(PropertyHint.Range,".1,4,.05")] public double hail_pellet_size { get; set; }=1;
    [Export(PropertyHint.Range,".1,4,.05")] public double hail_fall_speed { get; set; }=1;
    [Export(PropertyHint.Range,"0,2,.05")] public double hail_wind_influence { get; set; }=.22f;
    [Export(PropertyHint.Range,".1,1,.05")] public double precipitation_density { get; set; }=1;
    [Export(PropertyHint.Range,"1,4,1")] public int precipitation_path_samples { get; set; }=1;
    [Export] public bool precipitation_water_impacts { get; set; }
    [Export] public Color rain_particle_color { get; set; } = new(.58f,.74f,.92f,.58f);
    [Export] public Color snow_particle_color { get; set; } = new(.88f,.94f,1,.9f);
    [Export] public Color hail_particle_color { get; set; } = new(.76f,.88f,.98f);
    [Export] public Color dust_particle_color { get; set; } = new(.66f,.49f,.31f,.42f);
    [Export] public bool precipitation_unshaded { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double hail_impact_strength { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double dust_particle_density { get; set; } = .65;
    [Export(PropertyHint.Range,".1,4,.05")] public double dust_particle_size { get; set; } = 1;
    [Export(PropertyHint.Range,"0,2,.05")] public double dust_wind_influence { get; set; } = 1;
    [Export(PropertyHint.Range, "0,1,.01")] public double rain_splash_strength { get; set; }
    [Export] public bool ground_wetness_enabled { get; set; }
    [Export] public bool roof_wetness_enabled { get; set; }
    [Export] public bool asset_wetness_enabled { get; set; }
    [Export] public double ground_initial_wetness { get; set; }
    [Export] public double ground_wetting_rate { get; set; } = .35;
    [Export] public double ground_drying_rate { get; set; } = .12;
    [Export(PropertyHint.Range, "0,1,.01")] public double surface_evaporation_influence { get; set; }
    [Export] public double ground_wet_darkening { get; set; } = .35;
    [Export] public double ground_wet_roughness { get; set; } = .2;
    [Export] public bool puddles_enabled { get; set; }
    [Export] public bool road_puddles_enabled { get; set; }
    [Export] public bool puddle_volume_levels { get; set; } = true;
    [Export(PropertyHint.Range, "0,1,.01")] public double puddle_runoff_influence { get; set; }
    [Export] public double puddle_fill_rate { get; set; } = .65;
    [Export] public double puddle_drain_rate { get; set; } = .20;
    [Export] public double puddle_maximum_depth { get; set; } = .25;
    [Export] public bool ground_snow_enabled { get; set; }
    [Export] public bool roof_snow_enabled { get; set; }
    [Export] public bool asset_snow_enabled { get; set; }
    [Export] public double ground_initial_snow { get; set; }
    [Export] public double ground_snowfall_rate { get; set; } = .4;
    [Export] public double ground_melt_rate { get; set; } = .15;
    [Export(PropertyHint.Range, "0,1,.01")] public double surface_solar_melt_influence { get; set; }
    [Export(PropertyHint.Range, "0,1,.01")] public double surface_rain_melt_influence { get; set; }
    [Export] public Color ground_snow_color { get; set; } = new(.92f, .96f, 1);
    [Export] public double ground_snow_roughness { get; set; } = .85;
    [Export(PropertyHint.Range, "0,.5,.005")] public double snow_shell_thickness { get; set; }
    [Export] public bool night_sky_enabled { get; set; }
    [Export] public bool stars_enabled { get; set; } = true;
    [Export] public bool moon_enabled { get; set; } = true;
    [Export] public int star_seed { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double star_color_variation { get; set; } = 1;
    [Export(PropertyHint.Range,"0,1,.01")] public double star_twinkle { get; set; }
    [Export(PropertyHint.Range,"0,8,.01")] public double moon_brightness { get; set; } = 1;
    [Export] public Color moon_color { get; set; } = new(.77f,.85f,1f);
    [Export] public Color moonlight_color { get; set; } = new(.71f,.8f,1f);
    [Export(PropertyHint.Range, "0,4,.01")] public double star_brightness { get; set; } = 1;
    [Export(PropertyHint.Range, "0,1,.01")] public double star_density { get; set; } = .5;
    [Export(PropertyHint.Range, "-180,180,.1")] public double moon_azimuth { get; set; } = -12;
    [Export(PropertyHint.Range, "-89,89,.1")] public double moon_elevation { get; set; } = 28;
    [Export(PropertyHint.Range, "0,1,.01")] public double moon_phase { get; set; } = .75;
    [Export(PropertyHint.Range, ".1,12,.01")] public double moon_size { get; set; } = 2.2;
    [Export(PropertyHint.Range, "0,1,.01")] public double moonlight_energy { get; set; } = .12;
    [Export] public bool terrain_follows_seasons { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double terrain_season_strength { get; set; } = .7;
    [Export(PropertyHint.Range,"0,1,.01")] public double material_weather_influence { get; set; }
    [Export] public bool water_follows_weather { get; set; }
    [Export(PropertyHint.Range,"0,1,.01")] public double water_weather_strength { get; set; } = 1;
    [Export(PropertyHint.Range,"-20,10,.1")] public double water_freezing_temperature { get; set; }
    [Export] public bool foliage_follows_seasons { get; set; }
    [Export] public bool foliage_follows_wind { get; set; }
    [Export(PropertyHint.Range, "0,4,.01")] public double foliage_wind_strength { get; set; } = 1;
    [Export(PropertyHint.Range, "-10.,10.,.1")] public double snow_line_temperature { get; set; } = 1;
    [Export(PropertyHint.Range, ".1,12.,.1")] public double sleet_range { get; set; } = 3;
    [Export] public Godot.Collections.Array<Settings> schedule { get; set; } = new();
    [Export] public Godot.Collections.Array<Settings> regions { get; set; } = new();
    [Export] public int version { get; set; } = 1;
    [Export] public EnvironmentSurfaceBake? surface_bake { get; set; }
    private readonly EnvironmentClimateOperations _operations = new();
    public static string[] weather_options() => new[] { "Clear", "Cloudy", "Rain", "Storm", "Snow", "Fog", "Dust", "Hail" };
    public static string[] season_options() => new[] { "Spring", "Summer", "Autumn", "Winter" };
    public EnvironmentClimate copy_climate() => (EnvironmentClimate)_operations.copy_climate(this);
    public long signature() => _operations.signature(this);
    public long surface_signature() => _operations.surface_signature(this);
    public string[] validate() => _operations.validate(this);
    public Settings evaluate(Vector3 position, double scene_time) => evaluate(position, scene_time, double.NaN);
    public Settings evaluate(Vector3 position, double scene_time, double altitude)
    {
        using var overrides = new Settings();
        return _operations.Evaluate(this, position, scene_time, altitude, overrides);
    }
    public Settings evaluate(Vector3 position, double scene_time, double altitude, Settings overrides) =>
        _operations.Evaluate(this, position, scene_time, altitude, overrides);
    public Settings apply_environment(Godot.Environment environment, double scene_time) => _operations.apply_environment(this, environment, scene_time, Vector3.Zero, new Settings());
    public Settings apply_environment(Godot.Environment environment, double scene_time, Vector3 position) => _operations.apply_environment(this, environment, scene_time, position, new Settings());
    public Settings apply_environment(Godot.Environment environment, double scene_time, Vector3 position, Settings overrides) => _operations.apply_environment(this, environment, scene_time, position, overrides);
    public Godot.Environment make_environment(double scene_time) => _operations.make_environment(this, scene_time);
    public Settings _procedural_state(double scene_time) => _operations.procedural_state(this, scene_time);
    public Settings _procedural_pick(long slot) => _operations.procedural_pick(this, slot);
    public Settings _scheduled_state(double scene_time) => _operations.scheduled_state(this, scene_time);
    public Settings _weather_value(int index) => _operations.weather_value(this, index);
    public Settings _scaled_weather(int index, double intensity) => _operations.scaled_weather(this, index, intensity);
    public Settings _blend_weather(Settings from, Settings to) => _operations.blend_weather(from, to, 1);
    public Settings _blend_weather(Settings from, Settings to, double weight) => _operations.blend_weather(from, to, weight);
    public double _region_weight(Settings region, Vector3 point) => _operations.region_weight(region, point);
    public static double point_to_segment(Vector2 point, Vector2 a, Vector2 b) => new EnvironmentClimateOperations().point_to_segment(point, a, b);
}
