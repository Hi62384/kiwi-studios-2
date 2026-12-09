using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class LiveMaterialPreviewTest : Node
{
    [Export(PropertyHint.Enum, "Preview,Cache,Benchmark,Material Stamps,Texture Material,Live Templates,Material Painting")] public int Suite { get; set; }
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string description)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", description);
    }

    private async Task Draw(int count = 18)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }

    private static double Difference(Image left, Image right)
    {
        if (left.GetSize() != right.GetSize()) return 1;
        double sum = 0;
        for (int y = 0; y < left.GetHeight(); y++)
        for (int x = 0; x < left.GetWidth(); x++)
        {
            var a = left.GetPixel(x, y);
            var b = right.GetPixel(x, y);
            sum += Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) + Math.Abs(a.A - b.A);
        }
        return sum / (left.GetWidth() * left.GetHeight() * 4.0);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: await Preview(); break;
                case 1: await Cache(); break;
                case 2: await Benchmark(); break;
                case 3: await MaterialStamps(); break;
                case 4: await TextureMaterialWorkflow(); break;
                case 5: await LiveTemplates(); break;
                case 6: await MaterialPainting(); break;
                default: throw new InvalidOperationException("Unknown live material fixture.");
            }
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            _failures++;
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"LIVE_MATERIAL suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Preview()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("A native renderer is required.");
        using var document = new KiwiImageDocument { canvas_size = new Vector2I(512, 128) };
        var layer = KiwiImageLayer.create("paint", document.canvas_size);
        layer.position = Vector2.Right * 16;
        document.layers.Add(layer);
        using var material = NaturalMaterialCatalog.create("wood/oak");
        material.texture_size = 512;
        material.relief = 0;
        var template = document.create_live_material(material);
        using var coverage = Image.CreateEmpty(512, 128, false, Image.Format.Rgba8);
        coverage.FillRect(new Rect2I(32, 32, 160, 64), new Color(1, 1, 1, 0.8f));
        coverage.SetPixel(101, 55, Colors.Transparent);
        var region = document.add_live_region(layer, template.id, ImageTexture.CreateFromImage(coverage),
            new Transform2D(0, new Vector2(37, 19)))!;
        using var original = region.coverage!.GetImage();
        var renderer = new KiwiImageRenderer();
        AddChild(renderer);
        try
        {
            renderer.sync(document);
            using var nativeSource = (await renderer.ReadSource(layer))!;
            using var native = (await renderer.ReadFlattened())!;
            renderer.preview_interactive_limit = 128;
            renderer.set_interactive_preview(true);
            renderer.set_preview_camera(new Vector2(256, 64), Vector2.Zero, 0.5);
            await Draw();
            Godot.Collections.Dictionary LayerView() => renderer.views[layer.id].AsGodotDictionary();
            Vector2I TargetSize() => LayerView()["base"].As<SubViewport>().Size;
            bool Reduced() => Mathf.IsEqualApprox(renderer.render_scale, 0.25);
            Check(Reduced(), "Interactive preview respects its resolution cap");
            Check(TargetSize() == new Vector2I(224, 128), "Only the scaled source plus fixed padding is allocated");
            Check(renderer.viewport.Size == new Vector2I(256, 64), "Screen viewport retains its requested size");
            var display = LayerView()["live_views"].AsGodotDictionary()[region.id].AsGodotDictionary()["display"].As<CanvasItem>();
            var shader = (ShaderMaterial)display.Material;
            Check(shader.GetShaderParameter("extent").AsVector2() == layer.dimensions &&
                Mathf.IsEqualApprox(shader.GetShaderParameter("texture_size").AsDouble(), 512), "Reduced preview preserves native texture mapping");
            using var low = renderer.export_viewport.GetTexture().GetImage();
            Check(Math.Abs(low.GetPixel(40, 24).A - 0.8) < 0.02 && low.GetPixel(15, 24).A < 0.01,
                "Camera compensation preserves the coverage and its position");
            using var expected = (Image)native.Duplicate();
            expected.Resize(256, 64, Image.Interpolation.Bilinear);
            Check(Difference(low, expected) < 0.02, "Reduced preview matches the native pattern and colors");
            using var currentCoverage = region.coverage.GetImage();
            Check(currentCoverage.GetSize() == document.canvas_size && currentCoverage.GetData().SequenceEqual(original.GetData()),
                "Adaptive rendering preserves native mask pixels");
            using var exactSource = (await renderer.ReadSource(layer))!;
            Check(exactSource.GetSize() == document.canvas_size && exactSource.GetData().SequenceEqual(nativeSource.GetData()),
                "Bucket reads exact native pixels at a reduced preview resolution");
            Check(exactSource.GetPixel(101, 55).A == 0, "Bucket readback retains a single-pixel hole");
            Check(Reduced(), "Reading Bucket source leaves interactive scale unchanged");
            using var rendered = (await renderer.ReadFlattened())!;
            Check(rendered.GetSize() == document.canvas_size && Difference(rendered, native) < 0.001, "Flattening uses native size and identical material output");
            Check(Reduced(), "Flattening restores the previous preview scale");
            renderer.set_preview_camera(new Vector2(512, 128), Vector2.Zero, 1);
            Check(Reduced(), "An active gesture keeps the reduced scale at high zoom");
            renderer.set_interactive_preview(false);
            Check(Reduced(), "Release keeps reduced preview through debounce");
            await ToSignal(GetTree().CreateTimer(0.42), SceneTreeTimer.SignalName.Timeout);
            await Draw();
            Check(Mathf.IsEqualApprox(renderer.render_scale, 1), "Idle high-zoom rendering refines to native resolution");
            Check(TargetSize() == new Vector2I(608, 224), "Idle refinement restores the native source targets");
            using var refined = renderer.export_viewport.GetTexture().GetImage();
            Check(Difference(refined, native) < 0.001, "Idle preview matches the native reference");
            using var sheet = Image.CreateEmpty(1536, 128, false, Image.Format.Rgba8);
            using var enlarged = (Image)low.Duplicate();
            enlarged.Resize(512, 128, Image.Interpolation.Bilinear);
            Image[] comparisons = { native, enlarged, refined };
            for (int i = 0; i < comparisons.Length; i++)
                sheet.BlitRect(comparisons[i], new Rect2I(0, 0, 512, 128), new Vector2I(i * 512, 0));
            sheet.SavePng("user://adaptive_material_preview.png");
            renderer.set_interactive_preview(true);
            Check(await renderer.BakeLiveMaterial(template.id), "The material bakes while the preview remains reduced");
            Check(layer.texture?.GetSize() == (Vector2)document.canvas_size, "The bake preserves native raster dimensions");
            using var baked = (await renderer.ReadFlattened())!;
            Check(Difference(baked, native) < 0.006, "Adaptive preview retains exact material bake quality");
        }
        finally
        {
            renderer.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
