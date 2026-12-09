using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiRoadStructures : RefCounted
{
    private static readonly RoadStructureOperations Operations = new();

    public static Settings _ground_sample(Settings state, Vector2 point) => EngineVariantDispatch.InvokeCallable(state["callback"], new GArray { point }).AsGodotDictionary();

    public static Settings bridge(Vector3[] points, double width, double pier_height, Variant ground, Settings sections) => Operations.bridge(points, width, pier_height, new Settings { ["enabled"] = EngineVariantDispatch.CallableValid(ground), ["callback"] = ground }, sections);
    public static Settings bridge(Vector3[] points, double width) => bridge(points, width, 8.0, default, new Settings());
    public static Settings bridge(Vector3[] points, double width, double pier_height) => bridge(points, width, pier_height, default, new Settings());
    public static Settings bridge(Vector3[] points, double width, double pier_height, Variant ground) => bridge(points, width, pier_height, ground, new Settings());

    public static KiwiModelMesh portals(Vector3[] points, double width, bool start, bool end, GArray frames) => (KiwiModelMesh)Operations.portals(points, width, start, end, frames);
    public static KiwiModelMesh portals(Vector3[] points, double width) => portals(points, width, true, true, new GArray());
    public static KiwiModelMesh portals(Vector3[] points, double width, bool start) => portals(points, width, start, true, new GArray());
    public static KiwiModelMesh portals(Vector3[] points, double width, bool start, bool end) => portals(points, width, start, end, new GArray());
}
