using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class LiveMaterialPreviewTest
{
    private async Task MaterialPainting()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1440, 900);
        window.GuiEmbedSubwindows = true;
        var studio = new ImageWorkspaceTestFixture();
        AddChild(studio);
        studio.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var canvas = studio.canvas;
        var brush = (ImageRepairInteraction)canvas.repair_tool;
        string suffix = ActorData.new_id();
        string documentPath = $"user://material_workflow_{suffix}.tres";
        string presetPath = $"user://material_presets_{suffix}.tres";
        KiwiImageDocument Document() => studio.document!;
        KiwiImageLayer Layer() => Document().layers[0];
        KiwiLivePaintRegion Region() => Layer().live_paint[^1];
        string Active() => Document().active_live_material_id;
        void Open(Image image) => studio.open_source(ImageTexture.CreateFromImage(image));
        Task<Variant> Tool(string tool) => GodotRequest.Resolve(studio, studio._set_tool(tool));
        async Task Stroke(Vector2 start, Vector2? end = null)
        {
            await GodotRequest.Resolve(canvas, canvas._begin_paint(start));
            if (end.HasValue) canvas._paint_line(start, end.Value);
            await GodotRequest.Resolve(canvas, canvas._finish(end ?? start));
        }
        Task<Variant> Bucket(Vector2 at) => GodotRequest.Resolve(canvas, canvas._begin_paint(at));
        Task<Variant> Bake() => GodotRequest.Resolve(studio, studio._bake_active_material());
        async Task<Image> Output()
        {
            studio.renderer.sync(Document());
            return (await studio.renderer.ReadFlattened())!;
        }
        float Alpha(int x, int y)
        {
            using var pixels = Region().coverage!.GetImage();
            return pixels.GetPixel(x, y).A;
        }
        void Setup(bool live, double opacity = 1, double size = 16)
        {
            canvas.painting_mode = "material";
            Document().live_edit_enabled = live;
            canvas.brush_type = "normal";
            canvas.hardness = 1;
            canvas.brush_size = size;
            canvas.brush_opacity = opacity;
            canvas.paint_selection_only = false;
            canvas.material_strength = 1;
        }
        void SetColors(KiwiTextureMaterial material, Color primary, Color secondary)
        {
            material.parameters["primary"] = primary;
            material.parameters["secondary"] = secondary;
            studio._material_changed(material);
            studio._commit();
        }

        try
        {
            using var source = Image.CreateEmpty(96, 64, false, Image.Format.Rgba8);
            Open(source);
            await Tool("brush");
            Setup(true, 0.7);
            brush.material = NaturalMaterialCatalog.create("wood/oak");
            studio._refresh_context();
            Check(studio.FindChild("PaintingMode", true, false) != null && studio.live_material_panel.Visible, "Brush exposes Color and Material modes with live template controls");
            await Stroke(new Vector2(18, 18), new Vector2(34, 18));
            string first = Active();
            Check(Document().live_materials.Count == 1 && Layer().live_paint.Count == 1, "A linked brush stroke creates a template and independent mask");
            Check(Alpha(24, 18) is > 0.6f and < 0.75f && Alpha(70, 50) == 0, "Material brush stores opacity only within the painted footprint");
            double size = canvas.brush_size;
            using var oak = brush.material.copy_material();
            oak.texture_size = 180;
            studio._material_changed(oak);
            studio._commit();
            Check(canvas.brush_size == size, "Texture scale is independent of brush size");
            await Stroke(new Vector2(65, 18));
            Check(Layer().live_paint.Count == 1, "Consecutive linked strokes reuse their mask surface");
            using var before = await Output();
            byte[] mask = Region().coverage!.GetImage().GetData();
            SetColors(oak, Colors.Red, Colors.Yellow);
            using var after = await Output();
            Check(before.GetPixel(24, 18) != after.GetPixel(24, 18) && before.GetPixel(65, 18) != after.GetPixel(65, 18),
                "Template edits update early and later painted regions");
            Check(Region().coverage!.GetImage().GetData().SequenceEqual(mask), "Material edits preserve exact mask bytes");
            void CreateDenim() => studio._action(Callable.From(() => { Document().create_live_material(NaturalMaterialCatalog.create("fabric/denim")); }));
            CreateDenim();
            string second = Active();
            studio._select_live_material(second);
            await Stroke(new Vector2(65, 44));
            using var beforeOther = await Output();
            studio._select_live_material(first);
            SetColors(oak, Colors.Green, Colors.Cyan);
            using var afterOther = await Output();
            Check(beforeOther.GetPixel(65, 44) == afterOther.GetPixel(65, 44), "Editing one template leaves other pixels intact");
            studio._action(Callable.From(() => { Document().delete_live_material(first); }));
            Check(Document().live_material_for_id(first) == null && Document().live_material_for_id(second) != null, "Delete removes only the chosen template");
            studio.undo();
            Check(Document().live_material_for_id(first) != null, "Undo restores deleted template and ownership");
            studio._select_live_material(second);
            using var preBake = await Output();
            await Bake();
            using var postBake = await Output();
            Check(Document().live_material_for_id(second) == null && postBake.GetPixel(65, 44).IsEqualApprox(preBake.GetPixel(65, 44)),
                "Bake keeps appearance and removes linkage");
            studio.undo();
            Check(Document().live_material_for_id(second) != null, "Undo bake restores editability");
            using var snapshot = Document().snapshot();
            studio._pack_project_textures(snapshot);
            Check(ResourceSaver.Save(snapshot, documentPath) == Error.Ok, "Material artwork saves with packed masks");
            using var loaded = ResourceLoader.Load<KiwiImageDocument>(documentPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.live_materials.Count == 2 && loaded.layers[0].live_paint.Count == 2, "Reopen retains linked templates and region ownership");
            studio._select_live_material(first);
            canvas.brush_type = "stroke_correct";
            canvas.correction_strength = 0.7;
            await GodotRequest.Resolve(canvas, canvas._begin_paint(new Vector2(12, 44)));
            foreach (var point in new[] { new Vector2(20, 43), new Vector2(26, 46), new Vector2(36, 44) })
            {
                canvas._corrector!.add(point, Time.GetTicksUsec() / 1000000.0 + 0.03);
                canvas._flush_corrected_stroke();
            }
            await GodotRequest.Resolve(canvas, canvas._finish(new Vector2(36, 44)));
            Check(Region().coverage!.GetImage().GetUsedRect().HasArea(), "Stroke Correct writes linked material coverage");

            using var blocks = Image.CreateEmpty(32, 24, false, Image.Format.Rgba8);
            blocks.Fill(Colors.White);
            blocks.FillRect(new Rect2I(10, 0, 2, 24), Colors.Black);
            blocks.FillRect(new Rect2I(20, 0, 2, 24), Colors.Black);
            Open(blocks);
            await Tool("fill");
            Setup(true);
            canvas.fill_threshold = 0.01;
            await Bucket(new Vector2(3, 4));
            await Draw(4);
            Check(Alpha(3, 4) == 1 && Alpha(16, 4) == 0 && Alpha(10, 4) == 0, "Bucket respects both color boundaries and connected components");
            studio.undo();
            using var selection = Image.CreateEmpty(32, 24, false, Image.Format.Rgba8);
            selection.FillRect(new Rect2I(0, 0, 6, 12), new Color(1, 1, 1, 0.5f));
            Document().pixel_selection = ImageTexture.CreateFromImage(selection);
            Document().pixel_selection_owner = Layer().id;
            canvas.sync_pixel_selection();
            canvas.paint_selection_only = true;
            await Bucket(new Vector2(3, 4));
            await Draw(4);
            Check(Alpha(3, 4) is > 0.49f and < 0.51f && Alpha(8, 4) == 0, "Material bucket clips to fractional selection coverage");

            Open(source);
            await Tool("brush");
            Setup(false);
            await Stroke(new Vector2(24, 24));
            Check(Document().live_materials.Count == 0 && Layer().live_paint.Count == 0 && Layer().texture!.GetImage().GetPixel(24, 24).A > 0.9,
                "Non-live brush writes ordinary raster pixels");
            await Tool("eraser");
            await Stroke(new Vector2(24, 24));
            Check(Layer().texture!.GetImage().GetPixel(24, 24).A < 0.1, "Baked material pixels are directly erasable");
            Open(blocks);
            await Tool("fill");
            Setup(false);
            await Bucket(new Vector2(3, 4));
            ulong limit = Time.GetTicksMsec() + 20000;
            while (canvas._material_busy && Time.GetTicksMsec() < limit) await Draw(1);
            using var raster = Layer().texture!.GetImage();
            Check(Document().live_materials.Count == 0 && Layer().live_paint.Count == 0 && raster.GetPixel(3, 4) != Colors.White &&
                raster.GetPixel(16, 4) == Colors.White, "Non-live Bucket writes connected-region raster only");

            Open(source);
            await Tool("brush");
            Setup(true, size: 20);
            var at = new Vector2(32, 32);
            await Stroke(at);
            string ordered = Active();
            canvas.painting_mode = "color";
            canvas.color = Colors.Red;
            await Stroke(at);
            using var red = await Output();
            Check(red.GetPixelv((Vector2I)at).R > 0.95 && red.GetPixelv((Vector2I)at).G < 0.02, "Color paint covers earlier material");
            canvas.painting_mode = "material";
            await Stroke(at);
            using var over = await Output();
            Check(over.GetPixelv((Vector2I)at).G > 0.02, "Later linked material covers earlier Color paint");
            canvas.painting_mode = "color";
            canvas.color = Colors.Blue;
            await Stroke(at);
            using var blue = await Output();
            Check(blue.GetPixelv((Vector2I)at).B > 0.95 && blue.GetPixelv((Vector2I)at).R < 0.02, "Last Color stroke stays on top");
            CreateDenim();
            string remaining = Active();
            studio._select_live_material(remaining);
            canvas.painting_mode = "material";
            await Stroke(new Vector2(70, 32));
            studio._select_live_material(ordered);
            await Bake();
            Check(Document().live_material_for_id(remaining) != null, "Baking one material preserves another template");
            await Tool("eraser");
            await Stroke(at);
            using var erased = await Output();
            Check(erased.GetPixel(32, 32).A < 0.05 && erased.GetPixel(70, 32).A > 0.9, "Erasing baked pixels preserves separate live material on the same layer");
            await MaterialPresets(studio, presetPath);
        }
        finally
        {
            studio.QueueFree();
            await Draw(6);
            DirAccess.RemoveAbsolute(documentPath);
            DirAccess.RemoveAbsolute(presetPath);
        }
    }

    private async Task MaterialPresets(KiwiImageWorkspace studio, string path)
    {
        var canvas = studio.canvas;
        var repair = (ImageRepairInteraction)canvas.repair_tool;
        await GodotRequest.Resolve(studio, studio._set_tool("brush"));
        canvas.painting_mode = "material";
        var materialPreset = studio._current_paint_preset("Oak Brush");
        canvas.painting_mode = "color";
        studio._apply_paint_preset("brush", materialPreset);
        Check(canvas.painting_mode == "material", "Material preset switches to Material mode");
        repair.material!.parameters["primary"] = Colors.Magenta;
        Check(materialPreset["material"].As<KiwiTextureMaterial>().parameters["primary"].AsColor() != Colors.Magenta,
            "Brush edits leave the saved material preset independent");
        var color = studio._preset("Color", 14, 1, 1, Colors.Blue);
        studio._apply_paint_preset("brush", color);
        Check(canvas.painting_mode == "color" && canvas.color == Colors.Blue, "Color preset restores Color mode and color");
        var presets = studio._paint_presets["brush"].AsGodotArray();
        presets.Add(materialPreset);
        studio._preset_filter = "material";
        studio._refresh_context();
        Check(studio.preset_context.FindChildren("*", "Button", true, false).Any(button => button is ImagePresetButton),
            "Preset bar supports material filters");
        void PresetAction(int id)
        {
            studio._paint_preset_menu("brush", materialPreset);
            var popup = studio.GetChildren().OfType<PopupMenu>().Last();
            popup.EmitSignal(PopupMenu.SignalName.IdPressed, id);
            popup.Hide();
        }
        PresetAction(1);
        var duplicate = presets[^1].AsGodotDictionary();
        Check(duplicate["id"].AsString() != materialPreset["id"].AsString() && duplicate["material"].AsGodotObject() != materialPreset["material"].AsGodotObject(),
            "Duplicating a preset creates independent material settings");
        PresetAction(0);
        var rename = studio.GetChildren().OfType<ConfirmationDialog>().Last();
        rename.GetChildren().OfType<LineEdit>().Last().Text = "Renamed material brush";
        rename.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
        Check(materialPreset["name"].AsString() == "Renamed material brush", "Preset rename persists its name");
        PresetAction(2);
        Check(materialPreset["favorite"].AsBool(), "Preset can be favorited");
        canvas.painting_mode = "material";
        studio.document!.live_edit_enabled = false;
        repair.material = NaturalMaterialCatalog.create("wood/oak");
        canvas.color = Colors.Green;
        await GodotRequest.Resolve(studio, studio._set_tool("fill"));
        canvas.painting_mode = "color";
        canvas.color = Colors.Red;
        repair.material = NaturalMaterialCatalog.create("stone/marble");
        await GodotRequest.Resolve(studio, studio._set_tool("brush"));
        Check(canvas.painting_mode == "material" && canvas.color == Colors.Green && repair.material?.material_id == "wood/oak",
            "Brush remembers its own mode, color and material");
        await GodotRequest.Resolve(studio, studio._set_tool("fill"));
        Check(canvas.painting_mode == "color" && canvas.color == Colors.Red && repair.material?.material_id == "stone/marble",
            "Bucket remembers its own mode, color and material");
        await GodotRequest.Resolve(studio, studio._set_tool("brush"));
        presets.Add(color);
        studio._move_preset("brush", materialPreset["id"].AsString(), color["id"].AsString());
        string[] Identifiers(Godot.Collections.Array values) => values.Select(item => item.AsGodotDictionary()["id"].AsString()).ToArray();
        var order = Identifiers(studio._paint_presets["brush"].AsGodotArray());
        studio._persist_paint_presets(path);
        var restored = new ImageWorkspaceTestFixture();
        AddChild(restored);
        restored.Hide();
        try
        {
            restored._load_paint_presets(path);
            var loaded = restored._paint_presets["brush"].AsGodotArray();
            Check(Identifiers(loaded).SequenceEqual(order), "Preset order persists across a new workspace");
            var item = loaded.Select(value => value.AsGodotDictionary()).Single(value => value["id"].AsString() == materialPreset["id"].AsString());
            Check(item["material"].As<KiwiTextureMaterial>().texture_size == materialPreset["material"].As<KiwiTextureMaterial>().texture_size &&
                item["favorite"].AsBool() && item["name"].AsString() == "Renamed material brush", "Presets reopen with their material settings, names and favorites");
            studio._delete_paint_preset("brush", color["id"].AsString());
            Check(!Identifiers(studio._paint_presets["brush"].AsGodotArray()).Contains(color["id"].AsString()), "Delete removes only the chosen preset");
        }
        finally { restored.QueueFree(); }
        canvas.painting_mode = "material";
        studio.document!.live_edit_enabled = true;
        studio._refresh_context();
        TextureMaterialBrowser.open(studio);
        await Draw(20);
        var browser = studio.GetNode<TextureMaterialBrowser>("MaterialBrowser");
        Check(canvas.IsVisibleInTree() && browser.settings_scroll.Visible && browser.settings_scroll.Size.Y >= 120,
            "Nonmodal material dock leaves the canvas visible with space for controls");
        browser._show_catalog(true);
        await Draw(2);
        Check(browser.catalog_panel.Visible && !browser.settings_scroll.Visible, "Narrow dock has a searchable catalog view");
        browser._show_catalog(false);
        await Draw(2);
        using (var screenshot = GetViewport().GetTexture().GetImage()) screenshot.SavePng("res://.godot/verification/material_painting_ui.png");
        using var remembered = repair.material!.copy_material();
        ((OptionButton)studio.FindChild("PaintingMode", true, false)).EmitSignal(OptionButton.SignalName.ItemSelected, 0);
        Check(canvas.painting_mode == "color" && browser.is_closed(), "Color mode closes the material dock");
        Check(repair.material!.material_id == remembered.material_id && repair.material.parameters.RecursiveEqual(remembered.parameters),
            "Color mode retains the last material settings");
    }
}
