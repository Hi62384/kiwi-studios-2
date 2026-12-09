using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using Bones = Godot.Collections.Array;

/// <summary>Optional per-bone local Euler limits used by rig authoring poses.</summary>
internal static class RigJointLimits
{
    internal static Vector3 Clamp(Settings bone, Vector3 rotation)
    {
        if (!bone.GetValueOrDefault("rotation_limits_enabled", false).AsBool()) return rotation;
        Vector3 minimum = bone.GetValueOrDefault("rotation_limits_min", Vector3.One * -180).AsVector3();
        Vector3 maximum = bone.GetValueOrDefault("rotation_limits_max", Vector3.One * 180).AsVector3();
        if (!minimum.IsFinite()) minimum = Vector3.One * -180;
        if (!maximum.IsFinite()) maximum = Vector3.One * 180;
        for (int axis = 0; axis < 3; axis++)
        {
            float low = Mathf.Clamp(minimum[axis], -360, 360);
            float high = Mathf.Clamp(maximum[axis], -360, 360);
            if (low > high) (low, high) = (high, low);
            rotation[axis] = Mathf.Clamp(rotation[axis], low, high);
        }
        return rotation;
    }

    internal static Quaternion Clamp(Settings bone, Quaternion rotation) =>
        Quaternion.FromEuler(Clamp(bone, rotation.GetEuler() * (180 / Mathf.Pi)) * (Mathf.Pi / 180));

    internal static void EvaluateDrivers(Bones bones, Transform3D[] localPoses, Vector3[]? authoredScales=null)
    {
        int count = Math.Min(bones.Count, localPoses.Length);
        var sources = new int[count]; Array.Fill(sources, -1);
        var pending = new HashSet<int>();
        for (int target = 0; target < count; target++)
        {
            using var bone = bones[target].AsGodotDictionary();
            if (!bone.GetValueOrDefault("driver_enabled", false).AsBool()) continue;
            int source = bone.GetValueOrDefault("driver_source", -1).AsInt32();
            // -1 is the authored "automatic source" setting. An explicit
            // invalid index must not silently drive the bone from a different
            // joint after a rig is edited or a resource becomes damaged.
            if (source == -1)
                source = target > 0 ? 0 : count > 1 ? 1 : -1;
            if (source < 0 || source >= count || source == target) continue;
            sources[target] = source;
            pending.Add(target);
        }

        // Resolve the dependency graph once rather than rescanning every
        // unresolved bone on each pass. Long reverse-ordered chains used to
        // require quadratic work on every pose evaluation.
        var dependents = new List<int>[count];
        var waiting = new bool[count];
        var ready = new SortedSet<int>();
        foreach (int target in pending)
        {
            int source = sources[target];
            if (!pending.Contains(source)) { ready.Add(target); continue; }
            waiting[target] = true;
            (dependents[source] ??= new List<int>()).Add(target);
        }
        while (ready.Count > 0)
        {
            int target = ready.Min;
            ready.Remove(target);
            ApplyDriver(bones, localPoses, target, sources[target], authoredScales);
            pending.Remove(target);
            if (dependents[target] == null) continue;
            foreach (int dependent in dependents[target])
                if (waiting[dependent]) { waiting[dependent] = false; ready.Add(dependent); }
        }
        // Cycles and their dependent drivers remain at their authored pose.
    }

    private static void ApplyDriver(Bones bones, Transform3D[] localPoses, int target, int source, Vector3[]? authoredScales)
    {
        using var bone = bones[target].AsGodotDictionary();
        if (source < 0 || source >= localPoses.Length || source == target) return;
        int inputAxis = Math.Clamp(bone.GetValueOrDefault("driver_input_axis", 0).AsInt32(), 0, 2);
        int outputAxis = Math.Clamp(bone.GetValueOrDefault("driver_output_axis", 0).AsInt32(), 0, 2);
        bool translation = bone.GetValueOrDefault("driver_output_mode", "Rotation").AsString() == "Translation";
        float outputLimit = translation ? 1000f : 360f;
        float inputMin = Mathf.Clamp(bone.GetValueOrDefault("driver_input_min", -90.0).AsSingle(), -360, 360);
        float inputMax = Mathf.Clamp(bone.GetValueOrDefault("driver_input_max", 90.0).AsSingle(), -360, 360);
        float outputMin = Mathf.Clamp(bone.GetValueOrDefault("driver_output_min", 0.0).AsSingle(), -outputLimit, outputLimit);
        float outputMax = Mathf.Clamp(bone.GetValueOrDefault("driver_output_max", 90.0).AsSingle(), -outputLimit, outputLimit);
        if (!float.IsFinite(inputMin + inputMax + outputMin + outputMax) || Mathf.IsEqualApprox(inputMin, inputMax)) return;
        Vector3 Scale(int index)=>authoredScales!=null&&index<authoredScales.Length&&authoredScales[index].IsFinite()&&
            authoredScales[index].X!=0&&authoredScales[index].Y!=0&&authoredScales[index].Z!=0
                ?authoredScales[index]:localPoses[index].Basis.Scale;
        Quaternion Rotation(int index)
        {
            Vector3 scale=Scale(index);
            var basis=localPoses[index].Basis;
            if(scale.X!=0&&scale.Y!=0&&scale.Z!=0)
                basis=new Basis(basis.X/scale.X,basis.Y/scale.Y,basis.Z/scale.Z);
            return basis.GetRotationQuaternion();
        }
        Vector3 input = Rotation(source).GetEuler() * (180 / Mathf.Pi);
        if (!input.IsFinite()) return;
        float amount = Mathf.Clamp((input[inputAxis] - inputMin) / (inputMax - inputMin), 0, 1);
        var targetPose = localPoses[target];
        if (translation)
        {
            Vector3 position = targetPose.Origin;
            position[outputAxis] = Mathf.Lerp(outputMin, outputMax, amount);
            localPoses[target] = new Transform3D(targetPose.Basis, position);
            return;
        }
        Vector3 output = Rotation(target).GetEuler() * (180 / Mathf.Pi);
        output[outputAxis] = Mathf.Lerp(outputMin, outputMax, amount);
        var rotation = Clamp(bone, Quaternion.FromEuler(output * (Mathf.Pi / 180)));
        localPoses[target].Basis = new Basis(rotation) * Basis.FromScale(Scale(target));
    }
}
