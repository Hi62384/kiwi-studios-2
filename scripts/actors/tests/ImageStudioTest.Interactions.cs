using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class ImageStudioTest
{
    private async Task TypographyAndSelection()
    {
        Open();
        await Frames();
        Canvas.zoom = 2;
        Canvas.pan = new Vector2(160, -90);
        var center = Canvas.to_document(Canvas.Size / 2);
        foreach (string kind in new[] { "text", "shape" })
        {
            var added = _studio.add_layer(kind)!;
            Check((added.position + added.dimensions / 2).IsEqualApprox(center) && added.dimensions.X * Canvas.zoom < Canvas.Size.X &&
                !added.properties["keep_aspect"].AsBool(), $"{kind} starts fitted to the current view with aspect lock off");
        }
        Document.canvas_size = new Vector2I(128, 128);
        var shape = Layer;
        shape.position = Vector2.One * 16;
        shape.dimensions = Vector2.One * 96;
        shape.properties["shape"] = "triangle";
        shape.properties["color"] = Colors.White;
        Document.layers = new() { shape };
        using (var triangle = await Render())
            Check(triangle.GetPixel(20, 20).A < 0.1 && triangle.GetPixel(64, 80).A > 0.9, "Triangle shape has a filled interior");
        _studio._draw_custom_shape(shape);
        Vector2 Screen(Vector2 point) => Canvas.origin() + point * (float)Canvas.zoom;
        using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = Screen(Vector2.One * 20) };
        Canvas._input_canvas(press);
        Check(Canvas._points.Length == 1, "First polygon point is stored and previewed immediately");
        using var move = new InputEventMouseMotion { Position = Screen(Vector2.One * 30) };
        Canvas._input_canvas(move);
        Check(Canvas._points[0].IsEqualApprox(Vector2.One * 30), "Held polygon point follows the pointer");
        using var cancel = new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true, Position = move.Position };
        Canvas._input_canvas(cancel);
        Check(Canvas._points.Length == 0, "Right click cancels the pending point");
        Canvas._points = new[] { new Vector2(20, 20), new Vector2(100, 20), new Vector2(60, 100) };
        Canvas.finish_path();
        Check(shape.kind == "shape" && shape.properties["shape"].AsString() == "custom" && shape.properties["points"].AsVector2Array().Length == 3,
            "Custom points persist as a closed editable shape");
        shape.properties["filled"] = false;
        shape.properties["stroke"] = 4.0;
        using (var outline = await Render())
            Check(outline.GetPixel(60, 50).A < 0.1 && outline.GetPixel(60, 20).A > 0.5, "Custom shape supports outline-only rendering");
        Open();
        Document.canvas_size = new Vector2I(256, 256);
        Document.layers.Clear();
        _studio.color_picker.Color = Colors.Red;
        var text = _studio.add_layer("text")!;
        ActorObjectData TextSettings() => text.properties["text_settings"].As<ActorObjectData>();
        Check(text.properties["color"].AsColor() == Colors.White && TextSettings().get_value("color").AsColor() == Colors.White,
            "New text is white independently of the brush color");
        text.position = Vector2.One * 10;
        text.dimensions = new Vector2(130, 10);
        text.properties["text"] = "First\nSecond\nThird\nFourth";
        TextSettings().set_value("font_size", 24.0);
        TextSettings().set_value("color", Colors.Red);
        using (var overflow = await Render())
            Check(overflow.GetUsedRect().End.Y > 80 && Canvas.hit(new Vector2(30, 90)) == text,
                "Text overflows its box visibly and remains selectable");
        TextSettings().set_value("color", Colors.Green);
        using (var updated = await Render())
        {
            double green = 0;
            for (int y = 0; y < updated.GetHeight(); y++)
            for (int x = 0; x < updated.GetWidth(); x++)
            {
                var pixel = updated.GetPixel(x, y);
                green += pixel.G * pixel.A;
            }
            Check(green > 100, "Nested text settings immediately redraw the viewport");
        }
        text.dimensions = new Vector2(70, 30);
        _studio.renderer.sync_transforms(Document);
        var view = _studio.renderer.views[text.id].AsGodotDictionary();
        Check(view["output"].As<Sprite2D>().Scale == Vector2.One && view["direct_text"].As<Node2D>().Visible, "Live text resize reflows directly without stretching pixels");
        Select(text.id);
        _studio._edit_canvas_text();
        var inline = Canvas.GetChildren().OfType<ImageInlineTextEdit>().Single();
        Check(inline.HasFocus(), "Text editing opens a focused inline editor");
        inline.Text = "Edited in canvas";
        inline.EmitSignal(TextEdit.SignalName.TextChanged);
        Check(text.properties["text"].AsString() == "Edited in canvas", "Inline typing updates layer text immediately");
        inline.ReleaseFocus();
        await Frames();
        await TextAtZoom();
        await SelectionTools();
    }

    private async Task TextAtZoom()
    {
        Open();
        var text = _studio.add_layer("text")!;
        text.properties["text"] = "Tiny text, sharp at 32×";
        text.properties["text_settings"].As<ActorObjectData>().set_value("font_size", 2.0);
        text.dimensions = new Vector2(30, 8);
        text.position = new Vector2(630, 350);
        await Tool("move");
        _studio.renderer.sync(Document);
        await Frames();
        Canvas.set_zoom(32);
        Canvas.pan = ((Vector2)Document.canvas_size / 2 - (text.position + text.dimensions / 2)) * 32;
        await Frames(4);
        var view = _studio.renderer.views[text.id].AsGodotDictionary();
        var baseViewport = view["base"].As<SubViewport>();
        var target = baseViewport.Size;
        var renderSize = _studio.renderer.viewport.Size;
        double detail = view["direct_text"].As<Node2D>().Get("text_detail").AsDouble();
        Check(detail >= 31.99, $"Tiny typography uses display zoom for sharp glyphs ({detail:F2}, requested {Canvas.zoom:F2})");
        foreach (double zoom in new[] { 16, 4, 1, 0.5, 0.1, 32 })
        {
            Canvas.zoom = zoom;
            await Frames(1);
            Check(baseViewport.Size == target && _studio.renderer.viewport.Size == renderSize, "Zoom does not resize stable render targets");
        }
        Canvas.pan = ((Vector2)Document.canvas_size / 2 - (text.position + text.dimensions / 2)) * 32;
        await Frames(3);
        using var click = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = true, DoubleClick = true,
            Position = Canvas.origin() + (text.position + new Vector2(2, 1)) * (float)Canvas.zoom
        };
        Canvas._input_canvas(click);
        click.Pressed = false;
        click.DoubleClick = false;
        Canvas._input_canvas(click);
        await Frames(8);
        var editor = Canvas.GetChildren().OfType<ImageInlineTextEdit>().Single();
        Check(editor.HasFocus(), "Releasing double-click keeps inline editing open");
        text.properties["alignment"] = (int)HorizontalAlignment.Center;
        editor.sync_layout();
        float lineStart = (editor.paragraph.Width - editor.paragraph.GetLineWidth(0)) * 0.5f;
        Check(editor.paragraph.Alignment == HorizontalAlignment.Center && editor.hit_text(new Vector2(lineStart, editor.font_size * 0.5f)) == 0,
            "Centered inline editing matches text and caret positioning");
        Check(editor.caret_rect_for_line(0, 3).Position.X > editor.caret_rect_for_line(0, 0).Position.X, "Caret follows the actual character");
        editor._place_caret(3);
        var position = editor.Position;
        Canvas.pan += new Vector2(47, 23);
        Canvas.set_zoom(16);
        editor.sync_layout();
        Check(!editor.Position.IsEqualApprox(position) && editor.detail == 16 && editor.GetThemeStylebox("normal") is StyleBoxEmpty,
            "Inline editor follows pan and zoom without a second bounding box");
        editor.ReleaseFocus();
        await Frames();
        var shape = _studio.add_layer("shape")!;
        string shapeId = shape.id;
        _studio._draw_custom_shape(shape);
        Vector2[] points = { new(100, 100), new(180, 100), new(180, 180), new(100, 180) };
        Canvas._points = points.ToArray();
        Canvas.EmitSignal(KiwiImageCanvas.SignalName.polygon_committed, points);
        Check(shape.properties["points"].AsVector2Array().Length == 4, "Polygon persists edits before Enter");
        Canvas._points = new[] { Vector2.Zero, new Vector2(30, 50), new Vector2(70, 100), new Vector2(120, 80), new Vector2(400, 50) };
        Check(Canvas._polygon_insert(new Vector2(210, -40)) == 5 && Canvas._polygon_insert(new Vector2(95, 120)) == 3,
            "New polygon points use the closest segment including long edges");
        Canvas._points = points.ToArray();
        await Tool("move");
        var rounded = KiwiImageLayer.rounded_polygon(points, 12);
        Check(shape.properties["points"].AsVector2Array().Length == 4 && rounded.Length > 4 && !rounded.Contains(points[0]),
            "Leaving the editor keeps rounded editable points");
        _studio._draw_custom_shape(shape);
        _studio.delete_selected();
        await Frames();
        Check(Canvas.tool == "move", "Deleting the polygon closes its editor");
        _studio.undo();
        Check(Document.layer_for_id(shapeId) != null, "Undo restores deleted shape");
        string textId = text.id;
        Change(() => Document.layer_for_id(textId)!.isolated = true);
        Check(Document.isolation_allows(Document.layer_for_id(textId)!) && !Document.isolation_allows(Document.layer_for_id(shapeId)!),
            "Isolation hides other layers");
        _studio.undo();
        Check(!Document.layer_for_id(textId)!.isolated, "Isolation supports undo");

        Open();
        Document.layers.Clear();
        var yawed = _studio.add_layer("text")!;
        yawed.properties["text"] = "Yaw resize";
        yawed.properties["yaw_up_down"] = 25;
        yawed.properties["yaw_left_right"] = 40;
        yawed.position = Vector2.One * 50;
        yawed.dimensions = new Vector2(350, 180);
        _studio.renderer.sync(Document);
        await Frames(6);
        view = _studio.renderer.views[yawed.id].AsGodotDictionary();
        baseViewport = view["base"].As<SubViewport>();
        target = baseViewport.Size;
        var uv = new Vector2(0.2f, 0.8f);
        var projected = yawed.project_point(uv * yawed.dimensions) / yawed.dimensions;
        foreach (var dimensions in new[] { new Vector2(420, 150), new Vector2(280, 240), new Vector2(510, 200), new Vector2(350, 180) })
        {
            Document.resize_layer(yawed, dimensions);
            _studio.renderer.sync_transforms(Document);
            await Frames(5);
            using var displayed = view["output"].As<Sprite2D>().Texture!.GetImage();
            Check((yawed.project_point(uv * dimensions) / dimensions).DistanceTo(projected) < 0.00001 && baseViewport.Size == target &&
                displayed.GetUsedRect().HasArea(), "Yawed text stays rendered in stable surfaces while aspect changes");
        }
    }

    private async Task SelectionTools()
    {
        using var source = Pixels(32, 32, Colors.Red);
        source.FillRect(new Rect2I(16, 0, 16, 32), Colors.Green);
        Open(source);
        await Tool("pixel_select");
        await Resolve(_studio._prepare_pixel_selection());
        Canvas.pixel_mode = "fill";
        Canvas.fill_threshold = 0;
        var at = new Vector2(4, 4);
        Canvas._begin_pixel_selection(at);
        Check(Canvas.selected_pixel(at) && !Canvas.selected_pixel(new Vector2(20, 4)), "Selection fill respects connected colors");
        Canvas.tool = "move";
        _studio.undo();
        Check(Document.pixel_selection == null, "Selection undo restores empty mask");
        _studio.redo();
        Check(Document.pixel_selection != null, "Selection redo restores mask");
        Canvas.tool = "pixel_select";
        await Resolve(_studio._prepare_pixel_selection());
        Canvas.pixel_mode = "erase";
        Canvas.brush_size = 4;
        Canvas._begin_pixel_selection(at);
        await Resolve(Canvas._finish(at));
        Check(!Canvas.selected_pixel(at) && Canvas.selected_pixel(new Vector2(12, 4)), "Selection eraser subtracts from the mask");
        Canvas.pixel_mode = "brush";
        Canvas._begin_pixel_selection(at);
        await Resolve(Canvas._finish(at));
        Check(Canvas.selected_pixel(at), "Selection brush restores that region");
        await Resolve(_studio._apply_pixel_selection("extract"));
        Check(Document.layers.Count == 2 && Document.layers[0].position.X == 16 && Document.layers[1].position.X == 0 && Pixel(Document.layers[1], 4, 4).R > 0.9,
            "Extract produces the selected pixels and removes them from their original layer");
        _studio.undo();
        Check(Document.layers.Count == 1 && Document.pixel_selection != null, "Extract undoes both layer and pixel changes");
        Canvas.clear_selection();
        Canvas.pixel_source = (Image)source.Duplicate();
        Canvas.pixel_source.SetPixel(25, 4, Colors.Red);
        Canvas.pixel_match_all = true;
        Canvas.pixel_mode = "fill";
        Canvas._begin_pixel_selection(at);
        Check(Canvas.selected_pixel(new Vector2(25, 4)), "Match All includes disconnected colors");
        Canvas.pixel_match_all = false;
        await Tool("pixel_select");
        await Frames(3);
        float top = Canvas.GlobalPosition.Y;
        await Tool("brush");
        await Frames(3);
        Check(Canvas.GlobalPosition.Y > top && Mathf.IsEqualApprox(_studio.preset_panel.Size.X, _studio._main_split.Size.X),
            "Presets use available width and their space returns to the viewport when hidden");
        var basic = _studio.add_layer("basic")!;
        Select(basic.id);
        _studio._refresh_layers();
        var item = _studio.layer_tree.GetRoot().GetFirstChild();
        while (item != null && Document.layer_for_id(item.GetMetadata(0).AsString())?.kind != "image") item = item.GetNext();
        _studio.layer_tree.DeselectAll();
        _studio._tree_selected(item!, 0, true);
        item!.Select(0);
        await Frames(1);
        Check(Canvas.selected.Count == 1 && Layer.kind == "image", "Deferred tree selection switches from Basic to Image");
        using var transparent = Pixels(16, 16, Colors.Transparent);
        transparent.FillRect(new Rect2I(0, 0, 8, 16), new Color(1, 0, 0, 0.1f));
        Open(transparent);
        await Tool("pixel_select");
        await Resolve(_studio._select_pixel_region(false));
        Check(Canvas.selected_pixel(new Vector2(2, 2)) && !Canvas.selected_pixel(new Vector2(12, 2)), "Select Nontransparent includes fractional alpha");
        await Resolve(_studio._select_pixel_region(true));
        Check(!Canvas.selected_pixel(new Vector2(2, 2)) && Canvas.selected_pixel(new Vector2(12, 2)), "Invert selects complement");
        Canvas.paint_selection_only = true;
        Check(!Canvas._paint_pixel_allowed(new Vector2(2, 2)), "Selection-only paint excludes unselected pixels");
        Canvas.paint_selection_only = false;
        Check(Canvas._paint_pixel_allowed(new Vector2(2, 2)), "Unrestricted paint ignores the mask");
        Canvas.snapping = true;
        Canvas.zoom = 1;
        Canvas._points = new[] { new Vector2(5, 7), new Vector2(12, 14) };
        Canvas._polygon_index = 1;
        var near = new Vector2(6, 6);
        Check(Canvas._snap_polygon_point(near).IsEqualApprox(new Vector2(5, 7)) && Canvas._snap_polygon_point(near, true).IsEqualApprox(near),
            "Polygon snaps to vertices and Ctrl inverts snapping");
        using var blank = Pixels(64, 64, Colors.Transparent);
        byte[]? baseline = null;
        foreach (bool selected in new[] { false, true })
        {
            Open(blank);
            Canvas.tool = "brush";
            Canvas.painting_mode = "color";
            Canvas._active_mode = "freehand";
            Canvas.brush_size = 18;
            Canvas.brush_opacity = 0.25;
            Canvas.hardness = 0.6;
            Canvas.color = Colors.Red;
            Canvas.paint_selection_only = selected;
            Canvas.selection = Pixels(64, 64, Colors.White);
            var point = Vector2.One * 20;
            await Resolve(Canvas._begin_paint(point));
            for (int repeat = 0; repeat < 12; repeat++) Canvas._paint_line(point, point);
            await Resolve(Canvas._finish(point));
            using var painted = Layer.texture!.GetImage();
            if (baseline == null) baseline = painted.GetData();
            else Check(painted.GetData().SequenceEqual(baseline), "Selection-only paint has the same stroke opacity behavior");
        }
        Open();
        await Tool("values");
        await Frames(3);
        var adjustment = _studio.context.GetChildren().OfType<Button>().Single(button => button.Text == "Adjustments");
        var pointAt = adjustment.GetGlobalRect().GetCenter();
        using var motion = new InputEventMouseMotion { Position = pointAt, GlobalPosition = pointAt };
        GetViewport().PushInput(motion, true);
        await Frames(1);
        var hovered = GetViewport().GuiGetHoveredControl();
        Check(_studio._context_panel.GetParent() == _studio && (hovered == adjustment || hovered != null && adjustment.IsAncestorOf(hovered)),
            "Spanning toolbar receives input above the inspector");
    }
}
