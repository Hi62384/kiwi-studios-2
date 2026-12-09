using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class SceneControlsTest
{
    private async Task TimelineWorkflow()
    {
        var packed = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn");
        var editor = packed.Instantiate<ActorTimelineEditor>();
        AddChild(editor);
        editor.Size = new Vector2(850, 300);
        var model = editor.model;
        try
        {
            await Frame();
            await Frame();
            var canvas = editor.canvas!;
            Check(editor.undo_button!.Disabled, "New timeline has no undo action");
            using var press = new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left };
            Vector2 AtTime(double time, float y) => new((float)(ActorTimelineCanvas.label_width() + time * canvas.pixels_per_second), y);
            var toScreen = canvas.GetGlobalTransformWithCanvas();
            press.Position = AtTime(1, 10);
            canvas._GuiInput(press);
            Check(canvas.scrubbing && canvas.playhead == 1, "Clicking the ruler starts scrubbing");
            foreach (double time in new[] { 2.0, 4.0, 3.0 })
            {
                using var motion = new InputEventMouseMotion { Position = toScreen * AtTime(time, 70) };
                canvas._Input(motion);
                Check(Mathf.IsEqualApprox(canvas.playhead, time), "Scrubbing follows the pointer outside the ruler");
            }
            using (var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = toScreen * AtTime(3, 70) })
                canvas._Input(release);
            Check(!canvas.scrubbing && canvas.playhead == 3 && !model.history.HasUndo(), "Release ends scrubbing without changing edit history");
            canvas.EmitSignal(ActorTimelineCanvas.SignalName.time_selected, 2.0);
            editor.actor_picker!.choose(0);
            await Frame();
            var clip = model.clips[0];
            var actor = model.actors[0];
            Check(clip.start_time == 2 && clip.actor_id == actor.id && !editor.undo_button.Disabled, "Picker creates an actor at the cursor and enables Undo");
            void PressClip(ActorTimelineCanvas target, Vector2 point, bool shift = false)
            {
                press.Position = point;
                press.ShiftPressed = shift;
                target._GuiInput(press);
            }
            Vector2 ClipBody() => canvas.clip_rect(0).Position + new Vector2(12, 10);
            PressClip(canvas, ClipBody());
            Check(canvas.drag_id == clip.id, "Clicking a clip begins dragging");
            canvas.update_drag(press.Position.X + canvas.pixels_per_second * 3);
            Check(clip.start_time == 2, "Drag only previews until release");
            canvas.finish_drag();
            Check(clip.start_time == 5, "Release commits clip drag");
            editor.undo_button.EmitSignal(Button.SignalName.Pressed);
            Check(clip.start_time == 2, "One undo reverses the drag");
            editor.redo_button!.EmitSignal(Button.SignalName.Pressed);
            Check(clip.start_time == 5, "Redo restores the drag");
            PressClip(canvas, ClipBody());
            canvas.update_drag(press.Position.X + 100);
            canvas.cancel_drag();
            Check(clip.start_time == 5, "Cancelled drag preserves timing");
            editor.start_input!.Value = 8;
            Check(clip.start_time == 8, "Exact timing edit sets start");
            editor.delete_selected();
            Check(model.clips.Count == 0 && model.actors.Count == 0, "Delete removes both clip and actor");
            editor.undo();
            Check(model.clips[0] == clip && model.actors[0] == actor && model.selected_id == clip.id && clip.start_time == 8,
                "Undo deletion restores identity, time and selection");
            editor.undo();
            Check(clip.start_time == 5, "Undo exact start");
            editor.undo();
            editor.undo();
            Check(model.clips.Count == 0, "Undo reverses the entire edit sequence");
            editor.redo();
            Check(model.clips[0] == clip, "Redo creation restores clip identity");
            model.move_clip(clip.id, -10);
            Check(clip.start_time == 0 && !model.history.HasRedo(), "Moving clamps to zero and clears the redo branch");
            canvas.GrabFocus();
            async Task PressShortcut(Key code, bool ctrl = false)
            {
                using var key = new InputEventKey { Pressed = true, Keycode = code, PhysicalKeycode = code, CtrlPressed = ctrl };
                GetViewport().PushInput(key);
                await Frame();
            }
            await PressShortcut(Key.Delete);
            Check(model.clips.Count == 0, "The focused timeline handles Delete");
            await PressShortcut(Key.Z, true);
            Check(model.clips.Count == 1, "The focused timeline handles Ctrl+Z");
            var focus = new FocusableKeyInput();
            FocusableKeyInput.set_focused_instance(focus);
            using (var delete = new InputEventKey { Pressed = true, Keycode = Key.Delete })
                editor._UnhandledKeyInput(delete);
            Check(model.clips.Count == 1, "Delete stays scoped away from an unrelated focused panel");
            FocusableKeyInput.set_focused_instance(null);
            focus.Free();

            using var multi = new ActorTimeline();
            var definition = editor.registry.get_definitions()[0];
            multi.selected_layer = 0;
            var first = multi.create_actor(definition, 0)!;
            multi.selected_layer = 1;
            var second = multi.create_actor(definition, 0)!;
            var multiCanvas = new ActorTimelineCanvas { model = multi, registry = editor.registry, Size = new Vector2(850, 180) };
            AddChild(multiCanvas);
            await Frame();
            PressClip(multiCanvas, multiCanvas.clip_rect(0).GetCenter());
            multiCanvas.cancel_drag();
            PressClip(multiCanvas, multiCanvas.clip_rect(1).GetCenter(), true);
            multiCanvas.cancel_drag();
            Check(multi.selected_ids.Count == 2 && multi.is_selected(first.id) && multi.is_selected(second.id) &&
                multi.selected_id == second.id && multi.selected_actor()!.id == second.actor_id, "Shift-click accumulates and makes the last clip primary");
            var middle = multiCanvas.clip_rect(0).GetCenter();
            PressClip(multiCanvas, middle, true);
            multiCanvas.cancel_drag();
            Check(multi.selected_ids.Count == 2 && multi.selected_id == first.id, "Shift-clicking a selected clip makes it primary");
            void DragGroup(Vector2 point)
            {
                PressClip(multiCanvas, point, true);
                multiCanvas.update_drag(press.Position.X + multiCanvas.pixels_per_second);
                multiCanvas.finish_drag();
            }
            DragGroup(middle);
            Check(first.start_time == 1 && second.start_time == 1, "Group move applies one delta to all clips");
            multi.undo();
            Check(first.start_time == 0 && second.start_time == 0, "One undo reverses group move");
            var right = multiCanvas.clip_rect(0).End + new Vector2(2, -20);
            PressClip(multiCanvas, right, true);
            Check(multiCanvas.drag_mode == "right", "Expanded right handle reaches beyond the visual clip");
            multiCanvas.cancel_drag();
            DragGroup(right);
            Check(first.duration == 6 && second.duration == 6, "Group trim applies one duration delta");
            multi.undo();
            var left = multiCanvas.clip_rect(0).Position + new Vector2(2, 20);
            PressClip(multiCanvas, left, true);
            Check(multiCanvas.drag_mode == "left", "Left handle starts left trim");
            multiCanvas.cancel_drag();
            DragGroup(left);
            Check(first.start_time == 1 && second.start_time == 1 && first.duration == 4 && second.duration == 4, "Group left trim preserves both end times");
            multi.undo();
            var firstActor = multi.actor_for_id(first.actor_id)!;
            var secondActor = multi.actor_for_id(second.actor_id)!;
            multi.parent_many(new() { secondActor.id }, firstActor.id);
            Check(secondActor.parent_id == firstActor.id, "Group parenting uses the primary actor");
            multi.unparent_many(new() { firstActor.id, secondActor.id });
            Check(secondActor.parent_id.Length == 0, "Group unparent detaches children");
            multi.undo();
            Check(secondActor.parent_id == firstActor.id, "Undo restores parent");
            multi.undo();
            Check(secondActor.parent_id.Length == 0, "Undo parenting restores root actor");
            multi.delete_selected();
            Check(multi.clips.Count == 0, "Group delete removes each selected clip");
            multi.undo();
            Check(multi.clips.Count == 2 && multi.selected_ids.Count == 2, "Undo restores grouped deletion and selection");
            PressClip(multiCanvas, multiCanvas.clip_rect(1).GetCenter());
            multiCanvas.cancel_drag();
            Check(multi.selected_ids.Count == 2 && multi.selected_id == second.id, "Clicking a selected clip keeps its group for dragging");
            multiCanvas.Free();
            multi.history.ClearHistory();

            model.selected_layer = 1;
            var primary = model.create_actor(definition, 10)!;
            canvas.GrabFocus();
            await PressShortcut(Key.A, true);
            Check(model.selected_ids.Count == model.clips.Count && model.selected_id == primary.id, "Ctrl+A selects all and retains the primary clip");
            var menu = editor.context_menu!;
            editor._show_context_menu(new Vector2(200, 200));
            bool Has(int id) => menu.GetItemIndex(id) >= 0;
            Check(new[] { ActorTimelineEditor.menu_duplicate(), ActorTimelineEditor.menu_copy(), ActorTimelineEditor.menu_parent(),
                ActorTimelineEditor.menu_unparent(), ActorTimelineEditor.menu_delete() }.All(Has), "Actor menu shows group actions");
            menu.Hide();
            var tree = new ActorSceneTree { CustomMinimumSize = new Vector2(280, 180) };
            AddChild(tree);
            tree.setup(model, editor.registry);
            await Frame();
            using var rightClick = new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Right };
            rightClick.Position = tree.GetItemAreaRect(tree._items[model.selected_actor()!.id].As<TreeItem>()).GetCenter();
            tree._GuiInput(rightClick);
            Check(Has(ActorTimelineEditor.menu_copy()), "Scene tree actor opens the shared context menu");
            menu.Hide();
            editor.copy_selected();
            rightClick.Position = tree.GetItemAreaRect(tree.GetRoot()).GetCenter();
            tree._GuiInput(rightClick);
            int paste = ActorTimelineEditor.menu_paste();
            Check(Has(paste) && !menu.IsItemDisabled(menu.GetItemIndex(paste)), "Scene root offers Paste with a valid clipboard");
            menu.Hide();
            tree.Free();
            var parentIds = model.selected_actors().Select(item => item.id).ToArray();
            editor.copy_selected();
            int count = model.clips.Count;
            editor.paste_copied(true, 20, 0);
            Check(model.clips.Count == count + 2 * parentIds.Length &&
                parentIds.All(id => model.selected_actors().Count(item => item.parent_id == id) == 2), "Paste as children duplicates every copied actor under each selected parent");
            editor.undo();
            canvas.playhead = 24;
            editor._show_context_menu(new Vector2(240, 220), false, 40, 2);
            Check(Has(paste), "Empty timeline menu offers Paste");
            menu.Hide();
            editor._context_action_selected(paste);
            Check(model.clips.Count == count + 2 && model.selected_ids.Min(id => model.clips[model._index_of(id)].start_time) == 24 &&
                model.selected_actors().All(item => item.parent_id.Length == 0), "Empty timeline paste creates roots at the playhead");
            editor.undo();
            editor.duplicate_selected();
            Check(model.clips.Count == count + 2 && model.selected_actors().All(item => item.display_name.EndsWith(" Copy")),
                "Duplicate creates selected independent copies");
            editor.undo();
            using var scene = GD.Load<PackedScene>("res://scenes/Main.tscn").GetState();
            Check(Enumerable.Range(0, scene.GetNodeCount()).Any(index => scene.GetNodeName(index) == "ActorTimeline" &&
                scene.GetNodeInstance(index) == packed), "Main uses the timeline scene");
        }
        finally
        {
            model.history.ClearHistory();
            editor.QueueFree();
            await Frame();
        }
    }
}
