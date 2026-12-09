using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    private static readonly Vector2[] BlockSquare = { new(-40, -40), new(40, -40), new(40, 40), new(-40, 40) };

    private static WorldSource CloseRoads(WorldSource source, Vector2[] polygon)
    {
        for (int index = 0; index < polygon.Length; index++)
        {
            var a = polygon[index];
            var b = polygon[(index + 1) % polygon.Length];
            source = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(a.X, 0.03f, a.Y), new Vector3(b.X, 0.03f, b.Y));
        }
        return source;
    }

    private static Settings[] WorldRows(Settings map, string key) => map.TryGetValue(key, out Variant value)
        ? value.AsGodotArray().Select(row => row.AsGodotDictionary()).ToArray() : Array.Empty<Settings>();

    private static Settings[] ExtractBlocks(Resource source) => WorldRows(KiwiWorldBlocks.extract(KiwiRoadNetwork.graph(source)), "blocks");

    private static bool ContainsBuilding(Vector2[] polygon, Settings plot) => KiwiWorldBlocks.contains_rectangle(polygon,
        plot["pose"].AsTransform3D(), plot["width"].AsDouble(), plot["depth"].AsDouble());

    private static WorldSource SettlementForRoads(WorldSource source)
    {
        var next = (WorldSource)KiwiWorldSettlement.create(source, Vector3.Zero);
        next.settlements[0]["radius"] = 64.0;
        next.settlements[0]["layout_mode"] = "Road network";
        return next;
    }

    private async Task Blocks()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, Vector3.Zero, true)!;
        string id = world.id;
        var source = CloseRoads(Source(world), BlockSquare);
        var block = ExtractBlocks(source);
        Check(block.Length == 1 && Math.Abs(KiwiWorldBlocks._area(block[0]["polygon"].AsVector2Array()) - 6400) < 0.1,
            "Half-edge traversal keeps only the enclosed square");
        if (block.Length != 1) return;
        var split = ExtractBlocks(KiwiRoadEditing.split(source, 0)["source"].As<Resource>());
        Check(split.Length == 1 && split[0]["id"].AsString() == block[0]["id"].AsString(), "Splitting a boundary preserves its block identity");
        var center = new Vector3(0, 0.03f, -40);
        var divided = KiwiWorldSession.add_road(source, center, new Vector3(0, 0.03f, 40));
        var deadEnd = KiwiWorldSession.add_road(source, center, new Vector3(0, 0.03f, -10));
        Check(ExtractBlocks(divided).Length == 2, "A through street partitions the block into two faces");
        Check(ExtractBlocks(deadEnd).Length == 1, "A cul-de-sac preserves the surrounding block");
        source = SettlementForRoads(source);
        source.settlements[0]["height_max"] = 1;
        var generated = (await WorldEdit.Request(session, id, source, "Generate road blocks")).AsGodotDictionary();
        KiwiModelComponent Root() => session.document.component(id)!;
        var parcels = WorldRows(Root().parameters, "world_plots");
        var buildings = session.document.components.Where(item => item.parameters.ContainsKey("architecture_source")).ToArray();
        Check(generated["errors"].AsStringArray().Length == 0 && buildings.Length >= 4 && parcels.Length == buildings.Length &&
            parcels.All(plot => ContainsBuilding(plot["polygon"].AsVector2Array(), plot)), "Native frontage buildings fit their clipped lots");
        Check(session.environment()!.validate().Length == 0 && WorldRows(Root().parameters, "world_blocks").Length == 1,
            "Road settlements retain valid source, hierarchy and geometry");
        using var other = new KiwiEnvironmentSession();
        var otherWorld = KiwiWorldSession.add(other)!;
        Vector2[] concave = { new(-40, -40), new(40, -40), new(40, 0), Vector2.Zero, new(0, 40), new(-40, 40) };
        var faces = ExtractBlocks(CloseRoads(Source(otherWorld), concave));
        var lots = KiwiWorldBlocks.plots(faces[0], new Settings { ["id"] = "concave", ["setback"] = 2.0, ["lot_size"] = 18.0 }, 128);
        Check(faces.Length == 1 && lots.Count > 0 && lots.All(plot => ContainsBuilding(concave, plot) &&
            ContainsBuilding(plot["polygon"].AsVector2Array(), plot)), "Concave blocks keep lots out of the cutout");
        if (buildings.Length == 0) return;
        string customizedId = buildings[0].id;
        var edited = buildings[0].parameters["architecture_source"].As<BuildingSource>();
        edited.roof_pitch += 1;
        double customPitch = edited.roof_pitch;
        using var changed = Source(Root()).copy();
        changed.settlements.Clear();
        generated = (await WorldEdit.Request(session, id, changed, "Clear settlement rules")).AsGodotDictionary();
        Check(generated["errors"].AsStringArray().Any(error => error.Contains("customized", StringComparison.OrdinalIgnoreCase)) &&
            session.document.component(customizedId)?.parameters["architecture_source"].As<BuildingSource>().roof_pitch == customPitch,
            "Topology edits protect customized buildings from implicit removal");
        string detached = KiwiWorldSession.keep_independent(session, customizedId);
        using var final = Source(Root()).copy();
        final.settlements.Clear();
        generated = (await WorldEdit.Request(session, id, final, "Clear settlement around independent building")).AsGodotDictionary();
        Check(detached.Length == 0 && generated["errors"].AsStringArray().Length == 0 &&
            session.document.component(customizedId)?.parameters["architecture_source"].As<BuildingSource>().roof_pitch == customPitch,
            "Keeping the building independent allows regeneration around its custom geometry");
    }

    private async Task Districts()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session)!;
        string id = world.id;
        var roads = CloseRoads(Source(world), BlockSquare);
        var source = SettlementForRoads((WorldSource)KiwiWorldSession.add_road(roads, new Vector3(0, 0.03f, -40), new Vector3(0, 0.03f, 40)));
        var industrial = KiwiWorldDistricts.create("Industrial", new Vector2[] { new(-64, -64), new(0, -64), new(0, 64), new(-64, 64) });
        var downtown = KiwiWorldDistricts.create("Downtown", new Vector2[] { new(0, -64), new(64, -64), new(64, 64), new(0, 64) });
        downtown["height_min"] = downtown["height_max"] = 3;
        industrial["lot_size"] = downtown["lot_size"] = 64.0;
        source.settlements[0]["districts"] = new GArray { industrial, downtown };
        Check(source.validate().Length == 0 && KiwiWorldDistricts.categories_options().Count == 10, "Ten district presets provide valid native source settings");
        var layout = KiwiWorldSettlement.layout(source);
        var blocks = WorldRows(layout, "blocks");
        var left = blocks.FirstOrDefault(block => block["district"].AsString() == "Industrial");
        var right = blocks.FirstOrDefault(block => block["district"].AsString() == "Downtown");
        int originalPlots = WorldRows(layout, "plots").Length;
        Check(left != null && right != null && originalPlots >= 2, "District polygons classify road blocks and frontage parcels");
        if (left == null || right == null) return;
        KiwiModelComponent Owner() => session.document.component(id)!;
        var result = (await WorldEdit.Request(session, id, source, "Build districts")).AsGodotDictionary();
        var parcels = WorldRows(Owner().parameters, "world_plots").ToDictionary(plot => plot["id"].AsString());
        var built = session.document.components.Where(item => item.parameters.ContainsKey("architecture_source"))
            .Select(item => (Building: SourceOfBuilding(item), District: parcels[item.parameters["world_plot"].AsString()]["district"].AsString())).ToArray();
        BuildingSource SourceOfBuilding(KiwiModelComponent item) => item.parameters["architecture_source"].As<BuildingSource>();
        var factories = built.Where(item => item.District == "Industrial").ToArray();
        var towers = built.Where(item => item.District == "Downtown").ToArray();
        Check(result["errors"].AsStringArray().Length == 0 && factories.Length > 0 && towers.Length > 0 &&
            factories.All(item => item.Building.floors.Count == 1 && item.Building.style == "Industrial" && item.Building.roof_type == 2) &&
            towers.All(item => item.Building.floors.Count == 3 && item.Building.roof_type == 0), "Districts produce distinct physical floors, roofs and styles");
        using var revised = Source(Owner()).copy();
        revised.settlements[0]["block_overrides"] = new Settings
        {
            [left["id"]] = new Settings { ["district_id"] = downtown["id"] },
            [right["id"]] = new Settings { ["density"] = 0.0 }
        };
        result = (await WorldEdit.Request(session, id, revised, "Change block rules")).AsGodotDictionary();
        var overrides = WorldRows(Owner().parameters, "world_plots");
        Check(result["errors"].AsStringArray().Length == 0 && overrides.Length > 0 && overrides.All(plot =>
            plot["block"].AsString() == left["id"].AsString() && plot["district"].AsString() == "Downtown"),
            "Per-block rules override districts and leave a zero-density block unbuilt");
        session.undo();
        var original = Source(Owner()).settlements[0];
        Check((!original.TryGetValue("block_overrides", out var previous) || previous.AsGodotDictionary().Count == 0) &&
            WorldRows(Owner().parameters, "world_plots").Length == originalPlots, "Undo restores district rules and their original parcels");
        session.redo();
        const string path = "user://world_districts_test.res";
        try
        {
            var saved = ResourceSaver.Save(session.environment()!, path);
            using var stored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var reopened = stored == null ? new Settings() : Source(stored.component(id)!).settlements[0];
            Check(saved == Error.Ok && stored?.validate().Length == 0 && reopened["block_overrides"].AsGodotDictionary().Count == 2 &&
                reopened["districts"].AsGodotArray()[0].AsGodotDictionary()["template"].As<BuildingSource>().style == "Industrial",
                "Reopening retains district geometry, templates and block overrides");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        var sparse = new Settings { ["id"] = "sparse", ["density"] = 0.4, ["seed"] = 7 };
        var sample = Enumerable.Range(0, 100).Select(i => new Settings { ["id"] = i.ToString() }).ToArray();
        var decisions = sample.Select(plot => KiwiWorldDistricts.accept(plot, sparse)).ToArray();
        Check(decisions.Count(value => value) is > 15 and < 70 && decisions.SequenceEqual(sample.Select(plot => KiwiWorldDistricts.accept(plot, sparse))),
            "Density decisions are deterministic by parcel identity");
        using var invalid = source.copy();
        var rules = invalid.settlements[0]["districts"].AsGodotArray()[0].AsGodotDictionary();
        rules["height_min"] = 8;
        rules["height_max"] = 1;
        Check(invalid.validate().Length > 0, "Invalid district height ranges are rejected");
        var park = KiwiWorldDistricts.create("Park/Green Space", BlockSquare);
        var openSpace = KiwiWorldDistricts.rules(new Settings { ["id"] = "park", ["polygon"] = BlockSquare },
            new Settings { ["districts"] = new GArray { park } });
        Check(!KiwiWorldDistricts.accept(new Settings { ["id"] = "park-lot" }, openSpace), "Park districts reserve unbuilt land");
    }
}
