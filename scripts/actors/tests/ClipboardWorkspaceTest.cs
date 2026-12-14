using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ClipboardWorkspaceTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(int frames = 5)
    {
        for (int frame = 0; frame < frames; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task ToggleWithF8()
    {
        var root = GetTree().Root;
        using var down = new InputEventKey { Keycode = Key.F8, PhysicalKeycode = Key.F8, Pressed = true };
        using var up = new InputEventKey { Keycode = Key.F8, PhysicalKeycode = Key.F8, Pressed = false };
        root.PushInput(down, true);
        root.PushInput(up, true);
        await Settle();
    }

    private async void Run()
    {
        Node? main = null;
        ActorResourceSlot? slot = null;
        KiwiClipboardWindow? window = null;
        KiwiSuperClipboardService? service = null;
        var root = GetTree().Root;
        root.Size = new Vector2I(1600, 1000);
        root.GuiEmbedSubwindows = true;
        try
        {
            string folder = ProjectSettings.GlobalizePath($"user://clipboard_ui_{ActorData.new_id()}");
            DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
            string projectPath = folder.PathJoin(".proj/Project.tres");
            var project = Project.create("Clipboard UI verification");
            if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Fixture project save failed.");
            project.TakeOverPath(projectPath);
            StaticData.set_loaded_project(project);
            main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
            AddChild(main);
            await Settle(12);

            var tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
            var editor = (ActorTimelineEditor)tabs.timeline!;
            var inspector = editor.inspector!;
            service = KiwiSuperClipboardService.active()!;
            service.store?.close();
            var store = KiwiClipboardStore.open_store(folder.PathJoin("library"));
            service.store = store;
            int Count() => store.data["entries"].AsGodotDictionary().Count;
            var materialDefinition = editor.registry.get_object_definition("material")!;
            var material = materialDefinition.create_object();
            var definition = editor.registry.get_definition("basic_shape")!;
            var clip = editor.model.create_actor(definition, 0, new Settings
            {
                [new StringName("material")] = ActorObjectReference.from_object(material)
            })!;
            var actor = editor.model.actor_for_id(clip.actor_id)!;
            editor.model.EmitSignal("changed");
            await Settle();
            var property = definition.find_property("material")!;
            inspector._object_menu_action(6, actor, definition, property, materialDefinition, editor.registry.object_definitions_for("material"));
            await Settle();
            string id = store.data["default_slot"].AsString();
            Check(id.Length > 0 && Count() == 1, "Inspector copies the current editable material to the clipboard");
            await ToggleWithF8();
            window = (KiwiClipboardWindow)service.window!;
            Check(window.Visible, "F8 opens the embedded floating library");
            Check(window.files.ItemCount == 1 && window.tree.GetRoot() != null, "Library lists folders and saved resources");
            var drag = service.drag_payload(new[] { id });
            slot = new ActorResourceSlot
            {
                accepts_file = Callable.From<string, bool>(path => inspector._object_resource_path_allowed(path, property))
            };
            AddChild(slot);
            string dropped = "";
            slot.file_dropped += path => dropped = path;
            Check(slot._CanDropData(Vector2.Zero, drag), "Material drag uses existing inspector compatibility rules");
            slot._DropData(Vector2.Zero, drag);
            Check(dropped.Length > 0 && FileOperations.is_path_inside(folder, dropped), "Drag materializes a project-local resource");
            using var image = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            image.Fill(Colors.Coral);
            string imagePath = folder.PathJoin("Test.png");
            image.SavePng(imagePath);
            string imageId = store.save(imagePath, "Test image");
            Check(!slot._CanDropData(Vector2.Zero, service.drag_payload(new[] { imageId })), "A material slot rejects incompatible images");
            Check(ActorResourceSlot.path_from_drag(service.drag_payload(new[] { id, imageId })).Length == 0,
                "Single-resource fields reject multi-item drags");
            window._receive(new Settings { ["paths"] = new[] { imagePath } }, "default");
            Check(Count() == 3, "Dragging a project file into the library stores a persistent copy");

            await ToggleWithF8();
            var picker = new ActorProjectFilePicker();
            AddChild(picker);
            picker._build(inspector._object_picker_property(property), "Choose material");
            picker._set_clipboard_source(true);
            await Settle();
            Check(picker.files?.ItemCount == 1, "Resource picker filters the clipboard to compatible materials");
            string chosen = "";
            picker.finished += path => chosen = path;
            picker._file_selected(0);
            picker._choose();
            Check(chosen.Length > 0 && FileOperations.is_path_inside(folder, chosen), "Picker imports the resource before returning the normal path");
            picker.QueueFree();

            var saveDialog = new ActorProjectResourceSaveDialog { clipboard_value = material };
            AddChild(saveDialog);
            saveDialog._build("Save material", "Material", "tres", false);
            var saved = new Settings();
            saveDialog.finished += value => saved.Merge(value, true);
            var action = saveDialog.FindChild("SaveToSuperClipboard", owned: false) as Button;
            Check(action != null, "Save As offers the Super Clipboard destination");
            action!.EmitSignal(BaseButton.SignalName.Pressed);
            await Settle();
            var original = actor.values[new StringName("material")].As<ActorObjectReference>().embedded!;
            Check(saved.ContainsKey("clipboard_saved") && original.ResourcePath.Length == 0, "Saving a clipboard copy preserves the live resource path");
            saveDialog.QueueFree();
            int originalIndex = tabs._active_index;
            int originalCount = tabs.documents.Count;
            service.toggle();
            service.save_active_document();
            await Settle();
            Check(tabs._active_index == originalIndex && tabs.documents.Count == originalCount,
                "Saving the active scene leaves its tab and document in place");
            Check(window.GetGlobalRect().End.Y <= window.GetViewportRect().Size.Y, "Floating library fits within the visible viewport");
            if (DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var screenshot = root.GetTexture().GetImage();
                screenshot.SavePng("user://super_clipboard_ui.png");
            }
            window._close();
            foreach (var create in new Action[] { tabs.new_image, tabs.new_shader, tabs.new_audio, tabs.new_model,
                tabs.new_transformation, tabs.new_environment, tabs.new_composition })
            {
                create();
                await Settle();
                int active = tabs._active_index;
                await ToggleWithF8();
                Check(window.Visible && tabs._active_index == active,
                    "F8 keeps the active workspace: " + tabs.documents[active]["type"].AsString());
                await ToggleWithF8();
            }
            foreach (var (create, verify) in new (Action Create, Func<Resource, bool> Verify)[]
            {
                (tabs.new_environment, resource => resource is KiwiEnvironmentDocument),
                (tabs.new_composition, resource => resource is CompositingDocument)
            })
            {
                create();
                await Settle();
                int active = tabs._active_index;
                string previous = service.store!.data["default_slot"].AsString();
                service.save_active_document();
                string latest = service.store.data["default_slot"].AsString();
                string path = service.store.entry_path(latest);
                using var snapshot = path.Length > 0
                    ? ResourceLoader.Load<Resource>(path, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
                Check(latest != previous && snapshot != null && verify(snapshot) && tabs._active_index == active,
                    "Save active captures the editable " + tabs.documents[active]["type"].AsString() + " document");
            }
            await VerifyEditableImageDrop(service, tabs);
            await VerifyLargeFileCopy(service);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            if (GodotObject.IsInstanceValid(window) && window!.Visible) window._close();
            main?.QueueFree();
            slot?.QueueFree();
            await Settle();
            service?.store?.close();
            StaticData.set_loaded_project(null);
            GD.Print($"CLIPBOARD_WORKSPACE checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task VerifyEditableImageDrop(KiwiSuperClipboardService service, ActorSceneTabs tabs)
    {
        tabs.new_image();
        await Settle();
        var workspace = (KiwiImageWorkspace)tabs.image_workspace!;
        var destination = workspace.document!;
        int beforeCount = destination.layers.Count, beforeMaterials = destination.live_materials.Count;
        using var source = new KiwiImageDocument { canvas_size = new Vector2I(64, 48) };
        var group = KiwiImageLayer.create("group", source.canvas_size);
        var child = KiwiImageLayer.create("shape", source.canvas_size);
        child.label = "Editable child";
        child.parent_id = group.id;
        child.position = new Vector2(6, 4);
        child.dimensions = new Vector2(18, 12);
        child.isolated = true;
        using var pixels = Image.CreateEmpty(8, 8, false, Image.Format.Rgba8);
        pixels.Fill(Colors.White);
        pixels.SetPixel(3, 4, new Color(0.25f, 0.5f, 0.75f, 0.5f));
        child.mask = ImageTexture.CreateFromImage(pixels);
        child.properties["values_selection"] = child.mask;
        child.properties["values_selection_local"] = false;
        var live = source.create_live_material(new KiwiTextureMaterial(), "Portable paint");
        child.live_paint.Add(new KiwiLivePaintRegion
        {
            id = ActorData.new_id(), template_id = live.id, coverage = child.mask
        });
        source.layers.Add(group);
        source.layers.Add(child);
        string id = service.store!.save(source, "Editable image drop");
        Check(id.Length > 0, "A layered editable image with material references saves to Super Clipboard");
        var drag = service.drag_payload(new[] { id });
        Check(workspace.canvas._CanDropData(Vector2.Zero, drag),
            "Image canvas accepts the native editable clipboard document without flattening");
        workspace.canvas._DropData(workspace.canvas.Size * .5f, drag);
        await Settle();
        destination = workspace.document!;
        if (destination.layers.Count != beforeCount + 3 || destination.live_materials.Count != beforeMaterials + 1)
        {
            Check(false, "Editable image drop adds a wrapper, both source layers and a material");
            return;
        }
        Check(true, "Editable image drop adds a wrapper, both source layers and a material");
        var wrapper = destination.layers[beforeCount];
        var importedGroup = destination.layers[beforeCount + 1];
        var importedChild = destination.layers[beforeCount + 2];
        var importedMaterial = destination.live_materials[beforeMaterials];
        Check(wrapper.kind == "group" && importedGroup.parent_id == wrapper.id &&
            importedChild.parent_id == importedGroup.id && importedChild.id != child.id &&
            importedGroup.id != group.id && importedChild.kind == child.kind,
            "Imported layers retain editable hierarchy with independent IDs");
        Check(importedChild.position == child.position && importedChild.dimensions == child.dimensions &&
            importedChild.mask != null && !importedChild.isolated &&
            importedChild.properties["values_selection_document_size"].AsVector2() == (Vector2)source.canvas_size,
            "Imported geometry, masks and original selection coordinates survive without changing destination solo state");
        Check(importedMaterial.id != live.id && importedChild.live_paint.Count == 1 &&
            importedChild.live_paint[0].template_id == importedMaterial.id,
            "Live material references remap to independent copied templates");
        using var copiedMask = importedChild.mask?.GetImage();
        Check(copiedMask != null && copiedMask.GetSize() == pixels.GetSize() &&
            copiedMask.GetPixel(3, 4).IsEqualApprox(pixels.GetPixel(3, 4)),
            "Portable clipboard textures preserve mask pixel values through materialization");
        string importedId = importedChild.id;
        workspace.undo();
        await Settle();
        Check(workspace.document!.layers.Count == beforeCount && workspace.document.live_materials.Count == beforeMaterials,
            "One undo removes the entire editable import and its live materials");
        workspace.redo();
        await Settle();
        Check(workspace.document!.layer_for_id(importedId) != null &&
            workspace.document.live_materials.Count == beforeMaterials + 1,
            "Redo restores the same editable image identities");
        var second = workspace.document!;
        Check(ImageDocumentImport.TryPrepare(second, source, "Again", new Vector2(100, 80), out var plan, out _) &&
            plan!.Layers[2].id != importedId && plan.Materials[0].id != importedMaterial.id &&
            (plan.Root.local_transform() * ((Vector2)source.canvas_size * .5f)).DistanceTo(new Vector2(100, 80)) < .01f,
            "Repeated imports have unique identities and preserve the requested placement");
        string binaryPath = $"user://clipboard_image_{ActorData.new_id()}.res";
        string unrelatedPath = $"user://clipboard_material_{ActorData.new_id()}.res";
        try
        {
            Check(ResourceSaver.Save(source, binaryPath) == Error.Ok, "Save a native binary image document fixture");
            using var unrelated = new StandardMaterial3D();
            Check(ResourceSaver.Save(unrelated, unrelatedPath) == Error.Ok, "Save an unrelated binary resource");
            using var binaryDrag = new Settings { ["paths"] = new[] { binaryPath } };
            using var unrelatedDrag = new Settings { ["paths"] = new[] { unrelatedPath } };
            Check(workspace.canvas._CanDropData(Vector2.Zero, binaryDrag),
                "Binary editable image is recognized from metadata");
            Check(!workspace.canvas._CanDropData(Vector2.Zero, unrelatedDrag),
                "Binary material is not accepted as editable artwork");
            int binaryStart = second.layers.Count, binaryMaterials = second.live_materials.Count;
            workspace.canvas._DropData(workspace.canvas.Size * .5f, binaryDrag);
            await Settle();
            var afterBinary = workspace.document!;
            Check(afterBinary.layers.Count == binaryStart + 3 && afterBinary.live_materials.Count == binaryMaterials + 1,
                "Binary drop keeps the wrapper, source layers and live material");
            if (afterBinary.layers.Count == binaryStart + 3 && afterBinary.live_materials.Count == binaryMaterials + 1)
            {
                var binaryChild = afterBinary.layers[binaryStart + 2];
                Check(binaryChild.mask != null && binaryChild.id != importedId &&
                    binaryChild.parent_id == afterBinary.layers[binaryStart + 1].id &&
                    binaryChild.live_paint.Count == 1 &&
                    binaryChild.live_paint[0].template_id == afterBinary.live_materials[binaryMaterials].id,
                    "Binary import remaps hierarchy, mask and material identities");
            }
            workspace.undo();
            await Settle();
            second = workspace.document!;
            Check(second.layers.Count == binaryStart && second.live_materials.Count == binaryMaterials,
                "Binary editable import is one undo transaction");
        }
        finally
        {
            DirAccess.RemoveAbsolute(binaryPath);
            DirAccess.RemoveAbsolute(unrelatedPath);
        }
        child.parent_id = child.id;
        Check(!ImageDocumentImport.TryPrepare(second, source, "Invalid", Vector2.Zero, out _, out _) &&
            second.layers.Count == beforeCount + 3,
            "Malformed parent cycles are rejected before mutating the destination");
    }

    private async Task VerifyLargeFileCopy(KiwiSuperClipboardService service)
    {
        string source = ProjectSettings.GlobalizePath($"user://clipboard_large_{ActorData.new_id()}.wav");
        try
        {
            using (var file = System.IO.File.Create(source))
            {
                file.SetLength(17 * 1024 * 1024);
                file.Position = file.Length - 1;
                file.WriteByte(123);
            }
            var store = service.store!;
            string previous = store.data["default_slot"].AsString();
            service.save_file(source, "Large media fixture", "default");
            Check(service.IsProcessing() && store.data["default_slot"].AsString() == previous,
                "Large clipboard copies return before adding an index entry");
            for (int frame = 0; frame < 240 && service.IsProcessing(); frame++)
                await Settle(1);
            string saved = store.data["default_slot"].AsString();
            string destination = store.entry_path(saved);
            bool same = destination.Length > 0 && FileAccess.GetSha256(source) == FileAccess.GetSha256(destination);
            Check(saved != previous && same && !System.IO.Directory.Exists(destination.GetBaseDir().PathJoin("assets")),
                "Background copying commits one intact file without duplicating its bytes");
            string temporary = store.create_folder("Removed while copying");
            service.save_file(source, "Discarded media fixture", temporary);
            store.delete(new[] { temporary });
            for (int frame = 0; frame < 240 && service.IsProcessing(); frame++)
                await Settle(1);
            Check(!service.IsProcessing() && store.data["default_slot"].AsString() == saved
                && store.error.Contains("changed while", StringComparison.Ordinal),
                "A removed destination never receives a partial library entry");
        }
        finally
        {
            DirAccess.RemoveAbsolute(source);
        }
    }
}
