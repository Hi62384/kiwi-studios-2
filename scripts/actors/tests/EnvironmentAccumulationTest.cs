using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentAccumulationTest : Node
{
    private int _failures, _checks;
    private void RegionalMixedWeatherAndCurves()
    {
        using var climate=new EnvironmentClimate{weather=0,weather_intensity=1,temperature=10,humidity=.4,
            altitude_temperature_lapse=0,ground_wetness_enabled=true,ground_wetting_rate=1,ground_drying_rate=0,
            ground_snow_enabled=true,ground_snowfall_rate=1,ground_melt_rate=0,surface_solar_melt_influence=1};
        using var baseline=climate.evaluate(Vector3.Zero,1);
        using var local=new Settings{["temperature_offset"]=-4.0,["humidity_offset"]=.3,
            ["precipitation"]=new Vector3(.4f,.3f,.2f),["fog"]=.6,["dust"]=.8};
        using var region=new Settings{["id"]="mixed",["shape"]="Box",["center"]=Vector3.Zero,
            ["size"]=Vector3.One*10,["overrides"]=local};
        climate.regions.Add(region);
        using var state=climate.evaluate(Vector3.Zero,1);
        var regions=new System.Collections.Generic.List<EnvironmentPrecipitationField.Region>();
        using var authoredRegions=new Godot.Collections.Array{region};
        EnvironmentPrecipitationField.ReadRegions(authoredRegions,regions,true,climate);
        var sample=EnvironmentPrecipitationField.Sample(state["precipitation_base"].AsVector4(),
            EnvironmentPrecipitationField.Thermal(climate),regions,Vector3.Zero,
            baseline["humidity"].AsSingle(),Vector3.Zero,1,baseline["precipitation_global_atmosphere"].AsVector3());
        Check(sample.Amount.IsEqualApprox(new Vector3(.4f,.3f,.2f))&&
            Math.Abs(state["rain"].AsDouble()-sample.Amount.X)<.001&&
            Math.Abs(state["snow"].AsDouble()-sample.Amount.Y)<.001&&
            Math.Abs(state["hail"].AsDouble()-sample.Amount.Z)<.001,
            "Mixed local precipitation matches compiled surface weather");
        Check(Math.Abs(sample.Temperature-(baseline["temperature"].AsDouble()-4))<.001&&
            Math.Abs(sample.Humidity-state["humidity"].AsDouble())<.001&&
            Math.Abs(sample.Atmosphere.Y-state["fog"].AsDouble())<.001&&
            Math.Abs(sample.Atmosphere.Z-state["dust"].AsDouble())<.001,
            "Regional temperature humidity fog and dust overrides agree with surface climate");
        var field=new EnvironmentPrecipitationField();
        field.Prepare(authoredRegions,new Aabb(-Vector3.One*10,Vector3.One*20),state["precipitation_base"].AsVector4(),climate,1);
        Check(Math.Abs(field.Maximum(EnvironmentPrecipitationKind.Hail)-.2)<.001&&
            Math.Abs(field.Amount(Vector3.Zero,EnvironmentPrecipitationKind.Dust)-.8)<.001&&
            field.Amount(Vector3.Right*20,EnvironmentPrecipitationKind.Dust)==0,
            "Mixed local overrides allocate particle density and remain spatial");
        var history=new EnvironmentAccumulationHistory();
        using var overrides=new Settings();
        history.Prepare(climate,1,overrides);
        Check(history.Sample(climate,Vector3.Zero,1).X>0&&history.Sample(climate,Vector3.Right*20,1).X==0,
            "Direct regional precipitation reaches persistent surface history");
        history.Reset();
        Check(climate.validate().Length==0,"Regional mixed weather validates");
        local["humidity_offset"]=2;
        Check(climate.validate().Length>0,"Invalid humidity offsets are rejected");
        climate.regions.Clear();
        using var cue=new Settings{["time"]=0.0,["duration"]=4.0,["weather"]="Rain",["intensity"]=1.0};
        climate.schedule.Add(cue);
        climate.weather_transition_curve=2;
        using var easeIn=climate._scheduled_state(1);
        cue["curve"]=3;
        using var easeOut=climate._scheduled_state(1);
        cue["curve"]=1;
        using var linear=climate._scheduled_state(1);
        Check(Math.Abs(easeIn["rain"].AsDouble()-.0625)<.001&&Math.Abs(easeOut["rain"].AsDouble()-.4375)<.001&&
            Math.Abs(linear["rain"].AsDouble()-.25)<.001,"Weather curves preserve explicit per-cue easing and inherited defaults");
        Check(EnvironmentClimateOperations.TransitionWeight(0,3)==0&&EnvironmentClimateOperations.TransitionWeight(1,2)==1,
            "Weather curves reach exact transition endpoints");
    }

    private void ParticleFieldChannelParity()
    {
        using var climate=new EnvironmentClimate{temperature_precipitation=true,sleet_range=.6,altitude_temperature_lapse=.15};
        using var authored=new Godot.Collections.Array();
        for(int i=0;i<18;i++)
        {
            using var region=new Settings{["id"]="parity-"+i,["shape"]=i%2==0?"Box":"Ellipsoid",
                ["center"]=new Vector3((i%6-3)*4,0,(i/6-1)*4),["size"]=Vector3.One*11,
                ["priority"]=i,["blend_distance"]=2.0,
                ["overrides"]=new Settings{["precipitation"]=new Vector3(.1f+i*.03f,.7f-i*.02f,.2f),
                    ["temperature_offset"]=(double)(i%3-1),["dust"]=.6f}};
            authored.Add(region);
        }
        var regions=new System.Collections.Generic.List<EnvironmentPrecipitationField.Region>();
        EnvironmentPrecipitationField.ReadRegions(authored,regions);
        var field=new EnvironmentPrecipitationField();
        var global=new Vector4(.7f,.1f,.3f,1);
        var bounds=new Aabb(-Vector3.One*24,Vector3.One*48);
        bool parity=true;
        foreach(bool thermal in new[]{false,true})
        {
            climate.temperature_precipitation=thermal;
            field.Prepare(authored,bounds,global,climate,2,.3f);
            for(int i=0;i<140;i++)
            {
                var point=new Vector3((i%17-8)*2.1f,(i%9-4)*1.2f,(i%13-6)*2.4f);
                var expected=EnvironmentPrecipitationField.Sample(global,EnvironmentPrecipitationField.Thermal(climate),regions,point,time:2).Amount;
                for(int channel=0;channel<3;channel++)
                    parity &= Math.Abs(field.Amount(point,(EnvironmentPrecipitationKind)channel)-expected[channel])<.0001f;
            }
        }
        Check(parity,"Specialized precipitation channels match the shared evaluator across overlapping regions and thermal partitioning");
        using var dustOnly=new Godot.Collections.Array{new Settings{["id"]="dust-only",["shape"]="Box",["size"]=Vector3.One*20,
            ["overrides"]=new Settings{["dust"]=.8f}}};
        climate.temperature_precipitation=false;
        field.Prepare(dustOnly,bounds,global,climate,2,.3f);
        Check(field.SpatialFor(EnvironmentPrecipitationKind.Dust)&&!field.SpatialFor(EnvironmentPrecipitationKind.Rain)&&
            !field.SpatialFor(EnvironmentPrecipitationKind.Snow)&&!field.SpatialFor(EnvironmentPrecipitationKind.Hail),
            "Dust-only local controls do not force spatial sampling for uniform precipitation channels");
    }

    private void Check(bool passed, string message)
    {
        _checks++;
        GD.Print((passed ? "PASS " : "FAIL ") + message);
        if (!passed) _failures++;
    }

    public override async void _Ready()
    {
        try
        {
            using var climate = new EnvironmentClimate
            {
                ground_wetness_enabled = true, ground_wetting_rate = .5, ground_drying_rate = .25,
                puddles_enabled = true, puddle_fill_rate = .5, puddle_drain_rate = .25
            };
            using var values = new Settings { ["include_atmosphere"] = true, ["climate_weather"] = 1, ["climate_intensity"] = 1.0 };
            using var actor = new ActorData { id = "climate-history", values = values };
            using var track = new ActorAnimationTrack { path = new[] { "climate_weather" } };
            using var clear = new ActorKeyframe { time = 0, value = 1, interpolation = ActorKeyframe.Interpolation.STEP };
            using var rain = new ActorKeyframe { time = 4, value = 3, interpolation = ActorKeyframe.Interpolation.STEP };
            using var stop = new ActorKeyframe { time = 8, value = 1, interpolation = ActorKeyframe.Interpolation.STEP };
            track.keys.Add(clear); track.keys.Add(rain); track.keys.Add(stop); actor.animation_tracks.Add(track);
            using var clip = new ActorClip { actor_id = actor.id, start_time = 2, duration = 20 };
            using var overrides = new Settings();
            var history = new EnvironmentAccumulationHistory();
            Vector3 At(double time, float exposure = 1)
            {
                history.Prepare(climate, time, overrides, actor, clip);
                return history.Sample(climate, Vector3.Zero, exposure);
            }
            float wet = (float)(1 - Math.Exp(-2));
            float dry = wet * (float)Math.Exp(-.5);
            Check(At(6).IsZeroApprox(), "A rain key does not retroactively wet surfaces");
            Check(At(10).DistanceTo(new Vector3(wet, 0, wet)) < .001, "Wetness and puddles integrate the actual rain interval");
            Check(At(12).DistanceTo(new Vector3(dry, 0, dry)) < .001, "Clear weather dries ground and drains puddles after rain");
            Check(At(10).DistanceTo(new Vector3(wet, 0, wet)) < .001, "Rewind recovers exactly the previous surface state");
            Check(At(10, 0).IsZeroApprox() && At(10, .5f).X < wet, "Partial and full shelter reduce historical rainfall");
            int revision = history.Revision;
            rain.time = 5;
            Check(At(10).X < wet && history.Revision != revision, "Earlier key edits invalidate history at an unchanged playhead");
            rain.time = 4;
            clip.source_offset = 8; clip.playback_speed = -1;
            Check(Math.Abs(At(6).X - wet) < .001, "Reversed clip integrates mapped key boundaries");
            clip.source_offset = 0; clip.playback_speed = 2;
            Check(Math.Abs(At(6).X - (1 - Math.Exp(-1))) < .001, "Retimed clip uses scene duration rather than source duration");
            history.Reset();
            clip.source_offset = 0; clip.playback_speed = 1;
            long scope = EnvironmentAccumulationHistory.AuthoredSignature(actor, clip, null);
            actor.animation_time = 6;
            Check(EnvironmentAccumulationHistory.AuthoredSignature(actor, clip, null) == scope,
                "Scene bake fingerprint ignores the playhead's sampled value");
            var sceneKeys = new[] { new EnvironmentSurfaceBake.SampleKey(Vector3.Zero, Vector3.Zero, 100) };
            using var sceneBake = EnvironmentSurfaceBake.Create(climate.surface_signature(), sceneKeys, new[] { 240 }, scope);
            var expectedScene = At(10);
            sceneBake.samples[0] = expectedScene;
            actor.set_value(EnvironmentAccumulationHistory.SceneBakeProperty, sceneBake);
            history.Prepare(climate, 10, overrides, actor, clip);
            Check(history.Sample(climate, Vector3.Zero, 1).IsEqualApprox(expectedScene) && history.BakedHits == 1,
                "Scene-local bake replays keyed weather on a nonzero-start clip");
            history.Prepare(climate, 9, overrides, actor, clip);
            Check(history.Sample(climate, Vector3.Zero, 1).X < expectedScene.X && history.BakedHits == 0,
                "Unbaked scene time falls back to keyed live history");
            rain.time = 5;
            Check(At(10).X < expectedScene.X && history.BakedHits == 0, "Changed weather keys invalidate scene-local bake");
            rain.time = 4;
            clip.playback_speed = 2;
            Check(!sceneBake.Valid(climate.surface_signature(), EnvironmentAccumulationHistory.AuthoredSignature(actor, clip, null)),
                "Clip retiming invalidates scene-local bake");
            clip.playback_speed = 1;
            var path = "user://environment_scene_bake_test.tres";
            Check(ResourceSaver.Save(actor, path) == Error.Ok, "Scene-local bake saves with its actor");
            using (var restoredActor = ResourceLoader.Load<ActorData>(path, cacheMode: ResourceLoader.CacheMode.Ignore))
            {
                history.Prepare(climate, 10, overrides, restoredActor, clip);
                Check(restoredActor != null && history.Sample(climate, Vector3.Zero, 1).IsEqualApprox(expectedScene) &&
                    history.BakedHits == 1, "Saved actor bake replays after resource reload");
            }
            DirAccess.RemoveAbsolute(path);
            actor.values.Remove(EnvironmentAccumulationHistory.SceneBakeProperty);
            actor.animation_time = double.NaN;
            history.Reset();

            using var cold = new EnvironmentClimate
            {
                ground_snow_enabled = true, ground_initial_snow = 1, ground_melt_rate = .5,
                temperature = 0, season = 1, ground_wetness_enabled = true,
                puddles_enabled = true, puddle_fill_rate = .5, puddle_drain_rate = 0
            };
            history.Prepare(cold, 1, overrides);
            var melted = history.Sample(cold, Vector3.Zero, 1);
            Check(melted.Y < .02f && melted.X > .4f && melted.Z > .2f, "Warm snow transfers meltwater to wetness and puddles");
            Check(history.Sample(cold, Vector3.Zero, 0).Y < .02f, "Shelter does not delete authored initial snow before melting");
            cold.puddle_drain_rate = .4;
            history.Prepare(cold, 100, overrides);
            var dried = history.Sample(cold, Vector3.Zero, 1);
            Check(dried.X < .001f && dried.Y < .001f && dried.Z < .001f, "Old meltwater drains and dries during a long warm interval");
            cold.procedural_weather = true; cold.weather_interval = 1; cold.weather_transition = .5;
            history.Prepare(cold, 100000, overrides);
            Check(history.IntervalCount <= EnvironmentAccumulationHistory.MaximumIntervals, "Long procedural history retains a bounded interval budget");
            history.Reset();
            await AtmosphereAndSurfaces();
            MovingShelter();
            BakeAndProfile();
            HistoricalBoxesAndEvaporation();
            HistoricalShapeCoverage();
            BakedShelterTracks();
            SolarAndRainMelt();
            RoadDrainage();
            WindFieldsAndDirectedClimate();
            PresetsSeasonsAndWater();
            MovingWeatherAndTransport();
            PaintedWeatherRegions();
            await CelestialAndInheritedWeather();
            SeasonalProfilesAndVariableWeather();
            await CustomSkyAndPortableClimate();
            FieldDiagnostics();
            DustAndHailImpacts();
            RegionalMixedWeatherAndCurves();
            ParticleFieldChannelParity();
        }
        catch (Exception exception) { GD.PushError(exception.ToString()); _failures++; }
        GD.Print($"ENVIRONMENT_ACCUMULATION checks={_checks} failures={_failures}");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }

    // Compatibility queues radiance initialization. A temporary sky must
    // survive a drawn frame before this fixture switches or releases it.
    private async System.Threading.Tasks.Task DrawSkyFrame()
    {
        if (DisplayServer.GetName() != "headless")
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }

    private async System.Threading.Tasks.Task CustomSkyAndPortableClimate()
    {
        using var shader=new Shader{Code="shader_type sky; uniform float kiwi_env_time=7.0; uniform float kiwi_env_cloud_coverage=0.25; uniform vec3 kiwi_env_sun_direction=vec3(0.0,1.0,0.0); uniform float untouched=0.2; void sky(){ COLOR=vec3(kiwi_env_cloud_coverage,abs(kiwi_env_sun_direction.y),fract(kiwi_env_time+untouched)); }"};
        using var original=new ShaderMaterial{Shader=shader};
        original.SetShaderParameter("untouched",.37f);
        original.SetShaderParameter("kiwi_env_time",7f);
        using var originalSky=new Sky{SkyMaterial=original};
        using var world=new Godot.Environment{BackgroundMode=Godot.Environment.BGMode.Sky,Sky=originalSky};
        using var climate=new EnvironmentClimate{weather=2,weather_intensity=1,cloud_coverage=.8,sky_control_mode=3,night_sky_enabled=true};
        using var state=climate.apply_environment(world,2,Vector3.Zero);
        var compatible=world.Sky?.SkyMaterial as ShaderMaterial;
        Check(compatible!=null&&compatible!=original&&compatible.Shader==shader&&
            Math.Abs(compatible.GetShaderParameter("kiwi_env_time").AsDouble()-2)<.001&&
            Math.Abs(compatible.GetShaderParameter("kiwi_env_cloud_coverage").AsDouble()-.8)<.001&&
            Math.Abs(compatible.GetShaderParameter("untouched").AsDouble()-.37)<.001,
            "Compatible custom sky drives only declared environment parameters on a private material");
        Check(Math.Abs(original.GetShaderParameter("kiwi_env_time").AsDouble()-7)<.001,
            "Compatible sky leaves the authored shader material untouched");
        using var rewind=climate.apply_environment(world,1,Vector3.Zero);
        Check(compatible==world.Sky?.SkyMaterial&&Math.Abs(compatible!.GetShaderParameter("kiwi_env_time").AsDouble()-1)<.001,
            "Compatible sky reuses the same private material while seeking");
        await DrawSkyFrame();
        climate.sky_control_mode=2;
        using var preserved=climate.apply_environment(world,3,Vector3.Zero);
        Check(world.Sky==originalSky&&world.Sky.SkyMaterial==original,"Preserve mode restores the exact authored sky");
        climate.sky_control_mode=1;climate.sky_palette_enabled=true;climate.sky_zenith=Colors.Purple;
        using var dynamicState=climate.apply_environment(world,4,Vector3.Zero);
        Check(world.Sky!=originalSky&&EnvironmentCelestialSky.Procedural(world)!=null,"Dynamic mode explicitly substitutes a procedural sky");
        await DrawSkyFrame();
        climate.sky_control_mode=0;
        using var automatic=climate.apply_environment(world,5,Vector3.Zero);
        Check(world.Sky==originalSky&&world.Sky.SkyMaterial==original,"Automatic mode restores and protects a custom sky");

        using var region=new Settings{["id"]="portable",["shape"]="Sphere",["size"]=Vector3.One*20,
            ["overrides"]=new Settings{["weather"]="Rain",["weather_intensity"]=.4}};
        climate.regions.Add(region);
        using var bake=EnvironmentSurfaceBake.Create(climate.surface_signature(),new[]{new EnvironmentSurfaceBake.SampleKey(Vector3.Zero,Vector3.Zero,100)},new[]{0});
        climate.surface_bake=bake;
        using var preset=EnvironmentClimatePresets.Snapshot(climate);
        Check(preset.surface_bake==null&&preset.regions.Count==1&&preset.sky_zenith==Colors.Purple,
            "Reusable climate snapshot retains authored regions and appearance but excludes geometry-specific bake");
        preset.regions[0]["name"]="Different name";
        Check(!climate.regions[0].ContainsKey("name"),"Preset edits do not modify the original region");
        using var store=KiwiClipboardStore.open_store("user://weather_presets_"+ActorData.new_id());
        try
        {
            string id=store.save(preset,"Weather preset");
            Check(id.Length>0,"Climate preset is captured by the existing Super Clipboard");
            if(id.Length>0)
            {
                using var loaded=ResourceLoader.Load<EnvironmentClimate>(store.entry_path(id),cacheMode:ResourceLoader.CacheMode.Ignore);
                Check(loaded!=null&&ActorProjectFilePickerOperations.Matches(loaded,"EnvironmentClimate")&&
                    loaded.surface_bake==null&&loaded.regions.Count==1&&loaded.sky_zenith==Colors.Purple,
                    "Portable climate reloads as a compatible project-picker resource");
                Check(store.rename(id,"Renamed weather preset")&&store.move(new[]{id},"default",true)&&store.delete(new[]{id}),
                    "Existing clipboard operations rename, duplicate and delete custom climate presets");
            }
        }
        finally{store.close();}
    }

    private void SeasonalProfilesAndVariableWeather()
    {
        using var climate=new EnvironmentClimate {weather=2,weather_intensity=1,temperature=10,humidity=.5,
            season=0,season_progress=.5,season_temperature_profile=new Vector4(0,20,0,-20),
            season_humidity_profile=new Vector4(0,.2f,0,-.2f),season_precipitation_profile=new Vector4(.2f,.8f,1,1),
            ground_wetness_enabled=true,ground_wetting_rate=.5,ground_drying_rate=0};
        using var mid=climate.evaluate(Vector3.Zero,0);
        Check(Math.Abs(mid["temperature"].AsDouble()-20)<.001&&Math.Abs(mid["humidity"].AsDouble()-.6)<.001&&
            Math.Abs(mid["rain"].AsDouble()-.5)<.001,"Seasonal profiles interpolate temperature, humidity and real precipitation");
        using var empty=new Settings();var history=new EnvironmentAccumulationHistory();history.Prepare(climate,2,empty);
        Check(Math.Abs(history.Sample(climate,Vector3.Zero,1).X-(1-Math.Exp(-.5)))<.001,
            "Seasonal precipitation profile changes historical wetness");
        climate.season_year_length_seconds=8;
        using var summer=climate.evaluate(Vector3.Zero,1);
        using var repeat=climate.evaluate(Vector3.Zero,9);
        Check(Math.Abs(summer["season_phase"].AsDouble()-1)<.001&&
            summer["season_phase"].AsDouble()==repeat["season_phase"].AsDouble(),
            "Season cycle repeats on the authored timeline rather than real time");
        climate.time_paused=true;
        using var paused=climate.evaluate(Vector3.Zero,5);
        Check(Math.Abs(paused["season_phase"].AsDouble()-.5)<.001,"Pausing the environmental clock holds the seasonal cycle");
        using var directed=new Settings{["climate_season_phase"]=3.5,["climate_wind_direction"]=Vector3.Forward,
            ["climate_wind_speed"]=8.0,["climate_gust"]=0.0,["climate_fog"]=.8,["climate_intensity"]=.7};
        using var keyed=climate.evaluate(Vector3.Zero,2,double.NaN,directed);
        Check(Math.Abs(keyed["season_phase"].AsDouble()-3.5)<.001&&
            keyed["wind_velocity"].AsVector3().IsEqualApprox(Vector3.Forward*8)&&
            Math.Abs(keyed["fog"].AsDouble()-.8)<.001&&Math.Abs(keyed["rain"].AsDouble()-.7)<.001,
            "Directed seasonal phase, wind direction, fog and weather intensity override automatic profiles");
        climate.atmospheric_extinction=.1;
        using var hazy=climate.evaluate(Vector3.Zero,2,double.NaN,directed);
        Check(hazy["weather_fog_density"].AsDouble()>keyed["weather_fog_density"].AsDouble()&&
            hazy["direct_sun_transmission"].AsDouble()<keyed["direct_sun_transmission"].AsDouble(),
            "Atmospheric extinction drives visibility and light transmission");
        climate.weather_interval=5;climate.weather_max_interval=15;climate.weather_transition=1;
        climate.procedural_weather=true;climate.time_paused=false;
        bool varied=false,valid=true,seekable=true;
        for(long slot=-20;slot<40;slot++)
        {
            double start=EnvironmentClimateOperations.ProceduralBoundary(climate,slot);
            double duration=EnvironmentClimateOperations.ProceduralBoundary(climate,slot+1)-start;
            valid&=duration>=5-1e-8&&duration<=15+1e-8;
            varied|=Math.Abs(duration-10)>.01;
            seekable&=EnvironmentClimateOperations.ProceduralSlot(climate,start+duration*.5)==slot;
        }
        Check(valid&&varied&&seekable,"Variable procedural duration is bounded and random-access deterministic");
        double time=EnvironmentClimateOperations.ProceduralBoundary(climate,8)+.5;
        using var first=climate._procedural_state(time);using var elsewhere=climate._procedural_state(1);
        using var again=climate._procedural_state(time);
        Check(first["rain"].AsDouble()==again["rain"].AsDouble()&&first["weather"].AsString()==again["weather"].AsString(),
            "Procedural transitions reproduce after arbitrary backward seeks");
        var boundaries=EnvironmentAccumulationHistory.Boundaries(climate,0,time+2);
        Check(Array.Exists(boundaries,b=>Math.Abs(b-EnvironmentClimateOperations.ProceduralBoundary(climate,8))<.00001),
            "Surface history uses the exact same variable weather transition boundaries");
        Check(climate.validate().Length==0,"Season profiles and variable weather duration settings validate");
        climate.weather_max_interval=2;
        Check(climate.validate().Length>0,"Invalid procedural duration bounds are rejected");
    }

    private async System.Threading.Tasks.Task CelestialAndInheritedWeather()
    {
        using var climate = new EnvironmentClimate {time_mode=0,time_of_day=12,night_sky_enabled=true,
            star_twinkle=.8,star_seed=7,star_color_variation=.3,moon_brightness=2,
            moon_color=new Color(.8f,.4f,.2f),sun_disk_diameter=.53,sun_disk_brightness=1.5};
        using var before=climate.evaluate(Vector3.Zero,0);
        climate.north_orientation=90;
        using var rotated=climate.evaluate(Vector3.Zero,0);
        Check(rotated["sun_direction"].AsVector3().IsEqualApprox(before["sun_direction"].AsVector3().Rotated(Vector3.Up,-Mathf.Pi/2)),
            "Geographic north rotates automatic solar azimuth without changing elevation");
        climate.time_of_day=0;
        using var environment=climate.make_environment(2);
        using var options=new Settings();
        using var early=climate.apply_environment(environment,2,Vector3.Zero,options);
        using var later=climate.apply_environment(environment,5,Vector3.Zero,options);
        using var rewind=climate.apply_environment(environment,2,Vector3.Zero,options);
        Check(early["star_twinkle_phase"].AsSingle()!=later["star_twinkle_phase"].AsSingle() &&
            early["star_twinkle_phase"].AsSingle()==rewind["star_twinkle_phase"].AsSingle(),
            "Star twinkling follows deterministic scene time and rewinds");
        var program=environment.Sky?.SkyMaterial as ShaderMaterial;
        Check(program!=null && program.GetShaderParameter("star_seed").AsInt32()==7 &&
            Math.Abs(program.GetShaderParameter("sun_disk_radius").AsSingle()-Mathf.DegToRad(.53f*.5f))<.0001f,
            "Celestial seed and angular sun size reach the real sky shader");
        climate.moon_enabled=false;
        using var noMoon=climate.apply_environment(environment,2,Vector3.Zero,options);
        Check(!noMoon.ContainsKey("moon_energy") && program!=null &&
            !program.GetShaderParameter("show_moon").AsBool() && program.GetShaderParameter("show_stars").AsBool(),
            "Moon disk and light disable independently of stars");
        Check(climate.validate().Length==0,"Extended celestial settings validate");
        await DrawSkyFrame();

        climate.weather=2;climate.weather_intensity=1;climate.ground_wetness_enabled=true;
        climate.ground_wetting_rate=.5;climate.ground_drying_rate=0;
        using var region=new Settings{["id"]="inherit",["shape"]="Box",["size"]=Vector3.One*20,
            ["overrides"]=new Settings{["weather_intensity"]=.25,["cloud_coverage"]=.1}};
        climate.regions.Add(region);
        using var inside=climate.evaluate(Vector3.Zero,0);
        Check(Math.Abs(inside["rain"].AsSingle()-.25f)<.001f && Math.Abs(inside["cloud_coverage"].AsSingle()-.1f)<.001f,
            "Inherited local intensity changes actual rainfall and explicit cloud coverage wins");
        var field=new EnvironmentPrecipitationField();
        using var regions=new Godot.Collections.Array();regions.Add(region);
        field.Prepare(regions,new Aabb(-Vector3.One*10,Vector3.One*20),new Vector4(1,0,0,18),climate);
        Check(Math.Abs(field.Amount(Vector3.Zero,EnvironmentPrecipitationKind.Rain)-.25f)<.001f,
            "Visual precipitation uses the same inherited multiplier as the climate evaluator");
        var history=new EnvironmentAccumulationHistory();history.Prepare(climate,2,options);
        Check(Math.Abs(history.Sample(climate,Vector3.Zero,1).X-(1-Math.Exp(-.25)))<.001,
            "Historical wetness uses the same inherited multiplier");
        using var local=region["overrides"].AsGodotDictionary();
        local["weather"]="Snow";local["weather_intensity"]=.6;
        using var snow=climate.evaluate(Vector3.Zero,0);
        Check(Math.Abs(snow["snow"].AsSingle()-.6f)<.001f && Math.Abs(snow["cloud_coverage"].AsSingle()-.1f)<.001f,
            "Authored local cloud coverage is not overwritten by a regional weather preset");
    }

    private void PaintedWeatherRegions()
    {
        using var climate = new EnvironmentClimate
        {
            weather = 0, weather_intensity = 0, ground_wetness_enabled = true,
            ground_wetting_rate = .5, ground_drying_rate = 0, gust_strength = 0
        };
        using var mask = new Settings
        {
            ["id"] = "mask", ["shape"] = "PaintedMask", ["center"] = Vector3.Zero,
            ["size"] = new Vector3(10,10,10), ["coverage_side"] = 2,
            ["coverage_values"] = new[] {0f,1f,0f,1f},
            ["overrides"] = new Settings { ["weather"] = "Rain", ["weather_intensity"] = 1.0, ["wind_velocity"] = Vector3.Right*10 }
        };
        climate.regions.Add(mask);
        Check(climate.validate().Length == 0, "Painted weather masks accept normalized scalar coverage");
        using var middle = climate.evaluate(Vector3.Zero, 0);
        using var high = climate.evaluate(new Vector3(0, 100, 0), 0);
        using var outside = climate.evaluate(new Vector3(6, 0, 0), 0);
        Check(Math.Abs(middle["rain"].AsSingle()-.5f)<.001f &&
            Math.Abs(high["rain"].AsSingle()-.5f)<.001f && outside["rain"].AsSingle()==0,
            "Painted terrain masks interpolate continuously and extend vertically");
        Check(Math.Abs(middle["wind_velocity"].AsVector3().X-6)<.001f,
            "Painted coverage blends the shared local wind field");
        var field = new EnvironmentPrecipitationField();
        using var regions = new Godot.Collections.Array(); regions.Add(mask);
        field.Prepare(regions, new Aabb(new Vector3(-5,90,-5), new Vector3(10,20,10)),
            new Vector4(0,0,0,18), climate);
        Check(Math.Abs(field.Amount(new Vector3(0,100,0), EnvironmentPrecipitationKind.Rain)-.5f)<.001f,
            "Precipitation broadphase keeps painted masks above terrain");
        using var overrides = new Settings();
        var history = new EnvironmentAccumulationHistory();
        history.Prepare(climate, 2, overrides);
        Check(Math.Abs(history.Sample(climate, Vector3.Zero, 1).X-(1-Math.Exp(-.5)))<.001,
            "Surface accumulation integrates painted coverage rather than the containing box");
        mask["region_motion_enabled"] = true; mask["region_motion_offset"] = Vector3.Right*10;
        mask["region_motion_start"] = 0.0; mask["region_motion_end"] = 2.0;
        using var shifted = climate.evaluate(new Vector3(10,0,0), 2);
        using var old = climate.evaluate(Vector3.Zero, 2);
        Check(Math.Abs(shifted["rain"].AsSingle()-.5f)<.001f && old["rain"].AsSingle()==0,
            "Animated painted regions translate without modifying authored samples");
        mask["region_motion_enabled"] = false;
        using var volume = new Settings
        {
            ["id"]="volume",["shape"]="CustomVolume",["center"]=Vector3.Zero,["size"]=Vector3.One*10,
            ["coverage_side"]=2, ["coverage_values"]=new[]{0f,0f,0f,0f,1f,1f,1f,1f}, ["priority"]=10,
            ["overrides"]=new Settings{["weather"]="Snow",["weather_intensity"]=1.0}
        };
        climate.regions.Add(volume);
        using var mixed = climate.evaluate(Vector3.Zero, 0);
        using var top = climate.evaluate(new Vector3(0,5,0), 0);
        using var above = climate.evaluate(new Vector3(0,6,0), 0);
        Check(Math.Abs(mixed["rain"].AsSingle()-.25f)<.001f && Math.Abs(mixed["snow"].AsSingle()-.5f)<.001f &&
            top["snow"].AsSingle()>.999f && above["snow"].AsSingle()==0,
            "Custom volumes trilinearly blend height and honor overlapping region priority");
        var before = climate.surface_signature();
        volume["coverage_values"] = new[]{0f,0f,0f,0f,0f,0f,0f,0f};
        Check(climate.surface_signature()!=before, "Coverage edits invalidate authored climate caches and bakes");
        volume["coverage_values"] = new[]{float.NaN};
        Check(climate.validate().Length>0, "Malformed coverage fields are rejected");
        volume["coverage_values"] = new[]{0f,0f,0f,0f,1f,1f,1f,1f};
        string path = "user://environment_mask_test.tres";
        Check(ResourceSaver.Save(climate,path)==Error.Ok, "Weather coverage lattices serialize");
        using var restored = ResourceLoader.Load<EnvironmentClimate>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        using var restoredState = restored.evaluate(Vector3.Zero,0);
        Check(restored.validate().Length==0 && Math.Abs(restoredState["snow"].AsSingle()-.5f)<.001f,
            "Saved painted masks and custom volumes restore their spatial behavior");
        DirAccess.RemoveAbsolute(path);
    }

    private void BakedShelterTracks()
    {
        using var physics=new KiwiTimelinePhysics{signature="weather-physics-test"};
        using var bake=new Settings{["signature"]=physics.signature,["from"]=0.0,["to"]=4.0,["rate"]=1.0};
        using var frames=new Godot.Collections.Array();
        var triangle=new[]{new Vector3(-2,5,-2),new Vector3(2,5,-2),new Vector3(-2,5,2)};
        for(int index=0;index<5;index++)
        {
            Vector3 offset=Vector3.Right*index*2;
            frames.Add(new Settings{["initialized"]=true,["active"]=true,["pose"]=new Transform3D(Basis.Identity,Vector3.Up*5+offset),
                ["points"]=System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(triangle,p=>p+offset)),
                ["velocities"]=Array.Empty<Vector3>(),["bones"]=new Settings()});
        }
        bake["frames"]=frames;
        using var actor=new ActorData{id="baked-roof"};
        using var clip=new ActorClip{actor_id=actor.id,start_time=0,duration=4};
        var cache=new EnvironmentBakedShelterCache();
        try
        {
            cache.Begin();var track=cache.Get(actor,clip,physics,bake,3);cache.End();
            Check(track!=null&&track.TrySample(1.5,out var at)&&Math.Abs(at.Pose.Origin.X-3)<.001f,
                "Existing physics bake frames provide interpolated historical poses");
            if(track==null)return;
            int[] faces={0,1,2};
            EnvironmentAnimatedOcclusion.BoxFrame[] At(double time)
            {
                if(!track.TrySample(time,out var sample))return Array.Empty<EnvironmentAnimatedOcclusion.BoxFrame>();
                var frame=EnvironmentBakedShelterTrack.TriangleFrame(sample,faces,Transform3D.Identity,Vector3.Up);
                return frame is { } shape?new[]{shape}:Array.Empty<EnvironmentAnimatedOcclusion.BoxFrame>();
            }
            Check(At(0)[0].Covers(new Vector3(-1,0,-1))&&!At(0)[0].Covers(new Vector3(1,0,1))&&
                !At(4)[0].Covers(new Vector3(-1,0,-1))&&At(4)[0].Covers(new Vector3(7,0,-1)),
                "Baked deforming cloth triangles preserve the changing actual opening and footprint");
            using var climate=new EnvironmentClimate{weather=2,weather_intensity=1,ground_wetness_enabled=true,ground_wetting_rate=.5,ground_drying_rate=0};
            using var overrides=new Settings();
            var history=new EnvironmentAccumulationHistory();
            var occlusion=new EnvironmentAnimatedOcclusion(track.Signature,track.Times,At,Array.Empty<Rid>());
            history.Prepare(climate,4,overrides,animatedOcclusion:occlusion);
            var early=history.Sample(climate,new Vector3(-1,0,-1),1);
            var outside=history.Sample(climate,new Vector3(0,0,8),1);
            Check(early.X>0&&early.X<outside.X,"Baked moving cloth reduces rainfall only during its historical coverage");
            history.Prepare(climate,1,overrides,animatedOcclusion:occlusion);
            history.Prepare(climate,4,overrides,animatedOcclusion:occlusion);
            Check(history.Sample(climate,new Vector3(-1,0,-1),1).IsEqualApprox(early),"Baked deformation exposure reproduces on rewind");
            cache.Begin();var reused=cache.Get(actor,clip,physics,bake,3);cache.End();
            Check(ReferenceEquals(track,reused),"Compact bake samples are reused instead of reading the original cache each weather update");
            actor.EmitChanged();cache.Begin();var rebuilt=cache.Get(actor,clip,physics,bake,3);cache.End();
            Check(rebuilt!=null&&!ReferenceEquals(track,rebuilt)&&rebuilt.Signature==track.Signature,
                "Authored bake changes invalidate and rebuild compact historical geometry");
            bake["signature"]="stale";cache.Begin();var stale=cache.Get(actor,clip,physics,bake,3);cache.End();
            Check(stale==null,"Stale physics bakes never substitute historical weather occlusion");
            bake["signature"]=physics.signature;clip.duration=6;cache.Begin();var partial=cache.Get(actor,clip,physics,bake,3);cache.End();
            Check(partial==null,"Incomplete bake intervals retain the current-geometry fallback");
        }
        finally{cache.Clear();physics.dispose();}
    }

    private void HistoricalShapeCoverage()
    {
        using var climate = new EnvironmentClimate {weather=2,weather_intensity=1,ground_wetness_enabled=true,
            ground_wetting_rate=.5,ground_drying_rate=0};
        using var overrides=new Settings();
        var history=new EnvironmentAccumulationHistory();
        var inverse=new Transform3D(Basis.Identity,Vector3.Up*5).AffineInverse();
        var sphere=new EnvironmentAnimatedOcclusion.BoxFrame(inverse,Vector3.Up,Vector3.One*2)
            {Kind=EnvironmentAnimatedOcclusion.ShapeKind.Sphere};
        Check(sphere.Covers(Vector3.Zero)&&!sphere.Covers(new Vector3(1.8f,0,1.8f)),
            "Historical spherical occlusion rejects empty corners of its bounding box");
        var cylinder=new EnvironmentAnimatedOcclusion.BoxFrame(inverse,Vector3.Up,new Vector3(2,1,2))
            {Kind=EnvironmentAnimatedOcclusion.ShapeKind.Cylinder};
        Check(cylinder.Covers(Vector3.Right*1.9f)&&!cylinder.Covers(new Vector3(1.8f,0,1.8f)),
            "Historical cylinder intersects the radial wall and finite caps");
        var capsule=new EnvironmentAnimatedOcclusion.BoxFrame(inverse,Vector3.Up,new Vector3(1,3,1))
            {Kind=EnvironmentAnimatedOcclusion.ShapeKind.Capsule};
        Check(capsule.Covers(Vector3.Right*.8f)&&!capsule.Covers(new Vector3(.9f,0,.9f)),
            "Historical capsule combines a finite cylinder and rounded end caps");
        Vector3[] tetra={new(-2,0,-2),new(2,0,-2),new(-2,0,2),new(-2,2,-2)};
        var planes=EnvironmentAnimatedOcclusion.ConvexPlanes(tetra);
        var convex=new EnvironmentAnimatedOcclusion.BoxFrame(inverse,Vector3.Up,Vector3.One*2)
            {Kind=EnvironmentAnimatedOcclusion.ShapeKind.Convex,Planes=planes};
        Check(planes.Length==4&&convex.Covers(new Vector3(-1,0,-1))&&!convex.Covers(new Vector3(1,0,1)),
            "Historical convex hull planes preserve the actual sloped footprint");
        var mesh=new EnvironmentAnimatedOcclusion.BoxFrame(inverse,Vector3.Up,new Vector3(2,.1f,2))
            {Kind=EnvironmentAnimatedOcclusion.ShapeKind.Triangles,Faces=new[]{new Vector3(-2,0,-2),new Vector3(2,0,-2),new Vector3(-2,0,2)}};
        Check(mesh.Covers(new Vector3(-1,0,-1))&&!mesh.Covers(new Vector3(1,0,1)),
            "Historical triangle occlusion preserves openings instead of using solid bounds");
        var geometry=new EnvironmentAnimatedOcclusion(11,new[]{2.0},time=>time<2?new[]{sphere}:new[]{mesh},Array.Empty<Rid>());
        history.Prepare(climate,4,overrides,animatedOcclusion:geometry);
        var covered=history.Sample(climate,new Vector3(-1,0,-1),1);
        var partlyCovered=history.Sample(climate,new Vector3(1,0,1),1);
        Check(covered.X<.001f&&Math.Abs(partlyCovered.X-(1-Math.Exp(-1)))<.001f,
            "History uses the actual shape coverage across authored collider events");
        history.Prepare(climate,1,overrides,animatedOcclusion:geometry);
        Check(history.Sample(climate,new Vector3(1,0,1),1).X<.001f,"Earlier spherical exposure is restored when rewinding");
        history.Prepare(climate,4,overrides,animatedOcclusion:geometry);
        Check(history.Sample(climate,new Vector3(1,0,1),1).IsEqualApprox(partlyCovered),
            "Mixed-shape historical exposure replay is deterministic");
    }

    private void HistoricalBoxesAndEvaporation()
    {
        using var climate = new EnvironmentClimate
        {
            weather = 2, weather_intensity = 1, ground_wetness_enabled = true, ground_wetting_rate = .5,
            ground_drying_rate = 0, puddles_enabled = true, puddle_fill_rate = .5, puddle_drain_rate = 0
        };
        using var overrides = new Settings();
        var history = new EnvironmentAccumulationHistory();
        var geometry = new EnvironmentAnimatedOcclusion(987, new[] { 2.0 }, time =>
        {
            var center = time < 2 ? new Vector3(0, 5, 0) : new Vector3(10, 5, 0);
            var inverse = new Transform3D(Basis.Identity, center).AffineInverse();
            return new[] { new EnvironmentAnimatedOcclusion.BoxFrame(inverse, Vector3.Up, new Vector3(2,.2f,2)) };
        }, Array.Empty<Rid>());
        history.Prepare(climate, 4, overrides, animatedOcclusion: geometry);
        var formerlyCovered = history.Sample(climate, Vector3.Zero, 1);
        var alwaysOpen = history.Sample(climate, Vector3.Left * 10, 1);
        var newlyCovered = history.Sample(climate, Vector3.Right * 10, 1);
        Check(Math.Abs(formerlyCovered.X - (1 - Math.Exp(-1))) < .001 &&
            formerlyCovered.IsEqualApprox(newlyCovered) && alwaysOpen.X > formerlyCovered.X,
            "Historical rigid collision boxes block only their actual interval of exposure");
        history.Prepare(climate, 1, overrides, animatedOcclusion: geometry);
        Check(history.Sample(climate, Vector3.Zero, 1).IsZeroApprox(), "Historical box replay is deterministic before motion");
        history.Prepare(climate, 4, overrides, animatedOcclusion: geometry);
        Check(history.Sample(climate, Vector3.Zero, 1).IsEqualApprox(formerlyCovered), "Historical box coverage survives a backward seek");
        history.Reset();

        climate.weather = 0; climate.ground_initial_wetness = 1; climate.ground_drying_rate = .5;
        climate.surface_evaporation_influence = 1; climate.humidity = .95; climate.wind_speed = 0;
        history.Prepare(climate, 2, overrides);
        var humid = history.Sample(climate, Vector3.Zero, 1);
        climate.humidity = .05; climate.wind_speed = 20;
        history.Prepare(climate, 2, overrides);
        var dry = history.Sample(climate, Vector3.Zero, 1);
        Check(dry.X < humid.X * .5f, "Warm, dry wind increases surface evaporation compared with still humid air");
        history.Reset();

        climate.weather = 7; climate.weather_intensity = 1; climate.temperature = -20;
        climate.ground_initial_wetness = 0; climate.ground_snow_enabled = true;
        climate.ground_snowfall_rate = 1; climate.season = 3;
        history.Prepare(climate, 2, overrides);
        Check(history.Sample(climate, Vector3.Zero, 1).Y > .5f, "Cold hail contributes to frozen accumulation");
        climate.temperature = 30; climate.season = 1;
        history.Prepare(climate, 2, overrides);
        var meltedHail = history.Sample(climate, Vector3.Zero, 1);
        Check(meltedHail.X > .1f && meltedHail.Y < .001f && meltedHail.Z > .1f, "Warm hail contributes liquid accumulation");
        history.Reset();
    }

    private void SolarAndRainMelt()
    {
        using var climate = new EnvironmentClimate { ground_snow_enabled = true, ground_initial_snow = 1,
            ground_melt_rate = .2, temperature = -9, season = 1, cloud_coverage = 0,
            manual_sun_enabled = true, sun_elevation = 90, ground_wetness_enabled = true,
            ground_wetting_rate = 0, ground_drying_rate = 0, puddles_enabled = true, puddle_drain_rate = 0 };
        using var overrides = new Settings();
        var history = new EnvironmentAccumulationHistory();
        Vector3 At(Vector3 point, float exposure = 1, double time = 1)
        {
            history.Prepare(climate, time, overrides);
            return history.Sample(climate, point, exposure);
        }
        var original = At(Vector3.Zero);
        long signature = climate.surface_signature();
        climate.surface_solar_melt_influence = 1;
        var sunny = At(Vector3.Zero);
        Check(climate.surface_signature() != signature && sunny.Y < original.Y * .5f && sunny.X > original.X && sunny.Z > original.Z,
            "Optional solar heating accelerates snowmelt and contributes meltwater, invalidating old bakes");
        Check(At(Vector3.Zero, 0).IsEqualApprox(original), "Sheltered snow receives ambient but not direct solar melting");
        climate.sun_elevation = -90;
        Check(At(Vector3.Zero).IsEqualApprox(original), "Nighttime sunlight cannot melt snow");
        climate.sun_elevation = 90;
        climate.regions.Add(new Settings { ["id"] = "shade-cloud", ["shape"] = "Box", ["center"] = Vector3.Zero,
            ["size"] = Vector3.One * 4, ["overrides"] = new Settings { ["cloud_coverage"] = 1.0 } });
        var cloudy = At(Vector3.Zero);
        Check(cloudy.Y > sunny.Y && cloudy.Y < original.Y && At(Vector3.Right * 8).Y < cloudy.Y,
            "Local cloud cover reduces solar melting without shading unrelated regions");
        Check(At(Vector3.Zero, time: .5).Y > cloudy.Y && At(Vector3.Zero).IsEqualApprox(cloudy),
            "Solar snowmelt reconstructs historical state after seeking backward and forward");
        climate.regions.Clear(); climate.surface_solar_melt_influence = 0; climate.temperature = -5;
        climate.weather = 2; climate.weather_intensity = 1;
        var unheatedRain = At(Vector3.Zero);
        climate.surface_rain_melt_influence = 1;
        var warmRain = At(Vector3.Zero);
        Check(warmRain.Y < unheatedRain.Y * .5f && warmRain.X > unheatedRain.X,
            "Warm rain accelerates snowmelt independently of direct sunlight");
        climate.temperature = -15;
        Check(Math.Abs(At(Vector3.Zero).Y - 1) < .001f, "Cold rain adds no warm-rain melting below freezing");
        Check(climate.validate().Length == 0, "Solar and warm-rain snowmelt settings validate");
        history.Reset();
    }

    private void BakeAndProfile()
    {
        using var climate = new EnvironmentClimate
        {
            weather = 2, weather_intensity = 1, ground_wetness_enabled = true, puddles_enabled = true,
            ground_wetting_rate = .5, puddle_fill_rate = .5
        };
        using var empty = new Settings();
        var history = new EnvironmentAccumulationHistory();
        var keys = new[] { new EnvironmentSurfaceBake.SampleKey(Vector3.Zero, Vector3.Zero, 100),
            new EnvironmentSurfaceBake.SampleKey(Vector3.Right * 8, Vector3.Zero, 0) };
        var frames = EnvironmentSurfaceBake.Frames(2, 24);
        var bake = EnvironmentSurfaceBake.Create(climate.surface_signature(), keys, frames);
        for (int frame = 0; frame < frames.Length; frame++)
        {
            history.Prepare(climate, frames[frame] / 24.0, empty);
            for (int index = 0; index < keys.Length; index++)
                bake.samples[frame * keys.Length + index] = history.Sample(climate, keys[index].Position, keys[index].Exposure / 100f);
        }
        var expected = bake.samples[2 * keys.Length];
        int currentVersion = bake.version;
        bake.version = 1;
        Check(!bake.Valid(climate.surface_signature()), "Legacy surface bakes cannot replay the newer accumulation solver");
        bake.version = currentVersion;
        climate.surface_bake = bake;
        history.Prepare(climate, 2, empty);
        Check(history.Sample(climate, Vector3.Zero, 1).IsEqualApprox(expected) && history.BakedHits == 1,
            "Saved surface bake replays an exact sampled timestamp");
        int unchangedRevision = history.Revision;
        long appearanceBefore = climate.signature();
        climate.sky_zenith = Colors.Orange;
        climate.ground_snow_color = Colors.LightBlue;
        climate.ground_wet_roughness = .7;
        climate.puddle_maximum_depth = .8;
        history.Prepare(climate, 2, empty);
        Check(bake.Valid(climate.surface_signature()) && history.Revision == unchangedRevision &&
            climate.signature() != appearanceBefore && history.Sample(climate, Vector3.Zero, 1).IsEqualApprox(expected),
            "Sky, snow material and puddle depth edits preserve valid simulation history and bake");
        climate.ground_wetting_rate = .8;
        history.Prepare(climate, 2, empty);
        Check(!bake.Valid(climate.surface_signature()) && history.BakedHits == 0 &&
            history.Sample(climate, Vector3.Zero, 1).X > expected.X,
            "Physical weather-rate edits invalidate the bake and recompute the accumulation");
        climate.ground_wetting_rate = .5;
        history.Prepare(climate, 1.5, empty);
        Check(history.Sample(climate, Vector3.Zero, 1).X > 0 && history.BakedHits == 0,
            "Unbaked times fall back to the live surface solver");
        using var directed = new Settings { ["climate_weather"] = 1 };
        history.Prepare(climate, 2, directed);
        Check(history.Sample(climate, Vector3.Zero, 1).IsZeroApprox() && history.BakedHits == 0,
            "Authored scene weather overrides bypass an incompatible environment bake");
        string path = $"user://environment_surface_bake_{ActorData.new_id()}.tres";
        try
        {
            Check(ResourceSaver.Save(climate, path) == Error.Ok, "Surface bake persists in the authored resource");
            using var restored = ResourceLoader.Load<EnvironmentClimate>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            history.Prepare(restored, 2, empty);
            Check(history.Sample(restored, Vector3.Zero, 1).IsEqualApprox(expected) && history.BakedHits == 1,
                "Reopened baked climate replays the original accumulation");
            restored.weather_intensity = 0;
            history.Prepare(restored, 2, empty);
            Check(history.Sample(restored, Vector3.Zero, 1).IsZeroApprox() && history.BakedHits == 0,
                "Climate changes invalidate stale baked samples");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        var maximum = EnvironmentSurfaceBake.Frames(100000, 1);
        Check(maximum.Length <= EnvironmentSurfaceBake.MaximumFrames &&
            maximum[^1] == 2400000, "Bake time budget remains bounded even for a very long scene");
        history.Reset();

        // Exercise a large spatial workload rather than asserting host-specific
        // frame-time limits on software-rendered CI. Record actual measurements.
        climate.surface_bake = null;
        climate.regions.Add(new Settings { ["id"] = "profile-weather", ["shape"] = "Sphere",
            ["center"] = Vector3.Zero, ["size"] = Vector3.One * 200, ["overrides"] = new Settings { ["weather"] = "Rain", ["weather_intensity"] = .9 } });
        history.Prepare(climate, 2, empty);
        long before = GC.GetAllocatedBytesForCurrentThread();
        ulong start = Time.GetTicksUsec();
        for (int i = 0; i < 8192; i++)
            history.Sample(climate, new Vector3(i % 128 * 8, 0, i / 128 * 8), 1);
        double milliseconds = (Time.GetTicksUsec() - start) / 1000.0;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        Check(history.CachedPositionCount == 4096, "Large surface workloads enforce the cache size budget");
        GD.Print($"WEATHER_PROFILE positions=8192 cached={history.CachedPositionCount} elapsed_ms={milliseconds:F2} managed_allocated_bytes={allocated} peak_working_set_bytes={process.PeakWorkingSet64}");
        history.Reset();
    }

    private void DustAndHailImpacts()
    {
        using var climate=new EnvironmentClimate{weather=6,weather_intensity=.8,wind_speed=12};
        using var state=climate.evaluate(Vector3.Zero,0);
        var field=new EnvironmentPrecipitationField();
        using var regions=new Godot.Collections.Array();
        using var clear=new Settings{["id"]="clear",["shape"]="Box",["center"]=Vector3.Right*5,["size"]=Vector3.One*4,
            ["overrides"]=new Settings{["weather"]="Clear"}};
        regions.Add(clear);climate.regions.Add(clear);
        field.Prepare(regions,new Aabb(-Vector3.One*24,Vector3.One*48),state["precipitation_base"].AsVector4(),climate,0,state["precipitation_global_dust"].AsSingle());
        Check(Math.Abs(field.Amount(Vector3.Zero,EnvironmentPrecipitationKind.Dust)-.8f)<.001f&&
            field.Amount(Vector3.Right*5,EnvironmentPrecipitationKind.Dust)==0,
            "Shared dust field honors local clear-weather overrides");
        using var storm=new Settings{["id"]="storm",["shape"]="Sphere",["size"]=Vector3.One*6,
            ["center"]=Vector3.Left*5,["overrides"]=new Settings{["weather"]="Dust",["weather_intensity"]=.9}};
        regions.Add(storm);climate.regions.Add(storm);
        field.Prepare(regions,new Aabb(-Vector3.One*24,Vector3.One*48),Vector4.Zero,climate,0,0);
        Check(field.Maximum(EnvironmentPrecipitationKind.Dust)>.89f&&field.Amount(Vector3.Left*5,EnvironmentPrecipitationKind.Dust)>.89f&&
            field.Amount(Vector3.Zero,EnvironmentPrecipitationKind.Dust)==0,
            "Local sandstorm renders even when the camera itself is in clear weather");
        var batch=new EnvironmentWeatherBatch(EnvironmentPrecipitationKind.Dust);
        var impacts=new EnvironmentRainSplashes(true);
        AddChild(batch.Node);AddChild(impacts.Node);
        try
        {
            var profile=EnvironmentPrecipitationProfile.From(climate);
            void Draw(double t)=>batch.Update(t,Vector3.Zero,Vector3.Right*12,Vector3.Right*(float)(12*t),1,23,Transform3D.Identity,
                Array.Empty<EnvironmentPrecipitationShelters.Shelter>(),0,null,null,null,null,null,0,null,profile);
            Draw(1);var original=batch.Node.Multimesh!.Buffer;
            long historySignature=climate.surface_signature();
            long renderSignature=climate.signature();
            climate.dust_particle_color=new Color(.2f,.4f,.8f,.7f);
            climate.precipitation_unshaded=true;
            batch.SetAppearance(EnvironmentPrecipitationAppearance.From(climate,EnvironmentPrecipitationKind.Dust));
            Draw(1);
            var painted=(StandardMaterial3D)batch.Node.Multimesh.Mesh!.SurfaceGetMaterial(0)!;
            Check(painted.AlbedoColor.IsEqualApprox(climate.dust_particle_color)&&
                painted.ShadingMode==BaseMaterial3D.ShadingModeEnum.Unshaded&&
                climate.surface_signature()==historySignature&&climate.signature()!=renderSignature&&
                System.Linq.Enumerable.SequenceEqual(original,batch.Node.Multimesh.Buffer),
                "Stylized precipitation changes presentation without rebuilding physical weather or particle transforms");
            using(var copy=climate.copy_climate())
                Check(copy.dust_particle_color==climate.dust_particle_color&&copy.precipitation_unshaded,
                    "Custom precipitation palette survives climate duplication");
            Draw(2);var shifted=batch.Node.Multimesh.Buffer;
            Draw(1);var replay=batch.Node.Multimesh.Buffer;
            Check(batch.VisibleCount==520&&System.Linq.Enumerable.SequenceEqual(original,replay)&&
                !System.Linq.Enumerable.SequenceEqual(original,shifted),"Dust uses a bounded, seed-stable, scene-time-driven instance batch");
            impacts.Begin(Vector3.Zero);impacts.Add(Vector3.Zero,.12f,.5f,.8f);impacts.Add(Vector3.Zero,float.PositiveInfinity,.5f,1);
            impacts.Finish();
            var bounce=impacts.Node.Multimesh!.GetInstanceTransform(0);
            Check(impacts.Node.Multimesh.VisibleInstanceCount==1&&bounce.Origin.Y>.12f&&bounce.Origin.Y<.3f,
                "Hail impacts create a bounded rising pellet and reject non-contact impacts");
            impacts.Begin(Vector3.Zero);impacts.Add(Vector3.Zero,.12f,.5f,.8f);impacts.Finish();
            Check(impacts.Node.Multimesh.GetInstanceTransform(0).IsEqualApprox(bounce),"Hail impact geometry reproduces exactly after a seek");
            Check(impacts.Node.Multimesh.GetInstanceColor(0).A>.4f&&impacts.Node.Multimesh.GetInstanceColor(0).A<.6f,
                "Bulk-uploaded hail impact preserves per-instance opacity");
            impacts.Hide();impacts.Finish();
            Check(impacts.Node.Visible&&impacts.Node.Multimesh.GetInstanceTransform(0).IsEqualApprox(bounce),
                "Cached impact batch restores visibility without another geometry upload");
            impacts.Begin(Vector3.Zero);impacts.Add(Vector3.Zero,.4f,.5f,1);impacts.Finish();
            Check(!impacts.Node.Visible,"Expired hail bounces disappear");
        }
        finally {batch.Node.Free();impacts.Node.Free();}
    }

    private void FieldDiagnostics()
    {
        using var climate = new EnvironmentClimate { weather = 2, weather_intensity = 1, ground_wetness_enabled = true,
            ground_wetting_rate = .5, ground_drying_rate = .25 };
        var rain = EnvironmentClimateDiagnostics.Slice(climate, Vector3.Zero, 2, 20, 0);
        var wet = EnvironmentClimateDiagnostics.Slice(climate, Vector3.Zero, 2, 20, 9);
        int center = EnvironmentClimateDiagnostics.Side * EnvironmentClimateDiagnostics.Side / 2;
        Check(rain.Length == 289 && Math.Abs(rain[center] - 1) < .001f,
            "Weather diagnostic field has a fixed budget and samples authored precipitation");
        Check(Math.Abs(wet[center] - (1 - Math.Exp(-1))) < .001,
            "Weather diagnostic surface history matches the live solver");
    }

    private void MovingWeatherAndTransport()
    {
        using var climate=new EnvironmentClimate {weather=0,weather_intensity=1,ground_wetness_enabled=true,
            ground_wetting_rate=1,ground_drying_rate=0,altitude_temperature_lapse=0};
        climate.regions.Add(new Settings{["id"]="traveling-rain",["shape"]="Box",["center"]=Vector3.Zero,
            ["size"]=Vector3.One*4,["region_motion_enabled"]=true,["region_motion_offset"]=Vector3.Right*10,
            ["region_motion_start"]=1.0,["region_motion_end"]=3.0,["overrides"]=new Settings{["weather"]="Rain",["weather_intensity"]=1.0}});
        using var old=climate.evaluate(Vector3.Zero,0);
        using var moved=climate.evaluate(Vector3.Right*10,4);
        using var clear=climate.evaluate(Vector3.Zero,4);
        Check(old["rain"].AsDouble()==1&&moved["rain"].AsDouble()==1&&clear["rain"].AsDouble()==0,"Moving weather region follows scene time");
        var history=new EnvironmentAccumulationHistory();using var empty=new Settings();
        history.Prepare(climate,4,empty);var wet=history.Sample(climate,Vector3.Zero,1);
        Check(wet.X>.5&&history.Sample(climate,Vector3.Left*10,1).IsZeroApprox(),"A departed rain region leaves persistent wetness in its previous location");
        history.Reset();climate.regions.Clear();
        climate.schedule.Add(new Settings{["time"]=0.0,["duration"]=4.0,["weather"]="Rain",["intensity"]=1.0});
        climate.schedule.Add(new Settings{["time"]=2.0,["duration"]=2.0,["weather"]="Snow",["intensity"]=1.0});
        using var blend=climate.evaluate(Vector3.Zero,3);
        Check(Math.Abs(blend["rain"].AsDouble()-.25)<.001&&Math.Abs(blend["snow"].AsDouble()-.5)<.001,
            "An overlapping cue starts from the actual in-progress weather state");
        var deflection=EnvironmentPrecipitationTransport.Deflect(Vector3.Zero,Vector3.Zero,10,1,1,4,_=>Vector3.Right*4);
        Check(deflection.IsEqualApprox(Vector3.Right*4),"Bounded transport integrates wind over the particle flight");
        bool hit=EnvironmentPrecipitationTransport.Impact(new Vector3(4,-1,0),new Vector3(4,-10,0),1,4,
            p=>p.X<3&&p.X>1?5:float.NegativeInfinity,out var impact,out float age);
        Check(hit&&impact.Y==5&&age>0,"Oblique precipitation detects an upstream obstacle before reaching its final point");
        hit=EnvironmentPrecipitationTransport.Impact(new Vector3(4,-1,0),new Vector3(4,-10,0),1,4,
            _=>0,out impact,out age);
        Check(hit&&impact.DistanceTo(new Vector3(3.6f,0,0))<.001f&&Math.Abs(age-.1f)<.001f,
            "Slanted rain splashes at the actual surface intersection rather than a later sample");
        hit=EnvironmentPrecipitationTransport.Impact(new Vector3(4,-1,0),new Vector3(4,-10,0),1,4,
            p=>p.X>3.8f?5:float.NegativeInfinity,out impact,out age);
        Check(hit&&float.IsPositiveInfinity(age),"Entering beneath a roof occludes precipitation without creating a false rooftop splash");
    }

    private void PresetsSeasonsAndWater()
    {
        using var climate=new EnvironmentClimate();
        climate.schedule.Add(new Settings{["time"]=0.0,["duration"]=1.0,["weather"]="Clear"});
        EnvironmentClimatePresets.Weather(climate,8);
        using var blizzard=climate.evaluate(Vector3.Zero,4);
        Check(climate.schedule.Count==1&&!climate.schedule_enabled&&blizzard["snow"].AsDouble()>.99&&
            blizzard["wind_velocity"].AsVector3().Length()>20&&blizzard["visibility"].AsDouble()<=80,"Blizzard preset is a coordinated storm without deleting authored cues");
        EnvironmentClimatePresets.Sky(climate,6);
        using var night=climate.evaluate(Vector3.Zero,4);
        Check(climate.night_sky_enabled&&climate.moon_phase==1&&night["celestial_night"].AsSingle()>.5,"Moonlit night preset controls real sky parameters");
        EnvironmentClimatePresets.Season(climate,3);
        var tint=EnvironmentSeasonTerrain.Sample(climate,2);
        var green=new Color(.25f,.6f,.22f);
        var autumn=EnvironmentSeasonTerrain.Apply(green,tint);
        Check(autumn.R>green.R&&autumn.G<green.G&&autumn.B<green.B,"Autumn responds to the underlying terrain material color");
        climate.custom_weather_enabled=true;climate.custom_precipitation=new Vector3(.4f,.6f,0);climate.custom_fog=.2;climate.weather_intensity=1;
        using var mixed=climate.evaluate(Vector3.Zero,4);
        Check(Math.Abs(mixed["rain"].AsDouble()-.4)<.001&&Math.Abs(mixed["snow"].AsDouble()-.6)<.001&&Math.Abs(mixed["fog"].AsDouble()-.2)<.001,
            "Custom rain, snow and fog can coexist");
        climate.schedule_enabled=true;
        using var scheduled=climate.evaluate(Vector3.Zero,4);
        Check(scheduled["rain"].AsDouble()==0&&scheduled["snow"].AsDouble()==0,"Authored schedule takes precedence over custom base weather");
        climate.water_follows_weather=true;
        Check(EnvironmentWaterWeather.Ice(climate,-10)>.99f&&EnvironmentWaterWeather.Ice(climate,10)==0,
            "Water freezing response varies with temperature without changing liquid simulation state");
        Check(climate.validate().Length==0,"New coordinated climate settings validate");
    }

    private void WindFieldsAndDirectedClimate()
    {
        using var climate = new EnvironmentClimate { wind_speed = 0, gust_strength = 0 };
        var region = new Settings { ["id"]="wind-test", ["shape"]="Box", ["center"]=Vector3.Zero,
            ["size"]=Vector3.One*40, ["wind_field_mode"]=2, ["wind_field_speed"]=8.0 };
        climate.regions.Add(region);
        using var outward=climate.evaluate(Vector3.Right*5,2);
        Check(outward["wind_velocity"].AsVector3().IsEqualApprox(Vector3.Right*8), "Radial wind pushes outward");
        region["wind_field_mode"]=3;
        using var inward=climate.evaluate(Vector3.Right*5,2);
        Check(inward["wind_velocity"].AsVector3().IsEqualApprox(Vector3.Left*8), "Radial wind pulls inward");
        region["wind_field_mode"]=4;
        using var vortex=climate.evaluate(Vector3.Right*5,2);
        Check(vortex["wind_velocity"].AsVector3().IsEqualApprox(Vector3.Forward*8), "Vortex wind is tangential");
        region["wind_field_mode"]=7;region["wind_field_grid_side"]=2;
        region["wind_field_grid"]=new[] {Vector3.Right,Vector3.Right,Vector3.Left,Vector3.Left};
        using var painted=climate.evaluate(Vector3.Zero,2);
        Check(painted["wind_velocity"].AsVector3().IsZeroApprox() && climate.validate().Length==0,
            "Painted wind grid interpolates vectors");
        climate.regions.Clear();climate.wind_turbulence=4;
        using var first=climate.evaluate(Vector3.One*7,2);
        using var second=climate.evaluate(Vector3.One*7,3);
        using var rewind=climate.evaluate(Vector3.One*7,2);
        Check(first["wind_velocity"].AsVector3()!=second["wind_velocity"].AsVector3() &&
            first["wind_velocity"].AsVector3()==rewind["wind_velocity"].AsVector3(), "Global turbulence is animated and seek deterministic");
        climate.wind_turbulence=0;
        using var overrides=new Settings {["climate_wind_speed"]=12.0,["climate_gust"]=0.0,
            ["climate_humidity"]=.8,["climate_haze"]=.1,["climate_sun_energy"]=0.0};
        using var directed=climate.evaluate(Vector3.Zero,2,double.NaN,overrides);
        Check(Math.Abs(directed["wind_velocity"].AsVector3().Length()-12)<.001 &&
            Math.Abs(directed["humidity"].AsDouble()-.8)<.001 && directed["weather_fog_density"].AsDouble()>=.1 &&
            directed["sunlight_energy"].AsDouble()==0, "Scene climate overrides direct wind, humidity, haze and sunlight");
    }

    private void RoadDrainage()
    {
        using var depressed = RoadMesh(true);
        using var graded = RoadMesh(false);
        var basins = TerrainPuddleBasins.CaptureRoad(new[] {
            new TerrainPuddleBasins.RoadPart(depressed, Transform3D.Identity, false) });
        var empty = TerrainPuddleBasins.CaptureRoad(new[] {
            new TerrainPuddleBasins.RoadPart(graded, Transform3D.Identity, false) });
        Check(basins.Regions.Length == 1 && basins.Regions[0].Floor.DistanceTo(new Vector3(0, -.5f, 0)) < .001f &&
            Math.Abs(basins.Regions[0].Spill - .2f) < .001f, "Road drainage identifies the depression and its lowest spill height");
        var footprint = new System.Collections.Generic.List<Vector3>();
        if (basins.Regions.Length > 0) basins.Append(basins.Regions[0], -.2f, footprint);
        Check(footprint.Count > 0 && footprint.TrueForAll(vertex => Math.Abs(vertex.Y + .2f) < .01f &&
            Math.Abs(vertex.X) < 2 && Math.Abs(vertex.Z) < 2), "Road puddle mesh remains horizontal inside the depression");
        Check(empty.Regions.Length == 0, "A continuously graded road drains through open edges without false puddles");
        if(basins.Regions.Length>0)
        {
            var basin=basins.Regions[0];float depth=basin.Spill-basin.Floor.Y;
            float half=basins.LevelForFraction(basin,depth,.5f);
            double capacity=basins.VolumeAt(basin,basin.Spill);
            Check(capacity>0&&Math.Abs(basins.VolumeAt(basin,half)/capacity-.5)<.015&&
                half>basin.Floor.Y+depth*.5f,"Volume-based puddle fill follows the actual sloped basin capacity");
            float shallow=basins.LevelForFraction(basin,.15f,.75f);
            Check(shallow<=basin.Floor.Y+.15001f&&basins.LevelForFraction(basin,.15f,1)==basin.Floor.Y+.15f,
                "Volume fill honors the configured maximum depth rather than overflowing");
            Check(Math.Abs(basins.LevelForFraction(basin,depth,.5f)-half)<.00001f,
                "Basin capacity cache reconstructs the same water level after depth edits");
        }

        static ArrayMesh RoadMesh(bool depression)
        {
            var positions = new Vector3[25];
            var indices = new System.Collections.Generic.List<int>(96);
            for (int z = 0; z < 5; z++)
            for (int x = 0; x < 5; x++)
            {
                int i = z * 5 + x;
                bool border = x == 0 || x == 4 || z == 0 || z == 4;
                float height = depression ? (border ? .2f : x == 2 && z == 2 ? -.5f : 0) : x * .2f;
                positions[i] = new Vector3(x - 2, height, z - 2);
                if (x < 4 && z < 4)
                {
                    indices.Add(i); indices.Add(i + 1); indices.Add(i + 5);
                    indices.Add(i + 1); indices.Add(i + 6); indices.Add(i + 5);
                }
            }
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = positions;
            arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }

    private void MovingShelter()
    {
        using var climate = new EnvironmentClimate
        {
            weather = 2, weather_intensity = 1, ground_wetness_enabled = true,
            ground_wetting_rate = .5, ground_drying_rate = 0, puddles_enabled = true,
            puddle_fill_rate = .5, puddle_drain_rate = 0
        };
        climate.regions.Add(new Settings
        {
            ["id"] = "moving-roof", ["shape"] = "Box", ["center"] = Vector3.Zero,
            ["size"] = Vector3.One * 4, ["precipitation_shelter"] = 1.0,
            ["shelter_motion_enabled"] = true, ["shelter_motion_offset"] = Vector3.Right * 8,
            ["shelter_motion_start"] = 1.5, ["shelter_motion_end"] = 3.5
        });
        using var overrides = new Settings();
        var history = new EnvironmentAccumulationHistory();
        var shelters = new EnvironmentPrecipitationShelters();
        using var regions = new Godot.Collections.Array { climate.regions[0] };
        var bounds = new Aabb(-Vector3.One * 20, Vector3.One * 40);
        Check(shelters.Near(regions, bounds, 0)[0].Weight(Vector3.Zero) == 1 &&
            shelters.Near(regions, bounds, 4)[0].Weight(Vector3.Zero) == 0, "Authored shelter position follows scene time");
        history.Prepare(climate, 4, overrides);
        var coveredThenOpen = history.Sample(climate, Vector3.Zero, 1);
        var openThenCovered = history.Sample(climate, Vector3.Right * 8, 1);
        var alwaysOpen = history.Sample(climate, Vector3.Left * 8, 1);
        Check(coveredThenOpen.X > 0 && coveredThenOpen.X < openThenCovered.X &&
            openThenCovered.X < alwaysOpen.X && alwaysOpen.Z > coveredThenOpen.Z,
            "Moving shelters preserve past exposure for wetness and puddles");
        history.Prepare(climate, 0, overrides);
        history.Prepare(climate, 4, overrides);
        Check(history.Sample(climate, Vector3.Zero, 1).IsEqualApprox(coveredThenOpen),
            "Moving shelter accumulation survives rewind independently of playback order");
        history.Reset();
    }

    private async System.Threading.Tasks.Task AtmosphereAndSurfaces()
    {
        using var climate = new EnvironmentClimate
        {
            manual_sun_enabled = true, sun_azimuth = 90, sun_elevation = 30,
            weather_intensity = 1, cloud_coverage = 0, time_mode = 1, day_length_seconds = 10,
            date_day = 170, calendar_advances_with_time = true, seasons_follow_calendar = true,
            wind_direction = Vector3.Right, wind_speed = 8, gust_strength = 0
        };
        using var overrides = new Settings();
        using var clear = climate.evaluate(Vector3.Zero, 20);
        Check(Math.Abs(clear["date_day"].AsDouble() - 172) < .001 &&
            clear["sun_direction"].AsVector3().DistanceTo(new Vector3(.8660254f, .5f, 0)) < .001,
            "Calendar advances with scene time and manual sun directions are independent");
        using var directed = climate.evaluate(Vector3.Zero, 20, double.NaN, new Settings { ["climate_date"] = 200.0 });
        Check(Math.Abs(directed["date_day"].AsDouble() - 200) < .001, "Explicit date animation takes precedence over automatic calendar");
        climate.schedule.Add(new Settings { ["time"] = 0.0, ["duration"] = 4.0, ["weather"] = "Rain", ["intensity"] = 1.0 });
        using var keys = new Settings { ["climate_intensity"] = .5, ["climate_clouds"] = .3 };
        using var early = climate.evaluate(Vector3.Zero, 1, double.NaN, keys);
        using var late = climate.evaluate(Vector3.Zero, 3, double.NaN, keys);
        Check(Math.Abs(early["rain"].AsDouble() - .078125) < .001 &&
            Math.Abs(late["rain"].AsDouble() - .421875) < .001 &&
            Math.Abs(late["cloud_coverage"].AsDouble() - .3) < .001, "Intensity and cloud keys preserve the weather transition");
        climate.schedule.Clear();
        climate.weather = 6; climate.visibility = 100;
        using var dust = climate.evaluate(Vector3.Zero, 20);
        Check(dust["sunlight_energy"].AsDouble() < clear["sunlight_energy"].AsDouble() &&
            dust["weather_fog_density"].AsDouble() > .04, "Dust and reduced visibility attenuate light and increase haze");
        climate.weather = 0; climate.visibility = 10000;
        climate.regions.Add(new Settings
        {
            ["id"] = "crosswind", ["enabled"] = true, ["shape"] = "Box",
            ["center"] = new Vector3(24, 0, 0), ["size"] = new Vector3(14, 100, 100),
            ["overrides"] = new Settings { ["wind_velocity"] = Vector3.Left * 6 }
        });
        var runtime = new KiwiEnvironmentRuntime();
        try
        {
            runtime._process(.25);
            Check(runtime._stream_time == 0, "A detached environment skips stream processing until it has a viewport");
        }
        catch
        {
            runtime.Free();
            throw;
        }
        AddChild(runtime);
        runtime.SetProcess(false);
        using var document = new KiwiEnvironmentDocument { climate = climate };
        runtime.document = document;
        try
        {
            var wind = runtime.PrecipitationWind;
            Check(wind.Prepare(runtime, climate, Vector3.Zero, Vector3.Right * 8, Transform3D.Identity) &&
                wind.Sample(Vector3.Left * 24).X > 7.9f && wind.Sample(Vector3.Right * 24).X < -5.9f,
                "A bounded spatial precipitation field carries opposite local winds");
            Check(Math.Abs(wind.Sample(Vector3.Right * 12).X - 1) < .01, "Wind cells interpolate smoothly without per-particle climate evaluation");

            var body = new StaticBody3D { Position = new Vector3(.2f, 5, .2f), CollisionLayer = 1 };
            var shape = new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(.6f, .4f, .6f) } };
            body.AddChild(shape);
            runtime.AddChild(body);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            var surfaces = runtime.PrecipitationSurfaces;
            surfaces.Prepare(runtime, Transform3D.Identity, Vector3.Zero);
            var space = runtime.GetWorld3D().DirectSpaceState;
            using var query = new PhysicsRayQueryParameters3D { CollisionMask = 1, CollideWithAreas = false };
            var under = new Vector3(.2f, 0, .2f);
            Check(surfaces.IsCovered(under, space, query) && !surfaces.IsCovered(new Vector3(1.4f, 0, 1.4f), space, query),
                "Exact exposure rays distinguish narrow roofs within one coarse precipitation cell");
            // Place the same roof at a coarse height-cell center. Switching collision
            // modes must invalidate the field even with a stationary camera and body.
            body.Position = new Vector3(1, 5, 1);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            surfaces.Prepare(runtime, Transform3D.Identity, Vector3.Zero);
            var cellCenter = new Vector3(1, 0, 1);
            Check(Math.Abs(surfaces.HeightAt(cellCenter, space, query) - 5.2f) < .01f,
                "Solid precipitation tracing samples a roof at the height-cell center");
            int revision = surfaces.Revision;
            query.CollisionMask = 0;
            surfaces.Prepare(runtime, Transform3D.Identity, Vector3.Zero, collisionMask: 0);
            Check(surfaces.Revision != revision && float.IsNegativeInfinity(surfaces.HeightAt(cellCenter, space, query)),
                "Disabling solid tracing cannot reuse a stale roof height at a fixed timeline time");
            query.CollisionMask = 1;
            surfaces.Prepare(runtime, Transform3D.Identity, Vector3.Zero);
            Check(Math.Abs(surfaces.HeightAt(cellCenter, space, query) - 5.2f) < .01f,
                "Re-enabling solid tracing restores the roof impact without moving the camera");
            revision = surfaces.Revision;
            shape.SetDeferred("disabled", true);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            surfaces.Prepare(runtime, Transform3D.Identity, Vector3.Zero);
            Check(surfaces.Revision != revision && !surfaces.IsCovered(cellCenter, space, query), "Shape edits invalidate exposure at unchanged scene time");

            climate.regions.Clear();
            climate.weather = 2; climate.ground_wetness_enabled = true; climate.asset_wetness_enabled = true;
            climate.ground_wetting_rate = .5;
            var asset = new Node3D();
            asset.SetMeta("environment_kind", "asset");
            using var authored = new StandardMaterial3D { AlbedoColor = Colors.White, Roughness = .8f };
            var mesh = new MeshInstance3D { Mesh = new BoxMesh(), MaterialOverride = authored };
            asset.AddChild(mesh); runtime.AddChild(asset); runtime.nodes["test-asset"] = asset;
            runtime.AccumulationHistory.Prepare(climate, 10, overrides);
            using var state = climate.evaluate(Vector3.Zero, 10);
            runtime.GroundWetness.Update(runtime, state, Transform3D.Identity,
                Array.Empty<EnvironmentPrecipitationShelters.Shelter>(), null, null, null);
            Check(mesh.MaterialOverride is BaseMaterial3D wet && wet != authored && wet.Roughness < authored.Roughness,
                "Opt-in object wetness updates a private material override");
            runtime.GroundWetness.Reset();
            Check(mesh.MaterialOverride == authored && Math.Abs(authored.Roughness - .8f) < .001,
                "Reset restores the original authored material without mutating it");

            using var shader = new Shader { Code = "shader_type spatial; instance uniform vec3 kiwi_wet_surface = vec3(0.0); void fragment() { ALBEDO = vec3(1.0 - kiwi_wet_surface.x); }" };
            using var custom = new ShaderMaterial { Shader = shader };
            mesh.MaterialOverride = custom;
            var authoredWet = new Vector3(.1f, .2f, .3f);
            mesh.SetInstanceShaderParameter("kiwi_wet_surface", authoredWet);
            runtime.GroundWetness.Update(runtime, state, Transform3D.Identity,
                Array.Empty<EnvironmentPrecipitationShelters.Shelter>(), null, null, null);
            Check(mesh.MaterialOverride == custom && mesh.GetInstanceShaderParameter("kiwi_wet_surface").AsVector3().X > .9f,
                "Custom material declares an opt-in weather uniform without requiring shader rewriting");
            runtime.GroundWetness.Reset();
            Check(mesh.GetInstanceShaderParameter("kiwi_wet_surface").AsVector3().IsEqualApprox(authoredWet),
                "Weather reset restores the custom material's previous instance value");
            using var prepared = TimelineMaterialBinding._prepared_shader(shader);
            var preparedShader = prepared["shader"].As<Shader>();
            Check(preparedShader.Code.Contains("instance uniform vec3 kiwi_wet_surface",StringComparison.Ordinal)&&
                !preparedShader.GetMeta("kiwi_weather_material_uniform",false).AsBool(),
                "Timeline preparation preserves custom instance weather uniforms");
            mesh.SetInstanceShaderParameter("kiwi_wet_surface",default(Variant));

            using var procedural = NaturalMaterialEngine.create_spatial_material(NaturalMaterialEngine.defaults("stone/slate"));
            mesh.MaterialOverride = procedural;
            procedural.SetShaderParameter("kiwi_wet_surface",default(Variant));
            runtime.GroundWetness.Update(runtime, state, Transform3D.Identity,
                Array.Empty<EnvironmentPrecipitationShelters.Shelter>(), null, null, null);
            var sharedWet = mesh.MaterialOverride as ShaderMaterial;
            using var originalResponse=procedural.GetShaderParameter("kiwi_wet_surface");
            Check(sharedWet!=null&&sharedWet!=procedural&&sharedWet.Shader==procedural.Shader&&
                sharedWet.GetShaderParameter("kiwi_wet_surface").AsVector3().X>.9f&&originalResponse.VariantType==Variant.Type.Nil,
                "Procedural whole-mesh overrides use shared wet-material variants without editing the authored shader material");
            runtime.GroundWetness.Reset();
            Check(mesh.MaterialOverride==procedural,"Reset restores the exact authored procedural whole-mesh override");
            mesh.MaterialOverride = null;
        }
        finally
        {
            runtime.GroundWetness.Reset();
            runtime.AccumulationHistory.Reset();
            runtime.Free();
        }
    }
}
