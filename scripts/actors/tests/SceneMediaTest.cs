using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using Strings = Godot.Collections.Array<string>;
using Times = Godot.Collections.Array<double>;

public partial class SceneMediaTest : Node
{
    [Export(PropertyHint.Enum, "Live Placement,Timeline Tools,Video Audio Linking,Preview and Recording,Save Formats and Screen")] public int Suite { get; set; }
    private int _checks;
    private int _failures;
    private const string ImagePath = "res://resources/Images/ActorIcons/Image3D.svg";

    public override void _Ready() => Callable.From(Run).CallDeferred();
    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: await LivePlacement(); break;
                case 1: await TimelineTools(); break;
                case 2: await VideoLinks(); break;
                case 3: await PreviewAndRecording(); break;
                case 4: await SaveFormatsAndScreen(); break;
                default: throw new InvalidOperationException("Unknown media fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await Frames();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"SCENE_MEDIA suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Frames(int count = 1)
    {
        for (int frame = 0; frame < count; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<Variant> Result(Variant value)
    {
        if (value.VariantType != Variant.Type.Signal) return value;
        var signal = value.AsSignal();
        var args = await ToSignal(signal.Owner, signal.Name);
        return args.Length == 1 ? args[0] : default;
    }

    private static bool CloseTo(double left, double right) => Math.Abs(left - right) < 0.0001;
    private static AudioStreamWav Silence() => new() { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 44100, Data = new byte[176400] };
    private static string Kind(ActorTimeline model) => model.selected_actor()?.type_id.ToString() ?? "";

    private async Task Choose3D(ActorTimelineEditor editor)
    {
        if (DisplayServer.GetName() == "headless") return;
        await Frames();
        var chooser = editor.GetChildren().OfType<ActorDimensionDialog>().LastOrDefault();
        Check(chooser != null, "Dropping an image opens a dimension choice");
        var button = chooser?.FindChild("Choose3D", owned: false) as Button;
        Check(button != null, "The chooser offers a 3D actor");
        button?.EmitSignal(BaseButton.SignalName.Pressed);
        await Frames();
    }

    private async Task LivePlacement()
    {
        var editor = new ActorTimelineEditor { Size = new Vector2(1000, 300) };
        AddChild(editor);
        try
        {
            await Frames(2);
            var canvas = editor.canvas!;
            canvas.snap_enabled = false;
            canvas.magnet_enabled = true;
            canvas.playhead = 6.25;
            var paths = new[] { ProjectSettings.GlobalizePath(ImagePath) };
            Vector2 position = new((float)(ActorTimelineCanvas.label_width() + 6.2 * canvas.pixels_per_second), 70);
            Check(canvas.preview_assets(position, paths), "Dragging a file creates a placement preview");
            Check(canvas._asset_previews.Count == 1 && CloseTo(canvas._asset_previews[0]["start"].AsDouble(), 6.25),
                "Placement preview snaps to the playhead");
            Check(editor.model.clips.Count == 0 && !editor.model.history.HasUndo(), "A preview makes no actor or history entry");
            position.X += 130;
            canvas.preview_assets(position, paths);
            Check(canvas._asset_previews[0]["start"].AsDouble() > 8, "Preview follows the pointer");
            canvas.preview_assets(new Vector2(-10, 70), paths);
            Check(canvas._asset_previews.Count == 0 && editor.model.clips.Count == 0, "Leaving the timeline cancels placement");
            canvas._Notification((int)Control.NotificationDragEnd);
            Check(canvas._asset_paths.Length == 0, "Releasing off the timeline clears drag data");
            canvas._DropData(position, new Settings { ["paths"] = paths });
            await Choose3D(editor);
            Check(editor.model.clips.Count == 1 && Kind(editor.model) == "image_3d", "Dropping creates the previewed actor");
            editor.undo();
            Check(editor.model.clips.Count == 0, "File placement undoes");

            editor.audio_recorder!.Free();
            using var wav = Silence();
            var recorder = new PlacementTestAudioRecorder { output = wav };
            editor.AddChild(recorder);
            editor.audio_recorder = recorder;
            canvas.playhead = 3.4;
            await Result(editor.toggle_recording());
            Check(recorder.recording && editor.playing, "Recording starts capture transport");
            Check(canvas.recording_preview.Count > 0, "Capture displays a temporary audio actor");
            editor._Process(0.5);
            Check(CloseTo(canvas.playhead, 3.9) && CloseTo(canvas.recording_preview["duration"].AsDouble(), 0.5), "Playhead moves ahead of the growing recording");
            Check(canvas.recording_peaks.Length == 3, "The live waveform displays captured peaks");
            Check(editor.model.clips.Count == 0, "Recording stays temporary while capture is running");
            await Result(editor.toggle_recording());
            Check(!editor.playing && canvas.recording_preview.Count == 0, "Stopping clears transport and temporary clip");
            Check(editor.model.clips.Count == 1 && CloseTo(editor.model.selected_clip()!.start_time, 3.4), "Stop inserts audio at the original capture time");
            editor.undo();
            Check(editor.model.clips.Count == 0, "Recording placement undoes");
            editor.redo();
            editor.timing_dialog!.PopupCentered(new Vector2I(380, 108));
            await Frames();
            Check(editor.start_input!.Size.Y < 50 && editor.end_input!.Size.Y < 50, "Timing fields stay compact");
            editor.timing_dialog.Hide();
            var settings = new RecordingOptionsButton();
            AddChild(settings);
            settings.open_settings();
            Check(settings.device != null && settings.popup?.Visible == true, "Recording options expose microphone preferences");
            settings.QueueFree();
        }
        finally
        {
            editor.model.history.ClearHistory();
            editor.QueueFree();
            await Frames();
        }
    }

    private async Task TimelineTools()
    {
        var editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
        AddChild(editor);
        editor.Size = new Vector2(1000, 280);
        string root = ProjectSettings.GlobalizePath($"user://timeline_media_{ActorData.new_id()}");
        string projectFile = root.PathJoin(".proj/Project.tres"), environmentPath = root.PathJoin("Environment.tres");
        string meshPath = root.PathJoin("Mesh.tres"), nativePath = root.PathJoin("NativeEnvironment.tres");
        string audioPath = root.PathJoin("Audio.wav"), imagePath = root.PathJoin("Image.svg");
        var originalProject = StaticData.get_loaded_project();
        using var project = Project.create("Timeline media fixture");
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(projectFile.GetBaseDir());
            if (ResourceSaver.Save(project, projectFile) != Error.Ok) throw new InvalidOperationException("Could not save the isolated media project.");
            project.TakeOverPath(projectFile);
            StaticData.set_loaded_project(project);
            System.IO.File.Copy(ProjectSettings.GlobalizePath(ImagePath), imagePath);
            await Frames();
            var play = editor.play_button!;
            var time = editor.time_label!;
            Check(time.GetParent() == play.GetParent() && time.GetIndex() == play.GetIndex() + 1, "Playhead time sits next to Play");
            Check(editor.timing_dialog!.IsAncestorOf(editor.start_input!), "Clip timing belongs in its context dialog");
            Check(editor.keyframes_button!.GetParent() != play.GetParent(), "Keyframe view switch sits outside the tool strip");
            Check(ProjectSettings.GetSetting("audio/driver/enable_input").AsBool(), "Microphone input is enabled");
            if (DisplayServer.GetName() == "headless")
            {
                var error = await Result(editor.audio_recorder!.start());
                Check(error.AsString().Length > 0 && !editor.audio_recorder.recording, "Headless capture reports an error and stays stopped");
            }
            using var wav = Silence();
            editor._record_start = 2;
            var clip = editor._create_recording(wav);
            Check(clip != null && CloseTo(clip.duration, 2) && clip.start_time == 2, "Recording creates source-length audio at the capture cursor");
            if (clip == null) return;
            var model = editor.model;
            Check(model.selected_actor()!.get_value("audio").AsGodotObject() is AudioStreamWav, "Recording is embedded and saveable");
            editor.undo();
            Check(model.clips.Count == 0, "Recording creation undoes");
            editor.redo();
            Check(model.selected_clip() == clip, "Redo restores the recording identity");
            var actor = model.selected_actor()!;
            var canvas = editor.canvas!;
            canvas.magnet_enabled = true;
            canvas.snap_enabled = false;
            canvas.playhead = 8.35;
            Check(CloseTo(canvas.snapped_playhead(4.05), 4), "Playhead snaps to an actor edge");
            Check(CloseTo(canvas.snapped_playhead(4.05, true), 4.05), "Shift bypasses playhead snapping");
            Check(CloseTo(canvas.magnetic_delta(8.3, new Times { 0 }, new Strings { clip.id }), 8.35), "Actors snap to the playhead");
            model.playhead_time = 2.5;
            model.add_keyframe(actor, new[] { "volume_db" }, "Volume", -6.0);
            Check(CloseTo(canvas.snapped_playhead(2.55, false, true), 2.5), "The keyframe ruler snaps to displayed keys");
            canvas.playhead = 8.35;
            string keyId = actor.animation_tracks[0].keys[0].id;
            Check(CloseTo(canvas.magnetic_delta(5.8, new Times { 2.5 }, new Strings(), new Strings { keyId }, true), 5.85), "Keys snap to the playhead");
            Vector2 point = canvas.fade_handle(0, true);
            Vector2 global = canvas.GlobalPosition + point;
            using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = point, GlobalPosition = global };
            canvas._GuiInput(down);
            Check(canvas._fade_actor == actor, "Audio fade handle starts a gesture");
            Vector2 target = global + new Vector2((float)canvas.pixels_per_second, 0);
            using var motion = new InputEventMouseMotion { GlobalPosition = target, Position = target };
            canvas._Input(motion);
            Check(CloseTo(actor.get_value("fade_in").AsDouble(), 1), "Dragging the handle previews the fade value");
            using var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left };
            canvas._Input(release);
            Check(CloseTo(ActorAudio.fade_gain(actor, clip, 2.5), 0.5), "Fade changes playback gain");
            editor.undo();
            Check(actor.get_value("fade_in").AsDouble() == 0, "Fade gesture undoes");
            editor.redo();
            Check(actor.get_value("fade_in").AsDouble() == 1, "Fade gesture redoes");

            using var environment = editor.registry.get_object_definition("environment")!.create_object();
            environment.set_value("background_mode", 2);
            using var box = new BoxMesh();
            using var native = new Godot.Environment { AmbientLightEnergy = 2.5f, BackgroundColor = Colors.Red };
            Check(wav.SaveToWav(audioPath) == Error.Ok && ResourceSaver.Save(environment, environmentPath) == Error.Ok &&
                ResourceSaver.Save(box, meshPath) == Error.Ok && ResourceSaver.Save(native, nativePath) == Error.Ok, "Media fixtures save");
            static string FileType(string path) => ActorFileImport.type_for_path(ProjectSettings.GlobalizePath(path)).ToString();
            Check(FileType(imagePath) == "image_3d", "Image maps to an image actor");
            Check(FileType(meshPath) == "basic_mesh", "Mesh maps to a mesh actor");
            Check(FileType(environmentPath) == "world_environment" && FileType(nativePath) == "world_environment",
                "Both native and authored environments map to environment actors");
            Check(FileType(audioPath) == "audio", "Audio maps to an audio actor");
            using var imported = ActorFileImport.environment_from_native(native, editor.registry);
            Check(imported.get_value("ambient_energy").AsSingle() == 2.5f && imported.get_value("background_color").AsColor() == Colors.Red,
                "Environment conversion preserves settings");
            using var preview = new Godot.Environment();
            var runtime = GD.Load<PackedScene>("res://scripts/actors/examples/basic_actor.tscn").Instantiate<BasicActorRuntime>();
            runtime._configure_environment(preview, environment);
            Check(preview.BackgroundMode == Godot.Environment.BGMode.Sky && preview.Sky?.SkyMaterial is ProceduralSkyMaterial,
                "Actor and thumbnail use the procedural environment configuration");
            runtime.Free();

            int before = model.clips.Count;
            var payload = new Settings { ["type"] = "project_files", ["paths"] = new[] { ProjectSettings.GlobalizePath(environmentPath) } };
            Check(canvas._CanDropData(new Vector2(300, 70), payload), "Timeline accepts an environment drag");
            canvas._DropData(new Vector2(300, 70), payload);
            Check(model.clips.Count == before + 1 && Kind(model) == "world_environment", "Dropping an environment creates its actor");
            editor.undo();
            Check(model.clips.Count == before, "File drop undoes");
            var image = Result(editor._create_dropped_actors(new[] { imagePath }, 10, 1));
            await Choose3D(editor);
            await image;
            Check(Kind(model) == "image_3d", "Image drop creates an image actor");
            var beforeMesh = model.actors.Select(candidate => candidate.id).ToHashSet(StringComparer.Ordinal);
            await Result(editor._create_dropped_actors(new[] { ProjectSettings.GlobalizePath(meshPath) }, 10, 2));
            var selectedMesh = model.selected_actor();
            Check(selectedMesh?.type_id.ToString() == "basic_mesh" || (selectedMesh != null && !beforeMesh.Contains(selectedMesh.id) &&
                model.actors.Any(candidate => !beforeMesh.Contains(candidate.id) && candidate.parent_id == selectedMesh.id &&
                    candidate.type_id.ToString() == "basic_mesh")),
                "Mesh drop creates native mesh geometry, including under an imported model root");
            await Result(editor._create_dropped_actors(new[] { ProjectSettings.GlobalizePath(audioPath) }, 10, 3));
            Check(Kind(model) == "audio" && model.selected_clip()?.duration == 2, "Audio drop creates its source-length clip");
            editor._show_context_menu(new Vector2(30, 30), true, 10, 2);
            Check(editor.context_menu!.GetItemIndex(ActorTimelineEditor.menu_timing()) >= 0, "Actor menu exposes clip timing");
            editor.context_menu.Hide();
        }
        finally
        {
            editor.model.history.ClearHistory();
            editor.QueueFree();
            await Frames();
            StaticData.set_loaded_project(originalProject);
            foreach (string path in new[] { environmentPath, meshPath, nativePath, audioPath, imagePath, projectFile })
                DirAccess.RemoveAbsolute(path);
        }
    }
}
