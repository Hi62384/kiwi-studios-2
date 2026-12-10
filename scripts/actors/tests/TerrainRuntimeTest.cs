using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class TerrainRuntimeTest : Node
{
    [Export(PropertyHint.Enum, "Actor Preparation,Bake,Cave Water,Cave Runtime,Water Runtime,LOD,Cliff Texture,Cave Biomes,Scene Scale,Biome Materials,Combined Terrain,Paint Materials,Multi Material Paint")] public int Suite { get; set; }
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
                case 0: await ActorPreparation(); break;
                case 1: await Bake(); break;
                case 2: await CaveWater(); break;
                case 3: await CaveRuntime(); break;
                case 4: await WaterRuntime(); break;
                case 5: await LevelOfDetail(); break;
                case 6: await CliffTexture(); break;
                case 7: await CaveBiomes(); break;
                case 8: await SceneScale(); break;
                case 9: await BiomeMaterials(); break;
                case 10: await CombinedTerrain(); break;
                case 11: await PaintMaterials(); break;
                case 12: await MultiMaterialPaint(); break;
                default: throw new InvalidOperationException("Unknown terrain runtime suite.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int pass = 0; pass < 2; pass++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"TERRAIN_RUNTIME suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static KiwiEnvironmentTerrain Terrain() => new()
    {
        resolution = 33, dimensions = new Vector2(16, 16)
    };

    private static bool CaveFloor(Node3D container, Vector3 origin, float expected, float tolerance)
    {
        var chunk = container.GetNode<MeshInstance3D>("Chunk_0_0");
        using var triangles = chunk.Mesh.GenerateTriangleMesh();
        var hit = triangles.IntersectRay(origin, Vector3.Down);
        return hit.TryGetValue("position", out var point) && Math.Abs(point.AsVector3().Y - expected) < tolerance;
    }

    private async Task Remove(Node node)
    {
        node.QueueFree();
        await ToSignal(node, Node.SignalName.TreeExited);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task ActorPreparation()
    {
        using var terrain = Terrain();
        using var cave = new KiwiTerrainCave { roughness = 0, chambers = new[] { new Vector4(0, -3, 0, 2) } };
        terrain.caves.Add(cave);
        using var biomes = new KiwiTerrainBiomes();
        biomes.definitions.Add(KiwiTerrainBiomes.starter(0));
        biomes.definitions.Add(KiwiTerrainBiomes.cave_starter(0));
        terrain.biomes = biomes;
        using var document = new KiwiEnvironmentDocument();
        var item = document.add_terrain(terrain);
        const string path = "user://unprepared-terrain.res";
        if (ResourceSaver.Save(document, path, ResourceSaver.SaverFlags.Compress) != Error.Ok)
            throw new InvalidOperationException("Could not save the unprepared fixture.");
        using var data = new ActorData { type_id = "environment_asset" };
        data.values[new StringName("environment_path")] = path;
        var actor = new EnvironmentActorRuntime();
        actor.bind(data);
        AddChild(actor);
        try
        {
            actor.set_active(true);
            Check(!actor.physics_geometry_ready() && actor._source_jobs.Count > 0,
                "Missing derived data prepares asynchronously before physics captures it");
            ulong deadline = Time.GetTicksMsec() + 20000;
            while (!actor.physics_geometry_ready() && Time.GetTicksMsec() < deadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            var derived = actor.source_document?.terrain(item.id) as KiwiEnvironmentTerrain;
            Check(derived != null && actor.physics_geometry_ready() && actor.error.Length == 0 &&
                derived.volumes_valid() && derived.cave_biomes_valid(), "Background preparation publishes complete cave collision and climate");
            using var saved = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(((KiwiEnvironmentTerrain)saved.terrain(item.id)!).volume_chunks.Count == 0 && terrain.volume_chunks.Count == 0,
                "Runtime preparation leaves the saved and source terrain unchanged");
            var content = (KiwiEnvironmentRuntime)actor.content!;
            Check(CaveFloor(content.nodes[item.id].As<Node3D>(), new Vector3(0, -3, 0), -5, .05f),
                "Prepared visible geometry contains the real underground floor");
        }
        finally
        {
            await Remove(actor);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task<KiwiModelDocument?> BakeResult(KiwiTerrainBake job, KiwiEnvironmentRuntime runtime, string id)
    {
        var signal = job.run(runtime, id, this).AsSignal();
        var result = await ToSignal(signal.Owner, signal.Name);
        return result[0].As<KiwiModelDocument>();
    }

    private async Task Bake()
    {
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, amplitude = 2, lod_enabled = false };
        terrain.prepare();
        var mask = terrain.material_mask;
        Array.Fill(mask, .25f);
        terrain.material_mask = mask;
        using var document = new KiwiEnvironmentDocument();
        var item = document.add_terrain(terrain);
        item.transform = new Transform3D(Basis.Identity, new Vector3(3, 2, 1));
        var materials = document.component_settings[item.id].AsGodotDictionary();
        materials["material"] = new StandardMaterial3D { AlbedoColor = Colors.Red };
        materials["paint_material"] = new StandardMaterial3D { AlbedoColor = Colors.Blue };
        var runtime = new KiwiEnvironmentRuntime();
        AddChild(runtime);
        const string path = "user://baked-terrain.res";
        try
        {
            runtime.configure(document);
            long before = terrain.signature();
            using var job = new KiwiTerrainBake();
            using var baked = await BakeResult(job, runtime, item.id);
            Check(baked != null && baked.validate().Length == 0 && terrain.signature() == before,
                "Baking creates a valid independent model and preserves its source");
            if (baked == null) throw new InvalidOperationException(job.error);
            Check(baked.components.Count == 2 && baked.components[0].transform == item.transform &&
                baked.components[1].parent_id == baked.components[0].id && baked.components[1].mesh!.faces.Count == 2048,
                "Bake preserves topology and transform hierarchy");
            var material = (ShaderMaterial)baked.components[1].surface_materials[0];
            Array.Fill(mask, 1);
            terrain.material_mask = mask;
            runtime.sync();
            using var image = material.GetShaderParameter("paint_mask").As<Texture2D>().GetImage();
            Check(image.GetPixel(16, 16).R == .25f, "Baked shader masks retain the original paint independently");
            var saved = ResourceSaver.Save(baked, path, ResourceSaver.SaverFlags.Compress);
            using var reopened = KiwiModelImport.load_document(path);
            Check(saved == Error.Ok && reopened != null && reopened.validate().Length == 0 &&
                reopened.components[1].mesh!.faces.Count == 2048, "Saved results reopen through the Modeling Workspace importer");
            long current = terrain.signature();
            using var cancel = new KiwiTerrainBake();
            cancel.cancel();
            Check(await BakeResult(cancel, runtime, item.id) == null && terrain.signature() == current,
                "Cancellation preserves the current procedural source");
        }
        finally
        {
            await Remove(runtime);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task CaveWater()
    {
        using var terrain = Terrain();
        terrain.voxel_height = .5;
        using var cave = new KiwiTerrainCave { roughness = 0, chambers = new[] { new Vector4(0, -1, 0, 2) } };
        terrain.caves.Add(cave);
        using var hydrology = new KiwiTerrainHydrology
        {
            automatic_rivers = false, automatic_lakes = false, ocean_enabled = true, sea_level = .2
        };
        terrain.hydrology = hydrology;
        Check(terrain.prepare_water() && terrain.water_valid() && Math.Abs(terrain.height(16, 16) + 3) < .001,
            "Water samples the exposed cave floor through a surface opening");
        var sample = terrain.water_at(new Vector3(0, -1, 0));
        Check(sample.Count != 0 && sample["inside"].AsBool() && Math.Abs(sample["depth"].AsDouble() - 3.2) < .002,
            "Submerged queries measure the open cave void");
        Check(terrain.prepare_volumes() && terrain.volumes_valid(), "Cave geometry uses the same water-aware height field");
        using var document = new KiwiEnvironmentDocument();
        var item = document.add_terrain(terrain);
        var runtime = new KiwiEnvironmentRuntime();
        AddChild(runtime);
        try
        {
            runtime.configure(document);
            var group = runtime.nodes[item.id].As<Node3D>();
            Check(CaveFloor(group, new Vector3(0, -1, 0), -3, .03f) && group.HasNode("Water"),
                "Rendered flooded opening shares the real generated cave floor");
            long original = terrain.water_key;
            cave.chambers = new[] { new Vector4(0, -1, 0, 2.5f) };
            Check(!terrain.water_valid() && terrain.prepare_water() && terrain.water_key != original &&
                terrain.water_at(new Vector3(0, -1, 0))["depth"].AsDouble() > 3.6, "Editing a cave updates drainage and water depth");
            var previous = terrain.water_delta.ToArray();
            Check(!terrain.prepare_water(Callable.From(() => true)) || terrain.water_delta.SequenceEqual(previous),
                "Cancellation never publishes partial water data");
            terrain.hydrology = null;
            terrain.prepare_water();
            terrain.prepare_volumes();
            runtime.sync();
            Check(Math.Abs(terrain.height(16, 16)) < .001 && !runtime.nodes[item.id].As<Node3D>().GetNode<Node3D>("Water").Visible,
                "Removing the water restores the original height and retains the cave field");
        }
        finally
        {
            await Remove(runtime);
        }
    }
}
