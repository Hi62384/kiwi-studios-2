using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class SceneControlsTest : Node
{
    [Export(PropertyHint.Enum, "Scene Tree Shortcuts,Child Links,Input Priority,Reveal Overlaps,Obstructions,Layers,Inline Keys,Multi-Edit,Inspector Tabs,Keyframe Layout,Curves and Components,Templates Noise and Split,Sections,Parenting,Remote Transform and Tabs,Text Interaction,Canvas Actors,Focus Navigation,Viewport and Scroll,Actor Property Keys,Timeline Editing,Timeline Workflow,Spatial Viewport")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: await Shortcuts(); break;
                case 1: await ChildLinks(); break;
                case 2: await InputPriority(); break;
                case 3: RevealOverlaps(); break;
                case 4: ObstructionVisibility(); break;
                case 5: await Layers(); break;
                case 6: await InlineKeys(); break;
                case 7: await MultiEdit(); break;
                case 8: await InspectorTabs(); break;
                case 9: await KeyframeLayout(); break;
                case 10: await CurvesAndComponents(); break;
                case 11: await TemplatesNoiseSplit(); break;
                case 12: await Sections(); break;
                case 13: await Parenting(); break;
                case 14: await RemoteAndTabs(); break;
                case 15: await TextInteraction(); break;
                case 16: await CanvasActors(); break;
                case 17: await FocusNavigation(); break;
                case 18: await ViewportAndScroll(); break;
                case 19: await ActorPropertyKeyframes(); break;
                case 20: await TimelineEditing(); break;
                case 21: await TimelineWorkflow(); break;
                case 22: await SpatialViewport(); break;
                default: throw new InvalidOperationException("Unknown scene controls fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        if (Suite >= 15)
        {
            for (int frame = 0; frame < 3; frame++)
            {
                await Frame();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        GD.Print($"SCENE_CONTROLS suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    private ActorTimelineEditor Editor()
    {
        var editor = new ActorTimelineEditor { Size = new Vector2(1000, 300) };
        AddChild(editor);
        return editor;
    }

    private async Task SendKey(Key code, bool control = false, bool shift = false)
    {
        using var down = new InputEventKey { Keycode = code, PhysicalKeycode = code, CtrlPressed = control, ShiftPressed = shift, Pressed = true };
        using var up = (InputEventKey)down.Duplicate();
        up.Pressed = false;
        Input.ParseInputEvent(down);
        Input.ParseInputEvent(up);
        await Frame();
    }

    private async Task Shortcuts()
    {
        var editor = Editor();
        var tree = new ActorSceneTree();
        AddChild(tree);
        tree.setup(editor.model, editor.registry);
        var model = editor.model;
        try
        {
            model.create_actor(editor.registry.get_definition("point_3d")!, 0);
            await Frame();
            tree.GrabFocus();
            await SendKey(Key.D, control: true);
            Check(model.actors.Count == 2, "Ctrl+D duplicates the actor with scene tree focus");
            await SendKey(Key.Z, control: true);
            Check(model.actors.Count == 1, "Ctrl+Z undoes duplicate");
            await SendKey(Key.Z, control: true, shift: true);
            Check(model.actors.Count == 2, "Ctrl+Shift+Z redoes duplicate");
            await SendKey(Key.A, control: true);
            Check(model.selected_ids.Count == 2, "Ctrl+A selects actors");
            await SendKey(Key.P);
            Check(model.actors.Any(actor => !string.IsNullOrEmpty(actor.parent_id)), "P parents selected actors");
            await SendKey(Key.P, shift: true);
            Check(model.actors.All(actor => string.IsNullOrEmpty(actor.parent_id)), "Shift+P unparents actors");
            await SendKey(Key.C, control: true);
            Check(editor._actor_clipboard.Count == 2, "Ctrl+C copies actors");
            await SendKey(Key.V, control: true);
            Check(model.actors.Count == 4, "Ctrl+V pastes actors");
            await SendKey(Key.Backspace);
            Check(model.actors.Count == 2, "Backspace deletes the pasted selection");
        }
        finally
        {
            model.history.ClearHistory();
            tree.QueueFree();
            editor.QueueFree();
            await Frame();
        }
    }

    private async Task ChildLinks()
    {
        var editor = Editor();
        var model = editor.model;
        var definition = editor.registry.get_definition("point_3d")!;
        var a = model.create_actor(definition, 1)!;
        model.selected_layer = 1;
        var b = model.create_actor(definition, 1)!;
        model.selected_layer = 2;
        var c = model.create_actor(definition, 1)!;
        var tree = new ActorSceneTree();
        AddChild(tree);
        const string saved = "user://linked_actor.tres";
        try
        {
            model.set_parent(b.actor_id, a.actor_id);
            model.set_parent(c.actor_id, b.actor_id);
            model.set_timeline_children_linked(a.actor_id, true);
            model.set_timeline_children_linked(b.actor_id, true);
            model.set_timeline_children_visible(a.actor_id, false);
            var ids = new Godot.Collections.Array<string> { a.id, b.id };
            Check(model.linked_clip_ids(ids).Count == 3, "Nested links include hidden grandchildren once");
            model.move_clip(a.id, 2);
            Check(CloseTo(b.start_time, 2) && CloseTo(c.start_time, 2), "Movement propagates through nested links");
            model.history.Undo();
            tree.setup(model, editor.registry);
            await Frame();
            await Frame();
            Check(tree._items[a.actor_id].As<TreeItem>().GetButtonCount(0) == 2, "Parent rows show collapse and link controls");
            Check(tree._items[c.actor_id].As<TreeItem>().GetButtonCount(0) == 0, "Leaf rows omit child controls");
            model.select(a.id);
            var canvas = editor.canvas!;
            canvas.snap_enabled = false;
            canvas.magnet_enabled = false;
            Rect2 rect = canvas.clip_rect(model._index_of(a.id));
            using var press = new InputEventMouseButton {
                ButtonIndex = MouseButton.Left, Pressed = true, Position = new Vector2(rect.End.X - 2, rect.GetCenter().Y)
            };
            canvas._GuiInput(press);
            Check(canvas._drag_ids.Count == 3, "Timeline gesture includes linked hidden descendants");
            canvas.update_drag(press.Position.X - canvas.pixels_per_second);
            Check(canvas.preview_valid, "Linked right trim previews remain valid");
            canvas.finish_drag();
            Check(CloseTo(a.duration, 4) && CloseTo(b.duration, 4) && CloseTo(c.duration, 4), "Right trim propagates to linked descendants");
            model.history.Undo();
            Check(CloseTo(a.duration, 5) && CloseTo(c.duration, 5), "Trim undoes as a single operation");
            editor.end_input!.Value = 5;
            Check(CloseTo(a.duration, 4) && CloseTo(c.duration, 4), "Clip timing dialog trims linked descendants");
            model.history.Undo();

            var data = model.actor_for_id(a.actor_id)!;
            Check(ResourceSaver.Save(data, saved) == Error.Ok, "Actor link state can be saved");
            using var loaded = ResourceLoader.Load<ActorData>(saved, cacheMode: ResourceLoader.CacheMode.Ignore);
            using var copied = loaded.copy_actor();
            Check(loaded.link_timeline_children && copied.link_timeline_children, "Reopening and duplication retain links");
        }
        finally
        {
            DirAccess.RemoveAbsolute(saved);
            model.history.ClearHistory();
            tree.QueueFree();
            editor.QueueFree();
            await Frame();
        }
    }

    private static bool CloseTo(double left, double right) => Math.Abs(left - right) < 0.0001;

    private async Task InputPriority()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1100, 700);
        var filesystem = new ProjectFileBrowser { _display_generation = 2 };
        var row = GD.Load<PackedScene>("res://CustomNodes/ExpandableButton/ExpandableButton.tscn").Instantiate<ExpandableButtonControl>();
        AddChild(row);
        Texture2D texture = FileOperations.file_colored_texture();
        filesystem._apply_button_thumbnail(row, texture, 1);
        Check(row.icon != texture, "Stale jobs cannot update current thumbnails");
        filesystem._apply_button_thumbnail(row, texture, 2);
        Check(row.icon == texture, "Matching jobs update the current row thumbnail");
        Variant target = row;
        row.Free();
        filesystem._apply_button_thumbnail(target, texture, 2);
        Check(!IsInstanceValid(row), "Freed rows are ignored");
        filesystem.Free();

        var editor = Editor();
        editor.Position = new Vector2(0, 300);
        editor.Size = new Vector2(1000, 230);
        await Frame();
        await Frame();
        editor.model.selected_layer = 6;
        var clip = editor.model.create_actor(editor.registry.get_definition("point_3d")!, 20)!;
        var horizontal = editor.h_scroll!;
        var vertical = editor.v_scroll!;
        horizontal.Value = 10;
        vertical.Value = 230;
        double x = horizontal.Value;
        double y = vertical.Value;
        Check(y > 0, "The timeline can scroll down");
        editor.model.focus_actor(clip.actor_id);
        Check(CloseTo(vertical.Value, y) && CloseTo(editor.canvas!.scroll_rows, y), "Actor focus preserves vertical scroll");
        Check(CloseTo(horizontal.Value, x), "Actor focus preserves horizontal scroll");
        editor.model.focus_parent();
        Check(CloseTo(vertical.Value, y), "Unfocus preserves vertical scroll");

        var number = new DragNumber { Step = 0.01, Position = new Vector2(25, 25), CustomMinimumSize = new Vector2(160, 32) };
        var cover = new Panel { Position = new Vector2(20, 20), Size = new Vector2(180, 50), ZIndex = 100 };
        AddChild(number);
        AddChild(cover);
        try
        {
            await Frame();
            await Frame();
            using var click = new InputEventMouseButton {
                ButtonIndex = MouseButton.Left, Pressed = true, Position = number.GetLineEdit().GetGlobalRect().GetCenter()
            };
            window.PushInput(click);
            Check(!number._pressed, "A covered input cannot steal the foreground panel click");
            using var up = (InputEventMouseButton)click.Duplicate();
            up.Pressed = false;
            window.PushInput(up);
            cover.Hide();
            window.PushInput(click);
            Check(number._pressed, "The exposed input starts dragging through GUI input");
            using var motion = new InputEventMouseMotion { Position = click.Position + new Vector2(8, 0) };
            window.PushInput(motion);
            Check(number.dragging && CloseTo(number.Value, 0.2), "GUI-started drag previews numbers");
            up.Position = motion.Position;
            window.PushInput(up);
            Check(!number._pressed && !number.dragging, "Drag releases cleanly");
        }
        finally
        {
            editor.model.history.ClearHistory();
            cover.QueueFree();
            number.QueueFree();
            editor.QueueFree();
            await Frame();
        }
    }

    private void RevealOverlaps()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var model = new ActorTimeline();
        var definition = registry.get_definition("point_3d")!;
        var a = model.create_actor(definition, 0)!;
        var c = model.create_actor(definition, 6)!;
        var d = model.create_actor(definition, 18)!;
        var b = model.create_actor(definition, 12)!;
        try
        {
            model.set_parent(c.actor_id, a.actor_id);
            model.set_parent(d.actor_id, a.actor_id);
            model.set_timeline_children_visible(a.actor_id, false);
            model.move_clip(c.id, b.start_time, b.layer);
            model.move_clip(d.id, b.start_time, 1);
            var blocker = model.create_actor(definition, b.start_time)!;
            model.move_clip(blocker.id, b.start_time, 1);
            Check(c.start_time == b.start_time && c.layer == b.layer, "Hidden branches can overlap overview actors");
            int hiddenC = c.layer, hiddenD = d.layer, bLayer = b.layer, blockerLayer = blocker.layer;
            double cTime = c.start_time, dTime = d.start_time, duration = c.duration;
            string parent = model.actor_for_id(c.actor_id)!.parent_id;
            model.set_timeline_children_visible(a.actor_id, true);
            int revealedC = c.layer, revealedD = d.layer;
            using var placement = new Godot.Collections.Dictionary();
            Check(model.can_place_group(placement), "Revealing branches resolves all new overlaps");
            Check(c.layer != hiddenC && d.layer != hiddenD, "Conflicting children relocate to free layers");
            Check(b.layer == bLayer && blocker.layer == blockerLayer, "Existing overview actors keep their layers");
            Check(c.start_time == cTime && d.start_time == dTime && c.duration == duration &&
                model.actor_for_id(c.actor_id)!.parent_id == parent, "Reveal preserves timing and hierarchy");
            model.undo();
            Check(!model.actor_for_id(a.actor_id)!.show_timeline_children && c.layer == hiddenC && d.layer == hiddenD,
                "One undo restores visibility and the original layers");
            model.redo();
            Check(model.actor_for_id(a.actor_id)!.show_timeline_children && c.layer == revealedC &&
                d.layer == revealedD && model.can_place_group(placement), "One redo restores the repaired layout");
            model.set_timeline_children_visible(a.actor_id, false);
            Check(c.layer == revealedC && d.layer == revealedD, "Collapsing leaves valid layers in place");
            model.undo();
            Check(model.actor_for_id(a.actor_id)!.show_timeline_children && c.layer == revealedC, "Collapse is undoable");
        }
        finally { model.history.ClearHistory(); }
    }

    private void ObstructionVisibility()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("point_3d")!;
        using var model = new ActorTimeline();
        var parent = model.create_actor(definition, 0)!;
        var focused = model.create_actor(definition, 6)!;
        var child = model.create_actor(definition, 12)!;
        var nested = model.create_actor(definition, 18)!;
        var hidden = model.create_actor(definition, 24)!;
        var sibling = model.create_actor(definition, 30)!;
        bool Visible(ActorClip clip) => model.hidden_clip_obstructs_view(model._index_of(clip.id));
        try
        {
            model.set_parent(focused.actor_id, parent.actor_id);
            model.set_parent(child.actor_id, focused.actor_id);
            model.set_parent(nested.actor_id, focused.actor_id);
            model.set_parent(hidden.actor_id, nested.actor_id);
            model.set_parent(sibling.actor_id, parent.actor_id);
            model.set_timeline_children_visible(nested.actor_id, false);
            model.focus_actor(focused.actor_id);
            Check(!Visible(hidden), "Blocker for an unselected child stays hidden");
            Check(Visible(parent) && Visible(sibling), "Selecting an actor reveals its parent and sibling blockers");
            model.select(nested.id);
            Check(Visible(hidden), "Selecting a child reveals its descendant blocker");
            model.select(child.id);
            Check(!Visible(hidden), "Changing selection hides irrelevant blockers immediately");
            model.select(nested.id, true);
            Check(Visible(hidden), "Any affected actor in a multi-selection reveals the blocker");
            model.select("");
            Check(Visible(parent) && Visible(sibling), "Common blockers appear with no selection");
            Check(!Visible(hidden), "Partial blockers stay hidden with no selection");
            Check(!model.can_place(nested.id, hidden.start_time, nested.duration, hidden.layer), "Hidden blockers still prevent collisions");
            model.focus_actor(child.actor_id);
            model.select("");
            Check(Visible(parent), "A single-actor view displays shared ancestor blockers");
            model.create_section();
            Check(!Visible(parent), "An empty section has no blockers");
        }
        finally { model.history.ClearHistory(); }
    }

    private async Task Layers()
    {
        var editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
        AddChild(editor);
        editor.Size = new Vector2(850, 350);
        try
        {
            await Frame();
            await Frame();
            editor.create_actor(0);
            editor.create_actor(0);
            var model = editor.model;
            var canvas = editor.canvas!;
            var a = model.clips[0];
            var b = model.clips[1];
            Check(a.layer == 0 && b.layer == 0 && b.start_time == 5, "Creation fills the next free time on this layer");
            Check(canvas.clip_rect(0).Position.Y == canvas.clip_rect(1).Position.Y, "Clips draw on a shared row");
            model.move_clip(b.id, 1, 0);
            Check(b.start_time == 5, "An overlapping move snaps after the previous clip");
            model.trim_clip(a.id, 0, 6);
            Check(a.duration == 5, "The model rejects overlapping trims");

            using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
            using var motion = new InputEventMouseMotion();
            void Drag(Vector2 delta)
            {
                press.Position = canvas.clip_rect(1).Position + new Vector2(20, 12);
                canvas._GuiInput(press);
                motion.Position = canvas.GetGlobalTransformWithCanvas() * (press.Position + delta);
                canvas._Input(motion);
            }
            Drag(new Vector2(-260, 48));
            Check(canvas.preview_layer == 1 && canvas.preview_valid, "Vertical drag previews a different layer");
            canvas.finish_drag();
            Check(b.layer == 1 && b.start_time == 1, "Drop commits layer and time together");
            editor.undo();
            Check(b.layer == 0 && b.start_time == 5, "One undo restores layer and time");
            editor.redo();
            Check(b.layer == 1 && b.start_time == 1, "Redo restores layer and time");
            Drag(new Vector2(0, -48));
            Check(canvas.preview_valid && canvas.preview_time == 5, "Overlapping drag preview snaps to a free edge");
            canvas.finish_drag();
            Check(b.layer == 0 && b.start_time == 5, "Drop commits the snapped placement");
            editor.undo();
            Check(b.layer == 1 && b.start_time == 1, "Undo restores the pre-snap placement");
            model.move_clip(a.id, 10, 0);
            Check(model.nearest_free_start(b.id, 8, 5, 0) == 5, "Left overlap snaps before the neighbor");
            Check(model.nearest_free_start(b.id, 13, 5, 0) == 15, "Right overlap snaps after the neighbor");
            editor.undo();
            model.move_clip(b.id, 5, 0);
            Check(b.layer == 0 && b.start_time == 5, "Touching edges remain valid");
        }
        finally
        {
            editor.model.history.ClearHistory();
            editor.QueueFree();
            await Frame();
        }
    }
}
