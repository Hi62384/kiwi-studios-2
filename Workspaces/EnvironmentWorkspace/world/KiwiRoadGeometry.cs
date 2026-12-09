using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiRoadGeometry : RefCounted
{
    private static readonly RoadGeometryOperations Operations = new();

    public static Vector3[] sample(Vector3[] points, double spacing) => Operations.sample(points, spacing);
    public static Vector3[] sample(Vector3[] points) => sample(points, 2.0);

    public static Vector3[] trim(Vector3[] points, double start, double end) => Operations.trim(points, start, end);

    public static KiwiModelMesh strip(Vector3[] points, double width, double offset, Settings sections) => (KiwiModelMesh)Operations.strip(points, width, offset, sections);
    public static KiwiModelMesh strip(Vector3[] points, double width) => strip(points, width, 0.0, new Settings());
    public static KiwiModelMesh strip(Vector3[] points, double width, double offset) => strip(points, width, offset, new Settings());

    public static KiwiModelMesh junction(Vector3 center, GArray ends) => (KiwiModelMesh)Operations.junction(center, ends);
}
