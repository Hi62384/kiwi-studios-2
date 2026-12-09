using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ActorPickerTest : Node
{
    private ActorTimelineEditor _editor = null!;
    private ActorRegistry Registry => _editor.registry;
    private ActorObjectDefinition ObjectType(string name) => Registry.get_object_definition(name)!;
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 2)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Until(Func<bool> pending, string message)
    {
        ulong deadline = Time.GetTicksMsec() + 20000;
        while (pending() && Time.GetTicksMsec() < deadline) await Frames(1);
        if (pending()) throw new TimeoutException(message);
    }

    private static bool HasPath(TreeItem? item, string suffix)
    {
        while (item != null)
        {
            if (item.GetMetadata(0).AsString().EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || HasPath(item.GetFirstChild(), suffix))
                return true;
            item = item.GetNext();
        }
        return false;
    }

    private async Task Catalog(string sourcePath)
    {
        var definitions = Registry.get_definitions();
        Check(new[] { "environment_asset", "global_fog", "powder", "fluid", "skeleton_rig", "transform_image_2d" }.All(type => Registry.get_definition(type) != null),
            "Catalog includes environment, fog, fluid, powder, rig and transformation actors");
        Check(ObjectType("shader_material").base_type == new StringName("material") && Registry.object_definitions_for("material").Count == 3,
            "Material slots offer all three compatible object types");
        Check(ObjectType("noise_image").base_type == new StringName("image") && Registry.object_definitions_for("image").Count == 2,
            "Image slots offer Image and Noise Image");
        string path = $"user://catalog_{ActorData.new_id()}.tres";
        var asset = BasicActors.catalog();
        Check(asset.ResourcePath.EndsWith("basic_actor_catalog.tres"), "Actor types load from a saveable catalog");
        try
        {
            using var copy = (ActorCatalog)asset.Duplicate(true);
            Check(ResourceSaver.Save(copy, path) == Error.Ok, "Actor catalog saves as a resource");
            using var loaded = ResourceLoader.Load<ActorCatalog>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.definitions.Count == asset.definitions.Count, "Resource load restores all authored catalog definitions");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        using var pixels = Image.CreateEmpty(4, 3, false, Image.Format.Rgba8);
        pixels.Fill(new Color(0.2f, 0.8f, 0.6f, 0.75f));
        Check(pixels.SavePng(sourcePath) == Error.Ok && ActorProperty.image_ratio_scale(sourcePath).IsEqualApprox(new Vector3(1, 0.75f, 1)),
            "Landscape file produces bounded aspect-ratio scale");
        var icons = new HashSet<string>();
        for (int index = 0; index < definitions.Count; index++)
        {
            var definition = definitions[index];
            Check(definition.icon != null && icons.Add(definition.icon.ResourcePath), $"Catalog icon is unique ({definition.display_name})");
            Check(definition.properties.All(property => property.options.GetValueOrDefault("inspector_hidden", false).AsBool() ||
                property.options.GetValueOrDefault("group", "").AsString().Length > 0),
                $"Visible properties have inspector categories ({definition.display_name})");
            var initial = new Settings();
            string type = definition.type_id.ToString();
            if (type == "image_3d")
            {
                var image = ObjectType("image").create_object();
                image.set_value("source", sourcePath);
                initial[new StringName("image_path")] = ActorObjectReference.from_object(image);
            }
            var actor = definition.create_actor(initial);
            var runtime = definition.create_runtime(actor) ?? throw new InvalidOperationException($"No runtime for {type}.");
            AddChild(runtime);
            using var clip = ActorClip.create(actor);
            runtime.evaluate_clip(clip, 1);
            Check(runtime.active, $"Catalog runtime starts ({definition.display_name})");
            if (type == "image_3d") CheckImageRuntime(definition, actor, runtime, clip, sourcePath);
            runtime.Free();
            if (type is "audio" or "video" or "video_2d") continue;
            if (type is "image_3d" or "image_2d" or "transform_image_2d")
                _editor.model.create_actor(definition, 0, initial);
            else _editor.actor_picker!.choose(index);
            await Frames(1);
            var selected = _editor.model.selected_actor()!;
            Check(selected.type_id == definition.type_id, $"Picker creates the correct actor ({definition.display_name})");
            if (type == "image_3d")
            {
                var image = definition.find_property("image_path")!;
                Check(image.options["prompt_on_create"].AsBool() && selected.get_value("material").VariantType == Variant.Type.Nil,
                    "Image creation requests a file and initializes an empty Material slot");
                Check(selected.get_value("image_path").As<ActorObjectReference>().embedded!.get_value("source").AsString() == sourcePath,
                    "Creation preserves the selected file on the new actor");
                var materialType = ObjectType("material");
                var material = materialType.create_object();
                selected.set_value("material", ActorObjectReference.from_object(material));
                _editor.model.edit_object_property(selected, material, materialType, "tint", Colors.Blue);
                Check(material.get_value("tint").AsColor() == Colors.Blue, "Nested material properties can be edited");
                _editor.undo();
                Check(material.get_value("tint").AsColor() == Colors.White, "Nested material edit is undoable");
            }
            _editor.undo();
            Check(_editor.model.clips.Count == 0, $"Creation can be undone ({definition.display_name})");
        }
        var picker = _editor.actor_picker!;
        picker.search!.Text = "basic shape";
        picker.rebuild();
        Check(picker._matches.Count == 2 && definitions[picker._matches[0]].type_id == new StringName("basic_shape"),
            "Search includes 2D and 3D shapes");
        Check(picker.cards!.FindChild("Actor_basic_shape", true, false)?.FindChildren("*", "TextureRect", true, false).Count == 1,
            "Actor card displays its icon");
        picker.category = "Lighting";
        picker.search.Text = "";
        picker.rebuild();
        var lighting = picker._matches.Select(i => definitions[i].type_id.ToString()).ToHashSet();
        Check(new[] { "global_fog", "light_3d", "directional_light", "world_environment", "fog_volume", "reflection_probe" }.All(lighting.Contains),
            "Category filters reveal the lighting actor family");
        picker.search.Text = "no-such-actor";
        picker.rebuild();
        Check(picker._matches.Count == 0, "Empty search has no matches");
    }

    private void CheckImageRuntime(ActorDefinition definition, ActorData actor, ActorRuntime runtime, ActorClip clip, string source)
    {
        var mesh = (MeshInstance3D)runtime.GetChild(0);
        var materialSlot = definition.find_property("material")!;
        Check(definition.find_property("color") == null && (int)materialSlot.file_resource_mode() == 2 &&
            actor.get_value("material").VariantType == Variant.Type.Nil, "Image actor uses an editable Material resource");
        var material = ObjectType("material").create_object();
        actor.set_value("material", ActorObjectReference.from_object(material));
        var aspect = new Vector3(1, 0.75f, 1);
        Check(actor.get_value("scale").AsVector3() == aspect && definition.find_property("scale")!.create_default_for_actor(actor).AsVector3() == aspect,
            "Image scale and Reset both use the source aspect ratio");
        Check(mesh.Mesh is QuadMesh { Size: var size } && size == Vector2.One && mesh.Layers == 1 &&
            mesh.MaterialOverride is StandardMaterial3D { AlbedoTexture: not null }, "Image loads and renders a one-meter quad in the main viewport");
        material.set_value("tint", Colors.Red);
        foreach (string map in new[] { "normal_map", "roughness_map", "metallic_map", "specular_map", "emission_map" })
            material.set_value(map, source);
        material.set_value("normal_strength", 2.5);
        material.set_value("uv_scale", new Vector2(2, 3));
        material.set_value("uv_offset", new Vector2(0.25f, 0.5f));
        material.set_value("emission_enabled", true);
        material.set_value("emission_operator", 1);
        runtime.evaluate_clip(clip, 1);
        var live = (StandardMaterial3D)mesh.MaterialOverride!;
        Check(live.AlbedoColor == Colors.Red && live.NormalEnabled && live.NormalTexture != null && live.NormalScale == 2.5f,
            "Image runtime applies tint and normal map");
        Check(live.Uv1Scale == new Vector3(2, 3, 1) && live.Uv1Offset == new Vector3(0.25f, 0.5f, 0), "Image runtime applies texture mapping");
        Check(live.RoughnessTexture != null && live.MetallicTexture != null && live.HasMeta("specular_texture"), "Image runtime retains roughness, metallic and specular maps");
        Check(live.EmissionTexture != null && (int)live.EmissionOperator == 1 && live.ShadingMode == BaseMaterial3D.ShadingModeEnum.PerPixel,
            "Image material applies emission and keeps normal lighting");
        material.set_value("metallic", 1.75);
        material.set_value("roughness", -0.5);
        runtime.evaluate_clip(clip, 1);
        Check(live.Metallic == 1.75f && live.Roughness == -0.5f, "Runtime preserves values outside UI slider limits");
    }

    private async Task Browser(string image, string material, string noise, string outside)
    {
        var imageSlot = ObjectType("image").find_property("source")!;
        var extensions = imageSlot.options["extensions"].AsStringArray();
        string project = ActorProjectFilePicker.root_directory();
        Check(ActorProjectFilePicker.is_allowed_path(project, image, extensions) &&
            !ActorProjectFilePicker.is_allowed_path(project, outside, extensions), "File picker stays inside the project and matches the extension filter");
        Check(ActorProjectFilePicker.is_allowed_path(project, ProjectSettings.GlobalizePath("res://project.godot"), Array.Empty<string>()),
            "An empty extension filter supports any project file");
        async Task<ActorProjectFilePicker> Scan(ActorProperty property)
        {
            var browser = new ActorProjectFilePicker();
            AddChild(browser);
            browser._build(property, "Choose test asset");
            await Until(() => !browser._scan_ready, "Asset scan did not finish.");
            return browser;
        }
        var picker = await Scan(imageSlot);
        Check(HasPath(picker.folders!.GetRoot(), "Image3D.svg"), "Folder tree contains matching image media");
        var files = picker.files!;
        Check(Enumerable.Range(0, files.ItemCount).Where(i => !files.IsItemDisabled(i)).All(i =>
            extensions.Contains(files.GetItemMetadata(i).AsString().GetExtension().ToLowerInvariant())), "Image grid contains only supported types");
        picker.search!.Text = "Image3D";
        picker._refresh_files();
        await Frames();
        Check(files.SizeFlagsHorizontal == Control.SizeFlags.ExpandFill && files.ItemCount == 1 && files.GetItemMetadata(0).AsString().EndsWith("Image3D.svg"),
            "Search shows the exact image and its grid fills browser width");
        await Until(() => files.GetItemIcon(0) == FileOperations.file_colored_texture(), "Image thumbnail was not generated.");
        Check(files.GetItemIcon(0) != null, "Image picker generates a thumbnail");
        picker.QueueFree();
        var save = new ActorProjectResourceSaveDialog();
        AddChild(save);
        save._build("Save Material", "New Material", "tres");
        Check(save.filename!.Text == "New Material" && save.embedded_toggle!.Visible && save.folders!.GetSelected() != null &&
            save.selected_directory == save.project_root, "Save As opens at the project root with a suggested filename and Embed option");
        Check(!save.save_button!.Disabled && FileOperations.is_path_inside(save.project_root, save._target_path()) &&
            HasPath(save.folders!.GetRoot(), material.GetFile()), "Save destination is in-project and shows existing resources");
        save.filename.Text = material.GetFile().GetBaseName();
        save._validate();
        Check(save.save_button.Disabled && save.status!.Text.Contains("already exists"), "Save As disables duplicate filenames");
        save.embedded_toggle!.ButtonPressed = true;
        save._validate();
        Check(!save.save_button.Disabled && save.save_button.Text == "Use embedded" && save.destination!.Text.Contains("inside this actor"),
            "Embed bypasses filename checks and describes its destination");
        var result = new Settings();
        save.finished += value => result = value;
        save._save();
        Check(result["embedded"].AsBool() && result["path"].AsString().Length == 0, "Embed returns without a filesystem path");
        if (IsInstanceValid(save) && !save.IsQueuedForDeletion()) save.QueueFree();

        var drag = new ProjectFileDragButton { drag_paths_provider = Callable.From(() => new[] { material }) };
        AddChild(drag);
        var payload = drag._GetDragData(Vector2.Zero).AsGodotDictionary();
        Check(payload["type"].AsString() == "project_files" && payload["path"].AsString() == material, "Filesystem drag publishes a reusable path payload");
        drag.QueueFree();
        var property = Registry.get_definition("image_3d")!.find_property("image_path")!;
        var filter = new ActorInspector();
        ActorProperty imageFilter;
        try { imageFilter = filter._object_picker_property(property); }
        finally { filter.Free(); }
        var mixed = await Scan(imageFilter);
        Check(HasPath(mixed.folders!.GetRoot(), "Image3D.svg") && HasPath(mixed.folders.GetRoot(), noise.GetFile()) &&
            !HasPath(mixed.folders.GetRoot(), material.GetFile()), "Image slot picker includes procedural files and excludes unrelated resources");
        mixed.QueueFree();
    }

    private async Task ResourceSlots(string image, string material)
    {
        using var timeline = new ActorTimeline();
        var definition = Registry.get_definition("image_3d")!;
        var original = ObjectType("image").create_object();
        original.set_value("source", "C:/missing.png");
        timeline.create_actor(definition, 0, new Settings { [new StringName("image_path")] = ActorObjectReference.from_object(original) });
        var actor = timeline.selected_actor()!;
        var materialType = ObjectType("material");
        var legacy = new ActorObjectData { type_id = "material", values = new Settings { [new StringName("tint")] = Colors.White } };
        var roughness = materialType.find_property("roughness")!;
        Check(materialType.value_for(legacy, roughness).AsDouble() == roughness.create_default().AsDouble() &&
            roughness.options["min"].AsDouble() == 0 && roughness.options["max"].AsDouble() == 1, "Old Material resources resolve ranged schema defaults");
        Check(!materialType.find_property("unshaded")!.create_default().AsBool() &&
            new[] { "normal_map", "normal_strength", "uv_scale", "uv_offset", "uv_triplanar", "uv_world_triplanar", "albedo_map", "roughness_map", "metallic_map", "specular_map", "emission_map" }
                .All(name => materialType.find_property(name) != null), "Material schema exposes supported texture maps and transformation properties");
        actor.set_value("material", ActorObjectReference.from_object(legacy));
        var inspector = new ActorInspector();
        AddChild(inspector);
        try
        {
            inspector.setup(timeline, Registry, new ActorInspectorState());
            T Find<T>(string name) where T : Node => (T)inspector.FindChild(name, true, false);
            ActorResourceSlot Slot(string name) => Find<ActorResourceSlot>(name + "_resource");
            PopupMenu Menu(string name) => (PopupMenu)Slot(name).GetChild(0);
            bool Action(string name, int id, string label) => Menu(name).GetItemText(Menu(name).GetItemIndex(id)) == label;
            bool ImageMenu(string name) => Action(name, 100, "New Image") && Action(name, 101, "New Noise Image");
            ActorObjectReference Reference(string key) => actor.get_value(key).As<ActorObjectReference>();
            Settings Drag(string path) => new() { ["type"] = "project_files", ["paths"] = new[] { path } };
            var imageDrag = Drag(image);
            var materialDrag = Drag(material);
            Check(Slot("material").Text.Contains("Material") && !Slot("material").Text.Contains("Embedded"), "Material uses a generic resource slot label");
            Check(ImageMenu("image_path"), "Image slot can create both image types");
            Check(Slot("image_path")._CanDropData(Vector2.Zero, imageDrag) && !Slot("image_path")._CanDropData(Vector2.Zero, materialDrag),
                "Image slot accepts only compatible drags");
            Slot("image_path")._DropData(Vector2.Zero, imageDrag);
            Check(Reference("image_path").object_type == new StringName("image") && Reference("image_path").embedded!.get_value("source").AsString() == image,
                "Dragging a raw image wraps it as an editable Image object");
            timeline.undo();
            Check(Reference("image_path").embedded!.get_value("source").AsString() == "C:/missing.png", "Image file assignment is undoable");
            inspector._rebuild_selected();
            Check(Find<Control>("ImageObjectPreview") != null && Find<Node>("source_file") == null && Find<Node>("EmptyImageChooser") == null,
                "File-backed image expansion shows preview without duplicate source controls");
            Menu("image_path").EmitSignal(PopupMenu.SignalName.IdPressed, 101);
            Check(Reference("image_path").object_type == new StringName("noise_image"), "Image slot accepts a procedural image subtype");
            inspector._rebuild_selected();
            Check(Find<TextureRect>("ImagePreviewTexture") != null, "Noise appears in the live image inspector preview");
            var noise = Reference("image_path").embedded!;
            using var generated = ActorImageGenerator.image_for_object(noise);
            Check(generated?.GetSize() == new Vector2I(256, 256) && ObjectType("noise_image").find_property("as_normal_map") != null,
                "Noise image generates its requested resolution and can display normals");
            noise.set_value("as_normal_map", true);
            using var normal = ActorImageGenerator.image_for_object(noise);
            Check(normal?.GetPixel(128, 128).B > 0.5 && normal.GetPixel(128, 128) != generated!.GetPixel(128, 128), "Noise normal mode renders height as a normal map");
            timeline.undo();
            inspector._rebuild_selected();
            Check(Slot("material")._CanDropData(Vector2.Zero, materialDrag) && !Slot("material")._CanDropData(Vector2.Zero, imageDrag), "Material slot filters drags by resource type");
            Slot("material")._DropData(Vector2.Zero, materialDrag);
            Check(Reference("material").source == ActorObjectReference.Source.ASSET && Reference("material").asset_id == material, "Material drop keeps an editable asset reference");
            timeline.undo();
            Check(Reference("material").source == ActorObjectReference.Source.EMBEDDED, "Undo restores embedded material");
            inspector._rebuild_selected();
            var slot = Slot("material");
            var row = slot.GetParent();
            var panel = (VBoxContainer)row.GetParent().GetChild(row.GetIndex() + 1);
            Check(panel.Visible && panel.FindChildren("*", "PanelContainer", true, false).Count > 0, "Expanded material groups show their properties");
            var slider = Find<HSlider>("roughness_slider");
            var input = Find<DragNumber>("roughness_value");
            var edited = Reference("material").embedded!;
            Check(slider.MinValue == 0 && slider.MaxValue == 1 && input.AllowGreater && input.AllowLesser, "Slider is bounded while numeric entry remains unrestricted");
            slider.EmitSignal(Slider.SignalName.DragStarted);
            slider.Value = 0.35;
            Check(Math.Abs(edited.get_value("roughness").AsDouble() - 0.35) < 0.0001, "Slider previews live");
            slider.EmitSignal(Slider.SignalName.DragEnded, true);
            timeline.undo();
            Check(edited.get_value("roughness").AsDouble() == 1, "One undo restores complete slider gesture");
            input.Value = 1.75;
            Check(edited.get_value("roughness").AsDouble() == 1.75 && slider.Value == 1, "Text entry can exceed the slider maximum");
            timeline.undo();
            input.EmitSignal(DragNumber.SignalName.interaction_started);
            input.SetValueNoSignal(-0.5);
            input.EmitSignal(DragNumber.SignalName.preview_changed, -0.5);
            Check(edited.get_value("roughness").AsDouble() == -0.5 && slider.Value == 0, "Dragged value can exceed the lower bound");
            input.EmitSignal(DragNumber.SignalName.drag_committed, -0.5);
            timeline.undo();
            Check(ImageMenu("normal_map") && ImageMenu("albedo_map"), "Material map slots support ordinary and procedural images");
            Menu("normal_map").EmitSignal(PopupMenu.SignalName.IdPressed, 101);
            Check(edited.get_value("normal_map").As<ActorObjectReference>().object_type == new StringName("noise_image"), "Normal map can use generated noise");
            timeline.undo();
            Check(Find<DragNumber>("uv_scale_0") != null && Find<DragNumber>("uv_offset_1") != null && Find<CheckButton>("uv_triplanar") != null &&
                Find<CheckButton>("uv_world_triplanar") != null, "Material exposes UV inputs");
            var emission = Find<OptionButton>("emission_operator_choice");
            Check(emission.ItemCount == 2 && emission.GetItemText(0) == "Add" && emission.GetItemText(1) == "Multiply", "Emission offers Add and Multiply");
            var category = Find<Button>("Category_Resource_material_Normal Map");
            Check(category.ButtonPressed, "Material categories start expanded");
            category.ButtonPressed = false;
            Check(!((Control)category.GetParent().GetChild(1)).Visible && !inspector.ui_state!.category_expanded(actor.id, "Resource:material:Normal Map"),
                "Collapsing a group saves its state");
            Check(panel.FindChildren("*", "Button", true, false).OfType<Button>().All(button => button.Text is not ("Make Unique" or "Save As…")),
                "Save and duplicate actions live in the resource menu");
            slot.ButtonPressed = false;
            Check(!panel.Visible, "Resource slot collapses nested fields");
            slot.ButtonPressed = true;
            Check(panel.Visible && Action("material", 100, "New Material") && Action("material", 101, "New Natural Material") &&
                Action("material", 102, "New ShaderMaterial") && Action("material", 1, "Load from project…") && Action("material", 2, "Make Unique") &&
                Action("material", 3, "Save As…") && Action("material", 4, "Clear"), "Expanded resource menu preserves creation and file actions");
            var materialProperty = definition.find_property("material")!;
            Check(materialProperty.accepts(default), "Editable resource slot accepts an empty value");
            timeline.edit_property(actor, definition, "material", default);
            Check(actor.get_value("material").VariantType == Variant.Type.Nil, "Clearing slot removes the material");
            timeline.undo();
            Check(Reference("material") != null, "Undo restores the cleared material");
        }
        finally
        {
            timeline.ReleaseHistory();
            inspector.QueueFree();
            await Frames();
        }
    }

    private async void Run()
    {
        _editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
        AddChild(_editor);
        string id = ActorData.new_id();
        string outside = $"user://actor_picker_{id}.png";
        string material = ProjectSettings.GlobalizePath($"res://actor_picker_material_{id}.tres");
        string noise = ProjectSettings.GlobalizePath($"res://actor_picker_noise_{id}.tres");
        string image = ProjectSettings.GlobalizePath("res://resources/Images/ActorIcons/Image3D.svg");
        try
        {
            await Frames();
            await Catalog(outside);
            Check(ResourceSaver.Save(ObjectType("material").create_object(), material) == Error.Ok &&
                ResourceSaver.Save(ObjectType("noise_image").create_object(), noise) == Error.Ok, "Fixture creates temporary material and noise assets");
            await Browser(image, material, noise, outside);
            await ResourceSlots(image, material);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _editor.model.history.ClearHistory();
            _editor.QueueFree();
            var fog = GetViewport().GetNodeOrNull<FogEnvironmentCoordinator>("KiwiFogEnvironment");
            fog?.QueueFree();
            await Frames(8);
            ActorImageGenerator.ClearCaches();
            for (int pass = 0; pass < 3; pass++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Frames(2);
            }
            DirAccess.RemoveAbsolute(outside);
            DirAccess.RemoveAbsolute(material);
            DirAccess.RemoveAbsolute(noise);
        }
        GD.Print($"ACTOR_PICKER checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
