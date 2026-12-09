using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class SceneControlsTest
{
    private async Task FocusNavigation()
    {
        var editor = Editor();
        await Frame();
        var model = editor.model;
        var point = editor.registry.get_definition("point_3d")!;
        ActorClip Clip(double start) => model.create_actor(point, start)!;
        var root = Clip(0);
        var child = Clip(6);
        var grandchild = Clip(12);
        var deep = Clip(18);
        var sibling = Clip(24);
        var outside = Clip(36);
        model.set_parent(child.actor_id, root.actor_id);
        model.set_parent(grandchild.actor_id, child.actor_id);
        model.set_parent(deep.actor_id, grandchild.actor_id);
        model.set_parent(sibling.actor_id, root.actor_id);
        var canvas = editor.canvas!;
        bool Visible(ActorClip clip) => model.clip_is_visible(model._index_of(clip.id));
        bool Ghost(ActorClip clip) => model.hidden_clip_obstructs_view(model._index_of(clip.id));
        bool Fits(ActorClip moving, ActorClip target) => model.can_place(moving.id, target.start_time, moving.duration, target.layer);
        void Focus(ActorClip clip) => model.focus_actor(clip.actor_id);
        void Children(ActorClip clip, bool visible) => model.set_timeline_children_visible(clip.actor_id, visible);
        bool Focused(ActorClip clip) => model.focused_actor_id == clip.actor_id;
        void Shortcut(Key code, bool alt = false)
        {
            using var input = new InputEventKey { Pressed = true, Keycode = code, AltPressed = alt };
            editor._UnhandledKeyInput(input);
        }
        try
        {
            model.select(root.id);
            model.select(child.id, true);
            canvas.GrabFocus();
            Shortcut(Key.F);
            Check(Focused(child) && model.selected_ids.SequenceEqual(new[] { child.id }), "F focuses the last selected actor");
            Check(model.visible_clips().Count == 3 && !Visible(sibling), "Focus shows descendants and excludes sibling branches");
            Focus(deep);
            Check(model.focus_path().Count == 4 && model.visible_clips().SequenceEqual(new[] { deep }), "Focus supports arbitrary nesting");
            Check(editor.breadcrumb_row!.GetChildCount() == 9, "Breadcrumb shows the section and all ancestor buttons");
            editor.breadcrumb_row.GetChild<Button>(4).EmitSignal(BaseButton.SignalName.Pressed);
            Check(Focused(child) && model.visible_clips().Count == 3, "An ancestor breadcrumb restores that branch");
            Shortcut(Key.Left, alt: true);
            Check(Focused(root), "Alt+Left goes to the parent");
            Shortcut(Key.Home, alt: true);
            Check(model.focused_actor_id.Length == 0 && model.visible_clips().Count == 6, "Alt+Home restores the section");
            Children(root, false);
            Check(!Fits(root, child), "Hidden children obstruct their parent");
            Check(!Fits(deep, root), "Hidden descendants also respect ancestor clip placement");
            double previous = root.start_time;
            model.move_clip(root.id, child.start_time, child.layer);
            Check(root.layer != child.layer || root.start_time >= child.start_time + child.duration ||
                root.start_time + root.duration <= child.start_time, "Moving a parent avoids its hidden child");
            if (!Mathf.IsEqualApprox(previous, root.start_time)) model.undo();
            Focus(child);
            Check(model.visible_clips().Count == 3, "Focus overrides hidden ancestors outside the branch");
            Children(child, false);
            Check(model.visible_clips().Count == 3, "The focused actor shows its own descendants");
            Children(grandchild, false);
            Check(!Visible(deep), "Hiding a nested branch affects its descendants");
            Focus(grandchild);
            Check(Visible(deep), "Focusing the nested branch reveals its children");
            model.focus_parent();
            Check(!Visible(deep), "Backing out restores the nested hidden branch");
            model.leave_actor_focus();
            Check(model.visible_clips().SequenceEqual(new[] { root, outside }), "Section view retains authored hidden flags");
            Focus(child);
            Check(new[] { root, child, grandchild }.All(clip => !model.actor_for_id(clip.actor_id)!.show_timeline_children),
                "Focus never changes saved visibility");
            Children(child, true);
            var added = Clip(30);
            Check(model.actor_for_id(added.actor_id)!.parent_id == child.actor_id && Visible(added), "New actors belong to the focused branch");
            model.undo();
            model.select(child.id);
            editor._show_context_menu(Vector2.Zero);
            Check(editor.context_menu!.GetItemIndex(ActorTimelineEditor.menu_focus_actor()) >= 0, "Actor context menu includes Focus Actor");
            editor.context_menu.Hide();
            model.delete_selected();
            Check(model.focused_actor_id.Length == 0, "Deleting the focused clip returns to the section");
            model.undo();
            Focus(grandchild);
            Focus(grandchild);
            Check(Focused(child), "Focusing the current branch navigates to the parent");
            Focus(child);
            Check(Focused(root), "Repeated focus navigates up another level");
            Focus(root);
            Check(model.focused_actor_id.Length == 0, "Focusing the root again returns to the section");
            Focus(child);
            Check(Fits(deep, sibling), "A hidden nested actor can place clips outside its branch");
            Check(Ghost(sibling) && Ghost(root) && !Fits(child, root), "Visible focused clips still show their applicable obstruction ghosts");
            Focus(root);
            Check(Ghost(outside) && !Fits(root, outside), "Focused root retains overview sibling obstructions");
            Children(child, false);
            Check(Visible(child) && !Visible(grandchild) && !Visible(deep), "A hidden child branch stays collapsed when its parent is focused");
            Check(!Ghost(grandchild) && Fits(root, grandchild), "Ancestor obstructions stop at a hidden child boundary");
            model.select("");
            Check(!Ghost(grandchild) && !Fits(root, child), "Hidden children still obstruct a deselected parent without a ghost");
            model.select(sibling.id);
            Check(!Ghost(grandchild), "Unrelated selections do not reveal the hidden branch");
            model.select(child.id);
            Check(Ghost(grandchild), "Selecting the direct parent reveals its obstruction ghost");
            Focus(child);
            Check(Visible(grandchild), "Focus reveals a hidden direct child");
            Focus(deep);
            Check(Ghost(grandchild) && !Ghost(child) && !Ghost(root) && !Fits(deep, grandchild) && Fits(deep, root),
                "Ancestor collision and ghosts stop at the same hidden boundary");
            Focus(child);
            Check(Ghost(root) && !Ghost(outside), "Isolated branch shows the parent's ghost without unrelated siblings");
            Check(!Fits(child, grandchild), "Actors visible together still obstruct each other");
            model.move_clip(grandchild.id, grandchild.start_time, 6);
            await Frame();
            await Frame();
            editor.x_zoom!.Value = 90;
            editor.y_zoom!.Value = 64;
            editor._refresh();
            canvas.playhead = 43.25;
            editor.h_scroll!.Value = 8;
            editor.v_scroll!.Value = 20;
            canvas.snap_enabled = false;
            double x = canvas.scroll_time, y = canvas.scroll_rows;
            Check(y == 20, "The restored test offset lies inside the scrollable section");
            var section = model.create_section()!;
            Check(model.focused_actor_id.Length == 0, "A new section clears focus");
            editor.x_zoom.Value = 40;
            editor.y_zoom.Value = 22;
            canvas.playhead = 7;
            model.select_section("default");
            Check(Focused(child) && canvas.playhead == 43.25 && canvas.pixels_per_second == 90 && canvas.row_height == 64 &&
                Mathf.IsEqualApprox(canvas.scroll_time, x) && Mathf.IsEqualApprox(canvas.scroll_rows, y) && !canvas.snap_enabled,
                $"Returning to a section restores focus, scroll ({x:F2}, {y:F2}) → ({canvas.scroll_time:F2}, {canvas.scroll_rows:F2}), zoom ({canvas.pixels_per_second}, {canvas.row_height}), playhead ({canvas.playhead}) and snap ({canvas.snap_enabled})");
            model.select_section(section.id);
            Check(canvas.playhead == 7 && canvas.pixels_per_second == 40 && canvas.row_height == 22, "Timeline view state is independent per section");
        }
        finally
        {
            model.history.ClearHistory();
            editor.QueueFree();
            await Frame();
        }
    }
}
