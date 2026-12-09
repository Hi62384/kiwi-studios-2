using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiRoadRouting : AStar3D
{
    private static readonly RoadRoutingOperations Operations = new();
    public double slope_weight { get; set; } = 40;
    public override float _ComputeCost(long fromId, long toId) => (float)Operations.cost(this, fromId, toId, slope_weight);
    public override float _EstimateCost(long fromId, long toId) => (float)Operations.estimate(this, fromId, toId);

    public static Settings route(Vector3 start, Vector3 end, Rect2 bounds, Variant surface) => route(start, end, bounds, surface, new GArray());
    public static Settings route(Vector3 start, Vector3 end, Rect2 bounds, Variant surface, GArray restricted) => route(start, end, bounds, surface, restricted, 49);
    public static Settings route(Vector3 start, Vector3 end, Rect2 bounds, Variant surface, GArray restricted, int resolution) =>
        route(start, end, bounds, surface, restricted, resolution, default);
    public static Settings route(Vector3 start, Vector3 end, Rect2 bounds, Variant surface, GArray restricted, int resolution, Variant cancel) =>
        route(start, end, bounds, surface, restricted, resolution, cancel, false);
    public static Settings route(Vector3 start, Vector3 end, Rect2 bounds, Variant surface, GArray restricted, int resolution, Variant cancel, bool allow_water)
    {
        var state = WorldGenerationCallbacks.Cancellation(cancel);
        state["surface"] = surface;
        return Operations.route(start, end, bounds, state, restricted, resolution, allow_water);
    }

    public static Settings route_field(Vector3 start, Vector3 end, Rect2 bounds, RefCounted field) => route_field(start, end, bounds, field, new GArray());
    public static Settings route_field(Vector3 start, Vector3 end, Rect2 bounds, RefCounted field, GArray restricted) =>
        route_field(start, end, bounds, field, restricted, 49);
    public static Settings route_field(Vector3 start, Vector3 end, Rect2 bounds, RefCounted field, GArray restricted, int resolution) =>
        route_field(start, end, bounds, field, restricted, resolution, default);
    public static Settings route_field(Vector3 start, Vector3 end, Rect2 bounds, RefCounted field, GArray restricted, int resolution, Variant cancel) =>
        route_field(start, end, bounds, field, restricted, resolution, cancel, false);
    public static Settings route_field(Vector3 start, Vector3 end, Rect2 bounds, RefCounted field, GArray restricted, int resolution, Variant cancel, bool allow_water)
    {
        var state = WorldGenerationCallbacks.Cancellation(cancel);
        state["field"] = field;
        return Operations.route(start, end, bounds, state, restricted, resolution, allow_water);
    }
}
