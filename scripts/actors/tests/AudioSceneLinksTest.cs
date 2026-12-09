using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class AudioSceneLinksTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private static string Absolute(string path) => ActorSceneTabs._association_path(path);
    private static string ScenePath(KiwiAudioEditSession session) => Absolute(session.document.scene_binding["scene_path"].AsString());

    private async void Run()
    {
        string dir = $"user://audio_scene_links_{ActorData.new_id()}";
        var layout = new VBoxContainer();
        AudioStreamWav? source = null;
        try
        {
            var root = GetTree().Root;
            root.Size = new Vector2I(1440, 960);
            root.GuiEmbedSubwindows = true;
            AddChild(layout);
            var tabs = new ActorSceneTabs();
            layout.AddChild(tabs);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var scene = new Control();
            layout.AddChild(scene);
            var editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
            scene.AddChild(editor);
            var audio = new KiwiAudioWorkspace();
            layout.AddChild(audio);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            tabs.timeline = editor;
            tabs.scene_workspace = scene;
            tabs.audio_workspace = audio;
            audio.document_changed += tabs._active_audio_changed;
            audio.background_document_changed += tabs._background_audio_changed;
            audio.audio_saved += path => tabs._audio_saved(path);
            editor.model.changed += tabs._active_scene_changed;
            tabs._add_document(editor.capture_scene_data(false), "", "Original scene", editor.model.history);
            tabs._active_index = 0;
            tabs._open_index(0);

            DirAccess.MakeDirRecursiveAbsolute(dir);
            string firstPath = dir.PathJoin("first.tres");
            string secondPath = dir.PathJoin("second.tres");
            string audioPath = dir.PathJoin("composition.tres");
            string wrongPath = dir.PathJoin("material.tres");
            var samples = new Vector2[4410];
            Array.Fill(samples, new Vector2(.1f, -.1f));
            source = KiwiAudioSourceCache.to_wav(samples, 44100);
            var definition = editor.registry.get_definition("audio") ?? throw new InvalidOperationException("Missing audio definition.");
            var clip = editor.model.create_actor(definition, 1.25, new Settings
            {
                ["audio"] = source, ["volume_db"] = -7.0, ["pan"] = .3
            }) ?? throw new InvalidOperationException("Could not create the test actor.");
            string actorId = clip.actor_id;
            Check(tabs.save_current(firstPath) == Error.Ok, "Scene saves its stable identity");
            string sceneId = tabs.documents[0]["id"].AsString();
            string uid = tabs.documents[0]["persistent_id"].AsString();
            var actor = editor.model.actor_for_id(actorId) ?? throw new InvalidOperationException("Missing source actor.");
            Check(tabs.open_audio_actor(actor), "Edit Audio opens the actor source");
            var session = audio.session;
            Check(session.document.scene_binding["actor_id"].AsString() == actorId
                && session.document.scene_binding["scene_uid"].AsString() == uid, "Composition binds to the exact scene and actor");
            audio.document_path = audioPath;
            var saving = audio.save();
            if (saving.VariantType == Variant.Type.Signal)
            {
                var signal = saving.AsSignal();
                await ToSignal(signal.Owner, signal.Name);
            }
            Check(FileAccess.FileExists(audioPath) && !session.dirty, "Associated editable composition saves separately");

            using var material = new StandardMaterial3D();
            Check(ResourceSaver.Save(material, wrongPath) == Error.Ok, "Unrelated resource fixture saves");
            byte[] originalBytes = FileAccess.GetFileAsBytes(wrongPath);
            string savePath = audio.document_path;
            audio.open_source(wrongPath);
            Check(audio.session == session && audio.document_path == savePath, "Invalid composition preserves the active session and save destination");
            int count = tabs.documents.Count;
            Check(!tabs.open_audio(wrongPath) && tabs.documents.Count == count, "Invalid composition creates no blank tab");
            var invalid = KiwiAudioDocument.from_source(default);
            invalid.version = 999;
            audio.open_source(invalid);
            Check(audio.session == session && audio.document_path == savePath, "Unsupported version preserves the active composition");
            Check(FileAccess.GetFileAsBytes(wrongPath).SequenceEqual(originalBytes), "Failed opens preserve unrelated resource bytes");
            foreach (var dialog in audio.GetChildren().OfType<AcceptDialog>())
                dialog.QueueFree();

            tabs._audio_to_scene(source, "Updated render");
            var updated = editor.model.actor_for_id(actorId);
            Check(updated != null && Mathf.IsEqualApprox(updated.values["volume_db"].AsDouble(), -7)
                && Mathf.IsEqualApprox(updated.values["pan"].AsDouble(), .3), "Scene return preserves actor identity and mix settings");
            Check(updated != null && Absolute(updated.values["audio_workspace_document"].AsString()) == Absolute(audioPath),
                "Scene actor links back to the saved editable composition");
            Check(tabs.save_current(secondPath) == Error.Ok, "Scene Save As succeeds");
            Check(ScenePath(session) == Absolute(secondPath) && session.dirty, "Save As updates the association and marks the composition dirty");
            session.undo();
            Check(ScenePath(session) == Absolute(firstPath), "Scene association relocation can be undone");
            session.redo();
            Check(ScenePath(session) == Absolute(secondPath), "Scene association relocation can be redone");
            Check(KiwiAudioWorkspace.save_document(session.document.snapshot(), audioPath) == Error.Ok, "Updated association saves explicitly");
            var reopened = ResourceLoader.Load<KiwiAudioDocument>(audioPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reopened != null && GD.VarToStr(reopened.scene_binding) == GD.VarToStr(session.document.scene_binding),
                "Audio reopens with its exact scene association");
            Check(tabs.open_scene(firstPath), "The original scene can open beside the Save As copy");
            Check(tabs._scene_index_for_association(session.document.scene_binding) == tabs._audio_scene_index_for_id(sceneId),
                "Saved path distinguishes scenes sharing a persistent identity");
            tabs.close_scene(tabs._audio_scene_index_for_id(sceneId), true);
            Check(tabs._scene_index_for_association(session.document.scene_binding) < 0, "Closed destination cannot resolve to its copy");
            Check(tabs.open_scene(secondPath) && tabs._scene_index_for_association(session.document.scene_binding) >= 0,
                "Reopening the destination restores the durable association");
            if (OS.GetName() == "Windows")
                Check(tabs._audio_identity(ProjectSettings.GlobalizePath(audioPath).ToUpperInvariant()) == tabs._audio_identity(audioPath),
                    "Windows path case variants identify the same document");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            layout.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            source?.Dispose();
            KiwiAudioRenderer._remove_owned(dir);
            GD.Print($"AUDIO_SCENE_LINKS checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
