using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiRoadSection : RefCounted
{
    private static readonly RoadSectionOperations Operations = new();
    internal static readonly GArray Types = new GArray
    {
        "Highway",
        "Major Road",
        "Secondary Road",
        "Residential Street",
        "Rural Road",
        "Dirt Road",
        "Forest Track",
        "Pedestrian Path",
        "Mountain Road",
        "Custom Road"
    };
    public static GArray types_options() => Types.Duplicate();

    public static Settings defaults(string type) => Operations.defaults(type);
    public static Settings defaults() => defaults("Residential Street");

    public static void prepare(Resource source) => Operations.prepare(source);

    public static double outer_half(Settings road) => Operations.outer_half(road);

    public static Material? material(Resource source, Settings road, string part) => Operations.material(source, road, part);
    public static Material? material(Resource source, Settings road) => material(source, road, "surface");

    public static string[] validate(Settings road) => Operations.validate(road);

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public static Settings build(Vector3[] points, Settings road, Variant cancel) => Operations.build(points, road, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings build(Vector3[] points, Settings road) => build(points, road, default);

    public static KiwiModelMesh _band(Vector3[] points, double width, double offset, double height, double depth, Settings sections) => (KiwiModelMesh)Operations.band(points, width, offset, height, depth, sections);
    public static KiwiModelMesh _band(Vector3[] points, double width, double offset, double height, double depth) => _band(points, width, offset, height, depth, new Settings());

    public static KiwiModelMesh _solid(KiwiModelMesh mesh, double depth) => (KiwiModelMesh)Operations.solid(mesh, depth);

    public static Settings junction_details(GArray ends) => Operations.junction_details(ends);

    public static void _append(Settings result, string key, KiwiModelMesh mesh) => Operations.append(result, key, mesh);

    public static Vector3[] _slice(Vector3[] points, float[] cumulative, double start, double end) => Operations.slice(points, cumulative, start, end);
}
