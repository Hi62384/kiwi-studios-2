using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class ActorTimelineOperations
{
    internal string RelinkVideo(ActorTimeline model, ActorData actor, string source)
    {
        if (model.actor_for_id(actor.id) != actor || actor.type_id.ToString() is not ("video" or "video_2d") ||
            model.clip_for_actor_id(actor.id) is not { } clip)
            return "Select a video actor on the current timeline.";
        string previous = actor.get_value("video").AsString();
        if (previous.Length == 0) return "Assign the original footage first.";
        using var media = ActorVideo.info(source);
        if (media.Count == 0) return "The selected file does not contain readable video.";
        string error = VideoRelinkTimingError(clip, media);
        if (error.Length > 0) return error;
        if (previous == source)
        {
            Changed(model);
            return "";
        }
        var after = new GArray { actor, new StringName("video"), source };
        var before = new GArray { actor, new StringName("video"), previous };
        History(model, "Relink footage", "_set_property", after, "_set_property", before);
        return "";
    }

    internal static string VideoRelinkTimingError(ActorClip clip, Settings media)
    {
        double duration = media.GetValueOrDefault("duration", 0.0).AsDouble();
        double end = clip.source_offset + clip.duration * clip.playback_speed;
        if (!double.IsFinite(end) || !double.IsFinite(duration) || duration <= 0 ||
            clip.source_offset < 0 || clip.playback_speed <= 0 || clip.duration < 0)
            return "The clip or replacement has invalid timing.";
        return end > duration + .0001
            ? $"The clip uses footage through {end:0.###} s. The selected video ends at {duration:0.###} s."
            : "";
    }

    private static CSharpScript Video=>GD.Load<CSharpScript>("res://scripts/actors/core/ActorVideo.cs");
    public void configure_video_audio(RefCounted owner,Resource actor)
    {
        var values=actor.Get("values").AsGodotDictionary();var source=Video.Call("audio",Get(values,"video","").ToString()).As<AudioStream>();values[new StringName("linked_audio_actor")]="";if(source==null)return;var definition=GD.Load<Resource>("res://scripts/actors/examples/audio_actor.tres");var audio=_definitions.create_actor(definition,new Settings{[new StringName("audio")]=source});audio.Set("display_name",actor.Get("display_name").AsString()+" Audio");audio.Set("parent_id",actor.Get("id"));audio.Set("section_id",actor.Get("section_id"));var clip=clip_for_actor_id(owner,actor.Get("id").AsString())!;var child=_runtime.create_clip(audio,clip.Get("start_time").AsDouble(),clip.Get("duration").AsDouble());child.Set("source_offset",clip.Get("source_offset"));child.Set("layer",clip.Get("layer").AsInt32()+1);Actors(owner).Add(audio);Clips(owner).Add(child);while(!can_place(owner,child.Get("id").AsString(),child.Get("start_time").AsDouble(),child.Get("duration").AsDouble(),child.Get("layer").AsInt32()))child.Set("layer",child.Get("layer").AsInt32()+1);values[new StringName("linked_audio_actor")]=audio.Get("id");
    }
    public void create_video_audio(RefCounted owner,Resource actor){if(!Actors(owner).Contains(actor)||actor.Get("type_id").AsString() is not ("video" or "video_2d")||actor_for_id(owner,Get(actor.Get("values").AsGodotDictionary(),"linked_audio_actor","").ToString())!=null)return;var before=media_snapshot(owner);configure_video_audio(owner,actor);if(Get(actor.Get("values").AsGodotDictionary(),"linked_audio_actor","").AsString().Length==0)return;commit_media(owner,before,"Create Linked Video Audio");}
    public void edit_video_property(RefCounted owner,Resource actor,StringName key,Variant value)
    {
        bool video=key.ToString()=="video";string text=value.ToString();var source=video&&value.VariantType!=Variant.Type.Nil&&text.Length>0?Video.Call("info",text).AsGodotDictionary():new Settings();if(video&&text.Length>0&&value.VariantType!=Variant.Type.Nil&&source.Count==0)return;if(key.ToString()=="linked_audio_actor"&&text.Length>0){var target=actor_for_id(owner,text);if(target==null||target.Get("type_id").AsString()!="audio"||!can_set_parent(owner,target.Get("id").AsString(),actor.Get("id").AsString()))return;}var before=media_snapshot(owner);var values=actor.Get("values").AsGodotDictionary();var previous=actor_for_id(owner,Get(values,"linked_audio_actor","").ToString());if(video){if(previous!=null){foreach(var item in Actors(owner)){var child=item.As<Resource>();if(child.Get("parent_id").AsString()==previous.Get("id").AsString())child.Set("parent_id",previous.Get("parent_id"));}int index=Actors(owner).IndexOf(previous);Selected(owner).Remove(Clips(owner)[index].As<Resource>().Get("id"));Actors(owner).RemoveAt(index);Clips(owner).RemoveAt(index);}if(!string.Equals(ProjectAssetReference.Normalize(Get(values,"video","").AsString()),ProjectAssetReference.Normalize(text),ProjectAssetReference.Comparison))values.Remove(new StringName(ActorFootagePlayback.Property));values[new StringName("video")]=value.VariantType!=Variant.Type.Nil?value:Variant.From("");var clip=clip_for_actor_id(owner,actor.Get("id").AsString())!;clip.Set("source_offset",0.0);clip.Set("duration",Get(source,"duration",.1).AsDouble());while(!can_place(owner,clip.Get("id").AsString(),clip.Get("start_time").AsDouble(),clip.Get("duration").AsDouble(),clip.Get("layer").AsInt32()))clip.Set("layer",clip.Get("layer").AsInt32()+1);configure_video_audio(owner,actor);}else{if(previous!=null&&previous.Get("parent_id").AsString()==actor.Get("id").AsString()){previous.Set("parent_id",actor.Get("parent_id"));var clip=clip_for_actor_id(owner,previous.Get("id").AsString())!;while(!can_place(owner,clip.Get("id").AsString(),clip.Get("start_time").AsDouble(),clip.Get("duration").AsDouble(),clip.Get("layer").AsInt32()))clip.Set("layer",clip.Get("layer").AsInt32()+1);}values[key]=text;var replacement=actor_for_id(owner,text);if(replacement!=null){replacement.Set("parent_id",actor.Get("id"));replacement.Set("section_id",actor.Get("section_id"));var clip=clip_for_actor_id(owner,replacement.Get("id").AsString())!;while(!can_place(owner,clip.Get("id").AsString(),clip.Get("start_time").AsDouble(),clip.Get("duration").AsDouble(),clip.Get("layer").AsInt32()))clip.Set("layer",clip.Get("layer").AsInt32()+1);}}commit_media(owner,before,video?"Change Video":"Change Linked Audio Actor");
    }
}
