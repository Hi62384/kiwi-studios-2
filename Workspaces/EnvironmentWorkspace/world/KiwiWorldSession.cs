using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldSession : RefCounted
{
    private static readonly WorldSessionOperations Operations = new();

    public static Resource? source(KiwiModelComponent? item) => Operations.source(item);

    public static KiwiModelComponent? add(KiwiEnvironmentSession session, Vector3 position, bool include_terrain, bool adapt_starter_terrain) => (KiwiModelComponent?)Operations.add(session, position, include_terrain, adapt_starter_terrain);
    public static KiwiModelComponent? add(KiwiEnvironmentSession session) => add(session, Vector3.Zero, false, false);
    public static KiwiModelComponent? add(KiwiEnvironmentSession session, Vector3 position) => add(session, position, false, false);
    public static KiwiModelComponent? add(KiwiEnvironmentSession session, Vector3 position, bool include_terrain) => add(session, position, include_terrain, false);

    public static bool _starter_terrain(KiwiEnvironmentSession session, KiwiModelComponent item, Resource terrain) => Operations.starter_terrain(session, item, terrain);

    public static KiwiModelDocument? development_snapshot(KiwiEnvironmentSession session, string id, Resource desired) => (KiwiModelDocument?)Operations.development_snapshot(session, id, desired);

    public static Settings update(KiwiEnvironmentSession session, string id, Resource authored, string label, Settings prepared) => Operations.update(session, id, authored, label, prepared);
    public static Settings update(KiwiEnvironmentSession session, string id, Resource authored) => update(session, id, authored, "Edit world", new Settings());
    public static Settings update(KiwiEnvironmentSession session, string id, Resource authored, string label) => update(session, id, authored, label, new Settings());

    public static void preserve_reservations(Resource current, Resource desired) => Operations.preserve_reservations(current, desired);

    public static string _locked_conflict(Resource current, Resource desired) => Operations.locked_conflict(current, desired);

    public static bool _touches(Vector3[] points, Rect2 bounds) => Operations.touches(points, bounds);

    public static Resource add_road(Resource authored, Vector3 start, Vector3 end) => Operations.add_road(authored, start, end);

    public static string keep_independent(KiwiEnvironmentSession session, string id) => Operations.keep_independent(session, id);

    public static string independence_error(KiwiEnvironmentSession session, string id) => Operations.independence_error(session, id);

    public static void detach_building(KiwiEnvironmentSession session, string id) => Operations.detach_building(session, id);
}
