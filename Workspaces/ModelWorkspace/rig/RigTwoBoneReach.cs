using Godot;
using System;
using Bones = Godot.Collections.Array;

internal static class RigTwoBoneReach
{
    internal static readonly Vector2 FullFlexion = new(0, 180);
    internal static bool CanReach(Bones bones, int end)
    {
        if (end < 0 || end >= bones.Count)
            return false;
        var tip = bones[end].AsGodotDictionary();
        int upper = tip["parent"].AsInt32();
        return upper >= 0 && upper < bones.Count && upper != end && tip.TryGetValue("connected", out var connected) && connected.AsBool()
            && UniformScale(tip["scale"].AsVector3())
            && UniformScale(bones[upper].AsGodotDictionary()["scale"].AsVector3());
    }

    private static bool UniformScale(Vector3 scale) =>
        scale.IsFinite() && scale.X > .0001f && Mathf.IsEqualApprox(scale.X, scale.Y) && Mathf.IsEqualApprox(scale.X, scale.Z);

    internal static bool Apply(RigMath math, Bones original, Bones edited, int end, Vector3 rigTarget, Vector3 rigPole)
    {
        if (!CanReach(original, end))
            return false;
        int upper = original[end].AsGodotDictionary()["parent"].AsInt32();
        int parent = original[upper].AsGodotDictionary()["parent"].AsInt32();
        if(upper>=edited.Count||end>=edited.Count||parent < -1||parent>=original.Count||parent==upper||parent==end)return false;
        var poses = math.globals(original, true);
        Transform3D space = parent >= 0 ? poses[parent] : Transform3D.Identity;
        if (!Solve(space, poses[upper], poses[end], math.tail(original[end].AsGodotDictionary(), poses[end]),
            rigTarget, rigPole, false, FullFlexion, out var proximal, out var distal)) return false;
        var upperBone = edited[upper].AsGodotDictionary();
        var endBone = edited[end].AsGodotDictionary();
        upperBone["rotation"] = RigJointLimits.Clamp(upperBone, proximal.GetEuler() * (180 / Mathf.Pi));
        endBone["rotation"] = RigJointLimits.Clamp(endBone, distal.GetEuler() * (180 / Mathf.Pi));
        return true;
    }

    internal static bool ApplyToSkeleton(Skeleton3D skeleton, Bones authored, int end, Vector3 target, Vector3 pole, float weight,
        Vector2? flexion = null)
    {
        if (end < 0 || end >= skeleton.GetBoneCount() || !CanReach(authored, end) ||
            !target.IsFinite() || !pole.IsFinite() || !float.IsFinite(weight) || weight <= 0) return false;
        int upper = skeleton.GetBoneParent(end);
        if (upper < 0 || upper>=authored.Count || upper==end || !UniformScale(skeleton.GetBonePoseScale(upper)) || !UniformScale(skeleton.GetBonePoseScale(end))) return false;
        using var authoredTip=authored[end].AsGodotDictionary();
        if(authoredTip["parent"].AsInt32()!=upper)return false;
        int parent = skeleton.GetBoneParent(upper);
        var space = parent >= 0 ? skeleton.GetBoneGlobalPose(parent) : Transform3D.Identity;
        var endPose = skeleton.GetBoneGlobalPose(end);
        using var tip = authored[end].AsGodotDictionary();
        float length = tip.TryGetValue("length", out var span) ? span.AsSingle() : .25f;
        if(!float.IsFinite(length)||length<=0)return false;
        if (!Solve(space, skeleton.GetBoneGlobalPose(upper), endPose, endPose * (Vector3.Up * length),
            target, pole, true, flexion ?? FullFlexion, out var proximal, out var distal)) return false;
        weight = Math.Min(weight, 1);
        using var upperBone = authored[upper].AsGodotDictionary();
        using var endBone = authored[end].AsGodotDictionary();
        var upperResult=skeleton.GetBonePoseRotation(upper).Slerp(RigJointLimits.Clamp(upperBone, proximal), weight);
        var endResult=skeleton.GetBonePoseRotation(end).Slerp(RigJointLimits.Clamp(endBone, distal), weight);
        if(!upperResult.IsFinite()||!endResult.IsFinite())return false;
        skeleton.SetBonePoseRotation(upper,upperResult);
        skeleton.SetBonePoseRotation(end,endResult);
        return true;
    }

    internal static bool ApplyToSample(Bones authored, Transform3D[] local, Transform3D[] global, int[] parents,
        int end, Vector3 target, Vector3 pole, float weight, Vector2 flexion)
    {
        if (!CanReach(authored, end) || end>=parents.Length || !target.IsFinite() || !pole.IsFinite() || !float.IsFinite(weight) || weight <= 0) return false;
        int upper = parents[end];
        if(upper<0||upper>=authored.Count||upper>=local.Length||upper>=global.Length||upper>=parents.Length||
            end>=local.Length||end>=global.Length||upper==end)return false;
        using var authoredTip=authored[end].AsGodotDictionary();
        if(authoredTip["parent"].AsInt32()!=upper)return false;
        var upperScale = local[upper].Basis.Scale;
        var lowerScale = local[end].Basis.Scale;
        if (!UniformScale(upperScale) || !UniformScale(lowerScale)) return false;
        int parent = parents[upper];
        if(parent < -1||parent>=global.Length||parent==upper||parent==end)return false;
        var space = parent >= 0 && parent < global.Length ? global[parent] : Transform3D.Identity;
        using var tip = authored[end].AsGodotDictionary();
        float length = tip.TryGetValue("length", out var span) ? span.AsSingle() : .25f;
        if(!float.IsFinite(length)||length<=0)return false;
        if (!Solve(space, global[upper], global[end], global[end] * (Vector3.Up * length), target, pole, true, flexion,
            out var proximal, out var distal)) return false;
        float influence = Math.Min(weight, 1);
        using var upperBone = authored[upper].AsGodotDictionary();
        using var endBone = authored[end].AsGodotDictionary();
        var upperResult=new Basis(local[upper].Basis.GetRotationQuaternion().Slerp(RigJointLimits.Clamp(upperBone, proximal), influence)) * Basis.FromScale(upperScale);
        var endResult=new Basis(local[end].Basis.GetRotationQuaternion().Slerp(RigJointLimits.Clamp(endBone, distal), influence)) * Basis.FromScale(lowerScale);
        if(!upperResult.IsFinite()||!endResult.IsFinite())return false;
        local[upper].Basis=upperResult;local[end].Basis=endResult;
        return true;
    }

    private static bool Solve(Transform3D space, Transform3D upperGlobal, Transform3D lowerGlobal, Vector3 rigTail,
        Vector3 rigTarget, Vector3 rigPole, bool preferPole, Vector2 flexion, out Quaternion proximal, out Quaternion distal)
    {
        proximal = distal = Quaternion.Identity;
        if (!space.IsFinite()||!upperGlobal.IsFinite()||!lowerGlobal.IsFinite()||!rigTail.IsFinite()||!rigTarget.IsFinite()||!rigPole.IsFinite()||
            !RigBindingGeometry.ValidTransform(space))
            return false;

        Transform3D inverse = space.AffineInverse();
        Transform3D upperPose = inverse * upperGlobal;
        Transform3D lowerPose = inverse * lowerGlobal;
        Vector3 root = upperPose.Origin, joint = lowerPose.Origin;
        Vector3 tail = inverse * rigTail;
        Vector3 toTarget = inverse * rigTarget - root;
        float firstLength = root.DistanceTo(joint), secondLength = joint.DistanceTo(tail);
        if (!float.IsFinite(firstLength + secondLength) || firstLength <= 0 || secondLength <= 0 ||
            !toTarget.IsFinite())
            return false;
        float targetDistance=toTarget.Length();
        float margin=Math.Min(firstLength,secondLength)*.0001f;
        if(!float.IsFinite(targetDistance)||targetDistance<=Math.Max(1e-12f,margin))return false;

        Vector3 forward = toTarget.Normalized();
        float shortest = Math.Abs(firstLength - secondLength) + margin;
        float longest = firstLength + secondLength - margin;
        if (flexion.IsFinite() && flexion != FullFlexion)
        {
            float minAngle = Mathf.Clamp(flexion.X, 0, 180);
            float maxAngle = Mathf.Clamp(flexion.Y, minAngle, 180);
            float Reach(float angle) => Mathf.Clamp((float)Math.Sqrt(Math.Max(0, (double)firstLength * firstLength +
                (double)secondLength * secondLength + 2.0 * firstLength * secondLength * Math.Cos(Mathf.DegToRad(angle)))), shortest, longest);
            float constrainedNear = Reach(maxAngle), constrainedFar = Reach(minAngle);
            shortest = constrainedNear;
            longest = constrainedFar;
        }
        if(!float.IsFinite(targetDistance)||!float.IsFinite(shortest)||!float.IsFinite(longest)||shortest>longest)return false;
        float distance = Mathf.Clamp(targetDistance, shortest, longest);
        Vector3 originalAxis = (tail - root).Normalized();
        Vector3 bend = joint - root - originalAxis * (joint - root).Dot(originalAxis);
        bend -= forward * bend.Dot(forward);
        Vector3 pole = inverse.Basis * rigPole;
        pole -= forward * pole.Dot(forward);
        if (preferPole && pole.LengthSquared() >= .00001f) bend = pole;
        if (bend.LengthSquared() < firstLength*firstLength*1e-8f)
        {
            bend = pole;
            if (bend.LengthSquared() < .00001f)
                bend = forward.Cross(Mathf.Abs(forward.Y) < .9f ? Vector3.Up : Vector3.Right);
        }

        float along = (float)(((double)firstLength * firstLength + (double)distance * distance - (double)secondLength * secondLength) / (2.0 * distance));
        float height = (float)Math.Sqrt(Math.Max(0, (double)firstLength * firstLength - (double)along * along));
        Vector3 nextJoint = root + forward * along + bend.Normalized() * height;
        Vector3 nextTail = root + forward * distance;
        if(!nextJoint.IsFinite()||!nextTail.IsFinite())return false;
        Basis upperTurn = new Basis(new Quaternion((joint - root).Normalized(), (nextJoint - root).Normalized()));
        Basis lowerTurn = new Basis(new Quaternion((tail - joint).Normalized(), (nextTail - nextJoint).Normalized()));
        Basis upperRotation = upperTurn * upperPose.Basis;
        if(!RigBindingGeometry.ValidTransform(new Transform3D(upperRotation,Vector3.Zero)))return false;
        Basis lowerRotation = upperRotation.Inverse() * lowerTurn * lowerPose.Basis;
        proximal = upperRotation.GetRotationQuaternion();
        distal = lowerRotation.GetRotationQuaternion();
        return proximal.IsFinite()&&distal.IsFinite();
    }
}
