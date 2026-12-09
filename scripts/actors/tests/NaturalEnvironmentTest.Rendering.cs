using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class NaturalEnvironmentTest
{
    private SubViewport WorldView(Vector2I size, Color color, float ambient = 1)
    {
        var view = new SubViewport { OwnWorld3D = true, Size = size, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        view.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = color,
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White,
                AmbientLightEnergy = ambient
            }
        });
        return view;
    }

    private static void Look(SubViewport view, Vector3 eye, Vector3 target, float orthographicSize = 0)
    {
        var camera = new Camera3D { Position = eye, Current = true };
        if (orthographicSize > 0)
        {
            camera.Projection = Camera3D.ProjectionType.Orthogonal;
            camera.Size = orthographicSize;
        }
        view.AddChild(camera);
        camera.LookAt(target);
    }

    private async Task<Image> Capture(SubViewport view, int frames)
    {
        for (int frame = 0; frame < frames; frame++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return view.GetTexture().GetImage();
    }

    private async Task Wind()
    {
        SubViewport? view = null;
        var workspace = new KiwiModelWorkspace();
        AddChild(workspace);
        try
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var item = workspace.session.add("Plant / Grass", new Settings { ["wind_strength"] = 1.0 });
            string id = item.id;
            var vertices = item.mesh!.vertices.ToArray();
            var material = item.surface_materials[1];
            KiwiNaturalUi.appearance(workspace, id, "season", 2);
            Check(item.mesh.vertices.SequenceEqual(vertices) && item.surface_materials[1] != material,
                "Season changes affect authored material without regenerating vertices");
            workspace.session.undo();
            item = workspace.session.document.component(id)!;
            Check(item.surface_materials[1] == material, "Undo restores the shared material");
            var mesh = item.render_mesh();
            var runtime = mesh.SurfaceGetMaterial(0) as ShaderMaterial;
            Check(runtime?.HasMeta("kiwi_time_uniform") == true && !runtime.Shader.Code.Contains("TIME", StringComparison.Ordinal),
                "Natural wind has a controllable timeline uniform");
            view = WorldView(new Vector2I(300, 300), Colors.Black);
            var node = new MeshInstance3D { Mesh = mesh };
            view.AddChild(node);
            Look(view, new Vector3(0, 1, 3), new Vector3(0, .5f, 0), 1.6f);
            KiwiNaturalRender.time(node, 0);
            if (DisplayServer.GetName() != "headless")
            {
                using var first = await Capture(view, 5);
                KiwiNaturalRender.time(node, 2);
                using var moved = await Capture(view, 3);
                KiwiNaturalRender.time(node, 0);
                using var replay = await Capture(view, 3);
                Check(!first.GetData().SequenceEqual(moved.GetData()) && first.GetData().SequenceEqual(replay.GetData()),
                    "Wind changes real rendered pixels and rewinds exactly");
            }
        }
        finally
        {
            view?.QueueFree();
            workspace.QueueFree();
            await Frames();
        }
    }

    private async Task TreeShowcase()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Tree pixel checks use a renderer.");
        var view = WorldView(new Vector2I(1100, 650), new Color("182732"), .65f);
        try
        {
            view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, -30, 0), LightEnergy = 2 });
            string[] kinds = { "Tree / Oak", "Tree / Pine", "Tree / Palm", "Tree / Willow", "Tree / Acacia", "Tree / Ancient" };
            for (int i = 0; i < kinds.Length; i++)
            {
                var result = KiwiNaturalGenerator.generate(kinds[i], new Settings());
                var mesh = result["mesh"].As<KiwiModelMesh>().render_mesh(KiwiNaturalGenerator.materials(kinds[i]));
                view.AddChild(new MeshInstance3D { Mesh = mesh, Position = new Vector3((i % 3 - 1) * 10, 0, i / 3 * 11) });
            }
            Look(view, new Vector3(23, 21, 36), new Vector3(0, 3, 5), 33);
            using var frame = await Capture(view, 7);
            var colors = new HashSet<string>();
            int green = 0;
            for (int y = 0; y < frame.GetHeight(); y += 3)
            for (int x = 0; x < frame.GetWidth(); x += 3)
            {
                var pixel = frame.GetPixel(x, y);
                colors.Add(pixel.ToHtml());
                if (pixel.G > pixel.R * 1.15f && pixel.G > pixel.B * 1.1f) green++;
            }
            Check(colors.Count > 200 && green > 100, "Native viewport renders detailed bark and foliage silhouettes");
            frame.SavePng("user://native_tree_showcase.png");
        }
        finally
        {
            view.QueueFree();
            await Frames();
        }
    }

    private async Task CollisionLod()
    {
        using var session = new KiwiModelSession();
        var tree = session.add("Tree / Oak", new Settings { ["levels"] = 1 });
        var native = tree.render_mesh();
        var levels = native.GetMeta("environment_lods", new GArray()).AsGodotArray();
        bool reduced = false;
        for (int surface = 0; surface < levels.Count; surface++)
        {
            var arrays = native.SurfaceGetArrays(surface);
            var indices = arrays[(int)Mesh.ArrayType.Index];
            int original = indices.VariantType == Variant.Type.Nil ?
                arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length : indices.AsInt32Array().Length;
            reduced |= levels[surface].AsGodotDictionary().Values.Any(level => level.AsInt32Array().Length < original);
        }
        Check(reduced, "Natural models publish real reduced-index LOD geometry");
        var wood = native.GetMeta("kiwi_collision_faces").AsVector3Array();
        Check(wood.Length > 0 && wood.Length < native.GetFaces().Length, "Tree collision keeps wood and excludes leaves");
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("basic_mesh")!;
        var actor = definition.create_actor();
        actor.set_value("mesh_path", session.document);
        actor.values[new StringName("model_component_id")] = tree.id;
        var runtime = definition.create_runtime(actor)!;
        AddChild(runtime);
        const string path = "user://promote_natural.res";
        try
        {
            runtime.evaluate_clip(ActorClip.create(actor), 0);
            using var filter = new Settings();
            using var captured = KiwiPhysicsGeometry.capture(runtime, filter);
            Check(captured.TryGetValue("collision_points", out var points) && points.AsVector3Array().Length == wood.Length &&
                captured["points"].AsVector3Array().Length > 0, "Physics captures both the wood-only proxy and real geometry");
            using var settings = KiwiPhysicsSettings.defaults();
            settings["shape"] = 6;
            settings["body_mode"] = 1;
            using var collision = KiwiPhysicsGeometry.collider(captured, settings);
            using var shape = collision["shape"];
            using var collider = shape.AsGodotObject() as ConcavePolygonShape3D;
            Check(collider != null && collider.GetFaces().Length == wood.Length, "Offline collider uses the wood-only triangles");
            if (ResourceSaver.Save(session.document, path) != Error.Ok) throw new InvalidOperationException("Could not save the tree fixture.");
            using var environment = new KiwiEnvironmentSession();
            var terrain = environment.add_terrain()!;
            var document = environment.environment()!;
            using var rules = new KiwiEnvironmentScatter
            {
                terrain_id = terrain.id, palette = new GArray { new Settings { ["source"] = path } }
            };
            var layer = ScatterLayer(document, "Natural scatter", rules);
            var pose = new Transform3D(new Basis(Vector3.Up, .4f), new Vector3(1, 0, 2));
            string error = environment.promote_scatter(layer.id, "stable", new Settings { ["palette"] = 0, ["transform"] = pose });
            Check(error.Length == 0, "A scatter instance promotes to an editable native hierarchy");
            var group = environment.primary()!;
            var copy = environment.document.components[^1];
            string groupId = group.id;
            Check(environment.document.world_transform(group).IsEqualApprox(environment.document.world_transform(layer) * pose) &&
                copy.parent_id == groupId && copy.generator == tree.generator, "Promotion preserves pose, source settings and hierarchy");
            environment.undo();
            var scatter = environment.environment()!.component_settings[layer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
            Check(!scatter.overrides.ContainsKey("stable") && environment.document.component(groupId) == null,
                "Promotion and scatter removal undo as one edit");
            environment.redo();
            Check(environment.document.component(groupId) != null, "Redo restores the same hierarchy");
        }
        finally
        {
            runtime.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task Population()
    {
        using var model = new KiwiModelSession();
        model.add("Plant / Grass", new Settings { ["branches"] = 5 });
        const string path = "user://population_grass.res";
        if (ResourceSaver.Save(model.document, path) != Error.Ok) throw new InvalidOperationException("Could not save the grass fixture.");
        using var document = new KiwiEnvironmentDocument();
        using var terrain = new KiwiEnvironmentTerrain { dimensions = new Vector2(128, 128), amplitude = 0 };
        string terrainId = document.add_terrain(terrain).id;
        using var rules = new KiwiEnvironmentScatter
        {
            terrain_id = terrainId, palette = new GArray { new Settings { ["source"] = path } },
            budget = 20000, density = 2, minimum_distance = .3, region = new Rect2(-64, -64, 128, 128)
        };
        string layer = ScatterLayer(document, "20,000 grass clumps", rules).id;
        var view = WorldView(new Vector2I(400, 300), Colors.Black);
        try
        {
            Look(view, new Vector3(0, 60, 70), Vector3.Zero);
            long memory = (long)OS.GetStaticMemoryUsage();
            var runtime = new KiwiEnvironmentRuntime();
            view.AddChild(runtime);
            ulong started = Time.GetTicksUsec();
            runtime.configure(document);
            double elapsed = (Time.GetTicksUsec() - started) / 1000.0;
            var node = runtime.nodes[layer].As<Node3D>();
            var batches = node.GetChildren().OfType<MultiMeshInstance3D>().ToArray();
            int count = batches.Sum(item => item.Multimesh.InstanceCount);
            Check(count == 20000 && batches.Length == 1, "Twenty thousand grass clumps use one native instance batch");
            Check(node.GetChildCount() == 1, "Decorative populations avoid per-instance nodes and colliders");
            Settings Placements() => node.GetMeta("scatter_result").AsGodotDictionary()["placements"].AsGodotDictionary();
            var placements = Placements().Duplicate(true);
            runtime.sync();
            Check(Placements().RecursiveEqual(placements), "Unchanged sources retain the exact population");
            long delta = (long)OS.GetStaticMemoryUsage() - memory;
            Check(elapsed < 10000 && delta < 300000000, "Population generation and upload stay within the CPU and memory budgets");
            if (DisplayServer.GetName() != "headless")
            {
                using var frame = await Capture(view, 6);
                int primitives = view.GetRenderInfo(Viewport.RenderInfoType.Visible, Viewport.RenderInfo.PrimitivesInFrame);
                Check(primitives > 20000, "Native rendering retains grass silhouettes at distant LOD");
                GD.Print($"Grass population rendered {primitives} primitives");
            }
            GD.Print($"Grass population count={count} batches={batches.Length} ms={elapsed:F2} tracked_bytes={delta}");
        }
        finally
        {
            view.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(path);
        }
    }
}
