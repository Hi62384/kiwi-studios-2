using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class WorldAuthoringTest
{
    private async Task CityLayout()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session)!;
        string id = world.id;
        using var city = (WorldSource)KiwiWorldSettlement.create(Source(world), Vector3.Zero, "City");
        using var village = (WorldSource)KiwiWorldSettlement.create(Source(world), Vector3.Zero, "Village");
        var layout = KiwiWorldSettlement.layout(city);
        var parcels = WorldRows(layout, "plots");
        var roads = WorldRows(layout, "roads");
        Check(WorldRows(layout, "blocks").Length == 9 && parcels.Length == 9 && roads.Length == 8, "City streets create nine road-frontage parcels");
        Check(layout.RecursiveEqual(KiwiWorldSettlement.layout(city)), "Blocks, roads and architecture seeds are deterministic");
        Check(parcels.All(plot =>
        {
            var outline = plot["polygon"].AsVector2Array();
            return roads.All(road => !KiwiWorldSettlement._overlaps_road(outline, road)) &&
                parcels.All(other => other == plot || Geometry2D.IntersectPolygons(outline, other["polygon"].AsVector2Array()).Count == 0);
        }), "Parcels leave roads and setbacks clear of overlap");
        using var dense=city.copy();dense.settlements[0]["frontage_lots"]=2;
        var denseLayout=KiwiWorldSettlement.layout(dense);
        var densePlots=WorldRows(denseLayout,"plots");
        Check(densePlots.Length>parcels.Length&&densePlots.All(plot=>densePlots.All(other=>other==plot||
            Geometry2D.IntersectPolygons(plot["polygon"].AsVector2Array(),other["polygon"].AsVector2Array()).Count==0)),
            "Configurable grid frontage rows produce more nonoverlapping editable parcels");
        Check(denseLayout.RecursiveEqual(KiwiWorldSettlement.layout(dense)),"Subdivided grid parcel identities remain deterministic");
        using var apartment=BuildingSource.rectangular(12,16,3);
        using var apartmentPlan=WorldSettlementOperations.InteriorLayout(apartment,4,"Residential");
        Check(apartmentPlan!=null&&apartmentPlan.Get("stairs").AsGodotArray().Count==2&&
            apartmentPlan.Get("floors").AsGodotArray().All(floor=>floor.AsGodotDictionary()["rooms"].AsGodotArray().Count==5),
            "Opted-in city building interiors include connected rooms and a shared stair core");
        var rural = KiwiWorldSettlement.layout(village);
        Check(WorldRows(rural, "roads").Length == 5 && WorldRows(rural, "blocks").Length == 0 && WorldRows(rural, "plots").Length >= 4,
            "Villages use irregular lanes and roadside clusters");
        async Task<string[]> Generate(WorldSource source, string action) =>
            (await WorldEdit.Request(session, id, source, action)).AsGodotDictionary()["errors"].AsStringArray();
        KiwiModelComponent[] Buildings() => session.document.components.Where(item => item.parameters.ContainsKey("architecture_source")).ToArray();
        BuildingSource Architecture(KiwiModelComponent item) => item.parameters["architecture_source"].As<BuildingSource>();
        KiwiModelComponent World() => session.document.component(id)!;
        string Type(KiwiModelComponent item) => item.parameters.TryGetValue("architecture_type", out Variant value) ? value.AsString() : "";
        ulong started = Time.GetTicksUsec();
        string[] errors = await Generate(city, "Generate city");
        double initialMs = (Time.GetTicksUsec() - started) / 1000.0;
        var buildings = Buildings();
        Check(World().parameters.ContainsKey("world_quality")&&World().parameters["world_quality"].AsGodotDictionary().ContainsKey("findings"),"Generation stores a localized world consistency report");
        var data = buildings.Select(Architecture).ToArray();
        Check(errors.Length == 0 && data.Length == 9 &&
            session.document.components.Count(item => Type(item) == "door") == 9 &&
            session.document.components.Count(item => Type(item) == "window") > 9 &&
            data.Select(building => building.roof_type).Distinct().Count() > 1, "City generation creates editable doors, windows and varied roofs");
        if (buildings.Length == 0) return;
        Check(data.All(item => item.stairs.Count == item.floors.Count - 1) && data.Sum(item => item.stairs.Count) > 0,
            "Multi-story buildings include stairs and openings for each floor");
        string buildingId = buildings[^1].id;
        KiwiModelComponent Building() => session.document.component(buildingId)!;
        Check(session.environment()!.validate().Length == 0 && Architecture(Building()).source_id == buildingId, "The hierarchy preserves building source ownership");
        var edges = WorldRows(World().parameters["world_graph"].AsGodotDictionary(), "edges");
        Check(parcels.All(plot => edges.Any(edge => edge["source_road_id"].AsString() == plot["frontage"].AsString())),
            "Each frontage points to an actual road in the network");
        var transform = Building().transform;
        transform.Origin.X += 1;
        Building().transform = transform;
        var material = Architecture(Building()).materials[0];
        using var next = Source(World()).copy();
        next.render_distance = 2000;
        errors = await Generate(next, "Change distance");
        Check(errors.Length == 0 && Building().transform == transform && Architecture(Building()).materials[0] == material,
            "Unrelated world changes preserve custom transforms and shared material identity");
        const string path = "user://world_city.res";
        try
        {
            var saved = ResourceSaver.Save(session.environment()!, path);
            using var stored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && stored?.validate().Length == 0 && Source(stored.component(id)!).settlements.Count == 1 &&
                stored.component(buildingId)?.parameters["architecture_source"].AsGodotObject() is BuildingSource,
                "Reopening preserves the settlement template and building sources");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        session.undo();
        Check(Source(World()).render_distance == 1000, "World regeneration participates in normal history");
        using var custom = BuildingSource.copy(Architecture(Building()));
        custom.roof_pitch += 1;
        BuildingSession.update(session, buildingId, custom);
        using var conflict = Source(World()).copy();
        conflict.render_distance = 2000;
        errors = await Generate(conflict, "Regenerate customized city");
        Check(errors.Length > 0 && Mathf.IsEqualApprox(Architecture(Building()).roof_pitch, custom.roof_pitch),
            "A conflicting regeneration reports the conflict and preserves the authored roof");
        string detach = KiwiWorldSession.keep_independent(session, buildingId);
        using var independent = Source(World()).copy();
        independent.render_distance = 2000;
        errors = await Generate(independent, "Regenerate city around independent building");
        Check(detach.Length == 0 && errors.Length == 0 && Buildings().Length == 9 &&
            !Building().parameters.ContainsKey("world_generated"), "Independent buildings reserve their plot and never duplicate");
        GD.Print($"WORLD_CITY initial_ms={initialMs:F3} total_components={session.document.components.Count}");
    }

    private async Task ForestLayers()
    {
        using var session = new KiwiEnvironmentSession();
        var root = KiwiWorldSession.add(session, new Vector3(10, 2, 7), true)!;
        string id = root.id;
        var forest = KiwiWorldForests.create(Source(root), Vector3.Zero);
        var source = (WorldSource)KiwiWorldSession.add_road(forest, new Vector3(-80, 0.03f, 0), new Vector3(80, 0.03f, 0));
        var protectedZone = new Rect2(10, 10, 20, 20);
        source.exclusions.Add(new Settings
        {
            ["polygon"] = new Vector2[] { new(10, 10), new(30, 10), new(30, 30), new(10, 30) }, ["exclude_vegetation"] = true
        });
        foreach (var layer in source.forests) layer["budget"] = 120;
        async Task<bool> Generate(WorldSource settings, string action) =>
            (await WorldEdit.Request(session, id, settings, action)).AsGodotDictionary()["errors"].AsStringArray().Length == 0;
        KiwiEnvironmentDocument Document() => session.environment()!;
        KiwiEnvironmentScatter? Rules(string layer) => Document().component_settings.TryGetValue(layer, out var metadata) &&
            metadata.AsGodotDictionary().TryGetValue("scatter", out var value) ? value.AsGodotObject() as KiwiEnvironmentScatter : null;
        Settings Placement(KiwiEnvironmentScatter rules) => rules.generate(Document().terrain(rules.terrain_id))["placements"].AsGodotDictionary();
        bool RoadClear(Settings placements, double halfWidth) => placements.Values.All(entry =>
        {
            var point = entry.AsGodotDictionary()["transform"].AsTransform3D().Origin;
            return (Math.Abs(point.X) > 80 || Math.Abs(point.Z) > halfWidth - 0.01) && !protectedZone.HasPoint(new Vector2(point.X, point.Z));
        });
        bool installed = await Generate(source, "Generate layered forest");
        var layers = session.document.components.Select(item => (Id: item.id, Scatter: Rules(item.id)))
            .Where(item => item.Scatter != null).ToArray();
        Check(installed && layers.Length == 4 && Document().validate().Length == 0, "Forest creates four valid native vegetation layers");
        if (layers.Length != 4) return;
        int count = 0;
        bool diverse = true, clearance = true, repeatable = true, patches = true;
        foreach (var entry in layers)
        {
            var rules = entry.Scatter!;
            var placed = Placement(rules);
            count += placed.Count;
            repeatable &= placed.RecursiveEqual(Placement(rules));
            var sample = rules.palette[0].AsGodotDictionary()["source"].AsGodotObject() as KiwiModelDocument;
            diverse &= sample?.components[0].mesh?.validate().Length == 0;
            clearance &= RoadClear(placed, 3.5 + rules.exclusion_margin);
            using var plain = (KiwiEnvironmentScatter)rules.Duplicate(true);
            plain.patch_strength = 0;
            patches &= !Placement(plain).RecursiveEqual(placed);
        }
        Check(diverse && layers[0].Scatter!.palette.Count == 2 && layers[2].Scatter!.palette.Count == 2 && count > 200,
            "Layer palettes use diverse editable natural models");
        Check(clearance, "Forest layers clear road buffers and authored development exclusions");
        Check(repeatable && patches, "Repeating seeds reproduce placements and patch strength changes their distribution");
        string firstId = layers[0].Id;
        var first = Rules(firstId)!;
        string candidate = Placement(first).Keys.First().AsString();
        var scale = new Vector2(0.9f, 1.1f);
        session.action("Paint manual clearing", Callable.From(() =>
        {
            first.erase_regions.Add(new Vector3(-25, -25, 8));
            first.overrides[candidate] = new Settings { ["deleted"] = true };
            first.scale_range = scale;
        }));
        using var next = Source(session.document.component(id)!).copy();
        next.roads[0]["width"] = 12.0;
        bool widened = await Generate(next, "Widen forest road");
        var after = Rules(firstId)!;
        Check(widened && after.erase_regions.Count == 1 && after.overrides[candidate].AsGodotDictionary()["deleted"].AsBool() &&
            after.scale_range == scale, "Road changes preserve painted clearings and edit rules on the same forest layer");
        Check(RoadClear(Placement(after), 6.5 + after.exclusion_margin), "Widening the road clears the wider corridor");
        session.undo();
        var restored = Rules(firstId)!;
        Check(!restored.exclude_polygons.RecursiveEqual(after.exclude_polygons) && restored.erase_regions.Count == 1,
            "Undo restores the prior clearance while retaining manual forest edits");
        session.redo();
        const string path = "user://world_forest.res";
        try
        {
            var saved = ResourceSaver.Save(Document(), path);
            using var stored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && stored?.validate().Length == 0 &&
                stored.component_settings[firstId].AsGodotDictionary()["scatter"].As<KiwiEnvironmentScatter>().palette[0]
                    .AsGodotDictionary()["source"].AsGodotObject() is KiwiModelDocument, "Save retains editable natural palettes and all forest layers");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        var current = Source(session.document.component(id)!);
        var canceled = KiwiRoadNetwork.generate(current, Callable.From(() => true));
        Check(canceled["cancelled"].AsBool(), "Cancellation produces no partial forest install");
        using var invalid = current.copy();
        invalid.forests[0]["density"] = double.PositiveInfinity;
        Check(invalid.validate().Length > 0, "Non-finite forest density is rejected before generation");
    }
}
