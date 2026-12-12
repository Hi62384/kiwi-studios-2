using Godot;
using System;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    private readonly GrowthPhysicsOperations _growth=new();
    public Vector3 gravity(Settings config)=>config["gravity_direction"].AsVector3().Normalized()*config["gravity"].AsSingle();
    private readonly record struct PhysicalEnvironmentSample(EnvironmentClimate Climate,KiwiEnvironmentRuntime Content,
        Transform3D Pose,Vector3 Point,Settings State);

    // The authored transform and clock, not the live viewport pose, define
    // both physical wind and precipitation source rates.
    private PhysicalEnvironmentSample? SamplePhysicalEnvironment(KiwiTimelinePhysics owner,Vector3 position,double time)
    {
        if(!double.IsFinite(time)||!position.IsFinite())return null;
        foreach(var environment in SceneSources(owner,true))
        {
            string id=environment.Get("id").AsString();
            var clip=FindClip(owner,id);
            if(clip==null||!_clips.contains_time(clip,time))continue;
            if(runtime(owner,id) is not EnvironmentActorRuntime source||
                source.source_document?.climate is not EnvironmentClimate climate||
                source.content is not KiwiEnvironmentRuntime content)continue;
            using var values=_animation.sampled_values(environment,local(owner,environment,time));
            if(!Get(values,"include_atmosphere",false).AsBool())continue;
            if(!source.GlobalTransform.IsFinite()||Math.Abs(source.GlobalBasis.Determinant())<1e-7f)continue;
            var relative=source.GlobalTransform.AffineInverse()*content.GlobalTransform;
            using var visited=new Settings();
            var pose=animated_world(owner,id,time,true,visited)*relative;
            if(!pose.IsFinite()||Math.Abs(pose.Basis.Determinant())<1e-7f)continue;
            var point=pose.AffineInverse()*position;
            using var overrides=EnvironmentActorOperations.ClimateOverrides(values);
            return new PhysicalEnvironmentSample(climate,content,pose,point,climate.evaluate(point,time,double.NaN,overrides));
        }
        return null;
    }

    public Vector3 environment_wind(KiwiTimelinePhysics owner,Resource? actor,double time,Vector3? simulationPosition=null)
    {
        if(actor==null||!double.IsFinite(time))return Vector3.Zero;
        using var visited=new Settings();
        Vector3 position=simulationPosition??animated_world(owner,actor.Get("id").AsString(),time,true,visited).Origin;
        if(SamplePhysicalEnvironment(owner,position,time) is not { } sample)return Vector3.Zero;
        using var weather=sample.State;
        var wind=Get(weather,"wind_velocity",Vector3.Zero).AsVector3();
        if(sample.Content.IsInsideTree())wind=sample.Content.TerrainWind.Sample(sample.Content,sample.Content.GlobalTransform*sample.Point,wind);
        var result=sample.Pose.Basis.Orthonormalized()*wind;
        return result.IsFinite()?result:Vector3.Zero;
    }

    internal double WeatherEmission(KiwiTimelinePhysics owner,Vector3 position,double time,int channel,string sourceId)
    {
        if(channel==0)return 1;
        if(channel is <1 or >4||SamplePhysicalEnvironment(owner,position,time) is not { } sample)return 0;
        using var weather=sample.State;
        string key=channel switch{1=>"rain",2=>"snow",3=>"hail",_=>"dust"};
        double amount=Get(weather,key,0.0).AsDouble();
        if(!double.IsFinite(amount)||amount<=0)return 0;
        // Apply the same authored moving shelter masks as visual precipitation.
        double exposure=1;
        foreach(var region in sample.Climate.regions)
            if(EnvironmentPrecipitationShelters.TryRead(region,out var track))
                exposure=Math.Min(exposure,1-track.At(time).Weight(sample.Point));
        if(exposure<=0)return 0;
        // Dust follows the shared local field and authored shelter, like the
        // visual dust batch. Falling precipitation can also query the existing
        // isolated physics world once per source slice (never per particle).
        if(channel!=4&&sample.Climate.precipitation_geometry_occlusion&&owner.world.space.IsValid)
        {
            using var excluded=new Godot.Collections.Array<Rid>();
            if(owner.world.bodies.TryGetValue(sourceId,out var raw))
            {
                using var body=raw.AsGodotDictionary();
                var rid=Get(body,"rid").AsRid();
                if(rid.IsValid)excluded.Add(rid);
            }
            using var query=new PhysicsRayQueryParameters3D{From=position+Vector3.Up*4096,To=position,
                CollisionMask=EnvironmentPrecipitationSurfaces.CollisionMask,CollideWithAreas=false,Exclude=excluded};
            var space=PhysicsServer3D.SpaceGetDirectState(owner.world.space);
            if(space!=null)
            {
                using var hit=space.IntersectRay(query);
                owner.world.query_count++;
                if(hit.Count>0)return 0;
            }
        }
        return Math.Clamp(amount,0,1)*exposure;
    }
    public Settings events(Settings config,double time,double h){var impulse=Vector3.Zero;var force=Vector3.Zero;foreach(var value in config["forces"].AsGodotArray()){var item=value.AsGodotDictionary();double at=Get(item,"time",0).AsDouble();if(time-h<at&&time>=at)impulse+=Get(item,"impulse",Vector3.Zero).AsVector3();if(time>=at&&time<at+Get(item,"duration",0).AsDouble())force+=Get(item,"force",Vector3.Zero).AsVector3();}return new Settings{["impulse"]=impulse,["force"]=force};}
    public void initialize(KiwiTimelinePhysics owner,string id,Settings state,Settings config,double time)
    {
        var prototype=owner.prototypes[id].AsGodotDictionary();var actor=prototype["actor"].As<Resource>();var pose=animated_world(owner,id,time,true,new Settings());state["pose"]=pose;state["initial_pose"]=pose;state["initial_time"]=time;state["initialized"]=true;int type=config["type"].AsInt32();state["type"]=type;state["sleep"]=0.0;var velocity=config["velocity"].AsVector3()+events(config,local(owner,actor,time),.0000001)["impulse"].AsVector3()/(float)Math.Max(.001,config["mass"].AsDouble());double rate=owner.rate;if(config["inherit_velocity"].AsBool())velocity+=(animated_world(owner,id,time,false,new Settings()).Origin-animated_world(owner,id,time-1/rate,false,new Settings()).Origin)*(float)rate;state["v"]=velocity;state["w"]=config["angular_velocity"].AsVector3()*(Mathf.Pi/180);state["bones"]=new Settings();state["points"]=Array.Empty<Vector3>();state["velocities"]=Array.Empty<Vector3>();string attachmentId=config["attachment"].AsString();state["attachment_basis"]=attachmentId.Length>0?bone_world(owner,attachmentId,config["attachment_bone"].AsString(),time).Basis.Inverse()*pose.Basis:Basis.Identity;
        if(type is 1 or 4){ensure_graph(owner,id,state,config);var graph=prototype["graph"].AsGodotDictionary();string error=graph["error"].AsString();if(error.Length>0){warn(owner,actor.Get("display_name").AsString()+": "+error);return;}var points=graph["rest"].AsVector3Array();state["points"]=points;var velocities=new Vector3[points.Length];Array.Fill(velocities,velocity);state["velocities"]=velocities;}
        if(type==5){var start=pose.Origin;string endActor=config["end_actor"].AsString();var end=attachment(owner,endActor,config["end_bone"].AsString(),config["end_offset"].AsVector3(),time,pose*new Transform3D(Basis.Identity,new Vector3(0,-config["rope_length"].AsSingle(),0)));if(endActor.Length==0)end=pose*new Vector3(0,-config["rope_length"].AsSingle(),0);int count=Math.Clamp(config["rope_points"].AsInt32(),3,96);var points=new Vector3[count];for(int i=0;i<count;i++)points[i]=start.Lerp(end,(float)i/(count-1));state["points"]=points;var velocities=new Vector3[count];Array.Fill(velocities,velocity);state["velocities"]=velocities;var edges=new GArray();for(int i=0;i<count-1;i++)edges.Add(new GArray{i,i+1,config["rope_length"].AsDouble()/(count-1),false});prototype["graph"]=new Settings{["rest"]=(Vector3[])points.Clone(),["local"]=Array.Empty<Vector3>(),["edges"]=edges,["error"]="",["bindings"]=new GArray()};prototype["graph_key"]=state["initial_time"].ToString()+":5";}
        if(type==3){var bones=Get(Values(actor),"rig_bones",new GArray()).AsGodotArray();if(bones.Count==0)warn(owner,actor.Get("display_name").AsString()+": Skeleton physics needs a Skeleton Rig actor.");var names=config["bones"].AsGodotArray();foreach(var name in names)if(!bones.Any(value=>value.AsGodotDictionary()["name"].AsString()==name.AsString()))warn(owner,actor.Get("display_name").AsString()+": missing bone "+name.AsString());for(int i=0;i<bones.Count;i++){string name=bones[i].AsGodotDictionary()["name"].AsString();if(!names.Contains(name))continue;var bonePose=bone_world(owner,id,name,time);float length=.3f;var axis=Vector3.Up;foreach(var value in bones){var child=value.AsGodotDictionary();var rest=child["rest"].AsTransform3D().Origin;if(child["parent"].AsInt32()==i&&rest.Length()>.001){length=rest.Length();axis=rest.Normalized();break;}}state["bones"].AsGodotDictionary()[name]=new Settings{["pose"]=bonePose,["point"]=bonePose*(axis*length),["v"]=velocity,["axis"]=axis,["length"]=length,["index"]=i,["anchor"]=bonePose.Origin,["root_v"]=velocity};}}
        if(type==6)KiwiFluidBridge.initialize(owner,id,state,config,time);if(type==7)owner.powder.initialize(owner,id,state,config,time);if(type==8)_growth.initialize(owner,id,state,config,time);if(type==9)FogMotionBridge.initialize(owner,id,state,config,time);
    }
    public void ensure_graph(KiwiTimelinePhysics owner,string id,Settings state,Settings config){var prototype=owner.prototypes[id].AsGodotDictionary();bool collectFaces = state["type"].AsInt32() == 4;
        string key=state["initial_time"].ToString()+":"+state["type"].ToString();if(prototype["graph_key"].AsString()==key&&prototype["graph"].AsGodotDictionary().Count>0)return;prototype["graph"]=KiwiPhysicsGeometry.particles(simulation_geometry(owner,id,state,new Settings()),config["particles"].AsInt32(),state["initial_pose"].AsTransform3D(),collectFaces);prototype["graph_key"]=key;}
}
