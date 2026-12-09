using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;
using Catalog = NaturalMaterialCatalog;

public partial class NaturalMaterialEngineTest : Node
{
    private const string Output = "res://.godot/verification";
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string message)
    {
        if (result) return;
        _failures++;
        GD.PushError(message);
    }

    private async void Run()
    {
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(Output);
            Check(NaturalMaterialShaderSource.source() == FileAccess.GetFileAsString("res://scripts/materials/natural_material_pattern.gdshaderinc"),
                "Exported ShaderInclude is byte-equivalent to development source");
            Check(Catalog.ids().Count == 143, "All legacy IDs preserved");
            foreach (string id in Catalog.ids())
            {
                using var material = Catalog.create(id);
                Check(NaturalMaterialEngine.normalize(NaturalMaterialEngine.settings_from_material(material))["material_id"].AsString() == id,
                    "Settings roundtrip: " + id);
                foreach (var parameter in Catalog.schema(id))
                    Check(material.parameters.ContainsKey(parameter["key"]), "Schema key: " + id);
            }

            var sample = Catalog.create("wood/oak");
            var copy = sample.copy_material();
            copy.parameters["primary"] = Colors.Red;
            Check(sample.parameters["primary"].AsColor() != copy.parameters["primary"].AsColor(), "Copies have independent parameters");
            var imported = copy.copy_material();
            using var empty = Image.CreateEmpty(2, 2, false, Image.Format.Rgba8);
            imported.image = ImageTexture.CreateFromImage(empty);
            imported.secondary = Catalog.create("geometry/checkerboard");
            imported.mix_amount = .4;
            var adapted = NaturalMaterialEngine.material_from_settings(NaturalMaterialEngine.settings_from_material(imported));
            Check(adapted.image == imported.image && adapted.secondary?.material_id == "geometry/checkerboard" && adapted.mix_amount == .4,
                "Scene settings preserve imported image and material mixer");
            string preset = NaturalMaterialPresets.save_material(copy);
            Check(preset.Length > 0, "Shared preset saves");
            try
            {
                var loaded = NaturalMaterialPresets.load_material(preset);
                Check(loaded?.parameters["primary"].AsColor() == Colors.Red, "Shared preset roundtrip");
                if (loaded != null)
                {
                    loaded.parameters["primary"] = Colors.Blue;
                    Check(NaturalMaterialPresets.load_material(preset)?.parameters["primary"].AsColor() == Colors.Red,
                        "Editing an instance never mutates the preset");
                }
            }
            finally { NaturalMaterialPresets.remove(preset); }

            if (DisplayServer.GetName() == "headless")
                GD.Print($"Natural Material data checks: {_failures} failures; GPU tests require display renderer");
            else if (OS.GetCmdlineUserArgs().Contains("--compatibility-only"))
                await Compatibility();
            else
            {
                await RenderCatalog();
                await CheckParameters();
                await CheckTiling();
                await Compatibility();
                await CheckMaps(sample);
                await CheckSpatial();
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        GD.Print($"Natural Material engine: {_failures} failures");
        GetTree().Quit(_failures);
    }

    private async Task<Image> Preview(KiwiTextureMaterial value, Vector2I size, Vector2? extent = null,
        Transform2D? frame = null, Texture2D? coordinates = null, Rect2? coordinateRect = null) =>
        await TextureMaterialRenderer.ReadPreview(this, value, size, extent ?? Vector2.Zero,
            frame ?? Transform2D.Identity, coordinates, coordinateRect ?? new Rect2(0, 0, 1, 1))
        ?? throw new InvalidOperationException("Material preview returned no image.");

    private async Task Frames(int count)
    {
        for (int index = 0; index < count; index++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }

    private static bool Equal(Image first, Image second) => first.GetData().SequenceEqual(second.GetData());
    private static Vector2I Tile(int index, int width, int height, int columns) => new(index % columns * width, index / columns * height);

    private async Task RenderCatalog()
    {
        var viewport = new SubViewport { Disable3D = true, Size = new Vector2I(1430, 1232), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        viewport.AddChild(new ColorRect { Size = viewport.Size, Color = new Color("151d24") });
        var ids = Catalog.ids();
        for (int index = 0; index < ids.Count; index++)
        {
            var value = Catalog.create(ids[index]);
            value.blending = "replace";
            Vector2 position = Tile(index, 110, 112, 13);
            viewport.AddChild(new ColorRect { Position = position, Size = new Vector2(108, 92), Material = TextureMaterialRenderer.material(value, new Vector2(256, 256)) });
            var caption = new Label { Text = value.label, Position = position + new Vector2(0, 92) };
            caption.AddThemeFontSizeOverride("font_size", 10);
            viewport.AddChild(caption);
        }
        await Frames(6);
        using var image = viewport.GetTexture().GetImage();
        image.SavePng(Output.PathJoin("natural_material_catalog.png"));
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < ids.Count; index++)
        {
            using var tile = image.GetRegion(new Rect2I(Tile(index, 110, 112, 13), new Vector2I(108, 92)));
            Check(tile.GetPixel(30, 30) != Colors.Magenta, "Material renders: " + ids[index]);
            fingerprints.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(tile.GetData())));
        }
        Check(fingerprints.Count > 130, "Catalog presets retain distinct appearance");
        GD.Print($"Catalog renders {ids.Count} presets, {fingerprints.Count} distinct pixel fingerprints");
        viewport.QueueFree();
        foreach (var family in Catalog.categories().Keys)
        {
            string name = family.AsString();
            var familyIds = ids.Where(id => Catalog.category(id) == name).ToArray();
            using var sheet = Image.CreateEmpty(1024, 256 * ((familyIds.Length + 3) / 4), false, Image.Format.Rgba8);
            for (int index = 0; index < familyIds.Length; index++)
            {
                using var tile = await Preview(Catalog.create(familyIds[index]), new Vector2I(240, 240), new Vector2(256, 256));
                sheet.BlitRect(tile, new Rect2I(0, 0, 240, 240), Tile(index, 256, 256, 4));
            }
            Check(sheet.SavePng(Output.PathJoin($"natural_{name.ToLowerInvariant()}_family.png")) == Error.Ok, "Family sheet saved: " + name);
        }
    }

    private async Task CheckParameters()
    {
        var inactive = new List<string>();
        foreach (string id in Catalog.ids())
        foreach (var parameter in Catalog.schema(id))
        {
            string key = parameter["key"].AsString();
            if (key == "roughness") continue;
            using var material = Catalog.create(id);
            material.parameters[key] = parameter["min"];
            using var low = await Preview(material, new Vector2I(111, 111), new Vector2(256, 256));
            material.parameters[key] = parameter["max"];
            using var high = await Preview(material, new Vector2I(111, 111), new Vector2(256, 256));
            if (Equal(low, high)) inactive.Add($"{id}:{key}");
        }
        GD.Print("Inactive exposed parameters: ", string.Join(", ", inactive));
        Check(inactive.Count == 0, "Every exposed structure control changes real output");
    }

    private async Task CheckTiling()
    {
        foreach (string id in new[] { "wood/oak", "metal/hammered_metal", "fabric/denim", "stone/marble", "ground/gravel", "illustration/crosshatching", "noise/simplex_noise" })
        {
            using var value = Catalog.create(id);
            value.relief = 0;
            float scale = (float)value.texture_size;
            using var image = await Preview(value, new Vector2I(256, 128), new Vector2(scale * 2, scale));
            using var left = image.GetRegion(new Rect2I(0, 0, 128, 128));
            using var right = image.GetRegion(new Rect2I(128, 0, 128, 128));
            double mean = left.GetData().Zip(right.GetData(), (x, y) => Math.Abs(x - y)).Average();
            GD.Print($"Periodic repeats {id}: mean {mean:F5}/255");
            Check(mean < .05, "Seamless repeat pixels match: " + id);
        }
    }

    private async Task Compatibility()
    {
        var size = new Vector2I(128, 128);
        using var value = Catalog.create("wood/oak");
        using var plain = await Preview(value, size);
        value.secondary = Catalog.create("geometry/checkerboard");
        value.mix_amount = 1;
        using var mixed = await Preview(value, size);
        Check(!Equal(mixed, plain), "Specialized legacy mixer renders independent second family");
        value.mix_amount = 0;
        using var disabled = await Preview(value, size);
        Check(Equal(disabled, plain), "Disabled mixer preserves original output");
        using var imported = Image.CreateEmpty(64, 32, false, Image.Format.Rgba8);
        imported.Fill(Colors.Red);
        imported.FillRect(new Rect2I(32, 0, 32, 32), new Color(0, 0, 1, .5f));
        using var checker = Catalog.create("geometry/checkerboard");
        checker.image = ImageTexture.CreateFromImage(imported);
        checker.texture_size = 32;
        using var bitmap = await Preview(checker, new Vector2I(64, 32));
        Check(bitmap.GetPixel(16, 16).R > .9 && bitmap.GetPixel(48, 16).B > .9, "Imported image preserves aspect ratio");
        Check(Math.Abs(bitmap.GetPixel(48, 16).A - .5) < .01, "Imported image preserves partial alpha");
        using var coverage = Image.CreateEmpty(64, 32, false, Image.Format.Rgba8);
        coverage.FillRect(new Rect2I(0, 0, 32, 32), new Color(1, 1, 1, .5f));
        checker.coverage = ImageTexture.CreateFromImage(coverage);
        using var covered = await Preview(checker, new Vector2I(64, 32));
        Check(Math.Abs(covered.GetPixel(16, 16).A - .5) < .01 && covered.GetPixel(48, 16).A == 0, "Coverage multiplies alpha");
        await CheckCoordinates();
    }

    private async Task CheckCoordinates()
    {
        using var value = Catalog.create("wood/oak");
        value.alignment = "canvas";
        var size = new Vector2I(64, 64);
        using var coordinates = Image.CreateEmpty(64, 64, false, Image.Format.Rgf);
        void WriteCoordinates(Vector2 offset)
        {
            for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
                coordinates.SetPixel(x, y, new Color(x + .5f + offset.X, y + .5f + offset.Y, 0, 1));
        }
        WriteCoordinates(Vector2.Zero);
        using var original = await Preview(value, size);
        using var mapped = await Preview(value, size, size, coordinates: ImageTexture.CreateFromImage(coordinates));
        Check(Equal(mapped, original), "Identity float coordinate map preserves rendered material");
        var offset = new Vector2(12, 5);
        WriteCoordinates(offset);
        using var coordinateTexture = ImageTexture.CreateFromImage(coordinates);
        using var remapped = await Preview(value, size, size, coordinates: coordinateTexture);
        using var shifted = await Preview(value, size, size, new Transform2D(0, offset));
        Check(!Equal(remapped, original), "Stamp coordinate map changes placement without modifying the generator");
        Check(Equal(remapped, shifted), "Stamp pixel coordinates agree with ordinary material mapping");
        using var mask = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        var region = new Rect2I(16, 16, 32, 32);
        mask.FillRect(region, Colors.White);
        value.coverage = ImageTexture.CreateFromImage(mask);
        using var full = await Preview(value, size, size, coordinates: coordinateTexture);
        using var croppedImage = coordinates.GetRegion(region);
        using var cropped = ImageTexture.CreateFromImage(croppedImage);
        using var croppedPreview = await Preview(value, size, size, coordinates: cropped, coordinateRect: new Rect2(.25f, .25f, .5f, .5f));
        Check(Equal(croppedPreview, full), "Cropped coordinate maps preserve exact covered pixels for baking");
    }

    private async Task<Settings> ReadMaps(KiwiTextureMaterial material, Vector2I size, GArray outputs)
    {
        var result = NaturalMaterialEngine.render_maps(this, material, size, outputs);
        if (result.VariantType != Variant.Type.Signal)
            return result.AsGodotDictionary();
        var signal = result.AsSignal();
        var args = await ToSignal(signal.Owner, signal.Name);
        return args[0].AsGodotDictionary();
    }

    private async Task CheckMaps(KiwiTextureMaterial sample)
    {
        var size = new Vector2I(256, 256);
        ulong started = Time.GetTicksUsec();
        var maps = await ReadMaps(sample, size, new GArray { "albedo", "height", "normal", "roughness", "metallic" });
        Check(maps.Count == 5, "All requested output channels render");
        GD.Print($"Five 256px output maps: {(Time.GetTicksUsec() - started) / 1000.0:F2} ms");
        foreach (var output in maps)
            output.Value.As<Image>().SavePng(Output.PathJoin($"natural_wood_{output.Key.AsString()}.png"));
        started = Time.GetTicksUsec();
        var cached = await ReadMaps(sample, size, new GArray { "albedo" });
        Check(Equal(cached["albedo"].As<Image>(), maps["albedo"].As<Image>()), "Cached deterministic albedo");
        GD.Print($"Cached 256px output: {(Time.GetTicksUsec() - started) / 1000.0:F2} ms");
        using var uncached = await Preview(sample, size);
        using var repeat = await Preview(sample, size);
        Check(Equal(uncached, repeat), "Identical parameters and seed produce identical GPU pixels");
        using var original = sample.copy_material();
        sample.texture_size *= 2;
        using var resized = await Preview(sample, size);
        Check(!Equal(resized, uncached), "Texture size changes structure independently of coverage");
        original.relief = .8;
        using var embossed = await Preview(original, size);
        Check(!Equal(embossed, uncached), "Height-derived emboss changes appearance");
        original.light_direction += 180;
        using var relit = await Preview(original, size);
        Check(!Equal(relit, embossed), "Emboss responds to light direction");
    }

    private async Task CheckSpatial()
    {
        var viewport = new SubViewport { Size = new Vector2I(640, 320), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        var camera = new Camera3D { Position = new Vector3(0, .8f, 3.2f), Fov = 35 };
        viewport.AddChild(camera);
        camera.LookAt(Vector3.Zero);
        viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-40, -25, 0), LightEnergy = 2 });
        for (int index = 0; index < 2; index++)
        {
            var settings = NaturalMaterialEngine.defaults(index == 0 ? "wood/oak" : "metal/hammered_metal");
            settings["relief"] = .6;
            settings["mapping"] = index == 0 ? "uv" : "triplanar";
            viewport.AddChild(new MeshInstance3D
            {
                Mesh = new SphereMesh(), Scale = Vector3.One * 1.6f, Position = new Vector3(-.7f + index * 1.4f, 0, 0),
                MaterialOverride = NaturalMaterialEngine.create_spatial_material(settings)
            });
        }
        await Frames(8);
        using var image = viewport.GetTexture().GetImage();
        image.SavePng(Output.PathJoin("natural_spatial.png"));
        Check(image.GetPixel(200, 160) != image.GetPixel(0, 0), "Spatial materials render actual mesh surfaces");
        using var mixture = Catalog.create("wood/oak");
        mixture.secondary = Catalog.create("geometry/checkerboard");
        mixture.mix_amount = .8;
        viewport.GetChild<MeshInstance3D>(2).MaterialOverride = NaturalMaterialEngine.spatial_material(mixture);
        await Frames(4);
        using var rendered = viewport.GetTexture().GetImage();
        Check(!Equal(rendered, image), "Spatial material compiles and renders shared secondary mixer");
        viewport.QueueFree();
    }
}
