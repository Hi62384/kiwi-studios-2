using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDebris : RefCounted
{
    private static readonly DebrisDefinitionOperations Operations = new();

    internal static readonly GArray Visual = new GArray
    {
        "debris_vfx_enabled",
        "debris_intensity",
        "debris_particles",
        "debris_dust",
        "debris_chips",
        "debris_sparks",
        "debris_lifetime",
        "debris_vfx_preset",
        "debris_vfx_mode",
        "debris_copy"
    };

    internal static readonly GArray FieldRows = new GArray
    {
        new GArray { "debris_enabled", "Physical debris", true, new Settings() },
        new GArray { "debris_collision", "Fragment collisions", true, new Settings() },
        new GArray { "debris_budget", "Fragment budget", 96, new Settings { ["min"] = 2, ["max"] = 256, ["step"] = 1 } },
        new GArray { "debris_impulse", "Fracture impulse multiplier", 1.0, new Settings { ["min"] = 0.0, ["max"] = 10.0 } },
        new GArray { "debris_secondary", "Secondary fragmentation", false, new Settings() },
        new GArray
        {
            "debris_min_size",
            "Minimum secondary piece size (m)",
            .08,
            new Settings { ["min"] = .005, ["max"] = 5.0, ["advanced"] = true }
        },
        new GArray
        {
            "debris_secondary_energy",
            "Secondary impact threshold (J)",
            10.0,
            new Settings { ["min"] = .01, ["max"] = 100000.0, ["advanced"] = true }
        },
        new GArray
        {
            "debris_depth",
            "Maximum secondary depth",
            2,
            new Settings { ["min"] = 0, ["max"] = 4, ["step"] = 1, ["advanced"] = true }
        },
        new GArray
        {
            "debris_small_size",
            "Small-debris sphere proxy below (m)",
            .08,
            new Settings { ["min"] = .005, ["max"] = 1.0, ["advanced"] = true }
        },
        new GArray { "debris_deformables", "Collide with cloth, soft bodies and ropes", true, new Settings { ["advanced"] = true } },
        new GArray { "debris_characters", "Collide with animated bone proxies", true, new Settings { ["advanced"] = true } },
        new GArray { "debris_sleep", "Sleep settled fragments", true, new Settings { ["advanced"] = true } },
        new GArray
        {
            "debris_use_material_contacts",
            "Use material friction / restitution",
            true,
            new Settings { ["advanced"] = true }
        },
        new GArray { "debris_vfx_enabled", "Automatic destruction effects", true, new Settings() },
        new GArray { "debris_intensity", "Effect intensity", 1.0, new Settings { ["min"] = 0.0, ["max"] = 10.0 } },
        new GArray { "debris_particles", "Particles per event", 48, new Settings { ["min"] = 0, ["max"] = 512, ["step"] = 1 } },
        new GArray { "debris_dust", "Dust multiplier", 1.0, new Settings { ["min"] = 0.0, ["max"] = 5.0, ["advanced"] = true } },
        new GArray
        {
            "debris_chips",
            "Chips / sparks multiplier",
            1.0,
            new Settings { ["min"] = 0.0, ["max"] = 5.0, ["advanced"] = true }
        },
        new GArray { "debris_lifetime", "Effect lifetime (s)", 2.0, new Settings { ["min"] = .05, ["max"] = 10.0 } },
        new GArray
        {
            "debris_vfx_mode",
            "Custom effect mode",
            0,
            new Settings { ["choices"] = new GArray { "Replace automatic", "Augment automatic" } }
        },
        new GArray { "debris_copy", "Copy evaluated debris", 0, new Settings { ["debris_copy"] = true, ["no_keyframes"] = true } }
    };

    internal static readonly GArray PresetRows = new GArray
    {
        new GArray { "name", "Name", "Custom effect", new Settings() },
        new GArray
        {
            "style",
            "Particle style",
            0,
            new Settings { ["choices"] = new GArray { "Dust cloud", "Reflective chips", "Splinters", "Sparks" } }
        },
        new GArray { "color", "Color", new Color(.7f, .65f, .5f, .6f), new Settings() },
        new GArray { "amount", "Amount multiplier", 1.0, new Settings { ["min"] = 0.0, ["max"] = 5.0 } },
        new GArray { "particle_size", "Particle size (m)", .08, new Settings { ["min"] = .001, ["max"] = 2.0 } },
        new GArray { "velocity", "Initial speed", 2.0, new Settings { ["min"] = 0.0, ["max"] = 50.0 } },
        new GArray { "gravity", "Gravity", new Vector3(0f, -2f, 0f), new Settings() },
        new GArray { "lifetime", "Lifetime multiplier", 1.0, new Settings { ["min"] = .1, ["max"] = 5.0 } }
    };

    public static void extend_actor(ActorDefinition d) => Operations.extend_actor(d);

    public static ActorObjectDefinition preset_definition() => (ActorObjectDefinition)Operations.preset_definition();

    public static void copy_fragments(ActorTimelineEditor editor, ActorData actor) => Operations.copy_fragments(editor, actor);
}
