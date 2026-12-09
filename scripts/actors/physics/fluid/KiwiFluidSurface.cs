using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiFluidSurface : RefCounted
{
    private static readonly FluidSurfaceOperations Operations = new();

    public static Settings build(Vector3[] points, float[] foam, Settings values) => Operations.build(points, foam, values);
}
