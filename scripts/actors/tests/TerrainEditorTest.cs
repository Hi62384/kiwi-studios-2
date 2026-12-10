using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TerrainEditorTest : Node
{
    [Export(PropertyHint.Enum, "Brushes,Palette,Progressive Uploads")] public int Suite { get; set; }
    private int _checks;
    private int _failures;
    private KiwiEnvironmentRuntime? _runtime;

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
                case 0: Brushes(); Diagnostics(); break;
                case 1:
                    Palette();
                    if (DisplayServer.GetName() != "headless")
                        for (int frame = 0; frame < 3; frame++)
                            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    break;
                case 2: Uploads(); break;
                default: throw new InvalidOperationException("Unknown terrain test suite.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _runtime?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print($"TERRAIN_EDITOR suite={Suite} checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private static KiwiEnvironmentTerrain BrushTerrain()
    {
        var terrain = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(16, 16) };
        terrain.prepare();
        return terrain;
    }

    private void Brushes()
    {
        using var stamp = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        stamp.Fill(Colors.White);
        var names = KiwiEnvironmentViewport.brush_tools();
        const int center = 16 + 16 * 33;
        var options = new Settings { ["target"] = 1.0, ["terrace_step"] = .5, ["stamp"] = stamp };
        for (int mode = 0; mode < 13; mode++)
        {
            using var terrain = BrushTerrain();
            terrain.apply_samples(new Settings { [center] = 2.3 });
            float[] before = (float[])terrain.edits.Clone();
            var samples = terrain.sculpt(Vector2.Zero, 3, .8, 1, mode, .75, options);
            var after = samples["after"].AsGodotDictionary();
            Check(after.Count > 0 && !terrain.edits.SequenceEqual(before), $"{names[mode]} changes actual terrain samples");
            float[] changed = (float[])terrain.edits.Clone();
            terrain.apply_samples(samples["before"].AsGodotDictionary());
            Check(terrain.edits.SequenceEqual(before), $"{names[mode]} has exact sparse undo data");
            terrain.apply_samples(after);
            Check(terrain.edits.SequenceEqual(changed), $"{names[mode]} has exact sparse redo data");
            if (mode == 11)
                Check(Math.Abs(before.Sum(value => (double)value) - terrain.edits.Sum(value => (double)value)) < .00001,
                    "Erosion moves material downhill without losing mass");
        }
        using var circle = BrushTerrain();
        using var square = (KiwiEnvironmentTerrain)circle.Duplicate(true);
        circle.sculpt(Vector2.Zero, 2, 1, .01, 0);
        square.sculpt(Vector2.Zero, 2, 1, .01, 0, 0, new Settings { ["square"] = true });
        var point = new Vector2(1.5f, 1.5f);
        Check(square.sample(point)["height"].AsDouble() > 0 && circle.sample(point)["height"].AsDouble() == 0,
            "Square brush uses its square footprint");
        MaterialBrushes();
        TriangleSampling();
        ShorelineBrush();
    }

    private void Diagnostics()
    {
        using var terrain=BrushTerrain();
        terrain.apply_samples(new Settings {[16+16*33]=4.0});
        terrain.apply_material_samples(new Settings {[16+16*33]=1.0});
        var before=terrain.edits.ToArray();var mask=terrain.material_mask.ToArray();
        foreach(string mode in new[]{"Chunk boundaries","Vertex normals","Height","Slope","Material weight"})
        {
            using var image=TerrainDiagnosticOverlay.Create(terrain,mode);
            Check(image!=null&&image.GetWidth()==33&&image.GetHeight()==33,$"{mode} produces a real bounded editor map");
        }
        using var height=TerrainDiagnosticOverlay.Create(terrain,"Height");
        Check(height!=null&&height.GetPixel(16,16)!=height.GetPixel(0,0),"Height diagnostics distinguish sculpted peaks");
        Check(TerrainDiagnosticOverlay.Create(terrain,"Off")==null&&TerrainDiagnosticOverlay.Create(terrain,"River flow")==null,"Disabled or absent diagnostics do not allocate maps");
        Check(terrain.edits.SequenceEqual(before)&&terrain.material_mask.SequenceEqual(mask),"Diagnostics preserve authored terrain");
        using var caves=BrushTerrain();
        using var opening=new KiwiTerrainCave {roughness=0,radius_variation=0,chambers=new[]{new Vector4(-4,0,0,1.5f),new Vector4(4,-5,0,1.5f)}};
        caves.caves.Add(opening);using var openings=TerrainDiagnosticOverlay.Create(caves,"Cave entrances");
        Check(openings!=null&&openings.GetPixel(8,16).R>openings.GetPixel(24,16).R+.4f,"Cave entrance diagnostic distinguishes a real surface opening from a buried chamber");
        Check(TerrainDiagnosticOverlay.LodFactor(0)<TerrainDiagnosticOverlay.LodFactor(3)&&TerrainDiagnosticOverlay.UploadBudget(0)<TerrainDiagnosticOverlay.UploadBudget(3),"Preview presets change rendering and upload budgets");
    }

    private void ShorelineBrush()
    {
        using var terrain=BrushTerrain();var edits=new Settings();
        for(int z=0;z<33;z++)for(int x=0;x<33;x++)edits[x+z*33]=(x-16)*.25;
        edits[17+16*33]=2.0;edits[25+16*33]=3.5;terrain.apply_samples(edits);
        using var hydro=new KiwiTerrainHydrology {automatic_rivers=false,automatic_lakes=false,ocean_enabled=true};
        terrain.hydrology=hydro;Check(terrain.prepare_water(),"Shore brush fixture prepares connected ocean data");
        var before=terrain.edits.ToArray();const int bank=17+16*33,inland=25+16*33;
        using var changed=terrain.sculpt(Vector2.Zero,8,1,.01,13,0,new Settings {["shore_width"]=2.0});
        Check(terrain.edits[bank]<before[bank]&&terrain.edits[inland]==before[inland],
            "Shoreline smoothing relaxes the bank while preserving an inland peak inside the same brush");
        terrain.apply_samples(changed["before"].AsGodotDictionary());Check(terrain.edits.SequenceEqual(before),"Shoreline smoothing uses exact sparse undo");
        hydro.enabled=false;terrain.prepare_water();
        using var dry=terrain.sculpt(Vector2.Zero,8,1,1,13,0,new Settings {["shore_width"]=2.0});
        Check(dry["after"].AsGodotDictionary().Count==0&&terrain.edits.SequenceEqual(before),"Shore brush is a no-op without active water");
    }

    private void TriangleSampling()
    {
        using var terrain=new KiwiEnvironmentTerrain {resolution=3,dimensions=new Vector2(2,2)};
        terrain.prepare();terrain.apply_samples(new Settings { [4]=8.0 });
        var point=new Vector2(-.5f,-.5f);var sample=terrain.sample(point);
        using var mesh=terrain.chunk_mesh(Vector2I.Zero);using var triangles=mesh.GenerateTriangleMesh();
        using var hit=triangles.IntersectRay(new Vector3(point.X,20,point.Y),Vector3.Down);
        Check(hit.TryGetValue("position",out var value)&&Math.Abs(value.AsVector3().Y-sample["height"].AsDouble())<.00001,
            "Height queries match native triangle geometry rather than bilinear saddle heights");
        using var sampler=new EnvironmentTerrainSampler(terrain);
        Check(Math.Abs(sampler.Height(point)-sample["height"].AsDouble())<.00001&&sampler.Normal(point).DistanceTo(sample["normal"].AsVector3())<.00001,
            "Scatter and terrain queries share the same geometry and interpolated normals");
        Check(terrain.sample(new Vector2(float.NaN,0)).Count==0,"Terrain sampling safely rejects nonfinite coordinates");
    }

    private void MaterialBrushes()
    {
        const int center=16+16*33,neighbor=center+1;
        using var terrain=BrushTerrain();
        terrain.apply_samples(new Settings { [center]=2.0 });
        var heights=(float[])terrain.edits.Clone();
        var baseHeights=(float[])terrain._base.Clone();
        for(int mode=0;mode<6;mode++)
        {
            terrain.material_mask=new float[33*33];
            terrain.apply_material_samples(new Settings { [center]=mode is 1 or 3?.8:.2 });
            var before=(float[])terrain.material_mask.Clone();
            using var result=terrain.paint_material_mode(Vector2.Zero,2,1,1,mode,1,true);
            var changed=(float[])terrain.material_mask.Clone();
            Check(result["after"].AsGodotDictionary().Count>0&&!before.SequenceEqual(changed),$"Material brush {mode} changes the authored mask");
            Check(mode==1?changed[center]<before[center]:mode==3?changed[center]<before[center]&&changed[neighbor]>before[neighbor]:changed[center]>before[center],$"Material brush {mode} applies its intended operation");
            terrain.apply_material_samples(result["before"].AsGodotDictionary());
            Check(terrain.material_mask.SequenceEqual(before),$"Material brush {mode} sparse undo is exact");
            terrain.apply_material_samples(result["after"].AsGodotDictionary());
            Check(terrain.material_mask.SequenceEqual(changed),$"Material brush {mode} sparse redo is exact");
            Check(terrain.edits.SequenceEqual(heights)&&terrain._base.SequenceEqual(baseHeights),$"Material brush {mode} never changes terrain geometry");
        }
        using var session=new KiwiEnvironmentSession();
        var doc=session.environment()!;
        var item=doc.add_terrain(terrain);
        var source=(KiwiEnvironmentTerrain)doc.terrain(item.id)!;
        var initial=(float[])source.material_mask.Clone();
        var options=new Settings { ["material_brush_mode"]=5,["material_brush_weight"]=.4,["square"]=true };
        Check(session.begin_terrain(item.id,true),"Material brush starts a terrain history transaction");
        session.sculpt(Vector2.Zero,1,1,1,0,0,options);
        session.finish_terrain(false);
        var painted=(float[])source.material_mask.Clone();
        Check(Math.Abs(painted[center]-.4)<.00001,"Session fill uses the authored brush weight");
        session.undo();
        Check(source.material_mask.SequenceEqual(initial),"Material brush stroke undoes as one operation");
        session.redo();
        Check(source.material_mask.SequenceEqual(painted),"Material brush stroke redoes as one operation");
        session.begin_terrain(item.id,true);
        session.sculpt(Vector2.Zero,1,1,1,1,0,options);
        session.finish_terrain(true);
        Check(source.material_mask.SequenceEqual(painted),"Cancelling a material brush restores the mask exactly");
        const string path="user://terrain-material-brushes.res";
        try
        {
            var saved=ResourceSaver.Save(source,path,ResourceSaver.SaverFlags.Compress);
            using var loaded=ResourceLoader.Load<KiwiEnvironmentTerrain>(path,cacheMode:ResourceLoader.CacheMode.Ignore);
            Check(saved==Error.Ok&&loaded!=null&&loaded.material_mask.SequenceEqual(painted),"Painted terrain weights survive resource save/load");
        }
        finally{DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));}
    }

    private void Palette()
    {
        var terrain = new KiwiEnvironmentTerrain { resolution = 33, biomes = new KiwiTerrainBiomes() };
        terrain.prepare();
        using var shaderBuilder = new TerrainBiomeRender();
        int capacity = (int)shaderBuilder.capacity();
        var palette = (KiwiTerrainBiomes)terrain.biomes;
        for (int index = 0; index < capacity; index++)
        {
            var biome = KiwiTerrainBiomes.starter(0);
            biome["id"] = "layer" + index;
            biome["materials"] = new GArray { new StandardMaterial3D { AlbedoColor = Color.FromHsv(index / (float)capacity, .7f, .8f) } };
            palette.definitions.Add(biome);
        }
        terrain.prepare_biomes();
        var weights = terrain.biome_data["weights"].AsGodotDictionary();
        foreach (var key in weights.Keys.ToArray())
        {
            var values = weights[key].AsFloat32Array();
            Array.Fill(values, 1f / capacity);
            weights[key] = values;
        }
        var document = new KiwiEnvironmentDocument();
        var item = document.add_terrain(terrain);
        _runtime = new KiwiEnvironmentRuntime();
        AddChild(_runtime);
        _runtime.configure(document);
        var material = _runtime.nodes[item.id].As<Node3D>().GetNode<MeshInstance3D>("Chunk_0_0").GetSurfaceOverrideMaterial(0) as ShaderMaterial;
        Check(material != null && _runtime.errors.Length == 0 && material.GetShaderParameter($"layer{capacity + 1}_color").VariantType != Variant.Type.Nil,
            "Renderer binds every supported biome layer");
        if (material == null) return;
        var texture = material.GetShaderParameter($"weights{(capacity + 1) / 4}").As<Texture2D>();
        using var image = texture.GetImage();
        Check(Math.Abs(image.GetPixel(16, 16)[(capacity + 1) % 4] - 1.0 / capacity) < .00001,
            "Additional RGBA weight textures retain exact channel mapping");
        var chunk=_runtime.nodes[item.id].As<Node3D>().GetNode<MeshInstance3D>("Chunk_0_0");
        _runtime.terrain_debug_id=item.id;_runtime.terrain_debug_mode="Dominant biome";_runtime.terrain_preview_quality=0;
        _runtime.sync();
        Check(chunk.MaterialOverlay==null,"Normal scene runtime ignores terrain diagnostics");
        _runtime.progressive=true;_runtime.sync();
        Check(chunk.MaterialOverlay is ShaderMaterial overlay&&overlay.GetShaderParameter("fields").As<Texture2D>()!=null,"Editor runtime binds the diagnostic texture");
        Check(Math.Abs(chunk.LodBias-(float)terrain.lod_bias*.25f)<.0001f&&_runtime.chunks_rebuilt==0,"Preview quality changes detail without rebuilding authored geometry");
        _runtime.terrain_debug_mode="Off";_runtime.sync();
        Check(chunk.MaterialOverlay==null,"Turning diagnostics off clears the overlay");
        _runtime.terrain_debug_mode="Height";_runtime.sync();
        GD.Print($"TERRAIN PALETTE biome_materials={capacity} PBR_layers={capacity + 2}");
    }

    private void Uploads()
    {
        var terrain = new KiwiEnvironmentTerrain { resolution = 257, amplitude = 3 };
        var document = new KiwiEnvironmentDocument();
        var item = document.add_terrain(terrain);
        _runtime = new KiwiEnvironmentRuntime { progressive = true, upload_budget_usec = 1 };
        AddChild(_runtime);
        ulong started = Time.GetTicksUsec();
        _runtime.configure(document);
        double setup = (Time.GetTicksUsec() - started) / 1000.0;
        Check(_runtime.pending_chunks.Count == 64 && _runtime.chunks_rebuilt == 0, "Large preview queues GPU uploads");
        _runtime._process(0);
        Check(_runtime.pending_chunks.Count == 63 && _runtime.chunks_rebuilt == 1, "Small budget uploads one chunk per scheduling pass");
        double peak = 0;
        for (int pass = 0; pass < 100 && _runtime.pending_chunks.Count > 0; pass++)
        {
            started = Time.GetTicksUsec();
            _runtime._process(0);
            peak = Math.Max(peak, (Time.GetTicksUsec() - started) / 1000.0);
        }
        Check(_runtime.pending_chunks.Count == 0 && _runtime.nodes[item.id].As<Node3D>().GetChildCount() == 64,
            "Progressive preview commits all meshes and colliders");
        terrain.sculpt(new Vector2(-10, -10), 1, 1, 1, 0);
        _runtime.sync();
        var replacement = new KiwiEnvironmentDocument();
        var other = replacement.add_terrain();
        _runtime.configure(replacement);
        for (int pass = 0; pass < 100 && _runtime.pending_chunks.Count > 0; pass++)
            _runtime._process(0);
        Check(_runtime.pending_chunks.Count == 0 && _runtime.nodes.ContainsKey(other.id) && !_runtime.nodes.ContainsKey(item.id),
            "Switching sources discards pending uploads from the previous terrain");
        GD.Print($"ENVIRONMENT UPLOAD setup_ms={setup:F2} max_single_chunk_pass_ms={peak:F2} chunks=64");
    }
}
