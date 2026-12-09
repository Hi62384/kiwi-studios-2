using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ArchitectureAuthoringTest
{
    private async Task Frames(int count = 1)
    {
        for (int frame = 0; frame < count; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Simulation()
    {
        using var source = BuildingSource.rectangular(6, 8, 2);
        source.physics_enabled = true;
        source.stairs.Add(new Settings
        {
            ["id"] = "main", ["from"] = "floor0", ["to"] = "floor1", ["type"] = 0, ["position"] = new Vector2(-1, -2),
            ["width"] = 1.0, ["length"] = 4.0, ["steps"] = 18
        });
        var result = BuildingGeometry.generate(source);
        var document = result["document"].As<KiwiModelDocument>();
        Check(Valid(result), "Physics-ready building with connected stairs has valid geometry");
        const string path = "user://physics_building.res";
        if (ResourceSaver.Save(document, path) != Error.Ok) throw new InvalidOperationException("Building fixture save failed.");
        var editor = new ActorTimelineEditor();
        AddChild(editor);
        var view = new SubViewport { Size = new Vector2I(400, 300) };
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        var controller = (KiwiTimelinePhysics)editor.physics;
        try
        {
            var clip = editor.model.instantiate_model(document, path, 0);
            Check(clip != null, "Physics-ready architecture instantiates through the ordinary scene hierarchy");
            async Task Seek(double time)
            {
                editor.canvas!.playhead = time;
                editor._evaluate_runtimes();
                ulong deadline = Time.GetTicksMsec() + 20000;
                while (controller.pending && Time.GetTicksMsec() < deadline)
                {
                    await Frames();
                    editor._evaluate_runtimes();
                }
                if (controller.pending) throw new TimeoutException("Building physics seek timed out.");
            }

            await Seek(0);
            var collision = (KiwiPhysicsCollisionWorld)controller.world;
            int compounds = editor.model.actors.Count(actor => collision.bodies.TryGetValue(actor.id, out var value) &&
                value.AsGodotDictionary().ContainsKey("compound"));
            int containers = editor.model.actors.Count(actor => actor.type_id == new StringName("point_3d") &&
                controller.prototypes.ContainsKey(actor.id));
            Check(compounds > 5 && containers == 0, "Timeline uses real compound bodies and excludes empty hierarchy containers");
            await Seek(.5);
            var poses = controller.display_states.ToDictionary(entry => entry.Key.AsString(),
                entry => entry.Value.AsGodotDictionary()["pose"].AsTransform3D());
            Check(poses.Count > 0 && poses.All(entry => entry.Value.Origin.IsFinite() && entry.Value.Basis.IsFinite() &&
                entry.Value.Origin.DistanceTo(controller.animated_world(entry.Key, .5).Origin) < .4),
                "Supported architecture remains finite and close to the authored assembly");
            await Seek(0);
            await Seek(.5);
            Check(poses.All(entry => controller.display_states[entry.Key].AsGodotDictionary()["pose"].AsTransform3D().IsEqualApprox(entry.Value)),
                "Compound simulation rewinds deterministically");
        }
        finally
        {
            controller.dispose();
            editor.model.history.ClearHistory();
            editor.QueueFree();
            view.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private void Finishes()
    {
        using var session = new KiwiModelSession();
        var root = BuildingSession.add(session)!;
        string id = root.id;
        var authored = BuildingLayout.generate(Source(root), 3)["source"].As<BuildingSource>();
        BuildingSession.update(session, id, authored);
        var outside = new StandardMaterial3D { AlbedoColor = Colors.Red };
        var inside = new StandardMaterial3D { AlbedoColor = Colors.Blue };
        var floor = new StandardMaterial3D { AlbedoColor = Colors.Green };
        var ceiling = new StandardMaterial3D { AlbedoColor = Colors.Yellow };
        KiwiModelComponent Part(string suffix) => session.document.component(id + ":floor0:" + suffix)!;
        KiwiModelComponent WallPart() => Part("wall:wall0");
        var mesh = WallPart().mesh!;
        foreach (var (slot, material) in new[] { (0, outside), (5, inside), (1, floor), (6, ceiling) })
            BuildingSession.set_material(session, id, slot, material);
        var wall = WallPart();
        var slots = wall.mesh!.materials;
        var faces = Enumerable.Range(0, wall.mesh.faces.Count);
        Check(faces.Any(face => wall.mesh.normal(face).Z > .9f && wall.surface_materials[slots[face]] == inside) &&
            faces.Any(face => wall.mesh.normal(face).Z < -.9f && wall.surface_materials[slots[face]] == outside),
            "Interior and exterior walls have independent native materials");
        Check(wall.mesh == mesh, "Changing finishes preserves the authored mesh object");
        var partition = Part("wall:layout:doorwall0");
        Check(partition != null && partition.surface_materials[0] == inside, "Interior partitions use the interior finish");
        Check(Part("slab").surface_materials[0] == floor && Part("ceiling").surface_materials[0] == ceiling,
            "Floors and ceilings have independent finishes");
        session.undo();
        Check(Part("ceiling").surface_materials[0] != ceiling && Part("slab").surface_materials[0] == floor,
            "Undo leaves independent surface finishes intact");
        session.redo();
        wall = WallPart();
        using var native = wall.render_mesh();
        Check(native.GetSurfaceCount() == 2 && native.SurfaceGetMaterial(0) == outside && native.SurfaceGetMaterial(1) == inside,
            "Native render surfaces carry both finishes");
        var uv = wall.mesh!.uv[0];
        uv[0] += Vector2.One * .1f;
        wall.mesh.uv[0] = uv;
        var before = wall.mesh.uv.Select(face => face.ToArray()).ToArray();
        using var next = BuildingSource.copy(Source(session.document.component(id)!));
        next.roof_pitch = 44;
        var result = BuildingSession.update(session, id, next);
        Check(Valid(result) && WallPart().mesh!.uv.Count == before.Length && WallPart().mesh!.uv.Zip(before)
            .All(pair => pair.First.SequenceEqual(pair.Second)), "Manual UV changes survive procedural source changes");
        const string path = "user://architecture_finishes.res";
        try
        {
            var saved = ResourceSaver.Save(session.document, path);
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var retained = loaded?.component(wall.id)?.surface_materials[1] as BaseMaterial3D;
            Check(saved == Error.Ok && loaded != null && loaded.validate().Length == 0 && retained?.AlbedoColor == Colors.Blue,
                "Independent surface slots and UVs survive save and reopen");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task ModuleRuntime()
    {
        using var library = new KiwiModelSession();
        var box = library.add("Box");
        const string source = "user://runtime_library.res";
        const string environmentPath = "user://runtime_linked_environment.res";
        void SaveSource()
        {
            if (ResourceSaver.Save(library.document, source) != Error.Ok) throw new InvalidOperationException("Module fixture save failed.");
            KiwiModelSourceLink.invalidate(source);
        }
        SaveSource();
        EnvironmentActorRuntime? runtime = null;
        EnvironmentActorRuntime? fallback = null;
        using var environment = new KiwiEnvironmentSession();
        using var registry = new ActorRegistry();
        try
        {
            var room = environment.add_group("Building room")!;
            string first = BuildingModules.insert(environment, room.id, source)["id"].AsString();
            environment.selected = new() { first };
            environment.duplicate_selected();
            string duplicated = environment.selected[0];
            if (ResourceSaver.Save(environment.document, environmentPath) != Error.Ok)
                throw new InvalidOperationException("Owning environment fixture save failed.");
            var vertices = box.mesh!.vertices.ToArray();
            vertices[0].X -= .4f;
            box.mesh.vertices = vertices;
            SaveSource();
            KiwiEnvironmentAssets.invalidate(source);
            string error = ModuleLinks.refresh_changed(environment, source);
            var parts = environment.document.components.Where(item =>
                item.parameters.TryGetValue("_module_bindings", out var raw) &&
                (raw.AsGodotDictionary().ContainsKey(first) || raw.AsGodotDictionary().ContainsKey(duplicated))).ToArray();
            Check(error.Length == 0 && parts.Length == 2 && parts.All(item => item.mesh!.vertices.SequenceEqual(vertices)),
                "Duplicated linked instances remap their bindings and refresh independently");

            BasicActors.register_all(registry);
            var definition = registry.get_definition("environment_asset")!;
            var actor = definition.create_actor();
            actor.set_value("environment_path", environmentPath);
            EnvironmentActorRuntime CreateRuntime()
            {
                var result = (EnvironmentActorRuntime)definition.create_runtime(actor)!;
                AddChild(result);
                result.evaluate_clip(ActorClip.create(actor), 0);
                return result;
            }
            int Links(EnvironmentActorRuntime input) =>
                input.source_document!.components.Count(item => item.mesh?.vertices.SequenceEqual(vertices) == true);
            runtime = CreateRuntime();
            Check(Links(runtime) == 2 && runtime.source_document!.references_asset(source),
                "Saved environments resolve current linked geometry and preserve dependencies");
            var original = KiwiModelSourceLink.load_resource(source);
            vertices = box.mesh.vertices.ToArray();
            vertices[1].Z += .2f;
            box.mesh.vertices = vertices;
            SaveSource();
            runtime.refresh_saved_model(source);
            Check(Links(runtime) == 2 && runtime.physics_geometry_ready(), "Source refresh updates render geometry and actual scene collision");
            var snapshot = runtime.source_document!.snapshot();
            runtime.QueueFree();
            runtime = null;
            await Frames();
            DirAccess.RemoveAbsolute(source);
            KiwiModelSourceLink.invalidate(source);
            fallback = CreateRuntime();
            Check(fallback.linked_source_warning.Length > 0 && fallback.source_document != null && fallback.physics_geometry_ready(),
                "Missing source reports a warning and retains saved geometry and collision");
            Check(snapshot.validate().Length == 0 && original != null, "Runtime link resolution leaves valid source snapshots");
        }
        finally
        {
            runtime?.QueueFree();
            fallback?.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(source);
            DirAccess.RemoveAbsolute(environmentPath);
        }
    }
}
