using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderGizmo : RefCounted
{
    private static readonly PowderGizmoOperations Operations = new();

    public static void draw(GodotObject spatial, KiwiPowderRuntime runtime) => Operations.draw(spatial, runtime);

    public static void box(GArray lines, Aabb bounds, Transform3D pose) => Operations.box(lines, bounds, pose);

    public static void ring(GArray lines, Transform3D pose, Vector3 half, int axis) => Operations.ring(lines, pose, half, axis);
}
