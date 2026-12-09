using Godot;
using System;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class ActorTransformationStateOperations:RefCounted
{
    private readonly ActorDataOperations _data=new();private readonly ActorAnimationOperations _animation=new();private readonly ActorAnimationTrackOperations _tracks=new();private readonly ActorPropertyOperations _properties=new();private readonly ActorRuntimeOperations _runtime=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static Variant ObjectValue(GodotObject? value)=>value==null?default:Variant.From(value);
    internal static Resource? FindAuthoredTransition(GArray keys,string from,string to,double at)
    {
        Resource? best=null;double closest=double.PositiveInfinity;
        for(int index=0;index+1<keys.Count;index++)
        {
            if(keys[index].AsGodotObject() is not Resource left||keys[index+1].AsGodotObject() is not Resource right||
               left.Get("state_id").AsString()!=from||right.Get("state_id").AsString()!=to)continue;
            double start=left.Get("time").AsDouble();
            double distance=double.IsFinite(start)?Math.Abs(start-at):double.PositiveInfinity;
            if(distance>=closest)continue;
            best=left;closest=distance;
        }
        return best;
    }
    private static string CacheKey(string path){string full=ProjectSettings.GlobalizePath(path).Replace('\\','/').SimplifyPath();return OS.GetName()=="Windows"?full.ToUpperInvariant():full;}
    internal static (long Modified,long Length) AssetRevision(string path)
    {
        // Godot's GetModifiedTime has whole-second resolution. An external
        // edit saved twice within one second could otherwise leave a scene
        // displaying the older animation indefinitely.
        try
        {
            var file=new System.IO.FileInfo(path);
            if(file.Exists)return(file.LastWriteTimeUtc.Ticks,file.Length);
        }
        catch(System.IO.IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(ArgumentException) { }
        catch(NotSupportedException) { }
        ulong seconds=Godot.FileAccess.GetModifiedTime(path);
        return seconds>0&&seconds<=(ulong)(long.MaxValue/TimeSpan.TicksPerSecond)
            ?((long)seconds*TimeSpan.TicksPerSecond,-1):(-1,-1);
    }
    public string source_path(Resource actor){var value=Get(actor.Get("values").AsGodotDictionary(),"transformation","");return value.VariantType==Variant.Type.String&&value.AsString().Length>0?ProjectSettings.GlobalizePath(value.AsString()).Replace('\\','/').SimplifyPath():"";}
    public void invalidate(Settings assets,string path)=>assets.Remove(CacheKey(path));
    public Settings load_asset(Settings assets,Resource actor)
    {
        string path=source_path(actor);if(path.Length==0)return new Settings{["document"]=default(Variant),["error"]="Choose a Transformation Image 2D asset."};ulong now=Time.GetTicksMsec();string cacheKey=CacheKey(path);var entry=Get(assets,cacheKey,new Settings()).AsGodotDictionary();Resource? document=null;var weak=Get(entry,"document",default);if(weak.VariantType==Variant.Type.Object&&weak.AsGodotObject() is WeakRef reference)document=reference.GetRef().As<Resource>();string error=Get(entry,"error","").AsString();bool cached=entry.Count>0&&(document!=null||error.Length>0);if(cached&&now-Get(entry,"checked",0L).AsUInt64()<250)return new Settings{["document"]=ObjectValue(document),["error"]=error};var revision=AssetRevision(path);if(cached&&revision.Modified==Get(entry,"stamp",-2L).AsInt64()&&revision.Length==Get(entry,"length",-2L).AsInt64()){entry["checked"]=now;return new Settings{["document"]=ObjectValue(document),["error"]=error};}
        error="Transformation asset is missing or invalid.";if(Godot.FileAccess.FileExists(path)&&(path.GetExtension().ToLowerInvariant() is "tres" or "res")){var loaded=ResourceLoader.Load(path,"",ResourceLoader.CacheMode.Ignore);document=loaded!=null&&ActorDataOperations.ScriptIs(loaded,"res://Workspaces/TransformationWorkspace/transformation_document.gd")?loaded:null;if(document!=null){var errors=document.Call("validate").AsStringArray();if(errors.Length==0)error="";else{error=errors[0];document=null;}}}
        var next=new Settings{["document"]=document!=null?Variant.From(GodotObject.WeakRef(document)):default,["error"]=error,["stamp"]=revision.Modified,["length"]=revision.Length,["checked"]=now};if(assets.Count>=64)foreach(var key in assets.Keys.ToArray()){var previous=assets[key].AsGodotDictionary();var saved=Get(previous,"document",default);if(saved.VariantType!=Variant.Type.Object||saved.AsGodotObject() is not WeakRef old||old.GetRef().VariantType==Variant.Type.Nil)assets.Remove(key);}assets[cacheKey]=next;return new Settings{["document"]=ObjectValue(document),["error"]=error};
    }
    public string[] path_for(string id)=>new[]{"component_states",id};
    internal static string? AssetStateAt(Resource item, double time)
    {
        using var keys = item.Get("keys").AsGodotArray();
        Resource? first = null, currentKey = null;
        double firstTime = double.PositiveInfinity, currentTime = double.NegativeInfinity;
        foreach (var raw in keys)
        {
            if (raw.AsGodotObject() is not KiwiTransformationKey key || !GodotObject.IsInstanceValid(key)) continue;
            double at = key.Get("time").AsDouble();
            if (!double.IsFinite(at)) continue;
            if (at < firstTime) { first = key; firstTime = at; }
            // Match the renderer's stable first-key choice when an in-progress
            // edit temporarily puts two keys at the same time.
            if (at <= time && at > currentTime) { currentKey = key; currentTime = at; }
        }
        return (currentKey ?? first)?.Get("state_id").AsString();
    }
    public string current(Resource actor,Resource item,double time)
    {
        if(!double.IsFinite(time))time=0;
        var values = actor.Get("values").AsGodotDictionary();
        var states = Get(values, "component_states", new Settings()).AsGodotDictionary();
        string id = item.Get("id").AsString();
        var defaultId = item.Get("default_state_id");
        Variant fallback = Get(states, id, defaultId);
        if (!states.ContainsKey(id) && PlaysAssetAnimation(actor, time))
        {
            // Inspector refresh runs during playback for every visible
            // component. Find the current key in one pass instead of copying
            // and sorting all keys on every refresh.
            string? assetState = AssetStateAt(item, time);
            if (assetState != null) fallback = assetState;
        }
        string value = _animation.sampled_value(actor, path_for(id), time, fallback).AsString();
        return item.Call("state_for_id", value).AsGodotObject() != null ? value : defaultId.AsString();
    }

    private bool PlaysAssetAnimation(Resource actor, double time)
    {
        if(!double.IsFinite(time))time=0;
        var setting = _data.object_get_value(actor, "play_asset_animation", false);
        return _animation.sampled_value(actor, new[] { "play_asset_animation" }, time, setting).AsBool();
    }
    public Resource property_for(Resource item){var property=_properties.create(new StringName("state_"+item.Get("id").AsString()),"Current state",item.Get("default_state_id"),true);property.Get("options").AsGodotDictionary()["track_label"]="States / "+item.Get("title").AsString();return property;}
    public Settings capture(RefCounted model,Resource actor)=>new Settings{["actor"]=actor,["states"]=_data.copy_value(Get(actor.Get("values").AsGodotDictionary(),"component_states",new Settings())),["tracks"]=model.Call("animation_snapshot",actor)};
    public void restore(RefCounted model,GArray snapshots){foreach(var value in snapshots){var saved=value.AsGodotDictionary();var actor=saved["actor"].As<Resource>();actor.Get("values").AsGodotDictionary()[new StringName("component_states")]=_data.copy_value(saved["states"]);actor.Get("animation_previews").AsGodotDictionary().Clear();if(saved.TryGetValue("tracks",out var tracks))model.Call("restore_animation",actor,tracks);else{actor.EmitChanged();model.EmitSignal("changed");}}}
    public bool has_explicit_component_state(RefCounted model,Resource actor,Resource item)
    {
        string source=source_path(actor),id=item.Get("id").AsString();if(source.Length==0||id.Length==0)return false;
        string sourceKey=CacheKey(source);
        var targets=model.Call("selected_actors").AsGodotArray();if(!targets.Contains(actor))targets=new GArray{actor};
        foreach(var value in targets)
            if(value.AsGodotObject() is Resource target&&target.Get("type_id").AsString()=="transform_image_2d"&&
               CacheKey(source_path(target))==sourceKey&&Get(target.Get("values").AsGodotDictionary(),"component_states",new Settings()).AsGodotDictionary().ContainsKey(id))return true;
        return false;
    }
    public void reset_component_state(RefCounted model,Resource actor,Resource item)
    {
        string source=source_path(actor),id=item.Get("id").AsString();
        if(source.Length==0||id.Length==0)return;
        string sourceKey=CacheKey(source);
        var targets=model.Call("selected_actors").AsGodotArray();
        if(!targets.Contains(actor))targets=new GArray{actor};
        var before=new GArray();var after=new GArray();
        foreach(var value in targets)
        {
            if(value.AsGodotObject() is not Resource target||target.Get("type_id").AsString()!="transform_image_2d"||
               CacheKey(source_path(target))!=sourceKey)continue;
            var values=target.Get("values").AsGodotDictionary();
            var states=Get(values,"component_states",new Settings()).AsGodotDictionary();
            if(!states.ContainsKey(id))continue;
            before.Add(new Settings{["actor"]=target,["states"]=_data.copy_value(states)});
            var updated=states.Duplicate();updated.Remove(id);values[new StringName("component_states")]=updated;
            after.Add(new Settings{["actor"]=target,["states"]=_data.copy_value(updated)});
        }
        if(before.Count==0)return;
        var action=new ActorTransformationStateHistoryAction(model,before,after);var history=model.Get("history").As<UndoRedo>();
        history.CreateAction("Use asset component state");
        history.AddDoMethod(new Callable(action,nameof(ActorTransformationStateHistoryAction.restore_after)));
        history.AddUndoMethod(new Callable(action,nameof(ActorTransformationStateHistoryAction.restore_before)));
        history.AddDoReference(action);history.CommitAction();
    }
    public void choose(RefCounted model,Resource actor,Resource item,string state)
    {
        if(item.Call("state_for_id",state).AsGodotObject()==null)return;var targets=model.Call("selected_actors").AsGodotArray();if(!targets.Contains(actor))targets=new GArray{actor};var before=new Godot.Collections.Array<Settings>();var after=new Godot.Collections.Array<Settings>();string id=item.Get("id").AsString();foreach(var value in targets){var target=value.As<Resource>();if(target.Get("type_id").AsString()!="transform_image_2d"||CacheKey(source_path(target))!=CacheKey(source_path(actor)))continue;var clip=model.Call("clip_for_actor_id",target.Get("id")).As<Resource>();if(clip==null)continue;var path=path_for(id);var track=_data.animation_track(target,path);var values=target.Get("values").AsGodotDictionary();double localTime = _runtime.local_time(clip, model.Get("playhead_time").AsDouble());if(!double.IsFinite(localTime))continue;
            bool explicitState = Get(values, "component_states", new Settings()).AsGodotDictionary().ContainsKey(id)
                || !PlaysAssetAnimation(target, localTime);
            if (track != null)
            {
                var existing = _tracks.key_at(track, localTime);
                if (existing != null && existing.Get("value").AsString() == state) continue;
            }
            else if (explicitState && current(target, item, localTime) == state)
            {
                continue;
            }
            before.Add(track!=null?capture(model,target):new Settings{["actor"]=target,["states"]=_data.copy_value(Get(values,"component_states",new Settings()))});if(track!=null){bool active=model.Get("property_batch_active").AsBool();model.Set("property_batch_active",true);try{model.Call("add_keyframe",target,path,"States / "+item.Get("title").AsString(),state);}finally{model.Set("property_batch_active",active);}}else{var states=Get(values,"component_states",new Settings()).AsGodotDictionary().Duplicate();states[id]=state;values[new StringName("component_states")]=states;}after.Add(track!=null?capture(model,target):new Settings{["actor"]=target,["states"]=_data.copy_value(Get(values,"component_states",new Settings()))});}if(before.Count==0)return;var action=new ActorTransformationStateHistoryAction(model,Variant.From(before).AsGodotArray(),Variant.From(after).AsGodotArray());var history=model.Get("history").As<UndoRedo>();history.CreateAction("Change Transformation State");history.AddDoMethod(new Callable(action,nameof(ActorTransformationStateHistoryAction.restore_after)));history.AddUndoMethod(new Callable(action,nameof(ActorTransformationStateHistoryAction.restore_before)));history.AddDoReference(action);history.CommitAction();
    }
    public Settings samples(Resource actor,Resource document,double time,Settings values)
    {
        if(!double.IsFinite(time))time=0;
        var result = new Settings();
        var selected = Get(actor.Get("values").AsGodotDictionary(), "component_states", new Settings()).AsGodotDictionary();
        bool playAsset = Get(values, "play_asset_animation", false).AsBool();
        int mode = Get(values, "morph_mode", 0).AsInt32();
        using var assetOperations=playAsset&&mode>0?new TransformationSessionOperations():null;
        foreach (var value in document.Get("components").AsGodotArray())
        {
            var item = value.As<Resource>();
            string id = item.Get("id").AsString();
            var path = path_for(id);
            var track = _data.animation_track(actor, path);
            var preview = Get(actor.Get("animation_previews").AsGodotDictionary(),
                string.Join(" / ", path), new Settings()).AsGodotDictionary();
            if (track != null && track.Get("keys").AsGodotArray().Count == 0) track = null;
            if (track == null && !selected.ContainsKey(id) && preview.Count == 0 && playAsset)
            {
                if(mode<=0)continue;
                // An explicit actor morph mode also applies to the asset's
                // own timeline. Keep both instance keys so their transform
                // overrides are still evaluated by the renderer.
                var assetSample=assetOperations!.sampled(item,time);
                if(assetSample.TryGetValue("key",out var keyValue)&&keyValue.AsGodotObject() is KiwiTransformationKey start)
                {
                    // Only the mode changes; retain the authored curve and
                    // guide arrays by reference instead of copying them every
                    // preview frame. The sampled key is never edited in place.
                    var overridden=(KiwiTransformationKey)start.Duplicate(false);var modes=KiwiTransformationKey.modes();
                    overridden.mode=modes[Math.Clamp(mode-1,0,modes.Length-1)];
                    double assetWeight=0;
                    if(assetSample.TryGetValue("next_key",out var nextValue)&&nextValue.AsGodotObject() is KiwiTransformationKey end&&
                       end!=start&&double.IsFinite(start.time)&&double.IsFinite(end.time)&&end.time>start.time)
                        assetWeight=Math.Clamp((time-start.time)/(end.time-start.time),0,1);
                    assetSample["t"]=overridden.mode=="Step"?0.0:overridden.progress(assetWeight);
                    assetSample["key"]=overridden;
                }
                result[id]=assetSample;
                continue;
            }

            string state = Get(selected, id, item.Get("default_state_id")).AsString();
            string from = state;
            string to = state;
            double weight = 0;
            bool hold = false;
            double transitionStart = time;
            if (preview.Count > 0)
            {
                from = to = preview["value"].AsString();
            }
            else if (track != null)
            {
                using var segment = _tracks.transition_at(track, time, state);
                from = segment["from"].AsString();
                to = segment["to"].AsString();
                weight = segment["weight"].AsDouble();
                if(!double.IsFinite(weight))weight=0;
                if (segment["key"].VariantType == Variant.Type.Object && segment["key"].AsGodotObject() is Resource sceneKey)
                {
                    hold = sceneKey.Get("interpolation").AsInt32() == 2;
                    double start = sceneKey.Get("time").AsDouble();
                    if (double.IsFinite(start)) transitionStart = start;
                }
            }

            var a = item.Call("state_for_id", from).As<Resource>()
                ?? item.Call("state_for_id", item.Get("default_state_id")).As<Resource>();
            var b = from == to ? a : item.Call("state_for_id", to).As<Resource>() ?? a;
            Resource? outgoing = null;
            if (a != null && b != null && a != b)
            {
                using var authored = item.Call("sorted_keys").AsGodotArray();
                var aId = a.Get("id").AsString();
                var bId = b.Get("id").AsString();
                outgoing = FindAuthoredTransition(authored, aId, bId, transitionStart);
            }

            if (mode > 0 || hold)
            {
                outgoing = outgoing?.Duplicate(false) as Resource ?? new KiwiTransformationKey();
                var modes = KiwiTransformationKey.modes();
                outgoing.Set("mode", hold ? "Step" : modes[Math.Clamp(mode - 1, 0, modes.Length - 1)]);
            }
            else if (outgoing == null && a != b)
            {
                outgoing = new KiwiTransformationKey();
            }

            result[id] = new Settings
            {
                ["a"] = ObjectValue(a),
                ["b"] = ObjectValue(b),
                ["t"] = outgoing?.Get("mode").AsString() == "Step" ? 0.0 : Math.Clamp(weight, 0, 1),
                ["key"] = ObjectValue(outgoing)
            };
        }
        return result;
    }
}
