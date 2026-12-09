using Godot;
using System;

public partial class PowderSolverOperations
{
    private static bool Rotates(Frame frame, int grain) =>
        frame.Inverse[grain] > 0 && frame.Batches[frame.Owners[grain]].Rotating;

    private static Vector3 GrainSpin(Frame frame, int grain)
    {
        var batch = frame.Batches[frame.Owners[grain]];
        int slot = frame.Slots[grain];
        return (uint)slot < (uint)batch.Spins.Length ? batch.Spins[slot] : Vector3.Zero;
    }

    private static Vector3 AngularSurfaceVelocity(Frame frame, int grain, Vector3 arm) =>
        GrainSpin(frame, grain).Cross(arm);

    private static float RotationalInverseMass(Frame frame, int grain, Vector3 arm, Vector3 direction)
    {
        if (!Rotates(frame, grain)) return 0;
        var axis = arm.Cross(direction);
        return AngularResponse(frame, grain, axis).Dot(axis) * frame.Inverse[grain];
    }

    private static void ApplyTangentialTorque(Frame frame, int grain, Vector3 arm, Vector3 deltaVelocity)
    {
        if (!Rotates(frame, grain)) return;
        var batch = frame.Batches[frame.Owners[grain]];
        int slot = frame.Slots[grain];
        batch.Spins[slot] = (batch.Spins[slot] +
            AngularResponse(frame, grain, arm.Cross(deltaVelocity))).LimitLength(360);
    }

    private static void AdvanceGrainRotations(Frame frame, int substeps)
    {
        for (int grain = 0; grain < frame.Positions.Length; grain++)
        {
            if (!Rotates(frame, grain)) continue;
            var batch = frame.Batches[frame.Owners[grain]];
            int slot = frame.Slots[grain];
            double step = batch.Step / substeps * ActivePortion(frame, grain);
            double damping = batch.Settings["damping"].AsDouble() +
                (frame.Contacts[grain] > 0 ? 8 * batch.Rolling : 0);
            Vector3 spin = batch.Spins[slot] * (float)Math.Exp(-damping * step);
            if (!spin.IsFinite() || batch.Sleep[slot] >= batch.Settings["sleep_delay"].AsDouble())
                spin = Vector3.Zero;
            batch.Spins[slot] = spin;
            float speed = spin.Length();
            if (!(speed > .00001f && step > 0)) continue;
            var stepRotation = new Quaternion(spin / speed, (float)(speed * step));
            Quaternion previous = PowderAngularMotion.Orientation(batch.Orientations[slot]);
            batch.Orientations[slot] = PowderAngularMotion.Pack((stepRotation * previous).Normalized());
        }
    }

    private static void ApplyGrainFriction(Frame frame, int i, int j, Vector3 normal, Vector3 armI, Vector3 armJ,
        double supportImpulse, double inverseMass, double step, Batch a, Batch b)
    {
        var relative = (frame.Positions[i] - frame.Previous[i]) - (frame.Positions[j] - frame.Previous[j]);
        bool angular = a.Rotating || b.Rotating;
        if (angular)
            relative += (AngularSurfaceVelocity(frame, i, armI) - AngularSurfaceVelocity(frame, j, armJ)) * (float)step;
        var tangent = relative - normal * relative.Dot(normal);
        double length = tangent.Length();
        if (length <= 1e-9) return;
        var direction = tangent / (float)length;
        double effective = angular ? inverseMass + RotationalInverseMass(frame, i, armI, direction) +
            RotationalInverseMass(frame, j, armJ, direction) : inverseMass;
        double support = supportImpulse * effective;
        double muStatic = Math.Sqrt(a.StaticFriction * b.StaticFriction);
        double muDynamic = Math.Sqrt(a.SlidingFriction * b.SlidingFriction) + Math.Sqrt(a.Rolling * b.Rolling);
        double fraction = length < muStatic * support ? 1 : Math.Min(1, muDynamic * support / length);
        var correction = tangent * (float)(fraction / effective);
        var aChange = -correction * frame.Inverse[i];
        var bChange = correction * frame.Inverse[j];
        frame.Positions[i] += aChange;
        frame.Positions[j] += bChange;
        if (a.Rotating) ApplyTangentialTorque(frame, i, armI, aChange / (float)step);
        if (b.Rotating) ApplyTangentialTorque(frame, j, armJ, bChange / (float)step);
    }
}
