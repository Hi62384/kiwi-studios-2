using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;
using StringArray = Godot.Collections.Array<string>;

public partial class KiwiImageWorkspace
{
    private bool Current => IsInstanceValid(this) && IsInsideTree() && !IsQueuedForDeletion();

    private static Variant WaitFor(Task task) => GodotAsyncResult.StartVariant(Completion(task));

    private static async Task<Variant> Completion(Task task)
    {
        await task;
        return default;
    }

    private async Task<string> Pick(ActorProperty property, string title)
    {
        var dialog = ActorProjectFilePicker.open(this, property, title, false);
        Variant[] result = await ToSignal(dialog, ActorProjectFilePicker.SignalName.finished);
        return result.Length > 0 ? result[0].AsString() : "";
    }

    private async Task<Settings> PickDestination(string title, string name, string extension, string[] formats, Variant contents = default)
    {
        var dialog = ActorProjectResourceSaveDialog.open(this, title, name, extension, false, formats, contents);
        Variant[] result = await ToSignal(dialog, ActorProjectResourceSaveDialog.SignalName.finished);
        return result.Length > 0 ? result[0].AsGodotDictionary() : new Settings();
    }

    public Variant _set_tool(string id) => WaitFor(SetTool(id));

    private async Task SetTool(string id)
    {
        if (!_operations.prepare_set_tool(this, id)) return;
        while (Current && ((ImageRepairInteraction)canvas.repair_tool).active)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (Current) _operations.complete_set_tool(this, id);
    }

    public Variant _select_pixel_region(bool invert) => WaitFor(SelectRegion(invert));

    private async Task SelectRegion(bool invert)
    {
        _finish_pending();
        await PreparePixelSelection();
        if (Current) _operations.select_pixel_region(this, invert);
    }

    public Variant _set_adjustment_selection_only(bool enabled) => WaitFor(SetAdjustmentMask(enabled));

    private async Task SetAdjustmentMask(bool enabled)
    {
        var request = _operations.prepare_adjustment_selection(this, enabled);
        if (request.Count == 0) return;
        Texture2D? mask = enabled
            ? (await ImageSelectionFill.Capture(this, request["layer"].As<KiwiImageLayer>())).As<Texture2D>()
            : null;
        if (Current) _operations.complete_adjustment_selection(this, request, mask);
    }

    public Variant _load_noise_layer_object(KiwiImageLayer layer) =>
        WaitFor(PickLayerObject(layer, "noise_image", "Choose Noise Image"));

    public Variant _choose_text_settings(KiwiImageLayer layer) =>
        WaitFor(PickLayerObject(layer, "text_settings", "Choose Text Settings"));

    private async Task PickLayerObject(KiwiImageLayer layer, string type, string title)
    {
        var property = (ActorProperty)_operations.object_picker_property(type);
        string chosen = await Pick(property, title);
        if (Current) _operations.object_picker_result(this, layer, type, chosen);
    }

    public Variant _save_text_settings(KiwiImageLayer layer) => WaitFor(SaveTextSettings(layer));

    private async Task SaveTextSettings(KiwiImageLayer layer)
    {
        var settings = _ensure_text_settings(layer);
        var result = await PickDestination("Save Text Settings", layer.label + " Text Settings", "tres", Array.Empty<string>(), settings);
        if (Current) _operations.save_text_settings_result(this, layer, settings!, result);
    }

    public void _open_values(bool _ordered) => _open_stack_editor(true);

    public Variant _apply_effect(KiwiImageLayer layer, int index) => WaitFor(ApplyEffect(layer, index));

    private async Task ApplyEffect(KiwiImageLayer layer, int index)
    {
        var request = _operations.prepare_apply_effect(this, layer, index);
        if (request.Count == 0) return;
        var pixels = await request["baker"].As<KiwiImageRenderer>().ReadFlattened();
        if (Current) _operations.complete_apply_effect(this, request, pixels);
    }

    public Variant _choose_shader_effect() => WaitFor(ChooseShaderEffect());

    private async Task ChooseShaderEffect()
    {
        string chosen = await Pick(new ActorProperty
        {
            options = new Settings { ["extensions"] = new[] { "gdshader" }, ["file_picker"] = true }
        }, "Choose a canvas shader");
        if (Current) _operations.choose_shader_effect_result(this, chosen);
    }

    public Variant _render_layers(StringArray ids) => GodotAsyncResult.Start(RenderLayers((GArray)ids));

    private async Task<Image?> RenderLayers(GArray ids)
    {
        _operations.prepare_render_layers(this, ids);
        try { return await renderer.ReadFlattened(); }
        finally { if (Current) _operations.restore_render_layers(this); }
    }

    public Variant merge_selected() => WaitFor(MergeSelected());

    private async Task MergeSelected()
    {
        var request = _operations.prepare_merge(this);
        if (request.Count == 0) return;
        var bitmap = await RenderLayers(request["ids"].AsGodotArray());
        if (Current) _operations.complete_merge(this, request, bitmap);
    }

    public Variant rasterize_selected() => WaitFor(RasterizeSelected());

    private async Task RasterizeSelected()
    {
        var request = _operations.prepare_rasterize(this);
        if (request.Count == 0) return;
        foreach (var value in request["targets"].AsGodotArray())
        {
            var layer = value.As<KiwiImageLayer>();
            var bitmap = await RenderLayers(new GArray { layer.id });
            if (!Current) return;
            _operations.collect_rasterized(this, request, layer, bitmap);
        }
        _operations.complete_rasterize(this, request);
    }

    public Variant _apply_crop(Rect2 bounds) => _apply_crop(bounds, Array.Empty<Vector2>());
    public Variant _apply_crop(Rect2 bounds, Vector2[] polygon) => WaitFor(ApplyCrop(bounds, polygon));

    private async Task ApplyCrop(Rect2 bounds, Vector2[] polygon)
    {
        var request = _operations.prepare_crop(this, bounds, polygon);
        if (request.Count == 0) return;
        var combined = await RenderLayers(request["ids"].AsGodotArray());
        if (!Current || !_operations.collect_crop_image(this, request, combined)) return;

        if (request["action"].AsInt32() != 1)
        {
            foreach (var value in request["roots"].AsGodotArray())
            {
                var layer = value.As<KiwiImageLayer>();
                var bitmap = await RenderLayers(new GArray { layer.id });
                if (!Current) return;
                _operations.collect_crop_replacement(this, request, layer, bitmap);
            }
        }
        _operations.complete_crop(this, request);
    }

    public Variant selection_to_layer() => WaitFor(SelectionToLayer());

    private async Task SelectionToLayer()
    {
        if (canvas.selection == null) return;
        var bitmap = await renderer.ReadFlattened();
        if (Current) _operations.complete_selection_to_layer(this, bitmap);
    }

    public Variant _prepare_pixel_selection() => WaitFor(PreparePixelSelection());

    private async Task PreparePixelSelection()
    {
        var request = _operations.prepare_pixel_source(this);
        if (request.Count == 0) return;
        var pixels = await request["renderer"].As<KiwiImageRenderer>().ReadFlattened();
        if (Current) _operations.complete_pixel_source(this, request, pixels);
    }

    public Variant _apply_pixel_selection(string action) => WaitFor(ApplyPixelSelection(action));

    private async Task ApplyPixelSelection(string action)
    {
        var request = _operations.prepare_pixel_action(this, action);
        if (request.Count == 0) return;
        Texture2D? mask = request["local_mask"].AsBool()
            ? (await ImageSelectionFill.Capture(this, request["layer"].As<KiwiImageLayer>())).As<Texture2D>()
            : null;
        if (Current) _operations.complete_pixel_action(this, request, mask);
    }

    private static ActorProperty ImagePicker(string[] extensions) => new()
    {
        options = new Settings { ["extensions"] = extensions, ["file_picker"] = true }
    };

    public Variant _choose_image() => WaitFor(ChooseImage());

    private async Task ChooseImage()
    {
        var property = ImagePicker(IMAGE_EXTENSIONS.Concat(new[] { "tres", "res" }).ToArray());
        property.options["native_resource_types"] = new[] { "KiwiImageDocument" };
        string chosen = await Pick(property, "Open image or Image Studio document");
        if (Current) _operations.choose_image_result(this, chosen);
    }

    public Variant _choose_import() => WaitFor(ChooseImport());

    private async Task ChooseImport()
    {
        string chosen = await Pick(ImagePicker(IMAGE_EXTENSIONS), "Add an image layer");
        if (Current) _operations.choose_import_result(this, chosen);
    }

    public Variant _replace_image() => WaitFor(ReplaceImage());

    private async Task ReplaceImage()
    {
        var layer = _main_layer();
        if (layer == null) return;
        string chosen = await Pick(ImagePicker(IMAGE_EXTENSIONS), "Replace layer image");
        if (Current) _operations.replace_image_result(this, layer, chosen);
    }

    public Variant save() => WaitFor(SaveTargets(true, true));

    public Variant save_image() => WaitFor(document!.output_path.Length == 0 && (source.VariantType != Variant.Type.Object || source.AsGodotObject() is not ImageTexture)
        ? SaveAs() : SaveTargets(true, false));

    public Variant save_project() => WaitFor(document_path.Length == 0
        ? SaveProjectAs() : SaveTargets(false, true));

    public Variant save_project_as() => WaitFor(SaveProjectAs());

    public Resource _save_project_snapshot()
    {
        _finish_pending();
        return document!.snapshot();
    }

    public Resource _save_image_snapshot() => document!.snapshot();

    private async Task SaveProjectAs()
    {
        var result = await PickDestination("Save image project", "Image Project", "tres", Array.Empty<string>(), new Callable(this, nameof(_save_project_snapshot)));
        if (Current && _operations.save_project_as_result(this, result))
            await SaveTargets(false, true);
    }

    public Variant _wait_for_repair() => WaitFor(WaitForRepair());

    private async Task WaitForRepair()
    {
        _operations.prepare_wait_for_repair(this);
        while (Current && _operations.repair_pending(this))
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public Variant _save_targets(bool write_image, bool write_project) => WaitFor(SaveTargets(write_image, write_project));

    private async Task SaveTargets(bool writeImage, bool writeProject)
    {
        if (_busy) return;
        await WaitForRepair();
        if (!Current || _busy) return;

        var request = _operations.prepare_save_targets(this, writeImage, writeProject);
        if (request["choose_image"].AsBool())
        {
            await SaveAs();
            return;
        }

        if (request["flattened"].AsGodotObject() == null)
        {
            var flattened = await renderer.ReadFlattened();
            if (!Current) return;
            _operations.save_rendered(this, request, flattened);
        }

        if (!_operations.start_save_job(this, request)) return;
        var tree = GetTree();
        while (!_operations.save_job_completed(request))
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (Current) _operations.complete_save_job(this, request);
        else WorkerThreadPool.WaitForTaskCompletion(request["job"].AsInt64());
    }

    public Variant save_as() => WaitFor(SaveAs());

    private async Task SaveAs()
    {
        _finish_pending();
        var result = await PickDestination("Save image as", path.Length > 0 ? path.GetFile().GetBaseName() : "Untitled Image", "png", SAVE_FORMATS, new Callable(this, nameof(_save_image_snapshot)));
        if (Current && _operations.save_as_result(this, result))
            await SaveTargets(true, false);
    }

    public Variant _export_to(string destination) => WaitFor(ExportTo(destination));

    private async Task ExportTo(string destination)
    {
        await WaitForRepair();
        if (!Current) return;
        _finish_pending();
        renderer.sync(document!);
        var bitmap = await renderer.ReadFlattened();
        if (Current) _operations.complete_image_export(this, destination, bitmap);
    }

    public Variant _smart_select(string kind) => _smart_select(kind, Colors.Transparent, .12);
    public Variant _smart_select(string kind, Color reference) => _smart_select(kind, reference, .12);
    public Variant _smart_select(string kind, Color reference, double threshold) => WaitFor(SmartSelect(kind, reference, threshold));

    private async Task SmartSelect(string kind, Color reference, double threshold)
    {
        await PreparePixelSelection();
        if (Current) _operations.smart_select(this, kind, reference, threshold);
    }

    public void _effects_panel()
    {
        _set_tool("effects");
        _open_stack_editor(false);
    }

    public void _toggle_effects_panel() => _set_tool("effects");

    public Variant _quick_export(Vector2I size, string suffix, string format) => WaitFor(QuickExport(size, suffix, format));

    private async Task QuickExport(Vector2I size, string suffix, string format)
    {
        string destination = document!.output_path;
        if (destination.Length == 0)
        {
            var result = await PickDestination("Quick export Ã‚Â· " + suffix, "Image-" + suffix, format, SAVE_FORMATS);
            if (!Current || result.GetValueOrDefault("cancelled", true).AsBool()) return;
            destination = result["path"].AsString();
        }
        var bitmap = await renderer.ReadFlattened();
        if (Current) _operations.complete_quick_export(this, bitmap, size, destination, suffix, format);
    }

    public Variant _export_selected_layer() => WaitFor(ExportSelectedLayer());

    private async Task ExportSelectedLayer()
    {
        await WaitForRepair();
        if (!Current || _main_layer() is not { } layer) return;
        var bitmap = await RenderLayers(new GArray { layer.id });
        if (!Current || bitmap == null) return;
        var result = await PickDestination("Export selected layer", layer.label, "png", SAVE_FORMATS);
        if (Current && !result.GetValueOrDefault("cancelled", true).AsBool())
            _write_bitmap(bitmap, result["path"].AsString());
    }

    public Variant _export_layers() => WaitFor(ExportLayers());

    private async Task ExportLayers()
    {
        await WaitForRepair();
        if (!Current) return;
        var result = await PickDestination("Choose layer export folder", "Layers", "png", new[] { "png" });
        if (!Current || result.GetValueOrDefault("cancelled", true).AsBool()) return;
        string folder = result["path"].AsString().GetBaseDir();
        foreach (var layer in document!.children(""))
        {
            var bitmap = await RenderLayers(new GArray { layer.id });
            if (!Current) return;
            _operations.write_layer_export(this, bitmap, folder, layer.label);
        }
        status.Text = "Exported top-level layers";
    }

    public Variant _render_material_thumbnails() => WaitFor(RenderMaterialThumbnails());

    private async Task RenderMaterialThumbnails()
    {
        while (Current)
        {
            var request = _operations.next_material_thumbnail(this);
            if (request.Count == 0) return;
            using var bitmap = _material_thumbnail_cache.ContainsKey(request["key"]) ? null
                : await TextureMaterialRenderer.ReadPreview(this, request["material"].As<Resource>(),
                    new Vector2I(64, 40), Vector2.Zero, Transform2D.Identity, null, new Rect2(0, 0, 1, 1));
            if (Current) _operations.complete_material_thumbnail(this, request, bitmap);
        }
    }

    public Variant _bake_active_material() => WaitFor(BakeActiveMaterial());

    private async Task BakeActiveMaterial()
    {
        var request = _operations.prepare_material_bake(this);
        if (request.Count == 0) return;
        bool success = await renderer.BakeLiveMaterial(request["id"].AsString());
        if (Current) _operations.complete_material_bake(this, request, success);
    }

    public void _invoke_action(Variant action) => EngineVariantDispatch.InvokeCallable(action, new GArray());
    public void _invoke_value(Variant setter, Variant value) => EngineVariantDispatch.InvokeCallable(setter, new GArray { value });
    public void _connect_button(Button button, Variant action) => EngineVariantDispatch.Call(button, "connect", new GArray { "pressed", action });
    public void _connect_menu(PopupMenu popup, GArray items) =>
        popup.IdPressed += index => _invoke_action(items[(int)index].AsGodotArray()[1]);

    public Button _new_preset_button(string kind, string id) => new ImagePresetButton { studio = this, kind = kind, preset_id = id };

    public void _save_super_clipboard()
    {
        _finish_pending();
        var service = KiwiSuperClipboardService.active();
        if (IsInstanceValid(service)) service.Call("quick_save", document!.snapshot(), title_label.Text, "default");
    }

    public void _refresh_project_files()
    {
        using var filesystem = new LocalProjectFilesystemOperations();
        filesystem.update_root_folder();
    }

    public Variant _choose_effect_texture(Settings effect, StringName key) => WaitFor(ChooseEffectTexture(effect, key));

    private async Task ChooseEffectTexture(Settings effect, StringName key)
    {
        string chosen = await Pick(ImagePicker(IMAGE_EXTENSIONS), "Choose shader texture");
        if (Current) _operations.effect_texture_result(this, effect, key, chosen);
    }
}

public partial class ImageLayersTree : Tree
{
    public KiwiImageWorkspace? studio { get; set; }

    public override Variant _GetDragData(Vector2 at)
    {
        if (studio == null || GetItemAtPosition(at) == null) return default;
        SetDragPreview(new Label { Text = $"Move {studio.canvas.selected.Count} layer(s)" });
        return new Settings { ["image_layers"] = studio.canvas.selected.Duplicate() };
    }

    public override bool _CanDropData(Vector2 at, Variant data)
    {
        DropModeFlags = (int)(DropModeFlagsEnum.Inbetween | DropModeFlagsEnum.OnItem);
        return data.VariantType == Variant.Type.Dictionary && data.AsGodotDictionary().ContainsKey("image_layers") &&
            GetItemAtPosition(at) != null;
    }

    public override void _DropData(Vector2 at, Variant data)
    {
        if (studio != null && GetItemAtPosition(at) is { } item)
            studio.reparent_layers(data.AsGodotDictionary()["image_layers"].AsGodotArray(), item.GetMetadata(0).AsString(), GetDropSectionAtPosition(at));
    }
}

internal partial class ImagePresetButton : Button
{
    public KiwiImageWorkspace? studio { get; set; }
    public string kind { get; set; } = "";
    public string preset_id { get; set; } = "";

    public override Variant _GetDragData(Vector2 at)
    {
        SetDragPreview(new Label { Text = TooltipText.Split(" \u00b7 ", 2)[0] });
        return new Settings { ["paint_preset"] = preset_id, ["kind"] = kind };
    }

    public override bool _CanDropData(Vector2 at, Variant data)
    {
        if (data.VariantType != Variant.Type.Dictionary) return false;
        var item = data.AsGodotDictionary();
        return item.GetValueOrDefault("kind", "").AsString() == kind && item.ContainsKey("paint_preset");
    }

    public override void _DropData(Vector2 at, Variant data) =>
        studio?._move_preset(kind, data.AsGodotDictionary()["paint_preset"].AsString(), preset_id);
}
