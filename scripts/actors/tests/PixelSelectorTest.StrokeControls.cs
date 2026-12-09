using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PixelSelectorTest
{
    private async Task StrokeControls()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Stroke controls fixture needs rendered input.");
        var workspace = new ImageWorkspaceTestFixture();
        AddChild(workspace);
        var canvas = workspace.canvas;
        KiwiImageLayer Reset(string tool = "brush")
        {
            canvas.cancel_gesture();
            var document = new KiwiImageDocument { canvas_size = new Vector2I(48, 32) };
            workspace.document = document;
            var layer = KiwiImageLayer.create("basic", document.canvas_size);
            using var image = Bitmap(48, 32, Colors.Red);
            image.FillRect(new Rect2I(24, 0, 24, 32), Colors.Blue);
            layer.texture = ImageTexture.CreateFromImage(image);
            layer.paint_base = layer.texture;
            document.layers.Add(layer);
            canvas.document = document;
            canvas.selected = new Godot.Collections.Array<string> { layer.id };
            canvas.tool = tool;
            canvas.stroke_correct = true;
            canvas.correction_scale = 1;
            canvas.correction_strength = 1;
            canvas.brush_size = 8;
            canvas.brush_opacity = 1;
            canvas.hardness = 1;
            canvas.paint_selection_only = false;
            canvas.paint_new_layer = false;
            canvas.fill_threshold = 0.01;
            canvas.color = Colors.Green;
            workspace._undo.Clear();
            workspace._redo.Clear();
            return layer;
        }
        void Button(Vector2 point, bool pressed, bool control = false)
        {
            using var click = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, CtrlPressed = control,
                Position = canvas.origin() + point * (float)canvas.zoom };
            canvas._input_canvas(click);
        }
        void Motion(Vector2 point, bool control)
        {
            using var input = new InputEventMouseMotion { CtrlPressed = control, ButtonMask = MouseButtonMask.Left,
                Position = canvas.origin() + point * (float)canvas.zoom };
            canvas._input_canvas(input);
            canvas._Process(1.0 / 60);
        }
        static bool Close(double a, double b) => Math.Abs(a - b) < 0.0001;
        Color Pixel(KiwiImageLayer layer, int x, int y)
        {
            using var image = layer.texture!.GetImage();
            return image.GetPixel(x, y);
        }
        KiwiImageLayer First() => workspace.document!.layers[0];
        try
        {
            Reset();
            workspace._refresh_context();
            var scale = workspace.context.FindChild("CorrectionScale", owned: false) as DragNumber;
            var settings = workspace.context.FindChild("StrokeSettings", owned: false) as Button;
            var toolbar = workspace.context.FindChild("BrushToolbarRow", owned: false);
            Check(scale != null, "Stroke Correct exposes scale");
            Node? group = settings;
            while (group != null && group.GetParent() != toolbar) group = group.GetParent();
            Check(settings?.Visible == true && group?.GetIndex() == 2, "Stroke Correct appears next to the tool title");
            Check(scale?.GetParent().GetParent() is PopupPanel, "Detailed correction controls fit a compact popup");
            Check(toolbar is HBoxContainer, "Brush controls use a single toolbar row");
            if (scale == null) return;
            scale.Value = 2.5;
            Check(Close(canvas.correction_scale, 2.5), "The scale field updates stroke correction");
            double zoom = canvas.zoom;
            using var wheel = new InputEventMouseButton { Pressed = true, AltPressed = true, ButtonIndex = MouseButton.WheelUp };
            canvas._input_canvas(wheel);
            Check(Close(canvas.correction_scale, 2.75) && Close(scale.Value, 2.75), "Alt+wheel adjusts correction scale and the toolbar");
            Check(Close(canvas.zoom, zoom), "Correction scale does not zoom the canvas");
            wheel.ButtonIndex = MouseButton.WheelDown;
            canvas._input_canvas(wheel);
            Check(Close(canvas.correction_scale, 2.5), "Alt+wheel down reverses the adjustment");
            wheel.AltPressed = false;
            wheel.ShiftPressed = true;
            wheel.ButtonIndex = MouseButton.WheelUp;
            canvas._input_canvas(wheel);
            Check(Close(canvas.brush_size, 9) && Close(canvas.correction_scale, 2.5), "Shift+wheel changes only brush size");
            Check(Close(canvas.zoom, zoom), "Brush size shortcut does not zoom");
            wheel.ButtonIndex = MouseButton.WheelDown;
            canvas._input_canvas(wheel);
            Check(Close(canvas.brush_size, 7.92), "Brush wheel uses proportional steps");
            foreach (string tool in new[] { "fill", "pixel_select" })
            {
                canvas.tool = tool;
                canvas.pixel_mode = "fill";
                wheel.ButtonIndex = MouseButton.WheelUp;
                canvas._input_canvas(wheel);
                Check(Close(canvas.fill_threshold, 0.02), $"Shift+wheel increases threshold for {tool}");
                wheel.ButtonIndex = MouseButton.WheelDown;
                canvas._input_canvas(wheel);
                Check(Close(canvas.fill_threshold, 0.01), $"Shift+wheel decreases threshold for {tool}");
            }
            canvas.tool = "brush";
            wheel.ShiftPressed = false;
            wheel.CtrlPressed = true;
            canvas._input_canvas(wheel);
            Check(Close(canvas.brush_size, 7.92) && Close(canvas.fill_threshold, 0.01), "Ctrl+wheel leaves size and threshold");
            using var state = workspace.capture_state();
            canvas.correction_scale = 1;
            workspace.open_source(default, state);
            Check(Close(canvas.correction_scale, 2.5), "Correction scale persists across workspace switches");

            var left = new Vector2(12, 16);
            var layer = Reset();
            canvas.paint_new_layer = true;
            Button(left, true, true);
            Button(left, false, true);
            Check(Pixel(layer, 12, 16).A == 0 && Pixel(layer, 32, 16).A == 1, "Ctrl+brush erases");
            Check(workspace.document!.layers.Count == 1, "Temporary eraser leaves the original layer count");
            workspace.undo();
            Check(Pixel(First(), 12, 16).A == 1, "Temporary erasing undoes");
            workspace.redo();
            Check(Pixel(First(), 12, 16).A == 0, "Temporary erasing redoes");

            layer = Reset();
            Button(new Vector2(8, 16), true);
            Motion(new Vector2(16, 16), false);
            Motion(new Vector2(24, 16), true);
            Motion(new Vector2(36, 16), false);
            Button(new Vector2(36, 16), false);
            Check(Pixel(layer, 19, 16).A == 0, "Releasing Ctrl preserves erased pixels earlier in the stroke");
            Check(Pixel(layer, 36, 16).G > 0.9, "Releasing Ctrl resumes paint in the same stroke");
            Check(workspace._undo.Count == 1, "A mixed draw and erase gesture is one history action");
            layer = Reset("fill");
            Button(left, true, true);
            Button(left, false, true);
            Check(Pixel(layer, 12, 16).A == 0 && Pixel(layer, 32, 16).A == 1, "Ctrl+bucket erases its connected color region");
            workspace.undo();
            Check(Pixel(First(), 12, 16).A == 1, "Bucket erasing undoes");
            foreach (string mode in new[] { "brush", "fill", "fill_all" })
            {
                layer = Reset("pixel_select");
                canvas.pixel_mode = mode == "fill_all" ? "fill" : mode;
                canvas.pixel_match_all = mode == "fill_all";
                canvas.pixel_source = layer.texture!.GetImage();
                canvas.pixel_domain = new Rect2I(Vector2I.Zero, workspace.document!.canvas_size);
                SelectMask(workspace, canvas.pixel_domain, 1);
                Button(left, true, true);
                Button(left, false, true);
                Check(!canvas.selected_pixel(left) && canvas.selected_pixel(new Vector2(32, 16)), $"Ctrl subtracts pixels in {mode} mode");
                workspace.undo();
                Check(canvas.selected_pixel(left), $"Ctrl selection in {mode} mode undoes");
            }
            canvas.pixel_mode = "brush";
            workspace._refresh_context();
            Check(workspace.context.FindChild("PixelBoxSelect", owned: false) != null, "Pixel selection retains its Box Select toggle");
            Check(workspace.context.FindChildren("*", "Button", owned: false).OfType<Button>().All(button =>
                !button.TooltipText.StartsWith("Box crop", StringComparison.Ordinal) &&
                !button.TooltipText.StartsWith("Lasso crop", StringComparison.Ordinal)), "Pixel selection omits standalone crop icons");
        }
        finally { await CloseImage(workspace); }
    }
}
