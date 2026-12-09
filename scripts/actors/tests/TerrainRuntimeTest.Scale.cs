using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainRuntimeTest
{
    private async Task SceneScale()
    {
        ulong memory = OS.GetStaticMemoryUsage();
        using var source = new KiwiEnvironmentTerrain();
        using var job = new EnvironmentGenerationJob();
        job.start(source, new Settings { ["resolution"] = 513, ["dimensions"] = new Vector2(1024, 1024), ["amplitude"] = 15.0 }, false);
        while (!job.complete()) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        job.collect();
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(job.terrain).id;
        const string path = "user://scene-scale.res";
        if (ResourceSaver.Save(document, path, ResourceSaver.SaverFlags.Compress) != Error.Ok)
            throw new InvalidOperationException("Could not save the large scene fixture.");
        var view = RenderView(new Vector2I(400, 300));
        using var data = new ActorData { type_id = "environment_asset" };
        try
        {
            Camera(view, new Vector3(0, 900, 900), Vector3.Zero).Far = 5000;
            data.values[new StringName("environment_path")] = path;
            var actor = new EnvironmentActorRuntime();
            actor.bind(data);
            ulong started = Time.GetTicksUsec();
            view.AddChild(actor);
            actor.set_active(true);
            double startup = (Time.GetTicksUsec() - started) / 1000.0;
            var runtime = (KiwiEnvironmentRuntime)actor.content!;
            actor.SetProcess(false);
            runtime.SetProcess(false);
            Check(!actor.physics_geometry_ready(), "The large Scene asset defers preparation without exposing partial collision");
            double peak = 0;
            int passes = 0;
            ulong deadline = Time.GetTicksMsec() + 45000;
            while (!actor.physics_geometry_ready() && Time.GetTicksMsec() < deadline)
            {
                started = Time.GetTicksUsec();
                actor._Process(0);
                runtime._Process(0);
                peak = Math.Max(peak, (Time.GetTicksUsec() - started) / 1000.0);
                passes++;
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }
            Check(actor.physics_geometry_ready() && actor.error.Length == 0 && runtime.nodes[id].As<Node3D>().GetChildCount() == 256,
                "All 256 chunks and colliders finish before physics captures the scene");
            Check(runtime.FindChildren("*", "Node", owned: false).Count < 1024 &&
                KiwiEnvironmentTerrain.base_cache_size() <= KiwiEnvironmentTerrain.base_cache_limit(),
                "Large scenes remain chunked and obey the shared CPU cache budget");
            int high = 0;
            int low = 0;
            if (DisplayServer.GetName() != "headless")
            {
                int Primitives() => view.GetRenderInfo(Viewport.RenderInfoType.Visible, Viewport.RenderInfo.PrimitivesInFrame);
                view.MeshLodThreshold = 0;
                await RenderFrames(5);
                high = Primitives();
                view.MeshLodThreshold = 1000;
                await RenderFrames(5);
                low = Primitives();
                Check(high > 10000 && low < high * .7, "The actual large scene renders fewer primitives at lower detail");
            }
            GD.Print($"Terrain scale startup_ms={startup:F2} peak_upload_ms={peak:F2} passes={passes} memory_delta={(long)OS.GetStaticMemoryUsage() - (long)memory} full={high} coarse={low}");
        }
        finally
        {
            await Remove(view);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task BiomeMaterials()
    {
        using var terrain = Terrain();
        using var biomes = new KiwiTerrainBiomes
        {
            definitions = new GArray { KiwiTerrainBiomes.starter(0), KiwiTerrainBiomes.starter(1) }
        };
        terrain.biomes = biomes;
        biomes.definitions[0].AsGodotDictionary()["materials"] = new GArray { new StandardMaterial3D { AlbedoColor = Colors.Red } };
        biomes.definitions[1].AsGodotDictionary()["materials"] = new GArray { new StandardMaterial3D { AlbedoColor = Colors.Blue } };
        var first = new float[33 * 33];
        var second = new float[first.Length];
        for (int z = 0; z < 33; z++)
        for (int x = 0; x < 33; x++)
        {
            float weight = x / 32f;
            first[x + z * 33] = 1 - weight;
            second[x + z * 33] = weight;
        }
        terrain.prepare();
        terrain.prepare_biomes();
        terrain.biome_data["weights"] = new Settings { ["grassland"] = first, ["forest"] = second };
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        var view = RenderView(new Vector2I(240, 180));
        const string path = "user://biome-materials.tres";
        try
        {
            var runtime = Install(view, document);
            var chunk = Chunk(runtime, id);
            var material = chunk.GetSurfaceOverrideMaterial(0) as ShaderMaterial;
            Check(material != null && material.GetShaderParameter("layer2_color").AsColor() == Colors.Red &&
                material.GetShaderParameter("layer3_color").AsColor() == Colors.Blue, "Native materials are reused by the terrain shader");
            Image WeightImage() => material!.GetShaderParameter("weights0").As<Texture2D>().GetImage();
            using (var weights = WeightImage())
            {
                var middle = weights.GetPixel(16, 16);
                Check(Math.Abs(middle.B - .5f) < .00001f && Math.Abs(middle.A - .5f) < .00001f,
                    "Normalized weights continuously blend biome materials");
            }
            if (DisplayServer.GetName() != "headless")
            {
                var camera = new Camera3D
                {
                    Position = new Vector3(0, 10, 0), Projection = Camera3D.ProjectionType.Orthogonal, Size = 16, Current = true
                };
                view.AddChild(camera);
                camera.LookAt(Vector3.Zero, Vector3.Forward);
                await RenderFrames(6);
                using var frame = view.GetTexture().GetImage();
                var left = frame.GetPixel(75, 90);
                var middle = frame.GetPixel(120, 90);
                var right = frame.GetPixel(165, 90);
                Check(left.R > left.B * 1.2f && right.B > right.R * 1.2f && middle.R > .1f && middle.B > .1f,
                    "The actual camera renders a smooth transition between biome materials");
            }

            var mesh = chunk.Mesh;
            document.component_settings[id].AsGodotDictionary()["paint_material"] = new StandardMaterial3D { AlbedoColor = Colors.Green };
            var paint = terrain.material_mask;
            Array.Fill(paint, 1);
            terrain.material_mask = paint;
            runtime.sync();
            Check(chunk.Mesh == mesh && runtime.chunks_rebuilt == 0, "Manual painting leaves terrain and collision meshes intact");
            if (DisplayServer.GetName() != "headless")
            {
                using var weights = WeightImage();
                Check(weights.GetPixel(16, 16).G == 1, "GPU weights reflect the manual paint override");
            }
            var saved = ResourceSaver.Save(document, path);
            using var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var reopened = (KiwiEnvironmentTerrain)restored.terrain(id)!;
            var reopenedBiomes = (KiwiTerrainBiomes)reopened.biomes!;
            var baseMaterial = reopenedBiomes.definitions[0].AsGodotDictionary()["materials"].AsGodotArray()[0].As<BaseMaterial3D>();
            Check(saved == Error.Ok && baseMaterial.AlbedoColor == Colors.Red && reopened.biomes_valid(),
                "Biome materials and climate fields survive save and reopen");
            Check(reopenedBiomes.signature() == biomes.signature(), "Embedded materials retain stable semantic signatures");
        }
        finally
        {
            await Remove(view);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task PaintMaterials()
    {
        using var terrain = Terrain();
        terrain.prepare();
        var mask = terrain.material_mask;
        for (int z = 0; z < 33; z++)
        for (int x = 0; x < 33; x++)
            mask[x + z * 33] = x / 32f;
        terrain.material_mask = mask;
        using var document = new KiwiEnvironmentDocument();
        string id = document.add_terrain(terrain).id;
        var ground = new StandardMaterial3D { AlbedoColor = Colors.Red };
        var paint = new StandardMaterial3D { AlbedoColor = Colors.Blue };
        var settings = document.component_settings[id].AsGodotDictionary();
        settings["material"] = ground;
        settings["paint_material"] = paint;
        var view = RenderView(new Vector2I(240, 180));
        try
        {
            var runtime = Install(view, document);
            var chunk = Chunk(runtime, id);
            var material = (ShaderMaterial)chunk.GetSurfaceOverrideMaterial(0);
            var texture = material.GetShaderParameter("paint_mask").As<Texture2D>();
            using (var pixels = texture.GetImage())
                Check(pixels.GetPixel(16, 16).R == .5f, "Native shader receives the exact floating-point paint mask");
            var camera = new Camera3D
            {
                Position = new Vector3(0, 10, 0), Projection = Camera3D.ProjectionType.Orthogonal, Size = 16, Current = true
            };
            view.AddChild(camera);
            camera.LookAt(Vector3.Zero, Vector3.Forward);
            if (DisplayServer.GetName() != "headless")
            {
                await RenderFrames(5);
                using var pixels = view.GetTexture().GetImage();
                var left = pixels.GetPixel(75, 90);
                var center = pixels.GetPixel(120, 90);
                var right = pixels.GetPixel(165, 90);
                Check(left.R > left.B * 1.2f && right.B > right.R * 1.2f && center.R > .1f && center.B > .1f &&
                    Math.Abs(center.R - center.B) < .1f, "Camera renders a continuous material transition");
            }
            var original = chunk.Mesh;
            Array.Fill(mask, .25f);
            terrain.material_mask = mask;
            runtime.sync();
            var refreshed = (ShaderMaterial)chunk.GetSurfaceOverrideMaterial(0);
            using (var pixels = texture.GetImage())
                Check(refreshed == material && refreshed.GetShaderParameter("paint_mask").AsGodotObject() == texture &&
                    pixels.GetPixel(16, 16).R == .25f, "Painting reuses the floating-point texture and shader per dab");
            Check(ground.AlbedoColor == Colors.Red && paint.AlbedoColor == Colors.Blue && original == chunk.Mesh && runtime.chunks_rebuilt == 0,
                "Continuous paint leaves native topology and authored materials intact");

            using var map = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            map.Fill(new Color(.2f, .4f, .8f));
            var roughness = ImageTexture.CreateFromImage(map);
            ground.RoughnessTexture = roughness;
            ground.RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Blue;
            ground.Uv1Offset = new Vector3(.25f, .5f, .75f);
            map.Fill(new Color(.5f, .5f, 1));
            ground.NormalTexture = ImageTexture.CreateFromImage(map);
            ground.NormalEnabled = true;
            ground.NormalScale = .4f;
            runtime.sync();
            bool sameTexture = material.GetShaderParameter("ground_roughness_texture").AsGodotObject() == roughness;
            var channel = material.GetShaderParameter("ground_roughness_channel").AsVector4();
            var offset = material.GetShaderParameter("ground_offset").AsVector3();
            float normal = material.GetShaderParameter("ground_normal_strength").AsSingle();
            Check(sameTexture && channel == new Vector4(0, 0, 1, 0) && offset == ground.Uv1Offset && Mathf.IsEqualApprox(normal, .4f),
                $"Texture channels, UV offsets and normal strength survive conversion (texture={sameTexture}, channel={channel}, offset={offset}, normal={normal})");
            if (DisplayServer.GetName() != "headless") await RenderFrames(3);
        }
        finally
        {
            await Remove(view);
        }
    }
}
