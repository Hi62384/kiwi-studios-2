using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class SceneMediaTest
{
    private async Task VideoLinks()
    {
        string ffmpeg = ActorVideo.executable("ffmpeg");
        Check(ffmpeg.Length > 0, "FFmpeg is available");
        if (ffmpeg.Length == 0) return;
        string path = ProjectSettings.GlobalizePath("user://video_link_test.mp4");
        string replacement = ProjectSettings.GlobalizePath("user://video_replace_test.mp4");
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var model = new ActorTimeline();
        using var overlayModel = new ActorTimeline();
        var viewportNodes = new System.Collections.Generic.List<Node>();
        try
        {
            using var output = new GArray();
            int MakeClip(string video, string audio, string duration, string destination) => OS.Execute(ffmpeg, new[] {
                "-nostdin", "-y", "-v", "error", "-f", "lavfi", "-i", video, "-f", "lavfi", "-i", audio,
                "-t", duration, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", destination
            }, output);
            Check(MakeClip("testsrc2=size=160x90:rate=24", "sine=frequency=440:sample_rate=48000", "3", path) == 0, "Create a synthetic video and tone fixture");
            Check(MakeClip("color=c=blue:size=160x90:rate=24", "sine=frequency=880:sample_rate=48000", "2", replacement) == 0,
                "Create a replacement source fixture");
            Check(FileOperations.get_type_of_file(path) == FileOperations.video_file_type(), "File manager recognizes MP4");

            using var video = new StringName("video");
            using var audioLink = new StringName("linked_audio_actor");
            var definition = registry.get_definition("video")!;
            var clip = model.create_actor(definition, 1, new Settings { [video] = path });
            Check(clip != null && CloseTo(clip.duration, 3), "Video duration initializes clip length");
            if (clip == null) return;
            var actor = model.actor_for_id(clip.actor_id)!;
            string Link() => actor.get_value(audioLink).AsString();
            var linked = model.actor_for_id(Link());
            Check(linked?.parent_id == actor.id, "Video creates owned linked audio");
            if (linked == null) return;
            var audio = model.clip_for_actor_id(linked.id)!;
            Check(actor.link_timeline_children && !actor.show_timeline_children, "Video starts collapsed and linked");
            Check(CloseTo(audio.duration, clip.duration), "Audio matches the video duration");
            model.move_clip(clip.id, 5);
            Check(CloseTo(audio.start_time, 5), "Linked move includes hidden audio");
            model.history.Undo();
            Check(CloseTo(audio.start_time, 1) && CloseTo(clip.start_time, 1), "Linked move undoes together");
            model.trim_clip(clip.id, 1.5, 2);
            Check(CloseTo(audio.source_offset, 0.5) && CloseTo(audio.duration, 2), "Linked audio follows both trimmed video edges");
            model.trim_clip(clip.id, 1.5, 10);
            Check(CloseTo(clip.duration, 2), "Video cannot exceed its source");
            model.history.Undo();
            Check(CloseTo(audio.source_offset, 0) && CloseTo(audio.duration, 3), "Trim undo restores audio");
            model.edit_property(actor, definition, audioLink, "");
            Check(model.actors.Contains(linked) && linked.parent_id.Length == 0, "Clearing the link extracts the audio");
            model.edit_property(actor, definition, video, replacement);
            Check(model.actors.Contains(linked) && linked.parent_id.Length == 0, "Replacement preserves extracted audio");
            model.history.Undo();
            model.create_video_audio(actor);
            Check(model.actors.Count == 3 && Link() != linked.id, "Create Audio adds a fresh linked child");
            model.history.Undo();
            model.history.Undo();
            Check(linked.parent_id == actor.id && Link() == linked.id, "Extraction and creation undo independently");
            model.edit_property(actor, definition, video, replacement);
            Check(!model.actors.Contains(linked) && CloseTo(clip.duration, 2), "Replacing video removes the owned audio and updates length");
            string newId = Link();
            model.history.Undo();
            Check(model.actors.Contains(linked) && Link() == linked.id && CloseTo(clip.duration, 3), "Replacement undo restores original identity and length");
            model.history.Redo();
            Check(Link() == newId, "Redo restores the same replacement identity");
            model.history.Undo();
            model.set_timeline_children_linked(actor.id, false);
            model.move_clip(clip.id, 5);
            Check(CloseTo(audio.start_time, 1), "Unlinked audio can be edited independently");
            model.history.Undo();
            model.history.Undo();
            Check(actor.link_timeline_children, "Link toggle undoes");
            model.select(clip.id);
            model.delete_selected();
            Check(model.actors.Count == 0, "Deleting video deletes its owned audio");
            model.history.Undo();
            Check(model.actors.Contains(linked) && model.selected_id == clip.id, "Delete undo restores audio and primary selection");

            ulong deadline = Time.GetTicksMsec() + 10000;
            Texture2D? frame = ActorVideo.frame(path, 1, true);
            while (frame == null && Time.GetTicksMsec() < deadline)
            {
                await Frames();
                frame = ActorVideo.frame(path, 1, true);
            }
            Check(frame != null, "Decoder provides seekable video preview frames");
            using var composition = new CompositingDocument { canvas_size = new Vector2I(720, 404), duration = 3 };
            composition.layers.Clear();
            var footage = (CompositeLayer)composition.add_layer((int)CompositeLayer.Kind.Video, "Footage");
            footage.source_path = path;
            footage.end_time = 3;
            using var evaluator = new CompositingEvaluator();
            using var composite = evaluator.evaluate(composition, 1);
            Check(composite?.image?.GetSize() == composition.canvas_size && composite.image.GetPixel(360, 202).A > 0,
                "The compositor decodes video at the requested timeline time");
            footage.start_time = 1;
            footage.source_time_offset = 0.5;
            footage.playback_speed = 1.5;
            Check(CloseTo(evaluator.source_time_for_layer(footage, 3), 3.5), "Composition time maps through offset and speed");

            var preview = (await Result(FileOperations.get_file_thumbnail(path))).As<Texture2D>();
            Check(preview?.GetWidth() == 720, "File manager displays a video frame thumbnail");
            var inspector = new ActorInspector();
            AddChild(inspector);
            viewportNodes.Add(inspector);
            model.select(clip.id);
            inspector.setup(model, registry);
            Check(inspector.fields.FindChildren("*", "OptionButton", owned: false).Count > 0, "Inspector exposes the editable linked-audio reference");
            var runtime = (VideoActorRuntime)definition.create_runtime(actor)!;
            AddChild(runtime);
            viewportNodes.Add(runtime);
            runtime.evaluate(1, actor.values);
            Check(runtime.material?.AlbedoTexture != null, "Video frames display on the 3D mesh");

            var overlayDefinition = registry.get_definition("video_2d")!;
            var overlay = overlayModel.create_actor(overlayDefinition, 0, new Settings { [video] = path })!;
            var overlayActor = overlayModel.actor_for_id(overlay.actor_id)!;
            var overlayAudio = overlayModel.actor_for_id(overlayActor.get_value(audioLink).AsString());
            Check(overlayAudio != null && CloseTo(overlay.duration, 3), "2D video owns source-length linked audio");
            if (overlayAudio == null) return;
            overlayModel.trim_clip(overlay.id, 0.5, 1.5);
            Check(CloseTo(overlayModel.clip_for_actor_id(overlayAudio.id)!.source_offset, 0.5), "2D video trim propagates to its audio");
            overlayModel.undo();
            var renderer = (ActorUIRuntime)overlayDefinition.create_runtime(overlayActor)!;
            AddChild(renderer);
            viewportNodes.Add(renderer);
            renderer.evaluate_clip(overlay, 1);
            Check(renderer.visual.texture != null, "2D video displays decoded frames");
            overlayModel.delete_selected();
            Check(overlayModel.actors.Count == 0, "Deleting 2D video also deletes its linked audio");
            overlayModel.undo();
            Check(overlayModel.actors.Count == 2, "2D video and audio deletion undo together");
        }
        finally
        {
            foreach (Node node in viewportNodes) node.QueueFree();
            model.history.ClearHistory();
            overlayModel.history.ClearHistory();
            await Frames();
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(replacement);
        }
    }
}
