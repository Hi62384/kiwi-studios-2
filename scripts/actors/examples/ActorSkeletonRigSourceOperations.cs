using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

/// <summary>Refreshes scene skeleton actors from their saved modeling asset without losing keyed poses.</summary>
public partial class ActorSkeletonRigSourceOperations : RefCounted
{
    private static Settings Values(Resource actor)=>actor.Get("values").AsGodotDictionary();
    private static string Text(Settings values,string key)=>values.GetValueOrDefault(new StringName(key),"").AsString();
    private static string BoneLabel(GArray bones,string id)
    {
        int index=ActorRigBoneAddress.Index(bones,id);if(index<0)return id;
        string name=bones[index].AsGodotDictionary().GetValueOrDefault("name","").AsString();
        return name.Length>0?name+" ["+id+"]":id;
    }
    internal static Dictionary<int,int> BoneMap(GArray oldBones,GArray newBones)
    {
        var map=new Dictionary<int,int>();var usedNew=new HashSet<int>();
        var oldIds=Enumerable.Range(0,oldBones.Count).GroupBy(index=>ActorRigBoneAddress.Key(oldBones,index),StringComparer.Ordinal)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single(),StringComparer.Ordinal);
        var newIds=Enumerable.Range(0,newBones.Count).GroupBy(index=>ActorRigBoneAddress.Key(newBones,index),StringComparer.Ordinal)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single(),StringComparer.Ordinal);
        foreach(var pair in oldIds)if(newIds.TryGetValue(pair.Key,out int target)){map[pair.Value]=target;usedNew.Add(target);}

        // A reimport or hierarchy edit can replace generated IDs. Unique
        // normalized names survive namespace/prefix changes without guessing
        // between duplicate or mirrored bones.
        var oldNames=Enumerable.Range(0,oldBones.Count).Where(index=>!map.ContainsKey(index))
            .Select(index=>(Index:index,Name:RigBoneNames.Normalized(oldBones[index].AsGodotDictionary().GetValueOrDefault("name","").AsString())))
            .Where(item=>item.Name.Length>0).GroupBy(item=>item.Name,StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single().Index,StringComparer.OrdinalIgnoreCase);
        var newNames=Enumerable.Range(0,newBones.Count).Where(index=>!usedNew.Contains(index))
            .Select(index=>(Index:index,Name:RigBoneNames.Normalized(newBones[index].AsGodotDictionary().GetValueOrDefault("name","").AsString())))
            .Where(item=>item.Name.Length>0).GroupBy(item=>item.Name,StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single().Index,StringComparer.OrdinalIgnoreCase);
        var availableOldRoles=Enumerable.Range(0,oldBones.Count).Where(index=>!map.ContainsKey(index))
            .Select(index=>(Index:index,Role:oldBones[index].AsGodotDictionary().GetValueOrDefault("semantic_role","").AsString().Trim()))
            .Where(item=>item.Role.Length>0).GroupBy(item=>item.Role,StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single().Index,StringComparer.OrdinalIgnoreCase);
        var availableNewRoles=Enumerable.Range(0,newBones.Count).Where(index=>!usedNew.Contains(index))
            .Select(index=>(Index:index,Role:newBones[index].AsGodotDictionary().GetValueOrDefault("semantic_role","").AsString().Trim()))
            .Where(item=>item.Role.Length>0).GroupBy(item=>item.Role,StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single().Index,StringComparer.OrdinalIgnoreCase);
        foreach(var pair in oldNames)
        {
            if(!newNames.TryGetValue(pair.Key,out int target))continue;
            string oldRole=oldBones[pair.Value].AsGodotDictionary().GetValueOrDefault("semantic_role","").AsString().Trim();
            string newRole=newBones[target].AsGodotDictionary().GetValueOrDefault("semantic_role","").AsString().Trim();
            // A reused name is weaker evidence than two explicit, conflicting
            // semantic roles. Leave this pair for the role matching pass.
            if(oldRole.Length>0&&newRole.Length>0&&!string.Equals(oldRole,newRole,StringComparison.OrdinalIgnoreCase))continue;
            if(oldRole.Length>0&&availableNewRoles.TryGetValue(oldRole,out int roleTarget)&&roleTarget!=target)continue;
            if(newRole.Length>0&&availableOldRoles.TryGetValue(newRole,out int roleSource)&&roleSource!=pair.Value)continue;
            map[pair.Value]=target;usedNew.Add(target);
        }

        // Hand-authored semantic roles remain stable when a model reimport
        // replaces generated bone IDs and renames the source labels.
        var oldRoles = Enumerable.Range(0, oldBones.Count).Where(index => !map.ContainsKey(index))
            .Select(index => (Index: index, Role: oldBones[index].AsGodotDictionary().GetValueOrDefault("semantic_role", "").AsString().Trim()))
            .Where(item => item.Role.Length > 0).GroupBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.OrdinalIgnoreCase);
        var newRoles = Enumerable.Range(0, newBones.Count).Where(index => !usedNew.Contains(index))
            .Select(index => (Index: index, Role: newBones[index].AsGodotDictionary().GetValueOrDefault("semantic_role", "").AsString().Trim()))
            .Where(item => item.Role.Length > 0).GroupBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in oldRoles)
            if (newRoles.TryGetValue(pair.Key, out int target)) { map[pair.Value] = target; usedNew.Add(target); }

        Transform3D[] Globals(GArray bones)
        {
            var result=new Transform3D[bones.Count];var state=new byte[bones.Count];var chain=new List<int>();
            for(int start=0;start<bones.Count;start++)
            {
                if(state[start]==2)continue;
                chain.Clear();int current=start;
                while(current>=0&&current<bones.Count&&state[current]==0)
                {
                    state[current]=1;chain.Add(current);
                    current=bones[current].AsGodotDictionary().GetValueOrDefault("parent",-1).AsInt32();
                }
                for(int i=chain.Count-1;i>=0;i--)
                {
                    int index=chain[i];var bone=bones[index].AsGodotDictionary();
                    var local=bone.GetValueOrDefault("rest",Transform3D.Identity).AsTransform3D();
                    int parent=bone.GetValueOrDefault("parent",-1).AsInt32();
                    result[index]=parent>=0&&parent<bones.Count&&state[parent]==2?result[parent]*local:local;
                    state[index]=2;
                }
            }
            return result;
        }
        var oldGlobals=Globals(oldBones);var newGlobals=Globals(newBones);
        double Scale(GArray bones)
        {
            var lengths=Enumerable.Range(0,bones.Count).Select(index=>bones[index].AsGodotDictionary().GetValueOrDefault("length",.25).AsDouble())
                .Where(value=>double.IsFinite(value)&&value>0).OrderBy(value=>value).ToArray();
            return lengths.Length>0?Math.Max((double)float.Epsilon,lengths[lengths.Length/2]):1;
        }
        double oldScale=Scale(oldBones),newScale=Scale(newBones);
        (bool Valid,string Role,Vector3 Position,double Length,Vector3 Direction,bool Root) Describe(GArray bones,Transform3D[] globals,int index,double scale)
        {
            var bone=bones[index].AsGodotDictionary();var frame=globals[index];
            string role=bone.GetValueOrDefault("semantic_role","").AsString().Trim();
            double length=bone.GetValueOrDefault("length",.25).AsDouble()/scale;
            if(!RigBindingGeometry.ValidTransform(frame)||!double.IsFinite(length)||length<=0)
                return (false,role,Vector3.Zero,0,Vector3.Zero,false);
            Vector3 position=frame.Origin/(float)scale;
            Vector3 direction=(frame.Basis.Orthonormalized()*Vector3.Up).Normalized();
            return (position.IsFinite()&&direction.IsFinite(),role,position,length,direction,bone.GetValueOrDefault("parent",-1).AsInt32()<0);
        }
        var oldData=Enumerable.Range(0,oldBones.Count).Select(index=>Describe(oldBones,oldGlobals,index,oldScale)).ToArray();
        var newData=Enumerable.Range(0,newBones.Count).Select(index=>Describe(newBones,newGlobals,index,newScale)).ToArray();
        double Cost(int oldIndex,int newIndex)
        {
            var a=oldData[oldIndex];var b=newData[newIndex];
            if(!a.Valid||!b.Valid||a.Role.Length>0&&b.Role.Length>0&&!string.Equals(a.Role,b.Role,StringComparison.OrdinalIgnoreCase))return double.PositiveInfinity;
            double position=a.Position.DistanceTo(b.Position);
            if(!double.IsFinite(position))return double.PositiveInfinity;
            double length=Math.Abs(Math.Log(Math.Max(.001,a.Length)/Math.Max(.001,b.Length)));
            double direction=1-Math.Clamp(a.Direction.Dot(b.Direction),-1,1);
            double rootPenalty=a.Root==b.Root?0:.08;
            return Math.Min(2,position)*.5+Math.Min(1.5,length)*.25+Math.Min(2,direction)*.17+rootPenalty;
        }
        var remainingOld=Enumerable.Range(0,oldBones.Count).Where(index=>!map.ContainsKey(index)).ToArray();
        var remainingNew=Enumerable.Range(0,newBones.Count).Where(index=>!usedNew.Contains(index)).ToArray();
        if(remainingOld.Length>0&&remainingNew.Length>0&&remainingOld.Length<=512&&remainingNew.Length<=512)
        {
            // Evaluate each candidate pair once. Re-sorting every target's
            // reverse candidates for every old bone made a refresh cubic in
            // the number of unmatched bones and caused long editor stalls.
            var bestNew=new int[remainingOld.Length];var bestOld=new int[remainingNew.Length];
            var oldBest=new double[remainingOld.Length];var oldSecond=new double[remainingOld.Length];
            var newBest=new double[remainingNew.Length];var newSecond=new double[remainingNew.Length];
            Array.Fill(bestNew,-1);Array.Fill(bestOld,-1);
            Array.Fill(oldBest,double.PositiveInfinity);Array.Fill(oldSecond,double.PositiveInfinity);
            Array.Fill(newBest,double.PositiveInfinity);Array.Fill(newSecond,double.PositiveInfinity);
            for(int i=0;i<remainingOld.Length;i++)for(int j=0;j<remainingNew.Length;j++)
            {
                double cost=Cost(remainingOld[i],remainingNew[j]);
                if(cost<oldBest[i]){oldSecond[i]=oldBest[i];oldBest[i]=cost;bestNew[i]=j;}
                else if(cost<oldSecond[i])oldSecond[i]=cost;
                if(cost<newBest[j]){newSecond[j]=newBest[j];newBest[j]=cost;bestOld[j]=i;}
                else if(cost<newSecond[j])newSecond[j]=cost;
            }
            var proposals=new List<(int Old,int New,double Cost)>();
            for(int i=0;i<remainingOld.Length;i++)
            {
                int j=bestNew[i];
                if(j<0||bestOld[j]!=i||!double.IsFinite(oldBest[i])||oldBest[i]>.24||
                   oldSecond[i]-oldBest[i]<.09||newSecond[j]-newBest[j]<.09)continue;
                proposals.Add((remainingOld[i],remainingNew[j],oldBest[i]));
            }
            foreach(var proposal in proposals.OrderBy(item=>item.Cost))if(!map.ContainsKey(proposal.Old)&&usedNew.Add(proposal.New))map[proposal.Old]=proposal.New;
        }
        return map;
    }

    private static string[] RemapTracks(Resource actor,GArray oldBones,GArray newBones,Dictionary<int,int> map)
    {
        var unresolved=new SortedSet<string>(StringComparer.Ordinal);
        var newIds=new HashSet<string>(Enumerable.Range(0,newBones.Count).Select(index=>ActorRigBoneAddress.Key(newBones,index)),StringComparer.Ordinal);
        var occupied=new Dictionary<string,HashSet<int>>(StringComparer.Ordinal);
        foreach(var value in actor.Get("animation_tracks").AsGodotArray())
        {
            if(value.As<Resource>() is not { } existing)continue;
            var path=existing.Get("path").AsStringArray();
            if(path.Length!=3||path[0]!="bone_poses"||!newIds.Contains(path[1]))continue;
            string address=string.Join("\u001f",path);
            if(!occupied.TryGetValue(address,out var components))occupied[address]=components=new HashSet<int>();
            components.Add(existing.Get("component").AsInt32());
        }
        void PreserveUnresolvedAddress(Resource track,string[] path,int oldIndex)
        {
            if(oldIndex<0)return;
            string oldId=ActorRigBoneAddress.Key(oldBones,oldIndex);
            // A legacy numeric path could otherwise point at an unrelated
            // bone after reordering. Preserve it under the old stable ID
            // whenever that ID does not identify a bone in the new rig.
            if(oldId.Length>0&&oldId!=path[1]&&!newIds.Contains(oldId))
                track.Set("path",new[]{path[0],oldId,path[2]});
        }
        foreach(var value in actor.Get("animation_tracks").AsGodotArray())
        {
            if(value.As<Resource>() is not { } track)continue;string[] path=track.Get("path").AsStringArray();
            if(path.Length!=3||path[0]!="bone_poses")continue;
            int targetIndex=-1;
            for(int index=0;index<newBones.Count;index++)
                if(newBones[index].AsGodotDictionary().GetValueOrDefault("id","").AsString()==path[1]&&path[1].Length>0){targetIndex=index;break;}
            if(targetIndex>=0){track.Set("path",ActorRigBoneAddress.Path(newBones,targetIndex,path[2]));continue;}
            int oldIndex=ActorRigBoneAddress.Index(oldBones,path[1]);
            if(oldIndex>=0&&map.TryGetValue(oldIndex,out targetIndex))
            {
                var destination=ActorRigBoneAddress.Path(newBones,targetIndex,path[2]);
                string address=string.Join("\u001f",destination);int component=track.Get("component").AsInt32();
                if(!occupied.TryGetValue(address,out var components))occupied[address]=components=new HashSet<int>();
                // A whole-vector track conflicts with any component track;
                // separated tracks may coexist only for different components.
                if(components.Contains(component)||components.Contains(-1)||(component<0&&components.Count>0))
                {PreserveUnresolvedAddress(track,path,oldIndex);unresolved.Add(BoneLabel(oldBones,path[1])+" / "+path[2]+" (track conflict)");continue;}
                components.Add(component);track.Set("path",destination);
            }
            else {PreserveUnresolvedAddress(track,path,oldIndex);unresolved.Add(BoneLabel(oldBones,path[1])+" / "+path[2]);}
        }
        return unresolved.ToArray();
    }

    private static string[] RemapPoses(Settings values,GArray oldBones,GArray newBones,Dictionary<int,int> map)
    {
        var newIds=new HashSet<string>(Enumerable.Range(0,newBones.Count).Select(index=>ActorRigBoneAddress.Key(newBones,index)),StringComparer.Ordinal);
        var poses=ActorRigBoneAddress.NormalizePoses(oldBones,values.GetValueOrDefault(new StringName("bone_poses"),new Settings()).AsGodotDictionary());
        var updated=new Settings();var orphaned=values.GetValueOrDefault(new StringName("orphaned_bone_poses"),new Settings()).AsGodotDictionary().Duplicate(true);
        var unresolved=new SortedSet<string>(StringComparer.Ordinal);
        foreach(Variant key in orphaned.Keys.ToArray())
            if(newIds.Contains(key.AsString())&&!updated.ContainsKey(key)&&!poses.ContainsKey(key))
            {updated[key]=orphaned[key];orphaned.Remove(key);}
        var pending=new Dictionary<string,Variant>(StringComparer.Ordinal);
        foreach(var pair in orphaned)
        {
            if(poses.ContainsKey(pair.Key))
            {unresolved.Add(BoneLabel(oldBones,pair.Key.AsString())+" / pose conflict");continue;}
            pending[pair.Key.AsString()]=pair.Value;
        }
        foreach(var pair in poses)pending[pair.Key.AsString()]=pair.Value;
        var occupied=new HashSet<string>(updated.Keys.Select(key=>key.AsString()),StringComparer.Ordinal);
        // Exact current IDs take precedence over tentative remaps, so a
        // recovered older pose cannot displace an already-authored new one.
        foreach(var pair in pending.OrderBy(pair=>newIds.Contains(pair.Key)?0:1))
        {
            string id=pair.Key;if(newIds.Contains(id))
            {
                if(occupied.Add(id))updated[id]=pair.Value;
                if(!poses.ContainsKey(id))orphaned.Remove(id);
                continue;
            }
            int oldIndex=ActorRigBoneAddress.Index(oldBones,id);
            if(oldIndex>=0&&map.TryGetValue(oldIndex,out int targetIndex))
            {
                string targetId=ActorRigBoneAddress.Key(newBones,targetIndex);
                if(occupied.Add(targetId)){updated[targetId]=pair.Value;if(!poses.ContainsKey(id))orphaned.Remove(id);continue;}
            }
            orphaned[id]=pair.Value;unresolved.Add(BoneLabel(oldBones,id)+" / pose");
        }
        values[new StringName("bone_poses")]=updated;
        if(orphaned.Count>0)values[new StringName("orphaned_bone_poses")]=orphaned;
        else values.Remove(new StringName("orphaned_bone_poses"));
        return unresolved.ToArray();
    }

    public bool refresh(Node3D owner,string path)
    {
        var actor=owner.Get("actor").As<Resource>();
        if(actor==null||actor.Get("type_id").AsString()!="skeleton_rig")return false;
        var values=Values(actor);string source=Text(values,"model_component_source"),componentId=Text(values,"model_component_id");
        if(source.Length==0||componentId.Length==0||KiwiModelSourceLink._path(source)!=KiwiModelSourceLink._path(path))return false;
        var document=KiwiModelSourceLink.resolved_resource(source);
        if(document==null||document.Call("component",componentId).As<Resource>() is not { } component||!component.Get("is_skeleton").AsBool())return false;
        var oldBones=values.GetValueOrDefault(new StringName("rig_bones"),new GArray()).AsGodotArray();
        var newBones=ActorRigBoneAddress.EnsureIds(component.Get("bones").AsGodotArray(),componentId);
        if(newBones.Count==0)return false;
        // The model save signal also fires for material, layout, and mesh-only
        // edits. Avoid rebuilding the live Skeleton3D unless its bone data
        // actually changed.
        if(oldBones.RecursiveEqual(newBones))return false;
        var mapping=BoneMap(oldBones,newBones);
        foreach (var pair in mapping)
        {
            var previous = oldBones[pair.Key].AsGodotDictionary();
            var current = newBones[pair.Value].AsGodotDictionary();
            string role = previous.GetValueOrDefault("semantic_role", "").AsString().Trim();
            if (role.Length > 0 && current.GetValueOrDefault("semantic_role", "").AsString().Trim().Length == 0)
                current["semantic_role"] = role;
        }
        var warnings=new SortedSet<string>(RemapTracks(actor,oldBones,newBones,mapping),StringComparer.Ordinal);
        warnings.UnionWith(RemapPoses(values,oldBones,newBones,mapping));
        values[new StringName("rig_bones")]=newBones;
        values[new StringName("model_rig_bind_signature")]=new RigMath().bind_signature(newBones);
        values[new StringName("model_component_bind_rig_bones")]=newBones.Duplicate(true);
        values[new StringName("model_rig_unresolved_animation")]=warnings.ToArray();
        string rigId=componentId,canonicalSource=KiwiModelSourceLink._path(source);
        foreach(Node runtime in owner.GetTree().GetNodesInGroup("actor_shader_runtimes"))
        {
            if(runtime.Get("actor").As<Resource>() is not { } linked||linked.Get("type_id").AsString()!="basic_mesh")continue;
            var linkedValues=Values(linked);
            if(Text(linkedValues,"model_skeleton_actor")!=rigId||KiwiModelSourceLink._path(Text(linkedValues,"model_component_source"))!=canonicalSource)continue;
            // The mesh source now contains the remapped binding. Mark it
            // compatible so its refresh chooses the live asset instead of
            // falling back to the stale pre-edit embedded mesh snapshot.
            linkedValues[new StringName("model_rig_bind_signature")]=values[new StringName("model_rig_bind_signature")];
        }
        if(warnings.Count>0)
            GD.PushWarning("Updated rig '"+actor.Get("display_name").AsString()+"' with unresolved animation channels: "+string.Join(", ",warnings));
        return true;
    }
}
