using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ImageBrushTypesTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count)
    {
        for (int frame = 0; frame < count; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Wait(Variant result)
    {
        if (result.VariantType == Variant.Type.Signal)
        {
            var signal = result.AsSignal();
            await ToSignal(signal.Owner, signal.Name);
        }
    }

    private async void Run()
    {
        var root = GetTree().Root;
        root.Size = new Vector2I(1400, 850);
        root.GuiEmbedSubwindows = true;
        var studio = new ImageWorkspaceTestFixture();
        AddChild(studio);
        studio.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        using var source = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        source.Fill(Colors.Red);
        source.FillRect(new Rect2I(32, 0, 32, 64), Colors.Blue);
        try
        {
            studio.open_source(ImageTexture.CreateFromImage(source));
            await Wait(studio._set_tool("brush"));
            await Frames(2);
            var menu = studio.FindChild("BrushType", owned: false) as MenuButton;
            Check(menu?.GetPopup().ItemCount == 4, "Brush types use the styled menu with separators");
            Check(studio.FindChild("StrokeCorrect", owned: false) == null, "Stroke Correct is a brush type");
            menu!.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 2);
            var canvas = studio.canvas;
            Check(canvas.brush_type == "soften" && !canvas.stroke_correct, "Soften selects a separate brush type");
            Check(studio.FindChild("SoftenStrength", owned: false) != null, "Soften displays a strength control");

            canvas.soften_strength = 1;
            canvas.brush_size = 24;
            canvas.hardness = 1;
            canvas.brush_opacity = 1;
            canvas.color = Colors.Green;
            var center = new Vector2(32, 32);
            Image CurrentPixels() => studio._main_layer()!.texture!.GetImage();
            Vector2I sample = new(31, 32);
            await Wait(canvas._begin_paint(center));
            using var first = CurrentPixels();
            var edge = first.GetPixelv(sample);
            Check(edge.R > .1 && edge.B > .1 && edge.G < .01, "Soften blends neighboring pixels without using brush color");
            Check(first.GetPixel(4, 4) == Colors.Red, "Soften preserves pixels outside the brush");
            var before = first.GetData();
            for (int i = 0; i < 4; i++) canvas._paint_line(center, center);
            using (var repeated = CurrentPixels())
                Check(repeated.GetData().SequenceEqual(before), "Repeated dabs use the same snapshot without accumulating opacity");
            await Wait(canvas._finish(center));
            Check(studio._undo.Count == 1, "Soften records one history entry per gesture");
            studio.undo();
            using (var undo = CurrentPixels())
                Check(undo.GetData().SequenceEqual(source.GetData()), "Undo restores the original pixels");
            studio.redo();
            using (var redo = CurrentPixels())
                Check(redo.GetPixelv(sample).B > .1, "Redo restores softened pixels");
            studio.undo();
            canvas.soften_strength = 0;
            await Wait(canvas._begin_paint(center));
            using (var unchanged = CurrentPixels())
                Check(unchanged.GetData().SequenceEqual(source.GetData()), "Zero strength preserves the source");
            canvas.cancel_gesture();
            canvas.soften_strength = 1;
            using var mask = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            mask.FillRect(new Rect2I(24, 24, 16, 16), new Color(1, 1, 1, .5f));
            studio.document!.pixel_selection = ImageTexture.CreateFromImage(mask);
            studio.document.pixel_selection_owner = studio._main_layer()!.id;
            canvas.sync_pixel_selection();
            canvas.paint_selection_only = true;
            await Wait(canvas._begin_paint(center));
            using (var masked = CurrentPixels())
            {
                var blended = masked.GetPixelv(sample);
                Check(blended.B > 0 && blended.B < edge.B * .6, "Soften respects fractional selection alpha");
            }
            canvas.cancel_gesture();

            var preset = studio._current_paint_preset("Soften");
            Check(preset["brush_type"].AsString() == "soften" && preset["soften_strength"].AsDouble() == 1,
                "Presets remember the brush type and strength");
            var state = studio.capture_state();
            canvas.brush_type = "normal";
            studio.open_source(default, state);
            Check(canvas.brush_type == "soften", "Workspace state restores the active brush type");

            using var alpha = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
            alpha.FillRect(new Rect2I(0, 0, 16, 32), Colors.White);
            using var filtered = ImageSoftenBrush.prepare(alpha, 4);
            var pixel = filtered.GetPixel(15, 16);
            Check(pixel.A > 0 && Math.Abs(pixel.R / pixel.A - 1) < .02, "Filtering is alpha-aware at transparent edges");
            using var ink = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
            ink.Fill(Colors.White);
            using var mixed = ImageSoftenBrush.composite(alpha, filtered, ink, new Rect2I(0, 0, 32, 32), .5, 1, default, false);
            pixel = mixed.GetPixel(16, 16);
            Check(pixel.A > 0 && pixel.R > .98, "Partial strength avoids darkening transparent edges");
            canvas.paint_selection_only = false;
            studio._refresh_context();
            await Frames(5);

            menu = (MenuButton)studio.FindChild("BrushType", owned: false);
            var popup = menu.GetPopup();
            popup.Position = (Vector2I)(menu.GlobalPosition + new Vector2(0, menu.Size.Y));
            popup.Popup();
            await Frames(3);
            if (DisplayServer.GetName() != "headless")
            {
                using var screenshot = root.GetTexture().GetImage();
                screenshot.SavePng("user://brush_type_menu_ui.png");
            }
            popup.Hide();
            studio._action(Callable.From(() => studio._main_layer()!.effects = new() { studio._new_effect("emboss") }));
            studio._open_stack_editor(false);
            var editor = studio.GetNode<ImageStackEditor>("EffectStackEditor");
            var option = editor.FindChildren("*", "CheckButton", owned: false).OfType<CheckButton>()
                .FirstOrDefault(button => button.Text == "Preserve color");
            Check(option != null, "Emboss exposes Preserve Color in the effect editor");
            if (option != null)
            {
                bool Preserved() => studio._main_layer()!.effects[0].TryGetValue("preserve_color", out var flag) && flag.AsBool();
                option.ButtonPressed = true;
                Check(Preserved(), "The control changes Emboss");
                studio.undo();
                Check(!Preserved(), "Emboss Preserve Color supports undo");
                studio.redo();
                Check(Preserved(), "Emboss Preserve Color supports redo");
            }
            editor.close_editor();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            studio.QueueFree();
            await Frames(5);
            GD.Print($"IMAGE_BRUSH_TYPES checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }
}
