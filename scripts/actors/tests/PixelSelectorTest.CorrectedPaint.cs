using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PixelSelectorTest
{
    private async Task CorrectedPaint()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Corrected paint fixture needs a renderer.");
        var settings = new ImageWorkspaceTestFixture();
        AddChild(settings);
        try
        {
            settings.canvas.tool = "brush";
            settings.canvas.stroke_correct = true;
            settings._refresh_context();
            var strength = (HSlider)settings.context.FindChild("CorrectionStrength", owned: false);
            strength.EmitSignal(Slider.SignalName.DragStarted);
            strength.Value = 25;
            strength.Value = 75;
            Check(settings.saves == 0 && Near(settings.canvas.correction_strength, 0.75), "Slider drag previews without repeated saves");
            strength.EmitSignal(Slider.SignalName.DragEnded, true);
            Check(settings.saves == 1 && Near(settings.saved_strength, 0.75), "Slider release saves the final value");
            strength.Value = 50;
            Check(settings.saves == 2 && Near(settings.saved_strength, 0.5), "A keyboard-style strength change saves immediately");
            await ComparePointerPaths(settings);
        }
        finally { await CloseImage(settings); }

        var workspace = new KiwiImageWorkspace();
        AddChild(workspace);
        var canvas = workspace.canvas;
        KiwiImageLayer Blank(Vector2I? extent = null)
        {
            canvas.cancel_gesture();
            var layer = BlankLayer(workspace, extent ?? new Vector2I(256, 192));
            canvas.tool = "brush";
            canvas._active_mode = "freehand";
            canvas.stroke_correct = true;
            canvas.correction_strength = 0.85;
            canvas.correction_scale = 1;
            canvas.brush_size = 12;
            canvas.brush_opacity = 0.4;
            canvas.hardness = 0.85;
            canvas.color = Colors.Blue;
            canvas.paint_new_layer = false;
            canvas.paint_selection_only = false;
            workspace._undo.Clear();
            workspace._redo.Clear();
            return layer;
        }
        async Task<Vector2> Draw(Vector2 start, int count = 120, int cadence = 4)
        {
            await AwaitResult(canvas._begin_paint(start));
            var corrector = canvas._corrector ?? throw new InvalidOperationException("Correction did not start.");
            double began = corrector._last_time;
            Vector2 point = start;
            for (int index = 1; index < count; index++)
            {
                point = start + new Vector2(index, (float)(8 * Math.Sin(index * 0.04) + Math.Sin(index * 1.7)));
                corrector.add(point, began + index / 120.0);
                if (index % cadence == 0) canvas._flush_corrected_stroke();
            }
            canvas._flush_corrected_stroke();
            return point;
        }
        async Task DrawAndFinish(Vector2 start, int count = 120, int cadence = 4) => await AwaitResult(canvas._finish(await Draw(start, count, cadence)));
        static byte[] Pixels(KiwiImageLayer layer)
        {
            using var image = layer.texture!.GetImage();
            return image.GetData();
        }
        KiwiImageLayer Layer() => workspace.document!.layers[0];
        var start = new Vector2(30, 60);
        try
        {
            var layer = Blank();
            Vector2 endpoint = await Draw(start);
            byte[] preview = canvas._paint_image!.GetData();
            canvas._flush_corrected_stroke();
            Check(canvas._paint_image.GetData().SequenceEqual(preview), "An unchanged corrected preview never adds paint");
            Check(Pixels(layer).SequenceEqual(preview), "The GPU preview displays the corrected pixels");
            await AwaitResult(canvas._finish(endpoint));
            Check(Pixels(layer).SequenceEqual(preview), "Finalization preserves the exact preview pixels");
            using var image = layer.texture!.GetImage();
            float peak = 0;
            bool continuous = true;
            for (int x = 30; x < 150; x++)
            {
                bool covered = false;
                for (int y = 45; y < 80; y++)
                {
                    float alpha = image.GetPixel(x, y).A;
                    peak = Math.Max(peak, alpha);
                    covered |= alpha > 0.1f;
                }
                continuous &= covered;
            }
            Check(continuous, "The corrected stroke covers every sampled column");
            Check(peak is > 0.3f and <= 0.405f, "Revising the tail preserves translucent opacity");
            Check(workspace._undo.Count == 1, "One corrected stroke creates one edit");
            workspace.undo();
            Check(!Layer().texture!.GetImage().GetUsedRect().HasArea(), "Undo restores the untouched layer");
            workspace.redo();
            Check(Pixels(Layer()).SequenceEqual(preview), "Redo reproduces the final pixels");
            layer = Blank();
            await DrawAndFinish(start, cadence: 1);
            Check(Pixels(layer).SequenceEqual(preview), "Refresh cadence leaves thickness and opacity unchanged");
            Blank();
            await Draw(new Vector2(20, 40), 40);
            canvas.cancel_gesture();
            Check(!Layer().texture!.GetImage().GetUsedRect().HasArea() && workspace._undo.Count == 0, "Cancellation leaves source pixels and history intact");
            Blank();
            canvas.paint_new_layer = true;
            await DrawAndFinish(new Vector2(20, 40), 40);
            Check(workspace.document!.layers.Count == 2 && workspace._undo.Count == 1, "New corrected stroke layers commit as one action");
            workspace.undo();
            Check(workspace.document!.layers.Count == 1, "Undo removes the added stroke layer");

            layer = Blank();
            using (var selection = Bitmap(256, 192, Colors.Transparent))
            {
                selection.FillRect(new Rect2I(0, 0, 80, 192), Colors.White);
                canvas.selection = selection;
                canvas.paint_selection_only = true;
                await DrawAndFinish(start);
                using var painted = layer.texture!.GetImage();
                Check(painted.GetPixel(40, 65).A > 0 && painted.GetPixel(110, 60).A == 0, "Correction respects selected-only painting");
                canvas.selection = null;
            }
            layer = Blank();
            layer.position = new Vector2(30, 20);
            layer.rotation = 0.4;
            Vector2 transformed = workspace.document!.world_transform(layer) * new Vector2(50, 60);
            await DrawAndFinish(transformed, 40);
            Check(layer.texture!.GetImage().GetPixel(50, 60).A > 0.1, "Corrected drawing maps into the transformed layer");
            layer = Blank();
            canvas.zoom = 2.5;
            canvas.pan = new Vector2(200, -80);
            await DrawAndFinish(start);
            Check(Pixels(layer).SequenceEqual(preview), "Zoom and pan preserve document-space correction");

            layer = Blank();
            canvas.brush_opacity = 1;
            canvas.color = new Color(0.2f, 0.4f, 0.8f);
            layer.properties["value_basics"] = new Settings { ["brightness"] = 0.1 };
            await DrawAndFinish(start);
            Color stored = layer.texture!.GetImage().GetPixel(70, 68);
            Check(Near(stored.R, 0.1, 0.02) && Near(stored.G, 0.3, 0.02) && Near(stored.B, 0.7, 0.02),
                "Corrected paint inverts live color adjustments");
            Blank();
            var test = new Vector2(50, 60);
            canvas.stroke_correct = false;
            await AwaitResult(canvas._begin_paint(test));
            Check(canvas._corrector == null, "Disabled correction leaves the regular stroke path");
            await AwaitResult(canvas._finish(test));
            Blank();
            canvas.correction_strength = 0;
            await AwaitResult(canvas._begin_paint(test));
            Check(canvas._corrector == null, "Zero strength leaves the uncorrected path");
            await AwaitResult(canvas._finish(test));
            foreach (string mode in new[] { "line", "curve", "circle" })
            {
                Blank();
                canvas._active_mode = mode;
                await AwaitResult(canvas._begin_paint(test));
                Check(canvas._corrector == null && canvas._drag == "shape_stroke", $"Correction preserves {mode} strokes");
                canvas.cancel_gesture();
            }
            Blank();
            canvas.tool = "eraser";
            await AwaitResult(canvas._begin_paint(test));
            Check(canvas._corrector == null, "Eraser keeps its own path");
            canvas.cancel_gesture();

            layer = Blank(new Vector2I(1600, 1200));
            canvas.brush_size = 240;
            ulong started = Time.GetTicksUsec();
            await DrawAndFinish(new Vector2(400, 400), 80);
            GD.Print($"Corrected 240px brush on a 1600x1200 image took {(Time.GetTicksUsec() - started) / 1000.0:F1} ms");
            Check(layer.texture!.GetImage().GetPixel(440, 400).A > 0.1, "A large brush preserves expected coverage");
            canvas.stroke_correct = true;
            canvas.correction_strength = 0.72;
            using var preset = workspace._current_paint_preset("Corrected brush");
            Check(preset["stroke_correct"].AsBool() && Near(preset["correction_strength"].AsDouble(), 0.72), "Brush presets store correction");
            using var state = workspace.capture_state();
            canvas.stroke_correct = false;
            canvas.correction_strength = 0.1;
            workspace.open_source(default, state);
            Check(canvas.stroke_correct && Near(canvas.correction_strength, 0.72), "Tab switching restores correction");
            const string path = "user://stroke_settings.tres";
            try
            {
                workspace._persist_paint_presets(path);
                canvas.stroke_correct = false;
                canvas.correction_strength = 0.1;
                workspace._load_paint_presets(path);
                Check(canvas.stroke_correct && Near(canvas.correction_strength, 0.72), "Stored preferences restore correction");
            }
            finally { DirAccess.RemoveAbsolute(path); }
        }
        finally { await CloseImage(workspace); }
    }

    private static bool Near(double a, double b, double tolerance = 0.0001) => Math.Abs(a - b) < tolerance;

    private static KiwiImageLayer BlankLayer(KiwiImageWorkspace workspace, Vector2I size)
    {
        var document = new KiwiImageDocument { canvas_size = size };
        var layer = KiwiImageLayer.create("basic", size);
        document.layers.Add(layer);
        workspace.document = document;
        workspace.canvas.document = document;
        workspace.canvas.selected = new Godot.Collections.Array<string> { layer.id };
        return layer;
    }

    private async Task ComparePointerPaths(KiwiImageWorkspace workspace)
    {
        var canvas = workspace.canvas;
        var outline = Enumerable.Range(0, 601).Select(index =>
        {
            double angle = index / 600.0 * Math.Tau;
            double noise = Math.Sin(angle * 19) * 4 + Math.Sin(angle * 61);
            return new Vector2(225 + (float)(Math.Cos(angle) * (155 + noise)), 210 + (float)(Math.Sin(angle) * (160 + noise)));
        }).ToArray();
        using var comparison = Bitmap(910, 420, new Color("293541"));
        for (int y = 0; y < 420; y += 24)
            for (int x = 0; x < 910; x += 24)
                if ((x / 24 + y / 24) % 2 == 0)
                    comparison.FillRect(new Rect2I(x, y, Math.Min(24, 910 - x), Math.Min(24, 420 - y)), new Color("34414f"));
        byte[]? baseline = null;
        foreach (bool enabled in new[] { false, true })
        {
            var layer = BlankLayer(workspace, new Vector2I(450, 420));
            canvas.tool = "brush";
            canvas.color = Colors.Black;
            canvas.brush_size = 3;
            canvas.brush_opacity = 1;
            canvas.hardness = 1;
            canvas.zoom = 1;
            canvas.pan = Vector2.Zero;
            canvas.stroke_correct = !enabled;
            workspace._refresh_context();
            var type = (MenuButton)workspace.context.FindChild("BrushType", owned: false);
            type.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, enabled ? 1 : 0);
            ((HSlider)workspace.context.FindChild("CorrectionStrength", owned: false)).Value = 100;
            using var down = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = canvas.origin() + outline[0] };
            canvas._input_canvas(down);
            Check((canvas._corrector != null) == enabled, "Real toolbar selection controls mouse-input correction");
            using var motion = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left };
            for (int index = 1; index < outline.Length; index++)
            {
                motion.Position = canvas.origin() + outline[index];
                canvas._input_canvas(motion);
                if (index % 4 == 0) canvas._Process(1.0 / 60);
            }
            using var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = canvas.origin() + outline[^1] };
            canvas._input_canvas(up);
            await RenderFrames(1);
            using var result = layer.texture!.GetImage();
            comparison.BlendRect(result, new Rect2I(Vector2I.Zero, result.GetSize()), new Vector2I(enabled ? 460 : 0, 0));
            if (enabled) Check(baseline != null && !result.GetData().SequenceEqual(baseline), "Identical input creates different corrected pixels");
            else baseline = result.GetData();
        }
        comparison.SavePng("user://stroke_correction_comparison.png");
    }
}
