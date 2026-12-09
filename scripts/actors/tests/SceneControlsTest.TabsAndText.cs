using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class SceneControlsTest
{
    private async Task RemoteAndTabs()
    {
        var layout = new VBoxContainer();
        AddChild(layout);
        var tabs = new ActorSceneTabs { Name = "Tabs" };
        layout.AddChild(tabs);
        var split = new HSplitContainer { Name = "HSplitContainer" };
        layout.AddChild(split);
        split.AddChild(new Control { Name = "VSplitContainer" });
        var column = new VSplitContainer { Name = "VSplitContainer2" };
        split.AddChild(column);
        var editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
        editor.Name = "ActorTimeline";
        column.AddChild(editor);
        var view = new SubViewport { Size = new Vector2I(640, 360), OwnWorld3D = true };
        AddChild(view);
        const string scene = "user://remote_tab_scene.tres";
        const string external = "user://remote_tab_external.tres";
        try
        {
            await Frame();
            await Frame();
            Check(tabs.documents.Count == 1 && tabs.TabCount == 2, "The top tab bar starts with a scene and a plus tab");
            editor.runtime_holder = new Node3D();
            view.AddChild(editor.runtime_holder);
            var model = editor.model;
            var point = editor.registry.get_definition("point_3d")!;
            var targetClip = model.create_actor(point, 0)!;
            var target = model.actor_for_id(targetClip.actor_id)!;
            var position = new Vector3(1, 2, 3);
            target.set_value("position", position);
            target.set_value("rotation", new Vector3(5, 10, 15));
            target.set_value("scale", Vector3.One * 2);
            model.selected_layer = 1;
            var remoteClip = model.create_actor(editor.registry.get_definition("remote_transform")!, 0)!;
            var remote = model.actor_for_id(remoteClip.actor_id)!;
            var scale = new Vector3(3, 4, 5);
            remote.set_value("position", new Vector3(8, 9, 10));
            remote.set_value("rotation", new Vector3(20, 30, 40));
            remote.set_value("scale", scale);
            remote.set_value("remote_actor", target.id);
            model.EmitSignal(ActorTimeline.SignalName.changed);
            editor._evaluate_runtimes();
            var targetRuntime = editor._runtime_for_clip(targetClip.id)!;
            var remoteRuntime = editor._runtime_for_clip(remoteClip.id)!;
            Check(targetRuntime.remote_transform().Origin.IsEqualApprox(remoteRuntime.remote_transform().Origin), "Remote transform applies source world position");
            Check(target.get_value("position").AsVector3() == position, "Evaluation preserves the target's saved position");
            remote.set_value("set_position", false);
            remote.set_value("set_rotation", false);
            remote.set_value("set_scale", true);
            editor._evaluate_runtimes();
            Check(targetRuntime.remote_transform().Origin.IsEqualApprox(position), "Position and rotation can be disabled independently");
            Check(targetRuntime.remote_transform().Basis.Scale.IsEqualApprox(scale), "Remote transform can apply scale alone");

            editor.canvas!.scroll_time = 12.5;
            string targetId = target.id, remoteId = remote.id;
            tabs.CurrentTab = tabs.documents.Count;
            await Frame();
            var chooser = tabs.GetChildren().OfType<PopupPanel>().FirstOrDefault(popup => popup.Visible);
            Check(chooser != null, "Plus opens a tab-type chooser");
            chooser?.QueueFree();
            tabs.new_scene();
            Check(tabs.documents.Count == 2 && editor.model.actors.Count == 0, "New scene starts empty");
            Check(tabs.TabCount == 3, "The plus tab stays at the end");
            string shape = editor.model.create_actor(editor.registry.get_definition("basic_shape")!, 1)!.actor_id;
            tabs.CurrentTab = 0;
            Check(editor.model.actor_for_id(targetId) != null && CloseTo(editor.canvas.scroll_time, 12.5), "Returning to a tab restores actors and scroll position");
            tabs.CurrentTab = 1;
            Check(editor.model.actor_for_id(shape) != null, "The new scene keeps its own edits");
            tabs.CurrentTab = 0;
            editor.model.undo();
            Check(editor.model.actor_for_id(remoteId) == null, "Each tab preserves its own undo history");
            editor.model.redo();
            Check(editor.model.actor_for_id(remoteId) != null, "Tab-local redo survives switching");
            Check(tabs.save_current(scene) == Error.Ok, "The current tab saves a scene resource");
            int count = tabs.documents.Count;
            tabs.open_scene(scene);
            Check(tabs.documents.Count == count && tabs.current_scene_path() == scene, "Opening a scene that is already open focuses its tab");
            using var externalScene = new ActorSceneData { inspector_state = new ActorInspectorState() };
            externalScene.sections.Add(new ActorSection());
            Check(ResourceSaver.Save(externalScene, external) == Error.Ok, "Create an external scene fixture");
            tabs._filesystem_resource_opened(external);
            Check(tabs.documents.Count == count + 1 && tabs.current_scene_path() == external, "File browser opens an external scene in a new tab");
            tabs._filesystem_resource_opened(external);
            Check(tabs.documents.Count == count + 1, "Opening the file again reuses its tab");
        }
        finally
        {
            layout.QueueFree();
            view.QueueFree();
            await Frame();
            await Frame();
            DirAccess.RemoveAbsolute(scene);
            DirAccess.RemoveAbsolute(external);
        }
    }

    private async Task TextInteraction()
    {
        var editor = new ActorTimelineEditor();
        AddChild(editor);
        editor.Hide();
        var view = new SubViewport { Size = new Vector2I(1920, 1080) };
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        var offset = new Vector2(24, 24);
        var display = new TextureRect { Position = offset, Size = new Vector2(960, 540), Texture = view.GetTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
        AddChild(display);
        var covering = new Button();
        display.AddChild(covering);
        covering.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var gizmo = new ActorUIGizmo { editor = editor, display = display };
        display.AddChild(gizmo);
        var inspector = new ActorInspector();
        var model = editor.model;
        try
        {
            void Click(Vector2 local, bool pressed)
            {
                Vector2 point = local + offset;
                using var input = new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left, Pressed = pressed };
                GetTree().Root.PushInput(input, true);
            }
            void Drag(Vector2 from, Vector2 to)
            {
                Click(from, true);
                Vector2 point = to + offset;
                using var input = new InputEventMouseMotion { Position = point, GlobalPosition = point, ButtonMask = MouseButtonMask.Left };
                GetTree().Root.PushInput(input, true);
                Click(to, false);
            }
            var clip = model.create_actor(editor.registry.get_definition("basic_shape_2d")!, 0)!;
            var actor = model.actor_for_id(clip.actor_id)!;
            await Frame();
            Drag(new Vector2(480, 270), new Vector2(520, 290));
            Check(actor.get_value("position").AsVector2().IsEqualApprox(new Vector2(80, 40)), "Viewport drag maps through a scaled texture");
            model.undo();
            Check(actor.get_value("position").AsVector2() == Vector2.Zero, "Direct movement undoes");
            Check(!gizmo.GetChildren().OfType<Control>().Any(), "Transform handles need no separate toolbar");
            var runtime = (ActorUIRuntime)editor._runtime_for_clip(clip.id)!;
            var corner = gizmo.corners(runtime)[2];
            Drag(corner, corner + new Vector2(20, 15));
            Check(actor.get_value("size").AsVector2().IsEqualApprox(new Vector2(480, 300)), "Outline handle resizes layout");
            Check(actor.get_value("scale").AsVector2() == Vector2.One, "Layout resize leaves scale intact");
            model.undo();

            var fonts = ActorTextSettings.system_fonts();
            Check(fonts.Length > 0, "Font discovery returns installed families");
            AddChild(inspector);
            inspector.setup(model, editor.registry);
            var button = inspector._font_editor(inspector.fields, "Arial", Callable.From<string>(_ => { }));
            button.EmitSignal(BaseButton.SignalName.Pressed);
            var picker = button.GetChildOrNull<ActorFontPicker>(0);
            Check(picker?.options?.GetChildCount() == fonts.Length, "The font popup offers each installed family");
            if (picker?.options?.GetChildCount() > 0)
                Check(picker.options.GetChild<Button>(0).HasThemeFontOverride("font"), "Font choices preview their typefaces");
            model.selected_layer = 1;
            var textClip = model.create_actor(editor.registry.get_definition("text_2d")!, 0)!;
            var textActor = model.actor_for_id(textClip.actor_id)!;
            var text = (ActorUIRuntime)editor._runtime_for_clip(textClip.id)!;
            var field = inspector.fields.FindChild("text", owned: false) as LineEdit;
            Check(field != null, "Text inspector offers an editable text field");
            if (field == null) return;
            ulong history = model.history.GetVersion();
            field.Text = "Live";
            field.EmitSignal(LineEdit.SignalName.TextChanged, field.Text);
            Check(text.label.Text == "Live", "The viewport previews typing immediately");
            field.Text = "Live now";
            field.EmitSignal(LineEdit.SignalName.TextChanged, field.Text);
            Check(model.history.GetVersion() == history, "Typing previews create no history entries");
            field.EmitSignal(Control.SignalName.FocusExited);
            Check(model.history.GetVersion() == history + 1, "A typing session commits as one edit");
            model.undo();
            Check(textActor.get_value("text").AsString() == "Text", "Undo restores original text");
            Check(ActorAnimationTrack.interpolate_text("AB", "ABCDEF", 0.5) == "ABCD", "Text progressively adds a suffix");
            Check(ActorAnimationTrack.interpolate_text("AB", "XYZ", 0.4) == "", "Replacing text deletes previous letters first");
            Check(ActorAnimationTrack.interpolate_text("AB", "XYZ", 0.6) == "X", "Then replacement letters appear");
            Check(ActorAnimationTrack.interpolate_text("ABCDEF", "AB", 0.5) == "ABCD", "Shorter text progressively loses its suffix");
            Check(ActorAnimationTrack.interpolate_text("AB", "ABe\u0301Z", 0.5) == "ABe\u0301",
                "Accented letters appear as whole characters");
            Check(ActorAnimationTrack.interpolate_text("🧑‍🎨!", "?", .34) == "🧑‍🎨" &&
                ActorAnimationTrack.interpolate_text("🧑‍🎨!", "?", .67) == "",
                "Deleting text preserves the complete joined emoji until its turn");
            using var track = new ActorAnimationTrack();
            track.keys.Add(new ActorKeyframe { value = "AB", interpolation = ActorKeyframe.Interpolation.STEP });
            track.keys.Add(new ActorKeyframe { value = "ABCDEF", time = 1 });
            Check(track.sample(0.5).AsString() == "ABCD", "Previously stepped text keys interpolate");
        }
        finally
        {
            model.history.ClearHistory();
            if (inspector.IsInsideTree()) inspector.QueueFree();
            else inspector.Free();
            display.QueueFree();
            editor.QueueFree();
            view.QueueFree();
            await Frame();
        }
    }
}
