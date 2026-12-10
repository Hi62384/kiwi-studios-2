using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class FogTransportOperations
{
    // Conservative forward remap into the new moving grid. Velocities remain
    // physical world-space velocities expressed in the new local basis.
    // An attached domain deliberately does not use this operation.
    internal bool Recenter(Settings state, Transform3D next)
    {
        int n = state.GetValueOrDefault("fog_n", 0).AsInt32();
        var size = state.GetValueOrDefault("fog_size", Vector3.Zero).AsVector3();
        var prior = state.GetValueOrDefault("fog_pose", Transform3D.Identity).AsTransform3D();
        if (n is < 4 or > 32 || !size.IsFinite() || size.X <= 0 || size.Y <= 0 || size.Z <= 0 ||
            !prior.IsFinite() || !next.IsFinite() ||
            Math.Abs(prior.Basis.Determinant()) < .5f || Math.Abs(next.Basis.Determinant()) < .5f)
            return false;
        if (prior == next) return true;
        var oldDensity = state["fog_density"].AsFloat32Array();
        var oldVelocity = state["fog_velocity"].AsVector3Array();
        int count = n * n * n;
        if (oldDensity.Length != count || oldVelocity.Length != count) return false;
        var oldHeat = state.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
        bool thermal = oldHeat.Length == count;
        using var trappedHeat = state.GetValueOrDefault("fog_trapped_heat", new Settings()).AsGodotDictionary();
        var relative = next.AffineInverse() * prior;
        if (!relative.IsFinite()) return false;

        // Recover hidden concentration before remapping. Obstacle occupancy
        // will be rasterized at the new pose on the next simulation step.
        using var trapped = state.GetValueOrDefault("fog_trapped", new Settings()).AsGodotDictionary();
        foreach (var item in trapped)
        {
            int cell = item.Key.AsInt32();
            float amount = item.Value.AsSingle();
            if ((uint)cell < (uint)count && float.IsFinite(amount) && amount > 0)
            {
                oldDensity[cell] += amount;
                if (thermal && trappedHeat.TryGetValue(item.Key, out var stored) && float.IsFinite(stored.AsSingle()))
                    oldHeat[cell] += Math.Clamp(stored.AsSingle(), 0, amount);
            }
        }
        var density = new double[count];
        var heat = thermal ? new double[count] : Array.Empty<double>();
        var momentum = new Vector3[count];
        var flow = new Vector3[count];
        var coverage = new float[count];
        var positions = Topology(n).Positions;
        double total = 0;
        for (int cell = 0; cell < count; cell++)
        {
            double amount = float.IsFinite(oldDensity[cell]) ? Math.Max(0, oldDensity[cell]) : 0;
            total += amount;
            double hot = thermal && float.IsFinite(oldHeat[cell]) ? Math.Clamp((double)oldHeat[cell], 0, amount) : 0;
            var velocity = relative.Basis * oldVelocity[cell];
            if (!velocity.IsFinite()) velocity = Vector3.Zero;
            var p = ((relative * (positions[cell] * size)) / size + Vector3.One * .5f) * n - Vector3.One * .5f;
            if (!p.IsFinite() || p.X <= -1 || p.Y <= -1 || p.Z <= -1 || p.X >= n || p.Y >= n || p.Z >= n) continue;
            var floor = p.Floor();
            var f = p - floor;
            for (int z = 0; z < 2; z++)
            for (int y = 0; y < 2; y++)
            for (int x = 0; x < 2; x++)
            {
                int cx = (int)floor.X + x, cy = (int)floor.Y + y, cz = (int)floor.Z + z;
                if ((uint)cx >= (uint)n || (uint)cy >= (uint)n || (uint)cz >= (uint)n) continue;
                float weight = (x == 0 ? 1 - f.X : f.X) * (y == 0 ? 1 - f.Y : f.Y) * (z == 0 ? 1 - f.Z : f.Z);
                if (weight <= 0) continue;
                int i = cx + n * (cy + n * cz);
                double mass = amount * weight;
                density[i] += mass;
                if (thermal) heat[i] += hot * weight;
                momentum[i] += velocity * (float)mass;
                flow[i] += velocity * weight;
                coverage[i] += weight;
            }
        }
        var result = new float[count];
        var resultHeat = thermal ? new float[count] : Array.Empty<float>();
        var velocities = new Vector3[count];
        double retained = 0;
        for (int i = 0; i < count; i++)
        {
            result[i] = (float)Math.Min(float.MaxValue, density[i]);
            retained += result[i];
            if (thermal) resultHeat[i] = (float)Math.Clamp(heat[i], 0, result[i]);
            var v = density[i] > 0 ? momentum[i] / (float)density[i] :
                coverage[i] > 0 ? flow[i] / coverage[i] : Vector3.Zero;
            velocities[i] = v.IsFinite() ? v : Vector3.Zero;
        }
        double cellVolume = (double)size.X * size.Y * size.Z / count;
        state["fog_lost"] = Number(state, "fog_lost") + Math.Max(0, total - retained) * cellVolume;
        state["fog_density"] = result;
        if (thermal) state["fog_heat"] = resultHeat; else state.Remove("fog_heat");
        state.Remove("fog_trapped_heat");
        state["fog_velocity"] = velocities;
        state["fog_pressure"] = new float[count];
        state["fog_solid"] = new byte[count];
        state["fog_boundary_velocity"] = new Vector3[count];
        state["fog_trapped"] = new Settings();
        state["fog_pose"] = next;
        return true;
    }
}
