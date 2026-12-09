using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingGeometry : RefCounted
{
    private static readonly BuildingGeometryOperations Operations = new();

    public static Settings generate(Resource source) => generate(source, default);
    public static Settings generate(Resource source, Variant cancel) =>
        Operations.Generate(source, () => cancel.VariantType == Variant.Type.Callable && EngineVariantDispatch.InvokeCallable(cancel, new GArray()).AsBool());

    public static long mesh_key(KiwiModelMesh? mesh) => mesh_key(mesh, 2);
    public static long mesh_key(KiwiModelMesh? mesh, int format) => Operations.mesh_key(mesh, format);

    public static KiwiModelMesh wall_mesh(double length, double height, double thickness, GArray openings) =>
        (KiwiModelMesh)Operations.wall_mesh(length, height, thickness, openings);
}
