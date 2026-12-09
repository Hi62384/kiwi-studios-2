using System;
using System.Threading.Tasks;
using Godot;

public partial class SceneControlsTest
{
    private async Task TimelineEditing()
    {
        var host = new Control();
        AddChild(host);
        var split = new HSplitContainer { Name = "HSplitContainer" };
        host.AddChild(split);
        split.AddChild(new Panel { Name = "PropertiesPanel" });
        var editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
        host.AddChild(editor);
        editor.Size = new Vector2(850, 300);
        string statePath = $"user://inspector_state_{ActorData.new_id()}.tres";
        try
        {
            await Frame();
            await Frame();
            var canvas = editor.canvas!;
            var model = editor.model;
            canvas.playhead = 2;
            var clip = model.create_actor(editor.registry.get_definition("point_3d")!, 2)!;
            var actor = model.selected_actor()!;
            using var press = new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left };
            void ClickActor(Vector2 point)
            {
                press.Position = point;
                canvas._GuiInput(press);
            }
            bool Close(double value, double expected) => Mathf.IsEqualApprox(value, expected);
            ClickActor(canvas.clip_rect(0).Position + new Vector2(2, 12));
            Check(canvas.drag_mode == "left", "Left handle hits");
            canvas.update_drag(press.Position.X + canvas.pixels_per_second);
            Check(clip.start_time == 2 && clip.duration == 5, "Trim previews without mutating the clip");
            canvas.finish_drag();
            Check(clip.start_time == 3 && clip.duration == 4 && clip.source_offset == 1, "Left trim preserves right edge and adjusts source time");
            editor.undo();
            Check(clip.start_time == 2 && clip.duration == 5 && clip.source_offset == 0, "Undo restores left edge and source time");
            editor.redo();
            Check(clip.start_time == 3 && clip.duration == 4, "Redo restores left trim");
            var rect = canvas.clip_rect(0);
            ClickActor(new Vector2(rect.End.X - 2, rect.Position.Y + 12));
            Check(canvas.drag_mode == "right", "Right handle hits");
            canvas.update_drag(press.Position.X + canvas.pixels_per_second * 2);
            canvas.finish_drag();
            Check(clip.start_time == 3 && clip.duration == 6, "Right trim preserves start time");
            editor.undo();
            Check(clip.duration == 4, "Undo restores right edge");

            editor._context_action_selected(ActorTimelineEditor.menu_timing());
            var start = editor.start_input!;
            var end = editor.end_input!;
            Check(editor.timing_dialog!.Visible && start.Step == 0.01 && end.Step == 0.01, "Actor menu opens a precise timing dialog");
            start.EmitSignal(DragNumber.SignalName.interaction_started);
            start.EmitSignal(DragNumber.SignalName.preview_changed, 3.25);
            Check(Close(clip.start_time, 3.25), "Dragging Start previews timing live");
            start.EmitSignal(DragNumber.SignalName.drag_committed, 3.25);
            editor.undo();
            Check(Close(clip.start_time, 3), "The start drag is a single undo operation");
            end.Value = 7.75;
            Check(Close(clip.duration, 4.75), "End accepts hundredths of a second");
            editor.undo();
            Check(Close(clip.duration, 4), "Undo restores exact duration");
            editor.timing_dialog.Hide();
            editor.y_zoom!.Value = 64;
            Check(canvas.row_height == 64 && canvas.clip_rect(0).Size.Y == 56, "Vertical zoom controls actor row height");
            editor.y_zoom.Value = editor.y_zoom.MinValue;
            var compact = canvas.clip_rect(0);
            Check(editor.y_zoom.MinValue == 12 && editor.y_zoom.MaxValue == 180 &&
                compact.Position.Y >= ActorTimelineCanvas.header_height() && compact.End.Y <= ActorTimelineCanvas.header_height() + canvas.row_height,
                "At minimum zoom actors remain within their row");
            editor.y_zoom.Value = 64;
            editor.x_zoom!.Value = 100;
            Check(canvas.pixels_per_second == 100, "Horizontal zoom changes the time scale");

            var inspector = editor.inspector!;
            Check(inspector != null, "The editor uses the host properties panel");
            var transform = inspector!.FindChild("Category_Transform", true, false) as Button;
            Check(inspector.FindChild("Category_General", true, false) is Button && transform != null, "The Actor tab exposes General and Transform");
            bool TransformVisible() => inspector._sections["Actor/Transform"].AsGodotDictionary()["page"].As<Control>().Visible;
            Check(transform!.ButtonPressed && TransformVisible(), "Transform starts selected");
            inspector.select_section("General");
            Check(!TransformVisible() && editor.inspector_ui_state.section_for(actor.id, "Actor") == "General", "Category selection hides the old page and persists");
            inspector._actor = null;
            inspector.refresh();
            Check(inspector.FindChild("Category_Transform", true, false) is Button { ButtonPressed: false } && !TransformVisible(),
                "Rebuilding restores the active category");
            inspector.select_section("Transform");
            var field = (DragNumber)inspector.FindChild("position_0", true, false);
            Vector3 Position() => actor.get_value("position").AsVector3();
            field.Value = 7.5;
            Check(Position() == Vector3.Right * 7.5f, "The generated Position field edits the actor");
            editor.undo();
            Check(Position() == Vector3.Zero && field.Value == 0, "Undo restores Position and refreshes the field");
            editor.redo();
            Check(field.Value == 7.5, "Redo refreshes the Position field");
            var name = (LineEdit)inspector.FindChild("ActorName", true, false);
            string originalName = actor.display_name;
            name.Text = "Hero";
            name.EmitSignal(LineEdit.SignalName.TextSubmitted, name.Text);
            Check(actor.display_name == "Hero", "Rename through the inspector");
            editor.undo();
            Check(actor.display_name == originalName && name.Text == originalName, "Undo refreshes the name field");
            editor.redo();
            Check(actor.display_name == "Hero", "Redo restores the rename");
            var line = field.GetLineEdit();
            var pointer = line.GetGlobalRect().GetCenter();
            void StartFieldDrag()
            {
                using var input = new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = pointer };
                using var local = input.XformedBy(line.GetGlobalTransformWithCanvas().AffineInverse());
                field._line_edit_input(local);
            }
            StartFieldDrag();
            string action = model.history.GetCurrentActionName();
            using var motion = new InputEventMouseMotion { Position = pointer + new Vector2(4, 0) };
            field._Input(motion);
            Check(Close(field.Value, 7.6) && editor.hint_label!.Text.Contains("Esc cancels"), "Dragging changes the value and shows the Escape hint");
            motion.Position += Vector2.Right * 4;
            motion.CtrlPressed = true;
            field._Input(motion);
            Check(Close(field.Value, 8.6), "Ctrl increases drag precision increment");
            motion.Position += Vector2.Right * 4;
            motion.ShiftPressed = true;
            field._Input(motion);
            Check(Close(field.Value, 8.61) && Mathf.IsEqualApprox(Position().X, 8.61f), $"Shift takes precedence and previews the actor ({field.Value}, {Position().X})");
            Check(model.history.GetCurrentActionName() == action, "Preview adds no undo entry");
            field.finish_drag();
            Check(Mathf.IsEqualApprox(Position().X, 8.61f) && editor.hint_label!.Text.Contains("Ctrl+D"), $"Release commits and restores the default hint ({Position().X})");
            editor.undo();
            Check(field.Value == 7.5, "One undo reverts the entire drag");
            StartFieldDrag();
            motion.Position = pointer + Vector2.Right * 8;
            field._Input(motion);
            field.cancel_drag();
            Check(field.Value == 7.5 && Position().X == 7.5 && editor.hint_label!.Text.Contains("Ctrl+C"), "Cancellation restores the field and hint");
            var reset = (Button)inspector.FindChild("position_reset", true, false);
            Check(reset.Visible, "An edited property exposes Reset");
            reset.EmitSignal(Button.SignalName.Pressed);
            Check(Position() == Vector3.Zero && !reset.Visible, "Reset restores defaults and hides itself");
            editor.undo();
            Check(Position().X == 7.5 && reset.Visible, "Undo reset restores the altered value");
            var link = (Button)inspector.FindChild("position_link", true, false);
            link.ButtonPressed = true;
            Check(editor.inspector_ui_state.vector_linked(actor.id, "position"), "The actor remembers linked axes");
            field.Value = 4;
            Check(Position() == Vector3.One * 4, "Link applies an edit to every axis");
            editor.undo();
            Check(Position() == Vector3.Right * 7.5f, "One undo restores all axes");
            editor.redo();
            Check(Position() == Vector3.One * 4, "Redo reapplies the linked edit");
            link.ButtonPressed = false;
            field.Value = 2;
            Check(Position() == new Vector3(2, 4, 4), "An unlinked edit affects only its own axis");
            var bounds = new Rect2(0, 0, 800, 600);
            Check(DragNumber.wrap_target(new Vector2(799, 300), bounds) == new Vector2(4, 300) &&
                DragNumber.wrap_target(new Vector2(1, 300), bounds) == new Vector2(796, 300) &&
                DragNumber.wrap_target(new Vector2(400, 599), bounds) == new Vector2(400, 4) &&
                DragNumber.wrap_target(new Vector2(400, 1), bounds) == new Vector2(400, 596), "The pointer wraps at all four edges");
            var viewportBounds = GetViewport().GetVisibleRect();
            double beforeWrap = field.Value;
            field._wrap_pointer(new Vector2(viewportBounds.End.X - 1, 100));
            Check(field._last_x == 4 && field.Value == beforeWrap, "Pointer wrapping rebases without editing the value");
            ClickActor(canvas.clip_rect(0).Position + new Vector2(20, 12));
            canvas.update_drag(canvas.Size.X + 20);
            canvas.advance_auto_scroll(0.5);
            Check(canvas.scroll_time > 0 && editor.h_scroll!.Value == canvas.scroll_time, "Right edge auto-scroll updates the scrollbar");
            double offset = canvas.scroll_time;
            canvas.update_drag(ActorTimelineCanvas.label_width() - 20);
            canvas.advance_auto_scroll(0.1);
            Check(canvas.scroll_time < offset, "Left edge auto-scroll moves the other way");
            canvas.cancel_drag();
            Check(clip.start_time == 3, "Cancelling an auto-scrolled drag preserves clip timing");
            editor.delete_selected();
            Check(inspector._actor == null, "Deleting the selection clears the inspector");
            editor.undo();
            Check(inspector._actor == actor, "Undoing deletion restores the inspected actor");
            var state = editor.inspector_ui_state;
            state.set_scroll(actor.id, 73);
            Check(ResourceSaver.Save(state, statePath) == Error.Ok, "Inspector state saves");
            using var loaded = ResourceLoader.Load<ActorInspectorState>(statePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded?.scroll_for(actor.id) == 73 && loaded.section_for(actor.id, "Actor") == "Transform" &&
                !loaded.vector_linked(actor.id, "position"), "Inspector scroll, category and axis links survive reload");
        }
        finally
        {
            editor.model.history.ClearHistory();
            host.QueueFree();
            await Frame();
            DirAccess.RemoveAbsolute(statePath);
        }
    }
}
