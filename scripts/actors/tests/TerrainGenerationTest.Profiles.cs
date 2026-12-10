using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainGenerationTest
{
    private void Profiles()
    {
        using var profiles = KiwiTerrainGenerator.profiles_options();
        using var landforms = KiwiTerrainGenerator.landforms_options();
        using var terrain = new KiwiEnvironmentTerrain { amplitude = 20, seed = 47 };
        var distinctProfiles = new System.Collections.Generic.List<float[]>();
        for (int index = 0; index < profiles.Count; index++)
        {
            terrain.generation = KiwiTerrainGenerator.preset(index);
            terrain.prepare();
            using var copy = (KiwiEnvironmentTerrain)terrain.Duplicate(true);
            copy.prepare();
            Check(terrain._base.SequenceEqual(copy._base), $"{profiles[index]} generates deterministic heights from saved settings");
            if (!distinctProfiles.Any(heights => heights.SequenceEqual(terrain._base)))
                distinctProfiles.Add((float[])terrain._base.Clone());
            if (index == 0)
                Check(terrain._base.All(height => height == 0), "Flat profile creates flat physical geometry");
            if (index == 3)
                Check(Height(terrain, Vector2.Zero) > Height(terrain, new Vector2(15, 15)) + 5,
                    "Island profile lowers the shoreline relative to its interior");
        }
        Check(distinctProfiles.Count >= 9, "Terrain profiles produce distinct physical geometry");

        var noise = KiwiTerrainGenerator.preset(9);
        terrain.generation = noise;
        terrain.amplitude = 10;
        var distinctNoise = new System.Collections.Generic.List<float[]>();
        for (int kind = 0; kind < 5; kind++)
        {
            noise.noise_type = kind;
            terrain.prepare();
            if (!distinctNoise.Any(heights => heights.SequenceEqual(terrain._base)))
                distinctNoise.Add((float[])terrain._base.Clone());
        }
        Check(distinctNoise.Count == 5, "All five coherent noise modes change sampled heights");

        var flat = KiwiTerrainGenerator.preset(0);
        terrain.generation = flat;
        terrain.amplitude = 0;
        foreach (Variant kind in landforms)
        {
            flat.layers = new GArray { new Settings {
                ["type"] = kind, ["center"] = new Vector2(-2, 1), ["width"] = 5,
                ["length"] = 12, ["height"] = 8, ["direction"] = 25, ["sharpness"] = 2
            } };
            terrain.prepare();
            Check(terrain._base.Any(height => Math.Abs(height) > 0.001), $"{kind} changes the physical elevations");
        }
        MountainRangeAndDunes();
        flat.layers = new GArray { new Settings {
            ["type"] = "Valley", ["width"] = 4, ["length"] = 15, ["height"] = 6,
            ["mask"] = new Settings { ["center"] = Vector2.Zero, ["radius"] = 5, ["falloff"] = 0.3 }
        } };
        terrain.prepare();
        Check(Height(terrain, Vector2.Zero) < -5 && Math.Abs(Height(terrain, new Vector2(0, 10))) < 0.00001,
            "Landform masks preserve terrain outside their authored area");
        var replace = new Settings { ["type"] = "Hill", ["width"] = 8, ["length"] = 8, ["height"] = 5, ["blend"] = "replace" };
        var add = new Settings { ["type"] = "Hill", ["width"] = 8, ["length"] = 8, ["height"] = 2, ["blend"] = "add" };
        flat.layers = new GArray { replace, add };
        terrain.prepare();
        double ordered = Height(terrain, Vector2.Zero);
        flat.layers = new GArray { add, replace };
        terrain.prepare();
        Check(Math.Abs(ordered - 7) < 0.001 && Math.Abs(Height(terrain, Vector2.Zero) - 5) < 0.001,
            "Geological layers evaluate in authored order");

        using var session = new KiwiEnvironmentSession();
        string id = session.add_terrain()!.id;
        KiwiEnvironmentTerrain Current() => (KiwiEnvironmentTerrain)session.environment()!.terrain(id)!;
        session.begin_terrain(id);
        session.sculpt(Vector2.Zero, 2, 1, 1, 0);
        session.finish_terrain();
        var sculpt = (float[])Current().edits.Clone();
        session.regenerate_terrain(id, new Settings { ["generation"] = KiwiTerrainGenerator.preset(2), ["amplitude"] = 10 });
        Check(Current().edits.SequenceEqual(sculpt), "Changing profiles preserves sculpt edits");
        session.undo();
        Check(Current().generation == null && Current().edits.SequenceEqual(sculpt), "Undo restores source and sculpt data");
        session.redo();
        Check(Current().generation is KiwiTerrainGenerator generator && generator.profile == 2, "Redo restores the procedural source");
        using var snapshot = (KiwiEnvironmentDocument)session.environment()!.snapshot();
        ((KiwiTerrainGenerator)((KiwiEnvironmentTerrain)snapshot.terrain(id)!).generation!).sharpness = 7;
        Check(((KiwiTerrainGenerator)Current().generation!).sharpness != 7, "History snapshots isolate editable generator settings");

        const string path = "user://terrain-generator.tres";
        try
        {
            var saved = ResourceSaver.Save(session.environment(), path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var reopened = (KiwiEnvironmentTerrain)loaded.terrain(id)!;
            reopened.prepare();
            Current().prepare();
            Check(saved == Error.Ok && reopened._base.SequenceEqual(Current()._base) && reopened.edits.SequenceEqual(sculpt),
                "Saved terrain reopens with matching generated and sculpted heights");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            session._undo.Clear();
            session._redo.Clear();
        }
    }

    private void MountainRangeAndDunes()
    {
        using var terrain=new KiwiEnvironmentTerrain { dimensions=new Vector2(64,64),resolution=129,amplitude=0,seed=11 };
        using var generator=KiwiTerrainGenerator.preset(0);
        terrain.generation=generator;
        var ridge=new Settings {["type"]="Mountain range",["width"]=7.0,["length"]=25.0,["height"]=18.0,
            ["sharpness"]=1.4,["ridge_complexity"]=.8,["branching"]=.6,["foothill_strength"]=.4,["slope_steepness"]=1.0,["variation_seed"]=37L};
        generator.layers=new GArray {ridge};
        terrain.prepare();
        var first=(float[])terrain._base.Clone();
        // Find the peak of each cross-section along the central 60% of the
        // range. A real connected ridge must remain high in every section.
        var sections=Enumerable.Range(34,61).Select(z=>Enumerable.Range(40,49).Select(x=>first[x+z*129]).Max()).ToArray();
        Check(sections.Min()>8&&sections.Max()-sections.Min()>1,"A mountain range has connected elevated ridges and distinct peaks");
        Check(Math.Abs(Height(terrain,new Vector2(24,0)))<.001&&Math.Abs(Height(terrain,new Vector2(0,30)))<.001,
            "The range transitions back to the base terrain outside its footprint");
        ridge["variation_seed"]=38L;terrain.prepare();
        Check(!first.SequenceEqual(terrain._base),"Changing only the mountain variation seed alters the ridge geometry");
        ridge["variation_seed"]=37L;terrain.prepare();
        Check(first.SequenceEqual(terrain._base),"Restoring the mountain seed reproduces exact geometry");
        ridge["branching"]=0.0;ridge["foothill_strength"]=0.0;terrain.prepare();
        Check(!first.SequenceEqual(terrain._base)&&terrain._base.Sum(v=>(double)v)<first.Sum(v=>(double)v),
            "Branching and foothills affect actual mountain volume");
        ridge["slope_steepness"]=2.0;terrain.prepare();
        Check(terrain._base.Sum(v=>(double)v)<first.Sum(v=>(double)v),"Slope controls change the generated slopes");
        var valley=new Settings {["type"]="Valley",["width"]=4.0,["length"]=12.0,["height"]=6.0,["valley_profile"]="U-shaped"};
        double broad=KiwiTerrainGenerator._landform(new Vector2(1.5f,0),valley);
        valley["valley_profile"]="V-shaped";
        Check(broad<KiwiTerrainGenerator._landform(new Vector2(1.5f,0),valley)-1,"U-shaped valleys have a wider floor than V-shaped valleys");
        var dune=new Settings {["type"]="Dunes",["width"]=12.0,["length"]=15.0,["height"]=5.0,["dune_spacing"]=3.0,["dune_irregularity"]=.5,["variation_seed"]=19L};
        generator.layers=new GArray {dune};terrain.prepare();
        var dunes=(float[])terrain._base.Clone();
        Check(dunes.Max()>4&&Math.Abs(Height(terrain,new Vector2(20,0)))<.001&&Math.Abs(Height(terrain,new Vector2(0,20)))<.001,
            "A new dune layer has a bounded footprint, independent of its wavelength");
        dune["dune_spacing"]=6.0;terrain.prepare();
        Check(!dunes.SequenceEqual(terrain._base),"Dune spacing changes physical geometry without enlarging its footprint");
        generator.layers=new GArray {ridge,dune,valley};terrain.prepare();
        const string path="user://terrain-geology-controls.tres";
        try
        {
            var saved=ResourceSaver.Save(terrain,path);
            using var loaded=ResourceLoader.Load<KiwiEnvironmentTerrain>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            loaded?.prepare();
            Check(saved==Error.Ok&&loaded!=null&&loaded._base.SequenceEqual(terrain._base)&&loaded.generation is KiwiTerrainGenerator loadedGenerator&&loadedGenerator.signature()==generator.signature(),
                "Mountain, valley and dune controls survive saving and reopening");
        }
        finally {DirAccess.RemoveAbsolute(path);}
    }

    private static double Height(KiwiEnvironmentTerrain terrain, Vector2 point) => terrain.sample(point)["height"].AsDouble();

    private void CoastalBiomes()
    {
        const int n=65;
        using var terrain=new KiwiEnvironmentTerrain {resolution=n,dimensions=new Vector2(64,64)};
        terrain.prepare();
        var sculpt=new Settings();for(int z=0;z<n;z++)for(int x=0;x<n;x++)
        {double slope=z<n/2?.1:.8;sculpt[x+z*n]=(x-32)*slope;}
        terrain.apply_samples(sculpt);
        using var water=new KiwiTerrainHydrology {automatic_rivers=false,automatic_lakes=false,ocean_enabled=true,sea_level=0};terrain.hydrology=water;
        Check(terrain.prepare_water(),"A mixed-slope shoreline generates actual water depth and distance fields");
        using var palette=new KiwiTerrainBiomes {latitude_range=Vector2.Zero,sea_temperature=24,base_humidity=.5,definitions=new GArray {KiwiTerrainBiomes.starter(0),KiwiTerrainBiomes.starter(12),KiwiTerrainBiomes.starter(13)}};
        terrain.biomes=palette;Check(terrain.prepare_biomes(),"Coastal biome rules evaluate with real water proximity");
        var sandy=terrain.biome_at(new Vector2(3,-16));var rocky=terrain.biome_at(new Vector2(3,16));var inland=terrain.biome_at(new Vector2(24,-16));
        Check(sandy["beach"].AsDouble()>sandy["rocky_coast"].AsDouble()&&rocky["rocky_coast"].AsDouble()>rocky["beach"].AsDouble(),
            "Gentle beaches and steep rocky shores receive different physical-slope suitability");
        Check(inland["beach"].AsDouble()<.00001&&inland["rocky_coast"].AsDouble()<.00001,
            "Coastal biome transitions do not leak far inland");
        Check(TerrainBiomeSampler.ShoreRange(100,new Vector2(-10000,8),.2,0,true)==0,
            "Legacy one-sided shore ranges cannot expand their transition into kilometres");
        for(int i=14;i<=16;i++)palette.definitions.Add(KiwiTerrainBiomes.starter(i));
        Check(terrain.prepare_biomes(),"Wet sand, wet rock and shallow seabed presets evaluate real depth");
        var wetSand=terrain.biome_at(new Vector2(0,-16));var wetRock=terrain.biome_at(new Vector2(0,16));var shallow=terrain.biome_at(new Vector2(-3,-16));
        Check(wetSand["wet_sand"].AsDouble()>wetSand["wet_rock"].AsDouble()&&wetRock["wet_rock"].AsDouble()>wetRock["wet_sand"].AsDouble()&&shallow["shallow_seabed"].AsDouble()>.1,
            "Wet shore materials distinguish gentle banks, rocky banks and submerged shallow regions");
        water.enabled=false;Check(terrain.prepare_water()&&terrain.prepare_biomes(),"Disabling water refreshes the coastal climate");
        Check(terrain.biome_at(Vector2.Zero)["beach"].AsDouble()==0&&terrain.biome_at(Vector2.Zero)["wet_sand"].AsDouble()==0,
            "Water-dependent materials do not cover dry terrains");
        using var onlyCoast=new KiwiTerrainBiomes {definitions=new GArray {KiwiTerrainBiomes.starter(12)}};
        terrain.biomes=onlyCoast;Check(terrain.prepare_biomes()&&terrain.biome_at(Vector2.Zero)["beach"].AsDouble()==0,
            "A single coast rule cannot become an unintended global fallback");
    }

    private void BiomeFields()
    {
        CoastalBiomes();
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(128, 128), amplitude = 15 };
        terrain.prepare();
        using var source = new KiwiTerrainBiomes { definitions = new GArray {
            KiwiTerrainBiomes.starter(0), KiwiTerrainBiomes.starter(1), KiwiTerrainBiomes.starter(2), KiwiTerrainBiomes.starter(7)
        } };
        terrain.biomes = source;
        Check(terrain.prepare_biomes() && terrain.biomes_valid(), "Climate generation derives a valid biome field");
        using var original = terrain.biome_data.Duplicate(true);
        var weights = terrain.biome_data["weights"].AsGodotDictionary().Values.Select(values => values.AsFloat32Array()).ToArray();
        bool normalized = true;
        bool mixed = false;
        for (int index = 0; index < 33 * 33; index++)
        {
            float sum = 0;
            int positive = 0;
            foreach (float[] field in weights)
            {
                float weight = field[index];
                sum += weight;
                if (weight > 0.01f) positive++;
                normalized &= weight >= 0 && weight <= 1;
            }
            normalized &= Math.Abs(sum - 1) < 0.00001;
            mixed |= positive > 1;
        }
        Check(normalized && mixed, "Suitability weights normalize and blend continuously");
        terrain.biome_key = 0;
        terrain.prepare_biomes();
        Check(terrain.biome_data.RecursiveEqual(original), "Identical terrain, seed and climate regenerate exactly");
        var sample = terrain.biome_at(new Vector2(0.27f, 0.83f));
        Check(Math.Abs(sample.Values.Sum(value => value.AsDouble()) - 1) < 0.00001 &&
            terrain.biome_at(new Vector2(1000, 1000)).Count == 0, "Spatial queries interpolate normalized weights and reject points outside terrain");

        source.sea_temperature = -35;
        terrain.prepare_biomes();
        Check(terrain.biome_at(Vector2.Zero).TryGetValue("snow", out Variant snow) && snow.AsDouble() > 0.95,
            "Cold climates favor the snow suitability rule");
        foreach (Variant definition in source.definitions)
            definition.AsGodotDictionary()["temperature"] = new Vector2(1000, 2000);
        terrain.prepare_biomes();
        Check(terrain.biome_at(Vector2.Zero)["grassland"].AsDouble() == 1, "The fallback covers regions where all suitability rules fail");
        source.paint_masks["forest"] = Enumerable.Repeat(1f, 33 * 33).ToArray();
        terrain.prepare_biomes();
        Check(terrain.biome_at(Vector2.Zero)["forest"].AsDouble() == 1, "Painted biome masks participate in normalized suitability");

        const string path = "user://terrain-biomes.tres";
        try
        {
            Error saved = ResourceSaver.Save(terrain, path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentTerrain>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && loaded.biomes_valid() && loaded.biome_at(Vector2.Zero).RecursiveEqual(terrain.biome_at(Vector2.Zero)),
                "Saving preserves climate fields, rules, stable IDs and masks");
            loaded.resolution = 65;
            loaded.prepare();
            loaded.prepare_biomes();
            Check(loaded.biome_at(Vector2.Zero)["forest"].AsDouble() == 1, "Changing resolution keeps authored mask coverage");
        }
        finally { DirAccess.RemoveAbsolute(path); }

        using var scatter = new KiwiEnvironmentScatter {
            palette = new GArray { new Settings { ["source"] = "fixture" } }, region = new Rect2(-8, -8, 16, 16),
            density = 0.1, biome_ids = new[] { "forest" }
        };
        var allowed = scatter.generate(terrain);
        scatter.biome_ids = new[] { "desert" };
        var rejected = scatter.generate(terrain);
        Check(allowed["count"].AsInt32() > 0 && rejected["count"].AsInt32() == 0, "Scatter respects biome suitability");
        var cancelled = source.generate(terrain, 1, Callable.From(() => true));
        Check(cancelled.TryGetValue("cancelled", out Variant stopped) && stopped.AsBool(),
            "Cancelling biome generation leaves partial arrays unpublished");

        var definitionWithLandform = KiwiTerrainBiomes.starter(0);
        definitionWithLandform["landforms"] = new GArray { new Settings { ["type"] = "Dunes", ["height"] = 4, ["width"] = 4, ["length"] = 16 } };
        using var sculpted = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(32, 32),
            biomes = new KiwiTerrainBiomes { definitions = new GArray { definitionWithLandform } } };
        sculpted.prepare();
        sculpted.prepare_biomes();
        double peak = sculpted.height(16, 16);
        long stable = sculpted.signature();
        sculpted.prepare();
        sculpted.prepare_biomes();
        Check(peak > 0.5 && sculpted.height(16, 16) == peak && sculpted.signature() == stable &&
            sculpted.derived_fields.ContainsKey("initial_biomes"), "Frozen biome weights modify terrain without a feedback cycle");
        definitionWithLandform["landforms"] = new GArray();
        sculpted.prepare();
        Check(Math.Abs(sculpted.height(16, 16)) < 0.00001, "Removing a biome landform restores the procedural base");

        using var names = KiwiTerrainBiomes.names_options();
        for (int index = 0; index < names.Count; index++)
        {
            var definition = KiwiTerrainBiomes.starter(index);
            Check(definition["name"].AsString() == names[index].AsString() && !string.IsNullOrEmpty(definition["id"].AsString()),
                $"Starter biome has editable identity {names[index]}");
        }
    }

    private string InstallTerrainTestProject(string name)
    {
        string folder = ProjectSettings.GlobalizePath($"user://terrain_{ActorData.new_id()}");
        DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
        var project = Project.create(name);
        string path = folder.PathJoin(".proj/Project.tres");
        if (ResourceSaver.Save(project, path) != Error.Ok)
            throw new InvalidOperationException("Could not save the test project.");
        project.TakeOverPath(path);
        StaticData.set_loaded_project(project);
        return folder;
    }

    private async Task CaveWorkspace()
    {
        GetTree().Root.Size = new Vector2I(1440, 900);
        string folder = InstallTerrainTestProject("Cave workspace");
        using var document = new KiwiEnvironmentDocument();
        using var source = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(16, 16) };
        string id = document.add_terrain(source).id;
        var workspace = EditTerrain(document, id);
        try
        {
            await Frames(5);
            workspace._add_cave(1);
            Check(workspace._generation_jobs.Count == 1 && CurrentTerrain(workspace, id).caves.Count == 0,
                "Adding a tunnel leaves the source unchanged until worker completion");
            await Drain(workspace);
            var terrain = CurrentTerrain(workspace, id);
            Check(terrain.caves.Count == 1 && terrain.volumes_valid(), "Completion commits editable source and generated geometry");

            await Frames(8);
            workspace.canvas.frame(true);
            workspace._refresh_properties();
            var cave = terrain.caves[0].As<KiwiTerrainCave>();
            string caveId = cave.cave_id;
            Vector3 old = cave.paths[0][2];
            Vector2 screen = workspace.canvas.project(old);
            using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = screen };
            workspace.canvas._GuiInput(down);
            var tool = (KiwiEnvironmentCaveTool)workspace.canvas.cave_tool;
            Check(tool._drag.Count > 0, "Clicking a visible cave handle begins a drag");

            var delta = new Vector2(25, 0);
            using var motion = new InputEventMouseMotion { Position = screen + delta, Relative = delta, ButtonMask = MouseButtonMask.Left };
            workspace.canvas._GuiInput(motion);
            Vector3 expected = tool._drag.TryGetValue("position", out Variant value) ? value.AsVector3() : old;
            Check(expected.DistanceTo(old) > 0.05f && cave.paths[0][2] == old, "Drag previews the point without editing the saved path");
            using var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = motion.Position };
            workspace.canvas._GuiInput(up);
            await Drain(workspace);
            Vector3 CurrentPoint() => CurrentTerrain(workspace, id).caves[0].As<KiwiTerrainCave>().paths[0][2];
            Check(CurrentPoint().DistanceTo(expected) < 0.00001f, "Releasing the handle commits an undoable generation action");
            workspace.session.undo();
            await Frames(5);
            Check(CurrentPoint() == old, "Undo restores the previous cave and generated data");
            workspace.session.redo();
            await Frames(5);
            var view = workspace.capture_state()["cave_view"].AsGodotDictionary();
            Check(view["cutaway"].AsBool() && view["id"].AsString() == caveId, "Workspace state retains the selected cave and cutaway");

            string path = folder.PathJoin("Cave.tres");
            Check((await Resolve(workspace.save_to(path))).AsInt32() == (int)Error.Ok, "Workspace saves both cave geometry and editable source");
            using var reopened = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(((KiwiEnvironmentTerrain)reopened.terrain(id)!).volumes_valid(), "Reopening does not require synchronous voxel regeneration");
            if (DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = GetTree().Root.GetTexture().GetImage();
                image.SavePng("res://.godot/verification/terrain_cave_workspace.png");
            }
        }
        finally
        {
            await Close(workspace);
            StaticData.set_loaded_project(null);
        }
    }

    private async Task ErosionWorkspace()
    {
        GetTree().Root.Size = new Vector2I(1280, 800);
        string folder = InstallTerrainTestProject("Terrain erosion");
        using var document = new KiwiEnvironmentDocument();
        using var source = new KiwiEnvironmentTerrain { amplitude = 10, generation = KiwiTerrainGenerator.preset(2) };
        string id = document.add_terrain(source).id;
        var workspace = new KiwiEnvironmentWorkspace();
        AddChild(workspace);
        try
        {
            Check(workspace.open_source(document), "Steep terrain opens as an editable environment");
            workspace.session.select(id);
            workspace._advanced_generation = true;
            workspace._refresh_properties();
            await Frames(8);
            var original = (float[])CurrentTerrain(workspace, id)._base.Clone();
            var operation = new KiwiTerrainErosion {
                mode = 1, iterations = 12, strength = 1, mobility = 1,
                mask = new Settings { ["center"] = Vector2.Zero, ["radius"] = 12, ["falloff"] = 0.2 }
            };
            workspace._expanded_landforms[operation.operation_id] = true;
            workspace._edit_erosion(id, Callable.From<GArray>(operations => operations.Add(operation)));
            Check(workspace._generation_jobs.Count == 1 && CurrentTerrain(workspace, id).erosion.Count == 0,
                "Worker keeps the previously authored terrain intact until commit");
            await Drain(workspace);
            var terrain = CurrentTerrain(workspace, id);
            Check(terrain.erosion.Count == 1 && !terrain._base.SequenceEqual(original) &&
                terrain.derived_fields.ContainsKey(operation.operation_id), "Erosion commits geometry and derived fields together");
            await Frames(8);
            var chunk = Chunk(workspace.canvas, id);
            var collider = chunk.GetNode<CollisionShape3D>("Collision/Shape");
            Check(collider.Shape is ConcavePolygonShape3D shape && chunk.Mesh.GetFaces().SequenceEqual(shape.GetFaces()),
                "The eroded mesh matches the physical collision surface");

            workspace.session.undo();
            await Frames(5);
            terrain = CurrentTerrain(workspace, id);
            Check(terrain.erosion.Count == 0 && terrain._base.SequenceEqual(original), "Undo restores the previous cached procedural surface");
            workspace.session.redo();
            await Frames(5);
            terrain = CurrentTerrain(workspace, id);
            Check(terrain.erosion.Count == 1 && !terrain._base.SequenceEqual(original), "Redo restores the eroded source and geometry");

            var cached = (float[])terrain._base.Clone();
            using var copy = (KiwiEnvironmentTerrain)terrain.Duplicate(true);
            copy.prepare();
            Check(copy._base.SequenceEqual(cached) && copy.derived_fields.ContainsKey(operation.operation_id),
                "A matching source reuses bounded CPU generation data and flow fields");
            string path = folder.PathJoin("Eroded Terrain.tres");
            var result = await Resolve(workspace.save_to(path));
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var reopened = (KiwiEnvironmentTerrain)loaded.terrain(id)!;
            reopened.prepare();
            Check(result.AsInt32() == (int)Error.Ok && reopened._base.SequenceEqual(cached) &&
                reopened.erosion[0].As<KiwiTerrainErosion>().iterations == 12,
                "Saving preserves editable erosion operations and matching terrain heights");
        }
        finally
        {
            await Close(workspace);
            StaticData.set_loaded_project(null);
        }
    }

    private async Task CaveBrushes()
    {
        GetTree().Root.Size = new Vector2I(1280, 800);
        using var document = new KiwiEnvironmentDocument();
        using var source = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(16, 16) };
        var cave = new KiwiTerrainCave { radius_variation = 0, roughness = 0, chambers = new[] { new Vector4(0, -3, 0, 2) } };
        source.caves.Add(cave);
        source.prepare_volumes();
        string id = document.add_terrain(source).id;
        var workspace = EditTerrain(document, id);
        TerrainSliceView? slice = null;
        try
        {
            await Frames(8);
            var canvas = workspace.canvas;
            var session = workspace.session;
            var tool = (KiwiEnvironmentCaveTool)canvas.cave_tool;
            KiwiEnvironmentTerrain Terrain() => CurrentTerrain(workspace, id);
            KiwiTerrainCave Cave() => Terrain().caves[0].As<KiwiTerrainCave>();
            canvas.camera.Position = new Vector3(0, -3, 0);
            var center = new Vector3(2, -3, 0);
            canvas.camera.LookAt(center);
            canvas.environment_tool = "Cave dig";
            canvas.brush_radius = 1;
            tool.strength = 1;
            Vector2 screen = canvas.project(center);
            int history = session._undo.Count;
            long before = Terrain().signature();
            using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = screen, Pressed = true };
            using var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = screen };
            canvas._GuiInput(down);
            Check(tool._stroke.Count > 0 && Terrain().signature() == before, "Cave brush previews without changing the saved source");
            canvas._GuiInput(up);
            await Drain(workspace);
            var current = Cave();
            current.prepare();
            Vector3 edge = center + Vector3.Right * 0.5f;
            Check(current.distance(edge) < 0 && session._undo.Count == history + 1, "Digging enlarges the real void as one history action");
            await Frames(8);
            canvas.environment_tool = "Cave fill";
            canvas._GuiInput(down);
            canvas._GuiInput(up);
            await Drain(workspace);
            current = Cave();
            current.prepare();
            Check(current.distance(edge) > 0, "Fill restores solid terrain in the excavated region");
            before = Terrain().signature();
            canvas._GuiInput(down);
            using var escape = new InputEventKey { Keycode = Key.Escape, Pressed = true };
            canvas._GuiInput(escape);
            Check(tool._stroke.Count == 0 && Terrain().signature() == before && workspace._generation_jobs.Count == 0,
                "Escape cancels a pending brush stroke before generation");

            using var smoothed = (KiwiTerrainCave)current.Duplicate(true);
            smoothed.roughness = 0.5;
            smoothed.prepare();
            var far = new Vector3(-3, -3, 0);
            double beforeNear = smoothed.distance(center), beforeFar = smoothed.distance(far);
            smoothed.edits.Add(new Settings { ["center"] = center, ["radius"] = 2.0, ["smooth"] = true, ["strength"] = 1.0 });
            Check(Math.Abs(smoothed.distance(center) - beforeNear) > 0.00001 && smoothed.distance(far) == beforeFar,
                "Smoothing changes only the region of the brush");
            using var weak = new KiwiTerrainCave { roughness = 0, chambers = new[] { new Vector4(0, 0, 0, 2) } };
            weak.prepare();
            Vector3 wall = Vector3.Right * 2;
            weak.edits.Add(new Settings { ["center"] = wall, ["radius"] = 2.0, ["strength"] = 0.25 });
            double low = weak.distance(wall);
            weak.edits[0]["strength"] = 1.0;
            Check(weak.distance(wall) < low - 0.5, "Strength affects signed distance independently of radius");

            workspace._regenerate_terrain(id, new Settings { ["voxel_cell_budget"] = 1 });
            await Drain(workspace);
            await Frames(10);
            Check(Terrain().voxel_cell_budget != 1 && workspace._generation_jobs.Count == 0 &&
                workspace.status.Text.Contains("budget", StringComparison.OrdinalIgnoreCase),
                "A failed budget leaves the previous terrain and reports the limit");
            workspace._regenerate_terrain(id, new Settings { ["resolution"] = 129 });
            workspace._cancel_generation();
            await Drain(workspace);
            Check(Terrain().resolution == 33, "Cancellation preserves the previous geometry and resolution");
            slice = new TerrainSliceView { source = Terrain() };
            AddChild(slice);
            slice._generate(-3);
            ulong deadline = Time.GetTicksMsec() + 10000;
            while (slice._job != null && Time.GetTicksMsec() < deadline) await ProcessFrame();
            using var image = slice.preview.Texture?.GetImage();
            Color air = image?.GetPixel(48, 48) ?? default;
            Color solid = image?.GetPixel(0, 0) ?? default;
            Check(image != null && air.G > air.R + 0.2f && solid.R > solid.G, "Density slice shows real cave air and surrounding solids");
        }
        finally
        {
            slice?.QueueFree();
            await Close(workspace);
        }
    }
}
