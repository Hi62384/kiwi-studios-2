using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ArchitectureAuthoringTest
{
    private static bool HitsBuilding(KiwiModelMesh mesh, Vector3 start, Vector3 end)
    {
        var vertices = mesh.vertices;
        for (int face = 0; face < mesh.faces.Count; face++)
        {
            int[] corners = mesh.faces[face];
            int[] triangles = mesh.triangles(face);
            for (int triangle = 0; triangle < triangles.Length; triangle += 3)
            {
                var hit = Geometry3D.SegmentIntersectsTriangle(start, end, vertices[corners[triangles[triangle]]],
                    vertices[corners[triangles[triangle + 1]]], vertices[corners[triangles[triangle + 2]]]);
                if (hit.VariantType != Variant.Type.Nil) return true;
            }
        }
        return false;
    }

    private void BuildingGeometryFixture()
    {
        using var source = BuildingSource.rectangular(6, 8, 2);
        using var result = BuildingGeometry.generate(source);
        using var document = result["document"].As<KiwiModelDocument>();
        Check(document != null && Valid(result) && document.validate().Length == 0, "Building generates a valid editable hierarchy");
        if (document == null) return;
        string id = source.source_id;
        bool Horizontal(KiwiModelMesh mesh, float x, float y) => HitsBuilding(mesh, new Vector3(x, y, -1), new Vector3(x, y, 1));
        bool Vertical(KiwiModelMesh mesh, float x, float z, float from = -1, float to = 1) =>
            HitsBuilding(mesh, new Vector3(x, from, z), new Vector3(x, to, z));
        var north = document.component(id + ":floor0:wall:wall0")!;
        var east = document.component(id + ":floor0:wall:wall1")!;
        Check(!Horizontal(north.mesh!, 3, 1) && Horizontal(north.mesh!, 1, 1), "Doorway removes solid geometry while adjoining wall remains solid");
        Check(!Horizontal(east.mesh!, 4, 1.5f) && Horizontal(east.mesh!, 4, 0.5f), "Window opening retains the solid wall at the sill");
        Opening(source)["angle"] = 80.0;
        var opened = BuildingGeometry.generate(source)["document"].As<KiwiModelDocument>();
        var door = opened.component(id + ":floor0:opening:door0:leaf")!;
        Check(Math.Abs(door.transform.Basis.GetEuler().Y - Mathf.DegToRad(80f)) < 0.001 && door.parent_id == north.id,
            "The door swings around its hinge and retains its wall parent");
        var hinge = door.structural["structure_connections"].AsGodotDictionary()["hinge"].AsGodotDictionary();
        Check(hinge["type"].AsInt32() == 1 && hinge["target"].AsString() == north.id, "Door opening uses the native structural hinge");
        using var arch = BuildingGeometry.wall_mesh(6, 3, 0.2, new GArray
        {
            new Settings { ["id"] = "arch", ["type"] = "arch", ["t"] = 0.5, ["width"] = 2.0, ["height"] = 2.2 }
        });
        Check(arch.validate().Length == 0 && !Horizontal(arch, 3, 2.1f) && Horizontal(arch, 2.01f, 2.1f), "An arched wall uses a real curved boundary");
        using var circle=BuildingGeometry.wall_mesh(6,3,.2,new GArray
        {
            new Settings {["id"]="round",["type"]="round_window",["t"]=.5,["width"]=2.0,["height"]=2.0,["bottom"]=.5}
        });
        Check(circle.validate().Length==0&&!Horizontal(circle,3,1.5f)&&Horizontal(circle,2.05f,2.4f)&&Horizontal(circle,3,.3f),
            "A round window removes the elliptical opening while retaining the corners and sill");
        using var windowSource=BuildingSource.rectangular();
        var round=Opening(windowSource);round["type"]="round_window";round["bottom"]=.7;round["height"]=1.2;
        using var roundOutput=BuildingGeometry.generate(windowSource);
        var roundModel=roundOutput["document"].As<KiwiModelDocument>();
        Check(Valid(roundOutput)&&roundModel.component(windowSource.source_id+":floor0:opening:door0:glass")?.mesh?.validate().Length==0,
            "Round windows generate separate editable glass and a matching frame");
        using var invalidOpening=BuildingSource.copy(windowSource);
        Opening(invalidOpening)["height"]=double.NaN;
        Check(invalidOpening.validate().Length>0,"Nonfinite wall openings are rejected before geometry allocation");
        Wall(invalidOpening)["openings"]=new GArray {round,round.Duplicate(true)};
        Wall(invalidOpening)["openings"].AsGodotArray()[1].AsGodotDictionary()["id"]="overlap";
        Check(invalidOpening.validate().Any(error=>error.Contains("overlap",StringComparison.OrdinalIgnoreCase)),
            "Overlapping authored wall openings are rejected");
        source.floors[1]["cuts"] = new GArray { new Rect2(-0.6f, -1, 1.2f, 2) };
        var sliced = BuildingGeometry.generate(source)["document"].As<KiwiModelDocument>();
        var slab = sliced.component(id + ":floor1:slab")!.mesh!;
        Check(!Vertical(slab, 0, 0) && Vertical(slab, 2, 0), "Stairwell removes the actual slab triangles");
        for (int shape = 0; shape < 4; shape++)
        {
            source.roof_type = shape;
            using var roof = BuildingGeometry.generate(source);
            Check(Valid(roof) && roof["document"].As<KiwiModelDocument>().component(id + ":roof")?.mesh?.validate().Length == 0,
                $"Roof variant {shape} creates valid solid geometry");
        }
        source.footprint = new Vector2[] { new(-3, -4), new(3, -4), new(3, 4), new(0, 2), new(-3, 4) };
        for(int shape=1;shape<4;shape++)
        {
            source.roof_type=shape;
            using var complex=BuildingGeometry.generate(source);
            var mesh=complex["document"].As<KiwiModelDocument>()?.component(id+":roof")?.mesh;
            Check(Valid(complex)&&mesh!=null&&mesh.validate().Length==0&&KiwiDestructionGeometry.closed(mesh),
                $"Nonrectangular roof {shape} creates a continuous closed mesh");
        }
        using var lRoof=BuildingSource.rectangular();
        lRoof.footprint=new Vector2[]{new(-5,-5),new(5,-5),new(5,0),new(0,0),new(0,5),new(-5,5)};
        lRoof.roof_type=1;lRoof.roof_overhang=0;
        using var lOutput=new BuildingGeometryOperations().roof_mesh(lRoof);
        var lMesh=lOutput["mesh"].As<KiwiModelMesh>();
        Check(lMesh!=null&&KiwiDestructionGeometry.closed(lMesh)&&!Vertical(lMesh,3,3,-1,20)&&Vertical(lMesh,-3,3,-1,20),
            "A gable roof covers the L-shaped building without filling the missing corner");
        using var invalid = BuildingSource.rectangular();
        Opening(invalid)["width"] = 100.0;
        Check(BuildingGeometry.generate(invalid)["document"].AsGodotObject() == null, "Impossible opening extents reject the entire generation");
        const string path = "user://architecture_model.res";
        try
        {
            var saved = ResourceSaver.Save(document, path);
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded?.validate().Length == 0 &&
                loaded.components[0].parameters["architecture_source"].AsGodotObject() is BuildingSource, "Saved building retains source and editable hierarchy");
        }
        finally { DirAccess.RemoveAbsolute(path); }

        Settings Stair(string name, string target, int type, Vector2 position, double length, int count) => new()
        {
            ["id"] = name, ["from"] = "floor0", ["to"] = target, ["type"] = type,
            ["position"] = position, ["width"] = 1.0, ["length"] = length, ["steps"] = count
        };
        for (int kind = 0; kind < 4; kind++)
        {
            using var stairs = BuildingSource.rectangular(10, 12, 2);
            stairs.stairs.Add(Stair("main", "floor1", kind, new Vector2(-2, -3), 4, 16));
            string prefix = stairs.source_id;
            var built = BuildingGeometry.generate(stairs);
            var model = built["document"].As<KiwiModelDocument>();
            Check(Valid(built) && model?.component(prefix + ":stairs:main:treads") != null, $"Stair variant {kind} creates editable treads");
            if (model == null) continue;
            Check(!Vertical(model.component(prefix + ":floor1:slab")!.mesh!, -2, -2), $"Stair variant {kind} cuts the upper slab");
            var landing = model.component(prefix + ":stairs:main:landings")?.mesh;
            Check(landing != null && landing.validate().Length == 0 && Math.Abs(landing.bounds().End.Y - 3) < 0.001,
                $"Stair variant {kind} provides a landing at the authored elevation");
            if (kind == 0) Check(landing != null && Vertical(landing, 0, 4.02f, 2.5f, 3.5f), "Straight stair landing bridges the shaft edge");
            if (kind == 3) Check(landing != null && Vertical(landing, 0.75f, 1.3f, 2.5f, 3.5f), "Spiral landing bridges the square shaft");
        }
        using var spanning = BuildingSource.rectangular(12, 16, 3);
        spanning.stairs.Add(Stair("long", "floor2", 0, new Vector2(-2, -4), 8, 34));
        var multilevel = BuildingGeometry.generate(spanning)["document"].As<KiwiModelDocument>();
        Check(!Vertical(multilevel.component(spanning.source_id + ":floor1:slab")!.mesh!, -2, 0), "Multi-level stairs cut the intermediate slab");
        Check(!Vertical(multilevel.component(spanning.source_id + ":floor1:ceiling")!.mesh!, -2, 0), "Intermediate ceiling clearance preserves headroom");
        spanning.stairs[0]["type"] = 3;
        spanning.stairs[0]["turns"] = 4.0;
        Check(BuildingGeometry.generate(spanning)["warnings"].AsStringArray().Any(message => message.Contains("headroom", StringComparison.OrdinalIgnoreCase)),
            "Unsafe spiral pitch reports a specific headroom warning");
    }
}
