using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogCloudField : RefCounted
{
    private static readonly FogCloudFieldOperations Operations = new();
    internal static readonly GArray FIELD_ROWS = new GArray
    {
        new GArray
        {
            "cloud_type",
            "Formation",
            0,
            new Settings { ["choices"] = new GArray { "Cumulus", "Stratus", "Wispy / cirrus", "Storm", "Ground mist", "Atmospheric haze" } }
        },
        new GArray { "cloud_coverage", "Coverage", .55, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "cloud_size", "Macro scale", 1.0, new Settings { ["min"] = .05, ["max"] = 16.0 } },
        new GArray { "cloud_macro", "Macro irregularity", .65, new Settings { ["min"] = 0.0, ["max"] = 2.0 } },
        new GArray { "cloud_detail", "Billow detail", .35, new Settings { ["min"] = 0.0, ["max"] = 2.0 } },
        new GArray { "cloud_erosion", "Edge erosion", .25, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "cloud_softness", "Silhouette softness", .12, new Settings { ["min"] = .005, ["max"] = .5 } },
        new GArray { "cloud_base", "Base altitude (local fraction)", .1, new Settings { ["min"] = 0.0, ["max"] = .95 } },
        new GArray { "cloud_thickness", "Layer thickness", .8, new Settings { ["min"] = .01, ["max"] = 1.0 } },
        new GArray { "cloud_profile", "Vertical density profile", 1.0, new Settings { ["min"] = .1, ["max"] = 8.0 } },
        new GArray { "cloud_stretch", "Streak direction / scale", new Vector3(5.0f, 1.0f, 1.0f), new Settings() },
        new GArray { "cloud_ground_height", "Ground elevation (world m)", 0.0, new Settings() },
        new GArray
        {
            "cloud_follow_ground",
            "Follow scene collision surfaces",
            false,
            new Settings { ["tooltip"] = "Samples a cached 16² height field from configured timeline colliders. Missing surfaces use Ground elevation." }
        },
        new GArray { "cloud_ground_search", "Surface search range (m)", 1000.0, new Settings { ["min"] = 1.0, ["max"] = 10000.0 } },
        new GArray { "cloud_ground_mask", "Surface collision layer mask", 1, new Settings { ["min"] = 1, ["max"] = 2147483647 } },
        new GArray { "cloud_ground_falloff", "Ground height falloff (m)", 2.0, new Settings { ["min"] = .01, ["max"] = 10000.0 } }
    };

    public static void extend_definition(ActorObjectDefinition d) => Operations.extend_definition(d);

    public static Settings prepare(Settings v) => Operations.prepare(v);

    public static double sample_density(Settings v, Settings noise, Vector3 p, Vector3 world) => Operations.sample_density(v, noise, p, world);
    public static double sample_density(Settings v, Settings noise, Vector3 p) => sample_density(v, noise, p, Vector3.Zero);
}
