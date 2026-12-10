using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainCaveTest : Node
{
    [Export(PropertyHint.Enum, "Geometry,Chunk Seams,Flooding")] public int Suite { get; set; }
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
                case 0: Geometry(); CaveRegionMasks(); break;
                case 1: await ChunkSeams(); break;
                case 2: await Flooding(); break;
                default: throw new InvalidOperationException("Unknown cave fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        GD.Print($"TERRAIN_CAVE suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static string ErrorOf(Settings result) => result.TryGetValue("error", out var error) ? error.AsString() : "";

    private static ArrayMesh Native(Settings data)
    {
        var arrays = new GArray();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = data["vertices"];
        arrays[(int)Mesh.ArrayType.Normal] = data["normals"];
        arrays[(int)Mesh.ArrayType.TexUV] = data["uv"];
        arrays[(int)Mesh.ArrayType.Index] = data["indices"];
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private void CaveRegionMasks()
    {
        using var terrain=new KiwiEnvironmentTerrain {resolution=33,dimensions=new Vector2(32,32),voxel_height=.5};
        using var cave=new KiwiTerrainCave {radius=1.5,radius_variation=0,roughness=0,chambers=new[]{new Vector4(0,-3,0,2),new Vector4(0,-9,0,2)}};
        terrain.caves.Add(cave);
        var dry=KiwiTerrainBiomes.cave_starter(0);var damp=KiwiTerrainBiomes.cave_starter(1);
        dry["weight"]=1.0;damp["weight"]=0.0;
        damp["cave_regions"]=new GArray {new Settings {["center"]=new Vector3(0,-9,0),["radius"]=2.5,["feather"]=.25,["weight"]=1.0}};
        using var source=new KiwiTerrainBiomes {definitions=new GArray {KiwiTerrainBiomes.starter(0),dry,damp}};
        terrain.biomes=source;
        terrain.prepare();
        Check(terrain.prepare_biomes()&&terrain.prepare_cave_biomes(),"Cave region masks generate valid volumetric weights");
        var upper=terrain.cave_biome_at(new Vector3(0,-3,0));var lower=terrain.cave_biome_at(new Vector3(0,-9,0));
        Check(upper.TryGetValue("cave_dry",out var dryWeight)&&dryWeight.AsDouble()>.99&&lower.TryGetValue("cave_damp",out var dampWeight)&&dampWeight.AsDouble()>.99,
            "Two chambers sharing XZ receive independent authored materials by height");
        dry["cave_regions"]=new GArray {new Settings {["center"]=new Vector3(0,-9,0),["radius"]=2.5,["feather"]=.25,["weight"]=1.0}};
        Check(terrain.prepare_biomes()&&terrain.prepare_cave_biomes(),"Changing region masks invalidates the cached volume");
        var overlap=terrain.cave_biome_at(new Vector3(0,-9,0));
        Check(overlap.Count==2&&overlap.Values.All(value=>Math.Abs(value.AsDouble()-.5)<.00001),"Overlapping full-strength regions blend without exceeding normalized coverage");
        // Freehand overrides are independent of procedural and spherical masks.
        dry.Remove("cave_regions");damp.Remove("cave_regions");
        var points=new[]{new Vector3(0,-9,0),new Vector3(1,-9,0)};
        var paint=new Settings {["points"]=points,["radius"]=2.0,["strength"]=1.0,["falloff"]=1.0,["erase"]=false};
        Check(TerrainCavePaintStroke.Append(damp,paint)&&terrain.prepare_biomes()&&terrain.prepare_cave_biomes(),"A freehand cave brush regenerates its 3D field");
        var painted=terrain.cave_biome_at(points[0]);
        Check(painted["cave_damp"].AsDouble()>.99&&terrain.cave_biome_at(new Vector3(0,-3,0))["cave_dry"].AsDouble()>.99,
            "Freehand strokes do not leak into vertically stacked caves");
        var erase=new Settings {["points"]=new[]{points[0]},["radius"]=1.0,["strength"]=1.0,["falloff"]=1.0,["erase"]=true};
        Check(TerrainCavePaintStroke.Append(damp,erase)&&terrain.prepare_biomes()&&terrain.prepare_cave_biomes(),"Cave eraser regenerates its authored field");
        Check(terrain.cave_biome_at(points[0])["cave_dry"].AsDouble()>.99&&terrain.cave_biome_at(points[1])["cave_damp"].AsDouble()>.99,
            "3D erasing restores procedural coverage locally without removing nearby strokes");
        var invalid=new Settings {["points"]=new[]{new Vector3(float.NaN,0,0)},["radius"]=1.0,["strength"]=1.0,["falloff"]=1.0};
        Check(!TerrainCavePaintStroke.Append(damp,invalid),"Malformed cave paint is rejected without modifying the authored strokes");
        overlap=terrain.cave_biome_at(points[1]);
        const string path="user://terrain-cave-regions.res";
        try
        {
            var saved=ResourceSaver.Save(terrain,path,ResourceSaver.SaverFlags.Compress);
            using var loaded=ResourceLoader.Load<KiwiEnvironmentTerrain>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            Check(saved==Error.Ok&&loaded!=null&&loaded.prepare_biomes()&&loaded.prepare_cave_biomes()&&loaded.cave_biome_at(points[1]).RecursiveEqual(overlap),
                "Cave region weights and authored volumes survive compressed save and reload");
        }
        finally {DirAccess.RemoveAbsolute(path);}
    }

    private void Geometry()
    {
        using var terrain = new KiwiEnvironmentTerrain { resolution = 17, dimensions = new Vector2(16, 16) };
        var center = new Vector3(0, -3, 0);
        using var cave = new KiwiTerrainCave
        {
            radius = 1.5, radius_variation = 0, roughness = 0, junction_smoothing = .2, chambers = new[] { new Vector4(0, -3, 0, 2) }
        };
        cave.paths.Add(new Vector3[] { new(0, 1, -6), center });
        cave.prepare();
        Check(cave.validate().Length == 0 && cave.distance(center) < 0 && cave.distance(new Vector3(5, -3, 0)) > 0,
            "Editable tunnel and chamber describe a real connected void");
        using var mesher = new KiwiTerrainVolumeMesher();
        var caves = new GArray { cave };
        var result = mesher.build(terrain, Vector2I.Zero, caves, .5, 100000);
        var vertices = result["vertices"].AsVector3Array();
        var indices = result["indices"].AsInt32Array();
        var normals = result["normals"].AsVector3Array();
        Check(ErrorOf(result).Length == 0 && vertices.Length > 0 && indices.Length > 0, "Terrain and cave volume extract into actual triangles");
        using var mesh = Native(result);
        using var triangles = mesh.GenerateTriangleMesh();
        bool CheckRay(Vector3 origin, Vector3 direction, Func<Vector3, bool> between)
        {
            var hit = triangles.IntersectRay(origin, direction);
            return hit.TryGetValue("position", out var position) && between(position.AsVector3());
        }

        Check(CheckRay(center, Vector3.Down, point => Math.Abs(point.Y + 5) < .2), "Chamber ray hits its actual floor");
        Check(CheckRay(center, Vector3.Up, point => Math.Abs(point.Y + 1) < .2), "Chamber ray hits its actual ceiling");
        Check(CheckRay(center, Vector3.Right, point => Math.Abs(point.X - 2) < .2), "Chamber ray hits its actual wall");
        Check(CheckRay(new Vector3(0, 4, -6), Vector3.Down, point => point.Y < -.3), "Tunnel cuts an open entrance through the surface");
        bool clockwise = true;
        for (int index = 0; index < indices.Length; index += 3)
        {
            int a = indices[index];
            int b = indices[index + 1];
            int c = indices[index + 2];
            clockwise &= (vertices[b] - vertices[a]).Cross(vertices[c] - vertices[a]).Dot(normals[a] + normals[b] + normals[c]) <= .00001;
        }
        Check(clockwise, "Triangle winding faces the cave air space");
        using var otherMesher = new KiwiTerrainVolumeMesher();
        var repeated = otherMesher.build(terrain, Vector2I.Zero, caves, .5, 100000);
        Check(vertices.SequenceEqual(repeated["vertices"].AsVector3Array()) && indices.SequenceEqual(repeated["indices"].AsInt32Array()),
            "Saved cave settings generate deterministic geometry");
        Check(ErrorOf(otherMesher.build(terrain, Vector2I.Zero, caves, .5, 100)).Length > 0, "Meshing respects its voxel budget");
        var aborted = otherMesher.build(terrain, Vector2I.Zero, caves, .5, 100000, Callable.From(() => true));
        Check(aborted.TryGetValue("cancelled", out var flag) && flag.AsBool(), "Canceled generation publishes no partial geometry");
        using var network = KiwiTerrainCave.network(new Vector3(0, 0, -8), 5, 12, 3, 73);
        using var replay = KiwiTerrainCave.network(new Vector3(0, 0, -8), 5, 12, 3, 73);
        Check(network.paths.Count == replay.paths.Count && network.paths.Zip(replay.paths).All(pair => pair.First.SequenceEqual(pair.Second)) &&
            network.chambers.SequenceEqual(replay.chambers), "Procedural branches and chambers reproduce deterministically");
        Check(network.paths.Skip(1).All(path => network.paths[0].Contains(path[0])), "Every branch attaches to an existing tunnel junction");
        GD.Print($"Cave mesh contains {vertices.Length} vertices and {indices.Length / 3} triangles");
    }

    private async Task ChunkSeams()
    {
        using var terrain = new KiwiEnvironmentTerrain { resolution = 65, dimensions = new Vector2(32, 32), voxel_height = 1 };
        using var cave = new KiwiTerrainCave
        {
            radius = 1.5, radius_variation = 0, roughness = 0, chambers = new Vector4[] { new(-8, -3, -8, 2), new(8, -3, -8, 2) }
        };
        cave.paths.Add(new Vector3[] { new(-8, -2, -8), new(8, -2, -8) });
        terrain.caves.Add(cave);
        Check(terrain.prepare_volumes() && terrain.volume_chunks.Count == 2, "Extraction replaces just the affected cave chunks");
        var left = terrain.volume_chunks[new Vector2I(0, 0)].AsGodotDictionary();
        var right = terrain.volume_chunks[new Vector2I(1, 0)].AsGodotDictionary();
        HashSet<Vector2I> Boundary(Settings chunk) => chunk["vertices"].AsVector3Array()
            .Where(point => Math.Abs(point.X) < .00001).Select(point => new Vector2I(Mathf.RoundToInt(point.Y * 10000), Mathf.RoundToInt(point.Z * 10000)))
            .ToHashSet();
        var vertices = Boundary(left);
        Check(vertices.Count > 10 && vertices.SetEquals(Boundary(right)), "Adjacent chunks share exact isosurface seam vertices");
        using var document = new KiwiEnvironmentDocument();
        var item = document.add_terrain(terrain);
        var runtime = new KiwiEnvironmentRuntime();
        AddChild(runtime);
        try
        {
            runtime.configure(document);
            Mesh MeshAtSeam() => runtime.nodes[item.id].As<Node3D>().GetNode<MeshInstance3D>("Chunk_1_0").Mesh;
            var untouched = MeshAtSeam();
            MeshInstance3D LeftChunk()=>runtime.nodes[item.id].As<Node3D>().GetNode<MeshInstance3D>("Chunk_0_0");
            ConcavePolygonShape3D LeftCollision()=>(ConcavePolygonShape3D)LeftChunk().GetNode<CollisionShape3D>("Collision/Shape").Shape;
            var oldFaces=LeftCollision().GetFaces();
            Check(oldFaces.SequenceEqual(LeftChunk().Mesh.GetFaces()),"Cave collision initially matches every visible triangle");
            long key = right["key"].AsInt64();
            cave.edits.Add(new Settings { ["center"] = new Vector3(-8, -3, -8), ["radius"] = 2.5, ["fill"] = false });
            Check(terrain.prepare_volumes() && terrain.volume_chunks_rebuilt == 1 &&
                terrain.volume_chunks[new Vector2I(1, 0)].AsGodotDictionary()["key"].AsInt64() == key,
                "A local dig preserves the neighboring generated data");
            runtime.sync();
            Check(runtime.chunks_rebuilt == 1 && MeshAtSeam() == untouched, "Regional edits retain untouched native meshes");
            var newFaces=LeftCollision().GetFaces();
            Check(!newFaces.SequenceEqual(oldFaces)&&newFaces.SequenceEqual(LeftChunk().Mesh.GetFaces()),
                "A local cave excavation replaces the actual collider with the edited visual mesh");
        }
        finally
        {
            runtime.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private static bool Flag(Settings data, string field) => data.TryGetValue(field, out var value) && value.AsBool();

    private async Task Flooding()
    {
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(16, 16), voxel_height = .25 };
        terrain.prepare();
        var edits = terrain.edits;
        for (int z = 0; z < 33; z++)
        for (int x = 0; x < 33; x++)
            edits[x + z * 33] = (x / 32f - .5f) * 16 * .4f + 1.2f;
        terrain.edits = edits;
        using var cave = new KiwiTerrainCave { radius = 1.5, radius_variation = 0, roughness = 0, chambers = new[] { new Vector4(4, -4, 4, 1) } };
        cave.paths.Add(new Vector3[] { new(-7, -1, 0), new(4, -1, 0) });
        terrain.caves.Add(cave);
        using var hydrology = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false, ocean_enabled = true, sea_level = 0 };
        terrain.hydrology = hydrology;
        ulong started = Time.GetTicksUsec();
        bool prepared = terrain.prepare_water();
        Check(prepared && terrain.water_valid() && terrain.water_data.ContainsKey("cave_volume"), "Ocean floods connected cave air under the roof");
        if (!prepared) throw new InvalidOperationException(terrain.water_status);
        var sample = terrain.water_at(new Vector3(3, -1, 0));
        Check(Flag(sample, "cave") && Flag(sample, "inside") && Math.Abs(sample["surface"].AsVector3().Y) < .001,
            "Underground queries detect the connected submerged volume and surface");
        Check(terrain.water_at(new Vector3(4, -4, 4)).Count == 0, "A sealed chamber remains dry below ocean level");
        var positions = terrain.water_data["mesh"].AsGodotDictionary()["vertices"].AsVector3Array();
        Check(positions.Any(point => point.X > 1 && Math.Abs(point.Z) < 1.5 && Math.Abs(point.Y) < .001),
            "Covered water generates an actual free surface");
        var volume = terrain.water_data["cave_volume"].AsGodotDictionary();
        long voxels = volume["voxels"].AsInt64();
        var heads = volume["heads"].AsFloat32Array();
        Check(voxels <= terrain.voxel_cell_budget && heads.Length == voxels, "Flood connectivity respects its explicit voxel budget");
        const string path = "user://cave-flood.tres";
        try
        {
            var status = ResourceSaver.Save(terrain, path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentTerrain>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(status == Error.Ok && loaded.water_valid() && Flag(loaded.water_at(new Vector3(3, -1, 0)), "inside") &&
                loaded.water_data["cave_volume"].AsGodotDictionary()["heads"].AsFloat32Array().SequenceEqual(heads),
                "Reopen preserves connected cave water and submerged queries");
            var existing = terrain.water_data.Duplicate(true);
            terrain.voxel_cell_budget = 1;
            Check(!terrain.prepare_water() && terrain.water_data.RecursiveEqual(existing) &&
                terrain.water_status.Contains("budget", StringComparison.Ordinal),
                "Failed budget preserves the last complete water field");
            if (DisplayServer.GetName() != "headless")
                await FloodedViewport(terrain);
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        GD.Print($"Flood fixture completed in {(Time.GetTicksUsec() - started) / 1000.0:F2} ms");
    }

    private async Task FloodedViewport(KiwiEnvironmentTerrain terrain)
    {
        terrain.voxel_cell_budget = 500000;
        terrain.prepare_water();
        terrain.prepare_volumes();
        using var document = new KiwiEnvironmentDocument();
        document.add_terrain(terrain);
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(240, 180), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        try
        {
            var runtime = new KiwiEnvironmentRuntime();
            view.AddChild(runtime);
            runtime.configure(document);
            view.AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
                    AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 1
                }
            });
            var camera = new Camera3D { Position = new Vector3(3, .3f, 0), Current = true };
            view.AddChild(camera);
            camera.LookAt(new Vector3(2, 0, 0));
            for (int frame = 0; frame < 5; frame++)
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var image = view.GetTexture().GetImage();
            int blue = 0;
            for (int y = 0; y < image.GetHeight(); y++)
            for (int x = 0; x < image.GetWidth(); x++)
            {
                var color = image.GetPixel(x, y);
                if (color.B > color.R * 1.2f && color.B > .15f) blue++;
            }
            Check(blue > 100, "A camera inside the tunnel renders the underground water");
        }
        finally
        {
            view.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
