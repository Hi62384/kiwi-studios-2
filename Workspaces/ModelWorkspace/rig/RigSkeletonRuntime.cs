using Godot;
using System;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class RigSkeletonRuntime : RefCounted
{
    internal static Vector3 PoseChannel(Settings pose,Settings bone,string name,Vector3 fallback)
    {
        if(pose.TryGetValue(name,out var value)&&value.VariantType==Variant.Type.Vector3&&value.AsVector3().IsFinite())return value.AsVector3();
        if(bone.TryGetValue(name,out value)&&value.VariantType==Variant.Type.Vector3&&value.AsVector3().IsFinite())return value.AsVector3();
        return fallback;
    }
    public Skeleton3D create_skeleton(GArray bones)
    {
        var result=new Skeleton3D {Name="Skeleton"};
        foreach(Variant value in bones) result.AddBone(value.AsGodotDictionary()["name"].AsString());
        for(int i=0;i<bones.Count;i++)
        {
            var bone=bones[i].AsGodotDictionary(); result.SetBoneParent(i,bone["parent"].AsInt32()); result.SetBoneRest(i,bone["rest"].AsTransform3D());
            result.SetBonePosePosition(i,bone["position"].AsVector3()); result.SetBonePoseRotation(i,RigJointLimits.Clamp(bone, Quaternion.FromEuler(bone["rotation"].AsVector3()*(Mathf.Pi/180)))); result.SetBonePoseScale(i,bone["scale"].AsVector3());
        }
        EvaluateDrivers(result, bones);
        return result;
    }
    public void evaluate_pose(Skeleton3D skeleton,GArray bones,Settings poses)
    {
        for(int i=0;i<skeleton.GetBoneCount() && i<bones.Count;i++)
        {
            var pose=ActorRigBoneAddress.Pose(bones,poses,i);
            using var bone=bones[i].AsGodotDictionary();
            // A scene track may animate just one channel. Restore the other
            // channels from the authored rig on every evaluation, including
            // when a pose is removed or playback moves back before its key.
            skeleton.SetBonePosePosition(i,PoseChannel(pose,bone,"position",Vector3.Zero));
            skeleton.SetBonePoseRotation(i,RigJointLimits.Clamp(bone, Quaternion.FromEuler(PoseChannel(pose,bone,"rotation",Vector3.Zero)*(Mathf.Pi/180))));
            skeleton.SetBonePoseScale(i,PoseChannel(pose,bone,"scale",Vector3.One));
        }
        EvaluateDrivers(skeleton, bones);
    }

    internal static void EvaluateDrivers(Skeleton3D skeleton, GArray bones)
    {
        int count = Math.Min(skeleton.GetBoneCount(), bones.Count);
        var local = new Transform3D[count];
        var scales=new Vector3[count];
        for (int target = 0; target < count; target++)
        {
            scales[target]=skeleton.GetBonePoseScale(target);
            local[target] = new Transform3D(new Basis(skeleton.GetBonePoseRotation(target)) * Basis.FromScale(scales[target]),
                skeleton.GetBonePosePosition(target));
        }
        // The driver solver only changes its targets. Re-decomposing every
        // untouched basis can turn a reflected scale into a different
        // rotation even when that bone has no driver at all.
        var original=(Transform3D[])local.Clone();
        RigJointLimits.EvaluateDrivers(bones, local, scales);
        for (int index = 0; index < count; index++)
        {
            if(local[index].Origin!=original[index].Origin)
                skeleton.SetBonePosePosition(index, local[index].Origin);
            if(local[index].Basis!=original[index].Basis)
            {
                var scale=scales[index];var basis=local[index].Basis;
                if(scale.X!=0&&scale.Y!=0&&scale.Z!=0)
                    basis=new Basis(basis.X/scale.X,basis.Y/scale.Y,basis.Z/scale.Z);
                skeleton.SetBonePoseRotation(index,basis.GetRotationQuaternion());
            }
        }
    }
}
