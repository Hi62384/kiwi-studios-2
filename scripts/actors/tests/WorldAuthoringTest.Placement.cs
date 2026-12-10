using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    private static bool Connected(Settings graph, string first, string last)
    {
        if (graph.TryGetValue("node_aliases", out Variant value))
        {
            var aliases = value.AsGodotDictionary();
            if (aliases.TryGetValue(first, out var from)) first = from.AsString();
            if (aliases.TryGetValue(last, out var to)) last = to.AsString();
        }
        var edges = graph["edges"].AsGodotArray().Select(edge => edge.AsGodotDictionary()).ToArray();
        var visited = new HashSet<string>(StringComparer.Ordinal) { first };
        var queue = new Queue<string>();
        queue.Enqueue(first);
        while (queue.TryDequeue(out var current))
        {
            if (current == last) return true;
            foreach (var edge in edges)
            {
                string from = edge["from"].AsString(), to = edge["to"].AsString();
                string next = from == current ? to : to == current ? from : "";
                if (next.Length > 0 && visited.Add(next)) queue.Enqueue(next);
            }
        }
        return false;
    }

    private async Task AutomaticConnections()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, Vector3.Zero, true)!;
        string id = world.id;
        KiwiModelComponent Owner() => session.document.component(id)!;
        WorldSource Current() => Source(Owner());
        GArray Connections() => Owner().parameters["world_connections"].AsGodotArray();
        async Task<Settings> Request(Resource source, string label = "Edit world") =>
            (await WorldEdit.Request(session, id, source, label)).AsGodotDictionary();
        var source = (WorldSource)KiwiWorldSettlement.create(Source(world), new Vector3(-70, 0, 0));
        source = (WorldSource)KiwiWorldSettlement.create(source, new Vector3(70, 0, 0));
        foreach (var town in source.settlements)
        {
            town["radius"] = 16.0;
            town["blocks"] = 1;
            town["height_max"] = 1;
        }
        try
        {
            using var dry = await Request(source);
            var roads = Connections();
            Check(dry["errors"].AsStringArray().Length == 0 && roads.Count == 1 && roads[0].AsGodotDictionary()["bridges"].AsInt32() == 0,
                "Two dry settlements generate one connecting road");
            if (roads.Count == 0) return;
            var record = roads[0].AsGodotDictionary();
            var connection = record["roads"].AsGodotArray();
            Check(Connected(Owner().parameters["world_graph"].AsGodotDictionary(), connection[0].AsGodotDictionary()["from"].AsString(),
                    connection[^1].AsGodotDictionary()["to"].AsString()), "Connections share graph topology with both settlements");
            using var editable = await Request(KiwiWorldConnections.make_editable(Current(), record));
            Check(editable["errors"].AsStringArray().Length == 0 && Current().roads.Count > 0 && Connections().Count == 0,
                "Promoting the connection gives editable roads");
            session.undo();
            Check(Current().roads.Count == 0 && Connections().Count == 1, "Promotion undoes atomically");

            var terrain = Terrain(session, Current().terrain_id);
            var water = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false };
            water.manual_rivers.Add(new Settings { ["id"] = "river", ["points"] = new[] { new Vector3(0, 0, -128), new Vector3(0, 0, 128) },
                ["width"] = 12.0, ["depth"] = 1.0, ["follow_terrain"] = false });
            terrain.hydrology = water;
            terrain.prepare_water();
            using var bridge = await Request(Current().copy(), "Bridge settlements over river");
            var records = Connections();
            Check(bridge["errors"].AsStringArray().Length == 0 && records.Count == 1 &&
                records[0].AsGodotDictionary()["bridges"].AsInt32() > 0, "A real river produces an elevated bridge with approach ramps");
            var field = (WorldTerrainField)Current().terrain_field!;
            var bridgeRoads = records.Count == 0 ? new GArray() : records[0].AsGodotDictionary()["roads"].AsGodotArray();
            bool cleared = bridgeRoads.SelectMany(road => road.AsGodotDictionary()["points"].AsVector3Array()).All(point =>
            {
                var sample = field.sample(new Vector2(point.X, point.Z));
                return !sample.TryGetValue("water", out Variant wet) || !wet.AsBool() || point.Y > sample["water_level"].AsDouble() + 0.6;
            });
            var piers = session.document.components.Where(item => item.title == "Supports" && item.mesh != null).ToArray();
            Check(cleared && piers.Length > 0 && piers.All(item => item.mesh!.bounds().Position.Y < 0),
                "Bridge decks clear real water and pylons reach the riverbed");
            double previous = field.sample(Vector2.Zero)["water_level"].AsDouble();
            water.manual_rivers[0].AsGodotDictionary()["points"] = new[] { new Vector3(0, -0.1f, -128), new Vector3(0, -0.1f, 128) };
            terrain.prepare_water();
            Check(!field.valid(session) && Math.Abs(field.sample(Vector2.Zero)["water_level"].AsDouble() - previous) < 0.001,
                "Changing water invalidates the dependency without mutating its captured snapshot");
            var disabled = Current().copy();
            disabled.connection_bridges = false;
            using var barrier = await Request(disabled);
            Check(barrier["errors"].AsStringArray().Length == 0 && Connections().Count == 0 && barrier["warnings"].AsStringArray().Length > 0,
                "Disabling bridges reports a disconnected barrier");
        }
        finally
        {
            await WorldEdit.Flush(session);
            session._undo.Clear();
            session._redo.Clear();
        }
    }

    private async Task Occupancy()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, new Vector3(10, 2, 7), true)!;
        string id = world.id;
        string houseId = BuildingSession.add(session, new Vector3(15, 2, 7))!.id;
        using(var stepped=BuildingSource.rectangular(6,8,2))
        {
            stepped.floors[1]["footprint"]=new Vector2[]{new(-3,-4),new(8,-4),new(8,4),new(-3,4)};
            var projected=WorldPlacementOperations.ProjectBuildingFootprint(stepped,Transform3D.Identity);
            Check(Geometry2D.IsPointInPolygon(new Vector2(7,0),projected),
                "An upper-storey extension reserves its projected area rather than only the ground-floor outline");
        }
        var bend=WorldTerrainOperations.ResampleLinear(new[]{Vector3.Zero,new Vector3(10,0,0),new Vector3(10,0,10)});
        Check(bend.Length==11&&bend.All(point=>Math.Abs(point.Z)<.001f||Math.Abs(point.X-10)<.001f),
            "Terrain fitting preserves an already-authored sharp polyline corner");
        WorldSource Current() => Source(session.document.component(id)!);
        async Task<bool> Apply(Resource authored) =>
            (await WorldEdit.Request(session, id, authored, "Update placement")).AsGodotDictionary()["errors"].AsStringArray().Length == 0;
        var planted = (WorldSource)KiwiWorldForests.create(Current(), Vector3.Zero);
        planted.forests[0]["budget"] = 200;
        bool applied = await Apply(planted);
        var occupied = Current().occupied;
        Check(applied && occupied.Count == 1 && occupied[0]["owner"].AsString() == houseId,
            "An independent building adds one native footprint");
        if (occupied.Count == 0) return;
        Vector2[] polygon = occupied[0]["polygon"].AsVector2Array();
        Vector2 center = polygon.Aggregate(Vector2.Zero, (total, point) => total + point) / polygon.Length;
        Check(center.DistanceTo(new Vector2(5, 0)) < 0.01, "Footprint is expressed in the owning world's coordinates");
        bool clear = true;
        int count = 0;
        foreach (Variant value in session.environment()!.component_settings.Values)
        {
            var settings = value.AsGodotDictionary();
            if (!settings.TryGetValue("scatter", out Variant scatter) || scatter.AsGodotObject() is not KiwiEnvironmentScatter rules)
                continue;
            using var placed = rules.generate(session.environment()!.terrain(rules.terrain_id));
            count += placed["count"].AsInt32();
            foreach (Variant row in placed["placements"].AsGodotDictionary().Values)
            {
                Vector3 point = row.AsGodotDictionary()["transform"].AsTransform3D().Origin;
                clear &= !Geometry2D.IsPointInPolygon(new Vector2(point.X, point.Z), polygon);
            }
        }
        Check(count > 100 && clear, "Forest layers avoid the building footprint");

        var house = session.document.component(houseId)!;
        house.transform = new Transform3D(house.transform.Basis, house.transform.Origin + Vector3.Right * 20);
        applied = await Apply(Current().copy());
        Check(applied && !Current().occupied[0]["polygon"].AsVector2Array().SequenceEqual(polygon), "Moving the building invalidates its placement mask");
        session.undo();
        Check(Current().occupied[0]["polygon"].AsVector2Array().SequenceEqual(polygon), "Occupancy updates undo as a transaction");
        var disabled = Current().copy();
        disabled.respect_existing_objects = false;
        applied = await Apply(disabled);
        Check(applied && Current().occupied.Count == 0, "Existing-structure reservation can be disabled");
        var town = (WorldSource)KiwiWorldSettlement.create(Current(), Vector3.Zero);
        town.respect_existing_objects = true;
        applied = await Apply(town);
        var generated = session.document.components.FirstOrDefault(item => item.parameters.ContainsKey("architecture_source") &&
            item.parameters.TryGetValue("world_owner", out Variant owner) && owner.AsString() == id);
        Check(applied && generated != null, "Procedural settlements coexist with independent structures");
        if (generated != null)
        {
            string building = generated.id;
            generated.transform = new Transform3D(generated.transform.Basis, generated.transform.Origin + Vector3.Right * 0.25f);
            applied = await Apply(Current().copy());
            Check(applied && session.document.component(building) != null, "A manually moved generated building keeps its plot");
        }

        const string path = "user://world_occupancy.res";
        try
        {
            Error saved = ResourceSaver.Save(session.environment(), path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded != null && Source(loaded.component(id)!).occupied.Count > 0,
                "Save reopens editable reservations and their footprint state");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            session._undo.Clear();
            session._redo.Clear();
        }
    }
}
