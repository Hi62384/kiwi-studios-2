using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiModelPrimitives : RefCounted
{
    public static string[] shapes() => ModelPrimitives.shapes();

    public static Settings defaults(string kind)
    {
        using var operations = new ModelPrimitives();
        return operations.defaults(kind);
    }

    public static KiwiModelMesh create(string kind, Settings parameters)
    {
        using var operations = new ModelPrimitives();
        return (KiwiModelMesh)operations.create(kind, parameters);
    }

    public static KiwiModelMesh create(string kind) => create(kind, new Settings());

    public static KiwiModelMesh box(Vector3 size)
    {
        using var operations = new ModelPrimitives();
        return (KiwiModelMesh)operations.box(size);
    }

    public static KiwiModelMesh prism(Vector2[] profile, double height, double hole, double top_scale)
    {
        using var operations = new ModelPrimitives();
        return (KiwiModelMesh)operations.prism(profile, height, hole, top_scale);
    }

    public static KiwiModelMesh prism(Vector2[] profile, double height) => prism(profile, height, 0.0, 1.0);

    public static KiwiModelMesh prism(Vector2[] profile, double height, double hole) => prism(profile, height, hole, 1.0);

}
