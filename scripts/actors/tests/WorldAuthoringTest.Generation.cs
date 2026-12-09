using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    private static bool HasError(Settings data) => data.TryGetValue("error", out var error) && error.AsString().Length > 0;
    private static bool ErrorsEmpty(Settings data) => !data.TryGetValue("errors", out var errors) || errors.AsStringArray().Length == 0;
    private static bool Flag(Settings data, string key) => data.TryGetValue(key, out var value) && value.AsBool();

    private static KiwiModelComponent WorldRoot(KiwiEnvironmentDocument document, WorldSource source)
    {
        var root = new KiwiModelComponent
        {
            id = source.world_id, title = "World", parameters = new Settings { ["world_source"] = source }
        };
        document.components.Add(root);
        document.component_settings[root.id] = new Settings { ["kind"] = "group" };
        return root;
    }

    private void LargeBuildings()
    {
        using var source = new WorldSource
        {
            dimensions = new Vector2(2048, 2048), max_building_plots = 512, eager_building_limit = 0, connect_settlements = false
        };
        source.configure_regions();
        using var template = BuildingSource.rectangular(8, 8, 1, false);
        for (int index = 0; index < 8; index++)
        {
            float x = index % 4 * 240 - 360;
            float z = index / 4 * 240 - 120;
            source.settlements.Add(new Settings
            {
                ["id"] = $"large-settlement-{index}", ["name"] = $"District {index}", ["profile"] = "Town",
                ["center"] = new Vector3(x, 0, z), ["radius"] = 72.0, ["blocks"] = 6, ["seed"] = 100 + index,
                ["enabled"] = true, ["locked"] = false, ["template"] = template, ["height_min"] = 1, ["height_max"] = 2, ["setback"] = 2.0
            });
        }
        var generated = KiwiWorldSettlement.layout(source);
        int plots = generated["plots"].AsGodotArray().Count;
        Check(ErrorsEmpty(generated) && plots > 128, "Broad phase supports more than 128 actual building plots");
        using var document = new KiwiEnvironmentDocument();
        WorldRoot(document, source);
        var output = KiwiWorldSettlement.build(document, source, generated);
        document.component_settings.Merge(output["settings"].AsGodotDictionary(), true);
        var lazy = document.components.Where(item => Flag(item.parameters, "world_lazy_building")).ToArray();
        Check(ErrorsEmpty(output) && lazy.Length > 128 && lazy.Length == plots && lazy.All(item =>
            document.component_settings[item.id].AsGodotDictionary()["kind"].AsString() == "building" &&
            item.mesh != null && item.mesh.validate().Length == 0), "Large layouts save bounded massing with valid editable plans");
        string path = $"user://large_buildings_{ActorData.new_id()}.tres";
        try
        {
            var status = ResourceSaver.Save(document, path);
            using var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(status == Error.Ok && reopened != null && reopened.validate().Length == 0 &&
                reopened.components.Count == document.components.Count, "Streamed settlements reopen with valid hierarchy and metadata");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        GD.Print($"Large world generated {plots} plots and {lazy.Length} buildings");
    }

    private async Task Recipes()
    {
        using var session = new KiwiEnvironmentSession();
        var source = Source(KiwiWorldSession.add(session)!);
        var names = WorldRecipes.names();
        WorldSource Authored(Settings recipe) => recipe["source"].As<WorldSource>();
        Settings TerrainSettings(Settings recipe) => recipe["terrain_settings"].AsGodotDictionary();
        KiwiTerrainGenerator Generator(Settings recipe) => TerrainSettings(recipe)["generation"].As<KiwiTerrainGenerator>();
        bool valid = names.All(name =>
        {
            var recipe = WorldRecipes.configure(source, name);
            return !HasError(recipe) && Authored(recipe).validate().Length == 0 && Generator(recipe).validate().Length == 0 &&
                Authored(recipe).settlements.Count > 0;
        });
        Check(valid && names.Distinct().Count() == 7, "All seven world recipes produce valid native source settings");
        var modern = WorldRecipes.configure(source, "Modern City");
        var medieval = WorldRecipes.configure(source, "Medieval Village");
        var island = WorldRecipes.configure(source, "Tropical Island");
        var rural = WorldRecipes.configure(source, "Rural Countryside");
        var mountain = WorldRecipes.configure(source, "Mountain Region");
        var modernSettlement = First(Authored(modern).settlements);
        var medievalSettlement = First(Authored(medieval).settlements);
        Check(modernSettlement["districts"].AsGodotArray().Count == 2 && modernSettlement["blocks"].AsInt32() == 4 &&
            medievalSettlement["template"].As<BuildingSource>().style == "Medieval" &&
            medievalSettlement["road_type"].AsString() == "Dirt Road", "City and village presets alter districts, templates and roads");
        Check(TerrainSettings(island)["hydrology"].As<KiwiTerrainHydrology>().ocean_enabled &&
            First(Authored(island).forests)["profile"].AsString() == "Tropical Jungle" && Authored(rural).settlements.Count == 2 &&
            Generator(mountain).profile == 2 && Generator(mountain).layers.Count > 0,
            "Natural recipes include oceans, vegetation, villages and mountain clearing");
        var roads = KiwiWorldSettlement.layout(Authored(medieval))["roads"].AsGodotArray();
        var road = roads[0].AsGodotDictionary();
        Check(road["type"].AsString() == "Dirt Road" ||
            road.TryGetValue("section", out var section) && section.AsString() == "Dirt Road",
            "Generated streets inherit the authored cross-section");
        var replayed = First(Authored(WorldRecipes.configure(source, "Rural Countryside")).settlements);
        using var other = source.copy();
        other.seed += 7;
        var changed = First(Authored(WorldRecipes.configure(other, "Rural Countryside")).settlements);
        var initial = First(Authored(rural).settlements);
        Check(initial["center"].AsVector3() == replayed["center"].AsVector3() &&
            initial["seed"].AsInt64() == replayed["seed"].AsInt64() && initial["center"].AsVector3() != changed["center"].AsVector3(),
            "Matching seeds reproduce geography while changing seeds changes it");
        Check(WorldRecipes.empty(source) && source.settlements.Count == 0 && HasError(WorldRecipes.configure(Authored(modern), "Modern City")),
            "Recipe setup preserves the input and rejects replacing an authored world");
        using var worker = new WorldRecipeJob();
        worker.cancel();
        worker.start(Authored(modern));
        while (!worker.complete()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(Flag(worker.collect(), "cancelled"), "Canceled recipe jobs publish no partial output");
    }

    private async Task ParentOverrides()
    {
        using var session = new KiwiEnvironmentSession();
        var root = KiwiWorldSession.add(session, new Vector3(12, 3, 4))!;
        string id = root.id;
        var source = (WorldSource)KiwiWorldSession.add_road(Source(root), new Vector3(-25, 0, 5), new Vector3(25, 0, 5));
        var result = (await WorldEdit.Request(session, id, source, "Edit world")).AsGodotDictionary();
        var road = session.document.components.First(item => item.parameters.ContainsKey("world_road"));
        string roadId = road.id;
        Check(ErrorsEmpty(result) && road.parameters["world_parent"].AsString() == id, "Generated parts record their expected parent");
        session.reparent_components(new() { roadId }, "");
        var pose = session.document.world_transform(session.document.component(roadId)!);
        source = Source(session.document.component(id)!).copy();
        source.render_distance += 10;
        result = (await WorldEdit.Request(session, id, source, "Edit world")).AsGodotDictionary();
        road = session.document.component(roadId)!;
        Check(ErrorsEmpty(result) && session.document.components.Count(item => item.id == roadId) == 1 &&
            road.parent_id.Length == 0 && session.document.world_transform(road).IsEqualApprox(pose),
            "Regeneration keeps one manually reparented road at its global pose");
        Check(session.environment()!.validate().Length == 0, "Manual overrides keep the hierarchy valid");
        session.undo();
        session.redo();
        road = session.document.component(roadId)!;
        Check(road.parent_id.Length == 0 && session.document.world_transform(road).IsEqualApprox(pose),
            "Undo and redo preserve parent overrides and pose");
        var copied = road.copy_component();
        KiwiModelReferenceRemap.component(copied, new Settings { [id] = "new-world", [roadId] = "new-road" });
        Check(copied.parameters["world_owner"].AsString() == "new-world" && copied.parameters["world_parent"].AsString() == "new-world",
            "Copies remap the baseline with their native identities");
        var detached = road.copy_component();
        KiwiModelReferenceRemap.component(detached, new Settings());
        Check(!detached.parameters.ContainsKey("world_parent") && !detached.parameters.ContainsKey("world_manual_parent"),
            "Independent copies discard procedural parent metadata");
    }

    private void WaterRouting()
    {
        var bounds = new Rect2(-30, -30, 60, 60);
        var routeStart = new Vector3(-20, 0, 0);
        var routeEnd = new Vector3(20, 0, 0);
        var surface = Callable.From<Vector2, Settings>(point => new Settings
        {
            ["height"] = 0.0, ["water"] = Math.Abs(point.X) < 2, ["water_level"] = .2
        });
        var dry = Callable.From<Vector2, Settings>(point => new Settings { ["height"] = 0.0 });
        Check(HasError(KiwiRoadRouting.route(routeStart, routeEnd, bounds, surface, new GArray(), 17)), "Ground routes respect water barriers");
        var bridge = KiwiRoadRouting.route(routeStart, routeEnd, bounds, surface, new GArray(), 17, default, true);
        Check(!HasError(bridge) && bridge["points"].AsVector3Array().Length > 2, "Bridge routing can cross the same barrier");
        var strip = new GArray { new Vector2[] { new(1, -30), new(1.1f, -30), new(1.1f, 30), new(1, 30) } };
        Check(HasError(KiwiRoadRouting.route(routeStart, routeEnd, bounds, dry, strip, 17)), "Grid edges cannot tunnel through protected land");
        Check(HasError(KiwiRoadRouting.route(new Vector3(1.05f, 0, 0), routeEnd, bounds, dry, strip, 17)),
            "An endpoint in protected land cannot snap outside it");
        Check(Flag(KiwiRoadRouting.route(routeStart, routeEnd, bounds, dry, new GArray(), 17, Callable.From(() => true)), "cancelled"),
            "Road routing honors worker cancellation");

        using var session = new KiwiEnvironmentSession();
        var ground = session.add_terrain()!;
        var terrain = Terrain(session, ground.id);
        terrain.resolution = 257;
        terrain.dimensions = new Vector2(256, 256);
        var river = new Settings
        {
            ["id"] = "narrow", ["points"] = new Vector3[] { new(1, 0, -128), new(1, 0, 128) },
            ["width"] = 2.0, ["depth"] = 1.0, ["follow_terrain"] = false
        };
        using var water = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false, manual_rivers = new GArray { river } };
        terrain.hydrology = water;
        terrain.prepare_water();
        var world = KiwiWorldSession.add(session, Vector3.Zero, true)!;
        var source = Source(world).copy();
        var captured = KiwiWorldTerrainField.capture(session, world.id, source);
        var field = captured["field"].As<WorldTerrainField>();
        var point = new Vector2(1, 3);
        Check(!HasError(captured) && field.resolution == 129 && field.water_resolution == 257 &&
            Math.Abs(terrain.sample(point)["height"].AsDouble() - field.sample(point)["height"].AsDouble()) < .00001,
            "Bounded snapshots retain the full native riverbed detail");
        using var model = new KiwiModelDocument();
        model.components.Add(new KiwiModelComponent { id = "water-probe", mesh = KiwiModelPrimitives.box(Vector3.One) });
        using var rules = new KiwiEnvironmentScatter
        {
            palette = new GArray { new Settings { ["source"] = model } }, region = new Rect2(-10, -10, 20, 20),
            density = .4, budget = 100, water_depth_range = new Vector2(0, .03f)
        };
        var placed = rules.generate(terrain);
        bool dryLand = placed["placements"].AsGodotDictionary().Values.All(placement =>
        {
            var pose = placement.AsGodotDictionary()["transform"].AsTransform3D();
            var sample = terrain.water_at(pose.Origin + Vector3.Up * .001f);
            return !sample.TryGetValue("depth", out var depth) || depth.AsDouble() <= .03;
        });
        Check(placed["count"].AsInt32() == 100 && dryLand, "Dry scatter constrains placement by actual shoreline water depth");
        river["width"] = 3.0;
        captured = KiwiWorldTerrainField.capture(session, world.id, source);
        Check(HasError(captured) && captured["field"].VariantType == Variant.Type.Nil, "World jobs reject stale hydrology data");
    }

    private async Task EditableBuildings()
    {
        using var environment = new KiwiEnvironmentDocument();
        using var source = new WorldSource { world_id = "building-world" };
        source.configure_regions();
        var world = WorldRoot(environment, source);
        var plot = new KiwiModelComponent
        {
            id = "building-plot", title = "Residential plot", parent_id = world.id, parameters = new Settings { ["world_plot"] = "plot-123" }
        };
        environment.components.Add(plot);
        environment.component_settings[plot.id] = new Settings { ["kind"] = "group" };
        using var authored = BuildingSource.rectangular(8, 10, 2, false);
        authored.source_id = "editable-building";
        var layer = new KiwiModelComponent
        {
            id = authored.source_id, title = "Editable generated building", parent_id = plot.id,
            transform = new Transform3D(Basis.Identity, new Vector3(2, 1, 3)), mesh = WorldBuildingMassingApi.mesh(authored)
        };
        layer.parameters = new Settings
        {
            ["architecture_source"] = authored, ["architecture_type"] = "building", ["architecture_owner"] = layer.id, ["architecture_key"] = "",
            ["world_lazy_building"] = true, ["world_owner"] = world.id, ["world_generated"] = true, ["world_key"] = ":building:plot-123",
            ["world_pose"] = layer.transform, ["world_plot"] = "plot-123", ["_architecture_mesh"] = BuildingGeometry.mesh_key(layer.mesh),
            ["_architecture_mesh_format"] = 2, ["_architecture_materials"] = new GArray()
        };
        environment.components.Add(layer);
        environment.component_settings[layer.id] = new Settings { ["kind"] = "building", ["collision"] = true };
        using var session = new KiwiEnvironmentSession { document = environment };
        var pose = environment.world_transform(layer);
        using var desired = (BuildingSource)authored.Duplicate(true);
        desired.floors[0]["height"] = 3.4;
        var task = BuildingEdit.request(session, layer.id, desired, "Make building editable");
        if (task.VariantType == Variant.Type.Signal)
        {
            var signal = task.AsSignal();
            task = (await ToSignal(signal.Owner, signal.Name))[0];
        }
        KiwiModelComponent? Item() => session.document.component(authored.source_id);
        WorldSource RootSource() => Source(session.document.component(world.id)!);
        bool Reserved() => RootSource().plot_overrides.TryGetValue("plot-123", out var plotState) &&
            Flag(plotState.AsGodotDictionary(), "reserved");
        var edited = Item();
        Check(ErrorsEmpty(task.AsGodotDictionary()) && edited != null && !edited.parameters.ContainsKey("world_lazy_building") &&
            session.environment()!.component_kind(edited.id) == "asset", "Editing a lazy building expands it into editable architecture");
        Check(edited != null && edited.parent_id == plot.id && session.document.world_transform(edited).IsEqualApprox(pose) && Reserved(),
            "Expansion preserves placement and reserves the generated lot");
        session.undo();
        var restored = Item();
        Check(restored != null && restored.parent_id == plot.id && Flag(restored.parameters, "world_lazy_building") &&
            session.environment()!.component_kind(restored.id) == "building" && !RootSource().plot_overrides.ContainsKey("plot-123"),
            "Undo restores the streamed building and releases the lot");
        session.redo();
        var redo = Item();
        Check(redo != null && !redo.parameters.ContainsKey("world_lazy_building") &&
            session.environment()!.component_kind(redo.id) == "asset" && Reserved(), "Redo restores the building and reservation together");
    }
}
