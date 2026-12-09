using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class ActorSkeletonPoseOperations:RefCounted
{
    private readonly ActorDataOperations _data=new();private readonly ActorAnimationOperations _animation=new();
    private readonly ActorAnimationTrackOperations _tracks=new();private readonly ActorRuntimeOperations _runtime=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    // Keep the numeric overload for old serialized tracks and callers. New tracks
    // use the imported bone ID so reordering a skeleton does not redirect animation.
    public string[] path(int bone,string channel)=>new[]{"bone_poses",bone.ToString(System.Globalization.CultureInfo.InvariantCulture),channel};
    public string[] path(Resource actor,int bone,string channel)=>ActorRigBoneAddress.Path(Bones(actor),bone,channel);
    private static Godot.Collections.Array Bones(Resource actor)=>Get(actor.Get("values").AsGodotDictionary(),"rig_bones",new Godot.Collections.Array()).AsGodotArray();
    private static string[] ReadPath(Resource actor,int bone,string channel)=>ActorRigBoneAddress.ReadPath(actor,Bones(actor),bone,channel);
    private static Vector3 PoseChannel(Godot.Collections.Array bones,Settings pose,int bone,string channel)
    {
        if(pose.TryGetValue(channel,out var value)&&value.VariantType==Variant.Type.Vector3&&value.AsVector3().IsFinite())return value.AsVector3();
        if((uint)bone<(uint)bones.Count)
        {
            var definition=bones[bone].AsGodotDictionary();
            if(definition.TryGetValue(channel,out value)&&value.VariantType==Variant.Type.Vector3&&value.AsVector3().IsFinite())return value.AsVector3();
        }
        return channel=="scale"?Vector3.One:Vector3.Zero;
    }
    private static void MigrateLegacyTracks(Godot.Collections.Array tracks,Godot.Collections.Array bones)
    {
        var groups=new Dictionary<string,List<Resource>>(StringComparer.Ordinal);
        var stableIds=new HashSet<string>(StringComparer.Ordinal);
        for(int index=0;index<bones.Count;index++)stableIds.Add(ActorRigBoneAddress.Key(bones,index));
        foreach(var raw in tracks)
        {
            var track=raw.As<Resource>();var path=track.Get("path").AsStringArray();
            if(path.Length!=3||path[0]!="bone_poses")continue;
            string key=string.Join("\u001f",path);
            if(!groups.TryGetValue(key,out var group))groups[key]=group=new List<Resource>();
            group.Add(track);
        }
        foreach(var pair in groups)
        {
            var path=pair.Value[0].Get("path").AsStringArray();
            if(!int.TryParse(path[1],out int index)||(uint)index>=(uint)bones.Count)continue;
            var stable=ActorRigBoneAddress.Path(bones,index,path[2]);string stablePath=string.Join("\u001f",stable);
            if(stablePath==pair.Key)continue;
            // A numeric stable ID belonging to another bone is not safely
            // distinguishable from a legacy index. Leave it untouched.
            if(stableIds.Contains(path[1]))continue;
            if(groups.TryGetValue(stablePath,out var existing))
            {
                bool stableHasKeys=existing.Exists(track=>track.Get("keys").AsGodotArray().Count>0);
                bool legacyHasKeys=pair.Value.Exists(track=>track.Get("keys").AsGodotArray().Count>0);
                if(stableHasKeys||!legacyHasKeys)continue;
                // Empty stable tracks have no animation to lose. Replace
                // them with the populated legacy tracks before adding keys.
                foreach(var empty in existing)tracks.Remove(Variant.From(empty));
            }
            foreach(var track in pair.Value)track.Set("path",stable);
        }
    }
    private static Vector3 Authored(Resource actor,int bone,string channel){var bones=Bones(actor);var pose=ActorRigBoneAddress.Pose(bones,Get(actor.Get("values").AsGodotDictionary(),"bone_poses",new Settings()).AsGodotDictionary(),bone);return PoseChannel(bones,pose,bone,channel);}
    private Vector3 ValueAt(Resource actor,int bone,string channel,double time)
    {
        var address=ReadPath(actor,bone,channel);var fallback=Authored(actor,bone,channel);
        var previews=actor.Get("animation_previews").AsGodotDictionary();
        bool preview=previews.TryGetValue(string.Join(" / ",address),out var value)&&
            value.VariantType==Variant.Type.Dictionary&&value.AsGodotDictionary().Count>0;
        bool keyed=false;
        foreach(var raw in actor.Get("animation_tracks").AsGodotArray())
        {
            var track=raw.As<Resource>();var candidate=track.Get("path").AsStringArray();
            if(candidate.Length!=address.Length||track.Get("keys").AsGodotArray().Count==0)continue;
            bool same=true;for(int index=0;index<address.Length;index++)if(candidate[index]!=address[index]){same=false;break;}
            if(same){keyed=true;break;}
        }
        return preview||keyed?_animation.sampled_value(actor,address,double.IsFinite(time)?time:0,fallback).AsVector3():fallback;
    }
    public Vector3 value(Resource actor,int bone,string channel)=>ValueAt(actor,bone,channel,actor.Get("animation_time").AsDouble());
    public Vector3 value_at_playhead(RefCounted model,Resource actor,int bone,string channel)
    {
        var clip=model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>();
        double time=clip!=null?_runtime.local_time(clip,model.Get("playhead_time").AsDouble()):actor.Get("animation_time").AsDouble();
        return ValueAt(actor,bone,channel,time);
    }
    public Settings capture(RefCounted model,Resource actor)=>new Settings{["actor"]=actor,["poses"]=_data.copy_value(Get(actor.Get("values").AsGodotDictionary(),"bone_poses",new Settings())),["tracks"]=model.Call("animation_snapshot",actor)};
    private static void ClearBonePreviews(Resource actor)
    {
        var previews=actor.Get("animation_previews").AsGodotDictionary();
        foreach(var key in previews.Keys)
            if(key.AsString().StartsWith("bone_poses / ",StringComparison.Ordinal))previews.Remove(key);
    }
    public void restore(RefCounted model,Settings state)=>restore_scoped(model,state,null);
    internal void restore_scoped(RefCounted model,Settings state,string[]? previewPaths)
    {
        var actor=state["actor"].As<Resource>();actor.Get("values").AsGodotDictionary()[new StringName("bone_poses")]=_data.copy_value(state["poses"]);
        if(previewPaths==null)ClearBonePreviews(actor);
        else {var previews=actor.Get("animation_previews").AsGodotDictionary();foreach(string path in previewPaths)previews.Remove(path);}
        model.Call("restore_animation",actor,state["tracks"]);
    }
    public void preview(RefCounted model,Resource actor,int bone,string channel,Vector3 next)
    {
        if((uint)bone>=(uint)Bones(actor).Count||channel is not ("position" or "rotation" or "scale")||!next.IsFinite())return;
        model.Call("preview_animation_value",actor,ReadPath(actor,bone,channel),next);
    }
    public void commit(RefCounted model,Settings before,int bone,Settings changes,bool keyAll)
    {
        var actor=before["actor"].As<Resource>();var bones=Bones(actor);
        if((uint)bone>=(uint)bones.Count){restore(model,before);return;}
        foreach(var entry in changes)
        {
            if(entry.Key.VariantType is not (Variant.Type.String or Variant.Type.StringName)||entry.Key.AsString() is not ("position" or "rotation" or "scale")||
               entry.Value.VariantType!=Variant.Type.Vector3||!entry.Value.AsVector3().IsFinite())
            {restore(model,before);return;}
        }
        var previews=actor.Get("animation_previews").AsGodotDictionary();
        var previewPaths=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in changes)
        {
            string channel=entry.Key.AsString();
            previewPaths.Add(string.Join(" / ",ReadPath(actor,bone,channel)));
            previewPaths.Add(string.Join(" / ",path(actor,bone,channel)));
            previewPaths.Add(string.Join(" / ",path(bone,channel)));
        }
        foreach(string previewPath in previewPaths)previews.Remove(previewPath);
        var clip=model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>();
        double sampleTime=clip!=null?_runtime.local_time(clip,model.Get("playhead_time").AsDouble()):actor.Get("animation_time").AsDouble();
        if(!double.IsFinite(sampleTime)){actor.EmitChanged();model.EmitSignal("changed");return;}
        bool modified=keyAll;foreach(var entry in changes){var address=ReadPath(actor,bone,entry.Key.AsString());var original=_animation.sampled_value(actor,address,sampleTime,Authored(actor,bone,entry.Key.AsString())).AsVector3();if(!original.IsEqualApprox(entry.Value.AsVector3()))modified=true;}if(!modified){actor.EmitChanged();model.EmitSignal("changed");return;}bool previous=model.Get("property_batch_active").AsBool();model.Set("property_batch_active",true);try
        {
            // Migrate legacy index paths and authored pose entries in the same
            // undoable edit before writing the stable-addressed value.
            var migrated=model.Call("animation_snapshot",actor).AsGodotArray();
            MigrateLegacyTracks(migrated,bones);
            model.Call("restore_animation",actor,migrated);
            var values=actor.Get("values").AsGodotDictionary();var poses=ActorRigBoneAddress.NormalizePoses(bones,Get(values,"bone_poses",new Settings()).AsGodotDictionary());values[new StringName("bone_poses")]=poses;
            foreach(var entry in changes){string channel=entry.Key.AsString();var address=path(actor,bone,channel);if(keyAll||_data.animation_track(actor,address)!=null){string name=(uint)bone<(uint)bones.Count?bones[bone].AsGodotDictionary().GetValueOrDefault("name","Bone").AsString():"Bone";model.Call("add_keyframe",actor,address,"Bones / "+name+" / "+channel.Capitalize(),entry.Value);}else{string key=ActorRigBoneAddress.Key(bones,bone);if(!poses.ContainsKey(key))poses[key]=new Settings();poses[key].AsGodotDictionary()[channel]=entry.Value;}}
        }
        finally{model.Set("property_batch_active",previous);}var after=capture(model,actor);var history=model.Get("history").As<UndoRedo>();var action=new ActorSkeletonPoseHistoryAction(model,before,after,System.Linq.Enumerable.ToArray(previewPaths));history.CreateAction(keyAll?"Key Bone Pose":"Transform Bone");history.AddDoMethod(new Callable(action,nameof(ActorSkeletonPoseHistoryAction.restore_after)));history.AddUndoMethod(new Callable(action,nameof(ActorSkeletonPoseHistoryAction.restore_before)));history.AddDoReference(action);history.CommitAction();
    }
    public void key_pose(RefCounted model,Resource actor,int bone)
    {
        if((uint)bone>=(uint)Bones(actor).Count)return;
        var clip=model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>();if(clip==null)return;
        double time=_runtime.local_time(clip,model.Get("playhead_time").AsDouble());
        var changes=new Settings();foreach(string channel in new[]{"position","rotation","scale"})changes[channel]=ValueAt(actor,bone,channel,time);
        commit(model,capture(model,actor),bone,changes,true);
    }
    public void reset_pose(RefCounted model,Resource actor,int bone)
    {
        var bones=Bones(actor);if((uint)bone>=(uint)bones.Count)return;
        var rest=bones[bone].AsGodotDictionary().GetValueOrDefault("rest",Transform3D.Identity).AsTransform3D();
        if(!rest.IsFinite()||Math.Abs(rest.Basis.Determinant())<1e-10)return;
        var changes=new Settings { ["position"]=rest.Origin,
            ["rotation"]=rest.Basis.GetRotationQuaternion().GetEuler()*(180f/Mathf.Pi), ["scale"]=rest.Basis.Scale };
        commit(model,capture(model,actor),bone,changes,false);
    }
    private Vector3[,] SampleAll(Resource actor,Godot.Collections.Array bones,string[] channels,double time)
    {
        var groups=new System.Collections.Generic.Dictionary<string,System.Collections.Generic.List<Resource>>(StringComparer.Ordinal);
        foreach(var raw in actor.Get("animation_tracks").AsGodotArray())
        {
            var track=raw.As<Resource>();var path=track.Get("path").AsStringArray();
            if(path.Length!=3||path[0]!="bone_poses")continue;
            string key=string.Join("\u001f",path);
            if(!groups.TryGetValue(key,out var group))groups[key]=group=new();
            group.Add(track);
        }
        var poses=Get(actor.Get("values").AsGodotDictionary(),"bone_poses",new Settings()).AsGodotDictionary();
        var previews=actor.Get("animation_previews").AsGodotDictionary();
        if(!double.IsFinite(time))time=0;
        var samples=new Vector3[bones.Count,channels.Length];
        for(int bone=0;bone<bones.Count;bone++)
        {
            var pose=ActorRigBoneAddress.Pose(bones,poses,bone);
            for(int channel=0;channel<channels.Length;channel++)
            {
                string name=channels[channel];
                var stable=ActorRigBoneAddress.Path(bones,bone,name);
                var legacy=new[]{"bone_poses",bone.ToString(System.Globalization.CultureInfo.InvariantCulture),name};
                string stableKey=string.Join("\u001f",stable),legacyKey=string.Join("\u001f",legacy);
                bool HasKeys(string key)=>groups.TryGetValue(key,out var candidates)&&
                    candidates.Exists(track=>track.Get("keys").AsGodotArray().Count>0);
                var address=HasKeys(stableKey)?stable:HasKeys(legacyKey)?legacy:
                    groups.ContainsKey(stableKey)||!groups.ContainsKey(legacyKey)?stable:legacy;
                string lookup=string.Join("\u001f",address);
                Variant sampled=Variant.From(PoseChannel(bones,pose,bone,name));
                if(previews.TryGetValue(string.Join(" / ",address),out var previewValue)&&
                    previewValue.VariantType==Variant.Type.Dictionary&&previewValue.AsGodotDictionary().Count>0)
                    sampled=previewValue.AsGodotDictionary()["value"];
                else if(groups.TryGetValue(lookup,out var tracks)&&tracks.Exists(track=>track.Get("keys").AsGodotArray().Count>0))
                {
                    var first=tracks.Find(track=>track.Get("keys").AsGodotArray().Count>0)!;
                    if(first.Get("component").AsInt32()>=0)
                    {
                        sampled=_data.copy_value(first.Get("component_base"));
                        foreach(var track in tracks)
                        {
                            int component=track.Get("component").AsInt32();
                            if((uint)component>=3)continue;
                            sampled=ActorAnimationOperations.WithComponent(sampled,component,
                                _tracks.sample(track,time,ActorAnimationOperations.Component(sampled,component)));
                        }
                    }
                    else sampled=_tracks.sample(first,time,sampled);
                }
                samples[bone,channel]=sampled.AsVector3();
            }
        }
        return samples;
    }
    public void key_all_poses(RefCounted model,Resource actor)
    {
        var bones=Bones(actor);if(bones.Count==0)return;
        var clip=model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>();if(clip==null)return;
        double time=_runtime.local_time(clip,model.Get("playhead_time").AsDouble());
        if(!double.IsFinite(time))return;
        string[] channels={"position","rotation","scale"};
        var samples=SampleAll(actor,bones,channels,time);
        // Do not create a partially valid set of tracks if an imported pose or
        // existing animation contains a non-finite channel.
        for(int bone=0;bone<bones.Count;bone++)
            for(int channel=0;channel<channels.Length;channel++)
                if(!samples[bone,channel].IsFinite())return;
        var before=capture(model,actor);
        bool previous=model.Get("property_batch_active").AsBool();model.Set("property_batch_active",true);
        try
        {
            ClearBonePreviews(actor);
            var tracks=model.Call("animation_snapshot",actor).AsGodotArray();
            var byPath=new System.Collections.Generic.Dictionary<string,System.Collections.Generic.List<Resource>>(StringComparer.Ordinal);
            MigrateLegacyTracks(tracks,bones);
            foreach(var item in tracks)
            {
                var track=item.As<Resource>();var trackPath=track.Get("path").AsStringArray();
                if(trackPath.Length!=3||trackPath[0]!="bone_poses")continue;
                string trackKey=string.Join("\u001f",trackPath);
                if(!byPath.TryGetValue(trackKey,out var group))byPath[trackKey]=group=new();
                group.Add(track);
            }
            var values=actor.Get("values").AsGodotDictionary();
            values[new StringName("bone_poses")]=ActorRigBoneAddress.NormalizePoses(bones,Get(values,"bone_poses",new Settings()).AsGodotDictionary());
            for(int bone=0;bone<bones.Count;bone++)
            {
                string name=bones[bone].AsGodotDictionary().GetValueOrDefault("name","Bone").AsString();
                for(int channel=0;channel<channels.Length;channel++)
                {
                    var address=path(actor,bone,channels[channel]);string trackKey=string.Join("\u001f",address);
                    if(!byPath.TryGetValue(trackKey,out var group))
                    {
                        var created=new ActorAnimationTrack { path=address,label="Bones / "+name+" / "+channels[channel].Capitalize() };
                        tracks.Add(created);byPath[trackKey]=group=new(){created};
                    }
                    bool separated=group[0].Get("component").AsInt32()>=0;
                    if(separated)
                    {
                        // A user may have removed an individual component
                        // track. Key All must still key the complete pose.
                        for(int axis=0;axis<3;axis++)
                        {
                            if(group.Exists(track=>track.Get("component").AsInt32()==axis))continue;
                            var created=new ActorAnimationTrack
                            {
                                path=address,component=axis,component_base=Variant.From(samples[bone,channel]),
                                label="Bones / "+name+" / "+channels[channel].Capitalize()+" / "+new[]{"X","Y","Z"}[axis]
                            };
                            tracks.Add(created);group.Add(created);
                        }
                    }
                    foreach(var track in group)
                    {
                        int component=track.Get("component").AsInt32();
                        if(separated && (uint)component>=3)continue;
                        if(!separated && track!=group[0])continue;
                        var frame=_tracks.key_at(track,time);
                        if(frame==null)
                        {
                            frame=new ActorKeyframe { id=_data.new_id(),time=time };
                            track.Get("keys").AsGodotArray().Add(frame);
                        }
                        frame.Set("value",separated?Variant.From(samples[bone,channel][component]):Variant.From(samples[bone,channel]));
                        _tracks.sort_keys(track);
                    }
                }
            }
            var sorted=new System.Collections.Generic.List<Resource>();
            foreach(var item in tracks)sorted.Add(item.As<Resource>());
            using var compare=new Expression();compare.Parse("a.naturalnocasecmp_to(b)",new[]{"a","b"});
            sorted.Sort((a,b)=>
            {
                var aPath=a.Get("path").AsStringArray();var bPath=b.Get("path").AsStringArray();
                if(System.Linq.Enumerable.SequenceEqual(aPath,bPath))return a.Get("component").AsInt32().CompareTo(b.Get("component").AsInt32());
                using var args=new Godot.Collections.Array { a.Get("label"),b.Get("label") };
                return compare.Execute(args).AsInt32();
            });
            tracks.Clear();foreach(var track in sorted)tracks.Add(track);
            model.Call("restore_animation",actor,tracks);
        }
        finally{model.Set("property_batch_active",previous);}
        var after=capture(model,actor);var history=model.Get("history").As<UndoRedo>();
        var action=new ActorSkeletonPoseHistoryAction(model,before,after);
        history.CreateAction("Key All Bone Poses");
        history.AddDoMethod(new Callable(action,nameof(ActorSkeletonPoseHistoryAction.restore_after)));
        history.AddUndoMethod(new Callable(action,nameof(ActorSkeletonPoseHistoryAction.restore_before)));
        history.AddDoReference(action);history.CommitAction();
    }
}
