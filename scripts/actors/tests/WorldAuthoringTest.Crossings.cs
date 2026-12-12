using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldAuthoringTest
{
    private async Task RoadSections()
    {
        var points = KiwiRoadGeometry.sample(new Vector3[] { new(-25, 0, 0), new(0, 1, 8), new(25, 2, 0) });
        foreach (var option in KiwiRoadSection.types_options())
        {
            string type = option.AsString();
            var profile = KiwiRoadSection.defaults(type);
            var mesh = KiwiRoadSection.build(points, profile);
            Check(ErrorsEmpty(mesh) && KiwiRoadSection.validate(profile).Length == 0 && mesh.All(part =>
                part.Value.AsGodotObject() is not KiwiModelMesh generated || generated.validate().Length == 0 &&
                (part.Key.AsString() == "markings" || KiwiDestructionGeometry.closed(generated))),
                $"{type} cross-section has valid solid geometry and UVs");
        }
        var standard = KiwiRoadSection.build(points, KiwiRoadSection.defaults());
        Check(standard.ContainsKey("sidewalks") && standard.ContainsKey("curbs") && standard.ContainsKey("shoulders") &&
            standard.ContainsKey("markings") && standard["surface"].As<KiwiModelMesh>().bounds().Size.Y > 2,
            "Residential road has solid thickness, kerbs, sidewalks, shoulders and lane markings");
        var highway = KiwiRoadSection.build(points, KiwiRoadSection.defaults("Highway"));
        Check(!highway.ContainsKey("sidewalks") && !highway.ContainsKey("curbs") && highway.ContainsKey("markings"),
            "Highways generate their own cross section");
        var dirt = KiwiRoadSection.defaults("Dirt Road");
        var unpaved = KiwiRoadSection.build(points, dirt);
        Check(!unpaved.ContainsKey("markings") && !unpaved.ContainsKey("sidewalks"), "Unpaved roads omit lane markings and sidewalks");
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session)!;
        string id = world.id;
        var first = KiwiWorldSession.add_road(Source(world), new Vector3(-40, 0, 0), new Vector3(40, 0, 0));
        var second = KiwiWorldSession.add_road(first, new Vector3(0, 0, -40), new Vector3(0, 0, 40));
        var result = (await WorldEdit.Request(session, id, second, "Edit world")).AsGodotDictionary();
        var junctions = session.document.components.Where(item => item.title.StartsWith("Junction ", StringComparison.Ordinal)).ToArray();
        Check(ErrorsEmpty(result) && junctions.Length >= 3 && junctions.All(item => item.mesh!.validate().Length == 0 &&
            KiwiDestructionGeometry.closed(item.mesh)), "Junction details form closed solids around open road mouths");
        int components = session.document.components.Count;
        session.undo();
        bool undone = session.document.components.Count == 1;
        session.redo();
        Check(undone && session.document.components.Count == components, "Roads and junctions undo as one change");
        var material = KiwiRoadSection.material(Source(session.document.component(id)!), dirt) as StandardMaterial3D;
        Check(material?.AlbedoColor == new Color("786147"), "Each profile resolves its authored material");
        var invalid = KiwiRoadSection.defaults();
        invalid["shoulder"] = double.PositiveInfinity;
        Check(KiwiRoadSection.validate(invalid).Length > 0, "Non-finite dimensions are rejected before mesh generation");
    }

    private async Task Crossings()
    {
        using var session = new KiwiEnvironmentSession();
        var ground = session.add_terrain()!;
        string terrainId = ground.id;
        var terrain = Terrain(session, terrainId);
        terrain.resolution = 33;
        terrain.dimensions = new Vector2(32, 32);
        terrain.amplitude = 0;
        terrain.generation = new KiwiTerrainGenerator
        {
            profile = 0, layers = new GArray
            {
                new Settings { ["id"] = "hill", ["type"] = "Mesa", ["height"] = 8.0, ["width"] = 8.0, ["length"] = 8.0, ["center"] = Vector2.Zero }
            }
        };
        terrain.prepare();
        var world = KiwiWorldSession.add(session)!;
        string id = world.id;
        var source = Source(world).copy();
        source.terrain_id = terrainId;
        source = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(-14, 0, 3), new Vector3(14, 0, 3));
        source.roads[0]["width"] = 4.0;
        source.roads[0]["mode"] = "Bridge";
        source.roads[0]["pier_height"] = 6.0;
        var bridge = KiwiRoadNetwork.generate(source);
        var parts = bridge["document"].As<KiwiModelDocument>().components;
        var decks = parts.Where(part => part.parameters.ContainsKey("world_road")).ToArray();
        var supports = parts.Where(part => part.title == "Supports").ToArray();
        Check(ErrorsEmpty(bridge) && decks.Length > 0 && supports.Length > 0 && parts.Any(part => part.title == "Railings") &&
            decks.All(part => part.mesh!.bounds().Size.Y > .25 && KiwiDestructionGeometry.closed(part.mesh)) &&
            supports.All(part => part.mesh!.bounds().Size.Y > 5), "Bridge generates closed decks, support piers and railings");
        using var structures = new RoadStructureOperations();
        using var crossSections = new Settings();
        Vector3[] ramp = { new(-10, 8, 0), new(10, 14, 0) };
        static float Height(Vector2 point) => .2f * point.X + .06f * point.Y;
        Settings Footing(Vector2 point) => new() { ["height"] = Height(point) };
        using var denseBridge = structures.BuildBridge(ramp, 4, 6, 4, Footing, crossSections);
        using var wideBridge = structures.BuildBridge(ramp, 4, 6, 10, Footing, crossSections);
        var densePiers = denseBridge["supports"].As<KiwiModelMesh>();
        var widePiers = wideBridge["supports"].As<KiwiModelMesh>();
        bool grounded = densePiers.vertices.Chunk(8).All(corners =>
        {
            float x = corners.Average(point => point.X), z = corners.Average(point => point.Z);
            float bottom = corners.Min(point => point.Y), top = corners.Max(point => point.Y);
            var basePoints = corners.Where(point => Mathf.IsEqualApprox(point.Y, bottom));
            var topPoints = corners.Where(point => Mathf.IsEqualApprox(point.Y, top));
            var baseXZ = basePoints.Select(point => new Vector2(point.X, point.Z)).ToHashSet();
            return Mathf.IsEqualApprox(bottom, Height(new Vector2(x, z))) &&
                Mathf.IsEqualApprox(top, 8 + (x + 10) * .3f - .3f) &&
                baseXZ.SetEquals(topPoints.Select(point => new Vector2(point.X, point.Z)));
        });
        Check(grounded && densePiers.vertices.Length > widePiers.vertices.Length && widePiers.vertices.Length > 0 &&
            KiwiDestructionGeometry.closed(densePiers), "Sloped bridges honor pier spacing and use upright terrain-matched foundations");

        source.roads[0]["mode"] = "Ground";
        using var terrainOperations = new WorldTerrainOperations();
        using var plannedTunnel = terrainOperations.tunnel_terrain(session, id, source, 0);
        var automaticTunnel = plannedTunnel.TryGetValue("source", out var tunnelSource) ? tunnelSource.As<WorldSource>() : null;
        Check(automaticTunnel?.roads[0]["mode"].AsString() == "Tunnel" &&
            source.roads[0]["mode"].AsString() == "Ground",
            "A ground road through the hill can plan a tunnel without changing the authored source");
        if (automaticTunnel != null) source = automaticTunnel;
        else source.roads[0]["mode"] = "Tunnel";
        async Task<Settings> Update(WorldSource value, string label) => (await WorldEdit.Request(session, id, value, label)).AsGodotDictionary();
        var result = await Update(source, "Excavate road tunnel");
        KiwiEnvironmentTerrain Current() => Terrain(session, terrainId);
        terrain = Current();
        Check(ErrorsEmpty(result) && terrain.caves.Count == 1 && terrain.volume_chunks.Count > 0, "Tunnel generation excavates native terrain volume");
        var cave = terrain.caves[0].As<KiwiTerrainCave>();
        cave.prepare();
        Check(cave.distance(new Vector3(0, 2.3f, 3)) < 0 && cave.paths[0][0].X < -14, "The open void follows the road through hillside entrances");
        var portals = session.document.components.Where(part => part.title == "Tunnel portals").ToArray();
        foreach (var portal in portals)
            Check(portal.mesh?.faces.Count > 0, "Tunnel portal has native open architectural geometry");
        Check(portals.Length > 0, "Portals are generated at actual road ends");
        var lining=session.document.components.SingleOrDefault(part=>part.title=="Tunnel lining");
        Check(lining?.mesh!=null&&lining.mesh.validate().Length==0&&KiwiDestructionGeometry.closed(lining.mesh),
            "Excavation includes a closed editable tunnel wall and ceiling lining");
        if(lining?.mesh!=null)
        {
            var bounds=lining.mesh.bounds();
            Check(bounds.Size.Y>3&&bounds.Size.X>0&&bounds.Size.Z>4,"Lining encloses the usable road passage");
        }

        WorldSource CurrentSource() => Source(session.document.component(id)!);
        session.undo();
        Check(Current().caves.Count == 0 && CurrentSource().roads.Count == 0, "Undo removes the road and excavation together");
        session.redo();
        Check(Current().caves.Count == 1 && Current().volume_chunks.Count > 0, "Redo restores road data and volume");
        session.selected = new() { id };
        session.delete_selected();
        Check(session.document.component(id) == null && Current().caves.Count == 0, "Deleting a world removes its owned excavation");
        session.undo();
        Check(session.document.component(id) != null && Current().caves.Count == 1, "Undo restores the editable road and terrain openings");

        var next = CurrentSource().copy();
        next.roads[0]["mode"] = "Ground";
        result = await Update(next, "Remove tunnel");
        Check(ErrorsEmpty(result) && Current().caves.Count == 0 && Current().volume_chunks.Count == 0,
            "Replacing a tunnel with a ground road restores the original terrain");
        next = CurrentSource().copy();
        var road = next.roads[0];
        road["mode"] = "Tunnel";
        var points = Points(road);
        points[0] = new Vector3(-2, 0, 3);
        road["points"] = points;
        next.nodes[road["from"]] = points[0];
        result = await Update(next, "Attempt buried entrance");
        Check(!ErrorsEmpty(result) && Current().caves.Count == 0, "Buried entrances are rejected atomically");
        await AutomaticWaterCrossing();
        await AutomaticRoadOverpass();
        await DiamondInterchange();
        await Roundabout();
    }

    private async Task AutomaticRoadOverpass()
    {
        using var session = new KiwiEnvironmentSession();
        var terrainItem = session.add_terrain()!;
        var terrain = Terrain(session, terrainItem.id);
        terrain.resolution = 65;
        terrain.dimensions = new Vector2(144, 144);
        terrain.prepare();
        var world = KiwiWorldSession.add(session)!;
        var source = Source(world).copy();
        source.terrain_id = terrainItem.id;
        source = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(-65, .03f, 0), new Vector3(65, .03f, 0));
        source = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(0, .03f, -45), new Vector3(0, .03f, 45));
        using var operations = new WorldTerrainOperations();
        var planned = operations.bridge_roads(session, world.id, source, 0);
        var next = planned.TryGetValue("source", out var value) ? value.As<WorldSource>() : null;
        Check(next?.roads.Count == 4, "A crossing between authored roads produces an overpass with two approaches");
        if (next?.roads.Count != 4) return;
        var elevated = next.roads[1];
        var clearances = elevated["pier_clearances"].AsGodotArray().Select(value => value.AsRect2()).ToArray();
        Check(elevated["mode"].AsString() == "Bridge" && Points(elevated).Where(point => Math.Abs(point.X) < 3)
            .All(point => point.Y >= 5.2f) && Points(next.roads[3]).SequenceEqual(Points(source.roads[1])),
            "The overpass clears the lower road while leaving its authored path in place");
        var report = (await WorldEdit.Request(session, world.id, next, "Build road overpass")).AsGodotDictionary();
        var piers = session.document.components.Where(item => item.title == "Supports" && item.mesh != null)
            .SelectMany(item => item.mesh!.vertices).ToArray();
        Check(ErrorsEmpty(report) && clearances.Length > 0 && piers.Length > 0 &&
            piers.All(point => !clearances.Any(rect => rect.HasPoint(new Vector2(point.X, point.Z)))),
            "The native overpass leaves the lower road clear of support piers");
        session.undo();
        bool removed = !session.document.components.Any(item => item.title == "Supports");
        session.redo();
        Check(removed && session.document.components.Any(item => item.title == "Supports"),
            "Undo and redo includes the entire generated overpass");
    }

    private async Task DiamondInterchange()
    {
        using var session=new KiwiEnvironmentSession();
        var ground=session.add_terrain()!;var terrain=Terrain(session,ground.id);
        terrain.resolution=65;terrain.dimensions=new Vector2(256,256);terrain.amplitude=0;terrain.prepare();
        var world=KiwiWorldSession.add(session)!;var source=Source(world).copy();source.terrain_id=ground.id;
        source=(WorldSource)KiwiWorldSession.add_road(source,new Vector3(-110,6.03f,0),new Vector3(110,6.03f,0));
        source=(WorldSource)KiwiWorldSession.add_road(source,new Vector3(0,.03f,-110),new Vector3(0,.03f,110));
        source.roads[0]["mode"]="Bridge";
        using var operations=new WorldTerrainOperations();
        using var planned=operations.diamond_interchange(session,world.id,source,0,1);
        var next=planned.TryGetValue("source",out var value)?value.As<WorldSource>():null;
        Check(next?.roads.Count==10&&source.roads.Count==2,"Diamond planning adds four ramps and four main-road sections without mutating its input");
        if(next==null)return;
        var ramps=next.roads.Where(road=>road.ContainsKey("interchange_id")).ToArray();
        Check(ramps.Length==4&&ramps.All(ramp=>next.nodes.ContainsKey(ramp["from"])&&next.nodes.ContainsKey(ramp["to"])&&
            Points(ramp).Zip(Points(ramp).Skip(1)).All(pair=>Math.Abs(pair.First.Y-pair.Second.Y)<=.121f*
                new Vector2(pair.First.X-pair.Second.X,pair.First.Z-pair.Second.Z).Length())),
            "Every ramp shares authored junction nodes and obeys its maximum grade");
        var initial=(await WorldEdit.Request(session,world.id,source,"Install crossing")).AsGodotDictionary();
        var report=(await WorldEdit.Request(session,world.id,next,"Build diamond interchange")).AsGodotDictionary();
        Check(ErrorsEmpty(initial)&&ErrorsEmpty(report)&&session.document.components.Any(part=>part.title=="Supports"),
            "Interchange builds native road meshes and supports");
        if(ErrorsEmpty(report))Check(Connected(session.document.component(world.id)!.parameters["world_graph"].AsGodotDictionary(),source.roads[0]["from"].AsString(),source.roads[1]["to"].AsString()),
            "The two grade-separated main roads become one connected graph through the ramps");
        session.undo();Check(Source(session.document.component(world.id)!).roads.Count==2,"One undo restores the original crossing");
        session.redo();Check(Source(session.document.component(world.id)!).roads.Count==10,"Redo restores the editable interchange");
        using var curved=source.copy();
        curved.roads[0]["points"]=new[]{new Vector3(-110,12.03f,0),new Vector3(-65,12.03f,-5),new Vector3(0,12.03f,0),new Vector3(65,12.03f,5),new Vector3(110,12.03f,0)};
        curved.roads[1]["points"]=new[]{new Vector3(0,6.03f,-110),new Vector3(5,6.03f,-65),new Vector3(0,6.03f,0),new Vector3(-5,6.03f,65),new Vector3(0,6.03f,110)};
        foreach(var main in curved.roads){main["mode"]="Bridge";main["linear_profile"]=true;main["follow_terrain"]=false;var controls=Points(main);curved.nodes[main["from"]]=controls[0];curved.nodes[main["to"]]=controls[^1];}
        using var multi=operations.PlanDiamond(curved,0,1,point=>new Settings {["height"]=.03f});
        var stacked=multi.TryGetValue("source",out var stackedValue)?stackedValue.As<WorldSource>():null;
        Check(stacked?.roads.Count==10&&stacked.roads.Where(road=>road.ContainsKey("interchange_group")).Any(road=>Points(road).Length>2),
            "Curved, stacked bridge roads retain their original bends when split into editable sections");
        if(stacked!=null)
        {
            using var meshResult=KiwiRoadNetwork.generate(stacked);
            Check(ErrorsEmpty(meshResult)&&Connected(meshResult["document"].As<KiwiModelDocument>().component(world.id)!.parameters["world_graph"].AsGodotDictionary(),
                curved.roads[0]["from"].AsString(),curved.roads[1]["to"].AsString()),"Stacked interchange generates a connected native graph with collision-ready decks");
        }
        using var protectedSource=source.copy();protectedSource.exclusions.Add(new Settings {["id"]="protected-ramp",["protected"]=true,
            ["polygon"]=new Vector2[]{new(-40,-40),new(40,-40),new(40,40),new(-40,40)}});
        Check(operations.PlanDiamond(protectedSource,0,1,point=>new Settings {["height"]=.03f})["error"].AsString().Length>0,
            "Interchange rejects a protected ramp footprint");
    }

    private async Task Roundabout()
    {
        using var session=new KiwiEnvironmentSession();
        var world=KiwiWorldSession.add(session)!;var source=Source(world).copy();
        source=(WorldSource)KiwiWorldSession.add_road(source,new Vector3(-80,.03f,0),new Vector3(80,.03f,0));
        source=(WorldSource)KiwiWorldSession.add_road(source,new Vector3(0,.03f,-80),new Vector3(0,.03f,80));
        using var operations=new WorldTerrainOperations();
        using var plan=operations.roundabout(session,world.id,source,0,1);
        using var obstructed=operations.PlanRoundabout(source,0,1,point=>new Settings
            {["height"]=point.X>45&&Math.Abs(point.Y)<10?4.0:.03,["water"]=false});
        Check(HasError(obstructed),"Roundabout planning checks terrain along the retained approaches, not just the ring");
        var next=plan.TryGetValue("source",out var value)?value.As<WorldSource>():null;
        Check(next?.roads.Count==8&&source.roads.Count==2,"A four-way crossing converts to four approaches and four editable ring arcs");
        if(next==null)return;
        var ring=next.roads.Where(road=>road.GetValueOrDefault("one_way",false).AsBool()).ToArray();
        Check(ring.Length==4&&ring.All(road=>Points(road).All(point=>new Vector2(point.X,point.Z).Length()>10)),
            "Roundabout arcs form a one-way ring without occupying the center island");
        var initial=(await WorldEdit.Request(session,world.id,source,"Install crossroad")).AsGodotDictionary();
        var report=(await WorldEdit.Request(session,world.id,next,"Build roundabout")).AsGodotDictionary();
        var root=session.document.component(world.id)!;
        Check(ErrorsEmpty(initial)&&ErrorsEmpty(report)&&Connected(root.parameters["world_graph"].AsGodotDictionary(),
            source.roads[0]["from"].AsString(),source.roads[1]["to"].AsString()),"Roundabout integrates into the native graph and junction geometry");
        session.undo();Check(Source(session.document.component(world.id)!).roads.Count==2,"Roundabout is a single undoable edit");
        session.redo();Check(Source(session.document.component(world.id)!).roads.Count==8,"Redo restores the ring and approaches");
    }

    private async Task AutomaticWaterCrossing()
    {
        using var session = new KiwiEnvironmentSession();
        var ground = session.add_terrain()!;
        var terrain = Terrain(session, ground.id);
        terrain.resolution = 65;
        terrain.dimensions = new Vector2(64, 64);
        terrain.amplitude = 0;
        terrain.hydrology = new KiwiTerrainHydrology
        {
            automatic_lakes = false,
            automatic_rivers = false,
            manual_rivers = new GArray
            {
                new Settings
                {
                    ["id"] = "crossing-test-river",
                    ["points"] = new Vector3[] { new(0, 0, -30), new(0, 0, 30) },
                    ["width"] = 5.0, ["depth"] = 1.5, ["follow_terrain"] = false
                }
            }
        };
        terrain.prepare_water();
        var world = KiwiWorldSession.add(session)!;
        var source = Source(world).copy();
        source.terrain_id = ground.id;
        Vector3 left = new(-25, .03f, 0), right = new(25, .03f, 0);
        source = (WorldSource)KiwiWorldSession.add_road(source, left, right);
        source = (WorldSource)KiwiWorldSession.add_road(source, left, left + Vector3.Back * 10);
        string shared = source.roads[0]["from"].AsString();
        var dryPoints = Points(source.roads[1]);
        var original = (await WorldEdit.Request(session, world.id, source, "Add river roads")).AsGodotDictionary();
        Check(ErrorsEmpty(original), "The linked scene accepts a ground road crossing an authored river");
        using var operations = new WorldTerrainOperations();
        using var noWater = operations.bridge_water(session, world.id, source, 1);
        Check(noWater["error"].AsString().Contains("does not cross water") && source.roads.Count == 2,
            "Dry roads report no crossing and leave the source unchanged");
        using var planned = operations.bridge_water(session, world.id, source, 0);
        var parts = planned.TryGetValue("source", out var value) ? value.As<WorldSource>() : null;
        Check(parts != null && parts.roads.Count == 4, "Water crossing creates two approaches and a bridge");
        if (parts == null || parts.roads.Count != 4) return;
        var first = parts.roads[0];
        var bridge = parts.roads[1];
        var last = parts.roads[2];
        Check(first["mode"].AsString() == "Ground" && bridge["mode"].AsString() == "Bridge" &&
            last["mode"].AsString() == "Ground" && bridge["auto_piers"].AsBool() &&
            bridge["from"].AsString() == first["to"].AsString() && bridge["to"].AsString() == last["from"].AsString(),
            "The crossing joins the bridge to its approaches with shared nodes");
        Check(first["from"].AsString() == shared && Points(parts.roads[3]).SequenceEqual(dryPoints) &&
            Points(first)[0].IsEqualApprox(left) && Points(last)[^1].IsEqualApprox(right),
            "The crossing keeps existing node positions and leaves neighboring roads intact");
        static double Length(Vector3[] path) => path.Zip(path.Skip(1)).Sum(pair => pair.First.DistanceTo(pair.Second));
        Check(Math.Abs(bridge["distance_start"].AsDouble() - Length(Points(first))) < .001 &&
            Math.Abs(last["distance_start"].AsDouble() - Length(Points(first)) - Length(Points(bridge))) < .001,
            "Segment splitting preserves the running distance for road markings");
        var profile = Points(bridge);
        Check(profile.Max(point => point.Y) >= .7f && profile.Zip(profile.Skip(1)).All(pair =>
            Math.Abs(pair.First.Y - pair.Second.Y) <= .121f *
            new Vector2(pair.First.X - pair.Second.X, pair.First.Z - pair.Second.Z).Length()),
            "The bridge profile clears the river with bounded approach grades");
        var applied = (await WorldEdit.Request(session, world.id, parts, "Bridge water crossings")).AsGodotDictionary();
        Check(ErrorsEmpty(applied) && session.document.components.Any(item => item.title == "Supports" &&
            item.mesh != null && KiwiDestructionGeometry.closed(item.mesh)),
            "The resulting road generates durable support geometry with its terrain dependency");
        session.undo();
        bool twoOriginalRoads = Source(session.document.component(world.id)!).roads.Count == 2;
        session.redo();
        Check(twoOriginalRoads && Source(session.document.component(world.id)!).roads.Count == 4,
            "Automatic crossings undo and redo as one world edit");

        var ravine = Terrain(session, ground.id);
        ravine.hydrology = null;
        ravine.prepare_water();
        for (int x = 0; x < ravine.resolution; x++)
        {
            float horizontal = ravine.position(x, 0).X;
            float depth = 6 * Math.Max(0, 1 - Math.Abs(horizontal) / 9);
            for (int z = 0; z < ravine.resolution; z++) ravine.edits[x + z * ravine.resolution] = -depth;
        }
        ravine.revision++;
        using var dryScan = operations.bridge_water(session, world.id, source, 0);
        using var ravineScan = operations.bridge_terrain(session, world.id, source, 0);
        var bridged = ravineScan.TryGetValue("source", out var ravineSource) ? ravineSource.As<WorldSource>() : null;
        Check(dryScan["error"].AsString() == "This road does not cross water." && bridged != null &&
            bridged.roads[1]["mode"].AsString() == "Bridge" && Points(bridged.roads[1]).Any(point =>
                Math.Abs(point.X) < .5f && point.Y > -4),
            "The low-terrain option bridges a deep dry ravine without treating it as water");
        using var flatScan = operations.bridge_terrain(session, world.id, source, 1);
        Check(flatScan["error"].AsString().Contains("does not cross a deep enough terrain depression"),
            "The low-terrain option leaves a level road on the ground");
        using var noTunnel = operations.tunnel_terrain(session, world.id, source, 1);
        Check(noTunnel["error"].AsString().Contains("does not pass beneath enough terrain"),
            "Automatic tunnels reject a road without a hill to excavate");
    }

    private async Task Incremental()
    {
        using var session = new KiwiEnvironmentSession();
        var world = KiwiWorldSession.add(session, Vector3.Zero, true)!;
        string id = world.id;
        var town = KiwiWorldSettlement.create(Source(world), Vector3.Zero);
        var source = (WorldSource)KiwiWorldForests.create(town, Vector3.Zero, "Conifer Forest");
        source.forests[0]["budget"] = 30;
        async Task<Settings> Update(WorldSource value, string label) => (await WorldEdit.Request(session, id, value, label)).AsGodotDictionary();
        var result = await Update(source, "Generate town and forest");
        var building = session.document.components.LastOrDefault(item => item.parameters.ContainsKey("architecture_source"));
        var meshes = session.document.components.Where(item => Flag(item.parameters, "world_generated") &&
            (!item.parameters.TryGetValue("world_key", out var key) || !key.AsString().StartsWith(":forest:", StringComparison.Ordinal)))
            .ToDictionary(item => item.id, item => item.mesh);
        Check(ErrorsEmpty(result) && building != null && session.environment()!.validate().Length == 0,
            "Town and conifer forest share terrain and development masks");
        string buildingId = building!.id;
        var edited = building.parameters["architecture_source"].As<BuildingSource>();
        edited.baseboard_height = .12;
        long original = BuildingSession._source_key(edited);
        WorldSource EditSource() => Source(session.document.component(id)!).copy();
        source = EditSource();
        source.forests[0]["density"] = .5;
        result = await Update(source, "Thin forest");
        Check(ErrorsEmpty(result) && Flag(result, "development_reused") && meshes.All(entry =>
            session.document.component(entry.Key) is KiwiModelComponent item && item.mesh == entry.Value),
            "Forest edits reuse actual street and building geometry");
        Check(BuildingSession._source_key(session.document.component(buildingId)!.parameters["architecture_source"].As<Resource>()) == original,
            "Local architectural edits survive forest changes");
        const string path = "user://world_incremental.res";
        try
        {
            var saved = ResourceSaver.Save(session.environment(), path);
            var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            session.document = reopened;
            source = EditSource();
            source.forests[0]["patch_scale"] = 32.0;
            result = await Update(source, "Modify forest patches");
            Check(saved == Error.Ok && ErrorsEmpty(result) && Flag(result, "development_reused"), "Incremental signatures survive saving and reopening");
            source = EditSource();
            source.settlements[0]["radius"] = source.settlements[0]["radius"].AsDouble() + 1;
            result = await Update(source, "Change development footprint");
            Check(!ErrorsEmpty(result) && result["errors"].AsStringArray()[0].Contains("local source edits", StringComparison.Ordinal),
                "Development-changing edits protect local building sources");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }
}
