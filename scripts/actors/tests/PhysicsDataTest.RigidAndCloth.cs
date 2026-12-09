using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PhysicsDataTest
{
    private async Task RigidAndClothWorkspace(ActorTimelineEditor editor, string folder)
    {
        var inspector = editor.inspector!;
        var floor = Destructible(editor, Vector3.Down * 0.5f, new Vector3(10, 1, 10), false);
        floor.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 1 });
        var solid = Destructible(editor, Vector3.Up * 3, Vector3.One, false);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsFrames(5);
        var camera = editor.runtime_holder!.GetViewport().GetCamera3D();
        camera.GlobalPosition = new Vector3(6, 4, 8);
        camera.LookAt(Vector3.Up);
        Check(inspector._sections.ContainsKey("Actor/Physics"), "Physics appears in the Actor settings");
        inspector.select_main_tab("Actor");
        inspector.select_section("Physics");
        await PhysicsFrames(5);
        T Field<T>(string name) where T : Control => InspectorControl<T>(inspector, name);
        Settings Authored(ActorData actor) => KiwiPhysicsSettings.authored(actor);
        Check(inspector.FindChild("Physics_type", true, false) == null, "Disabled physics shows a compact enable control");
        await ClickInspector(inspector, Field<Button>("Physics_enabled"));
        var kinds = Field<OptionButton>("Physics_type");
        Check(Authored(solid)["enabled"].AsBool() && kinds.IsVisibleInTree(), "Clicking Physics creates real settings");
        var gravity = Field<DragNumber>("Physics_gravity");
        Check(inspector._sections["Actor/Physics"].AsGodotDictionary()["content"].As<Control>().IsVisibleInTree(), "Only the active section shows its controls");
        void Drag(DragNumber field, double from, double to, Action? preview = null)
        {
            field._origin = from;
            field.dragging = true;
            field.EmitSignal("interaction_started");
            field.EmitSignal("preview_changed", to);
            preview?.Invoke();
            field.dragging = false;
            field.EmitSignal("drag_committed", to);
        }
        double previous = gravity.Value;
        Drag(gravity, previous, 3, () => Check(Authored(solid)["gravity"].AsDouble() == 3, "A numeric drag changes the actual simulation preview"));
        editor.model.undo();
        await PhysicsFrames(5);
        Check(Mathf.IsEqualApprox(Authored(solid)["gravity"].AsDouble(), previous), "One undo restores the full gravity gesture");
        var advanced = Field<Button>("Category_Physics_Advanced");
        Check(!advanced.ButtonPressed, "Advanced controls start collapsed");
        advanced.ButtonPressed = true;
        await PhysicsFrames(5);
        Drag(Field<DragNumber>("Physics_velocity_0"), 0, 2);
        Check(Authored(solid)["velocity"].AsVector3().X == 2, "Vector drag edits physical velocity");
        editor.model.undo();
        await PhysicsFrames(5);
        Check(Authored(solid)["velocity"].AsVector3() == Vector3.Zero, "One undo restores velocity");
        foreach (int kind in new[] { 1, 2, 3, 4, 5, 0 })
        {
            var type = Field<OptionButton>("Physics_type");
            type.Select(kind);
            type.EmitSignal(OptionButton.SignalName.ItemSelected, kind);
            await PhysicsFrames(5);
            Check(Authored(solid)["type"].AsInt32() == kind, $"Physics kind {kind} applies through the inspector");
            if (kind == 5)
                Check(inspector.FindChild("Physics_rope_length", true, false) != null && inspector.FindChild("Physics_bounce", true, false) == null,
                    "Rope shows its own controls");
        }
        var forces = Field<Button>("Category_Physics_Forces and impulses");
        forces.ButtonPressed = true;
        await PhysicsFrames(5);
        var add = forces.GetParent().FindChildren("*", "Button", owned: false).OfType<Button>()
            .First(button => button.Text == "＋ Force / impulse event");
        await ClickInspector(inspector, add);
        Check(Authored(solid)["forces"].AsGodotArray().Count == 1, "Force creation writes a saved actor event");
        editor.model.undo();
        await PhysicsFrames(5);
        Check(Authored(solid)["forces"].AsGodotArray().Count == 0, "Force events support undo");
        Check(inspector.FindChild("physics_enabled_keyframe", true, false) is Button, "Physics activation supports keyframes");
        await PhysicsSeek(editor, 0.5);
        var initial = Pose(State(editor, solid));
        editor.playing = true;
        await PhysicsFrames(15);
        editor.playing = false;
        await PhysicsSeek(editor, editor.canvas!.playhead);
        Check(editor.canvas.playhead > 0.5 && Pose(State(editor, solid)).Origin.Y < initial.Origin.Y, "Scene transport advances falling physics");
        var held = Pose(State(editor, solid));
        long steps = Physics(editor).steps_taken;
        await PhysicsFrames(20);
        Check(Pose(State(editor, solid)) == held && Physics(editor).steps_taken == steps, "The paused editor never advances physics");
        await PhysicsSeek(editor, 0.4);
        inspector.scroll_vertical = 0;
        await InspectorCapture("physics_workspace");
        var cloth = AddActor(editor, "basic_shape", new Settings
        {
            [new StringName("position")] = new Vector3(2, 3, 0), [new StringName("shape")] = 4,
            [new StringName("plane_orientation")] = 2, [new StringName("plane_size")] = Vector2.One * 1.4f,
            [new StringName("plane_subdivide_width")] = 4, [new StringName("plane_subdivide_depth")] = 4
        });
        cloth.set_value("physics", new Settings { ["enabled"] = true, ["type"] = 4, ["pin_region"] = 1,
            ["wind"] = Vector3.Back * 3, ["particles"] = 40 });
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsSeek(editor, 0);
        cloth.SetMeta("editor_physics_pin_mode", true);
        await PhysicsFrames(5);
        var gizmo = editor.viewport_gizmo!;
        Check(gizmo.spatial.physics_pins.active(), "Point pin editing activates on a real deformable");
        Vector2 screen = gizmo.GetGlobalTransformWithCanvas() * gizmo.spatial.project(Points(editor, cloth)[0]);
        using (var move = new InputEventMouseMotion { Position = screen, GlobalPosition = screen }) GetTree().Root.PushInput(move, true);
        foreach (bool pressed in new[] { true, false })
        {
            using var click = new InputEventMouseButton { Position = screen, GlobalPosition = screen, ButtonIndex = MouseButton.Left, Pressed = pressed };
            GetTree().Root.PushInput(click, true);
            await PhysicsFrames(1);
        }
        Check(Authored(cloth)["pins"].AsGodotArray().Count == 1, "Clicking a visible simulation point authors a pin");
        editor.model.undo();
        cloth.SetMeta("editor_physics_pin_mode", false);
        await PhysicsFrames(5);
        Check(Authored(cloth)["pins"].AsGodotArray().Count == 0, "Undo removes the viewport pin");
        string bake = await PhysicsBake(editor, cloth, 1);
        Check(bake.Length == 0, $"Cloth deformation bakes before rendering ({bake})");
        editor.set_video_duration(1);
        List<(Transform3D Rigid, Vector3[] Cloth)>[] takes = { new(), new() };
        for (int take = 0; take < takes.Length; take++)
        {
            await PhysicsSeek(editor, take == 0 ? 2 : 0.1);
            var samples = takes[take];
            var progress = Callable.From((int frame, int total, string stage) =>
            {
                if (stage == "Rendering") samples.Add((Pose(State(editor, solid)), Points(editor, cloth)));
            });
            string path = folder.PathJoin($"physics-fixture-{take}.mp4");
            try
            {
                Variant result = ActorSceneExporter.render(editor, path, 192, 108, 12, progress);
                if (result.VariantType == Variant.Type.Signal)
                {
                    var signaled = result.AsSignal();
                    result = (await ToSignal(signaled.Owner, signaled.Name))[0];
                }
                Check(result.AsString().Length == 0 && Godot.FileAccess.GetFileAsBytes(path).Length > 200, $"Synthetic physics clip {take + 1} encodes real frames");
            }
            finally { DirAccess.RemoveAbsolute(path); }
        }
        bool Same((Transform3D Rigid, Vector3[] Cloth) first, (Transform3D Rigid, Vector3[] Cloth) second) =>
            first.Rigid.IsEqualApprox(second.Rigid) && first.Cloth.SequenceEqual(second.Cloth);
        Check(takes.All(take => take.Count == 12) && takes[0].Zip(takes[1]).All(pair => Same(pair.First, pair.Second)),
            "The scene renderer samples identical physics after different prior seeks");
        bool match = takes[0].Count == 12;
        for (int frame = 0; frame < takes[0].Count; frame++)
        {
            await PhysicsSeek(editor, frame / 12.0);
            match &= Same(takes[0][frame], (Pose(State(editor, solid)), Points(editor, cloth)));
        }
        Check(match, "Viewport seeks match every rendered simulation sample");
    }
}
