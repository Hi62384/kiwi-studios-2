using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task DestructionScene(bool materialImpacts)
    {
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { Size = new Vector2I(600, 400), OwnWorld3D = true };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        try
        {
            var floor = Destructible(editor, new Vector3(0, -0.1f, 0), new Vector3(20, 0.2f, 20), false);
            floor.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 1, ["friction"] = 0.8, ["bounce"] = 0.0 };
            if (materialImpacts) await MaterialImpacts(editor);
            else await FractureTimeline(editor, floor);
        }
        finally
        {
            Physics(editor).dispose();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            viewport.QueueFree();
            await PhysicsFrames(3);
        }
    }

    private static ActorData Destructible(ActorTimelineEditor editor, Vector3 position, Vector3 size, bool enabled, int material = -1)
    {
        using var values = new Settings {
            [new StringName("position")] = position, [new StringName("box_size")] = size, [new StringName("destruction_enabled")] = enabled
        };
        if (material >= 0)
        {
            values[new StringName("destruction_mode")] = 1;
            values[new StringName("destruction_material")] = ActorObjectReference.from_object(KiwiDestructionMaterial.preset(material));
        }
        var actor = AddActor(editor, "basic_shape", values);
        editor.model.clip_for_actor_id(actor.id)!.duration = 5;
        return actor;
    }

    private static bool Detached(Settings state) => state.TryGetValue("destruction_detached", out Variant detached) && detached.AsBool();
    private static Settings[] Fragments(Settings state) => state.TryGetValue("destruction_fragments", out Variant pieces)
        ? pieces.AsGodotArray().Select(value => value.AsGodotDictionary()).ToArray() : Array.Empty<Settings>();
    private static Transform3D Pose(Settings state) => state["pose"].AsTransform3D();

    private async Task MaterialImpacts(ActorTimelineEditor editor)
    {
        var physics = Physics(editor);
        var glass = Destructible(editor, new Vector3(-1, 1.2f, 0), Vector3.One * 0.4f, true, 0);
        var metal = Destructible(editor, new Vector3(1, 1.2f, 0), Vector3.One * 0.4f, true, 1);
        foreach (var actor in new[] { glass, metal })
            actor.values["physics"] = new Settings { ["enabled"] = true, ["mass"] = 1.0, ["bounce"] = 0.0 };
        void Changed() => editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        Settings Glass() => State(editor, glass);
        Settings Metal() => State(editor, metal);
        bool Damage(Settings state) => state.TryGetValue("destruction_damage_cells", out Variant value) && value.AsGodotDictionary().Count > 0;
        Changed();
        await PhysicsSeek(editor, 0.8);
        Check(Detached(Glass()) && Fragments(Glass()).Length > 2, $"Real rigid-body impact shatters the glass fixture ({Glass().GetValueOrDefault("destruction_error","")})");
        Check(!Detached(Metal()) && Metal().ContainsKey("destruction_geometry"), "The same drop dents steel");
        Check(Damage(Glass()) && Damage(Metal()), "Collision energy and location drive local material damage");
        var saved = physics._snapshot(new Settings { [glass.id] = Glass() })[glass.id].AsGodotDictionary();
        await PhysicsSeek(editor, 0.1);
        await PhysicsSeek(editor, 0.8);
        Check(Fragments(Glass()).Length>0&&Fragments(saved).Length>0&&Pose(Fragments(Glass())[0]) == Pose(Fragments(saved)[0]) &&
            Glass()["destruction_damage_cells"].AsGodotDictionary().RecursiveEqual(saved["destruction_damage_cells"].AsGodotDictionary()),
            "Damage and fragment samples replay deterministically");
        int generation = physics.generation;
        var material = ActorAnimation.resolve_reference(glass.get_value("destruction_material").As<ActorObjectReference>())!;
        material.set_value("interior", default);
        Changed();
        await PhysicsSeek(editor, 0.8);
        Check(physics.generation == generation, "Interior appearance leaves physical simulation cached");
        material.set_value("strength", 1000.0);
        Changed();
        await PhysicsSeek(editor, 0.8);
        Check(physics.generation > generation && !Detached(Glass()), "Strength changes recompute collision failure");
        var manual = Destructible(editor, new Vector3(5, 2, 0), Vector3.One, true);
        KiwiDestructionDefinition.edit(editor.model, manual, new Settings { ["cut"] = KiwiDestructionDefinition.operation(0, 0.1) });
        await PhysicsSeek(editor, 0.3);
        Check(Detached(State(editor, manual)), "Manual fracture works independently of rigid-body settings");
    }

    private async Task FractureTimeline(ActorTimelineEditor editor, ActorData floor)
    {
        var physics = Physics(editor);
        var world = (KiwiPhysicsCollisionWorld)physics.world;
        var cube = Destructible(editor, new Vector3(0, 2, 0), Vector3.One, true);
        cube.values["physics"] = new Settings { ["enabled"] = true, ["mass"] = 2.0, ["bounce"] = 0.05 };
        Settings Cube() => State(editor, cube);
        KiwiDestructionDefinition.edit(editor.model, cube, new Settings { ["cut"] = KiwiDestructionDefinition.operation(0, 0.3) });
        await PhysicsSeek(editor, 0.2);
        Check(!Detached(Cube()), "The source remains intact before its fracture event");
        await PhysicsSeek(editor, 0.301);
        Check(Detached(Cube()) && Fragments(Cube()).Length == 2, "The authored event creates two identified physical fragments");
        await PhysicsSeek(editor, 1);
        var fragments = Fragments(Cube());
        Check(fragments.Length == 2 && fragments.All(piece => Pose(piece).Origin.Y > 0.1 && world.bodies.ContainsKey(piece["id"])) &&
            Math.Abs(fragments.Sum(piece => piece["mass"].AsDouble()) - 2) < 0.00001 &&
            Pose(fragments[0]).Origin.DistanceTo(Pose(fragments[1]).Origin) > 0.7, "Convex fragments conserve mass, separate and collide with the floor");
        var snapshot = physics._snapshot(new Settings { [cube.id] = Cube() })[cube.id].AsGodotDictionary();
        long steps = physics.steps_taken;
        await PhysicsSeek(editor, 1);
        Check(physics.steps_taken == steps, "Pausing leaves fragment simulation unchanged");
        await PhysicsSeek(editor, 0.1);
        Check(!Detached(Cube()), "Rewind restores unbroken geometry");
        await PhysicsSeek(editor, 1);
        Check(Pose(Fragments(Cube())[0]) == Pose(Fragments(snapshot)[0]), "Replay reconstructs the exact fragment transforms");
        KiwiDestructionDefinition.edit(editor.model, cube, new Settings());
        await PhysicsSeek(editor, 0);
        Check(!Cube().ContainsKey("destruction_geometry"), "Removing the operation restores the original shape");
        editor.model.undo();
        await PhysicsSeek(editor, 1);
        Check(Detached(Cube()), "Destruction edits use normal actor undo");
        Variant baked = physics.bake(editor, cube, 0, 1.1);
        if (baked.VariantType == Variant.Type.Signal)
        {
            var signal = baked.AsSignal();
            baked = (await ToSignal(signal.Owner, signal.Name))[0];
        }
        Check(baked.AsString().Length == 0, "Physics bake stores topology and fragment state");
        await PhysicsSeek(editor, 1);
        Check(Fragments(Cube()).Length == 2, "Baked samples reconstruct fragment topology");
        const string path = "user://destruction_timeline.tres";
        try
        {
            using var scene = editor.capture_scene_data();
            Error saved = ResourceSaver.Save(scene, path);
            using var reopened = ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var stored = reopened.actors.First(item => item.id == cube.id);
            var operations = stored.get_value("destruction_operations").AsGodotDictionary();
            var frames = stored.get_value("physics").AsGodotDictionary()["bake"].AsGodotDictionary()["frames"].AsGodotArray();
            Check(saved == Error.Ok && operations.ContainsKey("cut") && frames.Count > 0 &&
                Fragments(frames[^1].AsGodotDictionary()).Any(piece => piece["mesh"].AsGodotObject() is KiwiModelMesh),
                "The reopened scene retains editable operations and baked mesh topology");
        }
        finally { DirAccess.RemoveAbsolute(path); }

        var panel = Destructible(editor, new Vector3(4, 1, 0), new Vector3(0.2f, 2, 2), true);
        panel.values["physics"] = new Settings { ["enabled"] = true, ["body_mode"] = 1 };
        var carve = KiwiDestructionDefinition.operation(7);
        carve["position"] = Vector3.Zero;
        carve["radius"] = 0.3;
        carve["amount"] = 2.0;
        carve["direction"] = Vector3.Right;
        KiwiDestructionDefinition.edit(editor.model, panel, new Settings { ["hole"] = carve });
        await PhysicsSeek(editor, 0);
        using var exclude = new GArray { floor.id, cube.id };
        var opening = world.point_motion("probe", new Vector3(3, 1, 0), new Vector3(5, 1, 0), 0.04, 1, 1, exclude);
        var outside = world.point_motion("probe", new Vector3(3, 1, 0.7f), new Vector3(5, 1, 0.7f), 0.04, 1, 1, exclude);
        Check(opening["position"].AsVector3().X > 4.8, "Live collision allows movement through the carved opening");
        Check(outside["position"].AsVector3().X < 4.2, "Live collision still blocks the surrounding panel");
    }

    private async Task ArchitectureDestruction()
    {
        using var source = BuildingSource.rectangular(6, 8, 1);
        source.physics_enabled = true;
        using var generated = BuildingGeometry.generate(source);
        var document = generated["document"].As<KiwiModelDocument>();
        const string path = "user://destructible_architecture.res";
        const string scenePath = "user://architecture_destruction_scene.res";
        if (ResourceSaver.Save(document, path) != Error.Ok) throw new InvalidOperationException("Could not save architectural fixture.");
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(400, 300), OwnWorld3D = true };
        AddChild(editor);
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        try
        {
            editor.model.instantiate_model(document, path, 0);
            ActorData? Component(string id) => editor.model.actors.FirstOrDefault(actor => actor.get_value("model_component_id").AsString() == id);
            var wall = Component(source.source_id + ":floor0:wall:wall0");
            var door = Component(source.source_id + ":floor0:opening:door0:leaf");
            Check(wall != null && door != null, "Generated structural components remain individually addressable");
            if (wall == null || door == null) return;
            string identity = wall.id;
            using var connection = door.get_value("structure_connections").AsGodotDictionary().Duplicate(true);
            wall.set_value("destruction_enabled", true);
            wall.set_value("physics", new Settings { ["enabled"] = true, ["gravity"] = 0.0, ["collision"] = false });
            var cut = KiwiDestructionDefinition.operation(0, 0.2);
            cut["position"] = new Vector3(1, 1.2f, 0);
            cut["direction"] = Vector3.Right;
            cut["impulse"] = 0.0;
            KiwiDestructionDefinition.edit(editor.model, wall, new Settings { ["cut"] = cut });
            await PhysicsSeek(editor, 0.1);
            Settings Current() => State(editor, wall);
            Check(!Detached(Current()), "Architecture fracture respects authored time");
            await PhysicsSeek(editor, 0.35);
            var pieces = Fragments(Current());
            Check(pieces.Length >= 2 && pieces.All(piece => piece["mesh"].AsGodotObject() is KiwiModelMesh part &&
                part.vertices.Length > 0 && Pose(piece).Origin.IsFinite()), "Generated wall geometry fractures into actual native meshes");

            var physics = Physics(editor);
            var captured = ((KiwiDestructionBridge)physics.destruction).source(physics, wall.id, Current());
            using var fractured = KiwiDestructionGeometry.evaluate(captured["mesh"].As<KiwiModelMesh>(), new Settings { ["cut"] = cut },
                captured["materials"].AsGodotArray().Count);
            var doorway = new Vector3(3, 1, 0);
            Check(Success(fractured) && Parts(fractured).Length >= 2 && Parts(fractured).All(piece =>
                Enumerable.Range(0, piece.faces.Count).Any(index => piece.normal(index).Dot(doorway - piece.center(index)) > 0.0001)),
                "Fracturing sections preserves the doorway opening");
            Check(wall.id == identity && door.get_value("structure_connections").AsGodotDictionary().RecursiveEqual(connection) &&
                door.parent_id == wall.id, "Fracturing preserves source component identity and hinge metadata");
            var poses = pieces.Select(Pose).ToArray();
            await PhysicsSeek(editor, 0);
            await PhysicsSeek(editor, 0.35);
            var replay = Fragments(Current());
            Check(replay.Length == poses.Length && replay.Zip(poses).All(pair => Pose(pair.First).IsEqualApprox(pair.Second)),
                "Generated architecture fracture rewinds deterministically");

            using var snapshot = editor.capture_scene_data();
            Error saved = ResourceSaver.Save(snapshot, scenePath);
            using var loaded = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            var restored = loaded?.actors.FirstOrDefault(item => item.id == identity);
            Check(saved == Error.Ok && restored != null && restored.get_value("destruction_operations").AsGodotDictionary().ContainsKey("cut") &&
                restored.get_value("mesh_path").AsString() == path, "Scene saves linked architectural source and editable fracture");
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            view.QueueFree();
            await PhysicsFrames(3);
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(scenePath);
        }
    }
}
