using System;
using System.Collections.Generic;
using Godot;
using Bones = Godot.Collections.Array;

internal static class RigChainReach
{
    internal const int MaximumLength = 8;

    internal static int Available(Bones bones, int tip)
    {
        int count = 0;
        var visited = new int[MaximumLength];
        while (count < MaximumLength && tip >= 0 && tip < bones.Count &&
            Array.IndexOf(visited, tip, 0, count) < 0)
        {
            using var bone = bones[tip].AsGodotDictionary();
            if (!Uniform(bone["scale"].AsVector3())) break;
            visited[count++] = tip;
            if (!bone.GetValueOrDefault("connected", false).AsBool()) break;
            tip = bone["parent"].AsInt32();
        }
        return count;
    }

    internal static int Root(Bones bones, int tip, int length)
    {
        for (int i = 1; i < length; i++)
        {
            using var bone = bones[tip].AsGodotDictionary();
            tip = bone["parent"].AsInt32();
        }
        return tip;
    }

    private static bool Uniform(Vector3 value) =>
        value.IsFinite() && value.X > .0001f && Mathf.IsEqualApprox(value.X, value.Y) && Mathf.IsEqualApprox(value.X, value.Z);

    internal static bool Solve(Bones bones, int tip, int length, Vector3 goal, Vector3 pole, Func<int, int> parentOf,
        Func<int, Transform3D> globalPose, Func<int, Vector3> localScale, out int[] chain, out Quaternion[] rotations,
        Vector2? flexion = null, Func<int, Vector2>? jointFlexion = null)
    {
        chain = Array.Empty<int>();
        rotations = Array.Empty<Quaternion>();
        if (length < 3 || length > Available(bones, tip) || !goal.IsFinite() || !pole.IsFinite()) return false;
        chain = new int[length];
        for (int index = length - 1; index >= 0; index--)
        {
            // The live skeleton hierarchy can differ from authored metadata.
            // Detect cycles in that hierarchy before using its poses.
            for(int later=index+1;later<length;later++)if(chain[later]==tip)return false;
            chain[index] = tip;
            if (!Uniform(localScale(tip))) return false;
            using var authoredBone=bones[tip].AsGodotDictionary();
            int parent=parentOf(tip);
            if(authoredBone["parent"].AsInt32()!=parent)return false;
            tip = parent;
            if (index > 0 && (tip < 0 || tip >= bones.Count)) return false;
        }
        if (tip < -1 || tip >= bones.Count || Array.IndexOf(chain, tip) >= 0) return false;
        var parentWorld = tip >= 0 ? globalPose(tip) : Transform3D.Identity;
        if (!RigBindingGeometry.ValidTransform(parentWorld)) return false;
        var inverse = parentWorld.AffineInverse();
        var transforms = new Transform3D[length];
        var rest = new Vector3[length + 1];
        for (int i = 0; i < length; i++)
        {
            transforms[i] = inverse * globalPose(chain[i]);
            if(!transforms[i].IsFinite())return false;
            rest[i] = transforms[i].Origin;
        }
        using var end = bones[chain[^1]].AsGodotDictionary();
        float tipLength=end.GetValueOrDefault("length",.25f).AsSingle();
        if(!float.IsFinite(tipLength)||tipLength<=0)return false;
        rest[^1] = transforms[^1] * (Vector3.Up * tipLength);

        float reach = 0, largest = 0;
        var lengths = new float[length];
        for (int j = 0; j < length; j++)
        {
            lengths[j] = rest[j].DistanceTo(rest[j + 1]);
            if (!float.IsFinite(lengths[j]) || lengths[j] <= 0) return false;
            reach += lengths[j];
            largest = Math.Max(largest, lengths[j]);
        }
        if(!float.IsFinite(reach))return false;
        var root = rest[0];
        var offset = inverse * goal - root;
        if(!offset.IsFinite())return false;
        var forward = Direction(offset, Direction(rest[^1] - root, Vector3.Up));
        float tolerance = Math.Max(1e-12f, reach * .00005f);
        // Very short chains can have a numerical tolerance larger than their
        // total reach. Keep the clamp interval ordered in that case.
        float minimumReach=Math.Min(reach,Math.Max(tolerance,largest*2-reach+tolerance));
        var target = root + forward * Math.Clamp(offset.Length(), minimumReach, reach);
        var bend = inverse.Basis * pole;
        if(!bend.IsFinite()||!target.IsFinite())return false;
        bend -= forward * bend.Dot(forward);
        if (!bend.IsFinite()||bend.LengthSquared() < 1e-10f)
            bend = forward.Cross(Math.Abs(forward.Y) < .9f ? Vector3.Up : Vector3.Right);
        bend = bend.Normalized();

        var limits = flexion is { } range && range.IsFinite() ? range : RigTwoBoneReach.FullFlexion;
        var jointLimits = new Vector2[length];
        bool constrained = false;
        for (int joint = 1; joint < length; joint++)
        {
            Vector2 angles = jointFlexion?.Invoke(chain[joint]) ?? limits;
            if (!angles.IsFinite()) angles = limits;
            float minimum = Math.Clamp(angles.X, 0, 180);
            float maximum = Math.Clamp(angles.Y, minimum, 180);
            jointLimits[joint] = new Vector2(Mathf.DegToRad(minimum), Mathf.DegToRad(maximum));
            constrained |= minimum > 0 || maximum < 180;
        }
        var joints = (Vector3[])rest.Clone();
        if (!constrained && offset.Length() >= reach - tolerance)
        {
            for (int i = 0; i < length; i++) joints[i + 1] = joints[i] + forward * lengths[i];
        }
        else
        {
            // A fully straight starting pose can otherwise stall on its own axis.
            for (int i = 1; i < length; i++)
                joints[i] += bend * (reach * .025f * Mathf.Sin(Mathf.Pi * i / length));
            var best = constrained ? new Vector3[joints.Length] : null;
            float bestError = float.PositiveInfinity;
            for (int iteration = 0; iteration < 48; iteration++)
            {
                joints[^1] = target;
                for (int i = length - 1; i >= 0; i--)
                    joints[i] = joints[i + 1] + Direction(joints[i] - joints[i + 1], -forward) * lengths[i];
                joints[0] = root;
                Vector3 previous = forward;
                for (int i = 0; i < length; i++)
                {
                    var next = Direction(joints[i + 1] - joints[i], constrained ? previous : forward);
                    if (constrained && i > 0)
                        next = LimitBend(previous, next, bend, jointLimits[i].X, jointLimits[i].Y);
                    joints[i + 1] = joints[i] + next * lengths[i];
                    previous = next;
                }
                float error = joints[^1].DistanceSquaredTo(target);
                if (best != null && error < bestError)
                {
                    bestError = error;
                    joints.CopyTo(best, 0);
                }
                if (error <= tolerance * tolerance) break;
            }
            if (best != null) joints = best;
            var polePoint = root + bend * reach;
            for (int i = 1; !constrained && i < length; i++)
            {
                var pivot = joints[i - 1];
                var axis = Direction(joints[i + 1] - pivot,Vector3.Zero);
                var arm = joints[i] - pivot;
                var across = arm - axis * axis.Dot(arm);
                var toward = polePoint - pivot;
                toward -= axis * axis.Dot(toward);
                double armTolerance=(double)lengths[i-1]*1e-6;
                double poleTolerance=(double)reach*1e-6;
                if(across.LengthSquared()<=armTolerance*armTolerance||toward.LengthSquared()<=poleTolerance*poleTolerance)continue;
                var acrossDirection=Direction(across,Vector3.Zero);
                var towardDirection=Direction(toward,Vector3.Zero);
                if (axis==Vector3.Zero || acrossDirection==Vector3.Zero || towardDirection==Vector3.Zero) continue;
                // Compare directions rather than world-unit magnitudes: a
                // fixed squared-length cutoff disabled pole steering on
                // otherwise valid small chains.
                joints[i] = pivot + arm.Rotated(axis, acrossDirection.SignedAngleTo(towardDirection, axis));
            }
        }

        var solvedRotations = new Quaternion[length];
        var parentBasis = Basis.Identity;
        for (int i = 0; i < length; i++)
        {
            var original = (rest[i + 1] - rest[i]) / lengths[i];
            var solved = Direction(joints[i + 1] - joints[i], original);
            var basis = new Basis(new Quaternion(original, solved)) * transforms[i].Basis;
            if(!basis.IsFinite()||!RigBindingGeometry.ValidTransform(new Transform3D(parentBasis,Vector3.Zero)))return false;
            using var bone = bones[chain[i]].AsGodotDictionary();
            solvedRotations[i] = RigJointLimits.Clamp(bone, (parentBasis.Inverse() * basis).GetRotationQuaternion());
            if(!solvedRotations[i].IsFinite())return false;
            parentBasis = basis;
        }
        rotations=solvedRotations;
        return true;
    }

    private static Vector3 LimitBend(Vector3 previous, Vector3 next, Vector3 preferred, float minimum, float maximum)
    {
        float cosine = Math.Clamp(previous.Dot(next), -1, 1);
        float angle = Mathf.Acos(cosine);
        float limited = Math.Clamp(angle, minimum, maximum);
        if (angle == limited) return next;
        var sideways = next - previous * cosine;
        if (sideways.LengthSquared() < 1e-10f) sideways = preferred - previous * preferred.Dot(previous);
        if (sideways.LengthSquared() < 1e-10f)
            sideways = previous.Cross(Math.Abs(previous.Y) < .9f ? Vector3.Up : Vector3.Right);
        return Direction(previous * Mathf.Cos(limited) + sideways.Normalized() * Mathf.Sin(limited), previous);
    }

    private static Vector3 Direction(Vector3 vector, Vector3 fallback)
    {
        float scale=Math.Max(Math.Abs(vector.X),Math.Max(Math.Abs(vector.Y),Math.Abs(vector.Z)));
        return vector.IsFinite()&&float.IsFinite(scale)&&scale>0?(vector/scale).Normalized():fallback;
    }
}
