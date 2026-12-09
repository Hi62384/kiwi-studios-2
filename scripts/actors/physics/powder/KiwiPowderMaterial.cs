using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderMaterial : RefCounted
{
    private static readonly PowderMaterialOperations Operations = new();

    internal static readonly GArray Names = new GArray { "Sand", "Snow", "Dirt", "Gravel", "Dust", "Salt", "Sugar" };

    internal static readonly GArray Transport = new GArray
    {
        "powder_deposition",
        "powder_adhesion",
        "powder_settling",
        "powder_coating",
        "powder_deposit_compaction",
        "powder_displacement",
        "powder_displacement_resistance",
        "powder_reactivation",
        "powder_erosion",
        "powder_erosion_resistance",
        "powder_wind_erosion",
        "powder_fluid_erosion",
        "powder_airborne",
        "powder_airborne_threshold"
    };

    internal static readonly GArray Physics = new GArray
    {
        "powder_radius",
        "powder_size_variation",
        PowderGrainContactShape.AspectProperty,
        PowderAngularMotion.Enabled,
        "powder_density",
        "powder_friction",
        "powder_cohesion",
        "powder_flowability",
        "powder_restitution",
        "powder_damping",
        "powder_compaction",
        "powder_wind",
        "powder_advanced_material",
        "powder_static_friction",
        "powder_dynamic_friction",
        "powder_rolling",
        "powder_gravity",
        "powder_bond_range",
        "powder_contact_damping",
        "powder_air_drag",
        "powder_turbulence",
        "powder_fluid"
    };

    internal static readonly GArray Visual = new GArray
    {
        "powder_color",
        "powder_secondary",
        "powder_color_variation",
        "powder_roughness",
        "powder_roughness_variation",
        "powder_metallic",
        "powder_specular",
        "powder_opacity",
        "powder_airborne_opacity",
        "powder_grain_shape",
        "powder_shape_variation",
        "powder_rotation_variation",
        "powder_visual_seed",
        "powder_variants",
        "powder_custom_mesh",
        "powder_custom_mesh_2",
        "powder_custom_mesh_3",
        "powder_render_detail",
        "powder_bulk_mode",
        "powder_bulk_reach",
        "powder_bulk_level",
        "powder_texture",
        "powder_normal",
        "powder_roughness_texture",
        "powder_texture_scale",
        "powder_texture_offset",
        "powder_texture_rotation",
        "powder_texture_blend",
        "powder_texture_tint",
        "powder_detail_intensity",
        "powder_normal_strength",
        "powder_style",
        "powder_surface_material"
    };

    internal static readonly GArray FieldRows = new GArray
    {
        new GArray { "powder_color", "Base color", new Color(.79f, .61f, .34f), new Settings() },
        new GArray { "powder_secondary", "Secondary color", new Color(.94f, .81f, .56f), new Settings() },
        new GArray { "powder_color_variation", "Color variation", .4, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_roughness", "Roughness", .85, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_roughness_variation", "Roughness variation", .15, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_metallic", "Metallic", 0.0, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_specular", "Specular", .4, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_opacity", "Opacity", 1.0, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_airborne_opacity", "Airborne visual density", .7, new Settings { ["min"] = 0.0, ["max"] = 1.0, ["tooltip"] = "Opacity of airborne grains; does not change physical mass or collisions." } },
        new GArray
        {
            "powder_grain_shape",
            "Grain shape",
            1,
            new Settings { ["choices"] = new GArray { "Rounded", "Angular", "Irregular", "Crystal-like", "Custom mesh" }, ["no_keyframes"] = true }
        },
        new GArray { "powder_shape_variation", "Shape variation", .25, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_rotation_variation", "Rotation variation", 1.0, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_visual_seed", "Appearance seed", 17, new Settings { ["no_keyframes"] = true } },
        new GArray
        {
            "powder_variants",
            "Geometry variants",
            3,
            new Settings { ["min"] = 1, ["max"] = 8, ["step"] = 1, ["no_keyframes"] = true }
        },
        new GArray
        {
            "powder_render_detail",
            "Geometry detail",
            1,
            new Settings { ["choices"] = new GArray { "Low / distant grains", "Balanced", "Detailed close-up", "Automatic" }, ["no_keyframes"] = true }
        },
        new GArray { "powder_bulk_mode", "Bulk rendering", 0, new Settings
        {
            ["choices"] = new GArray { "Grains", "Continuous surface", "Surface and grains" },
            ["tooltip"] = "Render a density surface from the simulated grains. Large batches retain individual grains.",
            ["no_keyframes"] = true
        } },
        new GArray { "powder_bulk_reach", "Surface smoothing radius", 2.2, new Settings
        {
            ["min"] = 1.2, ["max"] = 3.2, ["step"] = .05,
            ["visible_when"] = new Settings { ["property"] = "powder_bulk_mode", ["values"] = new GArray { 1, 2 } }
        } },
        new GArray { "powder_bulk_level", "Surface density threshold", .3, new Settings
        {
            ["min"] = .05, ["max"] = 1.5, ["step"] = .01,
            ["visible_when"] = new Settings { ["property"] = "powder_bulk_mode", ["values"] = new GArray { 1, 2 } }
        } },
        new GArray { "powder_texture_scale", "Texture scale", Vector2.One, new Settings() },
        new GArray { "powder_texture_offset", "Texture offset", Vector2.Zero, new Settings() },
        new GArray { "powder_texture_rotation", "Texture rotation (°)", 0.0, new Settings() },
        new GArray { "powder_texture_blend", "Texture blend", 1.0, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_texture_tint", "Texture tint", Colors.White, new Settings() },
        new GArray { "powder_detail_intensity", "Procedural mineral detail", .2, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "powder_normal_strength", "Normal strength", .5, new Settings { ["min"] = 0.0, ["max"] = 2.0 } },
        new GArray
        {
            "powder_style",
            "Shading",
            0,
            new Settings { ["choices"] = new GArray { "Lit / realistic", "Flat / stylized" }, ["no_keyframes"] = true }
        }
    };

    public static string preset_name(int index) => Names[index].AsString();

    public static Godot.Collections.Array<ActorProperty> fields() => new(Operations.fields());

    public static ActorObjectDefinition definition() => (ActorObjectDefinition)Operations.definition();

    public static ActorObjectData preset(int index) => (ActorObjectData)Operations.preset(index);

    public static Settings appearance(Settings values) => Operations.appearance(values);

    public static ActorObjectData capture(ActorData actor) => (ActorObjectData)Operations.capture(actor);

    public static void apply(RefCounted model, GArray actors, ActorObjectReference? reference, int mode) => Operations.apply(model, actors, reference, mode);
    public static void apply(RefCounted model, GArray actors, ActorObjectReference? reference) => apply(model, actors, reference, 0);

    public static void link(RefCounted model, GArray actors, bool enabled) => Operations.link(model, actors, enabled);

    public static bool physical_path(string[] path) => Operations.physical_path(path);
}
