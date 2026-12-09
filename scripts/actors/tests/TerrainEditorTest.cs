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
                case 0: Brushes(); break;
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
