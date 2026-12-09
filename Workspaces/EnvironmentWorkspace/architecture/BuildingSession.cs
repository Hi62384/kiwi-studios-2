using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingSession : RefCounted
{
    private static readonly BuildingSessionOperations Operations = new();

    public static Resource? source(KiwiModelComponent? item) => Operations.source(item);

    public static KiwiModelComponent? owner(KiwiModelSession session, KiwiModelComponent? item) => (KiwiModelComponent?)Operations.owner(session, item);

    public static KiwiModelComponent? add(KiwiModelSession session, Vector3 position, int levels) => (KiwiModelComponent?)Operations.add(session, position, levels);
    public static KiwiModelComponent? add(KiwiModelSession session) => add(session, Vector3.Zero, 1);
    public static KiwiModelComponent? add(KiwiModelSession session, Vector3 position) => add(session, position, 1);

    public static Settings update(KiwiModelSession session, string id, Resource authored, string label, bool preview, bool force, Settings prepared) => Operations.update(session, id, authored, label, preview, force, prepared);
    public static Settings update(KiwiModelSession session, string id, Resource authored) => update(session, id, authored, "Edit building", false, false, new Settings());
    public static Settings update(KiwiModelSession session, string id, Resource authored, string label) => update(session, id, authored, label, false, false, new Settings());
    public static Settings update(KiwiModelSession session, string id, Resource authored, string label, bool preview) => update(session, id, authored, label, preview, false, new Settings());
    public static Settings update(KiwiModelSession session, string id, Resource authored, string label, bool preview, bool force) => update(session, id, authored, label, preview, force, new Settings());

    public static long _source_key(Resource value) => Operations.source_key(value);

    public static void _mark(KiwiModelComponent item) => Operations.mark(item);

    public static void _environment_settings(KiwiModelSession session, KiwiModelComponent item) => Operations.environment_settings(session, item);

    public static void set_material(KiwiModelSession session, string id, int slot, Material? material) => Operations.set_material(session, id, slot, material);

    public static Settings reset_overrides(KiwiModelSession session, string id, string component_id) => Operations.reset_overrides(session, id, component_id);
}
