using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest : Node
{
    private ActorSceneTabs _tabs = null!;
    private ActorTimelineEditor _editor = null!;
    private Control _workspace = null!;
    private SubViewport _viewport = null!;
    private Node3D _camera = null!;
    private int _checks;
    private int _failures;
    [Export] public bool ParticleWavesOnly { get; set; }
    [Export] public bool ParticleGpuOnly { get; set; }
    [Export] public bool ParticleHistoricalOnly { get; set; }
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private ActorDefinition ActorType(string name) => _editor.registry.get_definition(name)!;
    private ActorObjectDefinition ObjectType(string name) => _editor.registry.get_object_definition(name)!;
    private ActorTimeline Model => _editor.model;
    private Settings Tab => _tabs.documents[_tabs.CurrentTab];

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 2)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Switch(int index)
    {
        _tabs.CurrentTab = index;
        if (_tabs._active_index != index) _tabs._open_index(index);
    }

    private Task<Variant> Resolve(Variant value) => GodotRequest.Resolve(this, value);
    private double Duration() => _editor.Get("video_duration").AsDouble();

    private async void Run()
    {
        GetTree().Root.Size = new Vector2I(1440, 1000);
        GetTree().Root.GuiEmbedSubwindows = true;
        string folder = ProjectSettings.GlobalizePath($"user://scene_workflow_{ActorData.new_id()}");
        string metadata = folder.PathJoin(".proj/Project.tres");
        DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
        using var project = Project.create("Scene workflow");
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        try
        {
            Check(ResourceSaver.Save(project, metadata) == Error.Ok, "An isolated scene workflow project saves");
            project.TakeOverPath(metadata);
            StaticData.set_loaded_project(project);
            AddChild(main);
            await Frames(12);
            _tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
            _editor = (ActorTimelineEditor)_tabs.timeline!;
            _workspace = (Control)main.FindChild("SceneWorkspace", true, false);
            _viewport = _workspace.GetNode<SubViewport>("World/SubViewport");
            _camera = _viewport.GetNode<Node3D>("Freecam");
            var scenes = _workspace.FindChildren("*", "Button", true, false).OfType<ActorSceneMenuButton>().Single();
            Check(scenes.timeline == _editor && scenes.scene_tabs == _tabs && _tabs.shader_workspace is { Visible: false }, "Scene menu and dedicated tabs connect in Main");
            if (ParticleHistoricalOnly)
            {
                await VerifyHistoricalVfx();
            }
            else if (ParticleWavesOnly)
            {
                await VerifyParticleWaves();
                await VerifyPhysicalWave();
            }
            else if (ParticleGpuOnly || OS.GetCmdlineUserArgs().Contains("--particle-gpu"))
            {
                await VerifyParticleForceVolumes();
                await VerifyParticleCollisions2D();
                await VerifyNativeSubEmitters();
                await VerifyLoopingParticleReplay();
            }
            else
            {
                await ShaderTabs(folder);
                Switch(0);
                await Persistence(scenes, folder.PathJoin("Scene.tres"));
                await CameraAndParticles();
                await VerifyParticleWaves();
                await DestinationAndImageTabs(folder);
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            if (main.IsInsideTree()) main.QueueFree();
            else main.Free();
            await Frames(8);
            StaticData.set_loaded_project(null);
            ActorImageGenerator.ClearCaches();
            _tabs = null!;
            _editor = null!;
            _workspace = null!;
            _viewport = null!;
            _camera = null!;
            for (int pass = 0; pass < 3; pass++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Frames(2);
            }
        }
        GD.Print($"SCENE_DATA_WORKFLOW checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Persistence(ActorSceneMenuButton menu, string path)
    {
        var point = ActorType("point_3d");
        _camera.Position = new Vector3(4, 5, 6);
        var head = _camera.GetNode<Node3D>("Head");
        head.Rotation = new Vector3(0.2f, 0.3f, 0);
        double previousDuration = Duration();
        _editor.set_video_duration(2.75);
        _editor.undo();
        Check(Duration() == previousDuration, "Duration edit is undoable");
        _editor.redo();
        Check(Duration() == 2.75, "Duration edit is redoable");
        var parentClip = Model.create_actor(point, 2)!;
        var parent = Model.selected_actor()!;
        parent.display_name = "Saved Parent";
        var child = Model.create_actor(ActorType("text_3d"), 4)!;
        var actor = Model.selected_actor()!;
        actor.parent_id = parent.id;
        var track = new ActorAnimationTrack { path = new[] { "position" } };
        track.keys.Add(new ActorKeyframe { time = 1.25, value = new Vector3(3, 2, 1) });
        actor.animation_tracks.Add(track);
        var canvas = _editor.canvas!;
        canvas.scroll_time = 6.5;
        canvas.scroll_rows = 72;
        canvas.pixels_per_second = 93;
        canvas.row_height = 61;
        canvas.playhead = 8.25;
        _editor.inspector_ui_state.set_scroll(actor.id, 88);
        _editor.inspector_ui_state.set_category_expanded(actor.id, "Transform", false);
        _editor.set_keyframe_view(true);
        Model.SaveMarker("", "Saved cue", 2.75);
        using var captured = _editor.capture_scene_data();
        Check(ResourceSaver.Save(captured, path) == Error.Ok, "Complete editable scene saves as a resource");
        Check(FileOperations.get_type_of_file(path) == FileOperations.scene_file_type() &&
            (await Resolve(FileOperations.get_file_thumbnail(path))).AsGodotObject() is Texture2D, "Filesystem recognizes scene documents and provides a thumbnail");
        using var reopened = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(reopened.actors.Count == 2 && reopened.clips.Count == 2 && reopened.actors[1].parent_id == reopened.actors[0].id,
            "Scene reloads actors, clips and parenting");
        Check(reopened.actors[1].animation_tracks.Count == 1 && reopened.actors[1].animation_tracks[0].keys.Count == 1, "Scene reloads keyframe tracks");
        Check(reopened.markers.Count == 1 && reopened.markers[0].caption == "Saved cue" &&
            reopened.markers[0].time == 2.75 && reopened.markers[0].id == captured.markers[0].id,
            "Scene reloads the timeline marker's stable ID, time and name");
        var state = reopened.timeline_section_states["default"].AsGodotDictionary();
        Check(state["x"].AsDouble() == 6.5 && state["zoom_y"].AsDouble() == 61 && state["zoom_x"].AsDouble() == 93,
            "Scene reloads timeline zoom and scroll");
        Check(reopened.inspector_state!.scroll_for(actor.id) == 88 && !reopened.inspector_state.category_expanded(actor.id, "Transform"),
            "Scene reloads per-actor inspector state");
        _camera.Position = Vector3.Zero;
        head.Rotation = Vector3.Zero;
        _editor.restore_scene_data(reopened);
        Check(Model.FindMarker(reopened.markers[0].id)?.time == 2.75, "Restoring a scene restores its own marker track");
        Check(Model.actors.Count == 2 && Model.selected_id == child.id && _editor.keyframe_view!.Visible && Duration() == captured.video_duration,
            "Editor restores selection, keyframe workspace and duration");
        Check(_camera.Position.IsEqualApprox(new Vector3(4, 5, 6)) && Mathf.IsEqualApprox(head.Rotation.Y, 0.3f),
            "Scene restores main viewport camera position and rotation");
        Check(_tabs.save_current(path) == Error.Ok && _tabs.current_scene_path() == path, "Active scene acquires its saved filename");
        menu._save();
        await Frames();
        Check(_tabs.current_scene_path() == path && !menu.GetChildren().OfType<ActorProjectResourceSaveDialog>().Any(dialog => dialog.Visible),
            "Existing scene saves directly");
        using var instances = new ActorTimeline();
        Check(instances.instantiate_scene(reopened, point, double.NaN, 0, "Invalid") == null &&
              instances.instantiate_scene(reopened, point, double.PositiveInfinity, 0, "Invalid") == null &&
              instances.instantiate_scene(reopened, point, double.MaxValue, 0, "Invalid") == null &&
              instances.actors.Count == 0,
            "Scene and model instancing rejects non-finite placement times without changing the timeline");
        var instance = instances.instantiate_scene(reopened, point, 10, 0, "Nested Scene")!;
        double start = reopened.clips.Min(clip => clip.start_time);
        double end = reopened.clips.Max(clip => clip.start_time + clip.duration);
        var container = instances.actors[0];
        Check(instances.actors.Count == 3 && instance.duration == end - start &&
            !container.show_timeline_children && container.link_timeline_children, "Instance point spans the source and hides linked children by default");
        Check(instances.actors[1].parent_id == container.id && instances.actors[2].parent_id == instances.actors[1].id &&
            instances.actors[2].animation_tracks.Count == 1, "Instance preserves remapped parents and keys");
        instances.undo();
        Check(instances.actors.Count == 0, "Scene instantiation undoes as one action");
        instances.redo();
        Check(instances.actors.Count == 3, "Scene instantiation redoes as one action");
        double childStart = instances.clips[2].start_time;
        instances.move_clip(instance.id, instance.start_time + 2);
        Check(Math.Abs(instances.clips[2].start_time - childStart - 2) < 1e-6,
            "Moving a linked scene moves grandchildren with independent child links");
        instances.undo();
        Check(Math.Abs(instances.clips[2].start_time - childStart) < 1e-6,
            "Undo restores every clip in the moved scene");
        using var multi = (ActorSceneData)reopened.Duplicate(true);
        multi.sections.Add(new ActorSection { id = "other", display_name = "Section Two" });
        multi.actors[1].section_id = "other";
        multi.actors[1].parent_id = "";
        multi.clips[1].layer = multi.clips[0].layer;
        multi.clips[1].start_time = multi.clips[0].start_time;
        using var multiple = new ActorTimeline();
        var multiInstance = multiple.instantiate_scene(multi, point, 0, 0, "Multiple Sections")!;
        Check(multiple.actors.Count == 5 && multiple.actors[1].parent_id == multiple.actors[0].id && multiple.actors[2].parent_id == multiple.actors[0].id,
            "Multiple sections become named point children");
        multiple.move_clip(multiInstance.id, 3);
        Check(multiple.clips[3].layer != multiple.clips[4].layer &&
            multiple.clips[3].start_time == multiple.clips[4].start_time && multiInstance.start_time == 3,
            "Section layers stay distinct and move together when the source clips overlap in time");
        _editor.reset_video_duration();
        Check(!_editor.video_duration_is_custom() && Duration() == Model.clips.Max(clip => clip.start_time + clip.duration),
            "Automatic duration is the right edge of the timeline");
        instances.ReleaseHistory();
        multiple.ReleaseHistory();
    }
}
