using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class SceneTabsOperations
{
    private static CompositingDocument FootageDocument(string name) => new()
    {
        title = name,
        processing_settings = new Settings { ["precision"] = "float32", ["tile_size"] = 256, ["cache"] = true, ["footage_workspace"] = true }
    };

    public void new_footage(TabBar owner) => open_simple_workspace(owner, "compositing", FootageDocument("Untitled Footage"));

    public bool open_footage(TabBar owner, ActorData actor)
    {
        string source = actor.get_value("video").AsString();
        string linked = CompositeSourceAssets.Resolve(actor.get_value(ActorFootagePlayback.Property).AsString(), ProjectAssetReference.Root());
        if (linked.Length > 0 && ResourceLoader.Exists(ProjectSettings.LocalizePath(linked)))
            return open_simple_workspace(owner, "compositing", ProjectSettings.LocalizePath(linked));
        int active = Active(owner);
        var documents = Documents(owner);
        string sceneId = active >= 0 && active < documents.Count
            ? documents[active].AsGodotDictionary().GetValueOrDefault("id", "").AsString() : "";
        string identity = $"footage:{sceneId}:{actor.id}";
        var clip = (Timeline(owner) as ActorTimelineEditor)?.model.clip_for_actor_id(actor.id);
        if (!OpenFootageDocument(owner, source, identity, clip)) return false;
        using var tab = documents[Active(owner)].AsGodotDictionary();
        tab["footage_scene_id"] = sceneId;
        tab["footage_actor_id"] = actor.id;
        return true;
    }

    internal bool OpenFootageSource(TabBar owner, string source) =>
        OpenFootageDocument(owner, source, "footage-file:" + ProjectSettings.GlobalizePath(source).SimplifyPath(), null);

    private bool OpenFootageDocument(TabBar owner, string source, string identity, ActorClip? clip)
    {
        if (source.Length == 0) return false;
        var documents = Documents(owner);
        int found = -1;
        for (int index = 0; index < documents.Count; index++)
            if (documents[index].AsGodotDictionary().GetValueOrDefault("footage_origin", "").AsString() == identity)
            {
                found = index;
                break;
            }
        if (found >= 0)
        {
            capture_current(owner);
            open_index(owner, found);
            return true;
        }

        using var media = ActorVideo.info(source);
        if (media.Count == 0 && clip == null) return false;
        var document = FootageDocument(source.GetFile().GetBaseName() + " Footage");
        document.frame_rate = Math.Clamp(media.GetValueOrDefault("fps", 24.0).AsDouble(), 1, 240);
        double duration = clip?.duration ?? media.GetValueOrDefault("duration", 0.0).AsDouble();
        if (!double.IsFinite(duration) || duration <= 0) return false;
        var geometry = CompositeFootageGeometry.Read(media);
        if (geometry.Size.X > 0 && geometry.Size.Y > 0)
        {
            document.canvas_size = geometry.Size;
            document.pixel_aspect_ratio = geometry.PixelAspect;
        }
        document.duration = Math.Max(.001, duration);
        var footage = (CompositeLayer)document.add_layer((int)CompositeLayer.Kind.Video, source.GetFile().GetBaseName());
        document.processing_settings["footage_source_layer"] = footage.id;
        footage.source_path = source;
        footage.end_time = document.duration;
        footage.source_time_offset = clip?.source_offset ?? 0;
        footage.playback_speed = Math.Max(.00001, clip?.playback_speed ?? 1);
        if (!open_simple_workspace(owner, "compositing", document)) return false;
        documents[Active(owner)].AsGodotDictionary()["footage_origin"] = identity;
        if (Workspace(owner, "compositing") is CompositingWorkspace editor)
        {
            editor.selected_id = footage.id;
            editor._refresh_ui();
            editor._render();
        }
        return true;
    }
}
