using System;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PowderSolverOperations
{
    // Deposited grains are attached to their support until an actual
    // impact exceeds the authored displacement/adhesion resistance.
    // Keep stable IDs and all state arrays, then allow the same contact
    // to transfer momentum to the newly dynamic grain.
    private static void ReleaseDeposit(Frame frame, int grain, float[] authoredInverse)
    {
        var batch = frame.Batches[frame.Owners[grain]];
        int slot = frame.Slots[grain];
        if (!batch.Moving || (uint)slot >= (uint)batch.Phase.Length || batch.Phase[slot] != 1) return;
        batch.Phase[slot] = 0;
        if ((uint)slot < (uint)batch.Settle.Length) batch.Settle[slot] = 0;
        batch.Sleep[slot] = 0;
        using var deposits = Get(batch.State, "powder_deposits", new Settings()).AsGodotDictionary();
        deposits.Remove(batch.Ids[slot]);
        batch.State["powder_deposits"] = deposits;
        batch.State["powder_releases"] = Get(batch.State, "powder_releases", 0).AsInt64() + 1;
        float inverse = frame.Masses[grain] > 0 ? 1 / Math.Max(1e-9f, frame.Masses[grain]) : 0;
        if ((uint)grain < (uint)authoredInverse.Length) authoredInverse[grain] = inverse;
        if (frame.Active.Length != frame.Positions.Length || frame.Active[grain]) frame.Inverse[grain] = inverse;
    }

    private static void TryDislodge(Frame frame, int grain, int striker, Vector3 normal, double overlap, double step)
    {
        if (frame.Inverse[grain] > 0 || frame.Inverse[striker] <= 0 || overlap < frame.Radii[grain] * .005 ||
            !double.IsFinite(step) || step <= 0) return;
        var batch = frame.Batches[frame.Owners[grain]];
        int slot = frame.Slots[grain];
        if (!batch.Moving || (uint)slot >= (uint)batch.Phase.Length || batch.Phase[slot] != 1 ||
            !Get(batch.Settings, "powder_displacement", true).AsBool()) return;
        var impact = frame.Velocities[striker] - frame.Velocities[grain];
        double closing = impact.Dot(normal);
        // A light striker has less momentum available to release a heavy deposit.
        double mass = frame.Masses[grain], strikingMass = frame.Masses[striker];
        double equivalentSpeed = Math.Max(0, closing) * strikingMass / (mass + strikingMass);
        double resistance = Math.Max(0, Get(batch.Settings, "powder_displacement_resistance", .2).AsDouble()) *
            (1 + Math.Max(0, batch.Compaction[slot]));
        resistance += Math.Max(0, Get(batch.Settings, "powder_adhesion", 0).AsDouble()) * step / Math.Max(1e-9, mass);
        if (double.IsFinite(equivalentSpeed) && double.IsFinite(resistance) && equivalentSpeed > resistance)
            ReleaseDeposit(frame, grain, frame.AuthoredInverse);
    }
}
