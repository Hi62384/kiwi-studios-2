using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    public Transform3D animated_world(KiwiTimelinePhysics owner,string id,double time,bool simulatedParent,Settings visited)
        => AnimatedWorld(owner,id,time,simulatedParent,visited,true);
    private Transform3D AnimatedWorld(KiwiTimelinePhysics owner,string id,double time,bool simulatedParent,Settings visited,bool includeDrivers)
    {
        var actor=FindActor(owner,id);if(actor==null||visited.ContainsKey(id)||Get(Values(actor),"position").VariantType!=Variant.Type.Vector3)return Transform3D.Identity;visited=visited.Duplicate();visited[id]=true;double at=local(owner,actor,time);var values=Values(actor);var position=_animation.sampled_value(actor,new[]{"position"},at,Get(values,"position",Vector3.Zero)).AsVector3();var rotation=_animation.sampled_value(actor,new[]{"rotation"},at,Get(values,"rotation",Vector3.Zero)).AsVector3();var scale=_animation.sampled_value(actor,new[]{"scale"},at,Get(values,"scale",Vector3.One)).AsVector3();var transform=new Transform3D(Basis.FromEuler(rotation*(Mathf.Pi/180))*Basis.FromScale(scale)*Get(values,"model_basis_residual",Basis.Identity).AsBasis(),position);var result=transform;string parentId=actor.Get("parent_id").AsString();var states=owner.states;if(parentId.Length>0){var parentWorld=AnimatedWorld(owner,parentId,time,simulatedParent,visited,includeDrivers);if(simulatedParent&&states.TryGetValue(parentId,out var parentState)&&parentState.AsGodotDictionary()["initialized"].AsBool()){var parent=FindActor(owner,parentId);double weight=parent!=null?_settings.sample(parent,local(owner,parent,time))["influence"].AsDouble():1;parentWorld=parentWorld.InterpolateWith(parentState.AsGodotDictionary()["pose"].AsTransform3D(),(float)Math.Clamp(weight,0,1));}result=parentWorld*transform;}
        if(!includeDrivers)return result;
        foreach(var remote in SceneSources(owner,false)){string remoteId=remote.Get("id").AsString();if(remoteId==id||visited.ContainsKey(remoteId))continue;var clip=FindClip(owner,remoteId);if(clip==null||!_clips.contains_time(clip,time))continue;var settings=_animation.sampled_values(remote,local(owner,remote,time));if(Get(settings,"remote_actor","").AsString()!=id)continue;var source=animated_world(owner,remoteId,time,simulatedParent,visited);if(Get(settings,"set_position",true).AsBool())result.Origin=source.Origin;var basis=Get(settings,"set_rotation",true).AsBool()?source.Basis.Orthonormalized():result.Basis.Orthonormalized();result.Basis=basis*Basis.FromScale(Get(settings,"set_scale",true).AsBool()?source.Basis.Scale:result.Basis.Scale);}return result;
    }
    public Transform3D bone_world(KiwiTimelinePhysics owner, string id, string boneName, double time)
    {
        var actor = FindActor(owner, id);
        if (actor == null) return Transform3D.Identity;
        using var context = new Settings();
        var result = animated_world(owner, id, time, true, context);
        if (boneName.Length == 0) return result;
        using var bones = Get(Values(actor), "rig_bones", new GArray()).AsGodotArray();
        int index = -1;
        for (int i = 0; i < bones.Count; i++)
        {
            using var bone = bones[i].AsGodotDictionary();
            if (bone["name"].AsString() != boneName) continue;
            index = i;
            break;
        }
        if (index < 0)
        {
            warn(owner, actor.Get("display_name").AsString() + ": missing attachment bone " + boneName);
            return result;
        }

        double at = local(owner, actor, time);
        var sampled = actor is ActorData data ? SampleRigIk(owner, data, bones, time) : null;
        if (sampled != null) result *= sampled[index];
        else
        {
            var chain = new List<int>();
            var visited = new HashSet<int>();
            while (index >= 0 && index < bones.Count && visited.Add(index))
            {
                chain.Insert(0, index);
                using var bone = bones[index].AsGodotDictionary();
                index = bone["parent"].AsInt32();
            }
            using var poses = Get(Values(actor), "bone_poses", new Settings()).AsGodotDictionary();
            foreach (int i in chain)
            {
                using var authored = ActorRigBoneAddress.Pose(bones, poses, i);
                var position = _animation.sampled_value(actor, ActorRigBoneAddress.ReadPath(actor, bones, i, "position"), at,
                    Get(authored, "position", Vector3.Zero)).AsVector3();
                var rotation = _animation.sampled_value(actor, ActorRigBoneAddress.ReadPath(actor, bones, i, "rotation"), at,
                    Get(authored, "rotation", Vector3.Zero)).AsVector3();
                var scale = _animation.sampled_value(actor, ActorRigBoneAddress.ReadPath(actor, bones, i, "scale"), at,
                    Get(authored, "scale", Vector3.One)).AsVector3();
                result *= new Transform3D(Basis.FromEuler(rotation * (Mathf.Pi / 180)) * Basis.FromScale(scale), position);
            }
        }

        using var state = Get(owner.states, id, new Settings()).AsGodotDictionary();
        using var simulated = Get(state, "bones", new Settings()).AsGodotDictionary();
        using var physical = Get(simulated, boneName, new Settings()).AsGodotDictionary();
        if (physical.Count > 0)
        {
            using var config = _settings.sample(actor, at);
            using var boneSettings = config["bone_settings"].AsGodotDictionary();
            using var bone = Get(boneSettings, boneName, new Settings()).AsGodotDictionary();
            if (Get(bone, "enabled", true).AsBool())
                result = result.InterpolateWith(physical["pose"].AsTransform3D(), (float)Math.Clamp(
                    config["influence"].AsDouble() * Get(bone, "influence", 1.0).AsDouble(), 0, 1));
        }
        return result;
    }
    public Vector3 attachment(KiwiTimelinePhysics owner,string id,string bone,Vector3 offset,double time,Transform3D fallback){if(id.Length==0)return fallback*offset;if(FindActor(owner,id)==null){warn(owner,"Missing attachment actor: "+id);return fallback*offset;}return bone_world(owner,id,bone,time)*offset;}
    public Transform3D source_transform(KiwiTimelinePhysics owner,string id,Settings config,double time){var pose=animated_world(owner,id,time,true,new Settings());string attachment=config["attachment"].AsString();if(attachment.Length>0){if(FindActor(owner,attachment)!=null)pose=bone_world(owner,attachment,config["attachment_bone"].AsString(),time);else warn(owner,"Missing source attachment actor: "+attachment);}pose.Origin+=pose.Basis*config["pivot"].AsVector3();return pose;}
}
