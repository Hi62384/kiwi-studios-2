using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    private async Task VisualEdits()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, Vector3.Zero, true)!;
        string id = world.id;
        var roadSource = KiwiWorldSession.add_road(Source(world), new Vector3(-60, .03f, 55), new Vector3(60, .03f, 55));
        var forest = (WorldSource)KiwiWorldForests.create(roadSource, Vector3.Zero);
        forest.forests[0]["budget"] = 20;
        var source = (WorldSource)KiwiWorldSettlement.create(forest, Vector3.Zero);
        var settlement = source.settlements[0];
        settlement["radius"] = 18.0;
        settlement["blocks"] = 1;
        settlement["height_max"] = 1;
        await WorldEdit.Request(session, id, source, "Generate mixed world");
        var items = session.document.components;
        string roadId = items.First(item => item.parameters.ContainsKey("world_road")).id;
        string buildingId = items.First(item => item.parameters.ContainsKey("architecture_source")).id;
        string canopy = items.First(item => item.parameters.ContainsKey("world_forest") && item.title == "Canopy").id;
        string details = items.First(item => item.parameters.TryGetValue("road_detail", out var detail) && detail.AsString() == "sidewalks").id;
        KiwiModelComponent Part(string key) => session.document.component(key)!;
        WorldSource Current() => Source(Part(id));
        KiwiEnvironmentScatter Rules() => session.environment()!.component_settings[canopy].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
        BuildingSource Building() => Part(buildingId).parameters["architecture_source"].As<BuildingSource>();
        async Task<Settings> Apply(Action<WorldSource> write)
        {
            var next = Current().copy();
            write(next);
            return (await WorldEdit.Request(session, id, next, "Change world appearance")).AsGodotDictionary();
        }
        bool Visual(Settings result) => ErrorsEmpty(result) && Flag(result, "visual_only");

        var road = Part(roadId);
        var mesh = road.mesh!;
        var prior = road.surface_materials[0];
        var topology = mesh.vertices.ToArray();
        var authored = Rules();
        var replacement = new StandardMaterial3D { AlbedoColor = new Color("332244") };
        var result = await Apply(next => next.road_material = replacement);
        Check(Visual(result) && Part(roadId).mesh == mesh && Part(roadId).mesh!.vertices.SequenceEqual(topology),
            "Road material changes retain installed topology");
        Check(Part(roadId).surface_materials[0] == replacement && Part(details).surface_materials[0] != replacement,
            "Road and sidewalk materials remain independent");

        Building().roof_pitch += 2;
        double pitch = Building().roof_pitch;
        Rules().lod_bias = .7;
        result = await Apply(next => next.render_distance = 80);
        var rules = Rules();
        Check(Visual(result) && rules.render_distance == 80 && rules.lod_bias == .7 && rules.seed == authored.seed &&
            ((GArray)rules.anchor_points).RecursiveEqual((GArray)authored.anchor_points),
            "Distance updates retain generation and independent detail settings");
        Check(Building().roof_pitch == pitch, "Visual changes keep local architecture edits");
        result = await Apply(next => next.render_distance = 1000);
        Check(Visual(result) && Rules().render_distance == 500, "Increasing distance restores the canopy default cap");
        Rules().render_distance = 123;
        result = await Apply(next => next.render_distance = 200);
        Check(Visual(result) && Rules().render_distance == 123, "World changes keep a manual layer distance");
        var manual = new StandardMaterial3D { AlbedoColor = Colors.Coral };
        Part(roadId).surface_materials = new() { manual };
        result = await Apply(next => next.road_material = prior);
        Check(Visual(result) && Part(roadId).surface_materials[0] == manual, "World material edits keep explicit overrides");
        var parent = session.environment()!.add_group("External parent");
        parent.transform = new Transform3D(Basis.Identity, new Vector3(12, 0, 4));
        session.reparent_components(new() { roadId }, parent.id);
        var pose = session.document.world_transform(Part(roadId));
        result = await Apply(next => next.render_distance += 10);
        Check(Visual(result) && Part(roadId).parent_id == parent.id && session.document.world_transform(Part(roadId)).IsEqualApprox(pose),
            "Visual updates preserve manually reparented parts and world pose");
        session.undo();
        session.redo();
        Check(Part(roadId).surface_materials[0] == manual && Part(roadId).parent_id == parent.id && session.environment()!.validate().Length == 0,
            "Visual changes undo and redo with manual overrides intact");
        var footprint = Current().copy();
        bool RoadOccupies() => footprint.occupied.Any(area => area.TryGetValue("owner", out var owner) && owner.AsString() == roadId);
        KiwiWorldOccupancy.capture(session, id, footprint);
        bool excluded = !RoadOccupies();
        var ancestor = Part(parent.id);
        ancestor.transform = new Transform3D(ancestor.transform.Basis, ancestor.transform.Origin + Vector3.Right * 20);
        string captured = KiwiWorldOccupancy.capture(session, id, footprint);
        Check(captured.Length == 0 && excluded && RoadOccupies(), "Occupancy distinguishes reparenting from movement through an ancestor");
        int history = session._undo.Count;
        result = await Apply(next => next.render_distance = -1);
        Check(!ErrorsEmpty(result) && session._undo.Count == history, "Invalid visual settings leave history untouched");
    }

    private static KiwiModelDocument RoadMarker()
    {
        var document = new KiwiModelDocument();
        var pole = new KiwiModelComponent
        {
            id = "pole", title = "Road marker", transform = new Transform3D(Basis.Identity, new Vector3(0, .5f, 0)),
            mesh = KiwiModelPrimitives.create("Cylinder", new Settings { ["radius"] = .08, ["height"] = 1.0, ["segments"] = 8 }),
            surface_materials = new() { new StandardMaterial3D { AlbedoColor = new Color("dedbd1") } }
        };
        var cap = new KiwiModelComponent
        {
            id = "cap", parent_id = pole.id, title = "Reflector", transform = new Transform3D(Basis.Identity, new Vector3(0, .45f, 0)),
            mesh = KiwiModelPrimitives.box(Vector3.One * .15f),
            surface_materials = new() { new StandardMaterial3D { AlbedoColor = new Color("f5bb48") } }
        };
        document.components.Add(pole);
        document.components.Add(cap);
        return document;
    }

    private async Task Props()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, new Vector3(11, 3, 5), true)!;
        string id = world.id;
        var source = KiwiWorldSession.add_road(Source(world), new Vector3(-80, .03f, 0), new Vector3(80, .03f, 0));
        using var marker = RoadMarker();
        var authored = (WorldSource)KiwiWorldProps.create(source, marker);
        async Task<Settings> Update(WorldSource next) => (await WorldEdit.Request(session, id, next, "Edit world props")).AsGodotDictionary();
        var result = await Update(authored);
        string layer = id + ":props:" + authored.prop_rules[0]["id"].AsString();
        KiwiEnvironmentScatter Rules() => session.environment()!.component_settings[layer].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>();
        Settings Generate(KiwiEnvironmentScatter rules) => rules.generate(Terrain(session, rules.terrain_id));
        Settings Placement(Settings generated) => generated["placements"].AsGodotDictionary();
        WorldSource Revised() => Source(session.document.component(id)!).copy();
        var rules = Rules();
        Check(ErrorsEmpty(result) && rules != null && session.environment()!.validate().Length == 0,
            "Hierarchical models generate native scatter layers");
        var generated = Generate(rules!);
        double half = KiwiRoadSection.outer_half(authored.roads[0]);
        var placements = Placement(generated);
        Check(generated["count"].AsInt32() == 26 && placements.Values.All(item =>
        {
            var pose = item.AsGodotDictionary()["transform"].AsTransform3D();
            var direction = pose.Origin.Z > 0 ? Vector3.Forward : Vector3.Back;
            return Math.Abs(Math.Abs(pose.Origin.Z) - half - 2) < .01 && Math.Abs((-pose.Basis.Z).Dot(direction) - 1) < .001;
        }), "Roadside anchors maintain clearances and inward orientation across region splits");
        string identity = placements.Keys.First().AsString();
        var editable = Rules();
        session.action("Erase roadside instance", Callable.From(() => editable.overrides[identity] = new Settings { ["deleted"] = true }));
        authored = Revised();
        authored.prop_rules[0]["setback"] = 4.0;
        result = await Update(authored);
        generated = Generate(Rules());
        placements = Placement(generated);
        Check(Flag(result, "development_reused") && generated["count"].AsInt32() == 25 && !placements.ContainsKey(identity) &&
            placements.Values.All(item => Math.Abs(Math.Abs(item.AsGodotDictionary()["transform"].AsTransform3D().Origin.Z) - half - 4) < .01),
            "Placement edits preserve deletions and reuse installed roads");
        session.undo();
        rules = Rules();
        Check(Generate(rules)["count"].AsInt32() == 25 && Math.Abs(Math.Abs(rules.anchor_points[0].AsTransform3D().Origin.Z) - half - 2) < .001,
            "Undo restores anchors and preserves prior instance edits");
        session.redo();
        const string path = "user://world_props.res";
        var runtime = new KiwiEnvironmentRuntime();
        AddChild(runtime);
        try
        {
            var saved = ResourceSaver.Save(session.environment(), path);
            var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded != null && loaded.validate().Length == 0 &&
                loaded.component_settings[layer].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>().overrides.ContainsKey(identity),
                "Native save files preserve hierarchical palettes and placement overrides");
            runtime.configure(loaded!);
            int instances = runtime.nodes[layer].As<Node3D>().FindChildren("*", "MultiMeshInstance3D", owned: false)
                .OfType<MultiMeshInstance3D>().Sum(batch => batch.Multimesh.InstanceCount);
            Check(instances == 50, "The renderer instances every source-model child");
        }
        finally
        {
            runtime.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(path);
        }

        foreach (string mode in new[] { "Region", "Clusters", "Grid" })
        {
            authored = Revised();
            var rule = authored.prop_rules[0];
            rule["mode"] = mode;
            rule["bounds"] = new Rect2(-24, 12, 48, 48);
            rule["budget"] = 30;
            result = await Update(authored);
            rules = Rules();
            int count = Generate(rules)["count"].AsInt32();
            Check(ErrorsEmpty(result) && count is > 0 and <= 30, $"{mode} placement honors its bounds and budget");
        }
        var invalid = Revised();
        invalid.prop_rules[0]["spacing"] = 0.0;
        Check(invalid.validate().Length > 0, "Invalid spacing is rejected before generation");
        using var anchor = (KiwiEnvironmentScatter)Rules().Duplicate(true);
        anchor.use_anchors = true;
        anchor.anchor_points = new GArray { Transform3D.Identity };
        anchor.anchor_ids = new[] { "one", "two" };
        Check(anchor.validate().Length > 0, "Invalid anchor metadata is rejected explicitly");
        invalid = Revised();
        invalid.prop_rules[0]["model"] = default(Variant);
        Check(invalid.validate().Length > 0, "Missing placement models are rejected before background generation");
        using var empty = new KiwiEnvironmentScatter { palette = new GArray { new Settings { ["source"] = default(Variant) } } };
        Check(empty.validate().Length > 0, "A null palette does not become a file path");
    }
}
