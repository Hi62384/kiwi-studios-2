using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private async Task PrimitiveDomainTimeline(ActorTimelineEditor editor)
    {
        var physics = (KiwiTimelinePhysics)editor.physics;
        var fog = TransportFog(editor, false);
        fog.set_value("position", Vector3.Zero);
        fog.set_value("volume_size", new Vector3(4, 4, 3));
        fog.set_value("fog_initial", 0);
        fog.set_value("fog_source_0", default(Variant));
        fog.set_value("fog_obstacles", false);
        fog.set_value("fog_boundaries", 1);
        fog.set_value("fog_wind", Vector3.Right * 2);
        fog.set_value("fog_pressure_iterations", 4);
        using var fields = new FogFieldOperations();
        Settings State() => physics.display_states[fog.id].AsGodotDictionary();
        foreach (int shape in new[] { 0, 1, 2, 5, 6 })
        {
            fog.set_value("shape", shape);
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            physics.mark_dirty();
            await Seek(editor, 0);
            using var initial = State();
            int n = initial["fog_n"].AsInt32();
            var size = initial["fog_size"].AsVector3();
            var points = FogTransportOperations.Topology(n).Positions;
            int primitive = shape switch { 0 => 2, 1 => 4, 2 => 3, 5 => 1, _ => 5 };
            var expected = points.Select(p => fields.shape_distance(p * size, size, primitive) > 0 ? (byte)1 : (byte)0).ToArray();
            double mass = FogTransportSolver.total_mass(initial);
            Check(expected.Any(v => v != 0) && expected.Any(v => v == 0) &&
                initial["fog_solid"].AsByteArray().SequenceEqual(expected) && mass > 0,
                $"Sealed primitive {shape} uses its authored shape as the physical enclosure");
            await Seek(editor, .4);
            using var later = State();
            var density = later["fog_density"].AsFloat32Array();
            Check(later["fog_solid"].AsByteArray().SequenceEqual(expected) &&
                density.Where((_, i) => expected[i] != 0).All(v => v == 0) &&
                Math.Abs(FogTransportSolver.total_mass(later) - mass) < .0005,
                $"Sealed primitive {shape} retains density and excludes exterior cells during transport");
        }
        fog.set_value("fog_boundaries", 0);
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        physics.mark_dirty();
        await Seek(editor, .4);
        using var open = State();
        Check(open["fog_solid"].AsByteArray().All(v => v == 0),
            "Opening a primitive restores its unrestricted rectangular transport window");
    }
}
