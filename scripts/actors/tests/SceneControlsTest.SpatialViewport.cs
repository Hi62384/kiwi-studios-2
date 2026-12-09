using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class SceneControlsTest
{
    private async Task SpatialViewport()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1100, 720);
        window.GuiEmbedSubwindows = true;
        var editor = Editor();
        editor.Hide();
        var viewport = new SubViewport { Size = new Vector2I(1280, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        var lens = new Camera3D { Position = new Vector3(0, 0, 4), Current = true };
        viewport.AddChild(lens);
        viewport.AddChild(new WorldEnvironment
        {
            Environment = new Environment
            {
                BackgroundMode = Environment.BGMode.Color, BackgroundColor = new Color("172330"),
                AmbientLightSource = Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 1
            }
        });
        var holder = new Node3D();
        editor.runtime_holder = holder;
        viewport.AddChild(holder);
        var display = new TextureRect
        {
            Position = new Vector2(24, 32), Size = new Vector2(960, 600), Texture = viewport.GetTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        AddChild(display);
        var gizmo = new ActorUIGizmo { editor = editor, display = display };
        display.AddChild(gizmo);

        void Pointer(Vector2 point, bool pressed = true, bool shift = false, bool ctrl = false)
        {
            var position = gizmo.GetGlobalTransformWithCanvas() * point;
            using var input = new InputEventMouseButton
            {
                Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = pressed,
                ShiftPressed = shift, CtrlPressed = ctrl
            };
            window.PushInput(input, true);
        }
        void Move(Vector2 point)
        {
            var position = gizmo.GetGlobalTransformWithCanvas() * point;
            using var input = new InputEventMouseMotion { Position = position, GlobalPosition = position, ButtonMask = MouseButtonMask.Left };
            window.PushInput(input, true);
        }
        void Click(Vector2 point, bool shift = false, bool ctrl = false)
        {
            Pointer(point, true, shift, ctrl);
            Pointer(point, false, shift, ctrl);
        }
        void Shortcut(Key code, bool ctrl = false, bool shift = false)
        {
            using var key = new InputEventKey { Keycode = code, PhysicalKeycode = code, Pressed = true, CtrlPressed = ctrl, ShiftPressed = shift };
            window.PushInput(key, true);
            using var release = (InputEventKey)key.Duplicate();
            release.Pressed = false;
            window.PushInput(release, true);
        }
        ActorClip Create(Vector3 position, string kind = "basic_shape", Settings? values = null, double start = 0)
        {
            values ??= new Settings();
            values[new StringName("position")] = position;
            editor.model.selected_layer = editor.model.clips.Count;
            return editor.model.create_actor(editor.registry.get_definition(kind)!, start, values)!;
        }
        async Task Settle(int frames = 3)
        {
            for (int frame = 0; frame < frames; frame++) await Frame();
        }
        async Task Screenshot(string name)
        {
            if (DisplayServer.GetName() == "headless") return;
            await Frame();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            const string directory = "res://.godot/verification/viewport_tools";
            DirAccess.MakeDirRecursiveAbsolute(directory);
            using var image = window.GetTexture().GetImage();
            Check(image.SavePng(directory.PathJoin(name + ".png")) == Error.Ok, $"Viewport screenshot saves ({name})");
        }
        Vector3 Axis(Settings geometry, int axis) => geometry["axes"].AsGodotArray()[axis].AsVector3();
        Vector2 End(Settings geometry, int axis) => geometry["ends"].AsVector2Array()[axis];
        Vector3 Origin(Settings geometry) => geometry["origin"].AsVector3();
        float Length(Settings geometry) => geometry["length"].AsSingle();
        ActorRuntime Runtime(ActorClip clip) => editor._runtime_for_clip(clip.id)!;
        Vector3 Read(ActorRuntime runtime, string property) => runtime.actor!.get_value(property).AsVector3();
        void DragX(float factor)
        {
            var handles = gizmo.spatial.geometry();
            gizmo.spatial.begin(0, End(handles, 0));
            gizmo.spatial.update(gizmo.spatial.project(Origin(handles) + Vector3.Right * Length(handles) * factor));
            gizmo.spatial.finish();
        }

        try
        {
            var far = Create(new Vector3(0, 0, -4), values: new Settings { [new StringName("box_size")] = new Vector3(3, 3, 1) });
            var front = Create(new Vector3(0, 0, -2), values: new Settings
            {
                [new StringName("shape")] = 1, [new StringName("sphere_radius")] = 0.5, [new StringName("sphere_height")] = 1.0
            });
            await Settle();
            var spatial = gizmo.spatial;
            var center = spatial.project(new Vector3(0, 0, -2));
            Check(spatial.pick(center) == front.id, "Picking selects the nearest surface");
            Check(spatial.pick(spatial.project(new Vector3(0.46f, 0.46f, -2))) == far.id, "Picking misses empty sphere bounds");
            editor.model.select("");
            Click(center);
            Check(editor.model.selected_id == front.id && spatial.box_lines(Runtime(front)).Count == 12, "A viewport click selects and draws a twelve-edge bounding box");
            var other = Create(new Vector3(2.2f, 0, -3));
            editor.model.select(front.id);
            var otherPoint = spatial.project(new Vector3(2.2f, 0, -3));
            Click(otherPoint, shift: true);
            Check(editor.model.selected_ids.Count == 2 && editor.model.selected_id == other.id, "Shift-click extends selection and changes the primary actor");
            Click(otherPoint, ctrl: true);
            Check(editor.model.selected_ids.Count == 1 && editor.model.selected_id == front.id, "Ctrl-click toggles a selected actor off");
            Click(new Vector2(920, 560));
            Check(editor.model.selected_ids.Count == 0, "Empty viewport clicks clear selection");
            editor.model.select(front.id);
            var sphere = Runtime(front);
            lens.Position = new Vector3(5, 4, 6);
            lens.LookAt(new Vector3(0, 0, -3));
            await Settle();
            var original = Read(sphere, "position");
            var geometry = spatial.geometry();
            Check(geometry.Count > 0, "Selected actor has transform handles");
            var start = End(geometry, 0);
            var finish = spatial.project(Origin(geometry) + Axis(geometry, 0) * Length(geometry) * 1.5f);
            Pointer(start);
            Move(finish);
            Pointer(finish, false);
            var moved = Read(sphere, "position");
            Check(moved.X > original.X + 0.05f && moved.Y == original.Y && moved.Z == original.Z, "The X handle moves only along world X");
            editor.model.undo();
            Check(Read(sphere, "position").IsEqualApprox(original), "Undo restores the move");
            editor.model.redo();
            Check(Read(sphere, "position").IsEqualApprox(moved), "Redo restores the move");
            Shortcut(Key.Z, true);
            Check(Read(sphere, "position").IsEqualApprox(original), "Viewport keyboard focus handles Undo");
            Shortcut(Key.Z, true, true);
            Check(Read(sphere, "position").IsEqualApprox(moved), "Viewport keyboard focus handles Redo");
            geometry = spatial.geometry();
            start = End(geometry, 1);
            Pointer(start);
            Move(spatial.project(Origin(geometry) + Axis(geometry, 1) * Length(geometry) * 1.3f));
            Shortcut(Key.Escape);
            Pointer(start, false);
            Check(Read(sphere, "position").IsEqualApprox(moved), "Escape cancels a drag without leaving a preview");
            Shortcut(Key.E);
            Check(spatial.mode == "rotate", "E switches to rotation");
            geometry = spatial.geometry();
            var ring = geometry["rings"].AsGodotArray()[2].AsVector2Array();
            Check(spatial.begin(2, ring[0]), "Rotation ring begins a world-axis gesture");
            spatial.update(ring[12]);
            spatial.finish();
            var rotation = Read(sphere, "rotation");
            Check(rotation.Length() > 10 && rotation.IsFinite(), "Rotation ring writes finite Euler properties");
            editor.model.undo();
            Check(Read(sphere, "rotation").IsZeroApprox(), "Rotation is undoable");
            Shortcut(Key.R);
            var scaleCenter = spatial.geometry()["center"].AsVector2();
            Pointer(scaleCenter);
            Move(scaleCenter + Vector2.Right * 70);
            Pointer(scaleCenter + Vector2.Right * 70, false);
            Check(Read(sphere, "scale").IsEqualApprox(Vector3.One * 1.5f), "Center scale handle scales uniformly");
            editor.model.undo();
            Check(Read(sphere, "scale") == Vector3.One, "Scale is undoable");
            Shortcut(Key.W);
            editor.model.select(other.id, true);
            var firstStart = Read(sphere, "position");
            var secondStart = Read(Runtime(other), "position");
            DragX(1.4f);
            Check((Read(sphere, "position") - firstStart).IsEqualApprox(Read(Runtime(other), "position") - secondStart), "Grouped movement applies the same world delta");
            editor.model.undo();
            Check(Read(sphere, "position").IsEqualApprox(firstStart) && Read(Runtime(other), "position").IsEqualApprox(secondStart), "One undo restores the entire group");
            var parent = Create(new Vector3(-2, 0, -3), "point_3d", new Settings
            {
                [new StringName("rotation")] = Vector3.Up * 30, [new StringName("scale")] = new Vector3(2, 1, 1)
            });
            var child = Create(Vector3.Right * 0.6f);
            editor.model.set_parent(child.actor_id, parent.actor_id, false);
            editor.model.select(child.id);
            var childRuntime = Runtime(child);
            var worldBefore = childRuntime.remote_transform().Origin;
            DragX(1.4f);
            var worldAfter = childRuntime.remote_transform().Origin;
            Check(worldAfter.X > worldBefore.X + 0.05f && Mathf.IsEqualApprox(worldBefore.Y, worldAfter.Y) &&
                Mathf.IsEqualApprox(worldBefore.Z, worldAfter.Z), "World-axis move works under a rotated and scaled parent");
            editor.model.undo();
            Check(childRuntime.remote_transform().Origin.IsEqualApprox(worldBefore), "Undo restores parent-space movement");
            var picked = spatial.pick(spatial.project(worldBefore));
            Check(picked == child.id, $"Picking nested geometry selects its child actor (layer {editor.model._index_of(picked)})");
            editor.model.select(parent.id);
            editor.model.select(child.id, true);
            var localBefore = Read(childRuntime, "position");
            DragX(1.4f);
            Check(Read(childRuntime, "position") == localBefore, "A selected parent and child each inherit only one transform");
            editor.model.undo();
            await Screenshot("move_multiselection");
            Shortcut(Key.E);
            await Screenshot("rotate_handles");
            Shortcut(Key.R);
            await Screenshot("scale_handles");
            editor.exporting = true;
            Check(!spatial.enabled() && spatial.pick(center).Length == 0, "Render mode bypasses editor handles and picking");
            editor.exporting = false;
            editor.model.select(child.id);
            Shortcut(Key.W);
            geometry = spatial.geometry();
            spatial.begin(0, End(geometry, 0));
            spatial.update(spatial.project(Origin(geometry) + Vector3.Right * Length(geometry) * 0.8f));
            editor.model.select(parent.id);
            spatial.sync();
            Check(spatial.before.Count == 0 && Read(childRuntime, "position") == localBefore, "Changing selection cancels the current transform");
            var ui = Create(Vector3.Zero, "basic_shape_2d");
            var uiRuntime = (ActorUIRuntime)Runtime(ui);
            var uiCenter = gizmo.display_transform() * uiRuntime.anchor!.Position;
            Pointer(uiCenter);
            Move(uiCenter + new Vector2(20, 10));
            Pointer(uiCenter + new Vector2(20, 10), false);
            Check(uiRuntime.actor!.get_value("position").AsVector2().Length() > 0, "2D actors still drag directly in the viewport");
            var future = Create(Vector3.Zero, start: 10);
            Check(!Runtime(future).active, "Future clips stay inactive");
            var animated = Create(new Vector3(1, 1, -4));
            var animatedActor = Runtime(animated).actor!;
            string[] path = { "position" };
            editor.model.playhead_time = 0;
            editor.model.add_keyframe(animatedActor, path, "Position", new Vector3(1, 1, -4));
            editor.model.playhead_time = 4;
            editor.model.add_keyframe(animatedActor, path, "Position", new Vector3(3, 1, -4));
            editor.canvas!.playhead = 2;
            editor._evaluate_runtimes();
            editor.model.select(animated.id);
            Shortcut(Key.W);
            geometry = spatial.geometry();
            var sampled = Runtime(animated).remote_transform().Origin;
            spatial.begin(0, End(geometry, 0));
            spatial.update(spatial.project(Origin(geometry) + Vector3.Right * (Length(geometry) + 0.24f)), true);
            spatial.finish();
            ActorKeyframe? KeyAtCursor() => animatedActor.animation_track(path)?.key_at(2);
            Check(KeyAtCursor()?.value.AsVector3().IsEqualApprox(sampled + Vector3.Right * 0.2f) == true, "Ctrl-snapped transform inserts an animation key at the playhead");
            Check(animatedActor.values[new StringName("position")].AsVector3() == new Vector3(1, 1, -4), "Animated transforms preserve base values");
            editor.model.undo();
            Check(KeyAtCursor() == null && animatedActor.animation_previews.Count == 0, "Undo removes the animation key and preview");
            editor.model.redo();
            Check(KeyAtCursor() != null, "Redo restores the animation key");
            geometry = spatial.geometry();
            var version = editor.model.history.GetVersion();
            spatial.begin(0, End(geometry, 0));
            spatial.update(End(geometry, 0));
            spatial.finish();
            Check(editor.model.history.GetVersion() == version, "No-op drag adds no undo entry");
            spatial.begin(0, End(geometry, 0));
            spatial.update(spatial.project(Origin(geometry) + Vector3.Right * (Length(geometry) + 0.5f)));
            editor.canvas.playhead = 3;
            spatial.sync();
            Check(spatial.before.Count == 0 && animatedActor.animation_previews.Count == 0, "Seeking cancels an in-flight transform");
        }
        finally
        {
            editor.model.history.ClearHistory();
            display.QueueFree();
            editor.QueueFree();
            viewport.QueueFree();
            await Settle();
        }

        window.Size = new Vector2I(1440, 1000);
        string pathRoot = $"user://viewport_tools_project_{ActorData.new_id()}";
        DirAccess.MakeDirRecursiveAbsolute(pathRoot.PathJoin(".proj/.trash"));
        using var project = Project.create("Viewport tools verification");
        string projectPath = pathRoot.PathJoin(".proj/Project.tres");
        Check(ResourceSaver.Save(project, projectPath) == Error.Ok, "Isolated workspace fixture saves to a project");
        project.TakeOverPath(ProjectSettings.GlobalizePath(projectPath));
        StaticData.set_loaded_project(project);
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(main);
        try
        {
            await Settle(10);
            var tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
            editor = (ActorTimelineEditor)tabs.timeline!;
            gizmo = editor.viewport_gizmo!;
            lens = gizmo.spatial.camera()!;
            Check(gizmo != null && lens != null, "Scene workspace exposes active viewport tools");
            var worldPoint = lens!.GlobalPosition - lens.GlobalBasis.Z * 6;
            var actor = Create(((Node3D)editor.runtime_holder!).GlobalTransform.AffineInverse() * worldPoint);
            await Settle();
            var point = gizmo!.spatial.project(worldPoint);
            editor.model.select("");
            Click(point);
            Check(editor.model.selected_id == actor.id, "Picking works through the full application");
            var handles = gizmo.spatial.geometry();
            Check(handles.Count > 0 && gizmo.spatial.box_lines(Runtime(actor)).Count == 12, "Full workspace shows transform handles and bounding box together");
            var original = Read(Runtime(actor), "position");
            var target = gizmo.spatial.project(Origin(handles) + Vector3.Right * Length(handles) * 1.5f);
            Pointer(End(handles, 0));
            Move(target);
            Pointer(target, false);
            Check(Read(Runtime(actor), "position").X > original.X, "Application routes dragging to the viewport handle");
            Shortcut(Key.Z, true);
            Check(Read(Runtime(actor), "position").IsEqualApprox(original), "Viewport undo works in the full workspace");
            await Screenshot("scene_workspace_move_handles");
        }
        finally
        {
            main.QueueFree();
            await Settle();
            StaticData.set_loaded_project(null);
        }
    }
}
