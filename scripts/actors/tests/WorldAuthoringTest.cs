using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class WorldAuthoringTest : Node
{
    [Export(PropertyHint.Enum, "Seed,Sites,Owned Terrain,Terrain Field,Mesh Overrides,Large Buildings,Recipes,Parent Overrides,Water Routing,Editable Buildings,Road Editing,Road Grading,Settlement Terrain,Road Cross Sections,Bridges and Tunnels,Incremental Generation,Streaming,Prop Library,Visual Overrides,Custom Props,World Identity,Automatic Connections,Object Occupancy,Road Network,Blocks,Districts,Rendering,City Layout,Forest Layers,Mixed World Scale")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: Seed(); break;
                case 1: Sites(); break;
                case 2: OwnedTerrain(); break;
                case 3: TerrainField(); break;
                case 4: await MeshOverrides(); break;
                case 5: LargeBuildings(); break;
                case 6: await Recipes(); break;
                case 7: await ParentOverrides(); break;
                case 8: WaterRouting(); break;
                case 9: await EditableBuildings(); break;
                case 10: await RoadEditing(); break;
                case 11: RoadGrading(); break;
                case 12: await SettlementTerrain(); break;
                case 13: await RoadSections(); break;
                case 14: await Crossings(); break;
                case 15: await Incremental(); break;
                case 16: await InstanceStream(); break;
                case 17: await PropLibrary(); break;
                case 18: await VisualEdits(); break;
                case 19: await Props(); break;
                case 20: await Identity(); break;
                case 21: await AutomaticConnections(); break;
                case 22: await Occupancy(); break;
                case 23: await RoadNetwork(); break;
                case 24: await Blocks(); break;
                case 25: await Districts(); break;
                case 26: await WorldRendering(); break;
                case 27: await CityLayout(); break;
                case 28: await ForestLayers(); break;
                case 29: await MixedWorldScale(); break;
                default: throw new InvalidOperationException("Unknown world authoring fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        if (Suite == 5 || Suite >= 20)
        {
            if (Suite == 22) BuildingMeshes.clear();
            for (int frame = 0; frame < (Suite == 28 ? 8 : 3); frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        GD.Print($"WORLD_AUTHORING suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Identity()
    {
        using var session = new KiwiEnvironmentSession();
        using var other = new KiwiEnvironmentSession();
        string terrain = session.add_terrain()!.id;
        var world = KiwiWorldSession.add(session)!;
        string id = world.id;
        WorldSource Current() => Source(session.document.component(id)!);
        var source = Source(world).copy();
        source.terrain_id = terrain;
        source = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(-30, 0, 10), new Vector3(30, 0, 10));
        KiwiWorldSession.update(session, id, source);
        Check(source.copy().road_material == source.road_material, "World copies preserve shared material identity");
        session.selected = new Godot.Collections.Array<string> { id, terrain };
        session.duplicate_selected();
        var selected = session.selected.Select(selectedId => session.document.component(selectedId)!).ToArray();
        var copied = selected.FirstOrDefault(item => KiwiWorldSession.source(item) != null);
        var ground = selected.FirstOrDefault(item => session.environment()!.terrain(item.id) != null);
        Check(copied != null && ground != null && Source(copied).world_id == copied.id &&
            Source(copied).terrain_id == ground.id, "Duplicating a world and terrain remaps source identity and terrain dependency");
        if (copied == null || ground == null) return;
        var children = session.document.components.Where(item => item.parent_id == copied.id)
            .ToDictionary(item => item.parameters["world_key"].AsString(), item => item.id);
        var updated = Source(copied).copy();
        updated.roads[0]["width"] = 8;
        var result = KiwiWorldSession.update(session, copied.id, updated);
        var regenerated = session.document.components.Where(item => item.parent_id == copied.id).ToArray();
        Check(result["errors"].AsStringArray().Length == 0 && regenerated.Length == children.Count &&
            regenerated.All(item => children.TryGetValue(item.parameters["world_key"].AsString(), out string? original) && original == item.id) &&
            session.environment()!.validate().Length == 0, "Regeneration preserves duplicated component identities");

        var road = session.document.components.First(item => item.parent_id == id && item.parameters.ContainsKey("world_road"));
        session.selected = new Godot.Collections.Array<string> { road.id };
        session.duplicate_selected();
        var detached = session.primary()!;
        Check(!detached.parameters.TryGetValue("world_generated", out Variant generated) || !generated.AsBool(),
            "Duplicating a generated road creates independently editable geometry");
        updated = Current().copy();
        updated.roads[0]["width"] = 10.0;
        KiwiWorldSession.update(session, id, updated);
        Check(session.document.component(detached.id) != null, "Regeneration preserves independent geometry");
        session.selected = new Godot.Collections.Array<string> { id };
        using var reusable = session.selected_environment();
        string error = other.insert_environment(reusable!, new Vector3(10, 0, 20));
        Check(error.Length == 0 && other.document.components.Any(item => KiwiWorldSession.source(item) is WorldSource authored &&
            authored.world_id == item.id && other.environment()!.terrain(authored.terrain_id) != null) &&
            other.environment()!.validate().Length == 0, "Reusing a selected world preserves and remaps its terrain");
        updated = Current().copy();
        string regionId = updated.region_at(new Vector2(-15, 10));
        foreach (var region in updated.regions.Where(region => region["id"].AsString() == regionId))
            region["locked"] = true;
        KiwiWorldSession.update(session, id, updated);
        var rejected = updated.copy();
        rejected.roads[0]["width"] = 12.0;
        result = KiwiWorldSession.update(session, id, rejected);
        Check(result["errors"].AsStringArray().Length > 0 && Current().roads[0]["width"].AsDouble() == 10,
            "Locked regions reject conflicting road edits atomically");
        var pending = Current().copy();
        pending.render_distance = 2000;
        var work = WorldEdit.Request(session, id, pending, "Edit world");
        session.undo();
        await WorldEdit.Flush(session);
        var cancellation = (await work).AsGodotDictionary();
        Check(Current().render_distance != 2000 && cancellation.TryGetValue("cancelled", out Variant cancelled) && cancelled.AsBool(),
            "Undo cancels pending generation before touching history");

        pending = Current().copy();
        pending.render_distance = 2100;
        session._undo.Clear();
        session._redo.Clear();
        other._undo.Clear();
        other._redo.Clear();
        var closingWork = WorldEdit.Request(session, id, pending, "Edit while closing");
        long key = unchecked((long)session.GetInstanceId());
        session.Dispose();
        var closed = (await closingWork).AsGodotDictionary();
        Check(closed.TryGetValue("cancelled", out Variant released) && released.AsBool() && !WorldEdit.Pending.ContainsKey(key),
            "Closing a session cancels and releases its outstanding world job");
    }

    private static WorldSource Source(KiwiModelComponent item) => (WorldSource)KiwiWorldSession.source(item)!;
    private static KiwiEnvironmentTerrain Terrain(KiwiEnvironmentSession session, string id) =>
        (KiwiEnvironmentTerrain)session.environment()!.terrain(id)!;
    private static Settings First(Godot.Collections.Array<Settings> entries) => entries[0];
    private static Vector3[] Street(Settings layout) => layout["roads"].AsGodotArray()[0].AsGodotDictionary()["points"].AsVector3Array();
    private static long ForestVariantSeed(WorldSource source) =>
        First(source.forests)["variants"].AsGodotArray()[0].AsGodotDictionary()["settings"].AsGodotDictionary()["seed"].AsInt64();

    private void Seed()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session)!;
        var source = WorldRecipes.configure(Source(world), "Rural Countryside")["source"].As<WorldSource>();
        var before = KiwiWorldSettlement.layout(source);
        var next = (WorldSource)WorldSeed.apply(source, 987);
        var after = KiwiWorldSettlement.layout(next);
        Check(source.seed == 1 && next.seed == 987 && First(next.settlements)["center"].Equals(First(source.settlements)["center"]) &&
            !Street(before).SequenceEqual(Street(after)), "Reseeding changes organic streets and keeps authored placement");
        Check(First(next.forests)["seed"].AsInt64() == 987 && ForestVariantSeed(next) != ForestVariantSeed(source) &&
            First(next.prop_rules)["seed"].AsInt64() == 987, "Seed updates linked vegetation and prop streams");
        var custom = source.copy();
        First(custom.settlements)["seed"] = 42;
        First(custom.forests)["seed"] = 55;
        First(custom.prop_rules)["seed"] = 66;
        var retained = (WorldSource)WorldSeed.apply(custom, 123);
        Check(First(retained.settlements)["seed"].AsInt32() == 42 && First(retained.forests)["seed"].AsInt32() == 55 &&
            First(retained.prop_rules)["seed"].AsInt32() == 66, "Explicit local seed overrides survive global reseeding");
        Check(Street(KiwiWorldSettlement.layout(WorldSeed.apply(source, 987))).SequenceEqual(Street(after)),
            "Reapplying the same seed reproduces street geometry");
    }

    private void Sites()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, Vector3.Zero, true)!;
        var source = (WorldSource)KiwiWorldSettlement.create(Source(world), Vector3.Zero);
        source.settlements[0]["radius"] = 24.0;
        source = (WorldSource)KiwiWorldSettlement.create(source, Vector3.Zero);
        source.settlements[1]["radius"] = 16.0;
        source.exclusions.Add(new Settings
        {
            ["polygon"] = new Vector2[] { new(-128, -128), new(0, -128), new(0, 128), new(-128, 128) }, ["protected"] = true
        });
        source.terrain_field = KiwiWorldTerrainField.capture(session, world.id, source)["field"].As<WorldTerrainField>();
        var first = KiwiWorldSites.find(source, 1);
        var second = KiwiWorldSites.find(source, 1);
        Check(first["error"].AsString().Length == 0 && first["position"].Equals(second["position"]), "Site suitability is deterministic");
        var point = first["position"].AsVector3();
        var footprint = new Rect2(new Vector2(point.X, point.Z) - Vector2.One * 16, Vector2.One * 32);
        Check(point.X >= 16 && !footprint.Grow(6).Intersects(new Rect2(-24, -24, 48, 48).Grow(6)),
            "Site footprint clears existing settlements and protected land");
        var terrain = Terrain(session, source.terrain_id);
        terrain.hydrology = new KiwiTerrainHydrology
        {
            automatic_rivers = false, automatic_lakes = false, ocean_enabled = true, sea_level = 1
        };
        terrain.prepare_water();
        source.terrain_field = KiwiWorldTerrainField.capture(session, world.id, source)["field"].As<WorldTerrainField>();
        Check(KiwiWorldSites.find(source, 1)["error"].AsString().Length != 0, "Flooded terrain is rejected");
        var cancelled = KiwiWorldSites.find(source, 1, Callable.From(() => true));
        Check(cancelled.TryGetValue("cancelled", out var status) && status.AsBool(), "Site analysis supports cancellation");
        source = source.copy();
        source.settlements[1]["radius"] = 200.0;
        Check(KiwiWorldSites.find(source, 1)["error"].AsString().Length != 0, "Oversized footprints report that they cannot fit");
    }

    private void OwnedTerrain()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, new Vector3(20, 4, 30), true)!;
        string worldId = world.id;
        var source = Source(world);
        string terrainId = source.terrain_id;
        var ground = session.document.component(terrainId);
        Check(session.document.components.Count == 2 && ground != null && source.owned_terrain_id == terrainId && ground.parent_id == worldId,
            "A new world owns one native terrain in its hierarchy");
        Check(Terrain(session, terrainId).dimensions == source.dimensions &&
            session.document.world_transform(ground!).Origin == new Vector3(20, 4, 30), "Terrain matches world dimensions and coordinates");
        Check(session.environment()!.component_kind(worldId) == "group" && world.mesh!.bounds().Size.X == 256,
            "Group bounds are a framing proxy");
        session.undo();
        bool empty = session.document.components.Count == 0;
        session.redo();
        Check(empty && session.document.components.Count == 2 && session.environment()!.validate().Length == 0,
            "World and terrain creation undo and redo as one operation");
        session.selected = new() { worldId };
        session.duplicate_selected();
        var copy = session.primary()!;
        var copiedSource = Source(copy);
        Check(copiedSource.owned_terrain_id != terrainId && copiedSource.terrain_id == copiedSource.owned_terrain_id &&
            session.document.component(copiedSource.owned_terrain_id)?.parent_id == copy.id, "Duplicating remaps terrain ownership");
        session.selected = new() { copy.id };
        session.delete_selected();
        Check(session.document.component(copiedSource.owned_terrain_id) == null && session.document.component(terrainId) != null,
            "Deleting a world removes its own terrain");

        using var other = new KiwiEnvironmentSession();
        string existing = other.add_terrain()!.id;
        var linked = KiwiWorldSession.add(other, Vector3.Zero, true)!;
        var linkedSource = Source(linked);
        Check(linkedSource.terrain_id == existing && linkedSource.owned_terrain_id.Length == 0 && other.document.components.Count == 2,
            "An existing terrain remains externally linked");
        other.selected = new() { linked.id };
        other.delete_selected();
        Check(other.document.component(existing) != null, "Deleting a world preserves externally linked terrain");

        using var starter = new KiwiEnvironmentSession();
        string starterId = starter.add_terrain()!.id;
        var upgraded = KiwiWorldSession.add(starter, Vector3.Zero, true, true)!;
        string upgradedId = upgraded.id;
        Check(Source(upgraded).owned_terrain_id == starterId && Terrain(starter, starterId).dimensions == new Vector2(256, 256) &&
            starter.document.component(starterId)!.parent_id == upgradedId, "Starter terrain expands without duplicating the ground");
        starter.undo();
        Check(starter.document.component(upgradedId) == null && starter.document.component(starterId)!.parent_id.Length == 0 &&
            Terrain(starter, starterId).dimensions == new Vector2(32, 32), "Undo restores terrain dimensions and original ownership");
    }

    private void TerrainField()
    {
        using var session = new KiwiEnvironmentSession();
        string id = session.add_terrain()!.id;
        var terrain = Terrain(session, id);
        terrain.resolution = 257;
        terrain.dimensions = new Vector2(64, 64);
        terrain.amplitude = 2;
        terrain.prepare();
        var world = KiwiWorldSession.add(session)!;
        var source = Source(world).copy();
        source.terrain_id = id;
        var result = KiwiWorldTerrainField.capture(session, world.id, source);
        var field = result["field"].As<WorldTerrainField>();
        var direct = KiwiWorldTerrain.sample(KiwiWorldTerrain.context(session, world.id, source), Vector2.Zero);
        Check(result["error"].AsString().Length == 0 && field.resolution == 129 && field.heights.Length == 129 * 129,
            "World snapshots keep a bounded CPU height field");
        double oldHeight = field.sample(Vector2.Zero)["height"].AsDouble();
        Check(Math.Abs(oldHeight - (direct["height"].AsDouble() - .03)) < .0001, "Snapshot matches real terrain coordinates");
        WorldTerrainField Capture() => KiwiWorldTerrainField.capture(session, world.id, source)["field"].As<WorldTerrainField>();
        Check(Capture() == field && field.valid(session), "Unchanged jobs share the immutable height field");
        var samples = terrain.edits;
        samples[128 + 128 * 257] += 2;
        terrain.edits = samples;
        terrain.revision++;
        Check(!field.valid(session) && Math.Abs(field.sample(Vector2.Zero)["height"].AsDouble() - oldHeight) < .0001,
            "Sculpting invalidates the dependency without mutating active worker data");
        var fresh = Capture();
        Check(fresh != field && Math.Abs(fresh.sample(Vector2.Zero)["height"].AsDouble() - oldHeight - 2) < .0001,
            "A fresh snapshot includes sculpt changes");
        world.transform = new Transform3D(world.transform.Basis, new Vector3(5, 3, 7));
        var moved = Capture();
        direct = KiwiWorldTerrain.sample(KiwiWorldTerrain.context(session, world.id, source), Vector2.Zero);
        Check(!fresh.valid(session) && Math.Abs(moved.sample(Vector2.Zero)["height"].AsDouble() - (direct["height"].AsDouble() - .03)) < .0001,
            "World-relative height transforms follow the group position");
        Check(moved.sample(new Vector2(10000, 10000)).Count == 0 &&
            moved.sample(new Vector2(float.NaN, 0)).Count == 0,
            "Out-of-bounds and non-finite height queries return a missing surface");
        Check(moved.water_at_uv(new Vector2(-1, 0)).Count == 0, "Out-of-bounds water coordinates return no water");
        var ground = session.document.component(id)!;
        var savedGround = ground.transform;
        var savedWorld = world.transform;
        var tilt = new Transform3D(new Basis(Vector3.Right, .3f), Vector3.Zero);
        ground.transform = tilt * savedGround;
        world.transform = tilt * savedWorld;
        Check(!moved.valid(session) && KiwiWorldTerrainField.capture(session, world.id, source)["error"].AsString().Length > 0,
            "A common tilt invalidates an otherwise unchanged relative terrain transform");
        ground.transform = savedGround;
        world.transform = savedWorld;

        using var cache = new Settings();
        using var smallA = new WorldTerrainField { heights = new float[16] };
        using var smallB = new WorldTerrainField { native_base = new float[16] };
        using var large = new WorldTerrainField { native_base = new float[40] };
        smallA.heights[0] = 7;
        WorldTerrainFieldOperations.StoreCached(cache, 1, smallA, 96);
        WorldTerrainFieldOperations.StoreCached(cache, 2, smallB, 96);
        Check(cache.Count == 1 && cache.ContainsKey(2) && WorldTerrainFieldOperations.CacheBytes(cache) == 64 &&
            smallA.heights[0] == 7, "Byte-budget eviction preserves a worker's older immutable field");
        WorldTerrainFieldOperations.StoreCached(cache, 3, large, 96);
        Check(!cache.ContainsKey(3) && WorldTerrainFieldOperations.CacheBytes(cache) == 64,
            "A field larger than the entire cache budget is returned uncached");
    }

    private async Task MeshOverrides()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session)!;
        string worldId = world.id;
        var source = (WorldSource)KiwiWorldSession.add_road(Source(world), new Vector3(-25, 0, 5), new Vector3(25, 0, 5));
        async Task<bool> Generate() =>
            (await WorldEdit.Request(session, worldId, source, "Edit world")).AsGodotDictionary()["errors"].AsStringArray().Length == 0;
        bool generated = await Generate();
        var road = session.document.components.First(component => component.parameters.ContainsKey("world_road"));
        Check(generated && road.parameters["world_mesh_version"].AsInt32() == 2,
            "Installed geometry records UV and material-slot baselines");
        string roadId = road.id;
        session.action("Edit road UV", Callable.From(() =>
        {
            var uv = road.mesh!.uv[0];
            uv[0] += new Vector2(.25f, .5f);
            road.mesh.uv[0] = uv;
        }));
        using var authored = road.mesh!.copy_mesh();
        KiwiModelMesh Current() => session.document.component(roadId)!.mesh!;
        bool EqualUv() => authored.uv.Count == Current().uv.Count && Enumerable.Range(0, authored.uv.Count)
            .All(face => Current().uv[face].SequenceEqual(authored.uv[face]));
        source = Source(session.document.component(worldId)!).copy();
        source.roads[0]["width"] = source.roads[0]["width"].AsDouble() + 2;
        Check(await Generate() && EqualUv() && Current().vertices.SequenceEqual(authored.vertices),
            "Regeneration preserves a manually edited UV mesh despite changed road dimensions");
        source = Source(session.document.component(worldId)!).copy();
        source.render_distance += 100;
        Check(await Generate() && EqualUv(), "Further regeneration recognizes the same UV override");
        session.undo();
        session.redo();
        Check(EqualUv(), "Undo and redo preserve explicit mesh overrides");
    }
}
