using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentSceneTest : Node
{
    [Export(PropertyHint.Enum, "Linked Environment,World Tunnel,Workspace")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 5)
    {
        for (int frame = 0; frame < count; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<Variant> Resolve(Variant task)
    {
        if (task.VariantType != Variant.Type.Signal) return task;
        var signal = task.AsSignal();
        var args = await ToSignal(signal.Owner, signal.Name);
        return args.Length == 1 ? args[0] : default;
    }

    private async Task Seek(ActorTimelineEditor editor, double time)
    {
        var physics = (KiwiTimelinePhysics)editor.physics;
        editor.canvas!.playhead = time;
        editor._evaluate_runtimes();
        ulong deadline = Time.GetTicksMsec() + 20000;
        while (physics.pending && Time.GetTicksMsec() < deadline)
        {
            await Frames(1);
            editor._evaluate_runtimes();
        }
        if (physics.pending) throw new TimeoutException("Scene timeline did not finish replaying physics.");
    }

    private async void Run()
    {
        Node? main = null;
        ActorTimelineEditor? editor = null;
        try
        {
            var window = GetTree().Root;
            window.Size = new Vector2I(1500, 950);
            window.GuiEmbedSubwindows = true;
            string folder = ProjectSettings.GlobalizePath($"user://environment_scene_{ActorData.new_id()}");
            DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
            var project = Project.create("Environment scene test");
            string projectPath = folder.PathJoin(".proj/Project.tres");
            if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Could not create isolated test project.");
            project.TakeOverPath(projectPath);
            StaticData.set_loaded_project(project);
            if (Suite == 2)
            {
                await Workspace(folder);
                return;
            }
            main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
            AddChild(main);
            await Frames(12);
            var tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
            editor = (ActorTimelineEditor)tabs.timeline!;
            if (Suite == 1)
            {
                await WorldTunnel(editor, folder);
                return;
            }
            tabs.new_environment();
            await Frames();
            int firstIndex = tabs._active_index;
            var workspace = (KiwiEnvironmentWorkspace)tabs.environment_workspace!;
            var first = workspace.session;
            string id = first.document.components[0].id;
            string file = folder.PathJoin("Landscape.tres");
            async Task<bool> Save()
            {
                var result = await Resolve(workspace.save_to(file));
                return result.VariantType == Variant.Type.Int && result.AsInt32() == (int)Error.Ok;
            }

            Check(await Save() && tabs.documents[firstIndex]["type"].AsString() == "environment", "Environment opens as a normal savable tab");
            first.environment()!.workspace_state["marker"] = "first";
            tabs.new_environment();
            await Frames();
            var second = workspace.session;
            second.regenerate_terrain(second.document.components[0].id, new Settings { ["base_height"] = 2.0 });
            tabs._capture_current();
            tabs._open_index(firstIndex);
            await Frames();
            Check(workspace.session == first && workspace.session != second &&
                ((KiwiEnvironmentTerrain)first.environment()!.terrain(id)!).base_height == 0,
                "Independent Environment tabs retain their own data and undo sessions");

            tabs._environment_to_scene(file);
            await Frames();
            int sceneIndex = tabs._active_index;
            var actor = editor.model.selected_actor()!;
            KiwiEnvironmentRuntime Content()
            {
                var runtime = (EnvironmentActorRuntime)editor._runtime_for_clip(editor.model.clip_for_actor_id(actor.id)!.id)!;
                return (KiwiEnvironmentRuntime)runtime.content!;
            }
            Check(actor.type_id == new StringName("environment_asset") && Content().nodes.ContainsKey(id),
                "To Scene creates a linked actor with actual environment terrain");

            var clip = editor.model.create_actor(editor.registry.get_definition("basic_shape")!, 0,
                new Settings { [new StringName("position")] = new Vector3(0, 3, 0) })!;
            clip.start_time = 0;
            clip.duration = 5;
            clip.layer = 1;
            var cube = editor.model.actor_for_id(clip.actor_id)!;
            cube.values[new StringName("physics")] = new Settings { ["enabled"] = true, ["bounce"] = 0.0, ["friction"] = .8 };
            editor.model.EmitSignal("changed");
            var physics = (KiwiTimelinePhysics)editor.physics;
            double BodyHeight() => physics.display_states.TryGetValue(cube.id, out var state)
                ? state.AsGodotDictionary()["pose"].AsTransform3D().Origin.Y : double.NaN;
            await Seek(editor, 1.5);
            Check(Math.Abs(BodyHeight() - .5) < .15, "Offline rigid-body solver collides with the actual terrain");

            tabs._capture_current();
            tabs._open_index(firstIndex);
            await Frames();
            workspace.session.regenerate_terrain(id, new Settings { ["base_height"] = 1.0 });
            bool saved = await Save();
            tabs._capture_current();
            tabs._open_index(sceneIndex);
            await Frames();
            await Seek(editor, 1.5);
            Check(saved && ((KiwiEnvironmentTerrain)Content().document!.terrain(id)!).base_height == 1,
                "Environment save refreshes the linked actor in place");
            Check(Math.Abs(BodyHeight() - 1.5) < .15, "Terrain refresh rebuilds the existing collision cache");
            await VerifyBakedWeatherShelter(editor,cube,clip,Content());
            await VerifyTimelineWind(editor,actor,cube);
            await AnimatedTerrainScene(editor,folder,Content(),id);
            await VerifyWeatherEmitters(editor,actor);
            int count = tabs.documents.Count;
            tabs._filesystem_resource_opened(file);
            await Frames();
            Check(tabs.documents.Count == count && tabs.documents[tabs._active_index]["type"].AsString() == "environment",
                "Double-clicking an open environment activates the existing tab");
            Check((await Resolve(FileOperations.get_file_thumbnail(file))).AsGodotObject() is Texture2D,
                "Saved environment files display the dedicated preview thumbnail");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            if (editor != null)
            {
                ((KiwiTimelinePhysics)editor.physics).dispose();
                editor.model.history.ClearHistory();
            }
            main?.QueueFree();
            await Frames();
            StaticData.set_loaded_project(null);
            GD.Print($"ENVIRONMENT_SCENE checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
