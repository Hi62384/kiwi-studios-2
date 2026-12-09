using Godot;

public partial class ModelWorkspaceOperations
{
    public void open_uv_editor(Control workspace)
    {
        var session = Session(workspace);
        var component = session.Call("primary").As<Resource>();
        if (component == null || component.Get("mesh").As<Resource>() == null)
        {
            Status(workspace, "Select a mesh component to edit its UVs.");
            return;
        }

        var dialog = new Window
        {
            Title = "UV Editor · " + component.Get("title").AsString(),
            Size = new Vector2I(820, 700),
            MinSize = new Vector2I(520, 420),
            Unresizable = false
        };
        workspace.AddChild(dialog);
        var column = new VBoxContainer();
        column.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        column.OffsetLeft = 12; column.OffsetTop = 10; column.OffsetRight = -12; column.OffsetBottom = -10;
        dialog.AddChild(column);
        var toolbar = new HBoxContainer(); column.AddChild(toolbar);
        toolbar.AddChild(new Label { Text = "Edit" });
        var mode = new OptionButton(); mode.AddItem("Corner"); mode.AddItem("Island"); mode.AddItem("Seam"); toolbar.AddChild(mode);
        var note = new Label { Text = "Drag a corner or move the selected island · scroll to zoom · middle-drag to pan", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        toolbar.AddChild(note);
        var editor = new KiwiModelUvCanvas
        {
            workspace = (KiwiModelWorkspace)workspace,
            owner_session = session as KiwiModelSession,
            component_id = component.Get("id").AsString(),
            FocusMode = Control.FocusModeEnum.All,
            MouseFilter = Control.MouseFilterEnum.Stop,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        column.AddChild(editor);
        mode.ItemSelected += index =>
        {
            editor.CancelOwnedEdit();
            editor.interaction_mode = index == 1 ? "Island" : index == 2 ? "Seam" : "Corner";
            note.Text = index == 1 ? "Click an island, then drag it · scroll to zoom · middle-drag to pan" :
                index == 2 ? "Click a UV edge to select it, then Mark / Clear seam · red edges split UV charts" :
                "Drag a UV corner · gold corners are pinned · scroll to zoom · middle-drag to pan";
            editor.QueueRedraw();
        };
        AddUvButton(toolbar, "−15°", () => editor.transform_selected_island(1, Mathf.DegToRad(-15)));
        AddUvButton(toolbar, "+15°", () => editor.transform_selected_island(1, Mathf.DegToRad(15)));
        AddUvButton(toolbar, "Scale −", () => editor.transform_selected_island(.9f, 0));
        AddUvButton(toolbar, "Scale +", () => editor.transform_selected_island(1.1f, 0));
        AddUvButton(toolbar, "Unwrap seams", () =>
        {
            if (session is not KiwiModelSession model || editor.owner_session != ((KiwiModelWorkspace)workspace).session ||
                model.primary()?.id != editor.component_id || model._gesture.Count != 0)
            { Status(workspace,"Select this UV editor's mesh and finish any active edit before unwrapping.");return; }
            string result = session.Call("edit_mesh", "Unwrap UV (seams)", .3, false).AsString();
            Status(workspace, result.Length == 0 ? "UV charts unwrapped from marked seams and sharp folds." : result);
        }).TooltipText = "Create UV charts from marked seams and sharp folds, preserving pinned corners";
        AddUvButton(toolbar, "Pack islands", editor.pack_islands).TooltipText = "Pack unpinned islands around pinned islands; UVs on pinned islands stay fixed";
        AddUvButton(toolbar, "Pin / Unpin corner", () => editor.toggle_selected_pin()).TooltipText = "Pin the selected UV corner in place; pinned corners are shown in gold and stay fixed during UV edits";
        AddUvButton(toolbar, "Mark / Clear seam", () => editor.toggle_selected_seam()).TooltipText = "Toggle a seam on the selected mesh edge without changing either side's UV coordinates";
        AddUvButton(toolbar, "Fit", editor.reset_view);
        editor.edit_started += () => session.Call("begin");
        editor.edit_changed += () => session.EmitSignal("changed");
        editor.edit_finished += () =>
        {
            if (session is KiwiModelSession model)
            {
                string error;
                try { error = ModelUvImportedEdit.Complete(model, editor.component_id); }
                catch (System.Exception exception) { error = "Could not complete the UV edit: " + exception.Message; }
                if (error.Length > 0)
                {
                    model.cancel();
                    Status(workspace, error);
                    return;
                }
            }
            session.Call("commit", "Edit UV coordinates");
        };
        editor.edit_cancelled += () => session.Call("cancel");
        editor.edit_blocked += reason => Status(workspace, reason);
        session.Connect("changed", Callable.From(editor.QueueRedraw));
        editor.TreeExiting += editor.CancelOwnedEdit;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(820, 700));
        editor.GrabFocus();
    }

    private static Button AddUvButton(Node parent, string text, System.Action pressed)
    {
        var button = new Button { Text = text, TooltipText = "Undoable transform of the selected UV island" };
        parent.AddChild(button); button.Pressed += pressed; return button;
    }
}
