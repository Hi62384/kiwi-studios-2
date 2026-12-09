using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class TransformationTabsTest : Node
{
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private async Task Settle()
    {
        for (int frame = 0; frame < 8; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task<Variant> Resolve(Variant result)
    {
        if (result.VariantType != Variant.Type.Signal) return result;
        var signal = result.AsSignal();
        var values = await ToSignal(signal.Owner, signal.Name);
        return values.Length > 0 ? values[0] : default;
    }

    private async void Run()
    {
        Node? main = null;
        try
        {
            var root = GetTree().Root;
            root.Size = new Vector2I(1440, 1000);
            root.GuiEmbedSubwindows = true;
            string folder = ProjectSettings.GlobalizePath($"user://transformation_project_{ActorData.new_id()}");
            DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
            var project = Project.create("Transformation verification");
            string projectPath = folder.PathJoin(".proj/Project.tres");
            if (ResourceSaver.Save(project, projectPath) != Error.Ok)
                throw new InvalidOperationException("Could not save the test project.");
            project.TakeOverPath(projectPath);
            StaticData.set_loaded_project(project);
            main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
            AddChild(main);
            await Settle();
            var tabs = GetTree().GetFirstNodeInGroup("actor_scene_tabs") as ActorSceneTabs
                ?? throw new InvalidOperationException("Workspace tabs did not initialize.");
            tabs.new_transformation();
            await Settle();
            var workspace = tabs.transformation_workspace ?? throw new InvalidOperationException("Transformation workspace is missing.");
            var initial = workspace.session;
            Check(workspace.IsVisibleInTree() && tabs.documents[^1]["type"].AsString() == "transformation" && tabs.scene_workspace?.Visible == false,
                "New Transformation tab opens inside the application");
            Check(initial.document.components.Count == 1 && initial.document.components[0].states.Count == 1,
                "A new tab starts with an editable blank drawing state");
            await SaveAndReopen(folder, tabs, workspace, initial);
            await CheckIsolation(tabs, workspace);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            main?.QueueFree();
            await Settle();
            StaticData.set_loaded_project(null);
            GD.Print($"TRANSFORMATION_TABS checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task SaveAndReopen(string folder, ActorSceneTabs tabs, KiwiTransformationWorkspace workspace, KiwiTransformationSession initial)
    {
        workspace.open_example("Layered face");
        await Settle();
        var face = workspace.session;
        int index = tabs._active_index;
        Check(face.document.components.Count == 6 && face.document.components[3].states.Count == 4,
            "Worked face opens in another tab with independent eye, mouth and brow states");
        face.selected.Clear();
        face.selected.Add(face.document.components[3].id);
        var mouth = face.primary()!;
        face.edit_states[mouth.id] = mouth.states[2].id;
        workspace.edit_mode();
        await Settle();
        workspace.canvas.zoom = 1.75;
        workspace.canvas.pan = new Vector2(20, -33);
        // Three seconds at 225 px/s fits a wide desktop timeline, where
        // nonzero scroll is intentionally clamped. Zoom enough that this
        // fixture actually has a scrollable horizontal range.
        workspace.timeline.pixels_per_second=600;
        workspace.timeline.offset=27;
        Check(face.document.duration*workspace.timeline.pixels_per_second-
            (workspace.timeline.Size.X-workspace.timeline.label_width)>=27,
            "Timeline fixture has room for the saved horizontal offset");
        face.action("Edit mouth position", Callable.From(() => face.active_state()!.artwork!.position += new Vector2(9, 0)));
        string first = folder.PathJoin("Face.tres");
        var firstResult = await Resolve(workspace.save_to(first));
        Check(firstResult.VariantType == Variant.Type.Int && firstResult.AsInt32() == (int)Error.Ok, "Native animated asset saves in the project");
        Check(tabs.documents[index]["path"].AsString() == first && !tabs.documents[index]["dirty"].AsBool(),
            "Saving updates the tab identity and dirty indicator");
        var thumbnail = (await Resolve(FileOperations.get_file_thumbnail(first))).As<Texture2D>();
        Check(thumbnail != null && thumbnail.GetWidth() <= 192, "Filesystem displays the saved native asset thumbnail");
        int count = tabs.documents.Count;
        tabs._filesystem_resource_opened(first);
        await Settle();
        Check(tabs.documents.Count == count && workspace.session == face, "Opening a saved asset reuses its existing tab");
        string second = folder.PathJoin("Face Copy.res");
        var secondResult = await Resolve(workspace.save_to(second));
        Check(secondResult.VariantType == Variant.Type.Int && secondResult.AsInt32() == (int)Error.Ok, "Save As writes the native binary format");
        face.action("Edit independent copy", Callable.From(() => face.active_state()!.artwork!.opacity = .4));
        await Resolve(workspace.save());
        var original = KiwiTransformationWorkspace.resolve(first)["document"].As<KiwiTransformationImage2D>();
        Check(Mathf.IsEqualApprox(original.components[3].states[2].artwork!.opacity, 1), "Saving an independent copy preserves the original file");
        tabs._capture_current();
        tabs._open_index(1);
        await Settle();
        Check(workspace.session == initial && initial.document.components.Count == 1, "Tabs retain separate unsaved documents");
        tabs._capture_current();
        tabs._open_index(index);
        await Settle();
        Check(workspace.session == face && workspace.canvas.pan == new Vector2(20, -33) && Mathf.IsEqualApprox(workspace.canvas.zoom, 1.75),
            "Returning preserves canvas pan, zoom and the edit session");
        Check(Mathf.IsEqualApprox(workspace.timeline.pixels_per_second, 600) && Mathf.IsEqualApprox(workspace.timeline.offset, 27),
            "Tab switching preserves timeline state");
        string selected = face.active_state()!.id;
        tabs.close_scene(index);
        await Settle();
        Check(tabs.documents.Count == count - 1, "Saved tab closes independently");
        tabs._filesystem_resource_opened(second);
        await Settle();
        face = workspace.session;
        Check(face.document.validate().Length == 0 && face.primary()!.states.Count == 4 && face.active_state()!.id == selected,
            "Reopen restores every state and the chosen state");
        Check(face.document.components[1].keys.Count == 5 && face.document.components[2].keys.Count == 5 && face.primary()!.keys.Count == 5,
            "Independent component tracks survive close and reopen");
        var position = face.active_state()!.artwork!.position;
        face.action("Reopened artwork edit", Callable.From(() => face.active_state()!.artwork!.position += new Vector2(5, 3)));
        face.undo();
        Check(face.active_state()!.artwork!.position == position, "Reopened artwork remains independently editable and undoable");
        using var corrupt = face.document.snapshot();
        corrupt.components[0].default_state_id = "missing";
        Check(!tabs.open_transformation(corrupt) && workspace.session == face, "Invalid document leaves the active tab intact");
        var message = tabs.GetNodeOrNull<AcceptDialog>("TransformationOpenError");
        Check(message?.Visible == true, "Invalid data displays a visible explanation");
        message?.QueueFree();
        await Settle();
    }

    private async Task CheckIsolation(ActorSceneTabs tabs, KiwiTransformationWorkspace workspace)
    {
        tabs.new_image();
        await Settle();
        Check(tabs.image_workspace?.Visible == true && !workspace.Visible, "Image workspace stays isolated from Transformation");
        tabs.new_shader();
        await Settle();
        Check(tabs.shader_workspace?.Visible == true && !workspace.Visible, "Shader workspace stays isolated from Transformation");
        tabs._capture_current();
        tabs._open_index(0);
        await Settle();
        Check(tabs.scene_workspace?.Visible == true && !workspace.Visible, "Original scene returns with its independent renderer");
        tabs._capture_current();
        tabs._open_index(1);
        await Settle();
        tabs.close_scene(1);
        await Settle();
        var dialog = tabs.GetChildren().OfType<ConfirmationDialog>().FirstOrDefault(item => item.Title == "Unsaved Transformation Image");
        Check(dialog?.Visible == true, "Unsaved tab shows save, discard and cancel");
        if (dialog != null)
        {
            dialog.EmitSignal(AcceptDialog.SignalName.Canceled);
            dialog.Hide();
        }
        tabs._capture_current();
        tabs._open_index(2);
        await Settle();
        workspace.canvas.fit();
        workspace.seek(1.1);
        await Settle();
        var cache = workspace.animation_renderer.cache;
        for (int frame = 0; frame < 240 && (cache.worker != null || cache.requests.Count > 0); frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (DisplayServer.GetName() == "headless") return;
        await Settle();
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetTree().Root.GetTexture().GetImage();
        if (TransformationTestScreenshots.Save(image,"transformation_full_application.png") != Error.Ok)
            throw new InvalidOperationException("Could not save the rendered workspace screenshot.");
    }
}
