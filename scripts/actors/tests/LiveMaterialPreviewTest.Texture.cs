using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class LiveMaterialPreviewTest
{
    private async Task TextureMaterialWorkflow()
    {
        var studio = new KiwiImageWorkspace();
        GetTree().Root.Size = new Vector2I(1400, 900);
        AddChild(studio);
        studio.Size = new Vector2(1400, 900);
        string suffix = ActorData.new_id();
        string materialPath = $"user://material_{suffix}.tres", documentPath = $"user://painted_material_{suffix}.tres";
        async Task<Image> Preview(KiwiTextureMaterial material, Vector2I? size = null)
        {
            var request = size.HasValue ? TextureMaterialRenderer.preview(this, material, size.Value) : TextureMaterialRenderer.preview(this, material);
            return (await GodotRequest.Resolve(this, request)).As<Image>();
        }
        try
        {
            await Draw(2);
            studio._set_tool("brush");
            studio.canvas.painting_mode = "material";
            studio._refresh_context();
            Check(studio.FindChild("PaintingMode", true, false) != null, "Material mode is part of the Brush toolbar");
            TextureMaterialBrowser.open(studio);
            var ids = NaturalMaterialCatalog.ids();
            using var families = Image.CreateEmpty(800, 320, false, Image.Format.Rgba8);
            var fingerprints = new System.Collections.Generic.HashSet<int>();
            int index = 0;
            foreach (var value in NaturalMaterialCatalog.categories().Keys)
            {
                string family = value.AsString();
                using var material = NaturalMaterialCatalog.create(ids.First(id => NaturalMaterialCatalog.category(id) == family));
                material.blending = "replace";
                using var image = await Preview(material, new Vector2I(160, 160));
                Check(image.GetUsedRect().HasArea(), $"Material family renders ({family})");
                fingerprints.Add(GD.Hash(image.GetData()));
                families.BlitRect(image, new Rect2I(0, 0, 160, 160), new Vector2I(index % 5 * 160, index / 5 * 160));
                index++;
            }
            Check(fingerprints.Count == 10, "All ten families render different material images");
            families.SavePng("res://.godot/material_family_contact_sheet.png");
            var viewport = new SubViewport { Disable3D = true, Size = new Vector2I(1300, 1100), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(viewport);
            try
            {
                viewport.AddChild(new ColorRect { Color = new Color("13202b"), Size = viewport.Size });
                Check(ids.Count == 143, "Catalog contains all 143 presets");
                for (int i = 0; i < ids.Count; i++)
                {
                    using var item = NaturalMaterialCatalog.create(ids[i]);
                    item.blending = "replace";
                    var tile = new ColorRect { Position = new Vector2(i % 13 * 100, i / 13 * 100), Size = new Vector2(96, 76) };
                    tile.Material = TextureMaterialRenderer.material(item, tile.Size);
                    viewport.AddChild(tile);
                    var text = new Label { Text = item.label, Position = tile.Position + Vector2.Down * 76, Size = new Vector2(96, 22), ClipText = true };
                    text.AddThemeFontSizeOverride("font_size", 9);
                    viewport.AddChild(text);
                }
                await Draw(4);
                using var sheet = viewport.GetTexture().GetImage();
                sheet.SavePng("res://.godot/material_catalog_contact_sheet.png");
                for (int i = 0; i < ids.Count; i++)
                {
                    int left = i % 13 * 100, top = i / 13 * 100;
                    var background = sheet.GetPixel(left + 98, top + 38);
                    bool rendered = false;
                    for (int y = 0; y < 76 && !rendered; y++)
                    for (int x = 0; x < 96 && !rendered; x++)
                        rendered = !sheet.GetPixel(left + x, top + y).IsEqualApprox(background);
                    Check(rendered, $"Material preset renders ({ids[i]})");
                }
            }
            finally
            {
                viewport.QueueFree();
                await Draw(1);
            }
            using var imported = Image.CreateEmpty(64, 32, false, Image.Format.Rgba8);
            imported.Fill(Colors.Red);
            imported.FillRect(new Rect2I(32, 0, 32, 32), new Color(0, 0, 1, 0.5f));
            imported.GenerateMipmaps();
            using var checker = NaturalMaterialCatalog.create("geometry/checkerboard");
            checker.image = ImageTexture.CreateFromImage(imported);
            checker.texture_size = 32;
            using var imagePreview = await Preview(checker, new Vector2I(64, 32));
            Check(imagePreview.GetPixel(16, 16).R > 0.9 && imagePreview.GetPixel(48, 16).B > 0.9 &&
                Math.Abs(imagePreview.GetPixel(48, 16).A - 0.5) < 0.01, "Imported texture preserves aspect ratio and alpha");
            using var oak = NaturalMaterialCatalog.create("wood/oak");
            using var beforeSize = await Preview(oak);
            oak.texture_size *= 2;
            using var afterSize = await Preview(oak);
            Check(!beforeSize.GetData().SequenceEqual(afterSize.GetData()), "Texture size changes detail scale");
            oak.relief = 1;
            using var relief = await Preview(oak);
            Check(!afterSize.GetData().SequenceEqual(relief.GetData()), "Relief changes rendered material shading");
            using var copy = oak.copy_material();
            copy.parameters["density"] = 3.0;
            Check(oak.parameters["density"].AsDouble() != copy.parameters["density"].AsDouble(), "Material instances own independent parameter data");
            Check(ResourceSaver.Save(copy, materialPath) == Error.Ok, "Material resource saves");
            using var restored = ResourceLoader.Load<KiwiTextureMaterial>(materialPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(restored.parameters["density"].AsDouble() == 3, "Material resource reload preserves parameter values");
            await Draw(4);
            using (var screenshot = GetViewport().GetTexture().GetImage()) screenshot.SavePng("res://.godot/material_browser_ui.png");
            studio.GetNodeOrNull<TextureMaterialBrowser>("MaterialBrowser")?.close();
            await Draw(2);
            await PaintTexture(studio, documentPath, Preview);
            MaterialBrushApplications();
        }
        finally
        {
            studio.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            DirAccess.RemoveAbsolute(materialPath);
            DirAccess.RemoveAbsolute(documentPath);
        }
    }

    private async Task PaintTexture(KiwiImageWorkspace studio, string path, Func<KiwiTextureMaterial, Vector2I?, Task<Image>> preview)
    {
        using var image = Image.CreateEmpty(96, 96, false, Image.Format.Rgba8);
        image.Fill(new Color(0.25f, 0.35f, 0.45f));
        studio.open_source(ImageTexture.CreateFromImage(image));
        studio._set_tool("brush");
        var canvas = studio.canvas;
        canvas.painting_mode = "material";
        studio.document!.live_edit_enabled = true;
        ((ImageRepairInteraction)canvas.repair_tool).material = NaturalMaterialCatalog.create("wood/oak");
        canvas.paint_selection_only = false;
        canvas.hardness = 1;
        canvas.brush_size = 24;
        canvas.brush_opacity = 0.5;
        canvas.material_strength = 1;
        canvas.brush_type = "normal";
        int history = studio._undo.Count;
        var center = Vector2.One * 48;
        await GodotRequest.Resolve(canvas, canvas._begin_paint(center));
        await GodotRequest.Resolve(canvas, canvas._finish(center));
        KiwiImageLayer Layer() => studio._main_layer()!;
        KiwiLivePaintRegion Region() => Layer().live_paint[^1];
        Check(studio.document.layers.Count == 1 && studio.document.live_materials.Count == 1, "Brush adds independently editable material to the selected layer");
        string id = Region().template_id;
        KiwiLiveMaterialTemplate Template() => studio.document!.live_material_for_id(id)!;
        using var coverage = Region().coverage!.GetImage();
        Check(Math.Abs(coverage.GetPixel(48, 48).A - 0.5) < 0.01 && coverage.GetPixel(0, 0).A == 0, "Stroke stores fractional alpha only where painted");
        using var original = Layer().live_paint[0].raster!.GetImage();
        Check(original.GetData().SequenceEqual(image.GetData()), "Material paint retains the original raster in the stack");
        Check(studio._undo.Count == history + 1, "Material stroke creates one undo entry");
        studio.undo();
        Check(studio.document!.live_materials.Count == 0 && Layer().live_paint.Count == 0, "Undo removes coverage and restores the raster");
        studio.redo();
        Check(Region().coverage != null, "Redo restores coverage");
        using var value = Template().material!.copy_material();
        var oldColor = value.parameters["primary"].AsColor();
        value.parameters["primary"] = Colors.Red;
        studio._material_changed(value);
        value.parameters["primary"] = Colors.Green;
        studio._material_changed(value);
        studio._commit();
        Check(studio._undo.Count == history + 2, "Multiple material previews commit as one edit");
        studio.undo();
        Check(Template().material!.parameters["primary"].AsColor() == oldColor, "Undo restores edited material parameters");
        studio.redo();
        TextureMaterialBrowser.open(studio);
        var editor = studio.GetNode<TextureMaterialBrowser>("MaterialBrowser");
        var controls = editor.fields.FindChildren("*", "Label", true, false).OfType<Label>().First(label => label.Text == "Contrast").GetParent();
        var contrast = (HSlider)controls.GetChild(1);
        Check(controls.GetChild(2) is SpinBox, "Material browser offers precise entry beside its live sliders");
        int count = studio._undo.Count;
        contrast.EmitSignal(Slider.SignalName.DragStarted);
        contrast.Value = 1.2;
        contrast.Value = 1.4;
        Check(studio._undo.Count == count, "Slider previews add no undo entries while dragging");
        contrast.EmitSignal(Slider.SignalName.DragEnded, true);
        Check(studio._undo.Count == count + 1, "Slider release commits one action");
        studio.undo();
        Check(Mathf.IsEqualApprox(editor.value!.parameters["contrast"].AsDouble(), 1), "Undo refreshes the browser material instance");
        editor.close();
        await Draw(2);
        using var current = Template().material!.copy_material();
        current.coverage = Region().coverage;
        var size = new Vector2I(96, 96);
        using var painted = await preview(current, size);
        Check(painted.GetPixel(48, 48).G > 0 && painted.GetPixel(0, 0).A == 0, "Material preview uses editable coverage");
        current.secondary = NaturalMaterialCatalog.create("geometry/checkerboard");
        current.mix_amount = 1;
        using var mixed = await preview(current, size);
        Check(!mixed.GetData().SequenceEqual(painted.GetData()), "Mixer evaluates a distinct secondary material");
        studio._material_changed(current);
        studio._commit();
        Check(ResourceSaver.Save(studio.document, path) == Error.Ok, "Painted material document saves");
        using var loaded = ResourceLoader.Load<KiwiImageDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        using var reloadedCoverage = loaded.layers[^1].live_paint[^1].coverage!.GetImage();
        Check(loaded.live_material_for_id(id)?.material?.secondary != null && reloadedCoverage.GetData().SequenceEqual(coverage.GetData()), "Reopen preserves coverage and mixing");
        studio.renderer.sync(studio.document);
        using var flattened = await studio.renderer.ReadFlattened();
        Check(flattened?.GetPixel(48, 48) != image.GetPixel(48, 48), "Flattened output renders editable material artwork");
        Layer().dimensions = new Vector2(192, 96);
        using var mask = Image.CreateEmpty(192, 96, false, Image.Format.Rgba8);
        mask.FillRect(new Rect2I(0, 0, 48, 96), new Color(1, 1, 1, 0.5f));
        studio.document!.pixel_selection = ImageTexture.CreateFromImage(mask);
        studio.document.pixel_selection_owner = Layer().id;
        canvas.sync_pixel_selection();
        studio._set_tool("fill");
        canvas.painting_mode = "material";
        canvas.paint_selection_only = true;
        canvas.brush_opacity = 1;
        canvas.fill_threshold = 1;
        await GodotRequest.Resolve(canvas, canvas._begin_paint(new Vector2(12, 12)));
        using var bucket = Region().coverage!.GetImage();
        Check(Math.Abs(bucket.GetPixel(12, 12).A - 0.5) < 0.02, "Bucket maps fractional selection into resized layer pixels");
        await GodotRequest.Resolve(studio, studio._bake_active_material());
        Check(studio.document!.live_material_for_id(id) == null && Layer().live_paint.Count == 0, "Bake stores the material artwork as ordinary pixels");
        studio.undo();
        Check(studio.document!.live_material_for_id(id) != null && Layer().live_paint.Count > 0, "Bake is undoable");
    }

    private void MaterialBrushApplications()
    {
        using var engine = new ImageRepairEngine();
        using var source = Image.CreateEmpty(32, 32, false, Image.Format.Rgba8);
        source.Fill(Colors.Red);
        using var original = Image.CreateEmpty(64, 64, false, Image.Format.Rgba8);
        original.Fill(Colors.Blue);
        var settings = new Settings { ["size"] = 24.0, ["hardness"] = 1.0, ["strength"] = 1.0, ["opacity"] = 1.0,
            ["application"] = "stamp", ["sample_mode"] = "current", ["selection_only"] = false, ["seed"] = 17 };
        var job = new Settings
        {
            ["generation"] = 0, ["kind"] = "pattern_fill", ["original"] = original, ["sample"] = source, ["settings"] = settings,
            ["area"] = new Rect2I(0, 0, 64, 64), ["source_area"] = new Rect2I(0, 0, 32, 32), ["source_anchor"] = Vector2.Zero,
            ["destination_anchor"] = Vector2.Zero, ["points"] = new[] { new Vector2(32, 32) }, ["fill"] = false
        };
        using var stamp = engine._work(job)["image"].As<Image>();
        Check(stamp.GetPixel(32, 32).R > 0.95 && stamp.GetPixel(0, 0).B > 0.95, "Stamp affects only its footprint");
        settings["application"] = "scatter";
        settings["jitter"] = 0.5;
        using var scattered = engine._work(job)["image"].As<Image>();
        using var repeat = engine._work(job)["image"].As<Image>();
        Check(!scattered.GetData().SequenceEqual(stamp.GetData()) && scattered.GetData().SequenceEqual(repeat.GetData()), "Scatter varies position reproducibly");
        foreach (int size in new[] { 64, 256, 1024 })
        {
            using var blank = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
            var benchmark = job.Duplicate();
            benchmark["original"] = blank;
            benchmark["prior_coverage"] = blank;
            benchmark["editable_texture"] = true;
            benchmark["area"] = new Rect2I(Vector2I.Zero, blank.GetSize());
            benchmark["points"] = new[] { Vector2.One * size * 0.5f };
            var brush = settings.Duplicate();
            brush["application"] = "continuous";
            brush["size"] = (double)size;
            brush["opacity"] = 0.5;
            benchmark["settings"] = brush;
            ulong started = Time.GetTicksUsec();
            using var mask = engine._work(benchmark)["coverage"].As<Image>();
            Check(Math.Abs(mask.GetPixel(size / 2, size / 2).A - 0.5) < 0.01, $"{size}px material brush preserves opacity ({(Time.GetTicksUsec() - started) / 1000.0:F1} ms)");
        }
    }
}
