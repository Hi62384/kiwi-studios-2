using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class FogTransportOperations
{
    private readonly record struct Overlap(int Cell, double Length);

    internal bool Resize(Settings state, int requested, Vector3 dimensions)
    {
        int before = state.GetValueOrDefault("fog_n", 0).AsInt32();
        var previousSize = state.GetValueOrDefault("fog_size", Vector3.Zero).AsVector3();
        if (before is < 4 or > 32 || !previousSize.IsFinite() || !dimensions.IsFinite() ||
            previousSize.X <= 0 || previousSize.Y <= 0 || previousSize.Z <= 0) return false;
        int n = Math.Clamp(requested, 4, 32);
        var size = dimensions.Abs().Max(Vector3.One * .01f);
        if (n == before && size.IsEqualApprox(previousSize)) return true;
        var oldDensity = state["fog_density"].AsFloat32Array();
        var oldVelocity = state["fog_velocity"].AsVector3Array();
        if (oldDensity.Length != before * before * before || oldVelocity.Length != oldDensity.Length) return false;
        var oldHeat = state.GetValueOrDefault("fog_heat", Array.Empty<float>()).AsFloat32Array();
        bool thermal = oldHeat.Length == oldDensity.Length;
        using var trappedHeat = state.GetValueOrDefault("fog_trapped_heat", new Settings()).AsGodotDictionary();
        using var trapped = state["fog_trapped"].AsGodotDictionary();
        foreach (var entry in trapped)
        {
            int index = entry.Key.AsInt32();
            if ((uint)index < oldDensity.Length)
            {
                oldDensity[index] += Math.Max(0f, entry.Value.AsSingle());
                if (thermal && trappedHeat.TryGetValue(entry.Key, out var value)) oldHeat[index] += Math.Max(0f, value.AsSingle());
            }
        }

        var xMap = Coverage(before, n, previousSize.X, size.X);
        var yMap = Coverage(before, n, previousSize.Y, size.Y);
        var zMap = Coverage(before, n, previousSize.Z, size.Z);
        int count = n * n * n;
        var density = new float[count];
        var heat = thermal ? new float[count] : Array.Empty<float>();
        var velocity = new Vector3[count];
        double cellVolume = (double)size.X * size.Y * size.Z / count;
        double retained = 0;
        for (int z = 0; z < n; z++)
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            double mass = 0, heatMass = 0, intersectedVolume = 0;
            double momentumX = 0, momentumY = 0, momentumZ = 0;
            double flowX = 0, flowY = 0, flowZ = 0;
            foreach (var priorZ in zMap[z])
            foreach (var priorY in yMap[y])
            foreach (var priorX in xMap[x])
            {
                int cell = priorX.Cell + before * (priorY.Cell + before * priorZ.Cell);
                double share = priorX.Length * priorY.Length * priorZ.Length;
                double amount = (float.IsFinite(oldDensity[cell]) ? Math.Max(0, oldDensity[cell]) : 0) * share;
                var priorVelocity = oldVelocity[cell].IsFinite() ? oldVelocity[cell] : Vector3.Zero;
                mass += amount;
                if (thermal && float.IsFinite(oldHeat[cell])) heatMass += Math.Clamp((double)oldHeat[cell], 0, Math.Max(0, oldDensity[cell])) * share;
                intersectedVolume += share;
                momentumX += priorVelocity.X * amount; momentumY += priorVelocity.Y * amount; momentumZ += priorVelocity.Z * amount;
                flowX += priorVelocity.X * share; flowY += priorVelocity.Y * share; flowZ += priorVelocity.Z * share;
            }
            int index = x + n * (y + n * z);
            density[index] = (float)(mass / cellVolume);
            if (thermal) heat[index] = (float)Math.Min(mass / cellVolume, heatMass / cellVolume);
            // A small volume or low density still carries a valid velocity.
            // Avoid a fixed mass threshold that changes behavior with scale.
            velocity[index] = mass > 0 ? new Vector3((float)(momentumX / mass), (float)(momentumY / mass), (float)(momentumZ / mass)) :
                intersectedVolume > 0 ? new Vector3((float)(flowX / intersectedVolume), (float)(flowY / intersectedVolume), (float)(flowZ / intersectedVolume)) : Vector3.Zero;
            retained += mass;
        }
        double previousAmount = 0;
        foreach (float amount in oldDensity) if (float.IsFinite(amount)) previousAmount += Math.Max(0, amount);
        double previousVolume = (double)previousSize.X * previousSize.Y * previousSize.Z / oldDensity.Length;
        state["fog_lost"] = Number(state, "fog_lost") + Math.Max(0, previousAmount * previousVolume - retained);
        state["fog_n"] = n;
        state["fog_size"] = size;
        state["fog_density"] = density;
        if (thermal) state["fog_heat"] = heat; else state.Remove("fog_heat");
        state.Remove("fog_trapped_heat");
        state["fog_velocity"] = velocity;
        state["fog_pressure"] = new float[count];
        state["fog_solid"] = new byte[count];
        state["fog_boundary_velocity"] = new Vector3[count];
        state["fog_trapped"] = new Settings();
        return true;
    }

    private static List<Overlap>[] Coverage(int before, int after, double priorSize, double nextSize)
    {
        var map = new List<Overlap>[after];
        double oldStep = priorSize / before, nextStep = nextSize / after;
        for (int cell = 0; cell < after; cell++)
        {
            var slices = map[cell] = new List<Overlap>();
            double lo = -nextSize / 2 + cell * nextStep, hi = lo + nextStep;
            for (int old = 0; old < before; old++)
            {
                double start = -priorSize / 2 + old * oldStep;
                double overlap = Math.Min(hi, start + oldStep) - Math.Max(lo, start);
                if (overlap > 0) slices.Add(new Overlap(old, overlap));
            }
        }
        return map;
    }
}
