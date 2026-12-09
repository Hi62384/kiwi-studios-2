using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class RigArmatureEdits : RefCounted
{
    private readonly RigMath _math = new();
    internal bool CanDeleteBone(Resource armature,int removed)
    {
        var bones=armature.Get("bones").AsGodotArray();
        if((uint)removed>=(uint)bones.Count)return false;
        var rest=_math.globals(bones,false);var pose=_math.globals(bones,true);
        int parent=bones[removed].AsGodotDictionary().GetValueOrDefault("parent",-1).AsInt32();
        if(parent< -1||parent>=bones.Count)return false;
        if(parent>=0&&(!RigBindingGeometry.ValidTransform(rest[parent])||!RigBindingGeometry.ValidTransform(pose[parent])))return false;
        using var candidate=bones.Duplicate(true);
        candidate.RemoveAt(removed);
        for(int i=0;i<candidate.Count;i++)
        {
            int old=i>=removed?i+1:i;
            var bone=candidate[i].AsGodotDictionary();
            int oldParent=bone.GetValueOrDefault("parent",-1).AsInt32();
            bool reparented=oldParent==removed;
            bool previouslyDriven=bone.GetValueOrDefault("driver_enabled",false).AsBool();
            RemapDriverAfterRemoval(bone,old,removed,bones.Count);
            bool bakeDriver=previouslyDriven&&!bone.GetValueOrDefault("driver_enabled",false).AsBool();
            int poseParent=reparented?parent:oldParent;
            bone["parent"]=poseParent>removed?poseParent-1:poseParent;
            if(!reparented&&!bakeDriver)continue;
            if(poseParent>=0&&!RigBindingGeometry.ValidTransform(pose[poseParent]))return false;
            var local=poseParent>=0?pose[poseParent].AffineInverse()*pose[old]:pose[old];
            if(!local.IsFinite())return false;
            if(reparented&&!bakeDriver&&!RebaseTranslationDriver(bone,pose[removed],
                poseParent>=0?pose[poseParent]:Transform3D.Identity,pose[old]))return false;
            // Bone poses are stored as position, rotation and scale. A shear
            // introduced by reparenting cannot be represented by those fields;
            // silently decomposing it would visibly alter the posed mesh.
            var scale=local.Basis.Scale;
            if(!scale.IsFinite())return false;
            var rotation=local.Basis.GetRotationQuaternion();
            var rebuilt=new Transform3D(new Basis(rotation)*Basis.FromScale(scale),local.Origin);
            if(!rebuilt.IsFinite()||!rebuilt.IsEqualApprox(local))return false;
            SetLocalPose(bone,local);
        }
        // Drivers on reparented bones can overwrite a newly computed local
        // channel. Evaluate the complete candidate rig before accepting it so
        // a deletion cannot silently change any dependent bone's current pose.
        var candidatePose=_math.globals(candidate,true);
        for(int i=0;i<candidate.Count;i++)
        {int old=i>=removed?i+1:i;if(!candidatePose[i].IsEqualApprox(pose[old]))return false;}
        return true;
    }
    public Settings delete_bone(Resource document, Resource armature, int removed)
    {
        var bones = armature.Get("bones").AsGodotArray(); var fallback = new Settings(); if (removed < 0 || removed >= bones.Count || !CanDeleteBone(armature,removed)) return fallback;
        var world = _math.globals(bones, false);
        var posed = _math.globals(bones, true);
        using var previous = bones.Duplicate(true);
        string removedId = previous[removed].AsGodotDictionary()["id"].AsString();
        bones.RemoveAt(removed); armature.Set("bones", bones);
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i].AsGodotDictionary(); if (bone["mirror_id"].AsString() == removedId) bone["mirror_id"] = "";
            int old = i >= removed ? i + 1 : i, parent = previous[old].AsGodotDictionary()["parent"].AsInt32();
            bool previouslyDriven=bone.GetValueOrDefault("driver_enabled",false).AsBool();
            RemapDriverAfterRemoval(bone,old,removed,previous.Count);
            bool bakeDriver=previouslyDriven&&!bone.GetValueOrDefault("driver_enabled",false).AsBool();
            bool reparented = parent == removed;
            int oldParent=parent;
            if (reparented) parent = previous[removed].AsGodotDictionary()["parent"].AsInt32();
            bone["parent"] = parent > removed ? parent - 1 : parent;
            if (!reparented)
            {
                if(bakeDriver)
                    SetLocalPose(bone,oldParent>=0?posed[oldParent].AffineInverse()*posed[old]:posed[old]);
                continue;
            }
            bone["rest"] = parent >= 0 ? world[parent].AffineInverse() * world[old] : world[old];
            var pose = parent >= 0 ? posed[parent].AffineInverse() * posed[old] : posed[old];
            if(!bakeDriver)RebaseTranslationDriver(bone,posed[removed],
                parent>=0?posed[parent]:Transform3D.Identity,posed[old]);
            SetLocalPose(bone, pose);
            bone["connected"] = false;
        }
        if (bones.Count > 0)
        {
            int parent = previous[removed].AsGodotDictionary()["parent"].AsInt32(); if (parent > removed) parent--;
            int replacement = parent;
            if (replacement < 0 || replacement >= bones.Count)
            {
                // A removed root has no parent to inherit its weights. Pick
                // the nearest remaining rest joint instead of whichever bone
                // happens to appear first in the array.
                float best = float.PositiveInfinity;
                for (int i = 0; i < bones.Count; i++)
                {
                    int oldIndex = i >= removed ? i + 1 : i;
                    float distance = world[oldIndex].Origin.DistanceSquaredTo(world[removed].Origin);
                    if (!float.IsFinite(distance) || distance >= best) continue;
                    best = distance; replacement = i;
                }
                if (replacement < 0) replacement = 0;
            }
            fallback[removedId] = bones[replacement].AsGodotDictionary()["id"];
        }
        string rigId = armature.Get("id").AsString();
        foreach (Variant value in document.Get("components").AsGodotArray())
        {
            var item = value.As<Resource>(); var binding = item.Get("binding").As<Resource>();
            if (item.Get("skeleton_id").AsString() == rigId && binding != null && fallback.TryGetValue(binding.Get("rigid_bone_id"), out var replacement))
            {
                // Bindings may be shared by duplicated or imported components.
                // Transfer each component independently, without changing the
                // source resource seen by another component or undo snapshot.
                if(binding is KiwiRigBinding shared)
                {
                    binding=shared.copy_binding();
                    item.Set("binding",binding);
                }
                // Preserve the attachment's current pose when its bone is
                // removed and the binding is transferred to another bone.
                string replacementId=replacement.AsString();
                int replacementOld=-1;
                for(int index=0;index<previous.Count;index++)
                    if(previous[index].AsGodotDictionary()["id"].AsString()==replacementId){replacementOld=index;break;}
                if(replacementOld>=0&&RigBindingGeometry.ValidTransform(posed[replacementOld])&&posed[removed].IsFinite()&&world[replacementOld].IsFinite())
                {
                    var offset=posed[replacementOld].AffineInverse()*posed[removed]*binding.Get("attachment_offset").AsTransform3D();
                    binding.Set("attachment_offset",offset);
                    // refresh_bindings derives the offset from mesh_to_rig.
                    // Keep that rest-space value consistent with the new pose.
                    binding.Set("mesh_to_rig",world[replacementOld]*offset);
                }
                binding.Set("rigid_bone_id", replacement);
            }
        }
        return fallback;
    }
    private static bool RebaseTranslationDriver(Settings bone,Transform3D oldParent,Transform3D newParent,Transform3D child)
    {
        if(!bone.GetValueOrDefault("driver_enabled",false).AsBool()||
           bone.GetValueOrDefault("driver_output_mode","Rotation").AsString()!="Translation")return true;
        // A translated parent frame can be compensated by shifting the whole
        // output range. Rotated or scaled frames need a more general driver;
        // leave them unchanged and let the candidate-pose check decide.
        if(!oldParent.Basis.IsEqualApprox(newParent.Basis))return true;
        if(!RigBindingGeometry.ValidTransform(oldParent)||!RigBindingGeometry.ValidTransform(newParent))return false;
        int axis=Math.Clamp(bone.GetValueOrDefault("driver_output_axis",0).AsInt32(),0,2);
        var oldLocal=oldParent.AffineInverse()*child;
        var newLocal=newParent.AffineInverse()*child;
        double shift=newLocal.Origin[axis]-oldLocal.Origin[axis];
        double low=bone.GetValueOrDefault("driver_output_min",0.0).AsDouble()+shift;
        double high=bone.GetValueOrDefault("driver_output_max",90.0).AsDouble()+shift;
        if(!double.IsFinite(low)||!double.IsFinite(high)||Math.Abs(low)>1000||Math.Abs(high)>1000)return false;
        bone["driver_output_min"]=low;bone["driver_output_max"]=high;
        return true;
    }
    internal static void RemapDriverAfterRemoval(Settings bone,int oldIndex,int removed,int oldCount)
    {
        bool enabled=bone.GetValueOrDefault("driver_enabled",false).AsBool();
        int source=bone.GetValueOrDefault("driver_source",-1).AsInt32();
        // Automatic sources are index-dependent too. Resolve them before the
        // removal so a surviving driver keeps the same source after reindexing.
        if(source==-1&&enabled)source=oldIndex>0?0:oldCount>1?1:-1;
        if(source==removed)
        {
            // Do not silently drive the joint from an unrelated bone when its
            // source is deleted. Keep the rest of its authored settings so it
            // can be assigned a new source later.
            bone["driver_enabled"]=false;
            bone["driver_source"]=-1;
        }
        else if(source>=0&&source<oldCount)
            bone["driver_source"]=source>removed?source-1:source;
    }
    internal bool CanInsertJoint(Resource armature,int old)
    {
        var bones=armature.Get("bones").AsGodotArray();
        if((uint)old>=(uint)bones.Count)return false;
        var rest=_math.globals(bones,false);var pose=_math.globals(bones,true);
        using var candidate=new KiwiModelComponent();
        candidate.Set("bones",bones.Duplicate(true));
        int inserted=InsertJointUnchecked(candidate,old);
        var next=candidate.Get("bones").AsGodotArray();
        if(inserted!=bones.Count||next.Count!=bones.Count+1)return false;
        for(int i=0;i<bones.Count;i++)
        {
            var bone=next[i].AsGodotDictionary();
            if(!bone.GetValueOrDefault("driver_enabled",false).AsBool()||
               bone.GetValueOrDefault("driver_output_mode","Rotation").AsString()!="Translation")continue;
            double low=bone.GetValueOrDefault("driver_output_min",0.0).AsDouble();
            double high=bone.GetValueOrDefault("driver_output_max",90.0).AsDouble();
            if(!double.IsFinite(low)||!double.IsFinite(high)||Math.Abs(low)>1000||Math.Abs(high)>1000)return false;
        }
        var candidateRest=_math.globals(next,false);var candidatePose=_math.globals(next,true);
        for(int i=0;i<bones.Count;i++)
            if(!rest[i].IsEqualApprox(candidateRest[i])||!pose[i].IsEqualApprox(candidatePose[i]))return false;
        return true;
    }
    public int insert_joint(Resource armature,int old)
    {
        if(!CanInsertJoint(armature,old))return old;
        return InsertJointUnchecked(armature,old);
    }
    private int InsertJointUnchecked(Resource armature, int old)
    {
        var bones = armature.Get("bones").AsGodotArray(); if (old < 0 || old >= bones.Count) return old;
        var world = _math.globals(bones, false);
        var posed = _math.globals(bones, true);
        if (!RigBindingGeometry.ValidTransform(world[old])||!RigBindingGeometry.ValidTransform(posed[old]))
            return old;
        var original = bones[old].AsGodotDictionary(); Vector3 end = _math.tail(original, world[old]); Vector3 midpoint = world[old].Origin.Lerp(end, .5f);
        if(!end.IsFinite()||!midpoint.IsFinite())return old;
        double originalLength=original["length"].AsDouble();
        original["length"] = originalLength * .5; int added = _math.add_bone(armature, midpoint, end, old, original["name"].AsString() + " tip");
        if(added<0){original["length"]=originalLength;return old;}
        var insertedRest = bones[added].AsGodotDictionary()["rest"].AsTransform3D();
        var inverseRest = (world[old] * insertedRest).AffineInverse();
        var inversePose = (posed[old] * insertedRest).AffineInverse();
        for (int i = 0; i < added; i++)
        {
            var bone = bones[i].AsGodotDictionary(); if (bone["parent"].AsInt32() != old) continue;
            bone["parent"] = added;
            bone["rest"] = inverseRest * world[i];
            var oldLocal=posed[old].AffineInverse()*posed[i];
            var newLocal=inversePose*posed[i];
            if(bone.GetValueOrDefault("driver_enabled",false).AsBool()&&
               bone.GetValueOrDefault("driver_output_mode","Rotation").AsString()=="Translation")
            {
                int axis=Math.Clamp(bone.GetValueOrDefault("driver_output_axis",0).AsInt32(),0,2);
                float shift=newLocal.Origin[axis]-oldLocal.Origin[axis];
                // Driver output is expressed in the parent frame. Moving the
                // parent origin changes that frame, so translate both ends of
                // the range together to retain its motion and current pose.
                bone["driver_output_min"]=bone.GetValueOrDefault("driver_output_min",0.0).AsDouble()+shift;
                bone["driver_output_max"]=bone.GetValueOrDefault("driver_output_max",90.0).AsDouble()+shift;
            }
            SetLocalPose(bone,newLocal);
        }
        return added;
    }

    internal static void SetLocalPose(Settings bone, Transform3D pose)
    {
        bone["position"] = pose.Origin;
        bone["rotation"] = pose.Basis.GetRotationQuaternion().GetEuler() * (180f / Mathf.Pi);
        bone["scale"] = pose.Basis.Scale;
    }
    public void reset_pose(Resource armature, int selected, bool all)
    {
        var bones = armature.Get("bones").AsGodotArray();
        for (int i = 0; i < bones.Count; i++) if (all || i == selected) { var bone = bones[i].AsGodotDictionary(); _math.set_rest(bone, bone["rest"].AsTransform3D(), false); }
    }
    internal void ResetSelectedPose(Resource armature, int[] selected)
    {
        var bones=armature.Get("bones").AsGodotArray();
        foreach(int index in selected.Distinct())
        {
            if((uint)index >= (uint)bones.Count)continue;
            var bone=bones[index].AsGodotDictionary();
            _math.set_rest(bone,bone["rest"].AsTransform3D(),false);
        }
    }

    internal bool MirrorPose(Resource armature, int axis, double offset)
    {
        var bones = armature.Get("bones").AsGodotArray();
        if((uint)axis>=3||!double.IsFinite(offset)||Math.Abs(offset)>float.MaxValue*.5||
            RigBindingGeometry.ArmatureError(bones)!=null)return false;
        var rest = _math.globals(bones, false);
        var pose = _math.globals(bones, true);
        if(rest.Count!=bones.Count||pose.Count!=bones.Count||
            rest.Any(value=>!RigBindingGeometry.ValidTransform(value))||
            pose.Any(value=>!RigBindingGeometry.ValidTransform(value)))return false;
        var ids = new Dictionary<string, int>();
        for (int index = 0; index < bones.Count; index++)
            ids[bones[index].AsGodotDictionary()["id"].AsString()] = index;

        Vector3 signs = Vector3.One, translation = Vector3.Zero;
        signs[axis] = -1;
        translation[axis] = (float)(offset * 2);
        var reflection = new Transform3D(Basis.FromScale(signs), translation);
        var targets = new Transform3D?[bones.Count];
        for (int index = 0; index < bones.Count; index++)
        {
            var bone = bones[index].AsGodotDictionary();
            if (!ids.TryGetValue(bone["mirror_id"].AsString(), out int source))
            {
                if (Math.Abs(rest[index].Origin[axis] - offset) > .001
                    || Math.Abs(_math.tail(bone, rest[index])[axis] - offset) > .001)
                    continue;
                source = index;
            }
            targets[index] = reflection * pose[source] * rest[source].AffineInverse() * reflection * rest[index];
            if(!targets[index]!.Value.IsFinite())return false;
        }

        int Parent(int index) => bones[index].AsGodotDictionary()["parent"].AsInt32();
        var resolved=new Transform3D?[bones.Count];
        var pending=new List<int>();
        Transform3D Target(int index)
        {
            pending.Clear();int current=index;
            while(current>=0&&resolved[current]==null&&targets[current]==null)
            {pending.Add(current);current=Parent(current);}
            Transform3D result;
            if(current<0)result=Transform3D.Identity;
            else
            {
                result=resolved[current]??targets[current]!.Value;
                resolved[current]=result;
            }
            for(int i=pending.Count-1;i>=0;i--)
            {
                int child=pending[i],parent=Parent(child);
                result=parent<0?pose[child]:result*pose[parent].AffineInverse()*pose[child];
                resolved[child]=result;
            }
            return resolved[index]??result;
        }

        for (int index = 0; index < targets.Length; index++)
        {
            if (targets[index] is not Transform3D global)
                continue;
            int parent = Parent(index);
            Transform3D local = parent < 0 ? global : Target(parent).AffineInverse() * global;
            var bone = bones[index].AsGodotDictionary();
            bone["position"] = local.Origin;
            bone["rotation"] = RigJointLimits.Clamp(bone, local.Basis.GetRotationQuaternion().GetEuler() * (180 / Mathf.Pi));
            bone["scale"] = local.Basis.Scale;
        }
        return targets.Any(target => target.HasValue);
    }

    public void move_joint(Resource armature, int index, bool end, Vector3 point, bool connected, bool symmetry, int axis, double offset)
    {
        var bones = armature.Get("bones").AsGodotArray();
        if(index<0||index>=bones.Count||!point.IsFinite())return;
        if (!symmetry) { _math.move_joint(armature, index, end, point, connected); return; }
        if((uint)axis>=3||!double.IsFinite(offset))return;
        var source = bones[index].AsGodotDictionary(); string mirror = source.TryGetValue("mirror_id", out var id) ? id.AsString() : "";
        int counterpart=-1;
        for (int i = 0; i < bones.Count; i++) if (i!=index && bones[i].AsGodotDictionary()["id"].AsString() == mirror)
        { counterpart=i; break; }
        Vector3 reflected=point;
        if(counterpart>=0)
        {
            double coordinate=2*offset-point[axis];
            // Preflight before changing either bone: converting an extreme
            // symmetry plane to Vector3's floats must not leave only one side
            // of the rig edited.
            if(!double.IsFinite(coordinate)||Math.Abs(coordinate)>float.MaxValue)return;
            reflected[axis]=(float)coordinate;
        }
        _math.move_joint(armature,index,end,point,connected);
        if(counterpart>=0)_math.move_joint(armature,counterpart,end,reflected,connected);
    }
}
