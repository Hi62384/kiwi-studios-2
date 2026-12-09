using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldBlocks : RefCounted
{
    private static readonly WorldBlockOperations Operations = new();

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public static Settings extract(Settings graph, Variant cancel) => Operations.extract(graph, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings extract(Settings graph) => extract(graph, default);

    public static GArray _cycle_edges(Settings graph) => Operations.cycle_edges(graph);

    public static Godot.Collections.Array<Settings> plots(Settings block, Settings settlement, int budget, Variant cancel) => Operations.plots(block, settlement, budget, WorldGenerationCallbacks.Cancellation(cancel));
    public static Godot.Collections.Array<Settings> plots(Settings block, Settings settlement, int budget) => plots(block, settlement, budget, default);

    public static Settings fit(Vector2[] polygon, GArray boundary, Variant cancel) => Operations.fit(polygon, boundary, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings fit(Vector2[] polygon, GArray boundary) => fit(polygon, boundary, default);

    public static bool contains_rectangle(Vector2[] polygon, Transform3D pose, double width, double depth) => Operations.contains_rectangle(polygon, pose, width, depth);

    public static Settings _frontage(Vector2 point, GArray boundary) => Operations.frontage(point, boundary);

    public static Rect2 _bounds(Vector2[] polygon) => Operations.bounds(polygon);

    public static double _area(Vector2[] polygon) => Operations.area(polygon);

    public static Vector2[] _simplify(Vector2[] polygon) => Operations.simplify(polygon);
}
