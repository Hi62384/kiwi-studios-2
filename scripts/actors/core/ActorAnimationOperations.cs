using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class ActorAnimationOperations:RefCounted
{
    private readonly ActorDataOperations _data=new();private readonly ActorAnimationTrackOperations _tracks=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(new StringName(key),out var value)||values.TryGetValue(key,out value)?value:fallback;
    private const int RetainedAssetLimit = 64;
    private static readonly object AssetGate = new();
    private static readonly Dictionary<string, Resource> RetainedAssets = new(StringComparer.OrdinalIgnoreCase);

    public Resource? resolve_reference(Resource reference)
    {
        var resource = reference.Get("embedded").As<Resource>();
        if (reference.Get("source").AsInt32() == 1)
        {
            string path = reference.Get("asset_id").AsString();
            if (path.Length == 0 || !ResourceLoader.Exists(path)) return null;
            resource = ResourceLoader.Load(path);
            if (!ActorDataOperations.ScriptIs(resource, "res://scripts/actors/core/actor_object_data.gd")) return null;

            // Scripted resources can remain in the engine cache after their managed
            // wrapper becomes collectible. Retain recent linked objects through
            // repeated inspector and timeline loads while preserving Godot's cache.
            lock (AssetGate)
            {
                RetainedAssets.Remove(path);
                RetainedAssets.Add(path, resource!);
                if (RetainedAssets.Count > RetainedAssetLimit)
                    RetainedAssets.Remove(RetainedAssets.Keys.First());
            }
        }
        return resource != null && resource.Get("type_id").AsString() == reference.Get("object_type").AsString()
            ? resource
            : null;
    }

    internal static void ClearRetainedAssets()
    {
        lock (AssetGate) RetainedAssets.Clear();
    }
    public Variant value_at_path(Resource actor,string[] path)
    {
        if(actor is ActorData linked && ParticleAppearanceLinks.TryValue(linked,path,out var effective))return effective;
        Variant value=actor.Get("values");foreach(string part in path){if(value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Resource resource){if(ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_reference.gd")){var resolved=resolve_reference(resource);value=resolved!=null?Variant.From(resolved):default;}if(value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Resource data&&ActorDataOperations.ScriptIs(data,"res://scripts/actors/core/actor_object_data.gd"))value=data.Get("values");}if(value.VariantType!=Variant.Type.Dictionary)return default;value=Get(value.AsGodotDictionary(),part);}return value;
    }
    internal static Variant Component(Variant value,int index)=>value.VariantType switch{Variant.Type.Vector2=>Variant.From(value.AsVector2()[index]),Variant.Type.Vector3=>Variant.From(value.AsVector3()[index]),Variant.Type.Vector4=>Variant.From(value.AsVector4()[index]),Variant.Type.Vector2I=>Variant.From(value.AsVector2I()[index]),Variant.Type.Vector3I=>Variant.From(value.AsVector3I()[index]),Variant.Type.Vector4I=>Variant.From(value.AsVector4I()[index]),Variant.Type.Color=>Variant.From(value.AsColor()[index]),_=>throw new ArgumentException("Separated track base must have numeric components.")};
    internal static Variant WithComponent(Variant value,int index,Variant next)
    {
        switch(value.VariantType){case Variant.Type.Vector2:var v2=value.AsVector2();v2[index]=next.AsSingle();return v2;case Variant.Type.Vector3:var v3=value.AsVector3();v3[index]=next.AsSingle();return v3;case Variant.Type.Vector4:var v4=value.AsVector4();v4[index]=next.AsSingle();return v4;case Variant.Type.Vector2I:var i2=value.AsVector2I();i2[index]=next.AsInt32();return i2;case Variant.Type.Vector3I:var i3=value.AsVector3I();i3[index]=next.AsInt32();return i3;case Variant.Type.Vector4I:var i4=value.AsVector4I();i4[index]=next.AsInt32();return i4;case Variant.Type.Color:var color=value.AsColor();color[index]=next.AsSingle();return color;default:throw new ArgumentException("Separated track base must have numeric components.");}
    }
    public Variant sampled_value(Resource actor,string[] path,double time,Variant fallback)
    {
        var previews=actor.Get("animation_previews").AsGodotDictionary();
        if(path.Length==3&&path[0]=="bone_poses")
        {
            var bones=Get(actor.Get("values").AsGodotDictionary(),"rig_bones",new Godot.Collections.Array()).AsGodotArray();
            int index=ActorRigBoneAddress.Index(bones,path[1]);
            if(index>=0)
            {
                string stable=ActorRigBoneAddress.Key(bones,index),legacy=index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Variant previewValue=default;bool hasPreview=false;
                foreach(var raw in previews.Values)
                {
                    if(raw.VariantType!=Variant.Type.Dictionary)continue;
                    var entry=raw.AsGodotDictionary();
                    if(!entry.TryGetValue("path",out var previewPath)||previewPath.VariantType!=Variant.Type.PackedStringArray||
                        !entry.TryGetValue("value",out var candidate))continue;
                    var address=previewPath.AsStringArray();
                    if(address.Length==3&&address[0]=="bone_poses"&&address[2]==path[2]&&
                        ActorRigBoneAddress.Index(bones,address[1])==index)
                    {previewValue=candidate;hasPreview=true;}
                }
                if(hasPreview)return previewValue;
                var group=new List<(Resource Track,bool Stable)>();
                foreach(var raw in actor.Get("animation_tracks").AsGodotArray())
                {
                    var part=raw.As<Resource>();var address=part.Get("path").AsStringArray();
                    if(address.Length!=3||address[0]!="bone_poses"||address[2]!=path[2]||
                        (address[1]!=stable&&address[1]!=legacy)||part.Get("keys").AsGodotArray().Count==0)continue;
                    group.Add((part,address[1]==stable));
                }
                if(MixedBoneGroup(group))return SampleMixedBoneGroup(group,time);
                // The inspector may still request an old numeric bone path
                // after tracks have been migrated to stable IDs (or vice
                // versa). Resolve that alias just as playback does, including
                // the stable-track precedence when both forms exist.
                if(group.Count>0)
                {
                    // A whole stable track takes precedence over stale
                    // separated tracks regardless of their storage order.
                    var selected=group.FirstOrDefault(entry=>entry.Stable&&entry.Track.Get("component").AsInt32()<0);
                    if(selected.Track==null)selected=group.FirstOrDefault(entry=>entry.Stable);
                    if(selected.Track==null)selected=group.FirstOrDefault(entry=>entry.Track.Get("component").AsInt32()<0);
                    if(selected.Track==null)selected=group[0];
                    if(selected.Track.Get("component").AsInt32()<0)
                        return _tracks.sample(selected.Track,time,fallback);
                    return SampleExact(actor,selected.Track.Get("path").AsStringArray(),time,fallback);
                }
            }
        }
        return SampleExact(actor,path,time,fallback);
    }
    private Variant SampleExact(Resource actor,string[] path,double time,Variant fallback)
    {
        var previews=actor.Get("animation_previews").AsGodotDictionary();if(previews.TryGetValue(string.Join(" / ",path),out var preview)&&preview.AsGodotDictionary().Count>0)return preview.AsGodotDictionary()["value"];var track=_data.animation_track(actor,path);if(track!=null&&track.Get("component").AsInt32()>=0){var combined=_data.copy_value(track.Get("component_base"));foreach(var value in actor.Get("animation_tracks").AsGodotArray()){var part=value.As<Resource>();int component=part.Get("component").AsInt32();if(component>=0&&part.Get("path").AsStringArray().SequenceEqual(path))combined=WithComponent(combined,component,_tracks.sample(part,time,Component(combined,component)));}return combined;}return track!=null?_tracks.sample(track,time,fallback):fallback;
    }
    private static bool MixedBoneGroup(List<(Resource Track,bool Stable)> group)=>group.Any(entry=>entry.Stable)&&group.Any(entry=>!entry.Stable)&&
        !group.Any(entry=>entry.Stable&&entry.Track.Get("component").AsInt32()<0);
    private Variant SampleMixedBoneGroup(List<(Resource Track,bool Stable)> group,double time)
    {
        var ordered=group.OrderByDescending(entry=>entry.Stable).ToArray();
        Variant combined=_data.copy_value(ordered[0].Track.Get("component_base"));
        foreach(var entry in ordered)
            if(!entry.Stable&&entry.Track.Get("component").AsInt32()<0)
            {
                Variant whole=_tracks.sample(entry.Track,time,combined);
                if(whole.VariantType==combined.VariantType)combined=whole;
                break;
            }
        var components=new HashSet<int>();
        foreach(var entry in ordered)
        {
            int component=entry.Track.Get("component").AsInt32();
            if(component<0||!components.Add(component))continue;
            combined=WithComponent(combined,component,_tracks.sample(entry.Track,time,Component(combined,component)));
        }
        return combined;
    }
    public Settings sampled_values(Resource actor,double time)
    {
        var values=actor.Get("values").AsGodotDictionary().Duplicate();
        if(actor is ActorData linked && linked.type_id.ToString() is "particles_2d" or "particles_3d")
            ParticleAppearanceLinks.ResolveStack(values,linked.type_id.ToString()=="particles_2d");
        var tracks=actor.Get("animation_tracks").AsGodotArray();
        var bones=Get(values,"rig_bones",new Godot.Collections.Array()).AsGodotArray();
        Dictionary<string,int>? boneIds=null;
        string[] CanonicalBonePath(string[] path)
        {
            if(path.Length!=3||path[0]!="bone_poses")return path;
            if(boneIds==null)
            {
                boneIds=new Dictionary<string,int>(StringComparer.Ordinal);
                for(int index=0;index<bones.Count;index++)
                {
                    var definition=bones[index].AsGodotDictionary();
                    string id=definition.GetValueOrDefault("id","").AsString();
                    if(id.Length>0)boneIds.TryAdd(id,index);
                }
            }
            int bone=boneIds.TryGetValue(path[1],out int found)?found:
                int.TryParse(path[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int legacy)&&(uint)legacy<(uint)bones.Count?legacy:-1;
            return bone<0?path:ActorRigBoneAddress.Path(bones,bone,path[2]);
        }
        // Stable-addressed tracks win over legacy index tracks when both are
        // present. Resolve addresses before writing sampled values so a
        // legacy track can animate a pose stored under a stable bone ID.
        var activePaths=new HashSet<string>(StringComparer.Ordinal);
        var boneTrackGroups=new Dictionary<string,List<(Resource Track,bool Stable)>>(StringComparer.Ordinal);
        foreach(var value in tracks)
        {
            var track=value.As<Resource>();
            if(track.Get("keys").AsGodotArray().Count>0)
            {
                var path=track.Get("path").AsStringArray();string original=string.Join(" / ",path);
                activePaths.Add(original);
                if(path.Length==3&&path[0]=="bone_poses")
                {
                    string canonical=string.Join(" / ",CanonicalBonePath(path));
                    if(!boneTrackGroups.TryGetValue(canonical,out var group))boneTrackGroups[canonical]=group=new();
                    group.Add((track,original==canonical));
                }
            }
        }
        var sampled=new HashSet<string>(StringComparer.Ordinal);
        foreach(var value in tracks)
        {
            var track=value.As<Resource>();if(track.Get("keys").AsGodotArray().Count==0)continue;
            var path=track.Get("path").AsStringArray();string original=string.Join(" / ",path);
            var destination=CanonicalBonePath(path);string canonical=string.Join(" / ",destination);
            if(boneTrackGroups.TryGetValue(canonical,out var group)&&MixedBoneGroup(group))
            {
                if(!sampled.Add(canonical))continue;
                // Legacy and stable paths can each own different separated
                // components of the same bone channel. Stable tracks win for
                // a component only when they actually animate that component.
                set_path(values,destination,SampleMixedBoneGroup(group,time),0);
                continue;
            }
            if(original!=canonical&&activePaths.Contains(canonical))continue;
            if(!sampled.Add(canonical))continue;
            if(group!=null)
            {
                // The active bone tracks were indexed above. Avoid scanning
                // every actor track again for each animated bone and channel.
                Variant boneValue;
                var whole=group.FirstOrDefault(entry=>entry.Stable&&entry.Track.Get("component").AsInt32()<0).Track;
                if(whole==null&&!group.Any(entry=>entry.Stable))
                    whole=group.FirstOrDefault(entry=>entry.Track.Get("component").AsInt32()<0).Track;
                if(whole!=null)
                    boneValue=_tracks.sample(whole,time,value_at_path(actor,whole.Get("path").AsStringArray()));
                else if(track.Get("component").AsInt32()>=0)
                {
                    boneValue=_data.copy_value(track.Get("component_base"));
                    foreach(var part in group)
                    {
                        int component=part.Track.Get("component").AsInt32();
                        if(component<0||!part.Track.Get("path").AsStringArray().SequenceEqual(path))continue;
                        boneValue=WithComponent(boneValue,component,_tracks.sample(part.Track,time,Component(boneValue,component)));
                    }
                }
                else boneValue=_tracks.sample(track,time,value_at_path(actor,path));
                set_path(values,destination,boneValue,0);
                continue;
            }
            set_path(values,destination,SampleExact(actor,path,time,value_at_path(actor,path)),0);
        }
        foreach(var value in actor.Get("animation_previews").AsGodotDictionary().Values)
        {
            // Preview storage may contain metadata/legacy entries alongside
            // keyed property previews. A malformed entry must not abort every
            // animation evaluation, including unrelated rig channels.
            if(value.VariantType!=Variant.Type.Dictionary)continue;
            var preview=value.AsGodotDictionary();
            if(!preview.TryGetValue("path",out var previewPath)||previewPath.VariantType!=Variant.Type.PackedStringArray||
                !preview.TryGetValue("value",out var previewValue))continue;
            var address=previewPath.AsStringArray();
            if(address.Length>0)set_path(values,CanonicalBonePath(address),previewValue,0);
        }
        return values;
    }
    public void set_path(Settings container,string[] path,Variant value,int index)
    {
        if(index>=path.Length)return;StringName key=path[index];if(index==path.Length-1){container[key]=_data.copy_value(value);return;}var child=Get(container,path[index]);
        // Bone pose dictionaries are sparse: a newly keyed bone or a preview
        // can exist before any pose was authored for it. Create only the
        // missing pose containers, without inventing arbitrary property paths.
        if(child.VariantType==Variant.Type.Nil&&(path[index]=="physics" ||
            (path.Length==3&&path[0]=="bone_poses"&&index<2)||
            (path.Length==2&&path[0]=="model_shape_weights"&&index==0)))child=new Settings();
        if(child.VariantType==Variant.Type.Object&&child.AsGodotObject() is Resource reference&&ActorDataOperations.ScriptIs(reference,"res://scripts/actors/core/actor_object_reference.gd")){var resource=resolve_reference(reference);if(resource==null)return;var copy=new ActorObjectData();copy.Set("type_id",resource.Get("type_id"));var values=resource.Get("values").AsGodotDictionary().Duplicate();copy.Set("values",values);container[key]=_data.from_object(copy);set_path(values,path,value,index+1);}else if(child.VariantType==Variant.Type.Dictionary){var copy=child.AsGodotDictionary().Duplicate();container[key]=copy;set_path(copy,path,value,index+1);}
    }
    public string[] path_to_object(Resource actor,Resource target)=>find_object(actor.Get("values").AsGodotDictionary(),target,Array.Empty<string>(),new Settings());
    public string[] find_object(Settings values,Resource target,string[] prefix,Settings visited)
    {
        foreach(var entry in values){var next=new string[prefix.Length+1];Array.Copy(prefix,next,prefix.Length);next[^1]=entry.Key.ToString();if(entry.Value.VariantType==Variant.Type.Dictionary){var nested=find_object(entry.Value.AsGodotDictionary(),target,next,visited);if(nested.Length>0)return nested;}if(entry.Value.VariantType!=Variant.Type.Object||entry.Value.AsGodotObject() is not Resource reference||!ActorDataOperations.ScriptIs(reference,"res://scripts/actors/core/actor_object_reference.gd"))continue;var resource=resolve_reference(reference);if(resource==null)continue;if(resource==target||(target.ResourcePath.Length>0&&resource.ResourcePath==target.ResourcePath))return next;ulong id=resource.GetInstanceId();if(visited.ContainsKey(id))continue;var branch=visited.Duplicate();branch[id]=true;var found=find_object(resource.Get("values").AsGodotDictionary(),target,next,branch);if(found.Length>0)return found;}return Array.Empty<string>();
    }
}
