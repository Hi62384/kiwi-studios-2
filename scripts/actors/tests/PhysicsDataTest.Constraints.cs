using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task StructuralConstraints()
    {
        var editor = new ActorTimelineEditor();
        var viewport = new SubViewport { Size = new Vector2I(600, 400) };
        AddChild(editor);
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);

        async Task Seek(double time)
        {
            Physics(editor).mark_dirty();
            await PhysicsSeek(editor, time);
        }

        ActorData Part(Vector3 at, int role = 0, float mass = 1, Vector3? size = null) =>
            StructureElement(editor, at, role, mass, size);
        Settings Joint(ActorData actor, string id) =>
            PathMap(State(editor, actor), "structural", "links")[id].AsGodotDictionary();
        Vector3 Position(ActorData actor) => Pose(State(editor, actor)).Origin;
        Settings Body(ActorData actor) => actor.values["physics"].AsGodotDictionary();
        void Reset() => ResetPhysicsScene(editor);
        var upper = new Vector3(0, 3, 0);
        var lower = new Vector3(0, 1, 0);
        var pivot = new Vector3(0, 2, 0);

        try
        {
            for (int kind = 0; kind < 5; kind++)
            {
                Reset();
                var support = Part(upper, 1);
                var body = Part(lower);
                string id = Connect(editor, support, body, pivot, kind: kind);
                var link = Link(support, id);
                Body(body)["collision"] = false;
                if (kind == 1) Body(body)["angular_velocity"] = Vector3.Up * 90;
                if (kind == 2) Body(body)["forces"] = new GArray
                {
                    new Settings { ["time"] = 0, ["duration"] = 1, ["force"] = Vector3.Right * 100 }
                };
                if (kind is 3 or 4)
                {
                    link["pivot"] = Vector3.Zero;
                    link["target_pivot"] = Vector3.Zero;
                    link["length"] = 2;
                }
                if (kind == 4) link["stiffness"] = 30;
                await Seek(0.6);
                var pose = Pose(State(editor, body));
                switch (kind)
                {
                    case 0: Check(pose.Origin.Y > 0.99, "Fixed joint constrains translation and orientation"); break;
                    case 1: Check(Math.Abs(pose.Basis.GetEuler().Y) > 0.2 && pose.Origin.Y > 0.98, "Hinge rotates about its axis"); break;
                    case 2: Check(Math.Abs(pose.Origin.X) < 0.05 && pose.Origin.Y < 0.9, "Slider resists transverse force"); break;
                    case 3: Check(pose.Origin.DistanceTo(Position(support)) < 2.01, "Cable constrains maximum length"); break;
                    case 4: Check(pose.Origin.Y is > -0.5f and < 0.95f, "Spring stretches under load"); break;
                }
            }

            Reset();
            var hingeBase = Part(upper, 1);
            var hinged = Part(lower);
            string hingeId = Connect(editor, hingeBase, hinged, pivot, kind: 1);
            var hingeSettings = Link(hingeBase, hingeId);
            hingeSettings["angular_limits"] = true;
            hingeSettings["angular_min"] = -20.0;
            hingeSettings["angular_max"] = 20.0;
            hingeSettings["prevent_failure"] = true;
            Body(hinged)["collision"] = false;
            Body(hinged)["angular_velocity"] = Vector3.Up * 90;
            await Seek(.6);
            double Twist() => Math.Abs(Mathf.RadToDeg(Pose(State(editor, hinged)).Basis.GetEuler().Y));
            double limited = Twist();
            Check(limited is > 5 and <= 20.75, $"Structural hinge respects its authored angular limit ({limited:F2} degrees)");
            KiwiStructure.set_value(editor.model, hingeBase, hingeId, "angular_limits", false);
            await Seek(.6);
            Check(Twist() > limited + 8, "Disabling the angular limit restores free hinge rotation");
            editor.model.undo();
            await Seek(.6);
            Check(Math.Abs(Twist() - limited) < .001, "Undo and replay restore the same limited hinge pose");
            Reset();
            hingeBase = Part(upper, 1);
            hinged = Part(lower);
            hingeId = Connect(editor, hingeBase, hinged, pivot, kind: 1);
            hingeSettings = Link(hingeBase, hingeId);
            hingeSettings["angular_limits"] = true;
            hingeSettings["angular_min"] = -25.0;
            hingeSettings["angular_max"] = 25.0;
            hingeSettings["angle_drive"] = true;
            hingeSettings["drive_angle"] = 45.0;
            hingeSettings["drive_torque"] = 100.0;
            hingeSettings["prevent_failure"] = true;
            Body(hinged)["collision"] = false;
            await Seek(.6);
            Check(Twist() is > 24 and < 25.75, $"A driven hinge moves to the closest allowed target ({Twist():F2} degrees)");
            KiwiStructure.set_value(editor.model, hingeBase, hingeId, "drive_torque", 0.0);
            await Seek(.6);
            Check(Twist() < .1, "Zero drive torque leaves the hinge at rest");
            editor.model.undo();
            await Seek(.6);
            Check(Twist() is > 24 and < 25.75, "Undo restores the driven hinge motion");
            var driveTrack = new[] { "structure_connections", hingeId, "drive_angle" };
            foreach (double at in new[] { 0.0, .4 })
            {
                editor.canvas!.playhead = at;
                editor.model.playhead_time = at;
                editor.model.add_keyframe(hingeBase, driveTrack, "Hinge target angle", at == 0 ? 0 : -15.0);
            }
            await Seek(.6);
            Check(Twist() is > 14.75 and < 15.25 && hingeBase.animation_track(driveTrack)?.keys.Count == 2,
                "A keyed hinge drive evaluates the target angle through the physics timeline");

            Reset();
            var first = Part(new Vector3(0, 4, 0));
            var second = Part(pivot);
            Connect(editor, first, second, upper);
            await Seek(0.6);
            Check(Position(first).Y < 3 && Position(second).Y < 1 &&
                !State(editor, first)["structural"].AsGodotDictionary()["supported"].AsBool(), "Unanchored joint island falls");
            Reset();
            var ground = Part(Vector3.Down * 0.5f, 1, size: new Vector3(10, 1, 10));
            var loose = Part(Vector3.Up * 1.1f);
            loose.parent_id = ground.id;
            await Seek(0.6);
            Check(loose.get_value("structure_connections").AsGodotDictionary().Count == 0 &&
                Position(loose).Y is > 0.4f and < 0.6f, "Parented loose blocks transfer contact loads without a weld");
            Reset();
            var weak = Part(upper + Vector3.Left * 3, 1);
            var strong = Part(upper + Vector3.Right * 3, 1);
            string weakId = Connect(editor, weak, Part(lower + Vector3.Left * 3, mass: 3), pivot + Vector3.Left * 3, 10);
            string strongId = Connect(editor, strong, Part(lower + Vector3.Right * 3, mass: 3), pivot + Vector3.Right * 3, 500);
            await Seek(0.6);
            Check(Joint(weak, weakId)["broken"].AsBool() && !Joint(strong, strongId)["broken"].AsBool(), "Identical loads break weak connections");
            string signature = Physics(editor).signature;
            KiwiStructure.set_value(editor.model, strong, strongId, "strength", 0.001);
            await Seek(0.6);
            Check(signature != Physics(editor).signature && Joint(strong, strongId)["broken"].AsBool(), "Strength edits invalidate cached outcomes");
            editor.model.undo();
            await Seek(0.6);
            Check(!Joint(strong, strongId)["broken"].AsBool(), "Undo restores intact simulation");

            Reset();
            var anchor = Part(upper, 1);
            var beam = Part(upper + Vector3.Right * 2, mass: 3);
            string joint = Connect(editor, anchor, beam, upper, 100000);
            Link(anchor, joint)["breaking_torque"] = 2;
            await Seek(0.3);
            Check(Joint(anchor, joint)["broken"].AsBool() &&
                Joint(anchor, joint)["reason"].AsString() == "Bending / torsion overload", $"Lever-arm torque breaks joints below their direct-force limit ({Joint(anchor, joint)["reason"]})");
            for (int material = 0; material < 2; material++)
            {
                Reset();
                anchor = Part(upper, 1);
                beam = Part(lower, mass: 8);
                joint = Connect(editor, anchor, beam, pivot, 100000);
                Link(anchor, joint)["stiffness"] = 100;
                beam.set_value("destruction_enabled", true);
                beam.set_value("destruction_mode", 2);
                beam.set_value("destruction_material", ActorObjectReference.from_object(KiwiDestructionMaterial.preset(material)));
                Body(beam)["collision"] = false;
                await Seek(1.2);
                var state = State(editor, beam);
                bool detached = state.TryGetValue("destruction_detached", out var value) && value.AsBool();
                Check(detached == (material == 0), material == 0 ? $"Brittle material fractures from structural strain ({state.GetValueOrDefault("destruction_error","")})" : "Ductile material withstands identical strain");
            }

            StructuralModelReferences(editor.registry);
            Reset();
            anchor = Part(upper, 1);
            beam = Part(lower);
            Connect(editor, anchor, beam, pivot, 1000);
            foreach (double time in new[] { 0.0, 0.2 })
            {
                editor.canvas!.playhead = time;
                editor.model.playhead_time = time;
                editor.model.add_keyframe(anchor, new[] { "structure_enabled" }, "Support active", time == 0, true);
            }
            await Seek(0.5);
            Check(!State(editor, anchor)["active"].AsBool() && Position(beam).Y < 0.9, "Animated deactivation releases support at the authored time");
            Reset();
            anchor = Part(upper, 1);
            beam = Part(lower);
            joint = Connect(editor, anchor, beam, pivot, 16);
            Link(anchor, joint)["damage_rate"] = 20;
            await Seek(0.1);
            bool intact = !Joint(anchor, joint)["broken"].AsBool();
            await Seek(1.8);
            var fatigue = Joint(anchor, joint);
            Check(intact && fatigue["broken"].AsBool() && fatigue["damage"].AsDouble() > 0, "Accumulated fatigue breaks a connection under repeated loading");
            Reset();
            anchor = Part(upper, 1);
            beam = Part(lower);
            Connect(editor, anchor, beam, lower + Vector3.Right * 0.25f, 100000);
            beam.set_value("destruction_enabled", true);
            var split = KiwiDestructionDefinition.operation(0, 0.3);
            split["impulse"] = 0;
            KiwiDestructionDefinition.edit(editor.model, beam, new Settings { ["split"] = split });
            await Seek(0.6);
            var edges = ((KiwiStructureBridge)Physics(editor).structure).edges;
            Check(edges.Count == 1 && edges[0].AsGodotDictionary()["b"].AsGodotDictionary()["id"].AsString().Contains(":fragment:", StringComparison.Ordinal),
                "Surviving fractured material retains its attachment");
            var proposals = KiwiStructure.candidates(new GArray { anchor, beam }, new Settings
            {
                [anchor.id] = new Aabb(Vector3.Zero, Vector3.One),
                [beam.id] = new Aabb(Vector3.Right * 1.04f, Vector3.One)
            }, 0.05);
            Check(proposals.Count == 1, "Nearby boundary search proposes an attachment for review");

            Reset();
            var floor = Part(Vector3.Up * 2.5f, mass: 8, size: new Vector3(4, 0.3f, 2));
            var column = Part(Vector3.Up * 3.5f, size: new Vector3(0.3f, 2, 0.3f));
            var roof = Part(Vector3.Up * 4.6f, mass: 5, size: new Vector3(4, 0.3f, 2));
            Connect(editor, floor, column, Vector3.Up * 2.8f);
            Connect(editor, column, roof, Vector3.Up * 4.3f);
            var left = Part(new Vector3(-1.5f, 1.2f, 0), 1);
            var right = Part(new Vector3(1.5f, 1.2f, 0), 1);
            Body(left)["collision"] = Body(right)["collision"] = false;
            string leftId = Connect(editor, left, floor, new Vector3(-1.5f, 2.4f, 0), 80);
            string rightId = Connect(editor, right, floor, new Vector3(1.5f, 2.4f, 0), 80);
            Link(left, leftId)["break_at"] = 0.5;
            await Seek(0.4);
            bool standing = Position(floor).Y > 2.45 && Position(roof).Y > 4.5;
            await Seek(1.5);
            Check(standing && Joint(right, rightId)["broken"].AsBool() && Position(floor).Y < 2 && Position(roof).Y < 4,
                "A directed support break overloads the other column and progressively collapses both floors");
        }
        finally
        {
            Reset();
            editor.QueueFree();
            viewport.QueueFree();
            await PhysicsFrames(3);
        }
    }

    private void StructuralModelReferences(ActorRegistry registry)
    {
        using var document = new KiwiModelDocument();
        var first = new KiwiModelComponent { id = "a", mesh = KiwiModelPrimitives.box(Vector3.One) };
        var second = first.copy_component();
        second.id = "b";
        second.transform = new Transform3D(Basis.Identity, Vector3.Right * 2);
        document.components.Add(first);
        document.components.Add(second);
        first.structural = new Settings
        {
            [new StringName("structure_enabled")] = true,
            [new StringName("structure_role")] = 1,
            [new StringName("structure_connections")] = new Settings { ["joint"] = KiwiStructure.connection("b") }
        };
        second.structural = new Settings { [new StringName("structure_enabled")] = true };
        using var scene = document.actor_scene(registry, "");
        Check(scene.actors.Count == 2 && Link(scene.actors[0], "joint")["target"].AsString() == "b", "Instancing preserves model assembly targets");
        using var session = new KiwiModelSession { document = document };
        session.selected.Add("a");
        session.selected.Add("b");
        session.duplicate_selected();
        var components = session.document.components;
        Check(PathMap(components[2].structural, "structure_connections", "joint")["target"].AsString() == components[3].id,
            "Duplicated model components link to the new components");
        using var actor = registry.get_definition("basic_shape")!.create_actor(new Settings
        {
            [new StringName("structure_connections")] = new Settings { ["joint"] = KiwiStructure.connection("old") }
        });
        KiwiStructure.remap_actor(actor, new Settings { ["old"] = "new" });
        Check(Link(actor, "joint")["target"].AsString() == "new", "Copied actor assemblies remap their structural targets");
    }
}
