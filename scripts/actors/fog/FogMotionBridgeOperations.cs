using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogMotionBridgeOperations:RefCounted
{
    private readonly ActorAnimationOperations _animation=new();private readonly FogTransportOperations _solver=new();private readonly FogFieldOperations _field=new();private readonly FogMotionDefinitionOperations _definition=new();private readonly FogGroundSamplerOperations _ground=new();private readonly FogMeshOperations _mesh=new();private readonly FogMotionRenderOperations _render=new();
    private static double N(Settings v,string key,double fallback=0)=>v.GetValueOrDefault(key,fallback).AsDouble();private static Vector3 V(Settings v,string key,Vector3 fallback)=>v.GetValueOrDefault(key,fallback).AsVector3();
    private static ActorData Actor(KiwiTimelinePhysics controller, string id)
    {
        using var prototype = controller.prototypes[id].AsGodotDictionary();
        return prototype["actor"].As<ActorData>();
    }
    private static double Local(KiwiTimelinePhysics controller,string id,double time)=>controller._local(Actor(controller,id),time);
    private Resource? Resolve(Variant value){if(value.VariantType!=Variant.Type.Object||value.AsGodotObject() is not Resource resource)return null;return ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_reference.gd")?_animation.resolve_reference(resource):ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_data.gd")?resource:null;}
    public Settings values(KiwiTimelinePhysics controller,string id,double time)=>_animation.sampled_values(Actor(controller,id),Local(controller,id,time));
    public double mask_value(Settings source,Vector3 unit,Vector3 world)=>source.Count==0?1:Math.Clamp(_field.sample_prepared(source,unit,world)*mask_value(source["mask"].AsGodotDictionary(),unit,world),0,1);
    public Transform3D source_pose(KiwiTimelinePhysics controller,string id,Settings v,double time)
    {
        var actor=Actor(controller,id);string target=v.GetValueOrDefault("source_actor","").AsString();using var links=actor.values.GetValueOrDefault("fog_motion_links",new Settings()).AsGodotDictionary();target=links.GetValueOrDefault(target,target).AsString();var pose=target.Length>0?controller.bone_world(target,v.GetValueOrDefault("source_bone","").AsString(),time):controller.animated_world(id,time,true);pose.Origin=pose*V(v,"position",Vector3.Zero);return pose;
    }
    public void initialize(KiwiTimelinePhysics controller,string id,Settings state,Settings config,double time)
    {
        var v=values(controller,id,time);var world=controller.animated_world(id,time,true);
        if(!double.IsFinite(time)||!FogUsableTransform(world))
        {state["initialized"]=false;state["fog_transport_error"]="Fog initialization requires a finite, non-degenerate transform.";controller._warn(state["fog_transport_error"].AsString());return;}
        var dimensions=(V(v,"volume_size",new Vector3(4,2,4)).Abs()*world.Basis.Scale.Abs()).Max(Vector3.One*.01f);
        if(!dimensions.IsFinite()){state["initialized"]=false;state["fog_transport_error"]="Fog initialization requires finite dimensions.";controller._warn(state["fog_transport_error"].AsString());return;}
        var pose=new Transform3D(world.Basis.Orthonormalized(),world.Origin);int n=_definition.resolution(v);var rho=new float[n*n*n];
        if((int)N(v,"fog_initial")==0){var resource=Resolve(v.GetValueOrDefault("field",default(Variant)));var source=resource!=null?_field.prepare_cpu(resource.Get("values").AsGodotDictionary(),0):new Settings();string fieldError=source.GetValueOrDefault("error","").AsString();if(fieldError.Length>0)controller._warn("Initial fog: "+fieldError);int kind=(int)N(v,"shape",3);var boundary=new Godot.Collections.Array<Image>();if(resource!=null&&resource.Get("values").AsGodotDictionary().GetValueOrDefault("cloud_follow_ground",false).AsBool()){var ground=_ground.prepare(controller,pose,dimensions,resource.Get("values").AsGodotDictionary());if(ground.TryGetValue("image",out var image)&&image.VariantType==Variant.Type.Object&&image.AsGodotObject() is Image)source["ground"]=image;string error=ground.GetValueOrDefault("error","").AsString();if(error.Length>0)controller._warn(error);}Transform3D boundaryToUnit=Transform3D.Identity;bool actorBoundary=false;if(kind==7){string targetId=v.GetValueOrDefault("boundary_actor","").AsString();actorBoundary=targetId.Length>0;using var preparedBoundary=actorBoundary?FogActorOperations.PrepareActorBoundary(controller._runtime(targetId) as ActorRuntime,controller.animated_world(targetId,time,true),controller,time):_mesh.prepare(v.GetValueOrDefault("boundary_mesh","").AsString());string boundaryError=preparedBoundary.GetValueOrDefault("error","").AsString();if(boundaryError.Length>0)controller._warn("Initial fog boundary: "+boundaryError);if(actorBoundary&&boundaryError.Length==0)boundaryToUnit=preparedBoundary["world_to_unit"].AsTransform3D();foreach(var image in preparedBoundary.GetValueOrDefault("slices",new GArray()).AsGodotArray())boundary.Add(image.As<Image>());}var points=FogTransportOperations.Topology(n).Positions;for(int i=0;i<points.Length;i++){var unit=points[i]+Vector3.One*.5f;bool inside=true;if(kind is not (3 or 4 or 7)){int shape=kind switch{0=>2,1=>4,2=>3,5=>1,6=>5,_=>0};inside=_field.shape_distance(points[i]*dimensions,dimensions,shape)<=0;}else if(kind==7){var boundaryPoint=actorBoundary?boundaryToUnit*(pose*(points[i]*dimensions)):unit;inside=boundaryPoint.X>=0&&boundaryPoint.Y>=0&&boundaryPoint.Z>=0&&boundaryPoint.X<=1&&boundaryPoint.Y<=1&&boundaryPoint.Z<=1&&_field.sample_volume(boundary,boundaryPoint,false)>.5;}if(!inside)continue;double density=1;if(source.Count>0){var fields=source["values"].AsGodotDictionary();if(source.GetValueOrDefault("error","").AsString().Length==0&&fields.GetValueOrDefault("enabled",true).AsBool()&&(int)N(fields,"target")==0){var position=pose*(points[i]*dimensions);double mask=mask_value(source["mask"].AsGodotDictionary(),unit,position);density=_field.combine(1,_field.sample_prepared(source,unit,position),(int)N(fields,"combine",1),N(fields,"strength",1)*mask);}}rho[i]=(float)density;}}
        state.Remove("fog_heat"); state.Remove("fog_trapped_heat");
        state.Merge(_solver.initialize(n,dimensions,rho),true);state["fog_pose"]=pose;state["fog_world_window"]=(int)N(v,"fog_domain_behavior")==2;state.Remove("fog_boundary_to_unit");state["fog_time"]=Local(controller,id,time);state["fog_source_previous"]=new Settings();state["fog_obstacle_previous"]=new Settings();state["fog_source_domain"]=pose;state["fog_obstacle_domain"]=pose;state["fog_transport_error"]="";obstacles(controller,id,state,v,0,time);if(state.GetValueOrDefault("fog_transport_error","").AsString().Length==0)emit_sources(controller,id,state,v,time,0);string initError=state.GetValueOrDefault("fog_transport_error","").AsString();if(initError.Length>0){state["initialized"]=false;controller._warn(initError);}
    }
    public bool contains(Shape3D shape,Vector3 p,Vector3 padding)
    {
        if(shape is BoxShape3D box)return Math.Abs(p.X)<=box.Size.X*.5+padding.X&&Math.Abs(p.Y)<=box.Size.Y*.5+padding.Y&&Math.Abs(p.Z)<=box.Size.Z*.5+padding.Z;if(shape is SphereShape3D sphere)return p.Length()<=sphere.Radius+padding.Length()*.5;if(shape is CapsuleShape3D capsule){p.Y-=Math.Clamp(p.Y,-Math.Max(0,capsule.Height*.5f-capsule.Radius),Math.Max(0,capsule.Height*.5f-capsule.Radius));return p.Length()<=capsule.Radius+padding.Length()*.5;}if(shape is CylinderShape3D cylinder)return new Vector2(p.X,p.Z).Length()<=cylinder.Radius+Math.Max(padding.X,padding.Z)&&Math.Abs(p.Y)<=cylinder.Height*.5+padding.Y;if(shape is ConvexPolygonShape3D hull)return ConvexContains(hull,p,padding);return false;
    }
    public Aabb bounds(Shape3D shape)
    {
        Vector3 size=shape switch{BoxShape3D box=>box.Size,SphereShape3D sphere=>Vector3.One*sphere.Radius*2,CapsuleShape3D capsule=>new Vector3(capsule.Radius*2,capsule.Height,capsule.Radius*2),CylinderShape3D cylinder=>new Vector3(cylinder.Radius*2,cylinder.Height,cylinder.Radius*2),_=>Vector3.Zero};if(shape is ConvexPolygonShape3D hull){var points=hull.Points;if(points.Length>0){var box=new Aabb(points[0],Vector3.Zero);foreach(var point in points)box=box.Expand(point);return box;}}return new Aabb(-size*.5f,size);
    }
    public void interpolate(Settings result,Settings left,Settings right,double fraction)
    {
        if (!left.ContainsKey("fog_density") || !right.ContainsKey("fog_density")) return;
        if (!double.IsFinite(fraction)) return;
        float weight = (float)Math.Clamp(fraction, 0.0, 1.0);
        if (left["fog_n"].AsInt32() != right["fog_n"].AsInt32() ||
            !left["fog_size"].AsVector3().IsEqualApprox(right["fog_size"].AsVector3())) return;
        // Cached states can come from different grid versions or incomplete bakes.
        // Leave the selected discrete state intact instead of indexing mismatched buffers.
        foreach (string key in new[] { "fog_density", "fog_pressure", "fog_velocity", "fog_solid" })
            if (!left.ContainsKey(key) || !right.ContainsKey(key)) return;
        var leftDensity = left["fog_density"].AsFloat32Array();
        var rightDensity = right["fog_density"].AsFloat32Array();
        var leftPressure = left["fog_pressure"].AsFloat32Array();
        var rightPressure = right["fog_pressure"].AsFloat32Array();
        var velocity = left["fog_velocity"].AsVector3Array();
        var targetVelocity = right["fog_velocity"].AsVector3Array();
        int count = leftDensity.Length;
        if (rightDensity.Length != count || leftPressure.Length != count || rightPressure.Length != count ||
            velocity.Length != count || targetVelocity.Length != count || left["fog_solid"].AsByteArray().Length != count ||
            right["fog_solid"].AsByteArray().Length != count) return;
        var leftPose = left["fog_pose"].AsTransform3D();
        var rightPose = right["fog_pose"].AsTransform3D();
        double leftTime = left["fog_time"].AsDouble(), rightTime = right["fog_time"].AsDouble();
        if (!FogUsableTransform(leftPose) || !FogUsableTransform(rightPose) ||
            !double.IsFinite(leftTime) || !double.IsFinite(rightTime)) return;
        // Only update the pose and time after confirming the fields can be
        // blended; otherwise the discrete grid would be displayed in a
        // different frame from the one it was simulated in.
        var blendedPose = leftPose.InterpolateWith(rightPose, weight);
        // World-space windows must be compared in one coordinate frame before
        // blending. Exact cached samples are returned by the shared controller.
        if (left.GetValueOrDefault("fog_world_window", false).AsBool() &&
            right.GetValueOrDefault("fog_world_window", false).AsBool() && leftPose != rightPose)
        {
            using var a = left.Duplicate();
            using var b = right.Duplicate();
            if (!_solver.Recenter(a, blendedPose) || !_solver.Recenter(b, blendedPose)) return;
            result["fog_pose"] = blendedPose;
            result["fog_time"] = Mathf.Lerp(leftTime, rightTime, (double)weight);
            var density = a["fog_density"].AsFloat32Array();
            var otherDensity = b["fog_density"].AsFloat32Array();
            var flow = a["fog_velocity"].AsVector3Array();
            var otherFlow = b["fog_velocity"].AsVector3Array();
            for (int i = 0; i < density.Length; i++)
            {
                density[i] = Mathf.Lerp(density[i], otherDensity[i], weight);
                flow[i] = flow[i].Lerp(otherFlow[i], weight);
            }
            result["fog_density"] = density;
            BlendHeat(result, a, b, weight, density.Length);
            result.Remove("fog_trapped_heat");
            result["fog_velocity"] = flow;
            result["fog_pressure"] = new float[density.Length];
            result["fog_solid"] = FogTransportOperations.RemapSolid(weight < .5f ? left : right, blendedPose);
            result["fog_boundary_velocity"] = new Vector3[density.Length];
            result["fog_trapped"] = new Settings();
            result["fog_lost"] = Mathf.Lerp(a["fog_lost"].AsDouble(), b["fog_lost"].AsDouble(), (double)weight);
            return;
        }
        result["fog_pose"] = blendedPose;
        result["fog_time"] = Mathf.Lerp(leftTime, rightTime, (double)weight);
        foreach (string key in new[] { "fog_density", "fog_pressure" })
        {
            var prior = left[key].AsFloat32Array();
            var next = right[key].AsFloat32Array();
            for (int i = 0; i < prior.Length; i++) prior[i] = Mathf.Lerp(prior[i], next[i], weight);
            result[key] = prior;
        }
        for (int i = 0; i < velocity.Length; i++) velocity[i] = velocity[i].Lerp(targetVelocity[i], weight);
        BlendHeat(result, left, right, weight, count);
        result["fog_velocity"] = velocity;
        result["fog_solid"] = left["fog_solid"].AsByteArray();
    }
    private static void BlendHeat(Settings result, Settings left, Settings right, float weight, int count)
    {
        var priorHeat = left.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
        var nextHeat = right.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
        if (priorHeat.Length == count || nextHeat.Length == count)
        {
            var blended = new float[count];
            for (int i = 0; i < count; i++) blended[i] = Mathf.Lerp(priorHeat.Length == count ? priorHeat[i] : 0, nextHeat.Length == count ? nextHeat[i] : 0, weight);
            result["fog_heat"] = blended;
        }
        else result.Remove("fog_heat");
    }

    public void apply(KiwiTimelinePhysics controller, string id, Settings state, double time)
    {
        var runtime = controller._runtime(id);
        if (runtime == null) return;
        using var sampled = values(controller, id, time);
        using var result = _render.apply(runtime, state, sampled);
        int n = state["fog_n"].AsInt32();
        string error = result["error"].AsString();
        using var stats = new Settings
        {
            ["cpu_ms"] = state.GetValueOrDefault("fog_cpu_ms", 0.0), ["upload_ms"] = result["upload_ms"],
            ["cells"] = n * n * n, ["mass"] = _solver.total_mass(state), ["lost"] = state["fog_lost"], ["error"] = error
        };
        runtime.SetMeta("fog_motion_stats", stats);
        if (error.Length > 0) controller._warn(error);
    }
}
