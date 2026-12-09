using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiPhysicsGeometry : RefCounted
{
    internal const int MaxRenderVertices = 30000;
    private static readonly PhysicsGeometryOperations Operations = new();

    public static PrimitiveMesh primitive(Node runtime, Settings values) => Operations.primitive(runtime, values);
    public static Godot.Collections.Array<MeshInstance3D> meshes(Node runtime, Settings physics_ids) => new(Operations.meshes(runtime, physics_ids));
    public static Settings capture(Node runtime, Settings physics_ids) => Operations.capture(runtime, physics_ids);
    public static Settings prepare_collision(Settings geometry) => Operations.prepare_collision(geometry);
    public static Settings collider(Settings geometry, Settings settings) => Operations.collider(geometry, settings);
    public static Settings particles(Settings geometry, int count, Transform3D pose, bool collectFaces = false) => Operations.particles(geometry, count, pose, collectFaces);
    public static void deform(Settings data, Vector3[] points, double influence) => Operations.deform(data, points, influence);
    public static ArrayMesh rope_mesh(Vector3[] points, Transform3D inverse, double radius, Material? material) =>
        Operations.rope_mesh(points, inverse, radius, material);
}
