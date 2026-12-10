using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainGenerationTest : Node
{
    [Export(PropertyHint.Enum, "Workspace,Large Source,Geology,Waterfalls,Biome Inspector,Biome Painting,River Handles,Water Editing,Profiles,Biome Fields,Cave Workspace,Erosion Workspace,Erosion Fields,Drainage,Cave Brushes,Cave Biome Painting")] public int Suite { get; set; }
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
                case 0: await Workspace(); break;
                case 1: await LargeSource(); break;
                case 2: Geology(); break;
                case 3: await Waterfalls(); break;
                case 4: await BiomeInspector(); break;
                case 5: await BiomePainting(); break;
                case 6: await RiverHandles(); break;
                case 7: await WaterEditing(); break;
                case 8: Profiles(); break;
                case 9: BiomeFields(); break;
                case 10: await CaveWorkspace(); break;
                case 11: await ErosionWorkspace(); break;
                case 12: ErosionFields(); break;
                case 13: DrainageFields(); break;
                case 14: await CaveBrushes(); break;
                case 15: await CaveBiomePainting(); break;
                default: throw new InvalidOperationException("Unknown terrain generation fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await ProcessFrame();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"TERRAIN_GENERATION suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task ProcessFrame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    private async Task Drain(KiwiEnvironmentWorkspace workspace)
    {
        ulong deadline = Time.GetTicksMsec() + 20000;
        while (workspace._generation_jobs.Count > 0 && Time.GetTicksMsec() < deadline)
        {
            workspace._poll_generation();
            await ProcessFrame();
        }
        Check(workspace._generation_jobs.Count == 0, "Generation finishes within the bounded test window");
    }

    private async Task Workspace()
    {
        var workspace = new KiwiEnvironmentWorkspace();
        AddChild(workspace);
        using var document = new KiwiEnvironmentDocument();
        using var other = new KiwiEnvironmentDocument();
        try
        {
            string id = document.add_terrain().id;
            workspace.open_source(document);
            await ProcessFrame();
            KiwiEnvironmentTerrain Terrain() => (KiwiEnvironmentTerrain)workspace.session.environment()!.terrain(id)!;
            var terrain = Terrain();
            long signature = terrain.signature();

            workspace._regenerate_terrain(id, new Settings { ["resolution"] = 129, ["amplitude"] = 4.0, ["seed"] = 81 });
            Check(terrain.signature() == signature, "Background generation leaves the source intact before commit");
            await Drain(workspace);
            var generated = Terrain();
            Check(generated.resolution == 129 && generated.seed == 81 && generated.amplitude == 4 &&
                workspace.session.document.component(id)!.mesh!.vertices.Length == 129 * 129,
                "Worker commits the complete terrain and editable geometry together");
            workspace.session.undo();
            Check(Terrain().signature() == signature, "Background generation undoes as one operation");
            workspace.session.redo();
            Check(Terrain().seed == 81, "Background generation redoes exactly");

            workspace._regenerate_terrain(id, new Settings { ["resolution"] = 257, ["seed"] = 82 });
            workspace._cancel_generation();
            await Drain(workspace);
            Check(Terrain().seed == 81, "Cancellation keeps the authored terrain");

            workspace._regenerate_terrain(id, new Settings { ["resolution"] = 257, ["seed"] = 83 });
            var current = Terrain();
            current.apply_samples(new Settings { [0] = 1.0 });
            await Drain(workspace);
            Check(Terrain() == current && current.seed == 81 && current.edits[0] == 1,
                "A newer sculpt edit wins over late worker output");

            workspace._regenerate_terrain(id, new Settings { ["resolution"] = 257, ["seed"] = 84 });
            other.add_terrain();
            workspace.open_source(other);
            await Drain(workspace);
            Check(workspace.session.environment()!.environment_id == other.environment_id,
                "Switching documents keeps worker results within their owning tab");
            using var job = new EnvironmentGenerationJob();
            job.start(terrain, new Settings { ["resolution"] = 257 }, false);
            job.cancel();
            job.collect();
            Check(job.cancelled(), "Canceled workers can join safely");
        }
        finally
        {
            workspace.session._undo.Clear();
            workspace.session._redo.Clear();
            workspace.QueueFree();
            await ProcessFrame();
        }
    }

    private async Task LargeSource()
    {
        using var source = new KiwiEnvironmentTerrain();
        using var job = new EnvironmentGenerationJob();
        var settings = new Settings { ["resolution"] = 1025, ["dimensions"] = new Vector2(4096, 4096), ["amplitude"] = 20.0 };
        job.start(source, settings, false);
        ulong deadline = Time.GetTicksMsec() + 45000;
        while (!job.complete() && Time.GetTicksMsec() < deadline)
            await ProcessFrame();
        if (!job.complete()) job.cancel();
        job.collect();
        var terrain = job.terrain as KiwiEnvironmentTerrain;
        Check(job.error.Length == 0 && !job.cancelled() && terrain != null && terrain.resolution == 1025 &&
            terrain.validate().Length == 0, "Worker generates a real 1025-square source for four-kilometer terrain");
        if (terrain == null || job.mesh is not KiwiModelMesh mesh)
            throw new InvalidOperationException("Large job returned incomplete output.");
        Check(mesh.vertices.Length == 129 * 129 && mesh.faces.Count == 128 * 128 * 2,
            "Large terrain uses a bounded editing proxy");
        Check(terrain.chunk_keys.Count == 1024 && terrain.chunk_keys_stamp != 0, "Worker precomputes native chunk signatures");
        var coordinate = new Vector2I(16, 16);
        long key = terrain.chunk_geometry_key(coordinate);
        long corner = terrain.chunk_geometry_key(Vector2I.Zero);
        var samples = new Settings { [512 + 512 * 1025] = 5.0 };
        terrain.apply_samples(samples);
        terrain.prepare_geometry_keys();
        Check(terrain.chunk_geometry_key(coordinate) != key && terrain.chunk_geometry_key(Vector2I.Zero) == corner,
            "Large source edits invalidate only the affected chunks");

        using var session = new KiwiEnvironmentSession();
        var document = session.environment()!;
        var item = document.add_terrain(terrain);
        session.patch_editable(item.id, samples);
        Check(Math.Abs(item.mesh!.vertices[64 + 64 * 129].Y - terrain.height(512, 512)) < .00001,
            "Sculpting updates the corresponding editing proxy");
        const string path = "user://large-terrain.res";
        try
        {
            var saved = ResourceSaver.Save(terrain, path, ResourceSaver.SaverFlags.Compress);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentTerrain>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            loaded.prepare();
            Check(saved == Error.Ok && loaded.chunk_keys.Count == 1024 && loaded.chunk_keys_stamp == terrain.chunk_keys_stamp &&
                loaded.chunk_geometry_key(coordinate) == terrain.chunk_geometry_key(coordinate),
                "Native compressed resources preserve source changes and chunk signatures");
            if (DisplayServer.GetName() != "headless")
            {
                var runtime = new KiwiEnvironmentRuntime { progressive = true, upload_budget_usec = 1 };
                AddChild(runtime);
                ulong started = Time.GetTicksUsec();
                runtime.configure(document);
                GD.Print($"Large terrain queued in {(Time.GetTicksUsec() - started) / 1000.0:F2} ms");
                runtime._Process(0);
                Check(runtime.pending_chunks.Count == 1023 && runtime.chunks_rebuilt == 1,
                    "Renderer uploads one native chunk under the tiny scheduling budget");
                runtime.QueueFree();
                await ProcessFrame();
            }
        }
        finally
        {
            session._undo.Clear();
            session._redo.Clear();
            DirAccess.RemoveAbsolute(path);
        }
        GD.Print($"Large terrain generation took {job.elapsed_ms:F2} ms for {1025 * 1025} samples and {mesh.vertices.Length} proxy vertices");
    }

    private static double Value(Settings data, string key) => data.TryGetValue(key, out var value) ? value.AsDouble() : 0;

    private void Geology()
    {
        using var biomes = new KiwiTerrainBiomes();
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(32, 32), biomes = biomes };
        var grass = KiwiTerrainBiomes.starter(0);
        var volcano = KiwiTerrainBiomes.starter(11);
        grass["temperature"] = volcano["temperature"] = new Vector2(-100, 100);
        grass["humidity"] = volcano["humidity"] = new Vector2(0, 1);
        volcano["frequency"] = 1.0;
        volcano["landforms"] = new GArray { new Settings { ["type"] = "Crater", ["height"] = 5.0, ["width"] = 8.0, ["length"] = 8.0 } };
        biomes.definitions = new GArray { grass, volcano };
        terrain.prepare();
        terrain.prepare_biomes();
        Check(Value(terrain.biome_at(Vector2.Zero), "volcanic") == 0 && Math.Abs(terrain.height(16, 16)) < .0001,
            "Unsuitable geology suppresses volcanic biome growth and craters");
        terrain.geology = 5;
        terrain.prepare();
        terrain.prepare_biomes();
        Check(Value(terrain.biome_at(Vector2.Zero), "volcanic") > .4 && terrain.height(16, 16) < -2,
            "Volcanic geology enables biome suitability and actual crater geometry");

        using var erosion = new KiwiTerrainErosion { iterations = 30, rainfall = .1, strength = .6 };
        using var hard = new KiwiEnvironmentTerrain
        {
            resolution = 25, dimensions = new Vector2(24, 24), amplitude = 8, geology = 1, erosion = new GArray { erosion }
        };
        using var soft = (KiwiEnvironmentTerrain)hard.Duplicate(true);
        soft.geology = 3;
        hard.prepare();
        soft.prepare();
        double Measure(KiwiEnvironmentTerrain source) =>
            source.derived_fields[erosion.operation_id].AsGodotDictionary()["erosion"].AsFloat32Array().Sum();
        double hardErosion = Measure(hard);
        double softErosion = Measure(soft);
        Check(softErosion > hardErosion * 1.1 && erosion.strength == .6,
            "Rock resistance affects erosion without mutating the authored operation");
        GD.Print($"Hydraulic erosion measured {hardErosion:F3} on hard rock and {softErosion:F3} on soft rock");

        using var coast = new KiwiEnvironmentTerrain { resolution = 65, dimensions = new Vector2(64, 64) };
        coast.prepare();
        var samples = coast.edits;
        for (int z = 0; z < 65; z++)
        for (int x = 0; x < 65; x++)
            samples[x + z * 65] = (x - 32) * (z < 32 ? .08f : 1.4f);
        coast.edits = samples;
        using var water = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false, ocean_enabled = true };
        coast.hydrology = water;
        coast.prepare_water();
        using var coastBiomes = new KiwiTerrainBiomes
        {
            definitions = new GArray { KiwiTerrainBiomes.starter(0), KiwiTerrainBiomes.starter(12), KiwiTerrainBiomes.starter(13) }
        };
        coast.biomes = coastBiomes;
        coast.prepare_biomes();
        var gentle = coast.biome_at(new Vector2(2, -16));
        var cliff = coast.biome_at(new Vector2(2, 16));
        Check(Value(gentle, "beach") > Value(gentle, "rocky_coast") && Value(cliff, "rocky_coast") > Value(cliff, "beach"),
            "Shoreline distance and terrain slope distinguish sandy beaches from cliffs");
    }

    private async Task Waterfalls()
    {
        using var water = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false };
        water.manual_rivers.Add(new Settings
        {
            ["id"] = "fall", ["points"] = new Vector3[] { new(0, 3, -4), new(0, -2, 4) },
            ["follow_terrain"] = false, ["width"] = 2.0, ["depth"] = 1.0
        });
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, base_height = 3, dimensions = new Vector2(16, 16), hydrology = water };
        Check(terrain.prepare_water() && terrain.water_data["waterfalls"].AsGodotArray().Count == 1,
            "A river height drop generates real waterfall geometry and source metadata");
        using var document = new KiwiEnvironmentDocument();
        var item = document.add_terrain(terrain);
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(240, 180), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        try
        {
            var actor = new EnvironmentActorRuntime();
            viewport.AddChild(actor);
            actor.source_document = document;
            var content = (KiwiEnvironmentRuntime)actor.content!;
            content.configure(document);
            actor.set_active(true);
            var spray = content.nodes[item.id].As<Node3D>().GetNode<MultiMeshInstance3D>("Water/Spray");
            Check(spray.Multimesh.InstanceCount == water.spray_per_fall && spray.GetMeta("kiwi_physics_excluded", false).AsBool(),
                "Spray is one bounded batch outside terrain collision");
            var custom = spray.Multimesh.GetInstanceCustomData(0);
            var material = (ShaderMaterial)spray.MaterialOverride;
            actor.set_timeline_time(.4);
            Check(Mathf.IsEqualApprox(material.GetShaderParameter("liquid_time").AsDouble(), .4), "Spray consumes the exact timeline time");
            viewport.AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.Black,
                    AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 1
                }
            });
            var camera = new Camera3D { Position = new Vector3(4, 1, 7), Current = true };
            viewport.AddChild(camera);
            camera.LookAt(new Vector3(0, -1, 4));
            if (DisplayServer.GetName() != "headless")
            {
                async Task<byte[]> Capture(int frames)
                {
                    for (int frame = 0; frame < frames; frame++)
                        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    using var image = viewport.GetTexture().GetImage();
                    return image.GetData();
                }
                var original = await Capture(5);
                actor.set_timeline_time(.9);
                var moved = await Capture(3);
                actor.set_timeline_time(.4);
                var replayed = await Capture(3);
                Check(!original.SequenceEqual(moved) && original.SequenceEqual(replayed),
                    "Rendered waterfall animation changes with time and reproduces after rewind");
            }
            content.sync();
            Check(spray.Multimesh.GetInstanceCustomData(0) == custom, "Unchanged sources retain seeded spray distribution");
            water.waterfall_spray = false;
            content.sync();
            Check(!spray.Visible, "Disabling spray preserves the river source");
        }
        finally
        {
            viewport.QueueFree();
            await ProcessFrame();
        }
    }
}
