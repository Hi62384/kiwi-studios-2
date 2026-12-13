using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    private static Vector3 KinematicAngularVelocity(Transform3D previous, Transform3D current, double duration)
    {
        if (!previous.IsFinite() || !current.IsFinite() || !double.IsFinite(duration) || duration <= 0 ||
            previous.Basis.Determinant() <= 1e-8f || current.Basis.Determinant() <= 1e-8f)
            return Vector3.Zero;
        var rotation = (current.Basis.Orthonormalized().GetRotationQuaternion() *
            previous.Basis.Orthonormalized().GetRotationQuaternion().Inverse()).Normalized();
        float angle = Mathf.Wrap(rotation.GetAngle(), -Mathf.Pi, Mathf.Pi);
        var velocity = rotation.GetAxis() * (float)(angle / duration);
        return velocity.IsFinite() ? velocity : Vector3.Zero;
    }
    public void step(KiwiTimelinePhysics owner,double time,double dt)
    {
        var previous = _stepScene;
        _stepScene = Model(owner) is ActorTimeline timeline ? new StepSceneIndex(owner, timeline) : null;
        try { StepActors(owner, time, dt); }
        finally { _stepScene = previous; }
    }

    private void StepActors(KiwiTimelinePhysics owner,double time,double dt)
    {
        owner.powder.SurfaceWear.ApplyCollision(owner);
        var fluid=owner.fluid;var destruction=owner.destruction;var powder=owner.powder;var world=owner.world;fluid.prepare_environment(owner,time);destruction.synchronize(owner,time-dt);owner.debris.refresh(owner,time);var configs=new Settings();var targets=new Settings();var fluidSteps=new Settings();var powderSteps=new Settings();var fogSteps=new Settings();var oldPoses=new Settings();var states=owner.states;var prototypes=owner.prototypes;foreach(var id in states.Keys){var state=states[id].AsGodotDictionary();oldPoses[id]=state["pose"];state["destruction_impacts"]=Get(state,"structure_pending_impacts",new GArray());state["structure_pending_impacts"]=new GArray();state["structure_contacts"]=new GArray();}
        foreach(var id in prototypes.Keys)
        {
            string actorId=id.AsString();var prototype=prototypes[id].AsGodotDictionary();var state=states[id].AsGodotDictionary();var actor=prototype["actor"].As<Resource>();var clip=prototype["clip"].As<Resource>();var config=_settings.sample(actor,local(owner,actor,time));config["environment_wind"]=config["enabled"].AsBool()?environment_wind(owner,actor,time,state["initialized"].AsBool()&&state["active"].AsBool()&&(config["type"].AsInt32() is 0 or 2)&&config["body_mode"].AsInt32()==0?state["pose"].AsTransform3D().Origin:(Vector3?)null):Vector3.Zero;configs[id]=config;var target=animated_world(owner,actorId,time,true,new Settings());targets[id]=target;int type=config["type"].AsInt32();if(type==7)config["wind"]=config["wind"].AsVector3()+config["environment_wind"].AsVector3();if(Get(Values(actor),"destruction_enabled",false).AsBool())config["mass"]=destruction.mass(owner,actorId,state,_animation.sampled_values(actor,local(owner,actor,time)),config["mass"].AsDouble());if(Math.Abs(target.Basis.Determinant())>.00000001&&state["initialized"].AsBool()){var pose=state["pose"].AsTransform3D();pose.Basis=pose.Basis.Orthonormalized()*Basis.FromScale(target.Basis.Scale);state["pose"]=pose;}if(is_baking(owner,actorId)&&(config["mode"].AsInt32() is 3 or 4))config["mode"]=Get(config["bake"].AsGodotDictionary(),"source_mode",1).AsInt32();double at=local(owner,actor,time),speed=clip.Get("playback_speed").AsDouble(),start=clip.Get("start_time").AsDouble()-clip.Get("source_offset").AsDouble()/((type is 6 or 7)&&double.IsFinite(speed)&&speed>0?speed:Math.Max(.001,speed));bool enabled=config["enabled"].AsBool()&&time>=start-.000001&&time<clip.Get("start_time").AsDouble()+clip.Get("duration").AsDouble()&&at>=config["activation"].AsDouble()-.000001;bool wasActive=state["active"].AsBool();state["active"]=enabled;int mode=config["mode"].AsInt32(),body=config["body_mode"].AsInt32();if(!enabled||mode==0){state["v"]=enabled&&wasActive?(target.Origin-state["pose"].AsTransform3D().Origin)/(float)Math.Max(.00001,dt*speed):Vector3.Zero;state["w"]=enabled&&wasActive?KinematicAngularVelocity(oldPoses[id].AsTransform3D(),target,dt*speed):Vector3.Zero;state["pose"]=target;state["initialized"]=false;}else if(!state["initialized"].AsBool()||state["type"].AsInt32()!=type)
            {
                double activationTime=type==7?PowderActivationTime(owner,actor,clip,config,time,dt):time;
                using var initialConfig=type==7?_settings.sample(actor,local(owner,actor,activationTime)):config.Duplicate();
                initialize(owner,actorId,state,initialConfig,activationTime);
            }if(enabled&&(type is 0 or 2)&&(body is 1 or 2)&&(mode is 1 or 2)){state["v"]=body==2?(target.Origin-state["pose"].AsTransform3D().Origin)/(float)Math.Max(.00001,dt*speed):Vector3.Zero;state["w"]=body==2&&!Mathf.IsEqualApprox(state["initial_time"].AsDouble(),time)?KinematicAngularVelocity(oldPoses[id].AsTransform3D(),target,dt*speed):Vector3.Zero;state["pose"]=target;}state["responds"]=enabled&&(type is 0 or 2)&&body==0&&(mode is 1 or 2)&&(config["end"].AsDouble()<0||at<config["end"].AsDouble());world.place(id.AsString(),state["pose"].AsTransform3D(),config["collision"].AsBool()&&enabled&&(type is 0 or 2)&&!Get(state,"destruction_detached",false).AsBool());
        }
        StepHistoricalVfx(owner, configs, targets, time, dt);
        ApplyParticleWaveImpacts(owner, configs, oldPoses, time, dt);
        foreach(var id in prototypes.Keys)
        {
            string actorId=id.AsString();var state=states[id].AsGodotDictionary();var config=configs[id].AsGodotDictionary();var prototype=prototypes[id].AsGodotDictionary();int mode=config["mode"].AsInt32(),type=config["type"].AsInt32(),body=config["body_mode"].AsInt32();if(!state["active"].AsBool()||mode==0)continue;if(mode==3){var frozen=config["frozen"].AsGodotDictionary();if(Get(frozen,"state").VariantType==Variant.Type.Dictionary)states[id]=snapshot(new Settings{[id]=frozen["state"]})[id];continue;}if(mode==4){var bake=config["bake"].AsGodotDictionary();var baked=this.baked(owner,bake,type==9?FogBakeSampleTime(owner,actorId,bake,time):time);if(baked.Count>0){baked["responds"]=false;states[id]=baked;continue;}warn(owner,prototype["actor"].As<Resource>().Get("display_name").AsString()+": bake is stale or outside its interval; using live replay.");config["mode"]=Get(config["bake"].AsGodotDictionary(),"source_mode",1).AsInt32();state["responds"]=body==0&&(type is 0 or 2);}if(config["end"].AsDouble()>=0&&local(owner,prototype["actor"].As<Resource>(),time)>=config["end"].AsDouble())continue;if(Get(state,"destruction_detached",false).AsBool()||(type is 0 or 2)&&(body is 1 or 2))continue;double playbackSpeed=prototype["clip"].As<Resource>().Get("playback_speed").AsDouble();double h=dt*((type is 6 or 7)&&double.IsFinite(playbackSpeed)&&playbackSpeed>0?playbackSpeed:Math.Max(.001,playbackSpeed));if(type==7)
            {
                double activeTime=Math.Clamp(time-state["initial_time"].AsDouble(),0,dt);
                h=activeTime*playbackSpeed;
            }
            else if(Mathf.IsEqualApprox(state["initial_time"].AsDouble(),time))h=0;if(h<=0)continue;switch(type){case 0:case 2:rigid(owner,actorId,state,config,targets[id].AsTransform3D(),time,h);break;case 1:case 4:case 5:particles(owner,actorId,state,config,time,h);break;case 3:skeleton(owner,actorId,state,config,time,h);break;case 6:fluidSteps[id]=h;break;case 7:powder.step(owner,actorId,state,config,time,h);powderSteps[id]=h;break;case 8:state["pose"]=_growth.world(owner,actorId,time);particles(owner,actorId,state,config,time,h);break;case 9:if(state["initialized"].AsBool())fogSteps[id]=h;break;}
        }
        foreach(var id in prototypes.Keys){var state=states[id].AsGodotDictionary();var config=configs[id].AsGodotDictionary();world.place(id.AsString(),state["pose"].AsTransform3D(),config["collision"].AsBool()&&state["active"].AsBool()&&(config["type"].AsInt32() is 0 or 2)&&!Get(state,"destruction_detached",false).AsBool());}destruction.step(owner,time,dt);owner.structure.step(owner,time,dt);if(fluidSteps.Count>0||fogSteps.Count>0){fluid.update_proxies(owner,time);foreach(var id in fluidSteps.Keys){fluid.step(owner,id.AsString(),states[id].AsGodotDictionary(),configs[id].AsGodotDictionary(),time,fluidSteps[id].AsDouble());var contacts=states[id].AsGodotDictionary()["fluid_contacts"];if(Count(contacts)>0)owner.EmitSignal("fluid_contacts",id,time,contacts);}}if(powderSteps.Count>0)powder.SimulateWithStepConfigs(owner,powderSteps,time,dt,oldPoses,configs);foreach(var id in fogSteps.Keys){double h=fogSteps[id].AsDouble();FogMotionBridge.step_with_vfx(owner,id.AsString(),states[id].AsGodotDictionary(),configs[id].AsGodotDictionary(),time,h,_historicalFog.GetValueOrDefault(id.AsString()),h>0?(float)(dt/h):0f);}_historicalFog.Clear();
    }
}
