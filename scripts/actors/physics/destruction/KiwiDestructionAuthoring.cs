using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDestructionAuthoring : RefCounted
{
    private static readonly DestructionAuthoringOperations Operations = new();

    internal static readonly GArray NonGeometry = new GArray { 12, 13, 14 };

    internal static readonly GArray GeometryFields = new GArray
    {
        "type",
        "enabled",
        "position",
        "direction",
        "radius",
        "amount",
        "falloff",
        "pieces",
        "seed",
        "irregularity",
        "anisotropy",
        "grain_direction",
        "branching",
        "path",
        "region_enabled",
        "region_center",
        "region_radius",
        "region_surface",
        "path_spacing"
    };

    internal static readonly GArray SetupFields = new GArray
    {
        "destruction_operations",
        "destruction_fragments",
        "destruction_overrides",
        "destruction_material",
        "destruction_region",
        "destruction_region_2",
        "destruction_region_3",
        "destruction_region_4",
        "destruction_mode",
        "destruction_resistance",
        "destruction_impact_type",
        "destruction_detail",
        "destruction_strength",
        "destruction_permanent",
        "destruction_recovery",
        "destruction_use_density",
        "destruction_interior",
        "destruction_interior_color",
        "destruction_vfx_offset",
        "debris_enabled",
        "debris_collision",
        "debris_budget",
        "debris_impulse",
        "debris_secondary",
        "debris_min_size",
        "debris_secondary_energy",
        "debris_depth",
        "debris_small_size",
        "debris_deformables",
        "debris_characters",
        "debris_sleep",
        "debris_use_material_contacts",
        "debris_vfx_enabled",
        "debris_intensity",
        "debris_particles",
        "debris_dust",
        "debris_chips",
        "debris_lifetime",
        "debris_vfx_mode",
        "debris_vfx_preset"
    };

    public static void extend_actor(ActorDefinition d) => Operations.extend_actor(d);

    public static ActorObjectDefinition definition() => (ActorObjectDefinition)Operations.definition();

    public static void edit(RefCounted model, ActorData actor, StringName field, Variant value, string label) => Operations.edit(model, actor, field, value, label);

    public static void assign(WeakRef reference, ActorData actor, StringName field, Variant value) => Operations.assign(reference, actor, field, value);

    public static string operation_action(RefCounted model, ActorData actor, string id, string action) => Operations.operation_action(model, actor, id, action);

    public static Settings geometry_operations(Settings ops) => Operations.geometry_operations(ops);

    public static double resistance(Settings ops, Vector3 point) => Operations.resistance(ops, point);

    public static Settings fragment_defaults(Vector3 position) => Operations.fragment_defaults(position);
    public static Settings fragment_defaults() => fragment_defaults(Vector3.Zero);

    public static string fragment_key(string owner, string id) => Operations.fragment_key(owner, id);

    public static bool guidance(KiwiTimelinePhysics controller, string owner, Settings fragment, Settings values, double time, double h) => Operations.guidance(controller, owner, fragment, values, time, h);

    public static void apply_overrides(KiwiTimelinePhysics controller, double time) => Operations.apply_overrides(controller, time);

    public static string source_signature(KiwiTimelinePhysics controller, ActorData actor) => Operations.source_signature(controller, actor);

    public static ActorObjectData capture_setup(KiwiTimelinePhysics controller, ActorData actor) => (ActorObjectData)Operations.capture_setup(controller, actor);

    public static string apply_setup(RefCounted model, KiwiTimelinePhysics controller, ActorData actor, ActorObjectData setup) => Operations.apply_setup(model, controller, actor, setup);

    public static void assign_setup(WeakRef reference, ActorData actor, Settings values, GArray tracks) => Operations.assign_setup(reference, actor, values, tracks);

    public static void assign_values(WeakRef reference, ActorData actor, Settings values) => Operations.assign_values(reference, actor, values);

    public static void edit_fragments(RefCounted model, ActorData actor, StringName field, GArray ids, string key, Variant value) => Operations.edit_fragments(model, actor, field, ids, key, value);

    public static void restore_fragments(WeakRef reference, ActorData actor, StringName field, Settings values, GArray tracks) => Operations.restore_fragments(reference, actor, field, values, tracks);

    public static void key_fragments(RefCounted model, ActorData actor, StringName field, GArray ids, string key, Variant fallback) => Operations.key_fragments(model, actor, field, ids, key, fallback);
}
