using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    private readonly DestructionAuthoringOperations _authoring=new();
    public void apply(KiwiTimelinePhysics owner,double time)
    {
        var prototypes=owner.prototypes;var displayed=owner.display_states;foreach(var key in prototypes.Keys){string id=key.AsString();var node=runtime(owner,id);if(node==null||!displayed.ContainsKey(key))continue;var prototype=prototypes[key].AsGodotDictionary();var actor=prototype["actor"].As<Resource>();var state=displayed[key].AsGodotDictionary();var config=_settings.sample(actor,local(owner,actor,time));int type=config["type"].AsInt32();if(type==ParticleHistoricalSimulation.PhysicsType){if(node is ActorRuntime { active: true, ParticleEmitters: { } effect }){using var historical=state.GetValueOrDefault(ParticleHistoricalSimulation.StateKey,new Settings()).AsGodotDictionary();effect.RenderHistoricalFrames(historical);}continue;}bool active=config["enabled"].AsBool()&&state["initialized"].AsBool();if(type==9){if(active){if(config["mode"].AsInt32()==4&&!is_baking(owner,id)){using var bake=config["bake"].AsGodotDictionary();var retimed=baked(owner,bake,FogBakeSampleTime(owner,id,bake,time));if(retimed.Count>0){state=retimed;displayed[key]=state;}}FogMotionBridge.apply(owner,id,state,time);}else FogMotionRender.clear(node);continue;}
            if (node is KiwiPowderRuntime powder)
            {
                if (active)
                {
                    powder.show_state(state);
                    if (powder.Bulk.Warning.Length > 0) warn(owner, powder.Bulk.Warning);
                }
                else powder.clear_grains();
                continue;
            }
            if(Derived(node,"res://scripts/actors/physics/fluid/KiwiFluidRuntime.cs")){if(active){node.Call("show_state",state,_animation.sampled_values(actor,local(owner,actor,time)));string error=Get(node.Get("surface_stats").AsGodotDictionary(),"error","").AsString();if(error.Length>0)warn(owner,error);}else node.Call("clear_surface");continue;}if(!active)continue;if(type==8){_growth.apply(owner,id,state,config,time);continue;}float influence=Math.Clamp(config["influence"].AsSingle(),0,1);node.Call("apply_remote_transform",animated_world(owner,id,time,false,new Settings()).InterpolateWith(state["pose"].AsTransform3D(),influence),true,true,false);var geometry=prototype["geometry"].AsGodotDictionary();var meshes=geometry["meshes"].AsGodotArray();if(config["collision_only"].AsBool())HidePhysicsMeshes(meshes);var points=state["points"].AsVector3Array();if((type is 1 or 4)&&points.Length>0){ensure_graph(owner,id,state,config);var graph=prototype["graph"].AsGodotDictionary();if(Get(graph,"error","").AsString().Length==0)KiwiPhysicsGeometry.deform(graph,points,influence);}
            if(type==5&&points.Length>1){var rope=Get(prototype,"rope_node").AsGodotObject() as MeshInstance3D;if(!GodotObject.IsInstanceValid(rope)){rope=new MeshInstance3D{Name="TimelinePhysicsRope"};node.AddChild(rope);prototype["rope_node"]=rope;}Material? material=null;if(meshes.Count>0){var materials=meshes[0].AsGodotDictionary()["materials"].AsGodotArray();if(materials.Count>0)material=materials[0].As<Material>();}rope!.Mesh=KiwiPhysicsGeometry.rope_mesh(points,rope.GlobalTransform.AffineInverse(),config["rope_radius"].AsDouble(),material);rope.Visible=node.Get("active").AsBool();HidePhysicsMeshes(meshes);}
            if(type==3&&Derived(node,"res://scripts/actors/examples/ActorSkeletonRigRuntime.cs")){var skeleton=node.Get("skeleton").As<Skeleton3D>();var settings=config["bone_settings"].AsGodotDictionary();foreach(var name in state["bones"].AsGodotDictionary().Keys){int index=skeleton.FindBone(name.AsString());var rule=Get(settings,name.AsString(),new Settings()).AsGodotDictionary();if(index<0||!Get(rule,"enabled",true).AsBool())continue;var bone=state["bones"].AsGodotDictionary()[name].AsGodotDictionary();var basis=skeleton.GlobalTransform*skeleton.GetBoneGlobalPose(index);float weight=influence*Get(rule,"influence",1.0).AsSingle();skeleton.SetBoneGlobalPose(index,skeleton.GlobalTransform.AffineInverse()*basis.InterpolateWith(bone["pose"].AsTransform3D(),Math.Clamp(weight,0,1)));}skeleton.Call("force_update_all_bone_transforms");}
        }
        var controller = (KiwiTimelinePhysics)owner;
        if (!controller.pending)
        {
            controller.powder.SurfaceWear.ApplyVisual(controller, time);
            _authoring.apply_overrides(controller, time);
        }
        if (controller.destruction is KiwiDestructionBridge destruction)
            destruction.apply(controller, time);
        if (controller.vfx is KiwiDestructionVFX effects)
            effects.apply(controller, time);
    }
    private double FogBakeSampleTime(KiwiTimelinePhysics owner,string id,Settings bake,double time)
    {
        using var values=FogMotionBridge.values(owner,id,time);
        double speed=values.GetValueOrDefault("fog_bake_playback_speed",1.0).AsDouble();
        double offset=values.GetValueOrDefault("fog_bake_time_offset",0.0).AsDouble();
        double start=Get(bake,"from",double.NaN).AsDouble(),end=Get(bake,"to",double.NaN).AsDouble();
        if(!double.IsFinite(speed)||speed<0||!double.IsFinite(offset)||!double.IsFinite(start)||
            !double.IsFinite(end)||end<start||(speed==1.0&&offset==0.0))return time;
        double sample=start+(time-start)*speed+offset;
        return double.IsFinite(sample)?Math.Clamp(sample,start,end):time;
    }
    private static void HidePhysicsMeshes(GArray meshes){foreach(var value in meshes){var item=value.AsGodotDictionary()["node"].AsGodotObject();if(GodotObject.IsInstanceValid(item)&&item is Node3D node){node.SetMeta("kiwi_physics_hidden",true);node.Hide();}}}
    public void freeze(KiwiTimelinePhysics owner,RefCounted model,Resource actor)
    {
        string id=actor.Get("id").AsString();var displayed=owner.display_states;if(!displayed.ContainsKey(id))return;var before=_settings.authored(actor);var after=before.Duplicate(true);var state=snapshot(new Settings{[id]=displayed[id]})[id].AsGodotDictionary();double time=owner.requested_time;var frozen=new Settings{["state"]=state,["time"]=time};after["frozen"]=frozen;after["mode"]=3;state["v"]=Vector3.Zero;state["w"]=Vector3.Zero;state["responds"]=false;state["velocities"]=new Vector3[state["velocities"].AsVector3Array().Length];if(state.ContainsKey("fog_velocity"))state["fog_velocity"]=new Vector3[state["fog_velocity"].AsVector3Array().Length];if(before["type"].AsInt32()==8){var shapes=new Settings();var source=_growth.points(owner,id,time);var transform=_growth.world(owner,id,time);var growth=_growth.data(actor);var geometry=new SurfaceGrowthGeometry();var controls=Get(Get(owner.prototypes[id].AsGodotDictionary(),"growth",new Settings()).AsGodotDictionary(),"controls",new GArray()).AsGodotArray();var points=state["points"].AsVector3Array();foreach(var value in controls){var control=value.AsGodotDictionary();var inverse=(transform*geometry.point_frame(growth!,control["root"].AsGodotDictionary(),source)).AffineInverse();int count=control["count"].AsInt32(),first=control["first"].AsInt32();var result=new Vector3[count];for(int i=0;i<count;i++)result[i]=inverse*points[first+i];shapes[control["id"]]=result;}frozen["growth_shapes"]=shapes;}foreach(var value in state["bones"].AsGodotDictionary().Values){var bone=value.AsGodotDictionary();bone["v"]=Vector3.Zero;bone["root_v"]=Vector3.Zero;}var history=model.Get("history").As<UndoRedo>();var action=new PhysicsSettingsHistoryAction(model,actor,before,after);history.CreateAction("Freeze Physics");history.AddDoMethod(new Callable(action,nameof(PhysicsSettingsHistoryAction.restore_after)));history.AddUndoMethod(new Callable(action,nameof(PhysicsSettingsHistoryAction.restore_before)));history.AddDoReference(action);history.CommitAction();
    }
}
