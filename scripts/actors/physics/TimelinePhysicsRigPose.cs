using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Bones = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class TimelinePhysicsOperations
{
    private readonly Dictionary<string, Transform3D[]> _sampledRigPoses = new(StringComparer.Ordinal);
    private ulong _sampledRigOwner;
    private int _sampledRigGeneration;
    private double _sampledRigTime = double.NaN;

    private Transform3D[]? SampleRigIk(KiwiTimelinePhysics owner, ActorData actor, Bones bones, double time)
    {
        using var state = ActorRigChains.Read(actor);
        bool hasDrivers = bones.Any(value => value.AsGodotDictionary().GetValueOrDefault("driver_enabled", false).AsBool());
        if (Get(actor.values, "ik_tip_bone", -1).AsInt32() < 0 && ActorRigChains.Order(state).Length == 0 && !hasDrivers) return null;
        int generation = owner is KiwiTimelinePhysics controller ? controller.generation : -1;
        bool cacheable = owner is KiwiTimelinePhysics { dirty: false } active && active.prototypes.Count > 0;
        ulong identity = owner.GetInstanceId();
        if (identity != _sampledRigOwner || generation != _sampledRigGeneration || time != _sampledRigTime || !cacheable)
        {
            _sampledRigPoses.Clear();
            _sampledRigOwner = identity;
            _sampledRigGeneration = generation;
            _sampledRigTime = time;
        }
        if (_sampledRigPoses.TryGetValue(actor.id, out var cached)) return cached;

        using var values = _animation.sampled_values(actor, local(owner, actor, time));
        using var poses = Get(values, "bone_poses", new Settings()).AsGodotDictionary();
        var localPoses = new Transform3D[bones.Count];
        var scales = new Vector3[bones.Count];
        var global = new Transform3D[bones.Count];
        var parents = new int[bones.Count];
        var status = new byte[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            using var authored = bones[i].AsGodotDictionary();
            using var pose = ActorRigBoneAddress.Pose(bones, poses, i);
            var rotation = RigSkeletonRuntime.PoseChannel(pose,authored,"rotation",Vector3.Zero) * (Mathf.Pi / 180);
            scales[i] = RigSkeletonRuntime.PoseChannel(pose,authored,"scale",Vector3.One);
            localPoses[i] = new Transform3D(new Basis(RigJointLimits.Clamp(authored, Quaternion.FromEuler(rotation))) * Basis.FromScale(scales[i]),
                RigSkeletonRuntime.PoseChannel(pose,authored,"position",Vector3.Zero));
            parents[i] = authored["parent"].AsInt32();
        }
        RigJointLimits.EvaluateDrivers(bones, localPoses, scales);
        Refresh();
        Transform3D rigWorld = Transform3D.Identity;
        bool hasActorLinks = ActorRigChains.HasActorLinks(actor) && FindClip(owner, actor.id) is { } rigClip &&
            _clips.contains_time(rigClip, time);
        if (hasActorLinks) rigWorld = AnimatedWorld(owner, actor.id, time, false, new Settings(), false);
        bool resolvable = hasActorLinks && Mathf.Abs(rigWorld.Basis.Determinant()) > .00001f;
        Transform3D inverse = resolvable ? rigWorld.AffineInverse() : Transform3D.Identity;
        var anchors = new Dictionary<string, Vector3?>(StringComparer.Ordinal);
        Vector3? Goal(string id)
        {
            if (anchors.TryGetValue(id, out var point)) return point;
            if (id != actor.id && FindClip(owner, id) is { } clip && _clips.contains_time(clip, time) &&
                FindActor(owner, id) is { } anchor && Get(Values(anchor), "position").VariantType == Variant.Type.Vector3)
                point = inverse * AnimatedWorld(owner, id, time, false, new Settings(), false).Origin;
            anchors[id] = point;
            return point;
        }
        void Solve(int tip, Vector3 target, Vector3 pole, float weight, Vector2 flexion)
        {
            if (RigTwoBoneReach.ApplyToSample(bones, localPoses, global, parents, tip, target, pole, weight, flexion)) Refresh();
        }
        Solve(Get(values, "ik_tip_bone", -1).AsInt32(), Get(values, "ik_target", Vector3.Zero).AsVector3(),
            Get(values, "ik_bend_direction", Vector3.Forward).AsVector3(), Get(values, "ik_weight", 1.0).AsSingle(),
            RigTwoBoneReach.FullFlexion);
        ActorRigChains.Solve(bones, values, index => global[index].Origin, (tip, length, target, pole, weight, flexion, jointFlexion) =>
        {
            if (length == 2) { Solve(tip, target, pole, weight, jointFlexion(tip)); return; }
            if (!float.IsFinite(weight) || weight <= 0 || !RigChainReach.Solve(bones, tip, length, target, pole,
                index => parents[index], index => global[index], index => localPoses[index].Basis.Scale,
                out var chain, out var rotations, flexion, jointFlexion)) return;
            var results=new Basis[chain.Length];
            for (int i = 0; i < chain.Length; i++)
            {
                int index = chain[i];
                var basis = localPoses[index].Basis;
                using var bone = bones[index].AsGodotDictionary();
                var blended = basis.GetRotationQuaternion().Slerp(rotations[i], Math.Min(1, weight));
                results[i] = new Basis(RigJointLimits.Clamp(bone, blended)) *
                    Basis.FromScale(basis.Scale);
                if(!results[i].IsFinite())return;
            }
            for(int i=0;i<chain.Length;i++)localPoses[chain[i]].Basis=results[i];
            Refresh();
        }, resolvable ? Goal : null);
        if (cacheable) _sampledRigPoses[actor.id] = global;
        return global;

        void Refresh()
        {
            Array.Clear(status);
            for (int i = 0; i < global.Length; i++) At(i);
        }
        Transform3D At(int bone)
        {
            if (status[bone] == 2) return global[bone];
            if (status[bone] == 1) return Transform3D.Identity;
            status[bone] = 1;
            int parent = parents[bone];
            global[bone] = parent >= 0 && parent < global.Length ? At(parent) * localPoses[bone] : localPoses[bone];
            status[bone] = 2;
            return global[bone];
        }
    }
}
