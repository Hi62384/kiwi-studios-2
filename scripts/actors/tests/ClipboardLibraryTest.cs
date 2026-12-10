using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ClipboardLibraryTest : Node
{
    [Export(PropertyHint.Enum, "Resources,Scale,Restart,Persistence,Environment Portability")] public int Suite { get; set; }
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
                case 0: Resources(); break;
                case 1: await Scale(); break;
                case 2: Restart(); break;
                case 3: Persistence(); break;
                case 4: await EnvironmentPortability(); break;
                default: throw new InvalidOperationException("Unknown clipboard fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        if (Suite == 4)
        {
            for (int frame = 0; frame < 3; frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        GD.Print($"CLIPBOARD_LIBRARY suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static Settings Entries(KiwiClipboardStore store) => store.data["entries"].AsGodotDictionary();

    private void Resources()
    {
        using var store = KiwiClipboardStore.open_store("user://clipboard_resource_tests_" + ActorData.new_id());
        try
        {
            using var bitmap = Image.CreateEmpty(6, 5, false, Image.Format.Rgba8);
            bitmap.Fill(Colors.Turquoise);
            using var document = new KiwiImageDocument { output_path = "C:/a-different-project/deleted-original.png" };
            var layer = KiwiImageLayer.create("image", new Vector2I(6, 5));
            layer.texture = ImageTexture.CreateFromImage(bitmap);
            document.layers.Add(layer);
            string imageId = store.save(document, "Layered image");
            Check(imageId.Length > 0, "Layered images save without the original output file");
            using var copy = ResourceLoader.Load<KiwiImageDocument>(store.entry_path(imageId), cacheMode: ResourceLoader.CacheMode.Ignore);
            using var copiedImage = copy.layers[0].texture!.GetImage();
            Check(copy.layers.Count == 1 && copiedImage.GetPixel(2, 2).B > .7 && copy.output_path.Length == 0,
                "Layer pixels survive independently of the output destination");

            using var session = new KiwiModelSession();
            // The native primitive catalog calls the cuboid primitive Box.
            var parent = session.add("Box");
            var child = session.add("Sphere");
            child.parent_id = parent.id;
            string modelId = store.save(session.document, "Hierarchical model");
            using var model = ResourceLoader.Load<KiwiModelDocument>(store.entry_path(modelId), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(model.components.Count == 2 && model.components[1].parent_id == model.components[0].id,
                "Geometry and parenting survive clipboard serialization");

            string shaderPath = store.root.PathJoin("Source.gdshader");
            using (var file = FileAccess.Open(shaderPath, FileAccess.ModeFlags.Write))
                file.StoreString("// Surface shader with a comment\nshader_type spatial;\nvoid fragment(){ ALBEDO=vec3(0.2,0.5,0.8); }\n");
            string shaderId = store.save(shaderPath, "Surface shader");
            Check(shaderId.Length != 0 && store.entry_path(shaderId).EndsWith(".gdshader", StringComparison.Ordinal),
                "File-backed shaders retain the compatible resource format");
            DirAccess.RemoveAbsolute(shaderPath);
            using var shader = ResourceLoader.Load<Shader>(store.entry_path(shaderId), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(shader.Code.Contains("ALBEDO", StringComparison.Ordinal), "Saved shader code survives removing its source file");

            using var audio = new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 8000, Data = new byte[] { 0, 0, 5, 0, 10, 0, 5, 0 } };
            string audioId = store.save(audio, "Embedded sound");
            using var stream = ResourceLoader.Load<AudioStreamWav>(store.entry_path(audioId), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(stream != null && stream.Data.SequenceEqual(audio.Data), "Embedded PCM persists independently of files");

            using var noise = new NoiseTexture2D { Width = 32, Height = 32, Noise = new FastNoiseLite { Seed = 37 } };
            using var authored = new ShaderMaterial
            {
                Shader = new Shader { Code = "shader_type spatial; uniform sampler2D detail; void fragment(){ALBEDO=texture(detail,UV).rgb;}" }
            };
            authored.SetShaderParameter("detail", noise);
            string materialId = store.save(authored, "Procedural material");
            Check(materialId.Length > 0, "Procedural material saves: " + store.error);
            using var material = ResourceLoader.Load<ShaderMaterial>(store.entry_path(materialId), cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(material != null && (material.GetShaderParameter("detail").AsGodotObject() as NoiseTexture2D)?.Noise is FastNoiseLite restored &&
                restored.Seed == 37, "Shader materials preserve editable noise dependencies");
            Check(store.entry_path("../../outside").Length == 0, "Clipboard IDs reject paths outside the store");
            using var text = new ActorObjectData
            {
                type_id = "text_settings", values = new Settings { [new StringName("text")] = "C:/this is text, not a file" }
            };
            Check(store.save(text, "Literal text").Length > 0, "Literal text does not become a dependency path");
            Check(store.save(store.root.PathJoin("Missing.obj"), "Unsupported").Length == 0 && store.error.Length > 0,
                "Missing resources return an explicit error");
            session._undo.Clear();
            session._redo.Clear();
        }
        finally
        {
            store.close();
        }
    }

    private async Task Scale()
    {
        GetTree().Root.Size = new Vector2I(1280, 900);
        var service = KiwiSuperClipboardService.active() ?? throw new InvalidOperationException("Clipboard autoload is missing.");
        service.store?.close();
        var store = KiwiClipboardStore.open_store("user://clipboard_scale_" + ActorData.new_id());
        service.store = store;
        using var material = new ActorObjectData
        {
            type_id = "material", values = new Settings { [new StringName("roughness")] = .5 }
        };
        string source = store.save(material, "Material");
        var next = store.data.Duplicate(true);
        var entries = next["entries"].AsGodotDictionary();
        for (int index = 0; index < 999; index++)
        {
            string id = ActorData.new_id();
            var duplicate = entries[source].AsGodotDictionary().Duplicate(true);
            duplicate["id"] = id;
            duplicate["name"] = $"Material {index:D4}";
            entries[id] = duplicate;
        }
        if (!store.commit("Populate fixture library", next)) throw new InvalidOperationException(store.error);
        string path = store.entry_path(source);
        ulong started = Time.GetTicksUsec();
        service.toggle();
        var window = (KiwiClipboardWindow)service.window!;
        try
        {
            ulong deadline = Time.GetTicksMsec() + 15000;
            while (window.files.ItemCount < 1000 && Time.GetTicksMsec() < deadline)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            double elapsed = (Time.GetTicksUsec() - started) / 1000.0;
            bool loaded = ResourceLoader.HasCached(path);
            Check(window.files.ItemCount == 1000 && !loaded, "A thousand items open incrementally without loading asset contents");
            var drag = service.drag_payload(new[] { source });
            Check(drag.TryGetValue("type", out var kind) && kind.AsString() == "super_clipboard" && drag.ContainsKey("clipboard_ids"),
                "Internal organization drag works without an open project");
            using var report = FileAccess.Open("user://super_clipboard_benchmark.json", FileAccess.ModeFlags.Write);
            report.StoreString(Json.Stringify(new Settings
            {
                ["entries"] = 1000, ["open_ms"] = elapsed,
                ["metadata_bytes"] = Json.Stringify(store.data).Length, ["asset_contents_loaded"] = loaded
            }, "  "));
        }
        finally
        {
            window._close();
        }
    }

    private void Restart()
    {
        const string manifest = "user://clipboard_restart_path.txt";
        string path = FileAccess.GetFileAsString(manifest).Trim();
        if (path.Length == 0 || !DirAccess.DirExistsAbsolute(path))
            throw new InvalidOperationException("Run the clipboard persistence fixture before the separate-process restart check.");
        using var store = KiwiClipboardStore.open_store(path);
        try
        {
            Check(store.folder_valid("default") && Entries(store).Count >= 3, "A persistent library reopens in a separate process");
        }
        finally
        {
            store.close();
        }
    }
}
