using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldSettlement : RefCounted
{
    private static readonly WorldSettlementOperations Operations = new();

    public static Resource create(Resource source, Vector3 center, string profile) => Operations.create(source, center, profile, BuildingStyles.Presets);
    public static Resource create(Resource source, Vector3 center) => create(source, center, "Town");

    public static Settings layout(Resource source, Variant cancel) => Operations.layout(source, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings layout(Resource source) => layout(source, default);

    public static bool _overlaps_road(Vector2[] polygon, Settings road, Vector3[] points) => Operations.overlaps_road(polygon, road, points);
    public static bool _overlaps_road(Vector2[] polygon, Settings road) => _overlaps_road(polygon, road, System.Array.Empty<Vector3>());

    public static Settings _road_access(Vector3 door, Settings road) => Operations.road_access(door, road);

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public static Settings build(KiwiModelDocument document, Resource source, Settings generated, Variant cancel) => Operations.build(document, source, generated, WorldGenerationCallbacks.Cancellation(cancel));
    public static Settings build(KiwiModelDocument document, Resource source, Settings generated) => build(document, source, generated, default);

    public static KiwiModelComponent? _entry(Resource authored, Settings plot, Settings road, string world_id) => Operations.entry(authored, plot, road, world_id) as KiwiModelComponent;

    public static KiwiModelComponent _group(KiwiModelDocument document, string id, string title, string parent, string owner) => (KiwiModelComponent)Operations.group(document, id, title, parent, owner);

    public static Settings _road(string id, string from, string to, Vector3[] points, double width, string settlement) => Operations.road(id, from, to, points, width, settlement);

    public static Vector2[] _rectangle(Transform3D pose, double width, double depth) => Operations.rectangle(pose, width, depth);
}
