using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class WorldAuthoringTest
{
    private static Vector3[] Points(Settings road) => road["points"].AsVector3Array();
    private static Settings Graph(KiwiModelComponent item) => item.parameters["world_graph"].AsGodotDictionary();
    private static WorldSource? OutputSource(Settings result) => result["source"].As<WorldSource>();

    private async Task RoadEditing()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session)!;
        string id = world.id;
        var source = (WorldSource)KiwiWorldSession.add_road(Source(world), new Vector3(-20, 0, 0), new Vector3(20, 0, 0));
        var original = source.roads[0].Duplicate(true);
        var reverse = KiwiRoadEditing.reverse(source, 0);
        var reversed = OutputSource(reverse)!.roads[0];
        Check(!HasError(reverse) && reversed["from"].AsString() == original["to"].AsString() &&
            Points(reversed)[0] == Points(original)[^1] && source.roads[0].RecursiveEqual(original),
            "Reversing a road swaps endpoints and bends while preserving the original");
        var split = OutputSource(KiwiRoadEditing.split(source, 0))!;
        string junction = split.roads[0]["to"].AsString();
        Check(split.validate().Length == 0 && split.roads.Count == 2 && split.roads[1]["from"].AsString() == junction &&
            split.nodes[junction].AsVector3() == Vector3.Zero, "Splitting creates two roads with an explicit shared node");
        var installed = (await WorldEdit.Request(session, id, split, "Split road")).AsGodotDictionary();
        var adjacency = Graph(session.document.component(id)!)["adjacency"].AsGodotDictionary();
        Check(ErrorsEmpty(installed) && adjacency[junction].AsGodotArray().Count == 2, "Split roads install as connected native geometry");
        session.undo();
        bool undone = Source(session.document.component(id)!).roads.Count == 0;
        session.redo();
        Check(undone && Source(session.document.component(id)!).roads.Count == 2, "Installing a split is one undoable edit");
        var joined = OutputSource(KiwiRoadEditing.join(split, 0, 1));
        Check(joined != null && joined.roads.Count == 1 && Points(joined.roads[0]).Length == 3 && joined.validate().Length == 0,
            "Joining retains the shared bend and clears unused nodes");
        var removed = OutputSource(KiwiRoadEditing.remove_point(joined!, 0, 1))!;
        Check(Points(removed.roads[0]).Length == 2 && removed.validate().Length == 0, "Deleting a control point retains a valid road");
        Check(OutputSource(KiwiRoadEditing.remove_point(removed, 0, 0)) == null, "Deleting cannot reduce a road to one point");
        var extended = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(20, 0, 0), new Vector3(40, 0, 0));
        var graph = KiwiRoadNetwork.graph(extended);
        string endpoint = extended.roads[0]["to"].AsString();
        Check(extended.roads[1]["from"].AsString() == endpoint && graph["adjacency"].AsGodotDictionary()[endpoint].AsGodotArray().Count == 2,
            "Collinear extensions share endpoint identity");
        var shortened = OutputSource(KiwiRoadEditing.remove_point(joined!, 0, 0));
        Check(shortened != null && shortened.validate().Length == 0 && shortened.nodes[shortened.roads[0]["from"]].AsVector3() == Vector3.Zero,
            "Removing an endpoint updates the source node");
    }

    private void RoadGrading()
    {
        using var session = new KiwiEnvironmentSession();
        string ground = session.add_terrain()!.id;
        var terrain = Terrain(session, ground);
        terrain.dimensions = new Vector2(100, 100);
        terrain.resolution = 65;
        terrain.amplitude = 0;
        terrain.prepare();
        var owner = KiwiWorldSession.add(session)!;
        string id = owner.id;
        var source = Source(owner).copy();
        source.terrain_id = ground;
        source.dimensions = terrain.dimensions;
        source.configure_regions();
        source = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(-30, 4, 0), new Vector3(30, 4, 0));

        var fit = KiwiWorldTerrain.fit(session, id, source, 0);
        var points = Points(OutputSource(fit)!.roads[0]);
        Check(!HasError(fit) && points.Length > 2, "Terrain fitting samples the whole curved road");
        Check(points.All(point => Math.Abs(point.Y - .03) < .0001), "Fitting uses the referenced terrain coordinate system");
        var install = KiwiWorldSession.update(session, id, source);
        double before = terrain.height(32, 32);
        var edits = terrain.edits.ToArray();
        Check(ErrorsEmpty(install) && KiwiWorldTerrain.grade(session, id, source).Length == 0 &&
            Math.Abs(terrain.height(32, 32) - 3.97) < .02, "Roadbed grading constructs a real elevation modifier");
        Check(terrain.edits.SequenceEqual(edits) && Math.Abs(terrain.height(2, 2) - before) < .0001,
            "Grading preserves authored sculpt samples and remote terrain");
        session.undo();
        terrain = Terrain(session, ground);
        Check(Math.Abs(terrain.height(32, 32) - before) < .0001, "Road grading participates in the environment history");
        session.redo();
        terrain = Terrain(session, ground);
        Check(KiwiWorldTerrain.grade(session, id, source, true).Length == 0 && Math.Abs(terrain.height(32, 32) - before) < .0001,
            "Removing grading restores the prior base terrain");
        var sculpt = terrain.edits.ToArray();
        sculpt[32 + 32 * 65] = .75f;
        terrain.edits = sculpt;
        Check(KiwiWorldTerrain.grade(session, id, source).Length == 0 && Math.Abs(terrain.height(32, 32) - 3.97) < .02 &&
            terrain.edits.SequenceEqual(sculpt), "Grading preserves the authored sculpt values while reaching the road height");
        session.regenerate_terrain(ground, new Settings { ["resolution"] = 129 });
        terrain = Terrain(session, ground);
        Check(Math.Abs(terrain.height(64, 64) - 3.97) < .02, "Resolution changes resample the frozen correction");
        Check(KiwiWorldTerrain.grade(session, id, source, true).Length == 0 && Math.Abs(terrain.height(64, 64) - .75) < .0001,
            "Removing grading restores the original sculpted surface");

        owner = session.document.component(id)!;
        owner.transform = new Transform3D(owner.transform.Basis, new Vector3(10, 0, 15));
        var transformed = Source(owner).copy();
        transformed.terrain_id = ground;
        var context = KiwiWorldTerrain.context(session, id, transformed);
        var sample = KiwiWorldTerrain.sample(context, Vector2.Zero);
        Check(!HasError(context) && sample.Count > 0 && Math.Abs(sample["height"].AsDouble() - .03) < .0001,
            "Sampling respects translated world groups");
        owner.transform = new Transform3D(new Basis(Vector3.Right, .5f), owner.transform.Origin);
        Check(HasError(KiwiWorldTerrain.context(session, id, transformed)), "Tilted worlds report unsupported fitting coordinates");

        using var proposed = new WorldSource { dimensions = new Vector2(256, 128), region_size = 128 };
        proposed.configure_regions();
        var regional = (WorldSource)KiwiWorldSession.add_road(proposed, new Vector3(-60, 0, 10), new Vector3(60, 0, 10));
        KiwiModelDocument Generate() => KiwiRoadNetwork.generate(regional)["document"].As<KiwiModelDocument>();
        var graph = Graph(Generate().component(regional.world_id)!);
        Check(graph["edges"].AsGodotArray().Count == 2 && graph["adjacency"].AsGodotDictionary().Values.Any(edges =>
            edges.AsGodotArray().Count == 2), "Roads crossing a region split into deterministic sections with one shared node");
        regional.regions[0]["enabled"] = false;
        Check(Generate().components.Count(item => item.parameters.ContainsKey("world_road") && !item.visible) == 1,
            "Disabling a region hides only the owned section");
    }

    private async Task SettlementTerrain()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, new Vector3(10, 3, 20), true)!;
        string id = world.id;
        var initial = Source(world);
        var terrain = Terrain(session, initial.terrain_id);
        terrain.amplitude = .3;
        terrain.frequency = .025;
        terrain.prepare();
        var source = (WorldSource)KiwiWorldSettlement.create(initial, Vector3.Zero, "Town");
        var result = (await WorldEdit.Request(session, id, source, "Generate terrain-aware town")).AsGodotDictionary();
        KiwiModelComponent Owner() => session.document.component(id)!;
        Transform3D Relative(KiwiModelComponent item) =>
            session.document.world_transform(Owner()).AffineInverse() * session.document.world_transform(item);
        var authored = Source(Owner());
        var field = authored.terrain_field as WorldTerrainField;
        Check(ErrorsEmpty(result) && field != null && authored.terrain_dependency_key != 0,
            "World jobs capture an immutable terrain dependency before layout");
        if (field == null) throw new InvalidOperationException("Settlement generation did not retain its terrain field.");
        var heights = new Dictionary<string, float>();
        bool clearance = true;
        foreach (var item in session.document.components)
        {
            if (!item.parameters.TryGetValue("architecture_source", out var building)) continue;
            var pose = Relative(item);
            foreach (var corner in building.As<BuildingSource>().footprint)
            {
                var position = pose * new Vector3(corner.X, 0, corner.Y);
                var sample = field.sample(new Vector2(position.X, position.Z));
                clearance &= sample.Count > 0 && position.Y > sample["height"].AsDouble() + .1;
            }
            heights[item.id] = pose.Origin.Y;
        }
        Check(heights.Count == 9 && clearance, "Town foundations clear terrain across each entire footprint");
        var entries = session.document.components.Where(item => item.title == "Entrance steps").ToArray();
        Check(entries.Length == heights.Count && entries.All(item =>
        {
            var bounds = session.document.world_transform(item) * item.mesh!.bounds();
            double height = session.document.world_transform(session.document.component(item.parent_id)!).Origin.Y;
            return Math.Abs(bounds.End.Y - height) < .03 && item.mesh.validate().Length == 0;
        }), "Steps connect the road elevation to every terrain-adapted building");
        bool follows = Graph(Owner())["edges"].AsGodotArray().All(road =>
            Points(road.AsGodotDictionary()).All(point =>
            {
                var sample = field.sample(new Vector2(point.X, point.Z));
                return sample.Count > 0 && Math.Abs(point.Y - sample["height"].AsDouble() - .03) < .06;
            }));
        Check(follows, "Streets follow the same terrain field as buildings");
        var grading = KiwiWorldTerrain.grading_plan(session, id, authored);
        Check(!HasError(grading) && grading["settings"].AsGodotDictionary()["generation"].As<KiwiTerrainGenerator>().layers.Count > 0 &&
            authored.roads.Count == 0, "Roadbed grading includes derived settlement streets");
        const string path = "user://world_settlement_terrain.res";
        try
        {
            var saved = ResourceSaver.Save(session.environment(), path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded != null && loaded.validate().Length == 0 && Source(loaded.component(id)!).terrain_field == null,
                "Native files preserve dependencies without serializing live worker fields");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        terrain = Terrain(session, authored.terrain_id);
        terrain.base_height += .5;
        terrain.prepare();
        result = (await WorldEdit.Request(session, id, authored, "Refresh changed terrain")).AsGodotDictionary();
        Check(ErrorsEmpty(result) && heights.All(entry => session.document.component(entry.Key) is KiwiModelComponent item &&
            Math.Abs(Relative(item).Origin.Y - entry.Value - .5) < .01),
            "Terrain edits refresh unmodified buildings while preserving their IDs");
    }
}
