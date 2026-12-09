using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ArchitectureIntegrationTest : Node
{
    [Export(PropertyHint.Enum, "Scene,Linked Modules,Collision")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(int frames = 5)
    {
        for (int frame = 0; frame < frames; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<bool> Saved(Variant result)
    {
        if (result.VariantType == Variant.Type.Signal)
        {
            var signal = result.AsSignal();
            var args = await ToSignal(signal.Owner, signal.Name);
            if (args.Length != 1) return false;
            result = args[0];
        }
        return result.VariantType == Variant.Type.Int && result.AsInt32() == (int)Error.Ok;
    }

    private async void Run()
    {
        Node? main = null;
        ActorSceneTabs? tabs = null;
        Project? project = null;
        try
        {
            if (Suite == 2) await Collision();
            else
            {
                string folder = ProjectSettings.GlobalizePath($"user://architecture_{ActorData.new_id()}");
                var root = GetTree().Root;
                root.Size = new Vector2I(1440, 950);
                root.GuiEmbedSubwindows = true;
                DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
                project = Project.create("Architecture integration");
                string projectPath = folder.PathJoin(".proj/Project.tres");
                if (ResourceSaver.Save(project, projectPath) != Error.Ok)
                    throw new InvalidOperationException("Could not create an isolated project.");
                project.TakeOverPath(projectPath);
                StaticData.set_loaded_project(project);
                main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
                AddChild(main);
                await Settle(10);
                tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
                if (Suite == 0) await Scene(tabs, folder);
                else if (Suite == 1) await LinkedModules(tabs, folder);
                else throw new InvalidOperationException("Unknown architecture suite.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            if (tabs?.timeline is ActorTimelineEditor editor)
            {
                ((KiwiTimelinePhysics)editor.physics).dispose();
                editor.model.history.ClearHistory();
            }
            main?.QueueFree();
            await Settle(2);
            if (project != null) StaticData.set_loaded_project(null);
            GD.Print($"ARCHITECTURE_INTEGRATION suite={Suite} checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private static string ComponentId(ActorData actor) => actor.get_value("model_component_id", "").AsString();
    private static Settings Hinge(ActorData actor) => actor.get_value("structure_connections", new Settings()).AsGodotDictionary()["hinge"].AsGodotDictionary();

    private static ActorRuntime Runtime(ActorTimelineEditor editor, ActorData actor) =>
        editor._runtime_for_clip(editor.model.clip_for_actor_id(actor.id)!.id)!;

    private static Node3D Content(ActorTimelineEditor editor, ActorData actor) => Runtime(editor, actor).Get("content").As<Node3D>();

    private static Vector3[] Faces(ActorTimelineEditor editor, ActorData actor) =>
        Runtime(editor, actor).FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>()
            .First(node => node.Mesh != null).Mesh.GetFaces();

    private async Task Scene(ActorSceneTabs tabs, string folder)
    {
        tabs.new_model();
        await Settle();
        var workspace = (KiwiModelWorkspace)tabs.model_workspace!;
        var building = BuildingSession.add(workspace.session, Vector3.Zero, 2)!;
        string id = building.id;
        string path = folder.PathJoin("Building.tres");
        Check(await Saved(workspace.save_to(path)), "Complete architecture saves through the Modeling Workspace");

        tabs._model_to_scene(path);
        await Settle();
        int sceneIndex = tabs._active_index;
        var editor = (ActorTimelineEditor)tabs.timeline!;
        var door = editor.model.actors.FirstOrDefault(actor => ComponentId(actor) == id + ":floor0:opening:door0:leaf");
        var wall = editor.model.actors.FirstOrDefault(actor => ComponentId(actor) == id + ":floor0:wall:wall0");
        Check(door != null && wall != null && door.parent_id == wall.id, "To Scene preserves door actors and wall parenting");
        if (door == null || wall == null) return;
        Check(Hinge(door)["target"].AsString() == wall.id, "Scene conversion remaps the hinge to the actual wall actor");
        var original = Faces(editor, wall);
        var wallPose = Content(editor, wall).Transform;
        var doorPosition = door.get_value("position", Vector3.Zero).AsVector3();
        var joint = Hinge(door)["target_pivot"].AsVector3();
        string[] rotation = { "rotation" };
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(door, rotation, "Door rotation", Vector3.Zero);
        editor.model.playhead_time = 1;
        editor.model.add_keyframe(door, rotation, "Door rotation", new Vector3(0, 90, 0));
        async Task Evaluate()
        {
            editor.canvas!.Set("playhead", .5);
            editor._evaluate_runtimes();
            await Settle();
        }

        await Evaluate();
        Check(Math.Abs(Content(editor, door).RotationDegrees.Y - 45) < .05 && Content(editor, wall).Transform.IsEqualApprox(wallPose),
            "Keyframed door rotates about the hinge while the wall stays fixed");

        tabs.open_model(path);
        await Settle();
        var next = BuildingSource.copy(BuildingSession.source(workspace.session.document.component(id))!);
        var opening = next.floors[0]["walls"].AsGodotArray()[0].AsGodotDictionary()["openings"].AsGodotArray()[0].AsGodotDictionary();
        opening["width"] = 1.6;
        opening["t"] = .65;
        next.floors[0]["height"] = 3.5;
        next.floors[1]["elevation"] = 3.5;
        var update = BuildingSession.update(workspace.session, id, next, "Widen linked doorway");
        bool saved = await Saved(workspace.save_to(path));
        tabs._capture_current();
        tabs._open_index(sceneIndex);
        await Settle();
        await Evaluate();
        Check(update["errors"].AsStringArray().Length == 0 && saved && !Faces(editor, wall).SequenceEqual(original),
            "Saving the edited source refreshes actual linked doorway geometry");
        Check(door.animation_track(rotation)?.keys.Count == 2 && Math.Abs(Content(editor, door).RotationDegrees.Y - 45) < .05,
            "Refreshing geometry preserves the authored door keyframes");
        Check(!door.get_value("position", Vector3.Zero).AsVector3().IsEqualApprox(doorPosition) &&
            !Hinge(door)["target_pivot"].AsVector3().IsEqualApprox(joint), "Source opening changes update placement and the joint pivot");
        Check(editor.model.actors.Any(actor => ComponentId(actor) == id + ":floor1" &&
            Mathf.IsEqualApprox(actor.get_value("position", Vector3.Zero).AsVector3().Y, 3.5f)), "Linked floor groups receive source elevation edits");
        string scenePath = folder.PathJoin("Architecture Scene.tres");
        var status = ResourceSaver.Save(editor.capture_scene_data(), scenePath);
        using var reopened = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(status == Error.Ok && reopened != null && reopened.actors.Any(actor => actor.id == door.id &&
            actor.animation_track(rotation)?.keys.Count == 2 && actor.get_value("mesh_path", "").AsString() == path),
            "Scene serialization preserves source links and component keyframes");
    }

    private static Button? Button(Control workspace, string text) =>
        workspace.FindChildren("*", "Button", owned: false).OfType<Button>().FirstOrDefault(button => button.Text == text);

    private async Task LinkedModules(ActorSceneTabs tabs, string folder)
    {
        tabs.new_model();
        await Settle();
        int modelIndex = tabs._active_index;
        var modeling = (KiwiModelWorkspace)tabs.model_workspace!;
        var library = modeling.session;
        string originalId = library.add("Box").id;
        string path = folder.PathJoin("Shared Window.res");
        if (!await Saved(modeling.save_to(path))) throw new InvalidOperationException("Could not save the module source.");
        tabs.new_environment();
        await Settle();
        int environmentIndex = tabs._active_index;
        var workspace = (KiwiEnvironmentWorkspace)tabs.environment_workspace!;
        var environment = workspace.session;
        var room = environment.add_group("Room")!;
        string moduleId = BuildingModules.insert(environment, room.id, path)["id"].AsString();
        var part = environment.document.components.First(item =>
            item.parameters.TryGetValue("_module_bindings", out var bindings) && bindings.AsGodotDictionary().ContainsKey(moduleId));
        string partId = part.id;
        var vertices = part.mesh!.vertices.ToArray();

        environment.selected = new() { moduleId };
        environment.EmitSignal("changed");
        await Settle();
        Check(Button(workspace, "Open source ↗") != null && Button(workspace, "Refresh from source") != null &&
            Button(workspace, "Make unique") != null, "Linked source actions are reachable in the live inspector");

        if (!await Saved(workspace.save_to(folder.PathJoin("Room.res")))) throw new InvalidOperationException("Could not save the owning environment.");
        tabs._capture_current();
        tabs._open_index(modelIndex);
        await Settle();
        library.action("Edit library geometry", Callable.From(() =>
        {
            var mesh = library.document.component(originalId)!.mesh!;
            var points = mesh.vertices;
            points[0].X -= .4f;
            mesh.vertices = points;
        }));
        if (!await Saved(modeling.save_to(path))) throw new InvalidOperationException("Could not update the source model.");
        await Settle();
        Check(!environment.document.component(partId)!.mesh!.vertices.SequenceEqual(vertices) && environment.dirty,
            "Source saves refresh inactive Environment tabs");
        environment.undo();
        Check(environment.document.component(partId)!.mesh!.vertices.SequenceEqual(vertices), "Automatic source refresh is undoable");
        environment.redo();
        tabs._capture_current();
        tabs._open_index(environmentIndex);
        await Settle();
        Check(workspace.session == environment && workspace.session.document.component(partId) != null,
            "Returning to the tab preserves the linked state and history");
        Button(workspace, "Make unique")!.EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        Check(!environment.document.component(moduleId)!.parameters.ContainsKey("architecture_module_source"),
            "Make unique detaches the source while retaining the placed hierarchy");
    }

    private ActorRuntime RuntimeFor(KiwiModelDocument document, string id, ActorDefinition definition)
    {
        var actor = definition.create_actor();
        actor.set_value("mesh_path", document);
        actor.values[new StringName("model_component_id")] = id;
        var runtime = definition.create_runtime(actor)!;
        AddChild(runtime);
        runtime.evaluate_clip(ActorClip.create(actor), 0);
        return runtime;
    }

    private async Task Collision()
    {
        using var source = BuildingSource.rectangular(6, 8, 2);
        source.floors[1]["cuts"] = new GArray { new Rect2(-.6f, -1, 1.2f, 2) };
        var result = BuildingGeometry.generate(source);
        var document = result["document"].As<KiwiModelDocument>();
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("basic_mesh")!;
        var wall = RuntimeFor(document, source.source_id + ":floor0:wall:wall0", definition);
        var slab = RuntimeFor(document, source.source_id + ":floor1:slab", definition);
        using var world = new KiwiPhysicsCollisionWorld();
        var ownedShapes = new List<Shape3D>();
        void AddCollider(string name, GArray shapes)
        {
            foreach (var item in shapes)
            {
                using var entry = item.AsGodotDictionary();
                ownedShapes.Add(entry["shape"].As<Shape3D>());
            }
            world.add_compound(name, shapes, 1, 1);
        }
        try
        {
            using var settings = KiwiPhysicsSettings.defaults();
            using var options = new Settings();
            using var wallGeometry = KiwiPhysicsGeometry.capture(wall, options);
            using var wallCollider = KiwiPhysicsGeometry.collider(wallGeometry, settings);
            using var wallShapes = wallCollider["compound"].AsGodotArray();
            Check(wallShapes.Count > 1, "Architecture collision uses real compound shapes");
            AddCollider("wall", wallShapes);
            world.place("wall", Transform3D.Identity);
            Settings Sweep(Vector3 from, Vector3 to, double radius = .12) =>
                world.point_motion("probe", from, to, radius, 1, 1, new GArray());
            bool Hit(Settings sweep) => sweep["hits"].AsGodotArray().Count > 0;
            var through = Sweep(new Vector3(3, 1, -1), new Vector3(3, 1, 1));
            var blocked = Sweep(new Vector3(1, 1, -1), new Vector3(1, 1, 1));
            Check(!Hit(through) && through["position"].AsVector3().DistanceTo(new Vector3(3, 1, -1)) > 1.9,
                "The collision sweep passes through the door opening");
            Check(Hit(blocked) && blocked["position"].AsVector3().DistanceTo(new Vector3(1, 1, -1)) < 1.1,
                "The adjacent solid wall blocks the sweep");
            var pose = new Transform3D(new Basis(Vector3.Up, .7f), new Vector3(2, 0, 3));
            world.place("wall", pose);
            Check(!Hit(Sweep(pose * new Vector3(3, 1, -1), pose * new Vector3(3, 1, 1))),
                "The compound door opening follows the transformed building");
            using var slabGeometry = KiwiPhysicsGeometry.capture(slab, options);
            using var slabCollider = KiwiPhysicsGeometry.collider(slabGeometry, settings);
            using var slabShapes = slabCollider["compound"].AsGodotArray();
            AddCollider("slab", slabShapes);
            world.place("slab", Transform3D.Identity);
            Check(!Hit(Sweep(new Vector3(0, 1, 0), new Vector3(0, -1, 0), .1)) &&
                Hit(Sweep(new Vector3(2, 1, 0), new Vector3(2, -1, 0), .1)), "Convex floor cells retain actual stairwell shafts");
            using var previousSlab = world.bodies["slab"].AsGodotDictionary();
            Rid previousBody = previousSlab["rid"].AsRid();
            world.add_compound("slab", slabShapes, 1, 1);
            world.place("slab", Transform3D.Identity.Translated(new Vector3(20, 0, 0)));
            Check(!world.owners.ContainsKey(previousBody) &&
                !Hit(Sweep(new Vector3(2, 1, 0), new Vector3(2, -1, 0), .1)),
                "Replacing a collision body removes its old ownership and geometry immediately");
        }
        finally
        {
            world.reset();
            foreach (var shape in ownedShapes) shape.Dispose();
            wall.QueueFree();
            slab.QueueFree();
            await Settle(2);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }
}
