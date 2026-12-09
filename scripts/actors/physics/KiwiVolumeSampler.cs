using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiVolumeSampler : RefCounted
{
    internal const int MaxCells = 200000;
    internal const int MaxTriangles = 100000;
    private static readonly VolumeSamplerOperations Operations = new();

    public static Settings failure(string message) => Operations.failure(message);
    public static Settings closed_mesh(Settings geometry) => Operations.closed_mesh(geometry);
    public static bool inside(TriangleMesh mesh, Vector3 point, double distance) => Operations.inside(mesh, point, distance);
    public static bool contains(Vector3 point, int shape, Vector3 size, TriangleMesh? mesh, Aabb bounds) =>
        Operations.contains(point, shape, size, mesh, bounds);

    public static Settings generate(int shape, Vector3 size, double spacing, int budget, Transform3D pose) =>
        generate(shape, size, spacing, budget, pose, new Settings(), 0, 1);
    public static Settings generate(int shape, Vector3 size, double spacing, int budget, Transform3D pose, Settings geometry) =>
        generate(shape, size, spacing, budget, pose, geometry, 0, 1);
    public static Settings generate(int shape, Vector3 size, double spacing, int budget, Transform3D pose, Settings geometry, double jitter) =>
        generate(shape, size, spacing, budget, pose, geometry, jitter, 1);
    public static Settings generate(int shape, Vector3 size, double spacing, int budget, Transform3D pose, Settings geometry, double jitter, long seed) =>
        Operations.generate(shape, size, spacing, budget, pose, geometry, jitter, seed);
}
