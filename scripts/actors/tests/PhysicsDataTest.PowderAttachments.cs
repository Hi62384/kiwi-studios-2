using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task PowderAttachments()
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(320, 240) };
        AddChild(editor);
        AddChild(view);
        editor.runtime_holder = new Node3D();
        view.AddChild(editor.runtime_holder);
        try
        {
            void Changed() => editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            var powders = new ActorData[2];
            var liquids = new ActorData[2];
            for (int index = 0; index < 2; index++)
            {
                var center = Vector3.Right * (index * 2.5f);
                var enclosure = new (Vector3 Position, Vector3 Size)[]
                {
                    (new(0, -0.1f, 0), new(1.5f, 0.2f, 1.5f)),
                    (new(-0.7f, 0.7f, 0), new(0.1f, 1.4f, 1.5f)),
                    (new(0.7f, 0.7f, 0), new(0.1f, 1.4f, 1.5f)),
                    (new(0, 0.7f, -0.7f), new(1.5f, 1.4f, 0.1f)),
                    (new(0, 0.7f, 0.7f), new(1.5f, 1.4f, 0.1f))
                };
                foreach (var (position, size) in enclosure)
                {
                    var wall = Destructible(editor, center + position, size, false);
                    wall.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 1 });
                }
                liquids[index] = AddActor(editor, "fluid", new Settings
                {
                    [new StringName("position")] = center + Vector3.Up * 0.5f,
                    [new StringName("fluid_dimensions")] = Vector3.One * 0.858f, [new StringName("fluid_quality")] = 0
                });
                powders[index] = AddActor(editor, "powder", new Settings
                {
                    [new StringName("position")] = center + Vector3.Up * 1.1f,
                    [new StringName("powder_source_mode")] = 1, [new StringName("powder_emit_rate")] = 6.0,
                    [new StringName("powder_emit_radius")] = 0.02, [new StringName("powder_radius")] = 0.045,
                    [new StringName("powder_continuous")] = false, [new StringName("powder_supply")] = 3,
                    [new StringName("powder_fluid")] = index == 0 ? 1.0 : 0.0
                });
            }
            Changed();
            await PhysicsSeek(editor, 0.7);
            var wet = Points(editor, powders[0]);
            var dry = Points(editor, powders[1]);
            Check(wet.Length == 3 && dry.Length == 3, "The timeline simulates liquid and finite grain sources together");
            Check(wet.Length > 0 && dry.Length > 0 && wet.Average(point => point.Y) > dry.Average(point => point.Y) + 0.02,
                "Grains settle more slowly through coupled liquid");
            var fluid = Points(editor, liquids[0]);
            var comparison = Points(editor, liquids[1]);
            Check(fluid.Zip(comparison).Sum(pair => pair.First.DistanceTo(pair.Second - Vector3.Right * 2.5f)) > 0.00001,
                "Liquid trajectories respond to the grain motion");
            await PhysicsSeek(editor, 0.2);
            await PhysicsSeek(editor, 0.7);
            Check(Points(editor, powders[0]).SequenceEqual(wet) && Points(editor, liquids[0]).SequenceEqual(fluid),
                "Coupled simulation replays deterministically");

            var start = new Vector3(6, 2, 0);
            var parent = AddActor(editor, "point_3d", new Settings { [new StringName("position")] = start });
            TransportKey(parent, new[] { "position" }, 0, start);
            TransportKey(parent, new[] { "position" }, 1.5, start + Vector3.Right * 1.5f);
            var emitter = AddActor(editor, "powder", new Settings
            {
                [new StringName("powder_source_mode")] = 1, [new StringName("powder_emit_shape")] = 0,
                [new StringName("powder_emit_rate")] = 10.0, [new StringName("powder_characters")] = false,
                [new StringName("powder_deformables")] = false
            });
            emitter.parent_id = parent.id;
            editor._recreate_runtimes();
            Changed();
            await PhysicsSeek(editor, 0.4);
            var early = Points(editor, emitter)[0];
            await PhysicsSeek(editor, 0.7);
            var released = Points(editor, emitter);
            Check(Math.Abs(released[0].X - early.X) < 0.005 && released[0].Y < early.Y - 0.1 && released[^1].X > 6.5,
                "Released grains move independently while new births follow their moving parent");

            var bones = new GArray { new Settings
            {
                ["name"] = "Nozzle", ["parent"] = -1, ["rest"] = new Transform3D(Basis.Identity, Vector3.Up),
                ["position"] = Vector3.Up, ["rotation"] = Vector3.Zero, ["scale"] = Vector3.One
            } };
            var rig = AddActor(editor, "skeleton_rig", new Settings
            {
                [new StringName("position")] = new Vector3(9, 1, 0), [new StringName("rig_bones")] = bones
            });
            rig.set_value("rig_bones", bones);
            editor._recreate_runtimes();
            Changed();
            var attached = AddActor(editor, "powder", new Settings
            {
                [new StringName("powder_simulate")] = false, [new StringName("powder_source_mode")] = 1,
                [new StringName("powder_emit_shape")] = 0, [new StringName("powder_emit_rate")] = 10.0
            });
            attached.set_value("physics", new Settings
            {
                ["enabled"] = true, ["type"] = 7, ["attachment"] = rig.id, ["attachment_bone"] = "Nozzle", ["inherit_velocity"] = false
            });
            Changed();
            await PhysicsSeek(editor, 0.2);
            var emitted = Points(editor, attached);
            Check(emitted.Length == 2 && emitted[0].DistanceTo(new Vector3(9, 2, 0)) < 0.001,
                $"The powder source follows a named skeleton bone (count={emitted.Length}, first={emitted.FirstOrDefault()})");
        }
        finally
        {
            ResetPhysicsScene(editor);
            editor.QueueFree();
            view.QueueFree();
            await PhysicsFrames(3);
        }
    }
}
