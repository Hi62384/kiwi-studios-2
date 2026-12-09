using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ImageStudioTest
{
    private async Task SaveAndRender(KiwiImageDocument original, string background)
    {
        string id = ActorData.new_id();
        string png = $"user://image_{id}.png";
        string project = $"user://image_{id}.tres";
        string output = $"user://image_output_{id}.png";
        string exported = $"user://image_export_{id}.png";
        try
        {
            Check(ResourceSaver.Save(original, project) == Error.Ok, "Editable composition saves natively");
            using (var reopened = ResourceLoader.Load<KiwiImageDocument>(project, cacheMode: ResourceLoader.CacheMode.Ignore))
                Check(reopened.layers.Count == 2 && reopened.layers[0].texture != null, "Native composition retains raster and shape layers");
            using var white = Pixels(96, 96, Colors.White);
            foreach (string axis in new[] { "yaw_up_down", "yaw_left_right" })
            {
                Open(white);
                Layer.properties[axis] = 45.0;
                using var projected = await Render();
                double difference = 0;
                for (int y = 0; y < 96; y++)
                for (int x = 0; x < 96; x++)
                    difference += projected.GetPixel(x, y).A * ((axis == "yaw_up_down" ? y : x) < 48 ? 1 : -1);
                Check(Math.Abs(difference) > 100, $"Single-axis yaw produces perspective ({axis})");
            }
            using var red = Pixels(16, 16, Colors.Red);
            red.SavePng(png);
            _studio.open_source(png);
            using var replacement = Pixels(16, 16, Colors.Blue);
            Layer.texture = ImageTexture.CreateFromImage(replacement);
            await Resolve(_studio.save_image());
            using var updated = Image.LoadFromFile(png);
            Check(updated.GetPixel(8, 8).B > 0.95 && _studio.document_path.Length == 0, "Save Image updates source pixels and retains the existing project link state");
            _studio.document_path = project;
            await Resolve(_studio.save_project());
            using (var saved = ResourceLoader.Load<KiwiImageDocument>(project, cacheMode: ResourceLoader.CacheMode.Ignore))
                Check(saved.layers.Count == 1 && saved.output_path == png && saved.layers[0].texture is PortableCompressedTexture2D,
                    "Save Project stores losslessly compressed rasters and the independent image path");
            await Resolve(_studio._export_to(exported));
            Check(Godot.FileAccess.FileExists(exported) && Document.output_path == png, "A separate image export preserves the linked source path");
            _studio.open_source(original);
            using (var rendered = await Render())
                Check(rendered.GetWidth() == 64 && rendered.GetPixel(2, 2).R > 0.9 && rendered.GetPixel(30, 30).G > 0.9,
                    "Composition renders the image and overlay at document resolution");
            Select(background);
            await Tool("move");
            Canvas.snapping = false;
            Canvas._bounds = Canvas.selection_bounds();
            Canvas._start = Vector2.Zero;
            Canvas._begin_transform("move");
            Canvas._transform(new Vector2(5, 3), false, false);
            Check(Layer.position == new Vector2(5, 3) && _studio._context_fields["x"].As<SpinBox>().Value == 5,
                "Viewport moves update the transform toolbar live");
            Canvas.cancel_gesture();
            Select(background);
            _studio._refresh_context();
            _studio.renderer.sync(Document);
            Canvas._bounds = Canvas.selection_bounds();
            Canvas._start = Canvas._bounds.End;
            Canvas._begin_transform("resize4");
            var next = Canvas._start + Vector2.One * 12;
            Canvas._transform(next, false, false);
            Sprite2D Visual() => _studio.renderer.views[background].AsGodotDictionary()["output"].As<Sprite2D>();
            var live = Visual();
            float padding = _studio.renderer.layer_padding();
            Check(live.Scale.X > 1 && live.Position.IsEqualApprox(-Vector2.One * padding * live.Scale) &&
                _studio._context_fields["width"].As<SpinBox>().Value > 64, "Live resize aligns layer pixels, handles and transform fields");
            await Resolve(Canvas._finish(next));
            _studio.renderer.sync(Document);
            Check(Visual().Scale == Vector2.One && Visual().Position == -Vector2.One * padding, "Committing resize keeps pixel origin aligned");
            _studio.undo();
            Check(Canvas._handles(new Rect2(-500, -500, 2000, 1600)).All(handle => new Rect2(Vector2.Zero, Canvas.Size).HasPoint(handle)),
                "Oversized layer handles remain reachable");
            _studio.select_all();
            _studio.group_selected();
            _studio.group_selected();
            using (var nested = await Render())
                Check(nested.GetPixel(2, 2).R > 0.9 && nested.GetPixel(30, 30).G > 0.9, "Nested groups preserve rendered placement");
            _studio.undo();
            _studio.undo();
            _studio.path = output;
            _studio.source = output;
            Document.output_path = output;
            _studio.document_path = project;
            await Resolve(_studio.save());
            Check(Godot.FileAccess.FileExists(output) && Godot.FileAccess.FileExists(project), "Overall Save writes image and project resources");
            _studio.open_source(project);
            Check(Document.layers.Count == 2, "Project reopens its editable composition");
            _studio.select_all();
            await Resolve(_studio.merge_selected());
            Check(Document.layers.Count == 1 && Layer.kind == "basic", "Merge yields one editable Basic layer");
            _studio.undo();
            Select(Document.layers[0].id);
            _studio._crop_action = 1;
            await Resolve(_studio._apply_crop(new Rect2(8, 8, 24, 20)));
            Check(Document.layers.Count == 3 && Layer.kind == "basic" && Layer.dimensions == new Vector2(24, 20), "Copy crop creates a separate layer");
            _studio.undo();
            Select(_studio.add_layer("text")!.id);
            await Resolve(_studio.rasterize_selected());
            Check(Layer.kind == "basic", "Text can rasterize for direct painting and erasing");
            using var asymmetric = Pixels(4, 2, Colors.Red);
            asymmetric.FillRect(new Rect2I(2, 0, 2, 2), Colors.Blue);
            Open(asymmetric);
            Change(() => _studio._set_common("width", -4.0));
            using (var flipped = await Render())
                Check(flipped.GetPixel(0, 0).B > 0.9 && flipped.GetPixel(3, 0).R > 0.9, "Negative width renders a horizontal flip");
            using var transparent = Pixels(8, 8, new Color(1, 0, 0, 0.5f));
            Open(transparent);
            using (var translucent = await Render())
                Check(translucent.GetPixel(4, 4).R > 0.95 && Math.Abs(translucent.GetPixel(4, 4).A - 0.5) < 0.03,
                    "Composition preserves straight color and partial alpha");
            _studio.add_effect("brightness");
            Layer.effects[0]["amount"] = 0.2;
            using (var adjusted = await Render())
                Check(adjusted.GetPixel(4, 4).G is > 0.17f and < 0.23f, "Effect can brighten translucent color without darkening it");
            using var mask = Pixels(8, 8, Colors.Black);
            mask.FillRect(new Rect2I(0, 0, 4, 8), Colors.White);
            Layer.mask = ImageTexture.CreateFromImage(mask);
            using (var masked = await Render())
                Check(masked.GetPixel(6, 4).A < 0.01 && masked.GetPixel(2, 4).A > 0.45, "Layer mask modifies output alpha");
            var clip = _studio.add_layer("shape")!;
            clip.dimensions = Vector2.One * 8;
            clip.position = Vector2.Zero;
            clip.properties["color"] = Colors.Green;
            clip.properties["radius"] = 0;
            clip.clip_to_below = true;
            using (var clipped = await Render())
                Check(clipped.GetPixel(6, 4).A < 0.01 && clipped.GetPixel(2, 4).G > 0.4, "Clipping uses the layer below as its alpha boundary");
            Open(transparent);
            using var shader = new Shader { Code = "shader_type canvas_item; void fragment() { COLOR=texture(TEXTURE,UV); COLOR.rgb=vec3(1.0)-COLOR.rgb; }" };
            Layer.effects.Add(new Settings { ["id"] = "test_shader", ["type"] = "shader", ["enabled"] = true, ["shader"] = shader, ["uniforms"] = new Settings() });
            using (var shaderImage = await Render())
                Check(shaderImage.GetPixel(4, 4).G > 0.95 && shaderImage.GetPixel(4, 4).R < 0.02 && Math.Abs(shaderImage.GetPixel(4, 4).A - 0.5) < 0.03,
                    "Canvas effects read straight color and preserve opacity");
            _studio.add_effect("curves");
            using (var curve = await Render()) Check(curve.GetPixel(4, 4).G > 0.9, "Default curve is an identity");
            var noise = _studio.add_layer("noise")!;
            noise.dimensions = Vector2.One * 64;
            noise.properties["noise_seed"] = 123;
            using (var result = await Render()) Check(!result.IsEmpty(), "Saved noise layers remain renderable");
            await ValuesAndProductivity();
        }
        finally
        {
            foreach (string path in new[] { png, project, output, exported }) DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task ValuesAndProductivity()
    {
        var subtract = ImageValues.new_operation("subtract");
        subtract["a"] = new Settings { ["kind"] = "float", ["value"] = 1.0 };
        subtract["b"] = new Settings { ["kind"] = "pixel" };
        Check(ImageValues.evaluate_rgba(new Vector4(0.2f, 0.4f, 0.8f, 0.7f), new GArray { subtract }).IsEqualApprox(new Vector4(0.8f, 0.6f, 0.2f, 0.7f)),
            "Legacy swapped operands invert RGB while retaining alpha");
        var multiply = ImageValues.new_operation("multiply");
        multiply["b"] = new Settings { ["kind"] = "vector", ["channels"] = new GArray { 10.0, "g", 1.0, "a" } };
        Check(ImageValues.evaluate_rgba(new Vector4(0.05f, 0.4f, 0.8f, 0.7f), new GArray { multiply }).IsEqualApprox(new Vector4(0.5f, 0.16f, 0.8f, 0.7f)),
            "Legacy vector operands preserve per-channel sources");
        var snap = ImageValues.new_operation("snap");
        snap["b"].AsGodotDictionary()["value"] = 0.25;
        var snapped = ImageValues.evaluate_rgba(new Vector4(0.63f, 0.315f, 0.126f, 1), new GArray { snap });
        Check(Mathf.IsEqualApprox(snapped.Y / snapped.X, 0.5f) && Mathf.IsEqualApprox(snapped.Z / snapped.X, 0.2f), "Snap preserves channel ratios");
        using var bitmap = Pixels(32, 32, new Color(0.2f, 0.3f, 0.4f));
        Open(bitmap);
        Change(() =>
        {
            Layer.properties["value_operations"] = new GArray { new Settings { ["type"] = "hue", ["amount"] = Mathf.Tau / 3.0 } };
            Layer.properties["value_basics"] = new Settings { ["brightness"] = 0.05 };
        });
        var stack = ImageValues.operations(Layer);
        Check(stack[^1].AsGodotDictionary()["type"].AsString() == "brightness", "Basic adjustments run after operation stack");
        var wanted = new Color(0.75f, 0.2f, 0.3f);
        var source = ImageValues.inverse_color(wanted, Layer);
        Check(ImageValues.evaluate(new Vector3(source.R, source.G, source.B), stack).DistanceTo(new Vector3(wanted.R, wanted.G, wanted.B)) < 0.01,
            "Painting inverts the active adjustment stack");
        using var copy = Layer.copy_layer();
        Check(copy.properties["value_operations"].AsGodotArray().Count == 1, "Snapshots preserve ordered operations");
        _studio.undo();
        Check(!Layer.properties.ContainsKey("value_operations"), "Adjustments undo");
        _studio.redo();
        Check(Layer.properties["value_operations"].AsGodotArray().Count == 1, "Adjustments redo");
        Layer.properties["value_operations"] = new GArray { new Settings { ["type"] = "multiply", ["amount"] = 2.0 } };
        Layer.properties["value_basics"] = new Settings { ["brightness"] = 0.1 };
        using var actual = await Render();
        var pixel = actual.GetPixel(16, 16);
        Check(Math.Abs(pixel.R - 0.5) < 0.035 && Math.Abs(pixel.B - 0.9) < 0.035, "GPU renders ordered operations before basics");
        await Tool("values");
        _studio._open_stack_editor(true);
        await Frames();
        var editor = _studio.GetNode<ImageStackEditor>("AdjustmentStackEditor");
        var preview = editor.preview;
        using var zoom = new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = true, Position = preview.Size / 2 };
        preview._GuiInput(zoom);
        using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
        preview._GuiInput(press);
        using var drag = new InputEventMouseMotion { Relative = new Vector2(20, 30) };
        preview._GuiInput(drag);
        Check(editor.Position.Y >= 0 && editor.Position.Y + editor.Size.Y <= GetTree().Root.Size.Y && preview.zoom > 1 && preview.pan.IsEqualApprox(new Vector2(20, 30)),
            "Adjustment window fits and its preview can zoom and pan");
        editor.close_editor();
        using var clean = Pixels(16, 16, Colors.Transparent);
        clean.FillRect(new Rect2I(5, 5, 6, 6), Colors.Red);
        Open(clean);
        await Resolve(_studio._smart_select("opaque"));
        Check(Canvas.selected_pixel(new Vector2(7, 7)) && !Canvas.selected_pixel(Vector2.One), "Smart subject selection uses visible source pixels");
        _studio._modify_selection("grow", 1);
        Check(Canvas.selected_pixel(new Vector2(4, 7)), "Grow expands editable mask");
        _studio._source_to_mask(false);
        Check(Layer.mask != null, "Layer opacity becomes a reusable mask");
        foreach (string effect in new[] { "sharpen", "pixelate", "grain", "chromatic", "halftone", "posterize", "vignette", "gradient_map", "color_replace", "twirl" })
            _studio.add_effect(effect);
        Check(Layer.effects.Count == 10, "Image editor has an expanded effect stack");
        var commands = _studio._commands.Select(command => command["name"].AsString()).ToHashSet();
        Check(commands.Contains("Select subject") && commands.Contains("Vector union"), "Command palette includes productivity features");
        _studio._variants["test"] = Document.snapshot();
        Layer.label = "Changed";
        _studio._restore_variant("test");
        Check(Layer.label != "Changed", "Variant restores the editable document");
        int layers = Document.layers.Count;
        _studio._macros["quick"] = new GArray { "Add text layer" };
        _studio._run_macro("quick");
        Check(Document.layers.Count == layers + 1, "Macros replay recorded commands");
        Open();
        Document.layers.Clear();
        var left = _studio.add_layer("shape")!;
        var right = _studio.add_layer("shape")!;
        left.position = new Vector2(10, 10);
        right.position = new Vector2(30, 10);
        left.dimensions = right.dimensions = Vector2.One * 40;
        Select(left.id, right.id);
        _studio._boolean_shapes("union");
        Check(Document.layers.Count == 1 && Layer.kind == "path", "Vector union produces an editable path");
        foreach (var action in new Action[]
        {
            _studio._transform_panel, _studio._selection_panel, _studio._asset_shelf, _studio._variants_panel, _studio._automation_panel, _studio._export_presets_panel
        })
        {
            action();
            await Frames(1);
            var popup = _studio.GetChildren().OfType<PopupPanel>().FirstOrDefault(node => node.Visible);
            Check(popup != null, $"Workflow panel opens ({action.Method.Name})");
            popup?.Hide();
            await Frames(1);
        }
    }
}
