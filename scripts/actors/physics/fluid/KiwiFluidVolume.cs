using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiFluidVolume : RefCounted
{
    private static readonly FluidVolumeOperations Operations = new();

    public static Settings generate(Settings values, Transform3D pose) => generate(values, pose, new Settings());
    public static Settings generate(Settings values, Transform3D pose, Settings geometry) =>
        Operations.generate(values, pose, geometry);

    public static bool inside(TriangleMesh mesh, Vector3 point, double distance) =>
        Operations.inside(mesh, point, distance);
}
