using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PixelSelectorTest
{
    private async Task<Variant> AwaitResult(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result;
        var signal = result.AsSignal();
        var args = await ToSignal(signal.Owner, signal.Name);
        return args.Length == 1 ? args[0] : default;
    }

    private async Task RenderFrames(int count)
    {
        for (int frame = 0; frame < count; frame++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
    }

    private KiwiImageWorkspace OpenImage(Image source)
    {
        var workspace = new KiwiImageWorkspace();
        AddChild(workspace);
        workspace.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        workspace.open_source(ImageTexture.CreateFromImage(source));
        return workspace;
    }

    private static void SelectMask(KiwiImageWorkspace workspace, Rect2I region, float opacity)
    {
        var document = workspace.document!;
        using var mask = Bitmap(document.canvas_size.X, document.canvas_size.Y, Colors.Transparent);
        mask.FillRect(region, new Color(1, 1, 1, opacity));
        document.pixel_selection = ImageTexture.CreateFromImage(mask);
        document.pixel_selection_owner = workspace._main_layer()!.id;
        workspace.canvas.sync_pixel_selection();
    }

    private async Task CloseImage(KiwiImageWorkspace workspace)
    {
        await RenderFrames(24);
        if (IsInstanceValid(workspace.color_picker) && !workspace.color_picker.IsInsideTree()) workspace.color_picker.QueueFree();
        workspace.QueueFree();
        for (int frame = 0; frame < 6; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private static Settings RedLerp(double weight) => new()
    {
        ["type"] = "lerp", ["enabled"] = true, ["a"] = new Settings { ["kind"] = "pixel" },
        ["b"] = new Settings { ["kind"] = "vector", ["channels"] = new GArray { 1.0, 0.0, 0.0, 1.0 } },
        ["c"] = new Settings { ["kind"] = "float", ["value"] = weight }
    };

    private async Task SelectionFill()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Selection fill fixture needs rendered pixels.");
        GetTree().Root.Size = new Vector2I(1200, 800);
        using var source = Bitmap(64, 64, Colors.Blue);
        var workspace = OpenImage(source);
        try
        {
            await AwaitResult(workspace._set_tool("pixel_select"));
            var layer = workspace._main_layer()!;
            layer.position = new Vector2(8, 4);
            layer.rotation = 0.2;
            SelectMask(workspace, new Rect2I(18, 18, 20, 20), 1);
            await AwaitResult(ImageSelectionFill.apply(workspace, Colors.Red));
            var inside = (Vector2I)(workspace.document!.world_transform(layer).AffineInverse() * new Vector2(28, 28));
            Color Pixel(int x, int y)
            {
                using var image = workspace._main_layer()!.texture!.GetImage();
                return image.GetPixel(x, y);
            }
            Color hit = Pixel(inside.X, inside.Y);
            Check(hit.R > 0.95f && hit.B < 0.05f, "Color fill maps selected pixels through the layer transform");
            Check(Pixel(55, 55).B > 0.95f, "Color fill preserves pixels outside the mask");
            Check(workspace._undo.Count == 1, "Color fill creates one undo entry");
            workspace.undo();
            Check(Pixel(inside.X, inside.Y).B > 0.95f, "Undo restores the filled pixels");
            workspace.redo();
            Check(Pixel(inside.X, inside.Y).R > 0.95f, "Redo restores the fill");

            using var lerp = new GArray { RedLerp(0.5) };
            Check(ImageValues.evaluate(new Vector3(0, 0, 1), lerp).DistanceTo(new Vector3(0.5f, 0, 0.5f)) < 0.001,
                "Lerp blends toward a chosen color");
            await AwaitResult(workspace._set_tool("values"));
            workspace._open_stack_editor(true);
            var stack = workspace.GetNode<ImageStackEditor>("AdjustmentStackEditor");
            stack.add_entry("lerp");
            Check(stack.stack.FindChildren("*", "ColorPickerButton", owned: false).Count > 0, "Lerp exposes a target color picker");
            stack.close_editor();
        }
        finally { await CloseImage(workspace); }
        await FractionalSelection();
    }

    private async Task FractionalSelection()
    {
        using var source = Bitmap(32, 32, Colors.Blue);
        var workspace = OpenImage(source);
        try
        {
            var document = workspace.document!;
            var canvas = workspace.canvas;
            SelectMask(workspace, new Rect2I(4, 4, 24, 24), 0.5f);
            var center = new Vector2(16, 16);
            Color LocalPixel()
            {
                using var image = workspace._main_layer()!.texture!.GetImage();
                return image.GetPixel(16, 16);
            }
            bool Purple(Color pixel, float tolerance = 0.02f) =>
                Math.Abs(pixel.R - 0.5f) < tolerance && Math.Abs(pixel.B - 0.5f) < tolerance;
            async Task Fill(Color color) => await AwaitResult(ImageSelectionFill.apply(workspace, color));
            await Fill(Colors.Red);
            Check(Purple(LocalPixel()), "Color Fill blends half-selected pixels by half");
            workspace.undo();
            await Fill(new Color(1, 0, 0, 0.5f));
            Color blended = LocalPixel();
            Check(Math.Abs(blended.R - 0.25f) < 0.02 && Math.Abs(blended.B - 0.75f) < 0.02 && blended.A > 0.99,
                "Fill color alpha multiplies mask alpha while preserving opaque source");
            workspace.undo();
            await Fill(Colors.Transparent);
            using (var result = workspace._main_layer()!.texture!.GetImage())
                Check(result.GetData().SequenceEqual(source.GetData()), "Fully transparent fill preserves source pixels");
            workspace.undo();

            canvas.brush_type = "normal";
            await AwaitResult(workspace._set_tool("brush"));
            canvas.paint_selection_only = true;
            canvas.color = Colors.Red;
            canvas.brush_opacity = 1;
            canvas.brush_size = 12;
            canvas.hardness = 1;
            canvas.stroke_correct = false;
            async Task Dabs()
            {
                await AwaitResult(canvas._begin_paint(center));
                for (int index = 0; index < 5; index++) canvas._paint_line(center, center);
            }
            await Dabs();
            Check(Purple(LocalPixel()), "Repeat paint dabs respect fractional coverage throughout a stroke");
            await AwaitResult(canvas._finish(center));
            workspace.undo();
            await AwaitResult(workspace._set_tool("eraser"));
            await Dabs();
            Check(Math.Abs(LocalPixel().A - 0.5f) < 0.02, "Repeat eraser dabs respect fractional coverage");
            await AwaitResult(canvas._finish(center));
            workspace.undo();
            await AwaitResult(workspace._set_tool("fill"));
            canvas.color = Colors.Red;
            await AwaitResult(canvas._begin_paint(center));
            Check(Purple(LocalPixel()), "Bucket fill respects mask alpha");
            workspace.undo();

            var layer = workspace._main_layer()!;
            var mask = workspace.document!.pixel_selection!;
            layer.properties["value_operations"] = new GArray { RedLerp(1) };
            layer.properties["values_selection_only"] = true;
            layer.properties["values_selection"] = mask;
            layer.properties["values_selection_frame"] = Transform2D.Identity;
            layer.properties["values_selection_dimensions"] = layer.dimensions;
            async Task<Image> Flatten()
            {
                workspace.renderer.sync(workspace.document!);
                return (await AwaitResult(workspace.renderer.flattened())).As<Image>();
            }
            using (var image = await Flatten())
                Check(Purple(image.GetPixel(16, 16), 0.03f), "Adjustments lerp by alpha");

            document = workspace.document!;
            document.pixel_selection_reference = layer.copy_layer();
            document.pixel_selection_reference_world = document.world_transform(layer);
            layer.position = new Vector2(80, 40);
            layer.dimensions = new Vector2(64, 48);
            layer.rotation = 0.2;
            layer.properties["yaw_left_right"] = 30.0;
            canvas.sync_pixel_selection();
            await AwaitResult(workspace._set_tool("values"));
            await AwaitResult(workspace._set_adjustment_selection_only(true));
            bool LocalMask() => workspace._main_layer()!.properties.TryGetValue("values_selection_local", out Variant local) && local.AsBool();
            Check(LocalMask() && layer.properties["values_selection"].AsGodotObject() is Texture2D,
                "Selected-only toolbar captures the transformed mask in layer space");
            workspace.renderer.sync(document);
            await RenderFrames(12);
            var stages = workspace.renderer.views[layer.id].AsGodotDictionary()["stages"].AsGodotArray();
            var rendered = stages[stages.Count - 2].AsGodotDictionary()["viewport"].As<SubViewport>();
            using var surface = rendered.GetTexture().GetImage();
            Check(Purple(surface.GetPixel(80, 72), 0.04f), "Selected-only adjustment follows move, scale, rotate and yaw");
            Color unselected = surface.GetPixel(49, 49);
            Check(unselected.B > 0.95f && unselected.R < 0.05f, "Adjustment preserves pixels outside the transformed mask");
            workspace.undo();
            Check(!LocalMask(), "Adjustment selection toggle undoes");
            workspace.redo();
            Check(LocalMask(), "Adjustment selection toggle redoes");

            layer = workspace._main_layer()!;
            layer.position = Vector2.Zero;
            layer.dimensions = new Vector2(32, 32);
            layer.rotation = 0;
            layer.properties["yaw_left_right"] = 0.0;
            layer.properties["value_operations"] = new GArray();
            layer.properties["effects_selection_only"] = true;
            layer.properties["effects_selection"] = workspace.document!.pixel_selection!;
            layer.properties["effects_selection_frame"] = Transform2D.Identity;
            layer.properties["effects_selection_dimensions"] = layer.dimensions;
            layer.effects = new Godot.Collections.Array<Settings> { new Settings { ["type"] = "invert", ["enabled"] = true, ["amount"] = 1.0 } };
            using var effected = await Flatten();
            Color pixel = effected.GetPixel(16, 16);
            Check(Purple(pixel, 0.03f) && Math.Abs(pixel.G - 0.5f) < 0.03, "Effects blend by selection alpha");
        }
        finally { await CloseImage(workspace); }
    }
}
