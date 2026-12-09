using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogLighting : RefCounted
{
    private static readonly FogLightingOperations Operations = new();
    internal static readonly GArray LIGHT_ROWS = new GArray
    {
        new GArray { "volumetric_fog_energy", "Volumetric fog energy", 1.0, 0.0, 32.0 },
        new GArray { "shadow_bias", "Shadow bias", .1, 0.0, 16.0 },
        new GArray { "shadow_normal_bias", "Shadow normal bias", 2.0, 0.0, 16.0 },
        new GArray { "shadow_opacity", "Shadow opacity", 1.0, 0.0, 1.0 },
        new GArray { "shadow_blur", "Shadow softness", 1.0, 0.0, 8.0 },
        new GArray { "light_size", "Light source size", 0.0, 0.0, 10.0 },
        new GArray { "attenuation", "Distance attenuation", 1.0, .01, 16.0 },
        new GArray { "spot_attenuation", "Cone attenuation", 1.0, .01, 16.0 }
    };
    internal static readonly GArray ENVIRONMENT_ROWS = new GArray
    {
        new GArray { "volumetric_fog_temporal_reprojection_enabled", "Temporal reprojection", true, new Settings() },
        new GArray
        {
            "volumetric_fog_temporal_reprojection_amount",
            "Temporal history strength",
            .9,
            new Settings { ["min"] = 0.0, ["max"] = .99 }
        },
        new GArray
        {
            "volumetric_fog_ambient_inject",
            "Ambient illumination injection",
            0.0,
            new Settings { ["min"] = 0.0, ["max"] = 16.0 }
        }
    };

    public static void extend_actor(ActorDefinition d) => Operations.extend_actor(d);

    public static void extend_environment(ActorObjectDefinition d) => Operations.extend_environment(d);

    public static void apply_light(Light3D light, Settings v) => Operations.apply_light(light, v);

    public static void apply_geometry(Node runtime, Settings v) => Operations.apply_geometry(runtime, v);

    public static void visit_geometry(Node node, Node owner, int mode) => Operations.visit_geometry(node, owner, mode);
}
