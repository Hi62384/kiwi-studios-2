using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogActor : RefCounted
{
    private static readonly FogActorOperations Operations = new();
    internal static readonly GArray APPEARANCE_UNIFORMS = new GArray
    {
        new GArray { "render_style", 0 },
        new GArray { "stylization", 1.0 },
        new GArray { "shading_bands", 3 },
        new GArray { "shadow_tint", new Color(.35f, .42f, .55f) },
        new GArray { "highlight", 1.0 },
        new GArray { "cloud_lighting", false },
        new GArray { "cloud_shadow_strength", 1.0 },
        new GArray { "silver_lining", 0.0 }
    };
    internal static readonly GArray MAPPED_UNIFORMS = new GArray
    {
        new GArray { "density_multiplier", "density_multiplier", 1.0 },
        new GArray { "contrast", "contrast", 1.0 },
        new GArray { "density_offset", "offset", 0.0 },
        new GArray { "threshold", "threshold", 0.0 },
        new GArray { "maximum_density", "maximum", 64.0 },
        new GArray { "opacity", "opacity", 1.0 },
        new GArray { "scattering", "scattering", 1.0 },
        new GArray { "absorption", "absorption", 0.0 },
        new GArray { "secondary", "secondary", Colors.White },
        new GArray { "gradient_mode", "gradient", 0 },
        new GArray { "gradient_direction", "direction", Vector3.Up },
        new GArray { "world_mapping", "world_space", false },
        new GArray { "texture_scale", "texture_scale", Vector3.One },
        new GArray { "texture_offset", "texture_offset", Vector3.Zero },
        new GArray { "texture_mapping", "texture_mapping", 0 },
        new GArray { "texture_strength", "texture_strength", 1.0 }
    };

    public static void extend_actor(ActorDefinition d) => Operations.extend_actor(d);

    public static ActorDefinition global_definition(ActorDefinition local) => (ActorDefinition)Operations.global_definition(local);

    public static void apply(Node runtime, Settings values) => Operations.apply(runtime, values);

    public static ActorObjectData? resolve(Variant value) => (ActorObjectData?)Operations.resolve(value);
}
