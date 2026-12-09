using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Convert between the document's rest-space component transform and the
// bone-posed transform shown while an attachment is dragged in Object mode.
internal static class RigidObjectGesture
{
    internal const string StateKey="_kiwi_rigid_object_gesture";
    internal static string Capture(Control canvas,Dictionary<string,Resource> lookup,IEnumerable<string> selection)
    {
        string[] selected=selection.ToArray();
        var targets=lookup.Where(pair=>pair.Value.Get("binding").As<KiwiRigBinding>() is { rigid_bone_id.Length:>0 } &&
            selected.Any(id=>id==pair.Key||ModelDocumentOperations.Descendant(lookup,pair.Key,id))).ToArray();
        if(targets.Length==0)return "";
        if(canvas.Get("rig_tool").As<KiwiRigViewport>() is not { } tool)return "The attachment's armature preview is unavailable.";
        var pending=new List<(Resource Item,Godot.Collections.Dictionary State)>();
        foreach(var pair in targets)
        {
            var item=pair.Value;var binding=item.Get("binding").As<KiwiRigBinding>();string rigId=item.Get("skeleton_id").AsString();
            if(!lookup.TryGetValue(rigId,out var rig)||!tool.nodes.TryGetValue(rigId,out var raw)||
               raw.AsGodotObject() is not Skeleton3D skeleton||!GodotObject.IsInstanceValid(skeleton)||!skeleton.IsInsideTree())
                return "The attachment's armature preview is unavailable.";
            var bones=rig.Get("bones").AsGodotArray();int index=-1;
            for(int i=0;i<bones.Count;i++)if(bones[i].AsGodotDictionary().GetValueOrDefault("id","").AsString()==binding.rigid_bone_id){index=i;break;}
            if(index<0||index>=skeleton.GetBoneCount())return "The attachment's bone is unavailable.";
            using var math=new RigMath();var rest=math.globals(bones,false);
            if(index>=rest.Count||!rest[index].IsEqualApprox(skeleton.GetBoneGlobalRest(index)))return "The attachment's armature preview is out of date.";
            var pose=skeleton.GetBoneGlobalPose(index);var rigWorld=ModelDocumentOperations.WorldTransform(lookup,rig);
            var original=ModelDocumentOperations.WorldTransform(lookup,item);
            var displayed=rigWorld*pose*binding.attachment_offset;
            if(!RigBindingGeometry.ValidTransform(original)||!RigBindingGeometry.ValidTransform(rigWorld)||
               !RigBindingGeometry.ValidTransform(pose)||!RigBindingGeometry.ValidTransform(rest[index])||!displayed.IsFinite())
                return "The attachment or armature has an invalid transform.";
            pending.Add((item,new Godot.Collections.Dictionary { ["original"]=original,["displayed"]=displayed,
                ["pose"]=pose,["rest"]=rest[index],["rig"]=rigId,["bone"]=binding.rigid_bone_id,
                ["binding_signature"]=binding.signature(),["bones_signature"]=GD.Hash(bones) }));
        }
        foreach(var entry in pending){entry.Item.SetMeta(StateKey,entry.State);entry.Item.SetMeta("rigid_object_transform_preview",true);}
        return "";
    }

    internal static string Commit(Control canvas,Dictionary<string,Resource> lookup)
    {
        var pending=new Dictionary<string,(string Rig,Transform3D BoneRest,Transform3D Pose,Transform3D Displayed)>(StringComparer.Ordinal);
        if(!lookup.Values.Any(item=>item.HasMeta(StateKey)))return "";
        if(canvas.Get("rig_tool").As<KiwiRigViewport>() is not { } tool)return "The attachment's armature preview is unavailable.";
        foreach(var item in lookup.Values)
        {
            if(!item.HasMeta(StateKey))continue;
            var state=item.GetMeta(StateKey).AsGodotDictionary();string rigId=state["rig"].AsString();
            if(item.Get("binding").As<KiwiRigBinding>() is not { } binding||binding.signature()!=state["binding_signature"].AsInt64()||
               binding.rigid_bone_id!=state["bone"].AsString()||item.Get("skeleton_id").AsString()!=rigId||
               !lookup.TryGetValue(rigId,out var rig)||GD.Hash(rig.Get("bones"))!=state["bones_signature"].AsInt64()||
               !tool.nodes.TryGetValue(rigId,out var raw)||raw.AsGodotObject() is not Skeleton3D skeleton||!GodotObject.IsInstanceValid(skeleton)||!skeleton.IsInsideTree())
                return "The attachment or its armature changed during the transform.";
            var bones=rig.Get("bones").AsGodotArray();int bone=-1;
            for(int i=0;i<bones.Count;i++)if(bones[i].AsGodotDictionary().GetValueOrDefault("id","").AsString()==binding.rigid_bone_id){bone=i;break;}
            if(bone<0||bone>=skeleton.GetBoneCount()||!skeleton.GetBoneGlobalPose(bone).IsEqualApprox(state["pose"].AsTransform3D()))
                return "The attachment's bone pose changed during the transform.";
            var current=ModelDocumentOperations.WorldTransform(lookup,item);var original=state["original"].AsTransform3D();
            if(current.Equals(original))continue;
            if(!Preview(original,current,state["displayed"].AsTransform3D(),out var displayed))
                return "The attachment transform is invalid.";
            pending[item.Get("id").AsString()]=(rigId,state["rest"].AsTransform3D(),state["pose"].AsTransform3D(),displayed);
        }
        // Resolve the final armature and parent worlds together. An armature
        // can itself be under another staged attachment, so using its current
        // world transform would leave later attachments in the wrong frame.
        var resolved=new Dictionary<string,Transform3D>(StringComparer.Ordinal);
        bool ResolveWorld(string id,out Transform3D world)
        {
            world=Transform3D.Identity;
            if(id.Length==0||!lookup.TryGetValue(id,out var item))return true;
            if(resolved.TryGetValue(id,out world))return true;
            // Every node depends on at most one parent or armature. Walk this
            // chain explicitly so a deeply nested model cannot exhaust the
            // managed call stack during a drag commit.
            var chain=new List<string>();var visiting=new HashSet<string>(StringComparer.Ordinal);
            string cursor=id;
            while(cursor.Length>0&&lookup.TryGetValue(cursor,out var node)&&!resolved.ContainsKey(cursor))
            {
                if(!visiting.Add(cursor))return false;
                chain.Add(cursor);
                cursor=pending.TryGetValue(cursor,out var attachment)?attachment.Rig:node.Get("parent_id").AsString();
            }
            var parentWorld=cursor.Length>0&&resolved.TryGetValue(cursor,out var known)?known:Transform3D.Identity;
            for(int index=chain.Count-1;index>=0;index--)
            {
                string current=chain[index];
                if(pending.TryGetValue(current,out var attachment))
                {
                    if(!RestWorld(parentWorld,attachment.BoneRest,attachment.Pose,attachment.Displayed,out world))return false;
                }
                else
                {
                    world=parentWorld*lookup[current].Get("transform").AsTransform3D();
                    if(!world.IsFinite())return false;
                }
                resolved[current]=world;parentWorld=world;
            }
            return resolved.TryGetValue(id,out world);
        }
        var staged=new List<(Resource Item,Transform3D Local)>();
        foreach(var pair in pending)
        {
            var item=lookup[pair.Key];string parentId=item.Get("parent_id").AsString();
            if(!ResolveWorld(pair.Key,out var desired)||!ResolveWorld(parentId,out var parent))
                return "The attachment and armature hierarchy contains a transform dependency cycle.";
            if(!RigBindingGeometry.ValidTransform(parent))return "The attachment's parent transform is invalid.";
            var local=parent.AffineInverse()*desired;if(!local.IsFinite())return "The attachment transform is invalid.";
            staged.Add((item,local));
        }
        foreach(var (item,local) in staged)item.Set("transform",local);
        return "";
    }

    internal static bool Preview(Transform3D originalWorld,Transform3D currentWorld,
        Transform3D originalDisplayed,out Transform3D displayed)
    {
        displayed=Transform3D.Identity;
        if(!RigBindingGeometry.ValidTransform(originalWorld)||!currentWorld.IsFinite()||!originalDisplayed.IsFinite())return false;
        displayed=currentWorld*originalWorld.AffineInverse()*originalDisplayed;
        return displayed.IsFinite();
    }

    internal static bool RestWorld(Transform3D rigWorld,Transform3D boneRest,Transform3D bonePose,
        Transform3D displayed,out Transform3D restWorld)
    {
        restWorld=Transform3D.Identity;
        if(!RigBindingGeometry.ValidTransform(rigWorld)||!RigBindingGeometry.ValidTransform(bonePose)||
           !RigBindingGeometry.ValidTransform(boneRest)||!displayed.IsFinite())return false;
        restWorld=rigWorld*boneRest*bonePose.AffineInverse()*rigWorld.AffineInverse()*displayed;
        return restWorld.IsFinite();
    }
}
