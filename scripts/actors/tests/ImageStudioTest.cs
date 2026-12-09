using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ImageStudioTest : Node
{
    private ImageWorkspaceTestFixture _studio = null!;
    private KiwiImageCanvas Canvas => _studio.canvas;
    private KiwiImageDocument Document => _studio.document!;
    private KiwiImageLayer Layer => _studio._main_layer()!;
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool value, string label)
    {
        _checks++;
        if (!value) _failures++;
        GD.Print(value ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 2)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private Task<Variant> Resolve(Variant operation) => GodotRequest.Resolve(_studio, operation);
    private Task<Variant> Tool(string tool) => Resolve(_studio._set_tool(tool));
    private void Select(params string[] ids) => Canvas.selected = new(ids);
    private void Change(Action set) => _studio._action(Callable.From(set));
    private void Open(Image? image = null)
    {
        if (image == null) _studio.open_source(default);
        else _studio.open_source(image);
    }

    private static Image Pixels(int width, int height, Color color)
    {
        var image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        image.Fill(color);
        return image;
    }

    private static Color Pixel(KiwiImageLayer layer, int x, int y)
    {
        using var image = layer.texture!.GetImage();
        return image.GetPixel(x, y);
    }

    private async Task<Image> Render()
    {
        _studio.renderer.sync(Document);
        return (await _studio.renderer.ReadFlattened())!;
    }

    private async Task Stroke(Vector2 point)
    {
        await Resolve(Canvas._begin_paint(point));
        await Resolve(Canvas._finish(point));
    }

    private async Task ModelAndPaint()
    {
        Open();
        Check(Document.layers.Count == 1 && Document.layers[0].kind == "basic", "An empty image starts with a Basic layer");
        Canvas.tool = "brush";
        double initialBrush = Canvas.brush_size;
        using var wheel = new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = true, ShiftPressed = true, Position = new Vector2(20, 20) };
        Canvas._input_canvas(wheel);
        Check(Canvas.brush_size > initialBrush && Mathf.IsEqualApprox(Canvas.zoom, 0.7), "Shift-wheel adjusts brush size without zooming");
        var presets = _studio._paint_presets["brush"].AsGodotArray();
        _studio._apply_paint_preset("brush", presets[0].AsGodotDictionary());
        Canvas.brush_size = 41;
        _studio._save_paint_preset("brush", false);
        Check(presets[0].AsGodotDictionary()["size"].AsDouble() == 41, "Save updates the active preset");
        int count = presets.Count;
        _studio._save_paint_preset("brush", true);
        await Frames(1);
        string added = presets[^1].AsGodotDictionary()["id"].AsString();
        Check(presets.Count == count + 1, "Save New immediately creates a preset");
        _studio._move_preset("brush", added, presets[0].AsGodotDictionary()["id"].AsString());
        Check(presets[0].AsGodotDictionary()["id"].AsString() == added, "Reordering changes keyboard slot order");
        var spans = _studio._crop_spans(new Rect2I(0, 0, 20, 20), new[] { Vector2.Zero, Vector2.Right * 20, Vector2.Down * 20 });
        Check(spans.Count == 19 && spans[0].Size.X > spans[^1].Size.X, "Lasso interior uses bounded scanline spans");
        Canvas._points = new[] { new Vector2(5, 5), new Vector2(30, 5), new Vector2(30, 30), new Vector2(5, 30) };
        Canvas._make_selection("lasso", new Rect2(5, 5, 25, 25));
        Check(Canvas.selected_pixel(new Vector2(10, 10)) && !Canvas.selected_pixel(new Vector2(2, 2)) && Canvas.pixel_selection_bounds.Size == new Vector2(25, 25),
            "Lasso selects a bounded region");
        Canvas.clear_selection();
        Canvas._stroke_points = new[] { Vector2.Zero, new Vector2(50, 45), Vector2.Right * 100 };
        Check(Canvas._curve_control(Vector2.Zero, Vector2.Right * 100).Y > 40, "Curve guide produces the drawn bend");
        var noise = _studio.add_layer("noise")!;
        Check(noise.properties["noise_object"].AsGodotObject() is ActorObjectData generated &&
            generated.type_id == new StringName("noise_image") && noise.texture != null, "Legacy noise layers retain editable resources");
        using var bitmap = Pixels(64, 64, Colors.Red);
        Open(bitmap);
        string background = Layer.id;
        Change(() => _studio._set_common("width", -64.0));
        Check(Layer.dimensions.X == 64 && Layer.properties["flip_x"].AsBool(), "A negative layer width flips without invalid dimensions");
        _studio.undo();
        _studio._create_noise_image(Layer);
        Check(Layer.properties["noise_image"].VariantType == Variant.Type.Dictionary && Layer.texture != null, "Image layers can create procedural noise sources");
        _studio.undo();
        var shape = _studio.add_layer("shape")!;
        string shapeId = shape.id;
        shape.position = new Vector2(16, 16);
        shape.dimensions = new Vector2(32, 32);
        shape.properties["color"] = Colors.Green;
        shape.properties["radius"] = 0;
        Select(shapeId, background);
        _studio.parent_selected();
        Check(Document.layer_for_id(shapeId)!.parent_id == background, "Layers can be parented under each other");
        Select(shapeId);
        _studio.unparent_selected();
        Check(Document.layer_for_id(shapeId)!.parent_id.Length == 0, "Unparent returns the layer to the root");
        Select(background, shapeId);
        _studio.group_selected();
        string group = Layer.id;
        Check(Layer.kind == "group" && Document.children(group).Count == 2, "Grouping retains editable children");
        _studio.undo();
        Check(Document.layer_for_id(group) == null && Document.children().Count == 2, "Group undo restores the hierarchy");
        _studio.redo();
        Check(Document.children(group).Count == 2, "Group redo restores children");
        Select(group);
        _studio.ungroup_selected();
        Check(Document.children().Count == 2, "Ungroup preserves root content");
        _studio.open_source(default, _studio.capture_state());
        Check(_studio._undo.Count > 0 && Document.layers.Count == 2, "Tab state preserves composition and history");
        Select(background);
        Canvas.tool = "brush";
        Canvas.brush_type = "normal";
        Canvas.color = Colors.Blue;
        Canvas.brush_size = 2;
        await Stroke(new Vector2(3, 3));
        Check(Pixel(Document.layer_for_id(background)!, 3, 3).B > 0.9, "Brush paints the active layer");
        _studio.undo();
        Check(Pixel(Document.layer_for_id(background)!, 3, 3).R > 0.9, "Brush undo restores source pixels");
        Canvas.paint_new_layer = true;
        Select(background);
        await Stroke(new Vector2(8, 8));
        using var painted = Layer.texture!.GetImage();
        Check(Document.layers.Count == 3 && Layer.kind == "basic" && Layer.dimensions == (Vector2)painted.GetSize() &&
            Layer.dimensions.X < 64 && painted.GetPixel(0, 0).B > 0.9 && painted.GetPixel(0, 0).R < 0.1,
            "New-layer painting creates a tightly bounded Basic layer without a white background");
        Check(Canvas.hit(Layer.position + Layer.dimensions / 2) == Layer, "Sparse selected layers can be dragged inside their bounds");
        _studio.undo();
        Check(Document.layers.Count == 2, "Stroke layer is one undo action");
        Canvas.paint_new_layer = false;
        Select(background);
        Canvas.color = Colors.Green;
        await Stroke(new Vector2(4, 4));
        _studio.restore_layer_paint();
        Check(Pixel(Document.layer_for_id(background)!, 4, 4).R > 0.9, "Restore paint returns original raster");
        Change(() => Layer.dimensions = new Vector2(20, 20));
        _studio.fill_selected_to_parent();
        Check(Layer.position == Vector2.Zero && Layer.dimensions == new Vector2(64, 64), "Fill sizes a root layer to the canvas");
        using var document = Document.snapshot();
        await SaveAndRender(document, background);
    }

    private async void Run()
    {
        GetTree().Root.Size = new Vector2I(1440, 900);
        _studio = new ImageWorkspaceTestFixture { use_normal_brush = true };
        AddChild(_studio);
        try
        {
            await Frames();
            await ModelAndPaint();
            await TransformsAndBrushPerformance();
            await TypographyAndSelection();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _studio.QueueFree();
            await Frames(8);
        }
        GD.Print($"IMAGE_STUDIO checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
