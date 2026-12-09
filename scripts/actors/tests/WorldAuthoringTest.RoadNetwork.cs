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
        var curve = KiwiRoadGeometry.sample(new[] { Vector3.Zero, new Vector3(10, 0, 5), Vector3.Right * 20 });
        using var strip = KiwiRoadGeometry.strip(curve, 4);
        Check(strip.vertices.Length == curve.Length * 2 && strip.faces.Count == curve.Length - 1, "Curved roads reuse shared cross sections");
    }
}
