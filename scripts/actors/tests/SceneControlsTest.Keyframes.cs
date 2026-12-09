using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using Times = Godot.Collections.Array<double>;
using Strings = Godot.Collections.Array<string>;

public partial class SceneControlsTest
{
    private async Task InlineKeys()
    {
        var editor = Editor();
        editor.Size = new Vector2(1200, 280);
        var model = editor.model;
        var definition = editor.registry.get_definition("point_3d")!;
        var clip = model.create_actor(definition, 3)!;
        var actor = model.actor_for_id(clip.actor_id)!;
        var canvas = editor.canvas!;
        canvas.playhead = 3;
        model.playhead_time = 3;
        var inspector = new ActorInspector();
        AddChild(inspector);
        inspector.setup(model, editor.registry);
        try
        {
            await Frame();
            await Frame();
            var diamond = inspector.fields.FindChild("position_keyframe", owned: false) as Button;
            Check(diamond != null, "Position has a keyframe display toggle");
            if (diamond == null) return;
            void Toggle(Button button, bool enabled)
            {
                button.SetPressedNoSignal(enabled);
                button.EmitSignal(BaseButton.SignalName.Pressed);
            }
            string[] position = { "position" };
            Toggle(diamond, true);
            Check(model.overlay_path.SequenceEqual(position) && model.overlay_actor_id == actor.id, "Diamond enables the property overlay");
            Check(diamond.HasThemeStyleboxOverride("pressed") && diamond.ButtonPressed, "Active diamond uses a highlighted pressed style");
            ActorAnimationTrack Track() => actor.animation_track(position)!;
            Check(Track().keys.Count == 1, "First activation creates an initial key");
            Check(editor.keyframe_view?.Visible == false, "Diamond leaves the normal timeline visible");
            var insert = (Button)inspector.fields.FindChild("position_insert_keyframe", owned: false);
            canvas.EmitSignal(ActorTimelineCanvas.SignalName.time_selected, 4.0);
            insert.EmitSignal(BaseButton.SignalName.Pressed);
            Check(Track().keys.Count == 2, "Insert adds an unchanged value at the playhead");
            model.edit_property(actor, definition, "position", Vector3.One);
            Check(Track().key_at(1)?.value.AsVector3() == Vector3.One, "Changing an animated property updates the key at the playhead");
            var scale = (Button)inspector.fields.FindChild("scale_keyframe", owned: false);
            Toggle(scale, true);
            Check(model.overlay_path.SequenceEqual(new[] { "scale" }), "Another diamond replaces the displayed property");
            Check(!diamond.ButtonPressed, "The previous diamond switches off");
            Toggle(scale, false);
            Check(model.overlay_path.Length == 0 && Track().keys.Count == 2, "Turning off the overlay keeps its animation");
            Toggle(diamond, true);
            var overlay = canvas.GetNode<ActorKeyframeCanvas>("PropertyKeyframeOverlay");
            Check(overlay.displayed_tracks().Count == 1, "The inline overlay displays one track");

            var key = Track().keys[0];
            string id = key.id;
            Vector2 global = overlay.GetGlobalTransform() * overlay.key_position(key, 0);
            using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = global, GlobalPosition = global };
            overlay._Input(press);
            Check(overlay._dragging, "Inline key captures the drag rather than moving the actor");
            using var motion = new InputEventMouseMotion { Position = global + new Vector2((float)canvas.pixels_per_second * 0.5f, 0) };
            overlay._Input(motion);
            Check(model.keyframe_for_id(actor, id)?.time == 0.5, "Dragging moves the inline key live");
            using var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left };
            overlay._Input(release);
            model.undo();
            Check(model.keyframe_for_id(actor, id)?.time == 0, "One undo restores the dragged key");

            editor.set_keyframe_view(true);
            await Frame();
            var ruler = editor.keyframe_editor!.ruler!;
            Vector2 At(double time) => new((float)(ActorTimelineCanvas.label_width() + time * canvas.pixels_per_second), 10);
            press.Position = At(5);
            press.GlobalPosition = ruler.GetGlobalTransform() * press.Position;
            ruler._GuiInput(press);
            Check(canvas.playhead == 5, "The keyframe ruler sets the playhead");
            motion.Position = ruler.GetGlobalTransform() * At(6);
            ruler._Input(motion);
            Check(canvas.playhead == 6 && model.playhead_time == 6, "The keyframe ruler scrubs continuously");
            ruler._Input(release);
            Check(!ruler._scrubbing, "Release ends scrubbing");
            Check(editor.GetCombinedMinimumSize().Y < 190, "The compact timeline can shrink below its old minimum height");
        }
        finally
        {
            model.history.ClearHistory();
            inspector.QueueFree();
            editor.QueueFree();
            await Frame();
        }
    }

    private async Task MultiEdit()
    {
        var editor = Editor();
        editor.Size = new Vector2(1100, 350);
        var model = editor.model;
        var firstClip = model.create_actor(editor.registry.get_definition("point_3d")!, 0)!;
        var secondClip = model.create_actor(editor.registry.get_definition("basic_shape")!, 10)!;
        var first = model.actor_for_id(firstClip.actor_id)!;
        var second = model.actor_for_id(secondClip.actor_id)!;
        Vector3 original = Vector3.One * 2;
        second.set_value("position", original);
        model.set_selection(new Strings { firstClip.id, secondClip.id }, secondClip.id);
        var inspector = new ActorInspector();
        AddChild(inspector);
        inspector.setup(model, editor.registry);
        try
        {
            using var position = new StringName("position");
            Vector3 Position(ActorData actor) => actor.get_value(position).AsVector3();
            bool AtOriginal() => Position(first) == Vector3.Zero && Position(second) == original;
            var batch = inspector.property_batch;
            batch.edit(second, position, Vector3.One * 7);
            Check(Position(first) == Vector3.One * 7 && Position(second) == Vector3.One * 7, "A common property applies across selected actor types");
            model.undo();
            Check(AtOriginal(), "One undo restores the two distinct actor values");
            batch.preview(second, position, Vector3.One * 9);
            Check(Position(first) == Vector3.One * 9, "Multi-actor drag previews live");
            batch.preview(second, position, original);
            Check(AtOriginal(), "Cancelling a preview restores distinct original values");
            batch.preview(second, position, Vector3.One * 9);
            batch.finish(second, position, original, Vector3.One * 10);
            model.undo();
            Check(AtOriginal(), "Multi-actor drag is one undo action");

            model.select(firstClip.id);
            string[] path = { "position" };
            model.playhead_time = 0;
            model.add_keyframe(first, path, "Position", new Vector3(0, 1, 2));
            model.playhead_time = 2;
            model.add_keyframe(first, path, "Position", new Vector3(4, 5, 6));
            var track = first.animation_track(path)!;
            string a = track.keys[0].id, b = track.keys[1].id;
            ActorKeyframe Key(string id) => model.keyframe_for_id(first, id)!;
            var keys = editor.keyframe_editor!;
            keys.lanes!.selected_keys = new Strings { a, b };
            keys._change_keys(a, new Settings { ["value"] = new Vector3(3, 0, 0) }, false, 0);
            Check(Key(a).value.AsVector3() == new Vector3(3, 1, 2) && Key(b).value.AsVector3() == new Vector3(3, 5, 6),
                "Component edit preserves every key's other components");
            model.undo();
            keys._change_keys(a, new Settings { ["time"] = 1.0 });
            Check(Key(a).time == 1 && Key(b).time == 3, "Multi-key time edits preserve spacing");
            model.undo();
            keys._change_keys(a, new Settings { ["value_curve"] = ActorValueCurve.preset("Ease") });
            Check(Key(a).value_curve != null && Key(b).value_curve != null, "Curve changes apply to all selected keys");
            model.undo();

            var canvas = editor.canvas!;
            canvas.magnet_enabled = true;
            var moving = new Times { 0 };
            Check(CloseTo(canvas.magnetic_delta(9.94, moving, new Strings { firstClip.id }), 10), "Magnet snaps clips to other clip edges");
            Check(CloseTo(canvas.magnetic_delta(1.96, moving, new Strings(), new Strings { a }, true), 2), "Keyframe view snaps to other displayed keys");
            Check(CloseTo(canvas.magnetic_delta(1.96, moving), 1.96), "Normal timeline ignores hidden keys");
            model.overlay_actor_id = first.id;
            model.overlay_path = path;
            Check(CloseTo(canvas.magnetic_delta(1.96, moving, new Strings(), new Strings { a }), 2), "Magnet uses visible property keys");
            Check(CloseTo(canvas.magnetic_delta(1.96, moving, new Strings(), new Strings { a, b }), 1.96), "Magnet excludes moving keys");
            canvas.magnet_enabled = false;
            Check(CloseTo(canvas.magnetic_delta(9.94, moving), 9.94), "Magnet toggle disables magnetic snapping");
            canvas.playhead = 0;
            editor.toggle_playback();
            editor._Process(0.5);
            Check(editor.playing && canvas.playhead == 0.5 && model.playhead_time == 0.5, "Playback advances and evaluates timeline time");
            editor.toggle_playback();
            editor._Process(0.5);
            Check(!editor.playing && canvas.playhead == 0.5, "Pause stops the playhead");
        }
        finally
        {
            model.history.ClearHistory();
            inspector.QueueFree();
            editor.QueueFree();
            await Frame();
        }
    }

    private async Task KeyframeLayout()
    {
        var split = new VSplitContainer { Size = new Vector2(1200, 800) };
        AddChild(split);
        var viewport = new Control { CustomMinimumSize = new Vector2(0, 100), SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        var editor = new ActorTimelineEditor { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        split.AddChild(viewport);
        split.AddChild(editor);
        var model = editor.model;
        try
        {
            await Frame();
            await Frame();
            var clip = model.create_actor(editor.registry.get_definition("point_3d")!, 0)!;
            await Frame();
            var actor = model.actor_for_id(clip.actor_id)!;
            Vector2 minimum = editor.GetCombinedMinimumSize();
            float height = viewport.Size.Y;
            for (int index = 0; index < 20; index++)
                model.add_keyframe(actor, new[] { $"test_{index}" }, $"Track {index}", 0.0);
            await Frame();
            await Frame();
            var keyView = editor.keyframe_view!;
            var actorView = editor.actor_view!;
            Check(!keyView.Visible, "Adding keys leaves the current timeline view in place");
            Check(editor.GetCombinedMinimumSize() == minimum, "Tracks preserve the timeline minimum size");
            Check(CloseTo(viewport.Size.Y, height), "Adding keys leaves viewport height unchanged");
            editor.set_keyframe_view(true);
            await Frame();
            await Frame();
            Check(keyView.Visible && !actorView.Visible, "Keyframes replace actors in the same timeline area");
            Check(editor.GetCombinedMinimumSize().Y <= minimum.Y, "Opening many tracks preserves the minimum size");
            Check(viewport.Size.Y >= height, "Keyframe mode preserves viewport height");
            var keys = editor.keyframe_editor!;
            var lanes = keys.lanes!;
            var ruler = keys.ruler!;
            var tracks = keys.track_scroll!;
            var details = keys.detail_scroll!;
            Check(lanes.Size.Y > lanes.GetParent<Control>().Size.Y, "Long keyframe content scrolls inside the timeline");
            Check(editor.breadcrumb_panel?.Visible == false, "Keyframe view hides hierarchy breadcrumbs");
            Vector2 rulerPosition = ruler.GlobalPosition, detailsPosition = details.GlobalPosition;
            tracks.ScrollVertical = 100;
            await Frame();
            Check(ruler.GlobalPosition == rulerPosition, "The ruler stays pinned");
            Check(details.GlobalPosition == detailsPosition, "Key properties stay pinned");
            Check(details.Position.Y + details.Size.Y <= keys.Size.Y + 1, "Key properties fit the timeline");
            Check(tracks.ClipContents, "Tracks are clipped between ruler and properties");
            lanes.selected_keys = new Strings { actor.animation_tracks[0].keys[0].id };
            keys._build_details();
            await Frame();
            await Frame();
            Check(details.Size.Y <= 36, "Key properties occupy a slim single row");
            foreach (float testHeight in new[] { 160f, 300f, 500f })
            {
                editor.Size = new Vector2(editor.Size.X, testHeight);
                await Frame();
                await Frame();
                Check(tracks.Position.Y >= ruler.Position.Y + ruler.Size.Y - 1, "Track area starts below the ruler");
                Check(tracks.Position.Y + tracks.Size.Y <= details.Position.Y + 1, "Track area ends before properties");
                Check(details.Position.Y + details.Size.Y <= keys.Size.Y + 1, "Properties remain inside on resize");
            }
            double oldHeight = lanes.track_height();
            editor.y_zoom!.Value *= 2;
            await Frame();
            Check(CloseTo(lanes.track_height(), oldHeight * 2), "Y scale controls track height");
            Check(CloseTo(lanes.CustomMinimumSize.Y, lanes.track_height() * 20), "Y scale updates the scroll extent");

            tracks.ScrollVertical = 0;
            await Frame();
            var first = actor.animation_tracks[0].keys[0];
            var second = actor.animation_tracks[1].keys[0];
            Vector2 start = lanes.key_position(first, 0) + new Vector2(30, -10);
            Vector2 finish = lanes.key_position(second, 1) + new Vector2(-5, 10);
            Vector2 globalStart = lanes.GetGlobalTransform() * start;
            Vector2 globalEnd = lanes.GetGlobalTransform() * finish;
            using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = start, GlobalPosition = globalStart };
            using var move = new InputEventMouseMotion { Position = globalEnd };
            using var up = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = globalEnd };
            lanes._GuiInput(press);
            Check(lanes.box_selecting && !keys._editing, "Empty-space drag starts box selection");
            lanes._Input(move);
            Check(lanes.selected_keys.Count == 2 && lanes.selected_keys.Contains(first.id) && lanes.selected_keys.Contains(second.id),
                "A box selects keys across multiple tracks");
            lanes._Input(up);
            Check(!lanes.box_selecting, "Release finishes box selection");
            press.CtrlPressed = move.CtrlPressed = up.CtrlPressed = true;
            lanes._GuiInput(press);
            lanes._Input(move);
            lanes._Input(up);
            Check(lanes.selected_keys.Count == 0, "Ctrl box selection removes enclosed keys");
            press.CtrlPressed = move.CtrlPressed = false;
            press.ShiftPressed = move.ShiftPressed = true;
            lanes._GuiInput(press);
            lanes._Input(move);
            using var cancel = new InputEventKey { Keycode = Key.Escape, Pressed = true };
            lanes._Input(cancel);
            Check(lanes.selected_keys.Count == 0 && !lanes.box_selecting, "Escape restores selection to its pre-drag state");
            keys.EmitSignal(ActorKeyframeEditor.SignalName.close_requested);
            model.set_selection(new Strings());
            model.select(clip.id);
            await Frame();
            Check(!keyView.Visible && actorView.Visible, "Reselecting the actor keeps the keyframe view closed");
            Check(editor.breadcrumb_panel?.Visible == true, "Actor view restores hierarchy breadcrumbs");
            Check(actor.animation_tracks.Count == 20, "Closing keyframe view preserves all tracks");
            model.undo();
            Check(actor.animation_tracks.Count == 19, "View switching preserves edit history");
            model.redo();
            Check(actor.animation_tracks.Count == 20, "Redo restores the keyframe track");
        }
        finally
        {
            model.history.ClearHistory();
            split.QueueFree();
            await Frame();
        }
    }

    private async Task CurvesAndComponents()
    {
        var editor = Editor();
        var model = editor.model;
        var definition = editor.registry.get_definition("point_3d")!;
        var clip = model.create_actor(definition, 0)!;
        var actor = model.actor_for_id(clip.actor_id)!;
        string[] path = { "position" };
        try
        {
            model.playhead_time = 0;
            model.add_keyframe(actor, path, "Transform / Position", Vector3.Zero);
            model.playhead_time = 4;
            model.add_keyframe(actor, path, "Transform / Position", new Vector3(8, 4, 2));
            ActorAnimationTrack Track() => actor.animation_track(path)!;
            Vector3 Sample(double time) => ActorAnimation.sampled_value(actor, path, time).AsVector3();
            string id = Track().keys[0].id;
            Check(Track().sample(2).AsVector3() == new Vector3(4, 2, 1), "New keys interpolate linearly by default");
            using var quadratic = ActorValueCurve.preset("Quadratic");
            model.edit_keyframe(actor, id, new Settings { ["value_curve"] = quadratic });
            var eased = new Vector3(2, 1, 0.5f);
            Check(Track().sample(2).AsVector3().IsEqualApprox(eased), "The outgoing curve controls interpolation to the next key");
            Check(Track().sample(4).AsVector3() == new Vector3(8, 4, 2), "Easing preserves the exact right key value");
            quadratic.SetPointValue(1, 0.9f);
            Check(CloseTo(Track().keys[0].value_curve!.Sample(0.5f), 0.25), "A key stores its own curve copy");
            model.undo();
            Check(Track().sample(2).AsVector3() == new Vector3(4, 2, 1), "Curve edits undo");
            model.redo();
            Check(Track().sample(2).AsVector3().IsEqualApprox(eased), "Curve edits redo");
            foreach (string preset in new[] { "Linear", "Exponential", "Quadratic", "Ease out", "Smoothstep", "Sine", "Step" })
            {
                using var template = ActorValueCurve.preset(preset);
                Check(CloseTo(template.Sample(0), 0) && CloseTo(template.Sample(1), 1), $"{preset} anchors both endpoints");
            }
            model.separate_track(actor, path);
            Check(actor.animation_tracks.Count == 3, "Vector3 separates into three tracks");
            Check(Sample(2).IsEqualApprox(eased), "Separated tracks retain the composite easing");
            model.edit_keyframe(actor, actor.animation_tracks[0].keys[1].id, new Settings { ["value"] = 12.0 });
            Check(Sample(4) == new Vector3(12, 4, 2), "Editing X leaves Y and Z intact");
            editor.canvas!.playhead = 2;
            model.playhead_time = 2;
            Vector3 previous = Sample(2);
            model.preview_property(actor, definition, "position", previous + Vector3.Right);
            Check(Sample(2) == previous + Vector3.Right, "Inspector previews separate tracks as a composite");
            model.commit_property_preview(actor, definition, "position", previous, previous + Vector3.Right);
            Check(actor.animation_tracks[0].key_at(2) != null && actor.animation_tracks[1].key_at(2) == null,
                "Inspector inserts keys on changed components only");
            model.undo();
            Check(actor.animation_tracks[0].key_at(2) == null, "A separated property edit undoes in one step");

            model.overlay_actor_id = actor.id;
            model.overlay_path = path;
            model.EmitSignal(ActorTimeline.SignalName.changed);
            await Frame();
            var overlay = editor.property_overlay!;
            Check(overlay.displayed_tracks().Count == 3, "Property diamond displays every component track");
            Check(overlay.key_position(actor.animation_tracks[0].keys[0], 0).Y <
                overlay.key_position(actor.animation_tracks[2].keys[0], 2).Y, "Component diamonds are staggered vertically");
            var keyEditor = editor.keyframe_editor!;
            keyEditor.lanes!.selected_keys = new Strings { actor.animation_tracks[0].keys[0].id };
            keyEditor._build_details();
            Check(keyEditor.details!.GetChildren().OfType<Button>().Any(button => button.Text == "Unseparate"),
                "Component keys offer Unseparate");
            model.unseparate_track(actor, path);
            Check(actor.animation_tracks.Count == 1 && Track().component == -1, "Unseparate restores one track");
            Check(Sample(4) == new Vector3(12, 4, 2), "Unseparate retains component key values");
            model.undo();
            Check(actor.animation_tracks.Count == 3, "Unseparate undo restores independent tracks");

            string[] colorPath = { "test_color" };
            actor.set_value("test_color", Colors.Black);
            model.playhead_time = 0;
            var color = new Color(0.1f, 0.2f, 0.3f, 0.4f);
            model.add_keyframe(actor, colorPath, "Color", color);
            model.separate_track(actor, colorPath);
            Check(actor.animation_tracks.Count(track => track.path.SequenceEqual(colorPath)) == 4 &&
                ActorAnimation.sampled_value(actor, colorPath, 0).AsColor() == color, "RGBA separates into four editable tracks");
            const string savePath = "user://curve_components.tres";
            try
            {
                Check(ResourceSaver.Save(actor, savePath) == Error.Ok, "Save an actor with component curves");
                using var loaded = ResourceLoader.Load<ActorData>(savePath, cacheMode: ResourceLoader.CacheMode.Ignore);
                var restored = loaded.animation_track(path);
                Check(restored?.component == 0 && restored.keys[0].value_curve != null, "Curve and component metadata survive reopening");
            }
            finally { DirAccess.RemoveAbsolute(savePath); }

            string graphId = actor.animation_tracks[0].keys[0].id;
            keyEditor._open_curve_menu(graphId);
            await Frame();
            var popup = keyEditor.curve_popup;
            var graph = popup?.FindChildren("*", "Control", owned: false).OfType<ActorValueCurve>().FirstOrDefault();
            Check(graph?.curve != null, "The value curve opens an editable popup");
            if (graph?.curve == null) return;
            int count = graph.curve.PointCount;
            bool hadCurve = model.keyframe_for_id(actor, graphId)?.value_curve != null;
            using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
            using var move = new InputEventMouseMotion();
            using var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left };
            void Down(Vector2 point)
            {
                press.Position = point;
                press.GlobalPosition = graph.GetGlobalTransform() * point;
                graph._GuiInput(press);
            }
            void Move(Vector2 point)
            {
                move.Position = graph.GetGlobalTransform() * point;
                graph._Input(move);
            }
            Down(graph.graph_point(new Vector2(0.3f, 0.7f)));
            Check(graph.curve.PointCount == count + 1, "Clicking the curve graph inserts a point");
            Move(graph.graph_point(new Vector2(0.31f, 0.8f)));
            Check(model.keyframe_for_id(actor, graphId)?.value_curve?.PointCount == count + 1, "Dragging updates key easing live");
            graph._Input(release);
            model.undo();
            var old = model.keyframe_for_id(actor, graphId)?.value_curve;
            Check(hadCurve ? old?.PointCount == count : old == null, "Curve drag undoes as one action");
            Check(graph.curve.PointCount == count, "The open graph refreshes on undo");

            model.edit_keyframe(actor, graphId, new Settings { ["value_curve"] = ActorValueCurve.preset("Linear") });
            graph.selected_point = 0;
            Vector2 target = graph.graph_point(Vector2.Zero) + new Vector2(45, 0);
            Down(graph.tangent_position(0, 1));
            Check(graph._drag_handle == 1, "The outgoing handle starts tangent editing");
            Move(target);
            Check(CloseTo(graph.curve.GetPointRightTangent(0), 0), "Dragging horizontally flattens a tangent");
            Check(graph.curve.Sample(0.5f) < 0.5f, "A flat tangent bends the segment");
            graph._Input(release);
            model.undo();
            Check(CloseTo(graph.curve.Sample(0.5f), 0.5), "Tangent drag undoes");
            Down(graph.tangent_position(0, 1));
            Move(target);
            using var escape = new InputEventKey { Keycode = Key.Escape, Pressed = true };
            graph._Input(escape);
            Check(CloseTo(graph.curve.Sample(0.5f), 0.5), "Escape cancels tangent editing");
            Down(graph.tangent_position(0, 1));
            Move(target);
            graph._Input(release);
            float bent = graph.curve.Sample(0.5f);
            graph.reset_tangents();
            Check(CloseTo(graph.curve.Sample(0.5f), 0.5), "Reset restores a straight segment");
            Check(graph.curve.GetPointRightMode(0) == Curve.TangentMode.Linear, "Reset uses automatic linear tangents");
            model.undo();
            Check(CloseTo(graph.curve.Sample(0.5f), bent), "Tangent reset undoes");
            model.redo();
            Check(CloseTo(graph.curve.Sample(0.5f), 0.5), "Tangent reset redoes");
            popup!.Hide();
        }
        finally
        {
            model.history.ClearHistory();
            editor.QueueFree();
            await Frame();
        }
    }
}
