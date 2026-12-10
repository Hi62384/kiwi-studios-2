using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PowderTransportOperations:RefCounted
{
    private readonly PhysicsSettingsOperations _settings=new();private readonly PowderFluidOperations _fluid=new();private readonly DestructionDefinitionOperations _definition=new();
    private static Variant Get(Settings data,string key,Variant fallback=default)=>data.TryGetValue(key,out var value)?value:fallback;
    private sealed class State
    {
        internal Settings Data,Deposits;internal Vector3[] Points,Velocities,Spins;internal Vector4[] Orientations;internal byte[] Phase;internal float[] Masses,Radii,Compaction,Sleep,Settle;internal int[] Ids;internal double[] Births;internal double Time;
        internal State(Settings data){Data=data;Deposits=data["powder_deposits"].AsGodotDictionary();Points=data["points"].AsVector3Array();Velocities=data["velocities"].AsVector3Array();Orientations=PowderAngularMotion.ReadOrientations(data,Points.Length);Spins=PowderAngularMotion.ReadSpins(data,Points.Length);Phase=data["powder_phase"].AsByteArray();Masses=data["powder_masses"].AsFloat32Array();Radii=data["powder_radii"].AsFloat32Array();Compaction=data["powder_compaction"].AsFloat32Array();Sleep=data["powder_sleep"].AsFloat32Array();Settle=data["powder_settle"].AsFloat32Array();Ids=data["powder_ids"].AsInt32Array();Births=Get(data,"powder_birth_times",Array.Empty<double>()).AsFloat64Array();Time=Get(data,"powder_time",double.NaN).AsDouble();}
        internal float ActiveDuration(int index, double step)
        {
            if (!double.IsFinite(step) || step <= 0) return 0;
            double active = index < Births.Length && double.IsFinite(Births[index]) && double.IsFinite(Time)
                ? Math.Clamp(Time - Births[index], 0, step) : step;
            return (float)active;
        }
        internal void Release(int i,Vector3 velocity){Deposits.Remove(Ids[i]);Phase[i]=0;Velocities[i]=velocity;Sleep[i]=0;Settle[i]=0;Data["powder_releases"]=Get(Data,"powder_releases",0).AsInt64()+1;}
        internal void Commit()
        {
            Data["points"] = Points;
            Data["velocities"] = Velocities;
            Data[PowderAngularMotion.Orientations] = Orientations;
            Data["powder_phase"] = Phase;
            Data["powder_compaction"] = Compaction;
            Data["powder_sleep"] = Sleep;
            Data["powder_settle"] = Settle;
            Data[PowderAngularMotion.Spins] = Spins;
        }
    }
    public void fields(Resource definition,GArray rows){foreach(var value in rows){var row=value.AsGodotArray();string key=row[0].AsString();var hints=row[3].AsGodotDictionary().Duplicate(true);if(key is not ("powder_deposition" or "powder_adhesion" or "powder_settling" or "powder_displacement" or "powder_erosion" or "powder_airborne"))hints["advanced"]=true;_definition.add(definition,key,row[1].AsString(),row[2],"Deposition & Transport",hints,true);}}
    public void release(Settings state,int index,Vector3 velocity){var data=new State(state);data.Release(index,velocity);data.Commit();}
    internal static void ApplyVfxImpulses(Settings state, Vector3[] velocities,
        System.Collections.Generic.IEnumerable<int> changed, System.Collections.Generic.IEnumerable<int> released)
    {
        var data = new State(state);
        if (velocities.Length != data.Velocities.Length) return;
        foreach (int index in released)
            if ((uint)index < (uint)data.Phase.Length && data.Phase[index] == 1 && velocities[index].IsFinite())
                data.Release(index, velocities[index]);
        foreach (int index in changed)
            if ((uint)index < (uint)data.Velocities.Length && velocities[index].IsFinite())
            {
                data.Velocities[index] = velocities[index];
                data.Sleep[index] = 0;
                data.Settle[index] = 0;
            }
        data.Commit();
    }
    private Settings Config(KiwiTimelinePhysics controller,string id,double time){var actor=controller.prototypes[id].AsGodotDictionary()["actor"].As<ActorData>();return _settings.sample(actor,controller._local(actor,time));}
    private static int ProxyIndex(string proxy)
    {
        int marker = proxy.LastIndexOf(":p", StringComparison.Ordinal);
        return marker >= 0 && int.TryParse(proxy.AsSpan(marker + 2), out int index) && index >= 0 ? index : -1;
    }
    private static Settings ProxyBodies(KiwiTimelinePhysics controller)=>controller.fluid.proxies.bodies;
    private static bool PowderSupportValid(KiwiTimelinePhysics controller, Settings deposit,
        System.Collections.Generic.Dictionary<string, System.Collections.Generic.HashSet<int>> cache)
    {
        string actor = Get(deposit, "powder_support_actor", "").AsString();
        if (actor.Length == 0) return true; // Existing deposits can predate grain-to-grain support.
        if (!cache.TryGetValue(actor, out var attached))
        {
            attached = new System.Collections.Generic.HashSet<int>();
            var state = Get(controller.states, actor, new Settings()).AsGodotDictionary();
            if (Get(state, "active", false).AsBool())
            {
                var ids = Get(state, "powder_ids", Array.Empty<int>()).AsInt32Array();
                var phase = Get(state, "powder_phase", Array.Empty<byte>()).AsByteArray();
                for (int i = 0; i < Math.Min(ids.Length, phase.Length); i++)
                    if (phase[i] == 1) attached.Add(ids[i]);
            }
            cache[actor] = attached;
        }
        return deposit.TryGetValue("powder_support_id", out var grain) && attached.Contains(grain.AsInt32());
    }
    public void before(KiwiTimelinePhysics controller,GArray batches,double time,Settings motions)
    {
        var supportCache=new System.Collections.Generic.Dictionary<string,System.Collections.Generic.HashSet<int>>(StringComparer.Ordinal);
        var supportPoints=new System.Collections.Generic.Dictionary<string,Vector3[]>(StringComparer.Ordinal);
        var supportConfigs=new System.Collections.Generic.Dictionary<string,Settings>(StringComparer.Ordinal);
        foreach(var value in batches){var batch=value.AsGodotDictionary();if(!batch["moving"].AsBool())continue;var state=new State(batch["state"].AsGodotDictionary());var s=batch["settings"].AsGodotDictionary();var fluidRows=Get(s,"powder_erosion",true).AsBool()&&state.Deposits.Count>0?_fluid.fluids(controller,batch,time):new GArray();var fluids=new System.Collections.Generic.List<PowderFluidOperations.Fluid>();foreach(var fluidRow in fluidRows)fluids.Add(new PowderFluidOperations.Fluid(fluidRow.AsGodotDictionary()));double grainSpeed=controller.prototypes[batch["id"]].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed;double clearAt=Get(s,"powder_clear_at",-1).AsDouble(),h=batch["h"].AsDouble();bool clear=clearAt>=0&&state.Data["powder_time"].AsDouble()>=clearAt&&!Get(state.Data,"powder_cleared",false).AsBool();if(clear)state.Data["powder_cleared"]=true;var gravity=batch["gravity"].AsVector3();for(int i=0;i<state.Points.Length;i++){if(state.Phase[i]!=1)continue;var deposit=state.Deposits.TryGetValue(state.Ids[i],out var item)?item.AsGodotDictionary():new Settings();string owner=Get(deposit,"actor","").AsString();var other=Get(controller.states,owner,new Settings()).AsGodotDictionary();if(clear||!PowderSupportValid(controller,deposit,supportCache)||!Get(s,"powder_deposition",false).AsBool()||other.Count==0||!Get(other,"active",false).AsBool()||!controller.prototypes.ContainsKey(owner)){state.Release(i,state.Velocities[i]);continue;}if(!supportConfigs.TryGetValue(owner,out var config)){config=Config(controller,owner,time);supportConfigs[owner]=config;}if(!config["collision"].AsBool()||!config["powder_accumulation"].AsBool()){state.Release(i,state.Velocities[i]);continue;}var pose=other["pose"].AsTransform3D();if(!pose.IsFinite()||Math.Abs(pose.Basis.Determinant())<1e-8f){state.Release(i,state.Velocities[i]);continue;}var previousRotation=PowderAngularMotion.Orientation(state.Orientations[i]);var next=pose*deposit["local"].AsVector3();if(deposit.TryGetValue("surface_local",out var contactLocation)){var wear=controller.powder.SurfaceWear.Offset(owner,contactLocation.AsVector3())-Get(deposit,"wear_at_attach",Vector3.Zero).AsVector3();if(wear.Length()>state.Radii[i]*.1f){state.Release(i,state.Velocities[i]);continue;}next+=pose.Basis*wear;}var normal=(pose.Basis.Inverse().Transposed()*deposit["normal"].AsVector3()).Normalized();if(deposit.TryGetValue("local_rotation",out var localRotation))state.Orientations[i]=PowderAngularMotion.Pack((pose.Basis.Orthonormalized().GetRotationQuaternion()*PowderAngularMotion.Orientation(localRotation.AsVector4())).Normalized());string proxy=Get(deposit,"proxy","").AsString();int index=ProxyIndex(proxy);var proxyBodies=ProxyBodies(controller);if(proxyBodies.ContainsKey(proxy)&&deposit.ContainsKey("proxy_local")){var proxyPose=PhysicsServer3D.BodyGetState(proxyBodies[proxy].AsGodotDictionary()["rid"].AsRid(),PhysicsServer3D.BodyState.Transform).AsTransform3D();if(proxyPose.IsFinite()&&Math.Abs(proxyPose.Basis.Determinant())>=1e-8f){next=proxyPose*deposit["proxy_local"].AsVector3();normal=(proxyPose.Basis.Inverse().Transposed()*deposit["proxy_normal"].AsVector3()).Normalized();if(deposit.TryGetValue("proxy_rotation",out var proxyRotation))state.Orientations[i]=PowderAngularMotion.Pack((proxyPose.Basis.Orthonormalized().GetRotationQuaternion()*PowderAngularMotion.Orientation(proxyRotation.AsVector4())).Normalized());if(deposit.TryGetValue("proxy_surface_local",out var proxySurface))deposit["surface_local"]=pose.AffineInverse()*(proxyPose*proxySurface.AsVector3());if(deposit.TryGetValue("proxy_surface_normal",out var proxySurfaceNormal))deposit["surface_normal_local"]=pose.Basis.Transposed()*(proxyPose.Basis.Inverse().Transposed()*proxySurfaceNormal.AsVector3());deposit["local"]=pose.AffineInverse()*next;deposit["normal"]=pose.Basis.Transposed()*normal;deposit["local_rotation"]=PowderAngularMotion.Pack((pose.Basis.Orthonormalized().GetRotationQuaternion().Inverse()*PowderAngularMotion.Orientation(state.Orientations[i])).Normalized());}}else{if(!supportPoints.TryGetValue(owner,out var otherPoints)){otherPoints=Get(other,"points",Array.Empty<Vector3>()).AsVector3Array();supportPoints[owner]=otherPoints;}if(index>=0&&index<otherPoints.Length){next=otherPoints[index]+deposit["proxy_offset"].AsVector3();deposit["local"]=pose.AffineInverse()*next;if(deposit.TryGetValue("proxy_surface_offset",out var surfaceOffset))deposit["surface_local"]=pose.AffineInverse()*(otherPoints[index]+surfaceOffset.AsVector3());}}if(!next.IsFinite()||!normal.IsFinite()||normal.IsZeroApprox()){state.Release(i,state.Velocities[i]);continue;}var rotationDelta=(PowderAngularMotion.Orientation(state.Orientations[i])*previousRotation.Inverse()).Normalized();float rotationAngle=Mathf.Wrap(rotationDelta.GetAngle(),-Mathf.Pi,Mathf.Pi);state.Spins[i]=double.IsFinite(h)&&h>0&&Math.Abs(rotationAngle)>1e-6f?(rotationDelta.GetAxis()*(rotationAngle/(float)h)).LimitLength(360):Vector3.Zero;var velocity=(next-state.Points[i])/(float)Math.Max(.000001,h);state.Points[i]=next;state.Velocities[i]=velocity;double mass=Math.Max(1e-9,state.Masses[i]),radius=state.Radii[i],g=gravity.Length()*s["gravity_scale"].AsDouble(),support=Math.Max(0,normal.Dot((-gravity).Normalized())),resistance=(Get(s,"powder_adhesion",0).AsDouble()+config["powder_adhesion"].AsDouble()+s["cohesion"].AsDouble()+mass*g*support*s["static_friction"].AsDouble())*(1+state.Compaction[i]);var relative=batch["wind"].AsVector3()-velocity;float aspect=PowderGrainContactShape.Aspect(s);var axis=PowderAngularMotion.Orientation(state.Orientations[i])*Vector3.Up;double force=.5*1.225*s["air_drag"].AsDouble()*PowderGrainContactShape.ProjectedArea(radius,aspect,axis,relative)*relative.LengthSquared()*s["wind_influence"].AsDouble()*Get(s,"powder_wind_erosion",1).AsDouble();var transportVelocity=relative;foreach(var fluid in fluids){if(!_fluid.SampleFlow(fluid,next,h,grainSpeed,out var flow,out var occupancy))continue;var shear=flow-velocity;force+=.5*fluid.Values["fluid_density"].AsDouble()*PowderGrainContactShape.ProjectedArea(radius,aspect,axis,shear)*shear.LengthSquared()*occupancy*s["fluid_strength"].AsDouble()*Get(s,"powder_fluid_erosion",1).AsDouble();transportVelocity+=shear*(float)occupancy;}double downhill=Math.Sqrt(Math.Max(0,1-support*support))*mass*g,ratio=(force+downhill)/Math.Max(1e-9,resistance);if(Get(s,"powder_erosion",true).AsBool())deposit["damage"]=Math.Max(0,Get(deposit,"damage",0).AsDouble()+(ratio-1)*h/Math.Max(.01,Get(s,"powder_erosion_resistance",1).AsDouble()));if(Get(deposit,"damage",0).AsDouble()>=Get(s,"powder_reactivation",.15).AsDouble()){state.Release(i,velocity+transportVelocity*.15f+normal*(float)Math.Min(1,Math.Sqrt(force/mass)*.05));continue;}if(Get(s,"powder_displacement",true).AsBool()){var settings=batch["config"].AsGodotDictionary();var hit=controller.world.point_motion(batch["id"].AsString(),next,next,radius,settings["layer"].AsInt32(),settings["mask"].AsInt32(),new GArray{owner});var displacement=hit["position"].AsVector3()-next;var hits=hit["hits"].AsGodotArray();foreach(var contactValue in hits){var contact=contactValue.AsGodotDictionary();double depth=Math.Max(0,Get(contact,"depth",0).AsDouble()-.002);if(depth>displacement.Length())displacement=contact["normal"].AsVector3()*(float)Math.Min(depth,radius);}if(hits.Count>0&&displacement.Length()>radius*.02){string target=hits[0].AsGodotDictionary()["actor"].AsString();var movement=Get(motions,target,new Settings{["linear"]=Vector3.Zero}).AsGodotDictionary()["linear"].AsVector3();if(movement.Length()+displacement.Length()/Math.Max(.000001,h)>Get(s,"powder_displacement_resistance",.2).AsDouble()){state.Points[i]=next+displacement;state.Release(i,velocity+movement/(float)Math.Max(.000001,grainSpeed));continue;}}}state.Compaction[i]=(float)Math.Min(1,state.Compaction[i]+Get(s,"powder_deposit_compaction",.3).AsDouble()*h*.1);}state.Commit();}
        foreach(var config in supportConfigs.Values) config.Dispose();
        ReleaseUnsupportedStack(controller,batches);
    }
}
