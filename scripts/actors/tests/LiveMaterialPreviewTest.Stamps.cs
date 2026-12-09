using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class LiveMaterialPreviewTest
{
    private async Task MaterialStamps()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Material readback requires native rendering.");
        GetTree().Root.Size = new Vector2I(1200, 800);
        GetTree().Root.GuiEmbedSubwindows = true;
        var studio = new ImageWorkspaceTestFixture();
        AddChild(studio);
        studio.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var canvas = studio.canvas;
        var repair = (ImageRepairInteraction)canvas.repair_tool;
        var extent = new Vector2I(160, 96);
        var start = new Vector2(24, 48);
        var end = new Vector2(136, 48);
        KiwiImageDocument Document() => studio.document ?? throw new InvalidOperationException("The image fixture did not open a document.");
        void Setup(string application)
        {
            using var blank = Pixels(extent, Colors.Transparent);
            studio.open_source(ImageTexture.CreateFromImage(blank));
            studio._set_tool("brush");
            canvas.painting_mode = "material";
            Document().live_edit_enabled = true;
            canvas.paint_selection_only = false;
            canvas.brush_type = "normal";
            canvas.brush_size = 16;
            canvas.hardness = canvas.brush_opacity = canvas.material_strength = 1;
            var material = NaturalMaterialCatalog.create("wood/oak");
            material.application = application;
            material.spacing = 2;
            material.texture_size = 48;
            material.jitter = 0.5;
            material.random_rotation = 45;
            material.random_scale = 0.2;
            material.follow_direction = true;
            repair.material = material;
        }
        async Task Wait(Variant work)
        {
            if (work.VariantType != Variant.Type.Signal) return;
            var signal = work.AsSignal();
            await ToSignal(signal.Owner, signal.Name);
        }
        async Task Tick(int count = 5)
        {
            for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        KiwiImageLayer Layer() => studio._main_layer()!;
        KiwiLivePaintRegion Region() => Layer().live_paint[^1];
        async Task<Image> Output()
        {
            studio.renderer.sync(Document());
            await Tick();
            return (await studio.renderer.ReadSource(Layer()))!;
        }
        async Task Stroke()
        {
            await Wait(canvas._begin_paint(start));
            canvas._paint_line(start, end);
            await Wait(canvas._finish(end));
        }
        static double Delta(Color a, Color b) => new Vector4(a.R, a.G, a.B, a.A).DistanceTo(new Vector4(b.R, b.G, b.B, b.A));
        try
        {
            Setup("stamp");
            repair.material!.random_scale = 0;
            await Stroke();
            var coordinates = Region().coordinates;
            using var positionMap = coordinates?.GetImage();
            Check(positionMap?.GetFormat() == Image.Format.Rgf, "Stamp strokes store editable floating-point coordinates");
            Check(coordinates?.GetHeight() < 48 && Region().coordinate_rect.Size.Y < 0.5f, "Committed coordinate maps crop to the authored stroke");
            using var coverage = Region().coverage!.GetImage();
            Check(coverage.GetPixel(24, 48).A > 0.9 && coverage.GetPixel(40, 48).A < 0.05 && coverage.GetPixel(56, 48).A > 0.9,
                "Brush spacing produces distinct dabs through the shared coverage pipeline");
            using var before = await Output();
            string id = Document().active_live_material_id;
            var template = Document().live_material_for_id(id)!;
            using var changed = template.material!.copy_material();
            changed.parameters["primary"] = Colors.Red;
            changed.parameters["secondary"] = Colors.Yellow;
            studio._material_changed(changed);
            studio._commit();
            using var after = await Output();
            Check(Delta(before.GetPixel(24, 48), after.GetPixel(24, 48)) > 0.1, "Template recoloring updates existing stamps");
            using var current = Region().coverage!.GetImage();
            Check(current.GetData().SequenceEqual(coverage.GetData()), "Template changes preserve exact coverage");
            studio._select_live_material(id);
            await Wait(studio._bake_active_material());
            using var baked = await Output();
            Check(Delta(baked.GetPixel(24, 48), after.GetPixel(24, 48)) < 0.035, "Baking retains coordinate-mapped stamp appearance");
            studio.undo();
            Check(Region().coordinates != null && Document().live_material_for_id(id) != null, "Undo restores the editable stamp");
            studio._set_tool("eraser");
            canvas.brush_opacity = 0.5;
            await Wait(canvas._begin_paint(start));
            using var erasing = await Output();
            Check(erasing.GetPixel(24, 48).A is > 0.48f and < 0.52f, "An active eraser previews coverage immediately");
            canvas._paint_line(start, start);
            using var repeated = await Output();
            Check(repeated.GetPixel(24, 48).A is > 0.48f and < 0.52f, "Repeated preview uses one snapshot without cumulative opacity");
            await Wait(canvas._finish(start));
            studio.undo();
            using var restored = await Output();
            Check(restored.GetPixel(24, 48).A > 0.95f, "Eraser undo restores live stamp coverage");

            Setup("scatter");
            await Stroke();
            using var scattered = Region().coverage!.GetImage();
            using var mapping = Region().coordinates!.GetImage();
            Setup("scatter");
            await Stroke();
            using var nextCoverage = Region().coverage!.GetImage();
            using var nextMapping = Region().coordinates!.GetImage();
            Check(scattered.GetData().SequenceEqual(nextCoverage.GetData()) && mapping.GetData().SequenceEqual(nextMapping.GetData()),
                "Scatter jitter and coordinate variation repeat for the same seed");
            Check(nextCoverage.GetUsedRect().Size.Y > 16, "Scatter introduces positional variation");
            Setup("stamp");
            canvas.brush_opacity = 0.5;
            repair.material!.random_scale = 0;
            using var selection = Pixels(extent, Colors.Transparent);
            selection.FillRect(new Rect2I(0, 0, 32, 96), new Color(1, 1, 1, 0.5f));
            Document().pixel_selection = ImageTexture.CreateFromImage(selection);
            Document().pixel_selection_owner = Layer().id;
            canvas.sync_pixel_selection();
            canvas.paint_selection_only = true;
            await Stroke();
            using var selected = Region().coverage!.GetImage();
            Check(selected.GetPixel(24, 48).A is > 0.24f and < 0.26f, "Stamp coverage multiplies brush opacity by fractional selection");
            Check(selected.GetPixel(56, 48).A == 0, "The stamp cannot escape pixel selection");
            Setup("stamp");
            canvas.brush_type = "stroke_correct";
            canvas.correction_strength = 0.7;
            await Wait(canvas._begin_paint(start));
            double timestamp = Time.GetTicksUsec() / 1000000.0;
            for (int i = 1; i < 12; i++)
            {
                canvas._corrector!.add(new Vector2(24 + i * 10, 48 + 3 * MathF.Sin(i)), timestamp + i * 0.02);
                canvas._flush_corrected_stroke();
            }
            await Wait(canvas._finish(end));
            using var corrected = Region().coverage!.GetImage();
            Check(Region().coordinates != null && corrected.GetUsedRect().Size.X > 70, "Stroke Correct produces editable material stamps");
            Setup("stamp");
            Document().live_edit_enabled = false;
            await Stroke();
            using var raster = Layer().texture!.GetImage();
            Check(Document().live_materials.Count == 0 && raster.GetUsedRect().HasArea(), "Raster mode paints stamps without retaining a live template");
        }
        finally
        {
            studio.QueueFree();
            await Tick(6);
        }
    }
}
