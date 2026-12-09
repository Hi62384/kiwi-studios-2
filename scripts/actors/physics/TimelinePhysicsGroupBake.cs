using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    private static string CaptureGroupEventHistory(Settings job, Settings frame)
    {
        if (!job.ContainsKey("event_histories")) job["event_histories"] = new Settings();
        using var histories = job["event_histories"].AsGodotDictionary();
        using var actors = job["actors"].AsGodotArray();
        foreach (var item in actors)
        {
            string id = item.As<Resource>().Get("id").AsString();
            if (!frame.TryGetValue(id, out var rawState) || rawState.VariantType != Variant.Type.Dictionary) continue;
            using var state = rawState.AsGodotDictionary();
            if (state.GetValueOrDefault("destruction_events", default(Variant)).VariantType != Variant.Type.Array) continue;
            if (!histories.ContainsKey(id)) histories[id] = new Settings();
            using var history = histories[id].AsGodotDictionary();
            using var events = state["destruction_events"].AsGodotArray();
            foreach (var raw in events)
            {
                if (raw.VariantType != Variant.Type.Dictionary) continue;
                using var entry = raw.AsGodotDictionary();
                double at = entry.GetValueOrDefault("time", double.NaN).AsDouble();
                if (!double.IsFinite(at) || at < job["start"].AsDouble() || at > job["end"].AsDouble()) continue;
                string key = entry.GetValueOrDefault("id", "").AsString();
                if (key.Length == 0) key = GD.VarToStr(entry).Sha256Text();
                if (history.ContainsKey(key)) continue;
                long bytes = job.GetValueOrDefault("event_history_bytes", 0L).AsInt64() + GD.VarToBytes(entry).Length;
                if (history.Count >= 50000 || bytes > 8 * 1024 * 1024) return "Destruction event index exceeds its budget. Shorten the bake interval.";
                job["event_history_bytes"] = bytes;
                history[key] = entry;
            }
        }
        return "";
    }
    public Settings group_bake_begin(KiwiTimelinePhysics owner,Control editor,double start,double end,int sampleRate,Settings options)
    {
        string error=owner._baking_actor.Length>0||owner._baking_actors.Count>0?"A bake is already running.":!double.IsFinite(start)||!double.IsFinite(end)||start<0||end<=start||sampleRate<1||sampleRate>240?"Choose a non-negative interval and a sample rate from 1 to 240.":"";double requestedCount=Math.Ceiling((end-start)*sampleRate)+1;int count=double.IsFinite(requestedCount)&&requestedCount>=0&&requestedCount<=262144?(int)requestedCount:262145;bool external=Get(options,"external",false).AsBool();if(error.Length==0&&count>(external?262144:16384))error="Bake sample budget exceeded; shorten the interval or lower the sampling rate.";var job=new Settings{["error"]=error};if(error.Length>0)return job;var actors=new GArray();var before=new GArray();var model=editor.Get("model").As<RefCounted>();foreach(var value in model.Get("actors").AsGodotArray()){var actor=value.As<Resource>();if(!_settings.configured(actor))continue;actors.Add(actor);before.Add(_settings.authored(actor));owner._baking_actors[actor.Get("id")]=true;}if(actors.Count==0){job["error"]="Enable physics or destruction first.";return job;}
        job["model"]=model;job["actors"]=actors;job["before"]=before;job["saved_time"]=editor.Get("canvas").AsGodotObject().Get("playhead");job["saved_playing"]=editor.Get("playing");job["start"]=start;job["end"]=end;job["rate"]=sampleRate;job["count"]=count;job["expected"]="";job["prefix"]=new Settings();job["resumed"]=false;editor.Set("playing",false);owner.bake_cancelled=false;owner.bake_progress=0.0;var cache=new KiwiPhysicsBakeCache();job["cache"]=cache;owner.signature="";mark_dirty(owner);if(external){string directory=Get(options,"directory","").AsString();if(directory.Length==0)directory=LocalProjectFilesystem.get_project_root_directory().PathJoin(".kiwi-bakes");error=cache.Call("begin_stream",directory).AsString();}
        var reuse=Get(options,"reuse",new Settings()).AsGodotDictionary();var old=Get(reuse,"cache").AsGodotObject() as Resource;job["old"]=old==null?default(Variant):Variant.From(old);int boundary=-1;if(old!=null){if(!Mathf.IsEqualApprox(Get(reuse,"from",-1).AsDouble(),start)||Get(reuse,"rate",0).AsInt32()!=sampleRate)error="Interval recalculation requires the original start and sampling rate.";boundary=Math.Min(old.Get("count").AsInt32()-1,(int)Math.Floor((Get(options,"recalculate_from",start).AsDouble()-start)*sampleRate));double origin=owner.origin,rate=owner.rate;while(boundary>=0){double at=(start+(double)boundary/sampleRate-origin)*rate;if(Math.Abs(at-Math.Round(at,MidpointRounding.AwayFromZero))<=.00001)break;boundary--;}}job["boundary"]=boundary;job["error"]=error;return job;
    }
    public bool group_bake_valid(Control editor,Settings job)=>BakeEditorValid(editor,job["model"].As<RefCounted>());
    public Settings group_bake_seek(KiwiTimelinePhysics owner,Control editor,Settings job,int index)
    {
        if(!group_bake_valid(editor,job))return new Settings{["error"]="Scene closed or changed; the previous bake was preserved."};if(owner.bake_cancelled)return new Settings{["error"]="Bake canceled; the previous bake was preserved."};double at=Math.Min(job["end"].AsDouble(),job["start"].AsDouble()+(double)index/job["rate"].AsInt32());job["at"]=at;var old=job["old"].AsGodotObject() as Resource;var cache=job["cache"].As<Resource>();if(old!=null&&index<=job["boundary"].AsInt32()){var saved=old.Call("frame",index).AsGodotDictionary();if(saved.Count==0||Get(saved,"@inputs","").AsString()!=KiwiBakeEditing.prefix_signature(job["model"].As<RefCounted>(),at))return new Settings{["error"]="The proposed reusable interval has earlier physical edits or missing data. Recalculate from an earlier time."};job["prefix"]=saved.Duplicate(true);string historyError=CaptureGroupEventHistory(job,saved);return new Settings{["error"]=historyError.Length>0?historyError:cache.Call("append",saved).AsString(),["reused"]=true};}
        editor.Get("canvas").AsGodotObject().Set("playhead",at);editor.Call("_evaluate_runtimes");var prefix=job["prefix"].AsGodotDictionary();if(prefix.Count>0&&!job["resumed"].AsBool()){job["resumed"]=true;prefix.Remove("@inputs");prefix.Remove("@scene_time");var states=snapshot(prefix);owner.states=states;long step=(long)Math.Round((job["start"].AsDouble()+(double)job["boundary"].AsInt32()/job["rate"].AsInt32()-owner.origin)*owner.rate,MidpointRounding.AwayFromZero);owner.step=(int)step;owner.checkpoints=new Settings{[step]=snapshot(states)};owner.requested_time=double.NaN;owner._floor_step=-1;owner.pending=true;editor.Call("_evaluate_runtimes");}return new Settings{["error"]="",["reused"]=false};
    }
    public string group_bake_sample(KiwiTimelinePhysics owner,Control editor,Settings job,int index)
    {
        if(!group_bake_valid(editor,job))return "Scene closed; nothing was saved.";if(owner.bake_cancelled)return "Bake canceled; the previous bake was preserved.";string signature=owner.signature;if(job["expected"].AsString().Length==0)job["expected"]=signature;if(signature!=job["expected"].AsString())return "Scene changed during bake; nothing was saved.";var frame=snapshot(owner.base_display_states);frame["@inputs"]=KiwiBakeEditing.prefix_signature(job["model"].As<RefCounted>(),job["at"].AsDouble());frame["@scene_time"]=job["at"];var model=job["model"].As<RefCounted>();foreach(var value in job["actors"].AsGodotArray()){var actor=value.As<Resource>();if(model.Call("actor_for_id",actor.Get("id")).AsGodotObject()!=actor||!frame.ContainsKey(actor.Get("id")))return "A simulation actor was removed; nothing was saved.";}string error=CaptureGroupEventHistory(job,frame);if(error.Length==0)error=job["cache"].As<Resource>().Call("append",frame).AsString();if(error.Length==0)owner.bake_progress=(double)(index+1)/job["count"].AsInt32();return error;
    }
    public string group_bake_finish(KiwiTimelinePhysics owner,Control editor,Settings job,string error)
    {
        var cache=job["cache"].As<Resource>();var model=job["model"].As<RefCounted>();var actors=job["actors"].AsGodotArray();var before=job["before"].AsGodotArray();if(error.Length==0&&!group_bake_valid(editor,job))error="Scene closed; nothing was saved.";if(error.Length==0)error=cache.Call("finish_stream").AsString();if(error.Length==0){var planned=new GArray();for(int i=0;i<actors.Count;i++){var actor=actors[i].As<Resource>();var previous=before[i].AsGodotDictionary();var after=previous.Duplicate(true);int mode=previous["mode"].AsInt32(),source=mode is 3 or 4?Get(previous["bake"].AsGodotDictionary(),"source_mode",1).AsInt32():mode;var clip=model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>();after["bake"]=new Settings{["signature"]=job["expected"],["source_mode"]=source,["from"]=job["start"],["to"]=job["end"],["rate"]=job["rate"],["cache"]=cache,["actor"]=actor.Get("id"),["owner"]=actor.Get("id"),["source_start"]=clip.Get("start_time"),["source_speed"]=clip.Get("playback_speed"),["group"]=new GArray(owner._baking_actors.Keys)};if(job.TryGetValue("event_histories",out var histories)){using var indexed=histories.AsGodotDictionary();if(indexed.TryGetValue(actor.Get("id"),out var events))after["bake"].AsGodotDictionary()["event_history"]=events;}after["mode"]=4;planned.Add(after);}
            string finalSignature;try{for(int i=0;i<actors.Count;i++)Values(actors[i].As<Resource>())[new StringName("physics")]=planned[i];finalSignature=_settings.fingerprint(model);}finally{for(int i=0;i<actors.Count;i++)Values(actors[i].As<Resource>())[new StringName("physics")]=before[i];}var history=model.Get("history").As<UndoRedo>();history.CreateAction("Bake interacting physics group");for(int i=0;i<actors.Count;i++){var after=planned[i].AsGodotDictionary();after["bake"].AsGodotDictionary()["signature"]=finalSignature;BakeHistory(model,actors[i].As<Resource>(),before[i].AsGodotDictionary(),after);}history.CommitAction();}
        owner._baking_actors.Clear();owner.signature="";mark_dirty(owner);if(error.Length>0)cache.Call("abort_stream");if(group_bake_valid(editor,job)){editor.Get("canvas").AsGodotObject().Set("playhead",job["saved_time"]);editor.Set("playing",job["saved_playing"]);editor.Call("_evaluate_runtimes");}return error;
    }
}
