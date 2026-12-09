using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    private async Task InstanceStream()
    {
        using var document = new KiwiEnvironmentDocument();
        using var terrain = new KiwiEnvironmentTerrain { dimensions = new Vector2(1024, 128), resolution = 33 };
        var ground = document.add_terrain(terrain);
        ground.visible = false;
        var layer = document.add_group("Streamed objects");
        layer.transform = new Transform3D(Basis.FromScale(new Vector3(1.2f, 1, 1.4f)), new Vector3(10, 0, 5));
        using var model = new KiwiModelDocument();
        var sphere = new KiwiModelComponent
        {
            id = "sphere", mesh = KiwiModelPrimitives.create("Sphere", new Settings { ["segments"] = 16, ["radius"] = 2.0 })
        };
        model.components.Add(sphere);
        using var rules = new KiwiEnvironmentScatter
        {
            terrain_id = ground.id, palette = new GArray { new Settings { ["source"] = model, ["weight"] = 1.0 } },
            region = new Rect2(-500, -50, 1000, 100), use_anchors = true, minimum_distance = .1, budget = 64,
            render_cluster_size = 32, render_distance = 80, stream_instances = true, collisions = true, lod_enabled = true
        };
        for (int index = 0; index < 41; index++)
            rules.anchor_points.Add(new Transform3D(Basis.Identity, new Vector3(-480 + index * 24, 0, 0)));
        document.component_settings[layer.id] = new Settings { ["kind"] = "scatter", ["scatter"] = rules };
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(640, 480) };
        AddChild(view);
        const string path = "user://world_streaming_test.res";
        try
        {
            var camera = new Camera3D { Current = true };
            view.AddChild(camera);
            var runtime = new KiwiEnvironmentRuntime { Position = new Vector3(50, 0, -15) };
            view.AddChild(runtime);
            runtime.configure(document);
            var node = runtime.nodes[layer.id].As<Node3D>();
            var pose = node.GlobalTransform;
            void MoveCamera(float x)
            {
                camera.Position = pose * new Vector3(x, 10, 30);
                camera.LookAt(pose * new Vector3(x, 0, 0));
                runtime._Process(0);
            }
            MoveCamera(-400);
            var stream = node.GetMeta("scatter_stream").AsGodotDictionary();
            string[] Active() => stream["active"].AsGodotDictionary().Keys.Select(key => key.AsString())
                .OrderBy(key => key, StringComparer.Ordinal).ToArray();
            var left = Active();
            var cached = node.GetMeta("scatter_result").AsGodotDictionary();
            long signature = rules.signature();
            int VisibleInstances() => node.FindChildren("*", "MultiMeshInstance3D", owned: false).OfType<MultiMeshInstance3D>()
                .Sum(batch => batch.Multimesh.InstanceCount);
            int count = VisibleInstances();
            Check(stream["packets"].AsGodotDictionary().Count > 20 && count > 0 && count < 41 && runtime.instances == 41,
                "Nearby buffers load while all logical placements remain cached");
            var collision = node.GetNode<MeshInstance3D>("ScatterCollision");
            int faces = collision.Mesh.GetFaces().Length;
            var sphereMesh = sphere.render_mesh();
            Check(faces == sphereMesh.GetFaces().Length * 41 && KiwiPhysicsGeometry.meshes(runtime, new Settings()).Contains(collision),
                "Streaming preserves the full offline collision proxy");
            MoveCamera(400);
            var right = Active();
            Check(right.Length > 0 && !left.Intersect(right).Any() && node.GetMeta("scatter_result").AsGodotDictionary().RecursiveEqual(cached) &&
                rules.signature() == signature, "Moving the camera switches clusters without changing authored placements");
            MoveCamera(-400);
            var returned = Active();
            Check(returned.SequenceEqual(left) && collision.Mesh.GetFaces().Length == faces,
                $"Returning restores the same regional buffers (first={string.Join(",", left)} returned={string.Join(",", returned)})");
            runtime.Hide();
            runtime._Process(0);
            Check(Active().Length == 0, "Hiding an environment releases regional buffers");
            runtime.Show();
            runtime._Process(0);
            Check(Active().Length > 0, "Showing an environment restores nearby buffers");
            rules.stream_instances = false;
            runtime.sync();
            Check(!node.HasMeta("scatter_stream") && VisibleInstances() == 41 &&
                node.GetMeta("scatter_result").AsGodotDictionary().RecursiveEqual(cached), "Disabling streaming uses the same cached population");

            rules.stream_instances = true;
            runtime.sync();
            var saved = ResourceSaver.Save(document, path);
            using var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && restored != null && restored.validate().Length == 0 &&
                restored.component_settings[layer.id].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>().stream_instances,
                "Native saves keep authoring settings independently of transient camera state");
        }
        finally
        {
            view.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task PropLibrary()
    {
        var models = KiwiWorldPropLibrary.names_options().Select(raw => KiwiWorldPropLibrary.model(raw.AsString())).ToArray();
        Check(models.Length == 8 && models.All(model => model.validate().Length == 0 && model.components.Count >= 3),
            "All eight prop assets have editable multi-component geometry");
        var lens = models[1].components[^1].surface_materials[0] as StandardMaterial3D;
        Check(lens?.EmissionEnabled == true && lens.EmissionEnergyMultiplier > 1, "Street fixtures use an emissive lens");
        using var session = new KiwiEnvironmentSession();
        var initial = KiwiWorldSession.add(session, new Vector3(10, 2, 8), true)!;
        string id = initial.id;
        var road = KiwiWorldSession.add_road(Source(initial), new Vector3(-40, .03f, 0), new Vector3(40, .03f, 0));
        var source = (WorldSource)KiwiWorldPropLibrary.add(road, "Park bench");
        source.prop_rules[0]["spacing"] = 10.0;
        var result = (await WorldEdit.Request(session, id, source, "Add roadside props")).AsGodotDictionary();
        string layer = id + ":props:" + source.prop_rules[0]["id"].AsString();
        var rules = session.environment()!.component_settings[layer].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
        var terrain = Terrain(session, rules.terrain_id);
        var generated = rules.generate(terrain);
        var instances = generated["batches"].AsGodotDictionary().Values.SelectMany(batch => batch.AsGodotArray()).ToArray();
        const double sidewalk = 3 + .3 + .14 + .75;
        Check(ErrorsEmpty(result) && generated["count"].AsInt32() > 0 && rules.anchor_height_mode == 2 &&
            instances.All(instance =>
            {
                var point = instance.AsTransform3D().Origin;
                return Math.Abs(Math.Abs(point.Z) - sidewalk) < .001 && Math.Abs(point.Y - .195) < .001;
            }), "Sidewalk props follow the real pavement and curb elevations");
        WorldSource Current() => Source(session.document.component(id)!);
        var graph = KiwiRoadNetwork.graph(Current());
        var filter = Current().prop_rules[0].Duplicate(true);
        filter["road_types"] = new[] { "Highway" };
        Check(KiwiWorldProps._anchors(filter, graph, default)["poses"].AsGodotArray().Count == 0, "Road filters skip incompatible streets");
        using var dirt = Current().copy();
        dirt.roads[0]["type"] = "Dirt Road";
        dirt.roads[0]["sidewalk"] = 0.0;
        Check(KiwiWorldProps._anchors(dirt.prop_rules[0], KiwiRoadNetwork.graph(dirt), default)["poses"].AsGodotArray().Count == 0,
            "Pavement-only props skip unpaved roads");

        using var height = (KiwiEnvironmentScatter)rules.Duplicate(true);
        height.anchor_height_mode = 0;
        var onGround = height.generate(terrain)["batches"].AsGodotDictionary();
        height.anchor_height_mode = 1;
        var offset = height.generate(terrain)["batches"].AsGodotDictionary();
        Check(onGround.Count > 0 && onGround[0].AsGodotArray()[0].AsTransform3D().Origin.Y == 0 &&
            Math.Abs(offset[0].AsGodotArray()[0].AsTransform3D().Origin.Y - .195) < .001, "Anchor modes honor terrain and authored-height offsets");
        height.minimum_distance = 100;
        var limited = height.generate(terrain);
        Check(limited["count"].AsInt32() < limited["requested"].AsInt32() && !HasError(limited) && limited["warning"].AsString().Length > 0,
            "Spacing limits produce a clear placement warning");

        const string path = "user://world_prop_library_test.res";
        try
        {
            var saved = ResourceSaver.Save(session.environment(), path);
            using var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && restored != null && restored.validate().Length == 0 &&
                Source(restored.component(id)!).prop_rules[0]["model"].As<KiwiModelDocument>().components.Count >= 3 &&
                restored.component_settings[layer].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>().anchor_height_mode == 2,
                "Props preserve self-contained geometry, materials and pavement-height settings");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        session.undo();
        Check(Current().prop_rules.Count == 0, "Adding a built-in prop layer is one native undo step");
        session.redo();
        Check(session.document.component(layer) != null, "Redo restores the generated layer and palette");
    }
}
