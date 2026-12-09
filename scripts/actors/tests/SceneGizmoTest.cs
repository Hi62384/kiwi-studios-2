using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class SceneGizmoTest : Node
{
    [Export(PropertyHint.Enum, "Damage Editing,Fog Painting")] public int Suite { get; set; }
    private int _checks;
    private int _failures;
    private ActorTimelineEditor _editor = null!;
    private ActorUIGizmo _gizmo = null!;
    private Window Root => GetTree().Root;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    private void Button(Vector2 point, bool pressed)
    {
        var position = _gizmo.GetGlobalTransformWithCanvas() * point;
        using var button = new InputEventMouseButton
        {
            Position = position, GlobalPosition = position, ButtonIndex = MouseButton.Left, Pressed = pressed
        };
        Root.PushInput(button, true);
    }

    private void Stroke(Vector2 point, Vector2 end)
    {
        Button(point, true);
        var position = _gizmo.GetGlobalTransformWithCanvas() * end;
        using var move = new InputEventMouseMotion { Position = position, GlobalPosition = position, ButtonMask = MouseButtonMask.Left };
        Root.PushInput(move, true);
        Button(end, false);
    }

    private async void Run()
    {
        Root.Size = new Vector2I(1000, 720);
        _editor = new ActorTimelineEditor();
        AddChild(_editor);
        _editor.Hide();
        var view = new SubViewport { Size = new Vector2I(1000, 600) };
        AddChild(view);
        var camera = new Camera3D { Position = new Vector3(0, 0, 5) };
        view.AddChild(camera);
        camera.MakeCurrent();
        _editor.runtime_holder = new Node3D();
        view.AddChild(_editor.runtime_holder);
        var display = new TextureRect
        {
            Size = new Vector2(950, 600), Texture = view.GetTexture(), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize
        };
        AddChild(display);
        _gizmo = new ActorUIGizmo { editor = _editor, display = display };
        display.AddChild(_gizmo);

        try
        {
            if (Suite == 0) await DamageEditing();
            else if (Suite == 1) await FogPaint();
            else throw new InvalidOperationException("Unknown gizmo fixture.");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            ((KiwiTimelinePhysics)_editor.physics).dispose();
            _editor.model.history.ClearHistory();
            _editor.QueueFree();
            display.QueueFree();
            view.QueueFree();
            for (int pass = 0; pass < 3; pass++)
            {
                await Frame();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            GD.Print($"SCENE_GIZMO suite={Suite} checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private static Settings Cut(ActorData actor) =>
        actor.get_value("destruction_operations", new Settings()).AsGodotDictionary()["cut"].AsGodotDictionary();

    private async Task DragDamage(ActorData actor, Vector2 offset)
    {
        string clip = _editor.model.clip_for_actor_id(actor.id)!.id;
        _editor.model.select(clip);
        actor.SetMeta("damage_viewport_tool", true);
        actor.SetMeta("damage_selected_operation", "cut");
        await Frame();
        var runtime = _editor._runtime_for_clip(clip)!;
        var point = _gizmo.spatial.project(runtime.remote_transform() * Cut(actor)["position"].AsVector3());
        Stroke(point, point + offset);
        await Frame();
    }

    private async Task DamageEditing()
    {
        var model = _editor.model;
        var definition = _editor.registry.get_definition("basic_shape")!;
        var actors = new ActorData[2];
        for (int i = 0; i < actors.Length; i++)
        {
            var clip = model.create_actor(definition, 0, new Settings
            {
                [new StringName("position")] = new Vector3(i * 1.5f - .75f, 0, 0), [new StringName("destruction_enabled")] = true
            })!;
            clip.start_time = 0;
            clip.layer = i;
            var actor = model.actor_for_id(clip.actor_id)!;
            actor.values[new StringName("destruction_operations")] = new Settings { ["cut"] = KiwiDestructionDefinition.operation(0, 3) };
            actors[i] = actor;
        }
        model.EmitSignal("changed");
        await Frame();
        model.history.ClearHistory();
        Vector3 Center(ActorData item) => Cut(item)["position"].AsVector3();
        await DragDamage(actors[0], new Vector2(50, 0));
        var first = Center(actors[0]);
        Check(first.X > .1, "Visible damage handle changes local operation center");
        await DragDamage(actors[1], new Vector2(0, 40));
        Check(Center(actors[1]).Length() > .1, "A second actor has an independent handle");
        model.undo();
        Check(Center(actors[1]) == Vector3.Zero && Center(actors[0]) == first, "Undo still targets the right actor after changing selection");
        model.undo();
        Check(Center(actors[0]) == Vector3.Zero, "The pointer gesture occupies one undo entry");
        model.redo();
        Check(Center(actors[0]) == first, "Redo restores the exact original drag result");

        var host = new ActorInspector { model = model };
        AddChild(host);
        try
        {
            var control = new DestructionControl();
            host.AddChild(control);
            var actor = actors[0];
            control.setup(host, actor);
            await Frame();
            void KeyAtZero(string[] path, string label, double value)
            {
                _editor.canvas!.playhead = model.playhead_time = 0;
                model.add_keyframe(actor, path, label, value);
                _editor.canvas.playhead = model.playhead_time = actor.animation_time = .5;
                model.history.ClearHistory();
            }
            string[] timePath = { "destruction_operations", "cut", "time" };
            KeyAtZero(timePath, "Damage start", 3);
            var number = (DragNumber)control.FindChild("Damage_time", owned: false);
            void Change(DragNumber input, double value)
            {
                input.EmitSignal("interaction_started");
                input.EmitSignal("preview_changed", value);
            }
            double Sample(string[] path) => ActorAnimation.sampled_value(actor, path, .5).AsDouble();
            Change(number, 4);
            Check(Sample(timePath) == 4 && Cut(actor)["time"].AsDouble() == 3, "Keyed numeric preview preserves the base value");
            number.EmitSignal("drag_committed", 4.0);
            Check(actor.animation_track(timePath)!.keys.Count == 2 && Sample(timePath) == 4 && actor.animation_previews.Count == 0,
                "Release inserts a real keyframe and cleans the preview");
            model.undo();
            Check(actor.animation_track(timePath)!.keys.Count == 1, "Keyed drag commits a single undo step");
            model.redo();
            Check(actor.animation_track(timePath)!.keys.Count == 2, "Redo restores the authored keyframe");
            Change(number, 6);
            number.EmitSignal("drag_cancelled");
            Check(Sample(timePath) == 4 && actor.animation_previews.Count == 0, "Cancel clears previews and restores the sampled value");

            var vector = (DragNumber)control.FindChild("Damage_position_1", owned: false);
            var prior = Center(actor);
            model.history.ClearHistory();
            Change(vector, 2);
            Check(Center(actor).Y == 2, "Vector controls preview geometry during a drag");
            vector.EmitSignal("drag_committed", 2.0);
            model.undo();
            Check(Center(actor) == prior, "One undo restores the complete vector");
            KiwiDestructionDefinition.edit(model, actor, new Settings(), "Remove keyed operation");
            Check(actor.animation_track(timePath) == null &&
                ActorAnimation.sampled_values(actor, .5)["destruction_operations"].AsGodotDictionary().Count == 0,
                "Deleting a keyed operation removes its tracks");
            model.undo();
            Check(actor.animation_track(timePath) != null && actor.get_value("destruction_operations", new Settings()).AsGodotDictionary().ContainsKey("cut"),
                "Undo restores the operation and keyframes");
            model.select(model.clip_for_actor_id(actor.id)!.id);
            string[] radiusPath = { "destruction_operations", "cut", "radius" };
            KeyAtZero(radiusPath, "Damage radius", .5);
            using var wheel = new InputEventMouseButton { ButtonIndex = MouseButton.WheelUp, Pressed = true, ShiftPressed = true };
            _gizmo.spatial.damage.Call("handle_event", wheel);
            Check(actor.animation_track(radiusPath)!.keys.Count == 2 && Mathf.IsEqualApprox(Sample(radiusPath), .55) && Cut(actor)["radius"].AsDouble() == .5,
                "Radius scrolling edits a keyframe while preserving the base radius");
            model.undo();
            Check(actor.animation_track(radiusPath)!.keys.Count == 1, "Radius scrolling is one undo step");
        }
        finally
        {
            host.QueueFree();
            await Frame();
        }
    }

    private async Task FogPaint()
    {
        var model = _editor.model;
        var field = FogField.definition().create_object();
        field.values[new StringName("mode")] = 5;
        var clip = model.create_actor(_editor.registry.get_definition("fog_volume")!, 0, new Settings
        {
            [new StringName("position")] = Vector3.Zero, [new StringName("field")] = ActorObjectReference.from_object(field)
        })!;
        var actor = model.actor_for_id(clip.actor_id)!;
        actor.SetMeta("editor_fog_guides", true);
        actor.set_value("shape", 5);
        model.EmitSignal("changed");
        await Frame();
        field = ActorAnimation.resolve_reference(actor.get_value("field", default).As<ActorObjectReference>())!;
        actor.SetMeta("editor_fog_field", field);
        model.EmitSignal("changed");
        await Frame();
        await Frame();
        model.history.ClearHistory();
        var point = _gizmo.spatial.project(Vector3.Zero);
        Stroke(point, point + new Vector2(35, 0));
        await Frame();
        Settings Paint() => field.get_value("paint", new Settings()).AsGodotDictionary();
        var voxels = Paint().Duplicate(true);
        Check(voxels.Count > 20, "Real pointer input paints volumetric density");
        Check(voxels.Keys.Select(key => key.AsVector3I().Z).Distinct().Count() > 1, "The stroke spans multiple depth slices");
        model.undo();
        Check(Paint().Count == 0, "One undo removes the full stroke");
        model.redo();
        Check(Paint().RecursiveEqual(voxels), "Redo restores exact voxel values");
        Button(point - new Vector2(80, 0), true);
        using (var undo = new InputEventKey { PhysicalKeycode = Key.Z, CtrlPressed = true, Pressed = true })
            Root.PushInput(undo, true);
        await Frame();
        Check(!_gizmo.spatial.fog_paint.painting && Paint().RecursiveEqual(voxels),
            "Undo during a stroke cancels the unfinished paint before changing history");
        Button(point - new Vector2(80, 0), false);
        Button(point - new Vector2(80, 0), true);
        using var escape = new InputEventKey { Keycode = Key.Escape, Pressed = true };
        Root.PushInput(escape, true);
        await Frame();
        Check(Paint().RecursiveEqual(voxels), "Escape cancels in-progress density without erasing existing voxels");
        Root.PushInput(escape, true);
        await Frame();
        Check(!actor.HasMeta("editor_fog_field"), "Escape exits the volumetric painting tool");

        field.set_value("paint", new Settings());
        field.set_value("brush_radius", .5);
        field.set_value("offset", new Vector3(.25f, 0, 0));
        actor.SetMeta("editor_fog_field", field);
        model.EmitSignal("changed");
        await Frame();
        var localPoint = _gizmo.spatial.fog_paint.point(point);
        var mappedPoint = localPoint + new Vector3(.25f, 0, 0);
        var mappedCell = ((mappedPoint - mappedPoint.Floor()) * 32).Floor();
        Stroke(point, point);
        await Frame();
        Check(localPoint.IsFinite() && Paint().ContainsKey(new Vector3I((int)mappedCell.X, (int)mappedCell.Y, (int)mappedCell.Z)),
            "Viewport painting follows the field offset used for rendering");
        field.set_value("paint", new Settings());
        field.set_value("offset", Vector3.Zero);
        field.set_value("symmetry_x", true);
        model.EmitSignal("changed");
        await Frame();
        var offCenter = _gizmo.spatial.project(new Vector3(.6f, 0, 0));
        var symmetryPoint = _gizmo.spatial.fog_paint.point(offCenter);
        var symmetryCell = (symmetryPoint * 32).Floor();
        var originalCell = new Vector3I((int)symmetryCell.X, (int)symmetryCell.Y, (int)symmetryCell.Z);
        var mirroredCell = new Vector3I(31 - originalCell.X, originalCell.Y, originalCell.Z);
        Stroke(offCenter, offCenter);
        await Frame();
        Check(symmetryPoint.IsFinite() && Paint().ContainsKey(originalCell) && Paint().ContainsKey(mirroredCell),
            "Viewport symmetry paints both mirrored locations in the same stroke");

        field.set_value("paint", new Settings());
        field.set_value("symmetry_x", false);
        field.set_value("paint_plane", 4);
        var surface = new StaticBody3D { Position = new Vector3(0, 0, 1) };
        surface.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(1, 1, .2f) } });
        var foreground = new StaticBody3D { Position = new Vector3(0, 0, 3.5f) };
        foreground.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(1, 1, .2f) } });
        _editor.runtime_holder!.AddChild(surface);
        _editor.runtime_holder.AddChild(foreground);
        model.EmitSignal("changed");
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
        var surfacePoint = _gizmo.spatial.fog_paint.point(point);
        var fog = _editor._runtime_for_clip(clip.id)!.Get("content").As<FogVolume>();
        var expectedDepth = (1.1f / fog.Size.Z) + .5f;
        Check(surfacePoint.IsFinite() && Math.Abs(surfacePoint.Z - expectedDepth) < .02f,
            "Surface placement ignores a foreground collider outside the fog volume");
        if (surfacePoint.IsFinite())
        {
            var surfaceCell = (surfacePoint * 32).Floor();
            Stroke(point, point);
            await Frame();
            Check(Paint().ContainsKey(new Vector3I((int)surfaceCell.X, (int)surfaceCell.Y, (int)surfaceCell.Z)),
                "Surface placement paints at the hit point inside the volume");
        }
        surface.QueueFree();
        foreground.QueueFree();
        for (int axis = 0; axis < 3; axis++)
        {
            field.set_value("paint_plane", axis + 1);
            field.set_value("paint_depth", .75);
            model.EmitSignal("changed");
            await Frame();
            var worldPoint = Vector3.Zero;
            worldPoint[axis] = fog.Size[axis] * .25f;
            var planePoint = _gizmo.spatial.fog_paint.point(_gizmo.spatial.project(worldPoint));
            Check(planePoint.IsFinite() && Math.Abs(planePoint[axis] - .75f) < .015f,
                "Axis " + "XYZ"[axis] + " plane uses its requested depth");
        }
        field.set_value("paint_plane", 5);
        var fixedCursor = new Vector3(.6f, .4f, .72f);
        field.set_value("paint_cursor", fixedCursor);
        model.EmitSignal("changed");
        await Frame();
        var cursorWorld = fog.GlobalTransform * ((fixedCursor - Vector3.One * .5f) * fog.Size);
        var cursorPoint = _gizmo.spatial.fog_paint.point(_gizmo.spatial.project(cursorWorld));
        Check(cursorPoint.IsFinite() && cursorPoint.DistanceTo(fixedCursor) < .015f,
            "The 3D cursor positions a view-aligned paint plane inside the volume");
        field.set_value("paint_cursor", new Vector3(.5f, .5f, 1));
        model.EmitSignal("changed");
        await Frame();
        var edgeWorld = fog.GlobalTransform * (Vector3.Back * fog.Size.Z * .5f);
        var edgePoint = _gizmo.spatial.fog_paint.point(_gizmo.spatial.project(edgeWorld));
        Check(edgePoint.IsFinite() && edgePoint.Z > .999f,
            "The 3D cursor can place a paint plane at the volume boundary");
        field.set_value("paint_plane", 0);
        field.set_value("paint_depth", .5);
        field.set_value("paint", new Settings());
        field.set_value("world_space", true);
        field.set_value("scale", new Vector3(.2f, .3f, .4f));
        field.set_value("offset", new Vector3(.23f, .37f, .41f));
        model.EmitSignal("changed");
        await Frame();
        var worldPaintPoint = _gizmo.spatial.project(new Vector3(.6f, .2f, 0));
        var volumePoint = _gizmo.spatial.fog_paint.point(worldPaintPoint);
        var sampledWorld = fog.GlobalTransform * ((volumePoint - Vector3.One * .5f) * fog.Size);
        var worldMapped = sampledWorld * new Vector3(.2f, .3f, .4f) + new Vector3(.23f, .37f, .41f);
        var worldCell = ((worldMapped - worldMapped.Floor()) * 32).Floor();
        Stroke(worldPaintPoint, worldPaintPoint);
        await Frame();
        Check(volumePoint.IsFinite() && Paint().ContainsKey(new Vector3I((int)worldCell.X, (int)worldCell.Y, (int)worldCell.Z)),
            "Viewport painting follows world-space scale and offset");
        field.set_value("paint", new Settings());
        field.set_value("world_space", false);
        field.set_value("scale", Vector3.One);
        field.set_value("offset", Vector3.Zero);
        model.EmitSignal("changed");
        await Frame();
        var motionMaterial = fog.Material as ShaderMaterial;
        Check(motionMaterial != null, "The fog actor exposes a material for motion-aware painting");
        if (motionMaterial != null)
        {
            motionMaterial.SetShaderParameter("procedural_motion", true);
            motionMaterial.SetShaderParameter("motion_rotation", Basis.Identity);
            motionMaterial.SetShaderParameter("motion_unit_offset", new Vector3(.125f, 0, 0));
            motionMaterial.SetShaderParameter("motion_world_offset", Vector3.Zero);
            motionMaterial.SetShaderParameter("motion_scale", 1.0f);
            motionMaterial.SetShaderParameter("motion_phase", 0.0f);
            motionMaterial.SetShaderParameter("motion_seed", 0.0f);
            motionMaterial.SetShaderParameter("motion_turbulence", 0.0f);
            var movingPoint = _gizmo.spatial.fog_paint.point(worldPaintPoint);
            var moved = movingPoint - new Vector3(.125f, 0, 0);
            var movedCell = ((moved - moved.Floor()) * 32).Floor();
            Stroke(worldPaintPoint, worldPaintPoint);
            Check(movingPoint.IsFinite() && Paint().ContainsKey(new Vector3I((int)movedCell.X, (int)movedCell.Y, (int)movedCell.Z)),
                "Viewport painting follows procedural fog motion");
            motionMaterial.SetShaderParameter("procedural_motion", false);
        }
    }
}
