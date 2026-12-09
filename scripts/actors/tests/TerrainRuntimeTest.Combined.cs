using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainRuntimeTest
{
    private static bool StagesValid(KiwiEnvironmentTerrain terrain) =>
        terrain.water_valid() && terrain.biomes_valid() && terrain.volumes_valid() && terrain.cave_biomes_valid();

    private async Task CombinedTerrain()
    {
        using var generation = KiwiTerrainGenerator.preset(2);
        generation.layers = new GArray
        {
            new Settings { ["type"] = "Mountain range", ["height"] = 8.0, ["width"] = 8.0, ["length"] = 16.0 }
        };
        using var biomes = new KiwiTerrainBiomes { sea_temperature = 5, altitude_lapse = .5 };
        int[] ids = { 0, 1, 7, 12, 13 };
        Color[] colors = { Colors.Green, Colors.DarkGreen, Colors.White, Colors.Bisque, Colors.DarkGray };
        for (int index = 0; index < ids.Length; index++)
        {
            var rule = KiwiTerrainBiomes.starter(ids[index]);
            rule["materials"] = new GArray { new StandardMaterial3D { AlbedoColor = colors[index] } };
            biomes.definitions.Add(rule);
        }
        biomes.definitions.Add(KiwiTerrainBiomes.cave_starter(0));
        using var water = new KiwiTerrainHydrology { ocean_enabled = true, sea_level = 7, catchment_threshold = 4 };
        using var cave = new KiwiTerrainCave { radius = 1.5, roughness = 0, radius_variation = 0, chambers = new[] { new Vector4(0, 2, 0, 2) } };
        cave.paths.Add(new Vector3[] { new(-14, 5, 0), new(0, 2, 0) });
        using var source = new KiwiEnvironmentTerrain
        {
            resolution = 65, dimensions = new Vector2(32, 32), amplitude = 8, base_height = 3, geology = 3,
            generation = generation, biomes = biomes, hydrology = water, caves = new GArray { cave }
        };
        source.prepare();
        const int sample = 18 + 18 * 65;
        source.apply_samples(new Settings { [sample] = 2.0 });
        source.apply_material_samples(new Settings { [sample] = .75 });
        using var job = new EnvironmentGenerationJob();
        job.start(source, new Settings(), false);
        while (!job.complete()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        job.collect();
        var terrain = (KiwiEnvironmentTerrain)job.terrain!;
        Check(job.error.Length == 0 && terrain != null && StagesValid(terrain), "All terrain generation stages complete coherently");
        if (terrain == null || job.error.Length > 0) throw new InvalidOperationException(job.error);
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        document.component_settings[id].AsGodotDictionary()["paint_material"] = new StandardMaterial3D { AlbedoColor = Colors.SaddleBrown };
        document.workspace_state = new Settings
        {
            ["view"] = new Settings { ["target"] = new Vector3(1, 2, 3), ["distance"] = 15.0 },
            ["selected"] = new[] { id }, ["property_scrolls"] = new Settings { [id] = 120 }
        };
        long signature = terrain.signature();
        const string path = "user://terrain-acceptance.res";
        var runtime = new KiwiEnvironmentRuntime();
        AddChild(runtime);
        try
        {
            var saved = ResourceSaver.Save(document, path, ResourceSaver.SaverFlags.Compress);
            var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var loaded = (KiwiEnvironmentTerrain)restored.terrain(id)!;
            Check(saved == Error.Ok && loaded.signature() == signature && StagesValid(loaded) &&
                restored.workspace_state.RecursiveEqual(document.workspace_state), "Save and reopen retain every stage and editor state");
            Check(loaded.edits[sample] == 2 && loaded.material_mask[sample] == .75 && loaded.volume_chunks.Count > 0 &&
                loaded.cave_biome_data.Count > 0, "Sculpt, paint and underground fields retain independent authored data");
            runtime.configure(restored);
            Check(runtime.errors.Length == 0 && runtime.nodes[id].As<Node3D>().HasNode("Water") && runtime.chunks_rebuilt == 4,
                "Reopened resources generate terrain, cave materials and aligned water");
            if (RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility")
                Check(runtime.warnings.Any(warning => warning.Contains("Biome material budget", StringComparison.Ordinal)),
                    "Compatibility displays its material budget as an explicit warning");
            var heights = new float[33 * 33];
            for (int z = 0; z < 33; z++)
            for (int x = 0; x < 33; x++)
                heights[x + z * 33] = 8 - z * .4f + (x - 16) * (x - 16) * .025f;
            using var drainage = new KiwiTerrainHydrology { automatic_lakes = false, catchment_threshold = 8, rainfall_variation = 0 };
            var network = drainage.generate(heights, 33, new Vector2(32, 32), 41);
            var visited = new List<Vector3>();
            int joins = 0;
            bool exact = true;
            foreach(var river in network["paths"].AsGodotArray())
            {
                var points = river.AsGodotDictionary()["points"].AsVector3Array();
                var end = points[^1];
                foreach (var point in visited)
                {
                    if (Math.Abs(point.X - end.X) >= .0001f || Math.Abs(point.Z - end.Z) >= .0001f) continue;
                    joins++;
                    exact &= Math.Abs(point.Y - end.Y) < .00001f;
                    break;
                }
                visited.AddRange(points);
            }
            Check(joins > 0 && exact, "Tributaries meet existing rivers at the exact water height");
            GD.Print($"Combined terrain generation took {job.elapsed_ms:F2} ms with {joins} tributary joins.");
        }
        finally
        {
            await Remove(runtime);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
