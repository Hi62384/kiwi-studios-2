using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiModelModifiers : RefCounted
{
    private static readonly string[] TYPES = { "Mirror","Linear array","Radial array","Subdivision","Smooth","Solidify","Twist","Taper","Bevel" };
    public static string[] types() => (string[])TYPES.Clone();

    public static KiwiModelMesh evaluate(KiwiModelComponent component)
    {
        using var operations = new ModelModifiers();
        return (KiwiModelMesh)operations.evaluate(component);
    }

    public static KiwiModelMesh apply(KiwiModelMesh mesh, Settings settings)
    {
        using var operations = new ModelModifiers();
        return (KiwiModelMesh)operations.apply(mesh, settings);
    }

}
