using Godot;
using System;
using System.Linq;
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
        state["fog_velocity"] = Enumerable.Repeat(Vector3.Right, 512).ToArray();
        var initial = Centroid(state);
        double mass = solver.total_mass(state);
        var next = new Transform3D(Basis.Identity, Vector3.Right * .5f);
        Check(solver.Recenter(state, next) && state["fog_density"].AsFloat32Array()[source - 1] == 2 &&
            (next * Centroid(state)).IsEqualApprox(initial),
            "Moving world window leaves a stationary fog parcel at its world position");
        Check(Math.Abs(solver.total_mass(state) - mass) < .00001 &&
            state["fog_velocity"].AsVector3Array()[source - 1].IsEqualApprox(Vector3.Right),
            "Moving world window preserves overlapping density and physical velocity");
        var turned = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2), Vector3.Zero);
        Check(solver.Recenter(state, turned) && (turned * Centroid(state)).DistanceTo(initial) < .0001f &&
            Math.Abs(solver.total_mass(state) - mass) < .00001,
            "Rotating world window remaps concentration without carrying it around");
        var densities = state["fog_density"].AsFloat32Array();
        var flow = state["fog_velocity"].AsVector3Array();
        Check(densities.Select((d, i) => (d, i)).Where(p => p.d > .0001f)
            .All(p => (turned.Basis * flow[p.i]).DistanceTo(Vector3.Right) < .0001f),
            "Rotating world window preserves world-space flow direction");
        Check(solver.Recenter(state, new Transform3D(Basis.Identity, Vector3.Right * 20)) &&
            solver.total_mass(state) == 0 && Math.Abs(state["fog_lost"].AsDouble() - mass) < .00001,
            "Fog leaving a moving window is accounted as outgoing concentration");
        Check(!solver.Recenter(state, new Transform3D(Basis.FromScale(Vector3.Zero), Vector3.Zero)),
            "Invalid moving-window transforms are rejected");
    }
}
