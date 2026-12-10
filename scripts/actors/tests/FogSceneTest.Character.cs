using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogSceneTest
{
    private async Task CharacterFogWake(ActorTimelineEditor editor, ActorData fog)
    {
        var physics = (KiwiTimelinePhysics)editor.physics;
        // Move the earlier collider clips out of the isolated fog fixture.
        foreach (var actor in editor.model.actors)
            if (actor != fog && actor.type_id.ToString() == "basic_mesh")
                actor.set_value("position", Vector3.Up * 20);
        var bones = new GArray
        {
            new Settings { ["name"] = "Root", ["id"] = "root", ["parent"] = -1, ["rest"] = Transform3D.Identity },
            new Settings { ["name"] = "Tip", ["id"] = "tip", ["parent"] = 0, ["rest"] = new Transform3D(Basis.Identity, Vector3.Up * 2) }
        };
        var rigClip = Create(editor, "skeleton_rig", new Settings
        {
            [new StringName("rig_bones")] = bones,
            [new StringName("position")] = new Vector3(-1, -1, 0),
            [new StringName("bone_poses")] = new Settings
            {
                ["root"] = new Settings { ["position"] = Vector3.Zero, ["rotation"] = Vector3.Zero, ["scale"] = Vector3.One },
                ["tip"] = new Settings { ["position"] = Vector3.Up * 2, ["rotation"] = Vector3.Zero, ["scale"] = Vector3.One }
            }
        });
        rigClip.start_time = 0; rigClip.duration = 2; rigClip.layer = editor.model.clips.Count - 1;
        var rig = editor.model.actor_for_id(rigClip.actor_id)!;
        // Rig arrays are model payload, not ordinary user-facing actor
        // properties. Author explicitly just as model-to-scene import does.
        rig.values["rig_bones"] = bones;
        rig.values["bone_poses"] = new Settings
        {
            ["root"] = new Settings { ["position"] = Vector3.Zero, ["rotation"] = Vector3.Zero, ["scale"] = Vector3.One },
            ["tip"] = new Settings { ["position"] = Vector3.Up * 2, ["rotation"] = Vector3.Zero, ["scale"] = Vector3.One }
        };
        fog.set_value("position", Vector3.Zero);
        fog.set_value("volume_size", Vector3.One * 4);
        fog.set_value("fog_obstacles", true);
        fog.set_value("fog_initial", 0);
        fog.set_value("fog_source_0", default(Variant));
        fog.set_value("fog_wind", Vector3.Zero);
        fog.set_value("fog_obstacle_motion", 1.0);
        fog.set_value("fog_character_proxies", true);
        fog.set_value("fog_character_radius", .2);
        fog.set_value("fog_pressure_iterations", 4);
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(rig, new[] { "position" }, "Character move", new Vector3(-1, -1, 0));
        editor.model.playhead_time = .5;
        editor.model.add_keyframe(rig, new[] { "position" }, "Character move", new Vector3(1, -1, 0));
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        Settings State() => physics.display_states[fog.id].AsGodotDictionary();
        await Seek(editor, 0);
        var initial = State()["fog_solid"].AsByteArray();
        int n = State()["fog_n"].AsInt32();
        var points = FogTransportOperations.Topology(n).Positions;
        var size = State()["fog_size"].AsVector3();
        var pose = State()["fog_pose"].AsTransform3D();
        var midpoint = physics.bone_world(rig.id, "Root", 0).Origin.Lerp(physics.bone_world(rig.id, "Tip", 0).Origin, .5f);
        int middle = Enumerable.Range(0, points.Length).OrderBy(i => (pose * (points[i] * size)).DistanceSquaredTo(midpoint)).First();
        Check(initial[middle] != 0 && initial.Count(v => v > 0) > 2,
            $"Bone segments occupy the character between joints on the first frame (cells={initial.Count(v => v > 0)}, midpoint={midpoint}, domain={pose.Origin})");
        await Seek(editor, .25);
        var current = State()["fog_solid"].AsByteArray();
        var speeds = State()["fog_boundary_velocity"].AsVector3Array();
        var density = State()["fog_density"].AsFloat32Array();
        Check(!current.SequenceEqual(initial) && speeds.Any(v => v.X > .2f) &&
            density.Where((_, i) => current[i] != 0).All(v => v == 0),
            $"A moving articulated character displaces fog and drives a localized boundary wake (cells={current.Count(v => v > 0)}, peak_x={speeds.Max(v => v.X):F3})");
        await Seek(editor, 0);
        await Seek(editor, .25);
        Check(State()["fog_density"].AsFloat32Array().SequenceEqual(density), "Character wake replays deterministically");
        fog.set_value("fog_character_proxies", false);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, .25);
        Check(State()["fog_solid"].AsByteArray().All(v => v == 0), "Disabling character obstacles clears articulated occupancy");
    }
}
