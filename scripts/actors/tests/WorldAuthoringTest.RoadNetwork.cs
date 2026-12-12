using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class WorldAuthoringTest
{
    private async Task RoadNetwork()
    {
        using var session = new KiwiEnvironmentSession();
        var root = KiwiWorldSession.add(session)!;
        string id = root.id;
        var authored = Source(root).copy();
        Check(authored.regions.Count == 4 && authored.validate().Length == 0, "World starts with four valid editable regions");
        string[] Identities() => authored.regions.Select(region => region["id"].AsString()).ToArray();
        var initial = Identities();
        authored.configure_regions();
        Check(Identities().SequenceEqual(initial), "Reconfiguring fixed boundaries preserves region IDs");
        using var excessive=authored.copy();excessive.dimensions=new Vector2(16384,16384);excessive.region_size=16;excessive.configure_regions();
        Check(excessive.regions.Count==0&&excessive.validate().Length>0,"Oversized region grids fail before allocating millions of records");
        using var lockSource=(WorldSource)KiwiWorldSession.add_road(authored,new Vector3(-60,0,30),new Vector3(-30,0,30));
        lockSource.regions.First(r=>r["bounds"].AsRect2().HasPoint(new Vector2(30,30)))["locked"]=true;
        using var moved=lockSource.copy();var moving=moved.roads[0];var movedPoints=new[]{new Vector3(10,0,30),new Vector3(50,0,30)};
        moving["points"]=movedPoints;moved.nodes[moving["from"]]=movedPoints[0];moved.nodes[moving["to"]]=movedPoints[1];
        using var locks=new WorldSessionOperations();
        Check(locks.locked_conflict(lockSource,moved).Length>0,"A road moved from outside cannot enter a locked region");
        using var nodeOps=new RoadNetworkOperations();using var probeNodes=new Settings();
        var nodeA=new Vector3(-.00049f,-.00049f,-.00049f);var nodeB=-nodeA;
        string first=nodeOps.node(probeNodes,nodeA,"probe:");string second=nodeOps.node(probeNodes,nodeB,"probe:");
        Check(first!=second&&probeNodes[first].AsVector3()==nodeA&&probeNodes[second].AsVector3()==nodeB,
            "Distinct points with the same snapped label cannot overwrite node coordinates");
        var west = Vector3.Left * 40;
        var east = Vector3.Right * 40;
        authored = (WorldSource)KiwiWorldSession.add_road(authored, west, east);
        authored = (WorldSource)KiwiWorldSession.add_road(authored, Vector3.Forward * 40, Vector3.Back * 40);
        using var generated = KiwiRoadNetwork.generate(authored);
        using var regenerated = KiwiRoadNetwork.generate(authored);
        var document = generated["document"].As<KiwiModelDocument>();
        Settings Graph(KiwiModelDocument model) => model.component(id)!.parameters["world_graph"].AsGodotDictionary();
        var graph = Graph(document);
        int junctions = graph["adjacency"].AsGodotDictionary().Values.Count(edges => edges.AsGodotArray().Count == 4);
        Check(generated["errors"].AsStringArray().Length == 0 && graph["edges"].AsGodotArray().Count == 4 && junctions == 1,
            "Crossing roads form a connected four-way junction");
        Check(graph.RecursiveEqual(Graph(regenerated["document"].As<KiwiModelDocument>())), "Road generation is deterministic");
        using var laneGraph=graph["lane_graph"].AsGodotDictionary();
        var laneRows=laneGraph["lanes"].AsGodotArray().Select(value=>value.AsGodotDictionary()).ToArray();
        var laneLinks=laneGraph["connections"].AsGodotArray().Select(value=>value.AsGodotDictionary()).ToArray();
        var byLane=laneRows.ToDictionary(lane=>lane["id"].AsString());
        Check(laneRows.Length==8&&laneLinks.Length>0&&laneLinks.All(link=>
            byLane[link["from"].AsString()]["to"].AsString()==link["node"].AsString()&&
            byLane[link["to"].AsString()]["from"].AsString()==link["node"].AsString()),
            "Lane metadata is directed, references real graph edges and connects only matching junctions");
        var meshes = document.components.Select(item => item.mesh).OfType<KiwiModelMesh>().ToArray();
        Check(meshes.Length > 0 && meshes.All(mesh => mesh.validate().Length == 0 &&
            Enumerable.Range(0, mesh.faces.Count).All(face =>
            {
                Vector3 normal = mesh.normal(face);
                return normal.IsFinite() && normal.Length() > 0.9f;
            })), "Road surfaces and junctions have valid nondegenerate faces");
        var installed = (await WorldEdit.Request(session, id, authored, "Create crossing roads")).AsGodotDictionary();
        int count = session.document.components.Count;
        Check(installed["errors"].AsStringArray().Length == 0 && count > 6 && session.environment()!.validate().Length == 0,
            "Background generation installs valid sections into the environment hierarchy");
        session.undo();
        bool absent = session.document.components.Count == 1;
        session.redo();
        Check(absent && session.document.components.Count == count, "Undo and redo restore the entire junction and authored graph together");
        var road = session.document.components[1];
        string roadId = road.id;
        var editedPose = road.transform;
        editedPose.Origin.Y = 2;
        road.transform = editedPose;
        var originalMesh = road.mesh;
        using var next = Source(session.document.component(id)!).copy();
        next.render_distance = 2000;
        await WorldEdit.Request(session, id, next, "Change render distance");
        var retained = session.document.component(roadId)!;
        Check(retained.transform.Origin.Y == 2 && retained.mesh == originalMesh, "Changing render distance retains authored overrides and reuses the road mesh");
        const string path = "user://world_roads.res";
        try
        {
            var saved = ResourceSaver.Save(session.environment()!, path);
            using var stored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && stored?.validate().Length == 0 && Source(stored.component(id)!).roads.Count == 2,
                "Road topology and editable source survive reopening");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        var estimate = Callable.From<Vector2, Settings>(point => new Settings
        {
            ["height"] = 16 * Math.Exp(-Math.Pow(point.X / 8.0, 2) - Math.Pow(point.Y / 8.0, 2))
        });
        var route = KiwiRoadRouting.route(west, east, new Rect2(-50, -50, 100, 100), estimate);
        Check(route["error"].AsString().Length == 0 && route["points"].AsVector3Array().Any(point => Math.Abs(point.Z) > 10),
            "Cost-based routing steers around a steep hill");
        using var cache=new BuildingMeshCache();using var sections=new RoadSectionOperations();
        using var profile=sections.defaults("Residential Street");
        var sample=new[]{new Vector3(101,0,101),new Vector3(131,0,101)};
        using var firstSection=sections.Build(sample,profile,()=>false);
        var firstSurface=firstSection["surface"].As<KiwiModelMesh>();
        var savedVertices=firstSurface.vertices.ToArray();var changed=savedVertices.ToArray();changed[0]+=Vector3.Up;firstSurface.vertices=changed;
        long oldHits=cache.statistics()["hits"].AsInt64();
        using var secondSection=sections.Build(sample,profile,()=>false);
        Check(cache.statistics()["hits"].AsInt64()>oldHits&&secondSection["surface"].As<KiwiModelMesh>().vertices.SequenceEqual(savedVertices),
            "Unchanged sections reuse bounded cached geometry without sharing mutable edited meshes");
        var curve = KiwiRoadGeometry.sample(new[] { Vector3.Zero, new Vector3(10, 0, 5), Vector3.Right * 20 });
        using var strip = KiwiRoadGeometry.strip(curve, 4);
        Check(strip.vertices.Length == curve.Length * 2 && strip.faces.Count == curve.Length - 1, "Curved roads reuse shared cross sections");
    }
}
