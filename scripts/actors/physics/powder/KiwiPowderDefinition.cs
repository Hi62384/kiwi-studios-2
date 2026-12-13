using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderDefinition : RefCounted
{
    private static readonly PowderDefinitionOperations Operations = new();
    private static readonly DestructionDefinitionOperations DefinitionProperties = new();

    internal static readonly GArray PropertyRows = new GArray
    {
        new GArray { "position", "Position", Vector3.Zero, "Transform" },
        new GArray { "rotation", "Rotation", Vector3.Zero, "Transform" },
        new GArray { "scale", "Scale", Vector3.One, "Transform" },
        new GArray
        {
            "physics",
            "Physics",
            new Settings { ["enabled"] = true, ["type"] = 7, ["inherit_velocity"] = false },
            "Powder",
            new Settings { ["inspector_hidden"] = true },
            false
        },
        new GArray { "powder_enabled", "Enabled", true, "Powder", new Settings { ["refresh_inspector"] = true } },
        new GArray
        {
            "powder_source_mode",
            "Source mode",
            0,
            "Powder",
            new Settings { ["choices"] = new GArray { "Finite volume", "Emitter", "Volume + emitter" }, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "powder_spacing",
            "Grain spacing (m)",
            .16,
            "Powder",
            new Settings { ["min"] = .01, ["max"] = 5.0, ["step"] = .01 }
        },
        new GArray
        {
            "powder_simulate",
            "Simulate grains",
            true,
            "Powder",
            new Settings { ["tooltip"] = "Off previews source creation only. On enables contact-based granular physics." }
        },
        new GArray { "powder_jitter", "Packing jitter", .06, "Powder", new Settings { ["min"] = 0.0, ["max"] = .2, ["step"] = .01 } },
        new GArray
        {
            "powder_seed",
            "Random seed",
            1,
            "Powder",
            new Settings { ["min"] = 0, ["max"] = 2147483647, ["step"] = 1 },
            false
        },
        new GArray
        {
            "powder_shape",
            "Volume shape",
            0,
            "Source",
            new Settings { ["choices"] = new GArray { "Box", "Sphere / ellipsoid", "Cylinder", "Closed mesh actor" }, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 0, 2 } }, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "powder_dimensions",
            "Dimensions (m)",
            Vector3.One,
            "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 0, 2 } } }
        },
        new GArray
        {
            "powder_mesh_actor",
            "Closed mesh actor",
            "",
            "Source",
            new Settings { ["actor_reference"] = true, ["visible_when"] = new Settings { ["property"] = "powder_shape", ["values"] = new GArray { 3 } } },
            false
        },
        new GArray
        {
            "powder_emit_shape",
            "Emitter shape",
            1,
            "Source",
            new Settings { ["choices"] = new GArray { "Point", "Disk", "Box", "Sphere" }, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } }, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "powder_emit_rate",
            "Grains / source second",
            40.0,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 10000.0, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_weather_emission",
            "Weather-driven emission",
            0,
            "Source",
            new Settings { ["choices"] = new GArray { "Independent", "Rain", "Snow", "Hail", "Dust" }, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } },
                ["tooltip"] = "Multiplies the authored emission rate by the local scene weather and shelter coverage. Independent preserves the original source." }
        },
        new GArray
        {
            "powder_emit_start",
            "Emission start (s)",
            0.0,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 86400.0, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_emit_end",
            "Emission end (-1 = ongoing)",
            -1.0,
            "Source",
            new Settings { ["min"] = -1.0, ["max"] = 86400.0, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_continuous",
            "Continuous supply",
            true,
            "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } }, ["refresh_inspector"] = true }
        },
        new GArray
        {
            "powder_supply",
            "Maximum emitted grains",
            500,
            "Source",
            new Settings { ["min"] = 0, ["max"] = 1000000, ["step"] = 1, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_emit_radius",
            "Emitter radius (m)",
            .25,
            "Source",
            new Settings { ["min"] = .001, ["max"] = 100.0, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_emit_dimensions",
            "Emitter dimensions (m)",
            new Vector3(.5f, .5f, .5f),
            "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_emit_direction",
            "Direction",
            Vector3.Down,
            "Source",
            new Settings { ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_emit_speed",
            "Speed (m/s)",
            1.0,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 1000.0, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray { "powder_emit_velocity", "Initial velocity (m/s)", Vector3.Zero, "Source" },
        new GArray
        {
            "powder_spread",
            "Direction spread",
            .08,
            "Source",
            new Settings { ["min"] = 0.0, ["max"] = 1.0, ["visible_when"] = new Settings { ["property"] = "powder_source_mode", ["values"] = new GArray { 1, 2 } } }
        },
        new GArray
        {
            "powder_radius",
            "Grain radius (m)",
            .055,
            "Physical Properties",
            new Settings { ["min"] = .001, ["max"] = 2.0, ["step"] = .001, ["tooltip"] = "Physical sphere radius, used by collisions, mass and rendering. Source spacing must fit the largest grain." },
            false
        },
        new GArray
        {
            "powder_density",
            "Density (kg/m³)",
            1600.0,
            "Physical Properties",
            new Settings { ["min"] = 1.0, ["max"] = 30000.0, ["step"] = 1.0, ["tooltip"] = "Mass = density × spherical grain volume. Does not change gravity in vacuum." }
        },
        new GArray
        {
            "powder_friction",
            "Friction",
            .6,
            "Physical Properties",
            new Settings { ["min"] = 0.0, ["max"] = 2.0, ["tooltip"] = "Base contact friction in Simple mode; combined geometrically with the other surface." }
        },
        new GArray
        {
            "powder_cohesion",
            "Cohesion (N/contact)",
            0.0,
            "Physical Properties",
            new Settings { ["min"] = 0.0, ["max"] = 10.0, ["step"] = .001, ["tooltip"] = "Maximum tensile force of breakable grain bonds, not velocity damping." }
        },
        new GArray
        {
            "powder_flowability",
            "Flowability",
            .5,
            "Physical Properties",
            new Settings { ["min"] = 0.0, ["max"] = 1.0, ["tooltip"] = "Simple mode: more flow lowers derived static/dynamic friction and rolling resistance. Your base friction and cohesion are never overwritten." }
        },
        new GArray
        {
            "powder_restitution",
            "Bounciness",
            .05,
            "Physical Properties",
            new Settings { ["min"] = 0.0, ["max"] = 1.0, ["tooltip"] = "Fraction of normal impact speed recovered on rebound." }
        },
        new GArray
        {
            "powder_damping",
            "Damping (1/s)",
            .08,
            "Physical Properties",
            new Settings { ["min"] = 0.0, ["max"] = 20.0, ["tooltip"] = "Exponential free-motion energy loss; contact friction separately stabilizes piles." }
        },
        new GArray
        {
            "powder_compaction",
            "Compaction resistance",
            .98,
            "Physical Properties",
            new Settings { ["min"] = .05, ["max"] = 1.0, ["tooltip"] = "Contact stiffness under confinement. Grains rearrange; their radii never shrink." }
        },
        new GArray
        {
            "powder_wind",
            "Wind influence",
            1.0,
            "Physical Properties",
            new Settings { ["min"] = 0.0, ["max"] = 20.0, ["tooltip"] = "Aerodynamic drag uses the shared Physics wind velocity, grain area and mass. Sheltered grains receive less wind." }
        },
        new GArray
        {
            "powder_advanced_material",
            "Advanced contact coefficients",
            false,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["refresh_inspector"] = true, ["tooltip"] = "Use explicit static/dynamic friction and rolling resistance instead of Simple friction/flowability." },
            false
        },
        new GArray
        {
            "powder_static_friction",
            "Static friction",
            .66,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 3.0, ["visible_when"] = new Settings { ["property"] = "powder_advanced_material", ["values"] = new GArray { true } }, ["tooltip"] = "Tangential motion below this contact limit is cancelled." }
        },
        new GArray
        {
            "powder_dynamic_friction",
            "Dynamic friction",
            .495,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 3.0, ["visible_when"] = new Settings { ["property"] = "powder_advanced_material", ["values"] = new GArray { true } }, ["tooltip"] = "Sliding friction; solver clamps this to static friction." }
        },
        new GArray
        {
            "powder_rolling",
            "Rolling / angular-grain resistance",
            .06,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 1.0, ["visible_when"] = new Settings { ["property"] = "powder_advanced_material", ["values"] = new GArray { true } }, ["tooltip"] = "Resists rolling during contact. With grain rotation enabled, it also slows angular motion." }
        },
        new GArray
        {
            PowderAngularMotion.Enabled,
            "Simulate grain rotation",
            false,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["tooltip"] = "Track spin and roll spherical grains. Elongated grains always rotate." }
        },
        new GArray
        {
            PowderGrainContactShape.AspectProperty,
            "Grain elongation",
            1.0,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 1.0, ["max"] = 3.0, ["tooltip"] = "1 uses spheres. Higher values use capsules with the same diameter and greater length." }
        },
        new GArray
        {
            "powder_size_variation",
            "Radius variation",
            0.0,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = .5, ["tooltip"] = "Seeded radius variation, ± fraction of the average. Structural: regenerates source." },
            false
        },
        new GArray
        {
            "powder_gravity",
            "Gravity influence",
            1.0,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 10.0, ["tooltip"] = "Multiplier on the shared timeline Physics gravity." }
        },
        new GArray
        {
            "powder_bond_range",
            "Bond breaking strain",
            .5,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = .05, ["max"] = 2.0, ["tooltip"] = "A cohesive connection breaks when stretched beyond this fraction of contact distance." }
        },
        new GArray
        {
            "powder_contact_damping",
            "Contact damping",
            .2,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 1.0, ["tooltip"] = "Removes relative closing speed at grain contacts." }
        },
        new GArray
        {
            "powder_air_drag",
            "Aerodynamic drag coefficient",
            .47,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 5.0, ["tooltip"] = "Air resistance coefficient used with grain cross-sectional area." }
        },
        new GArray
        {
            "powder_turbulence",
            "Wind turbulence (m/s)",
            0.0,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 20.0, ["tooltip"] = "Deterministic time-varying airflow, driven by stable grain identity." }
        },
        new GArray
        {
            "powder_fluid",
            "Fluid interaction strength",
            1.0,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 0.0, ["max"] = 2.0, ["tooltip"] = "Drag, buoyancy and two-way contact exchange with existing Fluid particles." }
        },
        new GArray
        {
            "powder_quality",
            "Solver quality",
            1,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["choices"] = new GArray { "Fast", "Balanced", "High" } }
        },
        new GArray
        {
            "powder_substeps",
            "Base substeps",
            2,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 1, ["max"] = 12, ["step"] = 1 },
            false
        },
        new GArray
        {
            "powder_iterations",
            "Base contact iterations",
            6,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = 2, ["max"] = 16, ["step"] = 1 },
            false
        },
        new GArray
        {
            "powder_max_speed",
            "Safety speed limit (m/s)",
            20.0,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = .1, ["max"] = 100.0 }
        },
        new GArray
        {
            "powder_sleep_speed",
            "Rest speed threshold (m/s)",
            .025,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = .001, ["max"] = .2 }
        },
        new GArray
        {
            "powder_sleep_delay",
            "Rest delay (s)",
            .4,
            "Physical Properties",
            new Settings { ["advanced"] = true, ["min"] = .05, ["max"] = 5.0 }
        },
        new GArray
        {
            "powder_characters",
            "Bone collision proxies",
            true,
            "Physical Properties",
            new Settings { ["advanced"] = true },
            false
        },
        new GArray
        {
            "powder_deformables",
            "Soft / cloth / rope point proxies",
            true,
            "Physical Properties",
            new Settings { ["advanced"] = true },
            false
        }
    };

    internal static readonly GArray MaterialRows = new GArray
    {
        new GArray { "powder_preset", "Material presets", 0, "Appearance", new Settings { ["powder_presets"] = true }, false },
        new GArray { "powder_material", "Reusable powder material", default(Variant), "Appearance", new Settings(), false },
        new GArray
        {
            "powder_link_appearance",
            "Use material appearance",
            false,
            "Appearance",
            new Settings { ["refresh_inspector"] = true, ["tooltip"] = "Linked appearance edits affect actors using the same saved resource. Physics defaults are adopted only by Apply Physics; the actor's physical controls remain authoritative." },
            false
        }
    };

    internal static readonly GArray PreviewRows = new GArray
    {
        new GArray
        {
            "powder_budget",
            "Maximum grains",
            4096,
            "Preview",
            new Settings { ["min"] = 1, ["max"] = 65536, ["step"] = 1 },
            false
        },
        new GArray { "powder_show_source", "Show source guides when selected", true, "Preview", new Settings(), false }
    };

    public static ActorDefinition create() => (ActorDefinition)Operations.create(PropertyRows, MaterialRows, PreviewRows);

    public static void add(ActorDefinition d, string key, string title, Variant value, string group, Settings hints, bool keyed) => DefinitionProperties.add(d, key, title, value, group, hints, keyed);
    public static void add(ActorDefinition d, string key, string title, Variant value, string group) => add(d, key, title, value, group, new Settings(), true);
    public static void add(ActorDefinition d, string key, string title, Variant value, string group, Settings hints) => add(d, key, title, value, group, hints, true);
}
