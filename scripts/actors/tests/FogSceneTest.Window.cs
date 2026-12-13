using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private void MovingWindowGrid()
    {
        using var solver = new FogTransportOperations();
        var rho = new float[512];
        const int source = 4 + 8 * (4 + 8 * 4);
        rho[source] = 2;
        using var state = solver.initialize(8, Vector3.One * 4, rho);
        state["fog_pose"] = Transform3D.Identity;
        var heat = new float[512]; heat[source] = 1;
        state["fog_heat"] = heat;
        state["fog_velocity"] = Enumerable.Repeat(Vector3.Right, 512).ToArray();
        var initial = Centroid(state);
        double mass = solver.total_mass(state);
        var next = new Transform3D(Basis.Identity, Vector3.Right * .5f);
        Check(solver.Recenter(state, next) && state["fog_density"].AsFloat32Array()[source - 1] == 2 &&
            (next * Centroid(state)).IsEqualApprox(initial),
            "Moving world window leaves a stationary fog parcel at its world position");
        Check(Math.Abs(state["fog_heat"].AsFloat32Array()[source - 1] - 1) < .00001f &&
            Math.Abs(state["fog_heat"].AsFloat32Array().Sum() - 1) < .00001f,
            "Moving world window preserves the hot fraction at its stationary world position");
        Check(Math.Abs(solver.total_mass(state) - mass) < .00001 &&
            state["fog_velocity"].AsVector3Array()[source - 1].IsEqualApprox(Vector3.Right),
            "Moving world window preserves overlapping density and physical velocity");
        var turned = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2), Vector3.Zero);
        Check(solver.Recenter(state, turned) && (turned * Centroid(state)).DistanceTo(initial) < .0001f &&
            Math.Abs(solver.total_mass(state) - mass) < .00001,
            "Rotating world window remaps concentration without carrying it around");
        var densities = state["fog_density"].AsFloat32Array();
        var rotatedHeat = state["fog_heat"].AsFloat32Array();
        Check(Math.Abs(rotatedHeat.Sum() - 1) < .00001f && rotatedHeat.Select((h, i) => (h, i)).All(p => Math.Abs(p.h - densities[p.i] * .5f) < .00001f),
            "Rotation remaps thermal mass with the same density parcel");
        var flow = state["fog_velocity"].AsVector3Array();
        Check(densities.Select((d, i) => (d, i)).Where(p => p.d > .0001f)
            .All(p => (turned.Basis * flow[p.i]).DistanceTo(Vector3.Right) < .0001f),
            "Rotating world window preserves world-space flow direction");
        Check(solver.Recenter(state, new Transform3D(Basis.Identity, Vector3.Right * 20)) &&
            solver.total_mass(state) == 0 && Math.Abs(state["fog_lost"].AsDouble() - mass) < .00001,
            "Fog leaving a moving window is accounted as outgoing concentration");
        Check(state["fog_heat"].AsFloat32Array().All(h => h == 0), "Hot smoke exits a moving window with the density that carries it");
        Check(!solver.Recenter(state, new Transform3D(Basis.FromScale(Vector3.Zero), Vector3.Zero)),
            "Invalid moving-window transforms are rejected");
    }

    // Exercise the actual timeline, fixed-step replay and saved bake rather than
    // just calling the grid remapper directly.
    private async Task MovingWindowTimeline(ActorTimelineEditor editor, ActorData fog)
    {
        var physics = (KiwiTimelinePhysics)editor.physics;
        foreach (string property in new[] { "position", "rotation", "volume_size" })
        {
            var track = fog.animation_track(new[] { property });
            if (track != null) fog.animation_tracks.Remove(track);
        }
        var emitter = editor.registry.get_object_definition("fog_emitter")!.create_object();
        emitter.set_value("shape", 0);
        emitter.set_value("position", Vector3.Zero);
        emitter.set_value("velocity", Vector3.Zero);
        emitter.set_value("inherit_velocity", false);
        emitter.set_value("mode", 1);
        emitter.set_value("burst", .2);
        fog.set_value("shape", 3);
        fog.set_value("boundary_mesh", "");
        fog.set_value("boundary_actor", "");
        fog.set_value("volume_size", Vector3.One * 4);
        fog.set_value("position", Vector3.Zero);
        fog.set_value("fog_motion_mode", 2);
        fog.set_value("fog_domain_behavior", 2);
        fog.set_value("fog_initial", 1);
        fog.set_value("fog_wind", Vector3.Zero);
        fog.set_value("fog_pressure_iterations", 0);
        fog.set_value("fog_boundaries", 0);
        fog.set_value("fog_obstacles", false);
        fog.set_value("fog_source_0", ActorObjectReference.from_object(emitter));
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(fog, new[] { "position" }, "Moving window", Vector3.Zero);
        editor.model.playhead_time = .5;
        editor.model.add_keyframe(fog, new[] { "position" }, "Moving window", Vector3.Right * .5f);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        Settings State() => physics.display_states[fog.id].AsGodotDictionary();
        await Seek(editor, 0);
        Vector3 initial = State()["fog_pose"].AsTransform3D() * Centroid(State());
        double mass = FogTransportSolver.total_mass(State());
        await Seek(editor, .5);
        var moved = State()["fog_pose"].AsTransform3D();
        var density = State()["fog_density"].AsFloat32Array();
        Check(mass > 0 && moved.Origin.DistanceTo(Vector3.Right * .5f) < .001f &&
            (moved * Centroid(State())).DistanceTo(initial) < .15f &&
            Math.Abs(FogTransportSolver.total_mass(State()) + State()["fog_lost"].AsDouble() - mass) < .0001,
            "A keyed moving world window preserves the stationary burst and accounts for clipped mass");
        await Seek(editor, .1);
        await Seek(editor, .5);
        Check(density.SequenceEqual(State()["fog_density"].AsFloat32Array()), "Moving window seeks reproduce fixed-step concentration");
        Variant baked = physics.bake_group(editor, 0, .5, 30);
        if (baked.VariantType == Variant.Type.Signal)
        {
            var signal = baked.AsSignal();
            baked = (await ToSignal(signal.Owner, signal.Name))[0];
        }
        await Seek(editor, .5);
        Check(baked.AsString().Length == 0 && State().GetValueOrDefault("fog_world_window", false).AsBool() &&
            State()["fog_pose"].AsTransform3D().IsEqualApprox(moved) && density.SequenceEqual(State()["fog_density"].AsFloat32Array()),
            "Moving-window bake preserves the domain mode, pose and density");
    }
}
