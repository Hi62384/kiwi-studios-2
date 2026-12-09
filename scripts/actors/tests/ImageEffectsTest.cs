using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ImageEffectsTest : Node
{
    [Export(PropertyHint.Enum, "Adjustments and Rendering,Mirror and Masks")] public int Suite { get; set; }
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
            if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Image readback needs a renderer.");
            if (Suite == 0) await Adjustments();
            else if (Suite == 1) await Mirror();
            else throw new InvalidOperationException("Unknown image effects fixture.");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        GD.Print($"IMAGE_EFFECTS suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task<Variant> Wait(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result;
        var signal = result.AsSignal();
        var args = await ToSignal(signal.Owner, signal.Name);
        return args.Length == 1 ? args[0] : default;
    }

    private async Task<Image> Flatten(KiwiImageRenderer renderer, KiwiImageDocument document)
    {
        renderer.sync(document);
        return (await Wait(renderer.flattened())).As<Image>();
    }

    private static Vector3 Rgb(Color pixel) => new(pixel.R, pixel.G, pixel.B);
    private static Vector4 Rgba(Color pixel) => new(pixel.R, pixel.G, pixel.B, pixel.A);

    private static Curve CurveBetween(float first, float final)
    {
        var curve = new Curve();
        curve.AddPoint(new Vector2(0, first));
        curve.AddPoint(new Vector2(1, final));
        return curve;
    }

    private static Settings Effect(string type, double amount = 1) =>
        new() { ["type"] = type, ["amount"] = amount, ["enabled"] = true };

    private async Task Adjustments()
    {
        using var document = new KiwiImageDocument { canvas_size = new Vector2I(8, 8) };
        var layer = KiwiImageLayer.create("basic", document.canvas_size);
        using var source = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        source.Fill(new Color(.2f, .4f, .7f));
        var input = source.GetPixel(3, 3);
        layer.texture = ImageTexture.CreateFromImage(source);
        document.layers.Add(layer);
        var renderer = new KiwiImageRenderer();
        AddChild(renderer);
        try
        {
            string[] kinds =
            {
                "vibrance", "grayscale", "sepia", "posterize", "solarize", "shadows", "highlights", "black_point", "white_point",
                "midtones", "lift", "fade", "threshold", "cyan_red", "magenta_green", "yellow_blue", "shadow_warmth", "highlight_warmth", "colorize"
            };
            foreach (string kind in kinds)
            {
                var operations = new GArray { Effect(kind, kind switch { "posterize" => 6, "white_point" => 1.4, _ => .4 }) };
                layer.properties["value_operations"] = operations;
                using var result = await Flatten(renderer, document);
                var actual = Rgb(result.GetPixel(3, 3));
                var expected = ImageValues.evaluate(Rgb(input), operations);
                Check(actual.DistanceTo(expected) <= .025, $"GPU and inverse paint math agree for {kind}");
            }

            layer.properties["value_operations"] = new GArray();
            using var red = CurveBetween(.8f, .8f);
            using var blue = CurveBetween(1, 0);
            using var alpha = CurveBetween(.4f, .4f);
            var curves = Effect("curves");
            curves["curve"] = ActorValueCurve.preset("Linear");
            curves["curves"] = new Settings { ["red"] = red, ["blue"] = blue, ["alpha"] = alpha };
            layer.effects = new() { curves };
            using var curved = await Flatten(renderer, document);
            var pixel = curved.GetPixel(3, 3);
            Check(Math.Abs(pixel.R - .8f) <= .03 && Math.Abs(pixel.G - input.G) <= .03 &&
                Math.Abs(pixel.B - blue.SampleBaked(input.B)) <= .03 && Math.Abs(pixel.A - .4f) <= .03,
                "Independent RGBA curves affect only their matching channels");
            layer.effects.Clear();
            renderer.sync(document);
            renderer.set_preview_camera(new Vector2(100, 80), new Vector2(70, 50), 8);
            renderer.set_composition_preview_enabled(true);
            for (int frame = 0; frame < 8; frame++)
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var composition = renderer.composition_texture().GetImage();
            Check(composition.GetSize() == document.canvas_size && composition.GetPixel(3, 3).R >= input.R - .03,
                "Whole composition preview shows the canvas independently of its editing pan and zoom");

            document.canvas_size = new Vector2I(64, 64);
            layer.dimensions = new Vector2(64, 64);
            using var pattern = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
                pattern.SetPixel(x, y, new Color(x / 63f, y / 63f, x < 24 && y < 44 ? 1f : .1f));
            layer.texture = ImageTexture.CreateFromImage(pattern);
            foreach (string kind in new[] { "emboss", "edge_detect", "motion_blur", "radial_blur", "kaleidoscope", "ripple", "scanlines" })
            {
                var effect = Effect(kind, kind == "scanlines" ? .7 : 6);
                effect["spacing"] = 5.0;
                effect["angle"] = 30.0;
                layer.effects = new() { effect };
                using var changed = await Flatten(renderer, document);
                double difference = 0;
                for (int y = 8; y < 56; y += 8)
                for (int x = 8; x < 56; x += 8)
                    difference += Rgba(changed.GetPixel(x, y)).DistanceTo(Rgba(pattern.GetPixel(x, y)));
                Check(difference >= .01, $"The renderer applies {kind} to source pixels");
            }

            using var colored = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            colored.Fill(new Color(.2f, .4f, .7f));
            layer.texture = ImageTexture.CreateFromImage(colored);
            var emboss = Effect("emboss", 2);
            emboss["preserve_color"] = true;
            layer.effects = new() { emboss };
            using var preserved = await Flatten(renderer, document);
            Check(Rgb(preserved.GetPixel(32, 32)).DistanceTo(new Vector3(.2f, .4f, .7f)) <= .02,
                "Preserve Color keeps the original flat surface color");
            emboss["preserve_color"] = false;
            using var classic = await Flatten(renderer, document);
            Check(Math.Abs(classic.GetPixel(32, 32).R - .5f) <= .02, "Classic Emboss remains selectable");

            using var impulse = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            impulse.Fill(Colors.Black);
            impulse.FillRect(new Rect2I(27, 27, 10, 10), Colors.White);
            layer.texture = ImageTexture.CreateFromImage(impulse);
            layer.effects = new() { Effect("blur", 16) };
            using var blurred = await Flatten(renderer, document);
            float previous = blurred.GetPixel(32, 32).R;
            bool radial = true;
            for (int offset = 1; offset < 20; offset++)
            {
                float horizontal = blurred.GetPixel(32 + offset, 32).R;
                float vertical = blurred.GetPixel(32, 32 + offset).R;
                radial &= horizontal <= previous + .015f && Math.Abs(horizontal - vertical) <= .025f;
                previous = horizontal;
            }
            Check(radial, "Gaussian blur falls smoothly and equally on both axes");
            using var mask = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
            mask.FillRect(new Rect2I(32, 0, 32, 64), Colors.White);
            layer.properties["effects_selection_only"] = true;
            layer.properties["effects_selection"] = ImageTexture.CreateFromImage(mask);
            layer.properties["effects_selection_frame"] = Transform2D.Identity;
            layer.properties["effects_selection_dimensions"] = layer.dimensions;
            using var resultMasked = await Flatten(renderer, document);
            Check(resultMasked.GetPixel(25, 32).R <= .01 && resultMasked.GetPixel(29, 32).R >= .95,
                "Two-pass blur leaves unselected pixels untouched");
        }
        finally
        {
            renderer.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private static Color LayerPixel(KiwiImageLayer layer, int x, int y)
    {
        using var image = layer.texture!.GetImage();
        return image.GetPixel(x, y);
    }

    private async Task Mirror()
    {
        var studio = new KiwiImageWorkspace();
        AddChild(studio);
        using var document = new KiwiImageDocument { canvas_size = new Vector2I(16, 8) };
        var layer = KiwiImageLayer.create("basic", document.canvas_size);
        using var pixels = Image.CreateEmpty(16, 8, false, Image.Format.Rgba8);
        pixels.Fill(Colors.Blue);
        pixels.FillRect(new Rect2I(0, 0, 8, 8), Colors.Red);
        layer.texture = ImageTexture.CreateFromImage(pixels);
        layer.paint_base = layer.texture;
        document.layers.Add(layer);
        studio.document = document;
        studio.canvas.document = document;
        studio.canvas.selected.Clear();
        studio.canvas.selected.Add(layer.id);
        KiwiImageDocument Current() => studio.document!;
        try
        {
            studio.add_effect("mirror");
            Check(LayerPixel(layer, 13, 4).B > .9, "Adding a mirror preserves source pixels");
            for (int side = 0; side < 4; side++)
            {
                layer.effects[0]["mirror_side"] = side;
                using var result = await Flatten(studio.renderer, document);
                if (side == 0) Check(result.GetPixel(13, 4).R > .9, "The left side mirrors across the layer");
                if (side == 1) Check(result.GetPixel(2, 4).B > .9, "The right side mirrors across the layer");
            }
            layer.effects[0]["mirror_side"] = 0;
            await Wait(studio._apply_effect(layer, 0));
            Check(layer.effects.Count == 0, "Apply removes the baked effect");
            Check(LayerPixel(layer, 13, 4).R > .9, "Apply commits mirrored pixels");
            studio.undo();
            Check(Current().layers[0].effects.Count == 1, "Undo restores the editable effect");
            Check(LayerPixel(Current().layers[0], 13, 4).B > .9, "Undo restores original pixels");
            studio.redo();
            layer = Current().layers[0];
            Check(layer.effects.Count == 0, "Redo restores the baked pixels");
            studio.add_effect("invert");
            studio.add_effect("mirror");
            studio.add_effect("grayscale");
            layer.properties["value_basics"] = new Settings { ["brightness"] = .1 };
            using var before = await Flatten(studio.renderer, Current());
            await Wait(studio._apply_effect(layer, 1));
            Check(layer.effects.Count == 1 && layer.effects[0]["type"].AsString() == "grayscale", "Applying a prefix keeps later effects");
            using var after = await Flatten(studio.renderer, Current());
            Check(before.GetPixel(4, 4).IsEqualApprox(after.GetPixel(4, 4)), "Applying preserves stack order and final adjustments");

            void ResetLayer()
            {
                layer.effects.Clear();
                layer.properties.Clear();
                layer.texture = ImageTexture.CreateFromImage(pixels);
            }
            ResetLayer();
            studio.add_effect("invert");
            using var selection = Image.CreateEmpty(16, 8, false, Image.Format.Rgba8);
            selection.FillRect(new Rect2I(0, 0, 8, 8), Colors.White);
            layer.properties["effects_selection_only"] = true;
            layer.properties["effects_selection"] = ImageTexture.CreateFromImage(selection);
            using var masked = await Flatten(studio.renderer, Current());
            var chosen = masked.GetPixel(3, 4);
            var clear = masked.GetPixel(13, 4);
            Check(chosen.G > .9 && chosen.B > .9, "Effects change selected pixels");
            Check(clear.B > .9 && clear.R < .1, "Effects preserve unselected pixels");
            await Wait(studio._apply_effect(layer, 0));
            Check(LayerPixel(layer, 13, 4).B > .9, "Applying the effect preserves unselected pixels");
            ResetLayer();

            studio.canvas.selection = selection;
            var controls = new VBoxContainer();
            studio.AddChild(controls);
            studio._effect_selection_control(controls, layer);
            controls.GetChild<CheckBox>(0).ButtonPressed = true;
            Check(layer.properties["effects_selection_only"].AsBool() &&
                layer.properties["effects_selection"].AsGodotObject() != null, "The effects checkbox captures the current selection");
            studio.undo();
            Check(!Current().layers[0].properties.ContainsKey("effects_selection_only"), "Selection-only effects can be undone");
            studio.redo();
            layer = Current().layers[0];
            var shader = new Shader
            {
                Code = "shader_type canvas_item; render_mode unshaded, blend_disabled; void fragment(){COLOR=vec4(0.0,1.0,0.0,1.0);}"
            };
            var custom = Effect("shader");
            custom["id"] = "selection_shader";
            custom["shader"] = shader;
            custom["uniforms"] = new Settings();
            layer.effects.Add(custom);
            using var customResult = await Flatten(studio.renderer, Current());
            Check(customResult.GetPixel(3, 4).G > .9 && customResult.GetPixel(13, 4).B > .9,
                "Canvas shader effects also honor selected-only mode");
        }
        finally
        {
            studio.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
