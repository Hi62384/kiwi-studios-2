using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiRigMath : RefCounted
{
    public static void ensure(KiwiModelComponent rig)
    {
        using var operations = new RigMath();
        operations.ensure(rig);
    }

    public static Godot.Collections.Array<Transform3D> globals(GArray bones, bool pose)
    {
        using var operations = new RigMath();
        return operations.globals(bones, pose);
    }
    public static Godot.Collections.Array<Transform3D> globals(GArray bones) => globals(bones, false);

    public static long bind_signature(GArray bones)
    {
        using var operations = new RigMath();
        return operations.bind_signature(bones);
    }

    public static Vector3 tail(Settings bone, Transform3D world)
    {
        using var operations = new RigMath();
        return operations.tail(bone, world);
    }

    public static Transform3D frame(Vector3 head, Vector3 end, double roll)
    {
        using var operations = new RigMath();
        return operations.frame(head, end, roll);
    }
    public static Transform3D frame(Vector3 head, Vector3 end) => frame(head, end, 0);

    public static void set_rest(Settings bone, Transform3D local, bool keep_pose)
    {
        using var operations = new RigMath();
        operations.set_rest(bone, local, keep_pose);
    }
    public static void set_rest(Settings bone, Transform3D local) => set_rest(bone, local, true);

    public static int add_bone(KiwiModelComponent rig, Vector3 head, Vector3 end, int parent, string title)
    {
        using var operations = new RigMath();
        return operations.add_bone(rig, head, end, parent, title);
    }
    public static int add_bone(KiwiModelComponent rig, Vector3 head, Vector3 end) => add_bone(rig, head, end, -1, "Bone");
    public static int add_bone(KiwiModelComponent rig, Vector3 head, Vector3 end, int parent) => add_bone(rig, head, end, parent, "Bone");

    public static void move_joint(KiwiModelComponent rig, int index, bool end, Vector3 position, bool connected)
    {
        using var operations = new RigMath();
        operations.move_joint(rig, index, end, position, connected);
    }
    public static void move_joint(KiwiModelComponent rig, int index, bool end, Vector3 position) => move_joint(rig, index, end, position, true);

    public static int[] descendants(KiwiModelComponent rig, int index)
    {
        using var operations = new RigMath();
        return operations.descendants(rig, index);
    }

    public static bool parent_bone(KiwiModelComponent rig, int index, int parent, bool connect)
    {
        using var operations = new RigMath();
        return operations.parent_bone(rig, index, parent, connect);
    }
    public static bool parent_bone(KiwiModelComponent rig, int index, int parent) => parent_bone(rig, index, parent, false);

    public static string[] validate(GArray bones)
    {
        using var operations = new RigMath();
        return operations.validate(bones);
    }

    public static void duplicate_chain(KiwiModelComponent rig, int[] chosen, bool reflect, int axis, double offset)
    {
        using var operations = new RigMath();
        operations.duplicate_chain(rig, chosen, reflect, axis, offset);
    }

    public static void fit_to_bounds(KiwiModelComponent rig, Aabb target)
    {
        using var operations = new RigMath();
        operations.fit_to_bounds(rig, target);
    }

    public static void capture_preset(Resource preset, KiwiModelComponent rig)
    {
        using var operations = new RigMath();
        operations.capture_preset(preset, rig);
    }

    public static KiwiModelComponent? create_preset_armature(Resource preset, bool fit, Aabb target)
    {
        using var operations = new RigMath();
        return operations.create_preset_armature(preset, fit, target) as KiwiModelComponent;
    }

}
