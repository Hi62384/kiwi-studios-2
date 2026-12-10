using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPhysicsSettings : RefCounted
{
    private static readonly PhysicsSettingsOperations Operations = new();

    internal static readonly GArray Types = new() { "Rigid Body", "Soft Body", "Ragdoll / Jiggle", "Skeleton Ragdoll / Jiggle", "Cloth", "Rope" };
    internal static readonly GArray Modes = new() { "Animated", "Simulated", "Guided", "Frozen", "Baked" };
    internal static readonly Settings Defaults = new()
    {
        ["enabled"] = false,
        ["type"] = 0,
        ["mode"] = 1,
        ["body_mode"] = 0,
        ["gravity"] = 9.8,
        ["gravity_direction"] = Vector3.Down,
        ["mass"] = 1.0,
        ["damping"] = 0.4,
        ["angular_damping"] = 0.6,
        ["friction"] = 0.5,
        ["bounce"] = 0.25,
        ["water_interaction"] = true,
        ["water_drag"] = 1.0,
        ["water_buoyancy"] = 1.0,
        ["velocity"] = Vector3.Zero,
        ["angular_velocity"] = Vector3.Zero,
        ["inherit_velocity"] = true,
        ["collision"] = true,
        ["cloth_self_collision"] = false,
        ["cloth_surface_contacts"] = false,
        ["cloth_edge_contacts"] = false,
        ["cloth_rigid_feedback"] = false,
        ["cloth_thickness"] = 0.04,
        ["cloth_air_pressure"] = 0.0,
        ["cloth_air_velocity"] = Vector3.Zero,
        ["growth_self_collision"] = false,
        ["growth_segment_collision"] = false,
        ["growth_contact_distance"] = 0.012,
        ["layer"] = 1,
        ["mask"] = 1,
        ["shape"] = 0,
        ["collision_only"] = false,
        ["activation"] = 0.0,
        ["end"] = -1.0,
        ["influence"] = 1.0,
        ["steps"] = 60,
        ["stiffness"] = 35.0,
        ["recovery"] = 8.0,
        ["stretch"] = 0.95,
        ["bend"] = 0.2,
        ["radius"] = 0.04,
        ["limit"] = 80.0,
        ["position_limit"] = 2.0,
        ["ragdoll"] = false,
        ["attachment"] = "",
        ["attachment_bone"] = "",
        ["pivot"] = Vector3.Zero,
        ["constraint"] = 0,
        ["axis"] = Vector3.Up,
        ["distance"] = 1.0,
        ["body_pivot"] = Vector3.Zero,
        ["bones"] = new GArray(),
        ["bone_settings"] = new Settings(),
        ["pins"] = new GArray(),
        ["pin_region"] = 0,
        ["particles"] = 128,
        ["iterations"] = 8,
        ["wind"] = Vector3.Zero,
        ["rope_points"] = 20,
        ["rope_self_collision"] = false,
        ["rope_segment_collision"] = false,
        ["rope_length"] = 3.0,
        ["rope_radius"] = 0.035,
        ["rope_start"] = true,
        ["rope_end"] = false,
        ["end_actor"] = "",
        ["end_bone"] = "",
        ["end_offset"] = Vector3.Zero,
        ["forces"] = new GArray(),
        ["frozen"] = new Settings(),
        ["bake"] = new Settings(),
        ["powder_accumulation"] = true,
        ["powder_adhesion"] = 0.0,
        ["powder_max_coating"] = 1.0,
        ["powder_erodible"] = false,
        ["powder_wear_rate"] = .02,
        ["powder_wear_limit"] = .1,
        ["powder_wear_cell"] = .1,
    };

    public static Settings defaults() => Defaults.Duplicate(true);

    public static bool compatible(ActorData actor) => Operations.compatible(actor);

    public static Settings authored(ActorData actor) => Operations.authored(actor);

    public static Settings sample(ActorData actor, double time) => Operations.sample(actor, time);

    public static Variant get_nested(Settings values, string[] path) => Operations.get_nested(values, path);

    public static void set_nested(Settings values, string[] path, Variant value) => Operations.set_nested(values, path, value);

    public static bool configured(ActorData actor) => Operations.configured(actor);

    public static void edit(RefCounted model, ActorData actor, string key, Variant value) => Operations.edit(model, actor, key, value);

    public static void assign(RefCounted model, ActorData actor, Settings values) => Operations.assign(model, actor, values);

    public static Settings remap(Settings values, Settings ids) => Operations.remap(values, ids);

    public static void pin(Control editor, ActorData actor, int index, Vector3 position, bool remove) => Operations.pin(editor, actor, index, position, remove);
    public static void pin(Control editor, ActorData actor, int index, Vector3 position) => pin(editor, actor, index, position, false);

    public static Variant canonical(Variant value) => Operations.canonical(value);

    public static Settings physical_groom(Settings edits) => Operations.physical_groom(edits);

    public static string fingerprint(RefCounted model) => Operations.fingerprint(model);
}
