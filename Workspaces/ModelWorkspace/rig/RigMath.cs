using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class RigMath : RefCounted
{
    private static Variant Value(Settings bone, string key, Variant fallback) => bone.TryGetValue(key, out var found) ? found : fallback;
    private static GArray Bones(Resource rig) => rig.Get("bones").AsGodotArray();
    internal static double PointDistance(Vector3 a, Vector3 b)
    {
        double x = (double)a.X - b.X, y = (double)a.Y - b.Y, z = (double)a.Z - b.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }
    internal static bool OnMirrorPlane(Vector3 head,Vector3 tail,int axis,double offset)
    {
        if((uint)axis>=3||!head.IsFinite()||!tail.IsFinite()||!double.IsFinite(offset))return false;
        double length=PointDistance(head,tail);
        if(!double.IsFinite(length))return false;
        double tolerance=Math.Max(1e-45,Math.Max(length*1e-5,Math.Abs(offset)*2e-7));
        return Math.Abs(head[axis]-offset)<=tolerance&&Math.Abs(tail[axis]-offset)<=tolerance;
    }
    public Godot.Collections.Array<Transform3D> globals(GArray bones, bool pose)
    {
        var result = new Transform3D[bones.Count]; var ready = new bool[bones.Count]; var visiting = new bool[bones.Count];
        var localPoses=new Transform3D[bones.Count];
        if(pose)
        {
            var scales=new Vector3[bones.Count];
            for(int index=0;index<bones.Count;index++)
            {
                var bone=bones[index].AsGodotDictionary();
                var rotation=RigJointLimits.Clamp(bone,Quaternion.FromEuler(Value(bone,"rotation",Vector3.Zero).AsVector3()*(Mathf.Pi/180)));
                scales[index]=Value(bone,"scale",Vector3.One).AsVector3();
                localPoses[index]=new Transform3D(new Basis(rotation)*Basis.FromScale(scales[index]),Value(bone,"position",Vector3.Zero).AsVector3());
            }
            RigJointLimits.EvaluateDrivers(bones,localPoses,scales);
        }
        var chain = new List<int>();
        for(int start=0;start<bones.Count;start++)
        {
            if(ready[start])continue;
            chain.Clear();int current=start;
            while(current>=0&&current<bones.Count&&!ready[current]&&!visiting[current])
            {
                visiting[current]=true;chain.Add(current);
                current=Value(bones[current].AsGodotDictionary(),"parent",-1).AsInt32();
            }
            // For a malformed cycle, retain the previous behavior of breaking
            // the loop at an identity parent; binding validation reports it.
            for(int i=chain.Count-1;i>=0;i--)
            {
                int index=chain[i];var bone=bones[index].AsGodotDictionary();
                var local=pose?localPoses[index]:Value(bone,"rest",Transform3D.Identity).AsTransform3D();
                int parent=Value(bone,"parent",-1).AsInt32();
                result[index]=parent>=0&&parent<bones.Count&&ready[parent]?result[parent]*local:local;
                ready[index]=true;visiting[index]=false;
            }
        }
        return new Godot.Collections.Array<Transform3D>(result);
    }
    public long bind_signature(GArray bones)
    {
        var values = new GArray();
        foreach (Variant value in bones) { var bone = value.AsGodotDictionary(); values.Add(new GArray { Value(bone, "id", Value(bone, "name", "")), bone["parent"], bone["rest"] }); }
        return GD.Hash(values);
    }
    public Vector3 tail(Settings bone, Transform3D global)
    {
        double length=Value(bone,"length",.25).AsDouble();
        // Imported rigs can contain valid bones shorter than the editor's
        // creation minimum. Their displayed tail and weighting segment must
        // agree with the stored length rather than silently growing them.
        if(!double.IsFinite(length)||length<=0||length>float.MaxValue)length=.001;
        return global * new Vector3(0,(float)length,0);
    }
    public Transform3D frame(Vector3 head, Vector3 end, double roll)
    {
        Vector3 direction = end - head;
        float magnitude = Math.Max(Math.Abs(direction.X), Math.Max(Math.Abs(direction.Y), Math.Abs(direction.Z)));
        direction = direction.IsFinite() && float.IsFinite(magnitude) && magnitude > 0
            ? (direction / magnitude).Normalized() : Vector3.Up;
        return new Transform3D(new Basis(new Quaternion(Vector3.Up, direction)) * new Basis(Vector3.Up, (float)roll), head);
    }
    // Project the old frame onto the new bone's normal plane. This transports
    // its orientation along a bend instead of reselecting an arbitrary world
    // axis at each joint. Fall back to the old Z axis near a 90-degree bend.
    private double transported_roll(Vector3 head, Vector3 end, Basis previous)
    {
        Vector3 direction = end - head;
        float directionScale=Math.Max(Math.Abs(direction.X),Math.Max(Math.Abs(direction.Y),Math.Abs(direction.Z)));
        if (!direction.IsFinite() || !float.IsFinite(directionScale) || directionScale<=0 || !previous.IsFinite()) return 0;
        direction = (direction/directionScale).Normalized();
        Basis reference = previous.Orthonormalized();
        Vector3 x = reference.X - direction * reference.X.Dot(direction);
        if (x.LengthSquared() < 1e-8f) x = direction.Cross(reference.Z);
        if (x.LengthSquared() < 1e-8f) return 0;
        x = x.Normalized();
        Basis zero = frame(head, end, 0).Basis;
        return Math.Atan2(-x.Dot(zero.Z), x.Dot(zero.X));
    }
    public void set_rest(Settings bone, Transform3D local, bool keepPose)
    {
        Transform3D old = Value(bone, "rest", local).AsTransform3D();
        var pose = new Transform3D(Basis.FromEuler(Value(bone, "rotation", Vector3.Zero).AsVector3() * (Mathf.Pi / 180)) * Basis.FromScale(Value(bone, "scale", Vector3.One).AsVector3()), Value(bone, "position", local.Origin).AsVector3());
        bone["rest"] = local; Transform3D next = keepPose ? local * old.AffineInverse() * pose : local;
        bone["position"] = next.Origin; bone["rotation"] = next.Basis.GetRotationQuaternion().GetEuler() * (180 / Mathf.Pi); bone["scale"] = next.Basis.Scale;
    }
    internal bool SetRoll(Resource rig, int index, double roll)
    {
        var bones = Bones(rig);
        if ((uint)index >= (uint)bones.Count || !double.IsFinite(roll) || Math.Abs(roll) > float.MaxValue) return false;
        var world = globals(bones, false);
        var bone = bones[index].AsGodotDictionary();
        int parent = Value(bone, "parent", -1).AsInt32();
        if (parent < -1 || parent >= bones.Count || parent == index ||
            parent >= 0 && !RigBindingGeometry.ValidTransform(world[parent])) return false;
        var head = world[index].Origin;
        var end = tail(bone, world[index]);
        if (!head.IsFinite() || !end.IsFinite() || PointDistance(head, end) <= 0) return false;
        if (!RigBindingGeometry.ValidTransform(world[index])) return false;
        var desired = frame(head, end, roll);
        // Imported rest transforms can carry scale or shear. Change the
        // orientation while retaining that residual instead of replacing the
        // complete basis with an orthonormal frame.
        var oldFrame = frame(head, end, transported_roll(head, end, world[index].Basis)).Basis;
        if (!RigBindingGeometry.ValidTransform(new Transform3D(oldFrame, Vector3.Zero))) return false;
        desired.Basis *= oldFrame.Inverse() * world[index].Basis;
        if (!RigBindingGeometry.ValidTransform(desired)) return false;
        var locals = new Dictionary<int, Transform3D>();
        locals[index] = parent < 0 ? desired : world[parent].AffineInverse() * desired;
        var inverse = desired.AffineInverse();
        for (int child = 0; child < bones.Count; child++)
        {
            if (Value(bones[child].AsGodotDictionary(), "parent", -1).AsInt32() != index) continue;
            locals[child] = inverse * world[child];
        }
        foreach (var pair in locals)
        {
            var previous = Value(bones[pair.Key].AsGodotDictionary(), "rest", Transform3D.Identity).AsTransform3D();
            if (!RigBindingGeometry.ValidTransform(previous) || !RigBindingGeometry.ValidTransform(pair.Value)) return false;
        }
        bone["roll"] = roll;
        foreach (var pair in locals) set_rest(bones[pair.Key].AsGodotDictionary(), pair.Value, true);
        return true;
    }
    public void ensure(Resource rig)
    {
        var bones = Bones(rig); Godot.Collections.Array<Transform3D>? world = null;
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i].AsGodotDictionary();
            if (!bone.ContainsKey("id") || bone["id"].AsString().Length == 0) bone["id"] = rig.Get("id").AsString() + ":bone:" + i;
            if (!bone.ContainsKey("length"))
            {
                bone["length"] = .25;
                foreach (Variant childValue in bones) { var child = childValue.AsGodotDictionary(); if (child["parent"].AsInt32() == i) { float span=child["rest"].AsTransform3D().Origin.Length();if(float.IsFinite(span)&&span>0)bone["length"] = span; break; } }
            }
            if (!bone.ContainsKey("radius")) bone["radius"] = Math.Max(1e-30, bone["length"].AsDouble() * .3);
            if (!bone.ContainsKey("connected")) bone["connected"] = false;
            if (!bone.ContainsKey("roll"))
            {
                world ??= globals(bones, false); var aligned = frame(world[i].Origin, world[i].Origin + world[i].Basis.Y, 0);
                var relative = aligned.Basis.Inverse() * world[i].Basis.Orthonormalized(); bone["roll"] = Math.Atan2(relative.Z.X, relative.X.X);
            }
            if (!bone.ContainsKey("mirror_id")) bone["mirror_id"] = "";
            if (!bone.ContainsKey("metadata")) bone["metadata"] = new Settings();
        }
    }
    public int add_bone(Resource rig, Vector3 head, Vector3 end, int parent, string title)
    {
        if(!head.IsFinite()||!end.IsFinite()||!double.IsFinite(PointDistance(head,end)))return -1;
        ensure(rig); var bones = Bones(rig); if (parent < -1 || parent >= bones.Count) parent = -1;
        var world = globals(bones, false);
        if(parent>=0&&!RigBindingGeometry.ValidTransform(world[parent]))return -1;
        double length = PointDistance(head,end);
        if (length > float.MaxValue) return -1;
        if(!double.IsFinite(length)||length<=0)length=.001;
        double parentLength=parent>=0?Value(bones[parent].AsGodotDictionary(),"length",.25).AsDouble():length;
        double tolerance=Math.Max(1e-30,Math.Max(length,double.IsFinite(parentLength)?parentLength:0)*.004);
        bool connected = parent >= 0 && PointDistance(tail(bones[parent].AsGodotDictionary(), world[parent]),head) <= tolerance;
        double roll = connected ? transported_roll(head, end, world[parent].Basis) : 0;
        var local = frame(head, end, roll); if (parent >= 0) local = world[parent].AffineInverse() * local;
        var names = new HashSet<string>(bones.Select(value => value.AsGodotDictionary()["name"].AsString())); string unique = title; int number = 2;
        bool sided=title.EndsWith("_L",StringComparison.Ordinal)||title.EndsWith("_R",StringComparison.Ordinal);
        while (names.Contains(unique)) unique = sided ? title[..^2] + " " + number++ + title[^2..] : title + " " + number++;
        var bone = new Settings { ["id"] = Guid.NewGuid().ToString("N"), ["name"] = unique, ["parent"] = parent, ["length"] = length, ["radius"] = Math.Max(1e-30, length * .3), ["connected"] = connected, ["roll"] = roll, ["mirror_id"] = "", ["metadata"] = new Settings() };
        set_rest(bone, local, false); bones.Add(bone); rig.Set("bones", bones); return bones.Count - 1;
    }
    public void move_joint(Resource rig, int index, bool end, Vector3 position, bool connected)
    {
        var bones = Bones(rig); if (index < 0 || index >= bones.Count || !position.IsFinite()) return;
        var world = globals(bones, false); Vector3[] heads = world.Select(pose => pose.Origin).ToArray(); Vector3[] tails = bones.Select((value, i) => tail(value.AsGodotDictionary(), world[i])).ToArray();
        var changed = new HashSet<int> { index }; bool disconnect = false;
        if (end)
        {
            tails[index] = position;
            if (connected) for (int i = 0; i < bones.Count; i++) { var bone = bones[i].AsGodotDictionary(); if (bone["parent"].AsInt32() == index && Value(bone, "connected", false).AsBool()) { heads[i] = position; changed.Add(i); } }
        }
        else
        {
            heads[index] = position; var bone = bones[index].AsGodotDictionary(); int parent = bone["parent"].AsInt32();
            if (parent < -1 || parent >= bones.Count) return;
            if (connected && parent >= 0 && Value(bone, "connected", false).AsBool())
            {
                tails[parent] = position; changed.Add(parent);
                for (int i = 0; i < bones.Count; i++) { var sibling = bones[i].AsGodotDictionary(); if (sibling["parent"].AsInt32() == parent && Value(sibling, "connected", false).AsBool()) { heads[i] = position; changed.Add(i); } }
            }
            else if (!connected) disconnect = true;
        }
        foreach (int i in changed)
        {
            double length = PointDistance(heads[i], tails[i]);
            if (!double.IsFinite(length) || length > float.MaxValue) return;
        }
        var rolls = new Dictionary<int, double>();
        foreach (int i in changed)
        {
            double roll = transported_roll(heads[i], tails[i], world[i].Basis);
            if (!double.IsFinite(roll)) return;
            rolls[i] = roll;
            world[i] = frame(heads[i], tails[i], roll);
        }
        var locals = new Dictionary<int, Transform3D>();
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i].AsGodotDictionary(); int parent = bone["parent"].AsInt32();
            // Only a changed joint or its direct children need new local
            // rests. Re-decomposing every other bone introduces pose drift
            // and makes a local edit unnecessarily expensive on large rigs.
            if (!changed.Contains(i) && (parent < 0 || !changed.Contains(parent))) continue;
            if (parent < -1 || parent >= bones.Count || parent == i || parent >= 0 && !RigBindingGeometry.ValidTransform(world[parent]) ||
                !RigBindingGeometry.ValidTransform(Value(bone, "rest", Transform3D.Identity).AsTransform3D())) return;
            Transform3D local = parent >= 0 ? world[parent].AffineInverse() * world[i] : world[i];
            if (!RigBindingGeometry.ValidTransform(local)) return;
            locals[i] = local;
        }
        // Commit only after every affected local transform has been checked;
        // malformed imported rigs must not be left half-edited.
        if (disconnect) bones[index].AsGodotDictionary()["connected"] = false;
        foreach (var pair in locals)
        {
            var bone = bones[pair.Key].AsGodotDictionary();
            if (changed.Contains(pair.Key))
            {
                bone["roll"] = rolls[pair.Key];
                bone["length"] = Math.Max(1e-30, PointDistance(heads[pair.Key], tails[pair.Key]));
            }
            set_rest(bone, pair.Value, true);
        }
    }
    public int[] descendants(Resource rig, int index)
    {
        var bones = Bones(rig);
        if(index<0||index>=bones.Count)return Array.Empty<int>();
        var children = new List<int>[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i].AsGodotDictionary();
            int parent = Value(bone, "parent", -1).AsInt32();
            if ((uint)parent < (uint)bones.Count) (children[parent] ??= new List<int>()).Add(i);
        }
        var result = new List<int> { index }; var seen = new HashSet<int> { index };
        for (int cursor = 0; cursor < result.Count; cursor++)
        {
            var direct = children[result[cursor]];
            if (direct == null) continue;
            foreach (int child in direct) if (seen.Add(child)) result.Add(child);
        }
        return result.ToArray();
    }
    internal static string DuplicatedBoneName(string name,bool reflect)
    {
        if(!reflect)return name+" copy";
        if(name.EndsWith("_L",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".L",StringComparison.OrdinalIgnoreCase))
            return name[..^1]+(char.IsLower(name[^1])?'r':'R');
        if(name.EndsWith("_R",StringComparison.OrdinalIgnoreCase)||name.EndsWith(".R",StringComparison.OrdinalIgnoreCase))
            return name[..^1]+(char.IsLower(name[^1])?'l':'L');
        return name+"_R";
    }
    internal static int DuplicatedDriverSource(int source,int originalIndex,int originalCount,bool enabled,bool reflect,
        IReadOnlyDictionary<int,int> duplicates,IReadOnlyDictionary<int,int> mirrors)
    {
        if(source==-1&&enabled)source=originalIndex>0?0:originalCount>1?1:-1;
        if(duplicates.TryGetValue(source,out int duplicate))return duplicate;
        if(reflect&&mirrors.TryGetValue(source,out int mirror))return mirror;
        return source;
    }
    public void duplicate_chain(Resource rig, int[] chosen, bool reflect, int axis, double offset)
    {
        if (chosen == null || (reflect && ((uint)axis >= 3 || !double.IsFinite(offset)))) return;
        var bones = Bones(rig); var world = globals(bones, false); var mapping = new Dictionary<int, int>();
        var createdWorld = new Dictionary<int, Transform3D>();
        int originalCount = bones.Count;
        var chosenSet = new HashSet<int>(chosen.Where(index => (uint)index < (uint)originalCount));
        int Depth(int index)
        {
            int depth = 0;
            var seen = new HashSet<int> { index };
            int parent = Value(bones[index].AsGodotDictionary(), "parent", -1).AsInt32();
            while (chosenSet.Contains(parent))
            {
                if (!seen.Add(parent)) return int.MaxValue;
                depth++;
                parent = Value(bones[parent].AsGodotDictionary(), "parent", -1).AsInt32();
            }
            return depth;
        }
        var ordered = chosenSet.Select(index => (Index: index, Depth: Depth(index)))
            .OrderBy(entry => entry.Depth).ThenBy(entry => entry.Index).ToArray();
        // Do not partially duplicate an invalid cycle.
        if (ordered.Any(entry => entry.Depth == int.MaxValue)) return;
        var originalById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < originalCount; i++)
        {
            string id = Value(bones[i].AsGodotDictionary(), "id", "").AsString();
            if (id.Length > 0 && !originalById.ContainsKey(id)) originalById[id] = i;
        }
        var originalMirrors=new Dictionary<int,int>();
        for(int i=0;i<originalCount;i++)
        {
            string mirrorId=Value(bones[i].AsGodotDictionary(),"mirror_id","").AsString();
            if(originalById.TryGetValue(mirrorId,out int partner)&&partner!=i)originalMirrors[i]=partner;
        }
        // Validate all resulting endpoints before creating the first bone so a
        // bad imported transform cannot leave a partially duplicated chain.
        foreach(var entry in ordered)
        {
            var bone=bones[entry.Index].AsGodotDictionary();
            int parent=Value(bone,"parent",-1).AsInt32();
            if(parent< -1||parent>=originalCount)return;
            if(parent>=0&&!RigBindingGeometry.ValidTransform(world[parent]))return;
            if(reflect && parent>=0 && !chosenSet.Contains(parent))
            {
                if(originalMirrors.TryGetValue(parent,out int mirrorIndex) &&
                    !RigBindingGeometry.ValidTransform(world[mirrorIndex]))return;
            }
            Vector3 head=world[entry.Index].Origin,end=tail(bone,world[entry.Index]);
            if(reflect){head[axis]=(float)(2*offset-head[axis]);end[axis]=(float)(2*offset-end[axis]);}
            else {head+=Vector3.Right*.1f;end+=Vector3.Right*.1f;}
            double length=PointDistance(head,end);
            if(!head.IsFinite()||!end.IsFinite()||!double.IsFinite(length)||length>float.MaxValue)return;
        }
        foreach (var entry in ordered)
        {
            int index = entry.Index;
            var bone = bones[index].AsGodotDictionary(); Vector3 head = world[index].Origin, end = tail(bone, world[index]);
            if (reflect) { head[axis] = (float)(2 * offset - head[axis]); end[axis] = (float)(2 * offset - end[axis]); }
            else { head += Vector3.Right * .1f; end += Vector3.Right * .1f; }
            string name = bone["name"].AsString();
            string title = DuplicatedBoneName(name,reflect);
            int parent = bone["parent"].AsInt32();
            int targetParent = mapping.GetValueOrDefault(parent, parent);
            // A newly mirrored child may be created separately from its
            // parent. Attach it to that parent's existing mirror when one is
            // available; centerline parents without a pair stay shared.
            if (reflect && parent >= 0 && parent < originalCount && !mapping.ContainsKey(parent))
            {
                if (originalMirrors.TryGetValue(parent, out int mirrorIndex)) targetParent = mirrorIndex;
            }
            int added = add_bone(rig, head, end, targetParent, title); if(added<0)return; mapping[index] = added;
            var copy = bones[added].AsGodotDictionary(); copy["radius"] = bone["radius"]; copy["metadata"] = bone["metadata"].AsGodotDictionary().Duplicate(true);
            if (bone.TryGetValue("semantic_role", out var roleValue))
            {
                string role = roleValue.AsString().Trim();
                if (role.StartsWith("template:", StringComparison.OrdinalIgnoreCase))
                    role = "template:" + title.Trim().ToLowerInvariant().Replace(' ', '_');
                else if (reflect)
                {
                    if (role.EndsWith("_L", StringComparison.OrdinalIgnoreCase) || role.EndsWith("_R", StringComparison.OrdinalIgnoreCase) ||
                        role.EndsWith(".L", StringComparison.OrdinalIgnoreCase) || role.EndsWith(".R", StringComparison.OrdinalIgnoreCase))
                        role = DuplicatedBoneName(role,true);
                }
                if (role.Length > 0) copy["semantic_role"] = role;
            }
            // Reflect the original frame as well as its endpoints. Negating
            // one perpendicular axis restores handedness while keeping the
            // reflected bone direction, so roll does not silently reset.
            Basis sourceBasis = world[index].Basis;
            if (RigBindingGeometry.ValidTransform(new Transform3D(sourceBasis, Vector3.Zero)))
            {
                Basis orientation = sourceBasis.Orthonormalized();
                if (reflect)
                {
                    Vector3 x = orientation.X, y = orientation.Y, z = orientation.Z;
                    x[axis] = -x[axis]; y[axis] = -y[axis]; z[axis] = -z[axis];
                    orientation = new Basis(-x, y, z);
                }
                double roll = transported_roll(head, end, orientation);
                Transform3D desiredWorld = frame(head, end, roll);
                Transform3D parentWorld = targetParent < 0 ? Transform3D.Identity :
                    createdWorld.TryGetValue(targetParent, out var created) ? created : world[targetParent];
                if (RigBindingGeometry.ValidTransform(parentWorld))
                {
                    set_rest(copy, parentWorld.AffineInverse() * desiredWorld, false);
                    copy["roll"] = roll;
                    createdWorld[added] = desiredWorld;
                }
            }
            if (!createdWorld.ContainsKey(added))
            {
                var currentWorld = globals(bones, false);
                createdWorld[added] = currentWorld[added];
            }
            foreach (string property in new[] { "rotation_limits_enabled", "rotation_limits_min", "rotation_limits_max",
                "driver_enabled", "driver_source", "driver_input_axis", "driver_output_axis", "driver_output_mode", "driver_input_min",
                "driver_input_max", "driver_output_min", "driver_output_max" })
                if (bone.TryGetValue(property, out var limit)) copy[property] = limit;
            if (reflect)
            {
                // Re-pairing a bone must not leave its former partner
                // pointing at a bone that now points somewhere else.
                if(originalMirrors.TryGetValue(index,out int previousPartner))
                {
                    var previous=bones[previousPartner].AsGodotDictionary();
                    if(Value(previous,"mirror_id","").AsString()==bone["id"].AsString())previous["mirror_id"]="";
                }
                bone["mirror_id"] = copy["id"]; copy["mirror_id"] = bone["id"];
            }
        }
        foreach (var pair in mapping)
        {
            var duplicated = bones[pair.Value].AsGodotDictionary();
            int source = Value(duplicated, "driver_source", -1).AsInt32();
            int mappedSource=DuplicatedDriverSource(source,pair.Key,originalCount,
                Value(duplicated,"driver_enabled",false).AsBool(),reflect,mapping,originalMirrors);
            if(mappedSource!=source)duplicated["driver_source"]=mappedSource;
        }
    }
    public void fit_to_bounds(Resource rig, Aabb target)
    {
        var bones = Bones(rig); if (bones.Count == 0 || !target.Position.IsFinite() || !target.Size.IsFinite() ||
            target.Size.X < 0 || target.Size.Y < 0 || target.Size.Z < 0) return;
        if (RigBindingGeometry.ArmatureError(bones) != null) return;
        var world = globals(bones, false); var original = new Aabb(world[0].Origin, Vector3.Zero);
        for (int i = 0; i < bones.Count; i++) { original = original.Expand(world[i].Origin); original = original.Expand(tail(bones[i].AsGodotDictionary(), world[i])); }
        float largestTarget = Math.Max(target.Size.X, Math.Max(target.Size.Y, target.Size.Z));
        if (!original.Position.IsFinite() || !original.Size.IsFinite() || largestTarget <= 0) return;
        // A fixed world-space minimum distorts small rigs. Only pad flat
        // target axes, relative to the actual target, and leave flat source
        // axes alone because there is no extent on that axis to scale.
        var scale = Vector3.One;
        for (int axis = 0; axis < 3; axis++)
        {
            if (original.Size[axis] <= 0) continue;
            double extent = target.Size[axis] > 0 ? target.Size[axis] : (double)largestTarget * .001;
            double factor = extent / original.Size[axis];
            if (!double.IsFinite(factor) || factor <= 0 || factor > float.MaxValue) return;
            scale[axis] = (float)factor;
            if (scale[axis] <= 0) return;
        }
        var heads = new Vector3[bones.Count]; var tails = new Vector3[bones.Count];
        var lengths = new double[bones.Count]; var rolls = new double[bones.Count];
        for (int i = 0; i < bones.Count; i++)
        {
            heads[i] = target.GetCenter() + (world[i].Origin - original.GetCenter()) * scale;
            tails[i] = target.GetCenter() + (tail(bones[i].AsGodotDictionary(), world[i]) - original.GetCenter()) * scale;
            lengths[i] = PointDistance(heads[i], tails[i]);
            int parent = Value(bones[i].AsGodotDictionary(), "parent", -1).AsInt32();
            if (!heads[i].IsFinite() || !tails[i].IsFinite() || !double.IsFinite(lengths[i]) || lengths[i] <= 0 ||
                parent < -1 || parent >= bones.Count) return;
            rolls[i] = transported_roll(heads[i], tails[i], world[i].Basis);
        }
        for (int i = 0; i < bones.Count; i++)
        {
            world[i] = frame(heads[i], tails[i], rolls[i]);
            var bone = bones[i].AsGodotDictionary();
            bone["length"] = lengths[i];
            bone["roll"] = rolls[i];
        }
        for (int i = 0; i < bones.Count; i++) { var bone = bones[i].AsGodotDictionary(); int parent = bone["parent"].AsInt32(); set_rest(bone, parent >= 0 ? world[parent].AffineInverse() * world[i] : world[i], false); }
    }
    public void capture_preset(Resource preset, Resource? rig)
    {
        if (rig == null) return;
        preset.Set("title", rig.Get("title")); var bones = Bones(rig).Duplicate(true); preset.Set("bones", bones);
        // Rig-level metadata is authored separately from the per-bone metadata.
        // Keep it with the preset so round-tripping a rig does not silently drop
        // structural settings (or future rig-wide options stored here).
        var metadata = preset.Get("metadata").AsGodotDictionary().Duplicate(true);
        metadata["structural"] = rig.Get("structural").AsGodotDictionary().Duplicate(true);
        preset.Set("metadata", metadata);
        foreach (Variant value in bones) { var bone = value.AsGodotDictionary(); set_rest(bone, bone["rest"].AsTransform3D(), false); }
    }
    public Resource create_preset_armature(Resource preset, bool fit, Aabb target)
    {
        var armature = new KiwiModelComponent();
        armature.Set("id", Guid.NewGuid().ToString("N")); armature.Set("title", preset.Get("title")); armature.Set("is_skeleton", true);
        var bones = preset.Get("bones").AsGodotArray().Duplicate(true);
        // Bone IDs are identity within a rig instance. Presets are reusable
        // templates, so retaining their IDs would make separate instances
        // collide in bindings and editor lookup tables. Remap identity and the
        // internal mirror links together while leaving authored hierarchy,
        // drivers, limits, and metadata intact.
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Variant value in bones)
        {
            var bone = value.AsGodotDictionary();
            string oldId = Value(bone, "id", "").AsString();
            string newId = Guid.NewGuid().ToString("N");
            if (oldId.Length > 0) idMap[oldId] = newId;
            bone["id"] = newId;
        }
        foreach (Variant value in bones)
        {
            var bone = value.AsGodotDictionary();
            string mirrorId = Value(bone, "mirror_id", "").AsString();
            bone["mirror_id"] = idMap.TryGetValue(mirrorId, out string? mappedMirror) ? mappedMirror : "";
        }
        armature.Set("bones", bones);
        var metadata = preset.Get("metadata").AsGodotDictionary();
        if (metadata.ContainsKey("structural"))
            armature.Set("structural", metadata["structural"].AsGodotDictionary().Duplicate(true));
        ensure(armature);
        if (fit) fit_to_bounds(armature, target);
        return armature;
    }
    public bool parent_bone(Resource rig, int index, int parent, bool connect)
    {
        var bones = Bones(rig); if (index < 0 || index >= bones.Count || parent < -1 || parent >= bones.Count || parent == index || descendants(rig, index).Contains(parent)) return false;
        var world = globals(bones, false);
        var posed = globals(bones, true);
        if (parent >= 0 && (!RigBindingGeometry.ValidTransform(world[parent]) ||
            !RigBindingGeometry.ValidTransform(posed[parent]))) return false;
        var bone = bones[index].AsGodotDictionary();
        bone["parent"] = parent;
        bone["connected"] = connect && parent >= 0;
        var rest = parent >= 0 ? world[parent].AffineInverse() * world[index] : world[index];
        if (connect && parent >= 0)
        {
            set_rest(bone, rest, true);
            move_joint(rig, index, false, tail(bones[parent].AsGodotDictionary(), world[parent]), true);
        }
        else
        {
            bone["rest"] = rest;
            RigArmatureEdits.SetLocalPose(bone, parent >= 0 ? posed[parent].AffineInverse() * posed[index] : posed[index]);
        }
        return true;
    }
    public string[] validate(GArray bones)
    {
        foreach(Variant entry in bones)if(entry.VariantType!=Variant.Type.Dictionary)return new[]{"Invalid bone data"};
        var errors = new List<string>(); var names = new HashSet<string>(); var ids = new HashSet<string>();
        if(RigBindingGeometry.ArmatureError(bones) is { } hierarchyError)errors.Add(hierarchyError);
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i].AsGodotDictionary(); int parent = Value(bone, "parent", -1).AsInt32();
            if (parent >= bones.Count || parent == i || parent < -1) errors.Add("Invalid bone parent");
            var rest = Value(bone, "rest", Transform3D.Identity).AsTransform3D();
            if (!RigBindingGeometry.ValidTransform(rest)) errors.Add("Invalid bone rest transform");
            string name = Value(bone, "name", "").AsString(); if (name.Length == 0 || !names.Add(name)) errors.Add("Duplicate or empty bone name");
            if (name.Contains(':') || name.Contains('/')) errors.Add("Unsupported bone name character");
            if (bone.TryGetValue("id", out var id) && (id.AsString().Length == 0 || !ids.Add(id.AsString()))) errors.Add("Missing or duplicate bone identity");
            foreach (string key in new[] { "length", "radius", "roll" }) if (bone.TryGetValue(key, out var value) && (!double.IsFinite(value.AsDouble()) || key != "roll" && value.AsDouble() <= 0)) errors.Add("Invalid bone " + key);
            foreach (string channel in new[] { "position", "rotation", "scale" }) { var value = Value(bone, channel, Vector3.Zero); if (value.VariantType != Variant.Type.Vector3 || !value.AsVector3().IsFinite()) errors.Add("Invalid bone pose"); }
            if (Value(bone, "rotation_limits_enabled", false).AsBool())
            {
                var minimum = Value(bone, "rotation_limits_min", Vector3.One * -180).AsVector3();
                var maximum = Value(bone, "rotation_limits_max", Vector3.One * 180).AsVector3();
                if (!minimum.IsFinite() || !maximum.IsFinite()) errors.Add("Invalid bone rotation limits");
            }
            if (Value(bone, "driver_enabled", false).AsBool())
            {
                int source = Value(bone, "driver_source", -1).AsInt32();
                if (source >= bones.Count || source == i || source < -1 || source == -1 && bones.Count < 2) errors.Add("Invalid mechanical driver source");
                float inputMin = Value(bone, "driver_input_min", -90.0).AsSingle(), inputMax = Value(bone, "driver_input_max", 90.0).AsSingle();
                float outputMin = Value(bone, "driver_output_min", 0.0).AsSingle(), outputMax = Value(bone, "driver_output_max", 90.0).AsSingle();
                string outputMode = Value(bone, "driver_output_mode", "Rotation").AsString();
                float outputLimit = outputMode == "Translation" ? 1000f : 360f;
                if (outputMode is not ("Rotation" or "Translation") || !float.IsFinite(inputMin + inputMax + outputMin + outputMax) ||
                    Mathf.IsEqualApprox(inputMin, inputMax) || Math.Abs(inputMin) > 360 || Math.Abs(inputMax) > 360 ||
                    Math.Abs(outputMin) > outputLimit || Math.Abs(outputMax) > outputLimit)
                    errors.Add("Invalid mechanical driver range");
            }
        }
        var driverVisited = new bool[bones.Count];
        bool driverCycle = false;
        for (int start = 0; start < bones.Count && !driverCycle; start++)
        {
            var path = new HashSet<int>();
            int current = start;
            while (current >= 0 && current < bones.Count && !driverVisited[current])
            {
                if (!path.Add(current)) { driverCycle = true; break; }
                var bone = bones[current].AsGodotDictionary();
                if (!Value(bone, "driver_enabled", false).AsBool()) break;
                int source = Value(bone, "driver_source", -1).AsInt32();
                if (source == -1) source = current > 0 ? 0 : bones.Count > 1 ? 1 : -1;
                current = source;
            }
            foreach (int index in path) driverVisited[index] = true;
        }
        if (driverCycle) errors.Add("Mechanical driver dependency cycle");
        return errors.ToArray();
    }
}
