using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class FogTransportOperations
{
    internal static byte[] RemapSolid(Settings state, Transform3D pose)
    {
        int n = state["fog_n"].AsInt32();
        var source = state["fog_solid"].AsByteArray();
        if (n is < 1 or > 32 || source.Length != n*n*n) return source;
        var prior = state["fog_pose"].AsTransform3D();
        if (prior == pose) return source;
        var dimensions = state["fog_size"].AsVector3();
        var points = Topology(n).Positions;
        var result = new byte[points.Length];
        var transform = prior.AffineInverse() * pose;
        if (!transform.IsFinite() || !dimensions.IsFinite() || dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0)
            return source;
        for (int i = 0; i < points.Length; i++)
        {
            var unit = (transform * (points[i] * dimensions)) / dimensions + Vector3.One * .5f;
            if (!unit.IsFinite() || unit.X < 0 || unit.Y < 0 || unit.Z < 0 || unit.X >= 1 || unit.Y >= 1 || unit.Z >= 1) continue;
            var p = unit * n;
            int x = Math.Min(n-1,(int)p.X), y = Math.Min(n-1,(int)p.Y), z = Math.Min(n-1,(int)p.Z);
            result[i] = source[x+n*(y+n*z)];
        }
        return result;
    }
}
