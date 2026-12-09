using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ImageRepairTest : Node
{
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string label)
    {
        _checks++;
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", label);
    }

    private static Image Solid(int width, int height, Color color)
    {
        var image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        image.Fill(color);
        return image;
    }

    private async Task Frames(int count = 1)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Until(Func<bool> pending)
    {
        ulong deadline = Time.GetTicksMsec() + 20000;
        while (pending() && Time.GetTicksMsec() < deadline) await Frames();
        if (pending()) throw new TimeoutException("Image repair gesture did not finish.");
    }

    private static Settings Configuration() => new()
    {
        ["size"] = 16.0, ["hardness"] = 1.0, ["strength"] = 1.0, ["opacity"] = 1.0, ["patch_size"] = 8,
        ["quality"] = 1, ["seed"] = 42, ["selection_only"] = true, ["source_mode"] = "manual", ["sample_shape"] = "rectangle", ["search_radius"] = 6
    };

    private static Settings Job(string mode, Image original, Image source) => new()
    {
        ["generation"] = 0, ["kind"] = mode, ["original"] = original, ["sample"] = source, ["settings"] = Configuration(),
        ["area"] = new Rect2I(0, 0, 32, 32), ["source_area"] = new Rect2I(Vector2I.Zero, source.GetSize()),
        ["source_anchor"] = new Vector2(16, 16), ["destination_anchor"] = new Vector2(16, 16),
        ["points"] = new[] { new Vector2(16, 16) }, ["fill"] = true
    };

    private void Engine()
    {
        using var engine = new ImageRepairEngine();
        using var blue = Solid(32, 32, Colors.Blue);
        using var red = Solid(32, 32, Colors.Red);
        using var partial = Solid(32, 32, Colors.Transparent);
        var half = new Color(1, 1, 1, 0.5f);
        partial.FillRect(new Rect2I(8, 8, 16, 16), half);
        Image Result(Settings job) => engine._work(job)["image"].As<Image>();
        var clone = Job("clone", blue, red);
        clone["selection"] = partial;
        using var blended = Result(clone);
        var pixel = blended.GetPixel(16, 16);
        Check(Math.Abs(pixel.R - 0.5) < 0.006 && Math.Abs(pixel.B - 0.5) < 0.006, "Clone lerps by fractional mask alpha");
        Check(blended.GetPixel(0, 0) == Colors.Blue, "Clone leaves unselected pixels intact");
        Check(red.GetPixel(16, 16) == Colors.Red && blue.GetPixel(16, 16) == Colors.Blue, "Repair does not mutate its source snapshots");
        var invalid = Job("clone", blue, red);
        invalid["source_anchor"] = new Vector2(-1000, -1000);
        using var skipped = Result(invalid);
        Check(skipped.GetData().SequenceEqual(blue.GetData()), "An out-of-range clone leaves original pixels intact");
        var transformed = Job("clone", blue, red);
        using var layer = KiwiImageLayer.create("basic", new Vector2I(32, 32));
        layer.properties["yaw_left_right"] = 30.0;
        using var worldMask = Solid(64, 64, Colors.Transparent);
        worldMask.FillRect(new Rect2I(16, 8, 30, 30), half);
        transformed["reference"] = layer;
        transformed["frame"] = new Transform2D(0.2f, new Vector2(8, 4));
        transformed["selection"] = worldMask;
        using var warped = Result(transformed);
        Check(warped.GetPixel(0, 0) == Colors.Blue && Math.Abs(warped.GetPixel(16, 16).R - 0.5) < 0.01, "Repair maps fractional masks through translation, rotation and yaw");
        clone["settings"].AsGodotDictionary()["new_layer"] = true;
        using var separated = Result(clone);
        Check(Math.Abs(separated.GetPixel(16, 16).A - 0.5) < 0.005, "Separate repair layer retains fractional coverage");
        using var blank = Solid(32, 32, Colors.Transparent);
        using var transparent = Result(Job("clone", blue, blank));
        Check(transparent.GetPixel(16, 16).A == 0, "Clone transfers transparency without a halo");
        var heal = Job("heal", blue, red);
        heal["settings"].AsGodotDictionary()["healing_blend"] = "texture";
        heal["area"] = new Rect2I(8, 8, 16, 16);
        using var healed = Result(heal);
        Check(healed.GetPixel(8, 8).B > 0.95, "Healing adapts source detail to the destination tone");
        using var blemish = Solid(64, 64, new Color(0.6f, 0.5f, 0.4f));
        blemish.FillRect(new Rect2I(30, 30, 4, 4), Colors.Black);
        var spot = Job("spot", blemish, blemish);
        spot["area"] = new Rect2I(26, 26, 12, 12);
        spot["automatic"] = true;
        using var clean = Result(spot);
        Check(clean.GetPixel(6, 6).R > 0.5, "Spot Heal replaces a blemish with nearby detail");
        using var source = Solid(24, 24, Colors.Transparent);
        for (int y = 0; y < 24; y++)
        for (int x = 0; x < 24; x++)
            source.SetPixel(x, y, new Color((x * 17 + y * 11) % 19 / 19f, (x + y) % 3 / 3f, 0.4f));
        using var target = Solid(64, 64, new Color(0.4f, 0.4f, 0.4f));
        using var mask = Solid(64, 64, Colors.White);
        var area = new Rect2I(0, 0, 24, 24);
        ulong started = Time.GetTicksUsec();
        using var quilting = ImageTextureSynthesis.synthesize(target, source, area, mask, Configuration());
        GD.Print($"64px quilting CPU {(Time.GetTicksUsec() - started) / 1000.0:F1} ms");
        using var sameQuilt = ImageTextureSynthesis.synthesize(target, source, area, mask, Configuration());
        Check(quilting.GetData().SequenceEqual(sameQuilt.GetData()), "Pattern Heal is deterministic at the same seed");
        Check(quilting.GetPixel(60, 60) != target.GetPixel(60, 60), "Pattern Heal extends smaller samples to a larger destination");
        Check(!ImageTextureSynthesis.valid_patch(Vector2I.Zero, new Vector2I(8, 8), area, new Settings { ["sample_shape"] = "circle" }),
            "Circular sources reject patches outside the sampled region");
        Check(ImagePatternFill.sample(source, area, new Vector2(27, 2), new Settings()) == source.GetPixel(3, 2), "Exact repeat preserves source detail");
        Check(ImagePatternFill.sample(source, area, new Vector2(6, 4), new Settings { ["scale"] = 2.0 }) == source.GetPixel(3, 2), "Pattern scale controls repetition size");
        Check(ImagePatternFill.sample(source, area, new Vector2(27, 2), new Settings { ["spacing"] = 1.0 }).A == 0, "Pattern spacing leaves gaps");
        var patch = Job("patch", blue, red);
        patch["selection"] = partial;
        using var patched = Result(patch);
        Check(patched.GetPixel(0, 0) == Colors.Blue && Math.Abs(patched.GetPixel(16, 16).R - 0.5) < 0.01,
            "Patch clips each source to fractional selection");
        using var tiny = Solid(1, 1, Colors.Transparent);
        using var insufficient = ImageTextureSynthesis.synthesize(target, tiny, new Rect2I(0, 0, 1, 1), mask, Configuration());
        Check(insufficient.GetData().SequenceEqual(target.GetData()), "Insufficient samples preserve the destination");

        using var recipe = new KiwiImageTextureRecipe();
        var dimensions = new Vector2I(48, 32);
        using var noise = ImageProceduralTexture.generate(recipe, dimensions);
        using var identical = ImageProceduralTexture.generate(recipe, dimensions);
        Check(noise.GetData().SequenceEqual(identical.GetData()), "Procedural recipes are deterministic");
        Check(Enumerable.Range(0, 32).All(y => noise.GetPixel(0, y) == noise.GetPixel(47, y)) &&
            Enumerable.Range(0, 48).All(x => noise.GetPixel(x, 0) == noise.GetPixel(x, 31)), "Both axes tile exactly");
        recipe.settings["seed"] = 17;
        using var newSeed = ImageProceduralTexture.generate(recipe, dimensions);
        Check(!noise.GetData().SequenceEqual(newSeed.GetData()), "Changing the seed changes pixels");
        foreach (var category in ImageProceduralTexture.types().Values)
        foreach (var type in category.AsGodotArray())
        {
            recipe.kind = type.AsString();
            using var generated = ImageProceduralTexture.generate(recipe, new Vector2I(16, 16));
            Check(generated.GetSize() == new Vector2I(16, 16) && generated.GetPixel(0, 4) == generated.GetPixel(15, 4),
                $"Procedural preset tiles ({recipe.kind})");
        }
        using var stamp = PixelSelectionAlpha.stamp(32, 0.8);
        Check(stamp.GetPixel(16, 16).A > 0.99 && stamp.GetPixel(3, 16).A is > 0 and < 0.8f, "Selection falloff creates partial coverage");
        using var none = Solid(32, 32, Colors.Transparent);
        using var selected = PixelSelectionAlpha.blend(none, stamp, 0.5, false, Vector2I.Zero);
        Check(Math.Abs(selected.GetPixel(16, 16).A - 0.5) < 0.005, "Selection alpha limits coverage");
        using var erased = PixelSelectionAlpha.blend(selected, stamp, 1, true, Vector2I.Zero);
        Check(erased.GetPixel(16, 16).A < 0.005, "Selection eraser removes coverage");
    }

    private async Task Workspace(KiwiImageWorkspace studio, string path, string presetPath)
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1400, 850);
        AddChild(studio);
        studio.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        using var image = Solid(64, 64, Colors.Blue);
        studio.open_source(ImageTexture.CreateFromImage(image));
        studio._set_tool("repair");
        await Frames(4);
        var tool = (ImageRepairInteraction)studio.canvas.repair_tool;
        tool.mode = "clone";
        tool.main_mode = "repair";
        tool.repair_source = "sample";
        tool.repair_method = "exact";
        studio._refresh_context();
        Check(studio.FindChild("RepairMode", true, false) == null && tool.main_mode == "repair", "Repair has its own workspace controls");
        foreach (string kind in new[] { "brush", "fill" })
        {
            studio._set_tool(kind);
            var selector = studio.FindChild("PaintingMode", true, false) as OptionButton;
            Check(selector?.ItemCount == 2, $"{kind} exposes Color and Material");
            selector?.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            Check(studio.canvas.painting_mode == "material", $"{kind} can paint material");
        }
        studio._set_tool("repair");
        var picker = (MenuButton)studio.FindChild("RepairOption", true, false);
        var menu = picker.GetPopup();
        Check(Enumerable.Range(1, menu.ItemCount - 1).Select(index => GD.Hash(menu.GetItemIcon(index).GetImage().GetData())).Distinct().Count() == 2,
            "Repair source menu uses distinct icons");
        var button = studio.FindChildren("*", "Button", true, false).OfType<Button>().First(item => item.Text == "Sample source");
        button.EmitSignal(Button.SignalName.Pressed);
        Check(tool.pick_source, "Sample Source arms the next click");
        KiwiImageLayer Layer() => studio._main_layer()!;
        using var press = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = true, Position = tool.to_screen(new Vector2(8, 8), Layer())
        };
        tool.handle(press);
        press.Pressed = false;
        tool.handle(press);
        Check(tool.source_image != null && tool.source_point.DistanceTo(new Vector2(8, 8)) < 0.001, "Sampling uses the exact clicked anchor");
        tool.source_image = Solid(64, 64, Colors.Red);
        tool.source_point = Vector2.One * 32;
        tool.source_area = new Rect2I(0, 0, 64, 64);
        tool.config["hardness"] = 1.0;
        tool.config["size"] = 20.0;
        tool.config["selection_only"] = false;
        Color Pixel(int x, int y)
        {
            using var rendered = Layer().texture!.GetImage();
            return rendered.GetPixel(x, y);
        }
        void Begin(int x, int y)
        {
            tool.begin(Layer(), new Vector2(x, y));
            tool.process();
        }
        Task Finish() => Until(() => tool.active || tool.engine.busy());
        Begin(32, 32);
        await Until(() => tool.engine.busy());
        Check(Pixel(32, 32).R > 0.95 && studio._undo.Count == 0, "Repair previews live before committing history");
        tool.finish();
        await Finish();
        Check(studio._undo.Count == 1, "One stroke creates one history entry");
        studio.undo();
        Check(Pixel(32, 32).B > 0.95, "Undo restores original pixels");
        studio.redo();
        Check(Pixel(32, 32).R > 0.95, "Redo restores repaired pixels");
        Begin(16, 16);
        tool.cancel();
        await Frames(5);
        Check(Pixel(16, 16).B > 0.95, "Cancel discards stale worker results");
        tool.config["new_layer"] = true;
        tool.begin(Layer(), new Vector2(16, 16));
        tool.finish();
        await Finish();
        Check(studio.document!.layers.Count == 2, "Separate repair layer preserves original");
        studio.undo();
        Check(studio.document.layers.Count == 1, "Repair layer and pixels undo together");
        studio.canvas.selected = new() { studio.document.layers[0].id };
        tool.config["new_layer"] = false;
        using var selection = Solid(64, 64, Colors.Transparent);
        selection.FillRect(new Rect2I(4, 4, 16, 16), new Color(1, 1, 1, 0.5f));
        studio.document.pixel_selection = ImageTexture.CreateFromImage(selection);
        studio.document.pixel_selection_owner = Layer().id;
        studio.canvas.sync_pixel_selection();
        tool.config["selection_only"] = true;
        int history = studio._undo.Count;
        await GodotRequest.Resolve(studio, tool.fill_selection());
        await Until(() => tool.engine.busy());
        Check(tool.active && tool.selection_preview && studio._undo.Count == history, "Selection repair remains editable before committing");
        tool.configure("opacity", 0.2);
        await Until(() => tool.engine.busy());
        Check(Pixel(8, 8).R < 0.15, "Selection preview adjusts live opacity without accumulating");
        tool.cancel();
        Check(Pixel(8, 8).B > 0.95, "Cancelling selection repair restores source pixels");
        tool.config["opacity"] = 1.0;
        await GodotRequest.Resolve(studio, tool.fill_selection());
        tool.finish();
        await Finish();
        Check(studio._undo.Count == history + 1, "Apply commits one selection repair action");
        studio.undo();
        tool.mode = "patch";
        tool.config["source_mode"] = "manual";
        tool.begin_patch_source(new Vector2(8, 8), Layer());
        using var drag = new InputEventMouseMotion { Position = studio.canvas.origin() + new Vector2(28, 8) * (float)studio.canvas.zoom };
        tool.handle(drag);
        Check(tool.source_area.Position.X >= 24, "Dragging the patch source moves its footprint");
        tool.sampling = false;
        tool._patch_drag = false;
        tool.mode = "clone";
        tool.source_point = Vector2.One * 32;
        tool.source_image = Solid(64, 64, Colors.Red);
        tool.config["selection_only"] = false;
        Begin(8, 8);
        studio._set_tool("move");
        await Finish();
        await Frames(3);
        Check(studio.canvas.tool == "move" && Pixel(8, 8).R > 0.9, "Changing tools finishes pending repairs");
        studio._set_tool("repair");
        foreach (string kind in ImageRepairToolbar.modes())
        {
            tool.mode = kind;
            studio._refresh_context();
            ImageRepairToolbar.options(studio);
            foreach (var popup in studio.GetChildren().OfType<PopupPanel>()) popup.QueueFree();
            await Frames();
        }
        tool.mode = "procedural";
        tool.generate("::new::");
        await Finish();
        Check(studio.document.layers.Count == 2 && Layer().properties["texture_recipe"].AsGodotObject() is KiwiImageTextureRecipe,
            "Procedural layers retain editable recipe data");
        Check(ResourceSaver.Save(studio.document, path) == Error.Ok, "Repair document saves");
        using var loaded = ResourceLoader.Load<KiwiImageDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(loaded.layers.Count == 2 && loaded.layers[^1].properties["texture_recipe"].AsGodotObject() is KiwiImageTextureRecipe,
            "Native document reopens with editable recipes");
        using var preset = new KiwiImagePatternPreset { texture = ImageTexture.CreateFromImage(tool.source_image!), settings = tool.config.Duplicate(true) };
        Check(ResourceSaver.Save(preset, presetPath) == Error.Ok, "Pattern preset saves as a native resource");
        using var restored = ResourceLoader.Load<KiwiImagePatternPreset>(presetPath, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(restored.texture!.GetImage().GetData().SequenceEqual(preset.texture.GetImage().GetData()), "Pattern preset round-trip preserves source pixels");
        studio._refresh_context();
        await Frames(5);
        window.GetTexture().GetImage().SavePng("res://.godot/texture_repair_ui.png");
        window.GuiEmbedSubwindows = true;
        picker = (MenuButton)studio.FindChild("RepairOption", true, false);
        menu = picker.GetPopup();
        menu.Position = (Vector2I)(picker.GlobalPosition + Vector2.Down * picker.Size.Y);
        menu.Popup();
        await Frames(3);
        window.GetTexture().GetImage().SavePng("res://.godot/repair_mode_menu_ui.png");
        menu.Hide();
    }

    private async void Run()
    {
        var studio = new KiwiImageWorkspace();
        string suffix = ActorData.new_id();
        string path = $"user://repair_document_{suffix}.tres", preset = $"user://repair_pattern_{suffix}.tres";
        try
        {
            Engine();
            if (DisplayServer.GetName() != "headless") await Workspace(studio, path, preset);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            if (studio.IsInsideTree()) studio.QueueFree();
            else studio.Free();
            await Frames(10);
            DirAccess.RemoveAbsolute(path);
            DirAccess.RemoveAbsolute(preset);
        }
        GD.Print($"IMAGE_REPAIR checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
