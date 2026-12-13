using Godot;
using System;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PowderBridgeOperations:RefCounted
{
    private static readonly System.Collections.Generic.HashSet<string> EmissionTimingProperties = new(StringComparer.Ordinal)
    { "powder_enabled", "powder_source_mode", "powder_weather_emission", "powder_emit_rate", "powder_emit_start", "powder_emit_end", "powder_continuous", "powder_supply", "powder_budget" };
    private readonly PowderSourceOperations _source=new();private readonly ActorAnimationOperations _animation=new();private readonly PhysicsSettingsOperations _settings=new();private readonly PhysicsGeometryOperations _geometry=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;private static ActorData Actor(KiwiTimelinePhysics controller,string id)=>controller.prototypes[id].AsGodotDictionary()["actor"].As<ActorData>();
    public void reset(KiwiPowderBridge owner){owner.volumes.Clear();owner.reactions.Clear();owner.SurfaceWear.Reset();}
    public Settings values(KiwiTimelinePhysics controller,string id,double time){var actor=Actor(controller,id);return _animation.sampled_values(actor,controller._local(actor,time));}
    public Transform3D source(KiwiTimelinePhysics controller,string id,Settings config,double time)=>controller.source_transform(id,config,time);
    public void initialize(KiwiPowderBridge owner,KiwiTimelinePhysics controller,string id,Settings state,Settings config,double time)
    {
        _source.initialize(state);var settings=values(controller,id,time);var pose=source(controller,id,config,time);var actor=Actor(controller,id);state["powder_time"]=controller._local(actor,time);string error=_source.validate(settings);state["powder_error"]=error;if(error.Length>0){controller._warn(error);return;}state["pose"]=pose;if(settings["powder_source_mode"].AsInt32()==1)return;var geometry=new Settings();if(settings["powder_shape"].AsInt32()==3){string target=settings["powder_mesh_actor"].AsString();var runtime=controller._runtime(target);if(runtime==null||runtime.actor?.type_id.ToString() is "powder" or "fluid"){state["powder_error"]="Missing or unsupported source mesh actor. Choose a closed 3D mesh actor.";controller._warn(state["powder_error"].AsString());return;}pose=controller.animated_world(target,time,true);geometry=controller._simulation_geometry(target,new Settings{["initial_time"]=time,["initial_pose"]=pose},_geometry.capture(runtime,new Settings{[id]=true}));}var geometryKey=new GArray();foreach(var value in Get(geometry,"meshes",new GArray()).AsGodotArray()){var item=value.AsGodotDictionary();geometryKey.Add(new GArray{item["local"],item["surfaces"]});}long key=(long)GD.Hash(new GArray{settings["powder_shape"],settings["powder_dimensions"],settings["powder_spacing"],settings["powder_radius"],Get(settings,"powder_size_variation",0),PowderGrainContactShape.Aspect(settings),settings["powder_jitter"],settings["powder_seed"],settings["powder_budget"],pose,geometryKey});var volumes=owner.volumes;if(!volumes.ContainsKey(key)){var generated=_source.volume(settings,pose,geometry);owner.generation_count++;if(volumes.Count>=8)volumes.Remove(volumes.Keys.First());volumes[key]=generated;}var volume=volumes[key].AsGodotDictionary();state["powder_error"]=volume["error"];if(volume["error"].AsString().Length>0){controller._warn(actor.display_name+": "+volume["error"].AsString());return;}double birth=controller._local(actor,time);var buffer=new PowderSourceOperations.GrainBuffer(state);var velocity=config["velocity"].AsVector3()+pose.Basis.Orthonormalized()*settings["powder_emit_velocity"].AsVector3();foreach(var point in volume["points"].AsVector3Array())_source.Append(buffer,point,velocity,settings,pose,birth,0);buffer.Commit();
    }
    public void step(KiwiPowderBridge owner,KiwiTimelinePhysics controller,string id,Settings state,Settings config,double time,double dt)
    {
        if (!double.IsFinite(time) || !double.IsFinite(dt) || dt <= 0 || !controller.prototypes.ContainsKey(id)) return;
        var prototype = controller.prototypes[id].AsGodotDictionary();
        var actor = prototype["actor"].As<ActorData>();
        double speed = prototype["clip"].As<ActorClip>().playback_speed;
        if (!double.IsFinite(speed) || speed <= 0) return;
        double local = controller._local(actor, time), start = local - dt;
        // Carry the exact previous local endpoint rather than repeatedly
        // subtracting a rounded scene step after speed/offset conversion.
        double last = Get(state, "powder_time", double.NaN).AsDouble();
        if (double.IsFinite(last) && Math.Abs(last - start) <= 1e-8) start = last;
        if (!double.IsFinite(local) || !double.IsFinite(start)) return;
        // Do not average across authored changes to emission timing or limits.
        // Within each resulting interval, the existing midpoint integration
        // still approximates continuously curved rate animation.
        var earliestCuts = new System.Collections.Generic.SortedSet<double>();
        foreach (var track in actor.animation_tracks)
        {
            if (track.path.Length == 0 || !(EmissionTimingProperties.Contains(track.path[0]) ||
                track.path.Length > 1 && track.path[0] == "physics" && track.path[1] == "enabled")) continue;
            foreach (var key in track.keys)
            {
                double value = key.time;
                if (!double.IsFinite(value) || value <= start || value >= local) continue;
                earliestCuts.Add(value);
                if (earliestCuts.Count > 65) earliestCuts.Remove(earliestCuts.Max);
            }
        }
        var cuts = earliestCuts.ToArray();
        if (cuts.Length > 64)
        {
            controller._warn($"{actor.display_name}: Granular emission has more than 64 keyed changes in one physics step; later changes are approximated. Increase the simulation rate for accurate timing.");
            Array.Resize(ref cuts, 64);
        }
        bool rateAnimated = actor.animation_tracks.Any(track => track.path.Length == 1 && track.path[0] == "powder_emit_rate" && track.keys.Count > 1);
        bool enabledAnimated = actor.animation_tracks.Any(track => track.path.Length > 0 &&
            (track.path[0] == "powder_enabled" || track.path.Length > 1 && track.path[0] == "physics" && track.path[1] == "enabled"));
        int subdivisions = rateAnimated ? Math.Clamp(64 / (cuts.Length + 1), 1, 4) : 1;
        double previous = start;
        foreach (double end in cuts.Append(local))
        {
            double sliceStart = previous;
            for (int part = 1; part <= subdivisions; part++)
            {
                double sliceEnd = previous + (end - previous) * part / subdivisions;
                double sceneEnd = time - (local - sliceEnd) / speed;
                StepSourceSlice(owner, controller, id, state, config, sceneEnd, sliceEnd - sliceStart, enabledAnimated);
                sliceStart = sliceEnd;
                if (Get(state, "powder_error", "").AsString().Length > 0) break;
            }
            previous = end;
            if (Get(state, "powder_error", "").AsString().Length > 0) break;
        }
    }

    private void StepSourceSlice(KiwiPowderBridge owner,KiwiTimelinePhysics controller,string id,Settings state,Settings config,double time,double dt,bool enabledAnimated)
    {
        if(Get(state,"powder_error","").AsString().Length>0)return;var prototype=controller.prototypes[id].AsGodotDictionary();var actor=prototype["actor"].As<ActorData>();double speed=prototype["clip"].As<ActorClip>().playback_speed;if(!double.IsFinite(time)||!double.IsFinite(dt)||dt<=0||!double.IsFinite(speed)||speed<=0)return;double sceneDt=dt/speed;if(!double.IsFinite(sceneDt))return;var settings=values(controller,id,time-sceneDt*.5);var pose=source(controller,id,config,time);state["pose"]=pose;double local=controller._local(actor,time);state["powder_time"]=local;if(enabledAnimated){using var sliceConfig=_settings.sample(actor,local-dt*.5);if(!sliceConfig["enabled"].AsBool())return;}string invalid=_source.validate(settings);if(invalid.Length>0){state["powder_error"]=invalid;controller._warn(invalid);return;}if(!pose.IsFinite()||Math.Abs(pose.Basis.Determinant())<1e-10){state["powder_error"]="Emitter transform needs a finite nonzero scale.";controller._warn(state["powder_error"].AsString());return;}if(settings["powder_source_mode"].AsInt32()==0)return;double begin=Math.Max(Math.Max(local-dt,controller._local(actor,state["initial_time"].AsDouble())),settings["powder_emit_start"].AsDouble()),emitEnd=settings["powder_emit_end"].AsDouble(),end=Math.Min(local,emitEnd>=0?emitEnd:local);if(end<=begin)return;double rate=Math.Max(0,settings["powder_emit_rate"].AsDouble());int weatherChannel=Get(settings,"powder_weather_emission",0).AsInt32();double weatherTime=time-(local-(begin+end)*.5)/speed;var weatherFilter=weatherChannel==0?null:new WeatherBirthFilter(point=>controller.WeatherEmission(point,weatherTime,weatherChannel,id));Func<Vector3,long,bool>? acceptWeather=weatherFilter==null?null:weatherFilter.Accept;if(rate<=0)return;double amount=rate*(end-begin),previous=state["powder_fraction"].AsDouble();double total=previous+amount;if(!double.IsFinite(total)||total<0)return;// Treat arithmetic noise around an integer as the exact emission
        // boundary; do not lose a grain until the next timeline tick.
        double nearest=Math.Round(total);if(nearest>=1&&Math.Abs(total-nearest)<=1e-9)total=nearest;double whole=Math.Floor(total);int count=(int)Math.Min(int.MaxValue,whole);state["powder_fraction"]=Math.Clamp(total-whole,0,Math.BitDecrement(1.0));int pointCount=state["points"].AsVector3Array().Length,capacity=Math.Max(0,Math.Clamp(settings["powder_budget"].AsInt32(),1,65536)-pointCount);if(!settings["powder_continuous"].AsBool())capacity=Math.Min(capacity,Math.Max(0,settings["powder_supply"].AsInt32()-state["powder_emitted"].AsInt32()));if(count>capacity&&pointCount+capacity>=settings["powder_budget"].AsInt32()){state["powder_warning"]="Maximum grain count reached; emission is capped. Raise the budget to generate more.";controller._warn(actor.display_name+": "+state["powder_warning"].AsString());}if(Math.Min(count,capacity)<=0)return;var buffer=new PowderSourceOperations.GrainBuffer(state);for(int i=0;i<Math.Min(count,capacity);i++){double birth=Math.Clamp(begin+(i+1-previous)/rate,begin,end),sceneBirth=time-(local-birth)/speed;if(!double.IsFinite(sceneBirth))continue;var atBirth=values(controller,id,sceneBirth);using var birthConfig=_settings.sample(actor,birth);if(!birthConfig["enabled"].AsBool())continue;var birthPose=source(controller,id,birthConfig,sceneBirth);if(!birthPose.IsFinite()||Math.Abs(birthPose.Basis.Determinant())<1e-10)continue;var velocity=birthConfig["velocity"].AsVector3();Transform3D? before=null;double elapsed=0;if(birthConfig["inherit_velocity"].AsBool()){double simulationRate=Math.Max(1,controller.rate);double previousScene=sceneBirth-1/simulationRate;double previousLocal=controller._local(actor,previousScene);using var previousConfig=_settings.sample(actor,previousLocal);if(previousConfig["attachment"].AsString()==birthConfig["attachment"].AsString()&&previousConfig["attachment_bone"].AsString()==birthConfig["attachment_bone"].AsString()){before=source(controller,id,previousConfig,previousScene);elapsed=speed/simulationRate;}}_source.Spawn(buffer,atBirth,birthPose,velocity,birth,before,elapsed,acceptWeather);if(Get(state,"powder_error","").AsString().Length>0){controller._warn(state["powder_error"].AsString());break;}}buffer.Commit();if(weatherFilter?.Exhausted==true)controller._warn("Weather source sampling budget reached; excess unsampled births are suppressed.");
    }
}
