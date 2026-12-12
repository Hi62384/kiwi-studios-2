using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings=Godot.Collections.Dictionary;

/// <summary>Climate controls and validated undoable edits for the environment workspace.</summary>
public partial class EnvironmentClimateInspector : RefCounted
{
    private readonly EnvironmentClimateOperations _climate=new();
    private static readonly string[] Weather={"Clear","Cloudy","Rain","Storm","Snow","Fog","Dust","Hail"};
    private static readonly string[] Seasons={"Spring","Summer","Autumn","Winter"};
    private static Resource Source(Resource document)=>document.Get("climate").As<Resource>()??new EnvironmentClimate();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private void Edit(Control owner,Resource document,string label,Action<Resource> edit)
    {
        if(!GodotObject.IsInstanceValid(owner)||!owner.IsInsideTree())return;
        var session=owner.Get("session").As<RefCounted>();
        if(session.Get("document").As<Resource>()!=document)return;
        var next=_climate.copy_climate(Source(document));edit(next);
        CommitClimate(owner,document,label,next);
    }
    private void CommitClimate(Control owner,Resource document,string label,Resource next)
    {
        if(!GodotObject.IsInstanceValid(owner)||!owner.IsInsideTree())return;
        var session=owner.Get("session").As<RefCounted>();
        if(session.Get("document").As<Resource>()!=document)return;
        var errors=_climate.validate(next);
        if(errors.Length>0){owner.Get("status").As<Label>().Text=errors[0];return;}
        session.Call("begin");document.Set("climate",next);session.Call("commit",label);owner.Get("canvas").As<Control>().Call("request_sync");
    }
    private static void Heading(Node parent,string title){var text=new Label {Text=title};text.AddThemeColorOverride("font_color",new Color("7edbc4"));parent.AddChild(text);}
    private static void Number(Node parent,string title,double value,double low,double high,double step,Action<double> write)
    {
        var row=new HBoxContainer();parent.AddChild(row);row.AddChild(new Label {Text=title,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});
        var input=new DragNumber();input.MinValue=low;input.MaxValue=high;input.Step=step;input.CustomMinimumSize=new Vector2(85,0);input.SetValueNoSignal(value);row.AddChild(input);input.ValueChanged+=write.Invoke;input.Connect("drag_committed",Callable.From<double>(write));
    }
    private static void Choice(Node parent,string[] options,int selected,Action<int> write)
    {var choice=new OptionButton();parent.AddChild(choice);foreach(string label in options)choice.AddItem(label);choice.Select(selected);choice.ItemSelected+=index=>write((int)index);}
    private static void Toggle(Node parent,string title,bool enabled,Action<bool> write)
    {var button=new CheckButton {Text=title,ButtonPressed=enabled};parent.AddChild(button);button.Toggled+=value=>write(value);}
    private void Fields(Control owner,Resource document,Resource source,Node parent,(string Title,string Key,double Low,double High,double Step)[] specs,string prefix="Change ")
    {foreach(var spec in specs)Number(parent,spec.Title,source.Get(spec.Key).AsDouble(),spec.Low,spec.High,spec.Step,value=>Edit(owner,document,prefix+spec.Title.ToLowerInvariant(),next=>next.Set(spec.Key,spec.Key is "date_day" or "weather_seed" or "star_seed"?Variant.From((long)value):Variant.From(value))));}
    public void properties(Control owner)
    {
        var document=owner.Get("session").As<RefCounted>().Get("document").As<Resource>();var source=Source(document);var parent=owner.Get("properties").As<VBoxContainer>();
        Heading(parent,"Diagnostics");
        var inspect = new Button { Text = "Inspect weather fields…" };
        parent.AddChild(inspect);
        inspect.Pressed += () => EnvironmentClimateDiagnostics.Open(owner, document);
        Heading(parent,"Presets");
        Choice(parent, EnvironmentClimatePresets.WeatherNames, 0, index => { if(index>0)Edit(owner,document,"Apply weather preset",next=>EnvironmentClimatePresets.Weather((EnvironmentClimate)next,index)); });
        Choice(parent, EnvironmentClimatePresets.SkyNames, 0, index => { if(index>0)Edit(owner,document,"Apply sky preset",next=>EnvironmentClimatePresets.Sky((EnvironmentClimate)next,index)); });
        Choice(parent, EnvironmentClimatePresets.SeasonNames, 0, index => { if(index>0)Edit(owner,document,"Apply seasonal preset",next=>EnvironmentClimatePresets.Season((EnvironmentClimate)next,index)); });
        PresetLibrary(owner,document,parent);
        Heading(parent,"Climate and time");Choice(parent,new[]{"Manual time","Follow scene timeline","Automatic day cycle"},source.Get("time_mode").AsInt32(),value=>Edit(owner,document,"Change environment clock",next=>next.Set("time_mode",value)));
        Fields(owner,document,source,parent,new[]{("Time of day (hours)","time_of_day",0.0,23.99,.05),("Day length (seconds)","day_length_seconds",.1,86400.0,1.0),("Start time","start_time",0.0,23.99,.05),("Time speed","time_speed",0.0,100.0,.01),("Latitude","latitude",-90.0,90.0,.1),("Date (day of year)","date_day",1.0,366.0,1.0)});
        Fields(owner,document,source,parent,new[]{("Geographic north azimuth","north_orientation",-180.0,180.0,.1),
            ("Sun disk diameter (°; 0 = default)","sun_disk_diameter",0.0,12.0,.01),
            ("Sun disk brightness","sun_disk_brightness",0.0,8.0,.01)});
        ColorField("Sun disk color","sun_disk_color");
        Toggle(parent,"Pause time",source.Get("time_paused").AsBool(),value=>Edit(owner,document,"Pause environment time",next=>next.Set("time_paused",value)));
        Toggle(parent, "Advance calendar with time", source.Get("calendar_advances_with_time").AsBool(),
            value => Edit(owner, document, "Change calendar progression", next => next.Set("calendar_advances_with_time", value)));
        Toggle(parent, "Manual sun direction", source.Get("manual_sun_enabled").AsBool(),
            value => Edit(owner, document, "Change sun mode", next => next.Set("manual_sun_enabled", value)));
        if (source.Get("manual_sun_enabled").AsBool())
            Fields(owner, document, source, parent, new[] { ("Sun azimuth", "sun_azimuth", -180.0, 180.0, .1), ("Sun elevation", "sun_elevation", -90.0, 90.0, .1) });
        bool calendar = source.Get("seasons_follow_calendar").AsBool();
        Toggle(parent, "Seasons follow the calendar", calendar,
            value => Edit(owner, document, "Change season calendar", next => next.Set("seasons_follow_calendar", value)));
        if (!calendar)
        {
            Choice(parent,Seasons,source.Get("season").AsInt32(),value=>Edit(owner,document,"Change season",next=>next.Set("season",value)));
            Fields(owner,document,source,parent,new[]{("Season progress","season_progress",0.0,1.0,.01),
                ("Year length (s; 0 = static)","season_year_length_seconds",0.0,1000000.0,.1)});
        }
        Fields(owner,document,source,parent,new[]{("Season transition fraction","season_transition_fraction",.01,1.0,.01)});
        var profiles=new Button{Text="Edit seasonal climate profiles…"};parent.AddChild(profiles);
        profiles.Pressed+=()=>
        {
            var dialog=new AcceptDialog{Title="Seasonal climate profiles",OkButtonText="Close"};owner.AddChild(dialog);
            var panel=new VBoxContainer{CustomMinimumSize=new Vector2(420,0)};dialog.AddChild(panel);
            for(int index=0;index<4;index++)
            {
                int axis=index;
                Heading(panel,Seasons[index]);
                foreach(var (key,label,min,max) in new[]{("season_temperature_profile","Temperature offset (°C)",-100.0,100.0),
                    ("season_humidity_profile","Humidity offset",-1.0,1.0),("season_precipitation_profile","Precipitation multiplier",0.0,4.0)})
                    Number(panel,label,Source(document).Get(key).AsVector4()[axis],min,max,.01,
                        value=>Edit(owner,document,"Change "+Seasons[axis].ToLowerInvariant()+" "+label.ToLowerInvariant(),next=>
                        {var profile=next.Get(key).AsVector4();profile[axis]=(float)value;next.Set(key,profile);}));
            }
            dialog.Confirmed+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;dialog.PopupCentered();
        };
        Toggle(parent,"Terrain follows seasons",source.Get("terrain_follows_seasons").AsBool(),
            value=>Edit(owner,document,"Change seasonal terrain",next=>next.Set("terrain_follows_seasons",value)));
        if(source.Get("terrain_follows_seasons").AsBool())
            Fields(owner,document,source,parent,new[]{("Terrain season strength","terrain_season_strength",0.0,1.0,.01)});
        Toggle(parent, "Foliage follows seasons", source.Get("foliage_follows_seasons").AsBool(),
            value => Edit(owner, document, "Change foliage seasons", next => next.Set("foliage_follows_seasons", value)));
        Heading(parent,"Sky control");
        Choice(parent,new[]{"Automatic (protect custom sky)","Dynamic procedural sky","Preserve authored sky","Compatible custom shader"},
            source.Get("sky_control_mode").AsInt32(),value=>Edit(owner,document,"Change sky control mode",next=>next.Set("sky_control_mode",value)));
        if(source.Get("sky_control_mode").AsInt32()==3)
        {
            parent.AddChild(new Label{Text="Compatible custom sky: only declared kiwi_env_* uniforms are driven. Other parameters and shader code are preserved.",
                AutowrapMode=TextServer.AutowrapMode.WordSmart});
        }
        Toggle(parent,"Custom procedural sky palette",source.Get("sky_palette_enabled").AsBool(),value=>Edit(owner,document,"Change sky palette",next=>next.Set("sky_palette_enabled",value)));
        if(source.Get("sky_palette_enabled").AsBool())
        {
            ColorField("Sky zenith","sky_zenith");ColorField("Sky horizon","sky_horizon");
            ColorField("Sky ground","sky_ground");ColorField("Ground horizon","sky_ground_horizon");
        }
        Fields(owner,document,source,parent,new[]{("Sky brightness","sky_brightness",0.0,4.0,.01)});
        Toggle(parent, "Stars and moon", source.Get("night_sky_enabled").AsBool(),
            value => Edit(owner, document, "Toggle stars and moon", next => next.Set("night_sky_enabled", value)));
        if (source.Get("night_sky_enabled").AsBool())
        {
            Toggle(parent,"Stars enabled",source.Get("stars_enabled").AsBool(),value=>Edit(owner,document,"Toggle stars",next=>next.Set("stars_enabled",value)));
            Toggle(parent,"Moon enabled",source.Get("moon_enabled").AsBool(),value=>Edit(owner,document,"Toggle moon",next=>next.Set("moon_enabled",value)));
            Fields(owner,document,source,parent,new[]{("Star seed","star_seed",0.0,2147483647.0,1.0),
                ("Star color variation","star_color_variation",0.0,1.0,.01),("Star twinkle","star_twinkle",0.0,1.0,.01),
                ("Moon disk brightness","moon_brightness",0.0,8.0,.01)});
            ColorField("Moon disk color","moon_color");
            ColorField("Moonlight color","moonlight_color");
            Fields(owner, document, source, parent, new[] {
                ("Star brightness", "star_brightness", 0.0, 4.0, .01), ("Star density", "star_density", 0.0, 1.0, .01),
                ("Moon azimuth", "moon_azimuth", -180.0, 180.0, .1), ("Moon elevation", "moon_elevation", -89.0, 89.0, .1),
                ("Moon illumination", "moon_phase", 0.0, 1.0, .01), ("Moon diameter (°)", "moon_size", .1, 12.0, .01),
                ("Moonlight energy", "moonlight_energy", 0.0, 1.0, .01)
            });
        }
        void ColorField(string title,string key)
        {
            var picker=new ColorPickerButton{Text=title,Color=source.Get(key).AsColor()};parent.AddChild(picker);
            picker.PopupClosed+=()=>
            {
                if(!GodotObject.IsInstanceValid(owner)||!owner.IsInsideTree())return;
                if(picker.Color!=Source(document).Get(key).AsColor())
                    Edit(owner,document,"Change "+title.ToLowerInvariant(),next=>next.Set(key,picker.Color));
            };
        }
        Heading(parent,"Weather and atmosphere");Choice(parent,Weather,source.Get("weather").AsInt32(),value=>Edit(owner,document,"Change global weather",next=>next.Set("weather",value)));
        Fields(owner,document,source,parent,new[]{("Temperature (°C)","temperature",-100.0,100.0,.1),("Humidity","humidity",0.0,1.0,.01),("Cloud coverage","cloud_coverage",0.0,1.0,.01),("Weather intensity","weather_intensity",0.0,1.0,.01),("Visibility (m)","visibility",1.0,100000.0,10.0)});
        Toggle(parent,"Custom weather blend",source.Get("custom_weather_enabled").AsBool(),
            value=>Edit(owner,document,"Change custom weather",next=>next.Set("custom_weather_enabled",value)));
        if(source.Get("custom_weather_enabled").AsBool())
        {
            for(int axis=0;axis<3;axis++)
            {
                int component=axis;
                Number(parent,"Custom "+new[]{"rain","snow","hail"}[axis],source.Get("custom_precipitation").AsVector3()[axis],0,1,.01,
                    value=>Edit(owner,document,"Change custom precipitation",next=>
                    {var v=next.Get("custom_precipitation").AsVector3();v[component]=(float)value;next.Set("custom_precipitation",v);}));
            }
            Fields(owner,document,source,parent,new[]{("Custom fog","custom_fog",0.0,1.0,.01),("Custom dust","custom_dust",0.0,1.0,.01),("Custom thunderstorm","custom_storm",0.0,1.0,.01)});
        }
        Fields(owner,document,source,parent,new[]{("Atmospheric extinction","atmospheric_extinction",0.0,1.0,.0001),
            ("Atmospheric tint strength","atmospheric_tint_strength",0.0,1.0,.01)});
        ColorField("Atmospheric tint","atmospheric_tint");
        Toggle(parent, "Procedural sky clouds", source.Get("cloud_sky_enabled").AsBool(),
            value => Edit(owner, document, "Toggle procedural sky clouds", next => next.Set("cloud_sky_enabled", value)));
        if (source.Get("cloud_sky_enabled").AsBool())
            Fields(owner, document, source, parent, new[]
            {
                ("Cloud scale", "cloud_sky_scale", .1, 8.0, .01),
                ("Cloud wind drift", "cloud_sky_drift", 0.0, 8.0, .01)
            });
        Toggle(parent, "Rain and snow follow temperature", source.Get("temperature_precipitation").AsBool(),
            value => Edit(owner, document, "Change temperature-driven precipitation", next => next.Set("temperature_precipitation", value)));
        Toggle(parent, "Solid geometry blocks precipitation", source.Get("precipitation_geometry_occlusion").AsBool(),
            value => Edit(owner, document, "Change precipitation occlusion", next => next.Set("precipitation_geometry_occlusion", value)));
        Heading(parent,"Precipitation appearance and quality");
        ColorField("Rain color","rain_particle_color");ColorField("Snow flake color","snow_particle_color");
        ColorField("Hail color","hail_particle_color");ColorField("Dust color","dust_particle_color");
        Toggle(parent,"Stylized unlit precipitation",source.Get("precipitation_unshaded").AsBool(),
            value=>Edit(owner,document,"Change precipitation lighting",next=>next.Set("precipitation_unshaded",value)));
        Fields(owner,document,source,parent,new[]{
            ("Rain drop size","rain_drop_size",.1,4.0,.05),("Rain fall speed","rain_fall_speed",.1,4.0,.05),("Rain wind influence","rain_wind_influence",0.0,2.0,.05),
            ("Snow flake size","snow_flake_size",.1,4.0,.05),("Snow fall speed","snow_fall_speed",.1,4.0,.05),("Snow wind influence","snow_wind_influence",0.0,2.0,.05),
            ("Snow flutter","snow_flutter",0.0,4.0,.05),("Hail pellet size","hail_pellet_size",.1,4.0,.05),("Hail fall speed","hail_fall_speed",.1,4.0,.05),("Hail wind influence","hail_wind_influence",0.0,2.0,.05),
            ("Dust particle density","dust_particle_density",0.0,1.0,.05),("Dust particle size","dust_particle_size",.1,4.0,.05),
            ("Dust wind influence","dust_wind_influence",0.0,2.0,.05),("Hail bounce strength","hail_impact_strength",0.0,1.0,.01),
            ("Particle density budget","precipitation_density",.1,1.0,.05)});
        Number(parent,"Precipitation path samples",source.Get("precipitation_path_samples").AsInt32(),1,4,1,
            value=>Edit(owner,document,"Change precipitation quality",next=>next.Set("precipitation_path_samples",(int)value)));
        Toggle(parent,"Precipitation impacts water",source.Get("precipitation_water_impacts").AsBool(),
            value=>Edit(owner,document,"Change water precipitation",next=>next.Set("precipitation_water_impacts",value)));
        Number(parent, "Rain splash strength", source.Get("rain_splash_strength").AsDouble(), 0, 1, .01,
            value => Edit(owner, document, "Change rain splash strength", next => next.Set("rain_splash_strength", value)));
        Toggle(parent, "Wet ground", source.Get("ground_wetness_enabled").AsBool(),
            value => Edit(owner, document, "Change ground wetness", next => next.Set("ground_wetness_enabled", value)));
        if (source.Get("ground_wetness_enabled").AsBool())
        {
            Toggle(parent, "Wet environment objects", source.Get("asset_wetness_enabled").AsBool(),
                value => Edit(owner, document, "Change object wetness", next => next.Set("asset_wetness_enabled", value)));
            Toggle(parent, "Wet generated roofs", source.Get("roof_wetness_enabled").AsBool(),
                value => Edit(owner, document, "Change roof wetness", next => next.Set("roof_wetness_enabled", value)));
            Fields(owner, document, source, parent, new[] {
                ("Initial wetness", "ground_initial_wetness", 0.0, 1.0, .01), ("Wetting rate", "ground_wetting_rate", 0.0, 5.0, .01),
                ("Drying rate", "ground_drying_rate", 0.0, 5.0, .01), ("Wet darkening", "ground_wet_darkening", 0.0, 1.0, .01),
                ("Wet roughness", "ground_wet_roughness", 0.0, 1.0, .01)
            });
        }
        Toggle(parent, "Rain puddles", source.Get("puddles_enabled").AsBool(),
            value => Edit(owner, document, "Change rain puddles", next => next.Set("puddles_enabled", value)));
        if (source.Get("puddles_enabled").AsBool())
        {
            Toggle(parent,"Volume-based puddle fill",source.Get("puddle_volume_levels").AsBool(),
                value=>Edit(owner,document,"Change puddle fill mode",next=>next.Set("puddle_volume_levels",value)));
            Toggle(parent, "Puddles on roads", source.Get("road_puddles_enabled").AsBool(),
                value => Edit(owner, document, "Change road puddles", next => next.Set("road_puddles_enabled", value)));
            Fields(owner, document, source, parent, new[] {
                ("Puddle fill rate", "puddle_fill_rate", 0.0, 5.0, .01),
                ("Puddle drain rate", "puddle_drain_rate", 0.0, 5.0, .01),
                ("Catchment runoff influence", "puddle_runoff_influence", 0.0, 1.0, .01),
                ("Maximum puddle depth (m)", "puddle_maximum_depth", .01, 2.0, .01)
            });
        }
        Toggle(parent, "Snow cover", source.Get("ground_snow_enabled").AsBool(),
            value => Edit(owner, document, "Change ground snow cover", next => next.Set("ground_snow_enabled", value)));
        if (source.Get("ground_snow_enabled").AsBool())
        {
            Toggle(parent, "Snow on environment objects", source.Get("asset_snow_enabled").AsBool(),
                value => Edit(owner, document, "Change object snow", next => next.Set("asset_snow_enabled", value)));
            Toggle(parent, "Snow on generated roofs", source.Get("roof_snow_enabled").AsBool(),
                value => Edit(owner, document, "Change roof snow cover", next => next.Set("roof_snow_enabled", value)));
            Fields(owner, document, source, parent, new[] {
                ("Initial snow cover", "ground_initial_snow", 0.0, 1.0, .01), ("Accumulation rate", "ground_snowfall_rate", 0.0, 5.0, .01),
                ("Melt rate", "ground_melt_rate", 0.0, 5.0, .01), ("Snow roughness", "ground_snow_roughness", 0.0, 1.0, .01),
                ("Solar snowmelt influence", "surface_solar_melt_influence", 0.0, 1.0, .01),
                ("Warm rain snowmelt influence", "surface_rain_melt_influence", 0.0, 1.0, .01),
                ("Snow shell thickness (m)", "snow_shell_thickness", 0.0, .5, .005)
            });
            var snowColor = new ColorPickerButton { Text = "Snow color", Color = source.Get("ground_snow_color").AsColor() };
            parent.AddChild(snowColor);
            snowColor.PopupClosed += () => Edit(owner, document, "Change snow color", next => next.Set("ground_snow_color", snowColor.Color));
        }
        if (source is EnvironmentClimate native && (native.ground_wetness_enabled || native.ground_snow_enabled || native.puddles_enabled))
        {
            Number(parent, "Weather-driven evaporation", native.surface_evaporation_influence, 0, 1, .01,
                value => Edit(owner, document, "Change weather evaporation", next => next.Set("surface_evaporation_influence", value)));
            SurfaceBakeControls(owner, document, native, parent);
        }
        if (source.Get("temperature_precipitation").AsBool())
            Fields(owner, document, source, parent, new[]
            {
                ("Snow line temperature (°C)", "snow_line_temperature", -10.0, 10.0, .1),
                ("Sleet range (°C)", "sleet_range", .1, 12.0, .1),
                ("Altitude cooling (°C/m)", "altitude_temperature_lapse", 0.0, .5, .0001)
            });
        Toggle(parent,"Water follows weather",source.Get("water_follows_weather").AsBool(),
            value=>Edit(owner,document,"Change water weather",next=>next.Set("water_follows_weather",value)));
        if(source.Get("water_follows_weather").AsBool())
            Fields(owner,document,source,parent,new[]{("Water weather strength","water_weather_strength",0.0,1.0,.01),("Water freezing point (°C)","water_freezing_temperature",-20.0,10.0,.1)});
        if(source.Get("ground_wetness_enabled").AsBool())
            Fields(owner,document,source,parent,new[]{("Material wetness variation","material_weather_influence",0.0,1.0,.01)});
        Toggle(parent,"Deterministic procedural weather",source.Get("procedural_weather").AsBool(),value=>Edit(owner,document,"Toggle procedural weather",next=>next.Set("procedural_weather",value)));
        Fields(owner,document,source,parent,new[]{("Weather seed","weather_seed",0.0,2147483647.0,1.0),("Weather minimum / fixed duration (s)","weather_interval",1.0,86400.0,1.0),("Weather maximum duration (0 = fixed)","weather_max_interval",0.0,86400.0,1.0),("Transition (s)","weather_transition",0.0,3600.0,1.0),("Storm probability","storm_probability",0.0,1.0,.01),("Rain probability","rain_probability",0.0,1.0,.01),("Snow probability","snow_probability",0.0,1.0,.01),("Hail probability","hail_probability",0.0,1.0,.01)});
        parent.AddChild(new Label{Text="Default weather transition curve"});
        Choice(parent,new[]{"Smooth","Linear","Ease in","Ease out"},Math.Clamp(source.Get("weather_transition_curve").AsInt32(),0,3),
            value=>Edit(owner,document,"Change weather curve",next=>next.Set("weather_transition_curve",value)));
        ScheduleControls(owner,document,source,parent);
        Heading(parent, "Lightning");
        Toggle(parent, "Storm flashes", source.Get("lightning_enabled").AsBool(),
            value => Edit(owner, document, "Toggle lightning", next => next.Set("lightning_enabled", value)));
        Fields(owner, document, source, parent, new[]
        {
            ("Flash interval (s)", "lightning_interval", 1.0, 120.0, .1),
            ("Flash duration (s)", "lightning_duration", .06, 1.5, .01),
            ("Flash intensity", "lightning_intensity", 0.0, 12.0, .1)
        });
        var flashColor = new ColorPickerButton { Text = "Flash color", Color = source.Get("lightning_color").AsColor() };
        parent.AddChild(flashColor);
        flashColor.PopupClosed += () => Edit(owner, document, "Change lightning color", next => next.Set("lightning_color", flashColor.Color));
        Toggle(parent, "Show lightning bolt", source.Get("lightning_bolt").AsBool(),
            value => Edit(owner, document, "Toggle lightning bolt", next => next.Set("lightning_bolt", value)));
        if (source.Get("lightning_bolt").AsBool())
            Fields(owner, document, source, parent, new[]
            {
                ("Bolt height (m)", "lightning_height", 3.0, 300.0, 1.0),
                ("Strike spread (m)", "lightning_spread", 0.0, 300.0, 1.0)
            });
        string thunderPath = source.Get("thunder_audio").AsString();
        bool missingThunder = EnvironmentWorkspaceOperations.MissingAsset(thunderPath);
        if (missingThunder) EnvironmentWorkspaceOperations.LinkedAssetLabel(parent, thunderPath.GetFile(), thunderPath, true);
        var thunder = new Button
        {
            Text = missingThunder ? "Locate thunder audio…" : thunderPath.Length > 0 ? thunderPath.GetFile() : "Choose thunder audio…",
            TooltipText = thunderPath.Length > 0 ? thunderPath : "Play a project sound after a lightning flash.",
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        parent.AddChild(thunder);
        thunder.Pressed += () =>
        {
            using var file = ActorProperty.create("thunder_audio", "Thunder audio", "");
            file.options["extensions"] = new[] { "wav", "mp3", "ogg", "flac" };
            var picker = ActorProjectFilePicker.open(owner, file, "Choose thunder audio", false);
            picker.Connect(ActorProjectFilePicker.SignalName.finished, Callable.From<string>(path =>
            {
                if (path.Length == 0) return;
                Edit(owner, document, "Change thunder audio", next => next.Set("thunder_audio",
                    path == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : path));
            }), (uint)GodotObject.ConnectFlags.OneShot);
        };
        if (thunderPath.Length > 0)
            Fields(owner, document, source, parent, new[] {
                ("Thunder delay (s)", "thunder_delay", 0.0, 30.0, .01), ("Thunder gain (dB)", "thunder_gain", -60.0, 12.0, .1)
            });
        Heading(parent,"Wind");foreach(int axis in new[]{0,1,2})Number(parent,"Direction "+new[]{"X","Y","Z"}[axis],source.Get("wind_direction").AsVector3()[axis],-1,1,.01,value=>Edit(owner,document,"Change wind direction",next=>{var direction=next.Get("wind_direction").AsVector3();direction[axis]=(float)value;next.Set("wind_direction",direction);}));
        Fields(owner,document,source,parent,new[]{("Wind speed (m/s)","wind_speed",0.0,250.0,.1),("Gust strength","gust_strength",0.0,1.0,.01),("Gust period (s)","gust_period",.05,3600.0,.05),("Turbulence (m/s)","wind_turbulence",0.0,50.0,.1),("Turbulence scale (m)","wind_turbulence_scale",.1,10000.0,.1)});
        Fields(owner, document, source, parent, new[] { ("Terrain influence", "terrain_wind_influence", 0.0, 1.0, .01),
            ("Building shelter", "building_wind_influence", 0.0, 1.0, .01),
            ("Forest shelter", "forest_wind_influence", 0.0, 1.0, .01) });
        Toggle(parent, "Foliage follows wind", source.Get("foliage_follows_wind").AsBool(),
            value => Edit(owner, document, "Change foliage wind", next => next.Set("foliage_follows_wind", value)));
        if (source.Get("foliage_follows_wind").AsBool())
            Fields(owner, document, source, parent, new[] { ("Foliage sway", "foliage_wind_strength", 0.0, 4.0, .01) });
        local_properties(owner,source);
    }
    private void PresetLibrary(Control owner,Resource document,Node parent)
    {
        var row=new HBoxContainer();parent.AddChild(row);
        var save=new Button{Text="Save climate preset…"};row.AddChild(save);
        save.Pressed+=()=>
        {
            var library=KiwiSuperClipboardService.active();
            if(library==null||library.store==null||library.store.read_only)
            {owner.Get("status").As<Label>().Text="Super Clipboard is unavailable or read-only.";return;}
            var dialog=new ConfirmationDialog{Title="Save reusable climate preset",OkButtonText="Save"};owner.AddChild(dialog);
            var name=new LineEdit{Text="Climate preset",CustomMinimumSize=new Vector2(300,0)};dialog.AddChild(name);
            dialog.Confirmed+=()=>
            {
                if(Source(document) is not EnvironmentClimate current)return;
                string title=name.Text.Trim();if(title.Length==0)title="Climate preset";
                using var snapshot=EnvironmentClimatePresets.Snapshot(current);
                string id=library.quick_save(snapshot,title,"default");
                owner.Get("status").As<Label>().Text=id.Length>0?"Saved climate preset to Super Clipboard.":library.store?.error??"Unable to save preset.";
                dialog.QueueFree();
            };
            dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;dialog.PopupCentered();
        };
        var load=new Button{Text="Apply saved preset…"};row.AddChild(load);
        load.Pressed+=()=>
        {
            using var property=ActorProperty.create("climate_preset","Climate preset","");
            property.options["extensions"]=new[]{"tres","res"};
            property.options["native_resource_types"]=new Godot.Collections.Array{"EnvironmentClimate"};
            var picker=ActorProjectFilePicker.open(owner,property,"Apply climate preset",KiwiSuperClipboardService.active()!=null);
            picker.Connect(ActorProjectFilePicker.SignalName.finished,Callable.From<string>(path=>
            {
                if(path.Length==0||path==ActorProjectFilePicker.EMPTY_RESOURCE)return;
                using var loaded=ResourceLoader.Load<EnvironmentClimate>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
                if(loaded==null){owner.Get("status").As<Label>().Text="The selected asset is not a climate preset.";return;}
                CommitClimate(owner,document,"Apply saved climate preset",EnvironmentClimatePresets.Snapshot(loaded));
            }),(uint)GodotObject.ConnectFlags.OneShot);
        };
        var manage=new Button{Text="Manage presets in Super Clipboard"};parent.AddChild(manage);
        manage.Pressed+=()=>KiwiSuperClipboardService.active()?.toggle();
        var reset=new Button{Text="Restore default climate settings"};parent.AddChild(reset);
        reset.Pressed+=()=>
        {
            var dialog=new ConfirmationDialog{Title="Restore default climate?",DialogText="This replaces climate settings, regions and schedule. The environment geometry and linked world remain unchanged. You can undo this action."};
            owner.AddChild(dialog);
            dialog.Confirmed+=()=>{CommitClimate(owner,document,"Restore default climate",new EnvironmentClimate());dialog.QueueFree();};
            dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;dialog.PopupCentered();
        };
    }

    private void ScheduleControls(Control owner,Resource document,Resource source,Node parent)
    {
        Heading(parent,"Weather schedule");
        Toggle(parent,"Play authored schedule",source.Get("schedule_enabled").AsBool(),
            value=>Edit(owner,document,"Toggle schedule",next=>{next.Set("schedule_enabled",value);if(value)next.Set("procedural_weather",false);}));
        var add=new Button{Text="＋ Add weather cue"};parent.AddChild(add);
        add.Pressed+=()=>Edit(owner,document,"Add weather cue",next=>
        {
            var schedule=next.Get("schedule").AsGodotArray();
            double at=0;foreach(var value in schedule){using var cue=value.AsGodotDictionary();at=Math.Max(at,Get(cue,"time",0.0).AsDouble()+Get(cue,"duration",1.0).AsDouble());}
            schedule.Add(new Settings{["time"]=at,["duration"]=2.0,["weather"]="Rain",["intensity"]=.7});
            next.Set("schedule_enabled",true);next.Set("procedural_weather",false);
        });
        var entries=source.Get("schedule").AsGodotArray();
        for(int i=0;i<entries.Count;i++)
        {
            int index=i;var cue=entries[index].AsGodotDictionary();
            Settings Cue(Resource next)=>next.Get("schedule").AsGodotArray()[index].AsGodotDictionary();
            var row=new HBoxContainer();parent.AddChild(row);row.AddChild(new Label{Text=$"Cue {i+1}",SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});
            var remove=new Button{Text="×"};row.AddChild(remove);
            remove.Pressed+=()=>Edit(owner,document,"Remove weather cue",next=>next.Get("schedule").AsGodotArray().RemoveAt(index));
            Number(parent,"Cue time (s)",Get(cue,"time",0.0).AsDouble(),0,100000,.1,
                value=>Edit(owner,document,"Change weather cue time",next=>Cue(next)["time"]=value));
            Number(parent,"Cue transition (s)",Get(cue,"duration",2.0).AsDouble(),.01,100000,.1,
                value=>Edit(owner,document,"Change weather cue transition",next=>Cue(next)["duration"]=value));
            parent.AddChild(new Label{Text="Cue transition curve"});
            Choice(parent,new[]{"Inherit default","Smooth","Linear","Ease in","Ease out"},cue.ContainsKey("curve")?Math.Clamp(Get(cue,"curve",0).AsInt32(),0,3)+1:0,
                value=>Edit(owner,document,"Change cue curve",next=>{var data=Cue(next);if(value==0)data.Remove("curve");else data["curve"]=value-1;}));
            Choice(parent,Weather,Math.Max(0,Array.IndexOf(Weather,Get(cue,"weather","Clear").AsString())),
                value=>Edit(owner,document,"Change cue weather",next=>Cue(next)["weather"]=Weather[value]));
            Number(parent,"Cue intensity",Get(cue,"intensity",1.0).AsDouble(),0,1,.01,
                value=>Edit(owner,document,"Change cue intensity",next=>Cue(next)["intensity"]=value));
        }
    }

    private void SurfaceBakeControls(Control owner, Resource document, EnvironmentClimate source, Node parent)
    {
        Heading(parent, "Surface accumulation bake");
        var status = new Label
        {
            Text = source.surface_bake is { } bake
                ? (bake.Valid(source.surface_signature()) ? $"Saved bake: {bake.positions.Length} locations, {bake.clocks.Length} frames ({bake.EstimatedBytes / 1024.0:F1} KiB)"
                    : "Saved bake is stale. Live evaluation is active.")
                : "Bake currently sampled ground, roof and puddle locations. Unbaked locations use live evaluation.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        parent.AddChild(status);
        double duration = 10;
        int step = 1;
        Number(parent, "Bake duration (s)", duration, .1, 100000, .1, value => duration = value);
        Number(parent, "Bake frame step (24 Hz)", step, 1, 240, 1, value => step = (int)value);
        var start = new Button { Text = "Bake sampled surfaces" };
        parent.AddChild(start);
        start.Pressed += async () =>
        {
            start.Disabled = true;
            try { await BakeSurfaces(owner, document, duration, step, status); }
            catch (Exception exception)
            {
                if (GodotObject.IsInstanceValid(status)) status.Text = "Surface bake failed: " + exception.Message;
            }
            finally { if (GodotObject.IsInstanceValid(start)) start.Disabled = false; }
        };
        if (source.surface_bake != null)
        {
            var clear = new Button { Text = "Clear surface bake" };
            parent.AddChild(clear);
            clear.Pressed += () => Edit(owner, document, "Clear surface bake", next => ((EnvironmentClimate)next).surface_bake = null);
        }
    }

    private async Task BakeSurfaces(Control owner, Resource document, double duration, int step, Label status)
    {
        if (owner.Get("canvas").As<Control>() is not KiwiEnvironmentViewport canvas ||
            canvas.renderer is not KiwiEnvironmentRuntime runtime || Source(document) is not EnvironmentClimate source) return;
        var keys = runtime.AccumulationHistory.CaptureKeys();
        if (keys.Length == 0) { status.Text = "No sampled surfaces. Preview an environment with surface weather enabled first."; return; }
        long signature = source.surface_signature();
        using var snapshot = source.copy_climate();
        snapshot.surface_bake = null;
        var frames = EnvironmentSurfaceBake.Frames(duration, step);
        var bake = EnvironmentSurfaceBake.Create(signature, keys, frames);
        using var overrides = new Settings();
        var history = new EnvironmentAccumulationHistory();
        ulong lastYield = Time.GetTicksUsec();
        try
        {
            for (int frame = 0; frame < frames.Length; frame++)
            {
                history.Prepare(snapshot, frames[frame] / 24.0, overrides);
                for (int index = 0; index < keys.Length; index++)
                {
                    var key = keys[index];
                    bake.samples[frame * keys.Length + index] = history.Sample(snapshot, key.Position, key.Exposure / 100f, key.ShelterPosition);
                    if (Time.GetTicksUsec() - lastYield < 6000) continue;
                    if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() || !GodotObject.IsInstanceValid(status)) return;
                    status.Text = $"Baking surfaces: {frame + 1}/{frames.Length}";
                    await owner.ToSignal(owner.GetTree(), SceneTree.SignalName.ProcessFrame);
                    lastYield = Time.GetTicksUsec();
                    if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() ||
                        !GodotObject.IsInstanceValid(status) || owner.Get("session").As<RefCounted>().Get("document").As<Resource>() != document ||
                        Source(document) is not EnvironmentClimate current || current.surface_signature() != signature) return;
                }
            }
            if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() ||
                Source(document) is not EnvironmentClimate final || final.surface_signature() != signature) return;
            Edit(owner, document, "Bake environmental accumulation", next => ((EnvironmentClimate)next).surface_bake = bake);
            if (GodotObject.IsInstanceValid(status))
                status.Text = $"Baked {keys.Length} surface locations at {frames.Length} timestamps. Save the environment to persist it.";
        }
        finally { history.Reset(); }
    }

    public void local_properties(Control owner,Resource source)
    {
        var document=owner.Get("session").As<RefCounted>().Get("document").As<Resource>();var parent=owner.Get("properties").As<VBoxContainer>();Heading(parent,"Local weather regions");
        var add=new MenuButton {Text="＋ Add weather region"};parent.AddChild(add);foreach(string shape in new[]{"Sphere","Box","Ellipsoid","Precipitation shelter","Wind shelter","Polygon","Painted terrain mask","Custom volume"})add.GetPopup().AddItem(shape);
        add.GetPopup().IdPressed += index => Edit(owner, document, "Add weather region", next =>
        {
            bool shelter = index is 3 or 4;
            var overrides = new Settings();
            if (!shelter)
            {
                overrides["weather"] = "Rain";
                overrides["weather_intensity"] = .7;
                overrides["wind_velocity"] = next.Get("wind_direction").AsVector3().Normalized() * next.Get("wind_speed").AsSingle();
            }
            var center=owner.Get("canvas").As<Control>().Get("target").AsVector3();
            next.Get("regions").AsGodotArray().Add(new Settings
            {
                ["id"] = Guid.NewGuid().ToString("N"), ["name"] = index == 3 ? "Precipitation shelter" : index == 4 ? "Wind shelter" : "Local weather",
                ["enabled"] = true, ["shape"] = new[] { "Sphere", "Box", "Ellipsoid", "Box", "Box", "Polygon", "PaintedMask", "CustomVolume" }[index],
                ["center"] = center,
                ["polygon"] = index==5?new[]{new Vector2(center.X-20,center.Z-20),new Vector2(center.X+20,center.Z-20),new Vector2(center.X+20,center.Z+20),new Vector2(center.X-20,center.Z+20)}:Array.Empty<Vector2>(),
                ["coverage_side"] = 5,
                ["coverage_values"] = index >= 6 ? EnvironmentClimateRegion.NewCoverage(index == 7 ? "CustomVolume" : "PaintedMask", 5) : Array.Empty<float>(),
                ["size"] = shelter ? new Vector3(12, 6, 12) : Vector3.One * 80,
                ["blend_distance"] = shelter ? 0.0 : 15.0, ["priority"] = 0,
                ["precipitation_shelter"] = index == 3 ? 1.0 : 0.0,
                ["wind_block"] = index == 4 ? 1.0 : 0.0, ["overrides"] = overrides
            });
        });
        var regions=source.Get("regions").AsGodotArray();for(int i=0;i<regions.Count;i++)
        {
            int index=i;var region=regions[index].AsGodotDictionary();Settings Region(Resource next)=>next.Get("regions").AsGodotArray()[index].AsGodotDictionary();
            var row=new HBoxContainer();parent.AddChild(row);Toggle(row,"",Get(region,"enabled",true).AsBool(),value=>Edit(owner,document,"Toggle local weather",next=>Region(next)["enabled"]=value));
            var name=new LineEdit {Text=Get(region,"name","Weather region").AsString(),SizeFlagsHorizontal=Control.SizeFlags.ExpandFill};row.AddChild(name);name.TextSubmitted+=value=>Edit(owner,document,"Rename weather region",next=>Region(next)["name"]=value);
            var remove=new Button {Text="×"};row.AddChild(remove);remove.Pressed+=()=>Edit(owner,document,"Remove local weather",next=>next.Get("regions").AsGodotArray().RemoveAt(index));
            for(int axis=0;axis<3;axis++){int component=axis;Number(parent,"Center "+new[]{"X","Y","Z"}[axis],Get(region,"center",Vector3.Zero).AsVector3()[axis],-100000,100000,.1,value=>Edit(owner,document,"Move weather region",next=>{var target=Region(next);var center=Get(target,"center",Vector3.Zero).AsVector3();float shift=(float)value-center[component];center[component]=(float)value;target["center"]=center;
                if(Get(target,"shape","").AsString()=="Polygon"&&component!=1){var polygon=Get(target,"polygon",Array.Empty<Vector2>()).AsVector2Array();for(int p=0;p<polygon.Length;p++)polygon[p]+=component==0?new Vector2(shift,0):new Vector2(0,shift);target["polygon"]=polygon;}}));}
            if (Get(region, "shape", "Sphere").AsString() == "Box")
            {
                string[] labels = { "Width", "Height", "Depth" };
                for (int axis = 0; axis < labels.Length; axis++)
                {
                    int component = axis;
                    Number(parent, labels[axis], Get(region, "size", Vector3.One * 80).AsVector3()[axis], .1, 100000, .1,
                        value => Edit(owner, document, "Resize weather region", next =>
                        {
                            var size = Get(Region(next), "size", Vector3.One).AsVector3();
                            size[component] = (float)value;
                            Region(next)["size"] = size;
                        }));
                }
                Number(parent, "Block precipitation", Get(region, "precipitation_shelter", 0.0).AsDouble(), 0, 1, .01,
                    value => Edit(owner, document, "Change precipitation shelter", next => Region(next)["precipitation_shelter"] = value));
                if (Get(region, "precipitation_shelter", 0.0).AsDouble() > 0)
                {
                    Toggle(parent, "Animate precipitation shelter", Get(region, "shelter_motion_enabled", false).AsBool(),
                        value => Edit(owner, document, "Animate precipitation shelter", next => Region(next)["shelter_motion_enabled"] = value));
                    if (Get(region, "shelter_motion_enabled", false).AsBool())
                    {
                        Number(parent, "Shelter motion start (s)", Get(region, "shelter_motion_start", 0.0).AsDouble(), 0, 100000, .1,
                            value => Edit(owner, document, "Change shelter motion start", next => Region(next)["shelter_motion_start"] = value));
                        Number(parent, "Shelter motion end (s)", Get(region, "shelter_motion_end", 1.0).AsDouble(), .01, 100000, .1,
                            value => Edit(owner, document, "Change shelter motion end", next => Region(next)["shelter_motion_end"] = value));
                        for (int axis = 0; axis < 3; axis++)
                        {
                            int component = axis;
                            Number(parent, "Shelter travel " + new[] {"X","Y","Z"}[axis], Get(region, "shelter_motion_offset", Vector3.Zero).AsVector3()[axis], -100000, 100000, .1,
                                value => Edit(owner, document, "Change shelter motion travel", next =>
                                {
                                    var target = Region(next);
                                    var offset = Get(target, "shelter_motion_offset", Vector3.Zero).AsVector3();
                                    offset[component] = (float)value;
                                    target["shelter_motion_offset"] = offset;
                                }));
                        }
                    }
                }
                Number(parent, "Block wind", Get(region, "wind_block", 0.0).AsDouble(), 0, 1, .01,
                    value => Edit(owner, document, "Change wind shelter", next => Region(next)["wind_block"] = value));
                if (Get(region, "wind_block", 0.0).AsDouble() > 0)
                    Number(parent, "Downwind shelter length (m)", Get(region, "wind_wake_length", 30.0).AsDouble(), .1, 1000, .1,
                        value => Edit(owner, document, "Change wind shelter length", next => Region(next)["wind_wake_length"] = value));
            }
            else if(Get(region,"shape","Sphere").AsString() is "Sphere")Number(parent,"Radius",Get(region,"size",Vector3.One*80).AsVector3().X*.5,1,100000,1,value=>Edit(owner,document,"Resize weather region",next=>Region(next)["size"]=Vector3.One*(float)value*2));
            if(Get(region,"shape","Sphere").AsString()=="Ellipsoid")
                for(int axis=0;axis<3;axis++)
                {
                    int component=axis;
                    Number(parent,"Ellipsoid diameter "+new[]{"X","Y","Z"}[axis],Get(region,"size",Vector3.One*80).AsVector3()[axis],.1,100000,.1,
                        value=>Edit(owner,document,"Resize ellipsoid",next=>{var data=Region(next);var size=Get(data,"size",Vector3.One*80).AsVector3();size[component]=(float)value;data["size"]=size;}));
                }
            if(Get(region,"shape","Sphere").AsString()=="Polygon")
            {
                var polygon=Get(region,"polygon",Array.Empty<Vector2>()).AsVector2Array();
                for(int point=0;point<polygon.Length;point++)
                {
                    int vertex=point;
                    for(int axis=0;axis<2;axis++)
                    {
                        int component=axis;
                        Number(parent,$"Polygon {point+1} "+(axis==0?"X":"Z"),polygon[point][axis],-100000,100000,.1,
                            value=>Edit(owner,document,"Edit weather polygon",next=>{var data=Region(next);var vertices=Get(data,"polygon",Array.Empty<Vector2>()).AsVector2Array();vertices[vertex][component]=(float)value;data["polygon"]=vertices;}));
                    }
                    if(polygon.Length>3){var erase=new Button{Text=$"Remove vertex {point+1}"};parent.AddChild(erase);erase.Pressed+=()=>Edit(owner,document,"Remove weather vertex",next=>{var data=Region(next);data["polygon"]=Get(data,"polygon",Array.Empty<Vector2>()).AsVector2Array().Where((_,i)=>i!=vertex).ToArray();});}
                }
                if(polygon.Length>=3&&polygon.Length<32){var addVertex=new Button{Text="Subdivide last polygon edge"};parent.AddChild(addVertex);addVertex.Pressed+=()=>Edit(owner,document,"Add weather vertex",next=>{var data=Region(next);var vertices=Get(data,"polygon",Array.Empty<Vector2>()).AsVector2Array();data["polygon"]=vertices.Append(vertices[^1].Lerp(vertices[0],.5f)).ToArray();});}
            }
            string coverageShape = Get(region, "shape", "Sphere").AsString();
            if (coverageShape is "PaintedMask" or "CustomVolume")
            {
                bool volume = coverageShape == "CustomVolume";
                foreach (int axis in volume ? new[] {0,1,2} : new[] {0,2})
                {
                    int component = axis;
                    Number(parent, "Mask extent " + new[] {"X","Y","Z"}[axis],
                        Get(region,"size",Vector3.One*80).AsVector3()[axis], .1, 100000, .1,
                        value => Edit(owner, document, "Resize weather mask", next =>
                        {
                            var data = Region(next);
                            var size = Get(data,"size",Vector3.One*80).AsVector3();
                            size[component] = (float)value; data["size"] = size;
                        }));
                }
                int side = Math.Clamp(Get(region, "coverage_side", 5).AsInt32(), 2, 16);
                int layer = 0;
                var authored = Get(region, "coverage_values", Array.Empty<float>()).AsFloat32Array();
                if (!EnvironmentClimateRegion.ValidCoverage(coverageShape, side, authored))
                    authored = EnvironmentClimateRegion.NewCoverage(coverageShape, side);
                var caption = new Label { Text = "Click a cell to cycle 0, 25, 50, 75, 100% coverage. X →, Z ↓", AutowrapMode = TextServer.AutowrapMode.WordSmart };
                parent.AddChild(caption);
                var grid = new GridContainer { Columns = side }; parent.AddChild(grid);
                var cells = new Button[side * side];
                void Refresh()
                {
                    for (int sample = 0; sample < cells.Length; sample++)
                    {
                        float strength = authored[layer * side * side + sample];
                        cells[sample].Text = $"{strength * 100:0}";
                        cells[sample].Modulate = Colors.White.Lerp(new Color(.35f,.83f,1f), strength);
                    }
                }
                if (volume)
                {
                    var slice = new OptionButton(); parent.AddChild(slice);
                    for (int y = 0; y < side; y++) slice.AddItem($"Height slice {y+1}/{side}");
                    slice.Select(0);
                    slice.ItemSelected += y => { layer = (int)y; Refresh(); };
                }
                for (int sample = 0; sample < cells.Length; sample++)
                {
                    int cell = sample;
                    var button = new Button { TooltipText = "Cycle local weather coverage" };
                    cells[sample] = button; grid.AddChild(button);
                    button.Pressed += () =>
                    {
                        int point = layer * side * side + cell;
                        Edit(owner, document, "Paint weather coverage", next =>
                        {
                            var data = Region(next);
                            var values = Get(data, "coverage_values", Array.Empty<float>()).AsFloat32Array();
                            if (!EnvironmentClimateRegion.ValidCoverage(coverageShape, side, values))
                                values = EnvironmentClimateRegion.NewCoverage(coverageShape, side);
                            values[point] = values[point] >= .999f ? 0 : Math.Min(1, (MathF.Floor(values[point]*4+.001f)+1)*.25f);
                            data["coverage_values"] = values;
                        });
                        // Read the committed resource rather than the stale inspector snapshot.
                        if (!GodotObject.IsInstanceValid(grid)) return;
                        var data = Region(Source(document));
                        authored = Get(data, "coverage_values", Array.Empty<float>()).AsFloat32Array();
                        if (EnvironmentClimateRegion.ValidCoverage(coverageShape, side, authored)) Refresh();
                    };
                }
                Refresh();
            }
            Toggle(parent,"Animate weather region",Get(region,"region_motion_enabled",false).AsBool(),
                value=>Edit(owner,document,"Animate weather region",next=>Region(next)["region_motion_enabled"]=value));
            if(Get(region,"region_motion_enabled",false).AsBool())
            {
                Number(parent,"Region motion start (s)",Get(region,"region_motion_start",0.0).AsDouble(),0,100000,.1,
                    value=>Edit(owner,document,"Change region motion start",next=>Region(next)["region_motion_start"]=value));
                Number(parent,"Region motion end (s)",Get(region,"region_motion_end",1.0).AsDouble(),.01,100000,.1,
                    value=>Edit(owner,document,"Change region motion end",next=>Region(next)["region_motion_end"]=value));
                for(int axis=0;axis<3;axis++)
                {
                    int component=axis;
                    Number(parent,"Region travel "+new[]{"X","Y","Z"}[axis],Get(region,"region_motion_offset",Vector3.Zero).AsVector3()[axis],-100000,100000,.1,
                        value=>Edit(owner,document,"Change region travel",next=>{var data=Region(next);var offset=Get(data,"region_motion_offset",Vector3.Zero).AsVector3();offset[component]=(float)value;data["region_motion_offset"]=offset;}));
                }
            }
            Number(parent,"Blend distance",Get(region,"blend_distance",0.0).AsDouble(),0,100000,1,value=>Edit(owner,document,"Blend local weather",next=>Region(next)["blend_distance"]=value));
            var overrides=Get(region,"overrides",new Settings()).AsGodotDictionary();
            Settings Overrides(Resource next){var target=Region(next);if(!target.ContainsKey("overrides"))target["overrides"]=new Settings();return target["overrides"].AsGodotDictionary();}
            var choices = new[] { "Inherit weather" }.Concat(Weather).ToArray();
            Choice(parent, choices, Array.IndexOf(Weather, Get(overrides, "weather", "").AsString()) + 1,
                which => Edit(owner, document, "Change local weather", next =>
                {
                    var values = Overrides(next);
                    if (which == 0) values.Remove("weather");
                    else values["weather"] = Weather[which - 1];
                }));
            Number(parent,overrides.ContainsKey("weather")?"Local intensity":"Inherited weather multiplier",Get(overrides,"weather_intensity",1.0).AsDouble(),0,1,.01,value=>Edit(owner,document,"Change local weather intensity",next=>Overrides(next)["weather_intensity"]=value));
            Number(parent, "Region priority", Get(region,"priority",0).AsInt32(), -1000, 1000, 1,
                value => Edit(owner,document,"Change region priority",next=>Region(next)["priority"]=(int)value));
            foreach (var spec in new[] { ("temperature","Local temperature (°C)",-100.0,100.0,source.Get("temperature").AsDouble()),
                ("humidity","Local humidity",0.0,1.0,source.Get("humidity").AsDouble()),
                ("temperature_offset","Temperature offset (°C)",-100.0,100.0,0.0),
                ("humidity_offset","Humidity offset",-1.0,1.0,0.0),
                ("fog","Local fog",0.0,1.0,0.0),("dust","Local dust",0.0,1.0,0.0),
                ("cloud_coverage","Local cloud coverage",0.0,1.0,source.Get("cloud_coverage").AsDouble()),
                ("visibility","Local visibility (m)",1.0,100000.0,source.Get("visibility").AsDouble()) })
            {
                Toggle(parent, "Override " + spec.Item1.Replace("_"," "), overrides.ContainsKey(spec.Item1),
                    enabled => Edit(owner, document, "Toggle local " + spec.Item1, next =>
                    {
                        var data = Overrides(next);
                        if (enabled) data[spec.Item1] = spec.Item5; else data.Remove(spec.Item1);
                    }));
                if (overrides.ContainsKey(spec.Item1))
                    Number(parent,spec.Item2,overrides[spec.Item1].AsDouble(),spec.Item3,spec.Item4,.1,
                        value=>Edit(owner,document,"Change "+spec.Item1,next=>Overrides(next)[spec.Item1]=value));
            }
            Toggle(parent,"Override mixed precipitation",overrides.ContainsKey("precipitation"),
                enabled=>Edit(owner,document,"Toggle local mixed precipitation",next=>{var data=Overrides(next);if(enabled)data["precipitation"]=Vector3.Zero;else data.Remove("precipitation");}));
            if(overrides.ContainsKey("precipitation"))
                for(int axis=0;axis<3;axis++)
                {
                    int component=axis;
                    Number(parent,new[]{"Local rain","Local snow","Local hail"}[axis],Get(overrides,"precipitation",Vector3.Zero).AsVector3()[axis],0,1,.01,
                        value=>Edit(owner,document,"Change local mixed precipitation",next=>{var data=Overrides(next);var amount=Get(data,"precipitation",Vector3.Zero).AsVector3();amount[component]=(float)value;data["precipitation"]=amount;}));
                }
            Toggle(parent,"Override local wind vector",overrides.ContainsKey("wind_velocity"),enabled=>Edit(owner,document,"Toggle local wind",next=>
            {
                var data=Overrides(next);if(enabled)data["wind_velocity"]=Vector3.Zero;else data.Remove("wind_velocity");
            }));
            int fieldMode = Get(region,"wind_field_mode",0).AsInt32();
            Choice(parent, EnvironmentWindField.Modes, Math.Clamp(fieldMode,0,7), mode =>
                Edit(owner,document,"Change wind field",next=>
                {
                    var target=Region(next);target["wind_field_mode"]=mode;
                    if(mode==7&&!target.ContainsKey("wind_field_grid"))
                    { target["wind_field_grid_side"]=3;target["wind_field_grid"]=new Vector3[9]; }
                }));
            if (fieldMode > 0)
            {
                Number(parent,"Field speed (m/s)",Get(region,"wind_field_speed",10.0).AsDouble(),0,250,.1,
                    value=>Edit(owner,document,"Change field speed",next=>Region(next)["wind_field_speed"]=value));
                if (fieldMode is 1 or 5)
                    for (int axis=0;axis<3;axis++)
                    {
                        int component=axis;
                        Number(parent,"Field direction "+new[]{"X","Y","Z"}[axis],Get(region,"wind_field_direction",Vector3.Right).AsVector3()[axis],-1,1,.05,
                            value=>Edit(owner,document,"Change field direction",next=>
                            {var data=Region(next);var direction=Get(data,"wind_field_direction",Vector3.Right).AsVector3();direction[component]=(float)value;data["wind_field_direction"]=direction;}));
                    }
                if (fieldMode is 5 or 6)
                {
                    Number(parent,"Field period (s)",Get(region,"wind_field_period",5.0).AsDouble(),.05,3600,.05,
                        value=>Edit(owner,document,"Change field period",next=>Region(next)["wind_field_period"]=value));
                    Number(parent,"Field seed",Get(region,"wind_field_seed",1).AsInt32(),0,2147483647,1,
                        value=>Edit(owner,document,"Change field seed",next=>Region(next)["wind_field_seed"]=(int)value));
                }
                if(fieldMode==6)Number(parent,"Field turbulence scale (m)",Get(region,"wind_field_scale",10.0).AsDouble(),.1,10000,.1,
                    value=>Edit(owner,document,"Change field scale",next=>Region(next)["wind_field_scale"]=value));
                if(fieldMode==7)
                {
                    int side=Math.Clamp(Get(region,"wind_field_grid_side",3).AsInt32(),2,16);
                    var grid=Get(region,"wind_field_grid",new Vector3[side*side]).AsVector3Array();
                    // The author can paint directional vectors on a compact grid;
                    // each click cycles through the compass plus calm.
                    var panel=new GridContainer{Columns=side};parent.AddChild(panel);
                    Vector3[] compass={Vector3.Zero,Vector3.Right,Vector3.Back,Vector3.Left,Vector3.Forward};
                    string[] symbols={"·","→","↓","←","↑"};
                    for(int n=0;n<side*side;n++)
                    {
                        int point=n;var vector=n<grid.Length?grid[n]:Vector3.Zero;
                        int direction=Array.FindIndex(compass,v=>v.IsEqualApprox(vector));if(direction<0)direction=0;
                        var paint=new Button{Text=symbols[direction],TooltipText="Cycle local wind vector"};panel.AddChild(paint);
                        paint.Pressed+=()=>Edit(owner,document,"Paint wind vector",next=>
                        {
                            var data=Region(next);var values=Get(data,"wind_field_grid",new Vector3[side*side]).AsVector3Array();
                            if(values.Length!=side*side)values=new Vector3[side*side];
                            int previous=Array.FindIndex(compass,v=>v.IsEqualApprox(values[point]));
                            int choice=(previous+1)%compass.Length;values[point]=compass[choice];data["wind_field_grid"]=values;
                            if(GodotObject.IsInstanceValid(paint))paint.Text=symbols[choice];
                        });
                    }
                }
            }
            if (overrides.ContainsKey("wind_velocity"))
                foreach (int axis in new[] { 0, 1, 2 })
                    Number(parent, "Local wind " + new[] {"X","Y","Z"}[axis],
                        overrides["wind_velocity"].AsVector3()[axis], -250, 250, .1,
                        value => Edit(owner, document, "Change local wind", next =>
                        {
                            var settings = Overrides(next);
                            var wind = settings["wind_velocity"].AsVector3();
                            wind[axis] = (float)value;
                            settings["wind_velocity"] = wind;
                        }));
        }
    }
}

