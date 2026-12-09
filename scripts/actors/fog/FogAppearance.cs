using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogAppearance : RefCounted
{
    private static readonly FogAppearanceOperations Operations = new();
    internal static readonly GArray PRESETS = new GArray { "Morning Mist", "Dense Fog", "Ground Haze", "Dusty Atmosphere", "Colored Fantasy Fog", "Dark Cave Mist" };
    internal static readonly GArray FIELD_ROWS = new GArray
    {
        new GArray
        {
            "cloud_lod",
            "Distance detail reduction",
            false,
            "Cloud rendering",
            new Settings { ["tooltip"] = "Smoothly blends the authored cloud source toward a cached 16³ rendering field. Simulated concentration retains its physical grid." }
        },
        new GArray
        {
            "cloud_detail_distance",
            "Full detail distance (m)",
            50.0,
            "Cloud rendering",
            new Settings { ["min"] = 1.0, ["max"] = 10000.0 }
        },
        new GArray
        {
            "projected_shadow",
            "Project cloud shadow",
            false,
            "Ground shadow",
            new Settings { ["tooltip"] = "Local decal approximation from integrated density and the real sun. Receives on geometry within the chosen ground elevation/depth; requires Forward+." }
        },
        new GArray { "shadow_ground", "Receiver elevation (world m)", 0.0, "Ground shadow", new Settings() },
        new GArray { "shadow_depth", "Receiver depth (m)", 2.0, "Ground shadow", new Settings { ["min"] = .05, ["max"] = 1000.0 } },
        new GArray
        {
            "shadow_strength",
            "Projected shadow strength",
            .7,
            "Ground shadow",
            new Settings { ["min"] = 0.0, ["max"] = 1.0 }
        },
        new GArray
        {
            "shadow_resolution",
            "Projection quality",
            0,
            "Ground shadow",
            new Settings { ["choices"] = new GArray { "Fast · 16²", "Detailed · 32²", "Fine · 64²" },
                ["tooltip"] = "Higher resolution preserves smaller shadow details but costs more to update." }
        },
        new GArray
        {
            "shadow_samples",
            "Samples along light ray",
            16,
            "Ground shadow",
            new Settings { ["min"] = 4, ["max"] = 64, ["step"] = 1,
                ["tooltip"] = "More samples retain finer fog detail but take longer to update." }
        },
        new GArray
        {
            "shadow_cull_mask",
            "Receiver visual layers",
            1048575,
            "Ground shadow",
            new Settings { ["min"] = 0, ["max"] = 1048575 }
        },
        new GArray
        {
            "shadow_distance",
            "Shadow fade distance (m)",
            100.0,
            "Ground shadow",
            new Settings { ["min"] = 1.0, ["max"] = 10000.0 }
        },
        new GArray
        {
            "render_style",
            "Rendering style",
            0,
            "Cloud rendering",
            new Settings { ["choices"] = new GArray { "Realistic", "Cartoon", "Anime", "Painterly", "Fantasy" } }
        },
        new GArray { "stylization", "Stylization amount", 1.0, "Cloud rendering", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "shading_bands", "Shading bands", 3, "Cloud rendering", new Settings { ["min"] = 2, ["max"] = 8 } },
        new GArray { "shadow_tint", "Shadow palette", new Color(.35f, .42f, .55f), "Cloud rendering", new Settings() },
        new GArray { "highlight", "Highlight strength", 1.0, "Cloud rendering", new Settings { ["min"] = 0.0, ["max"] = 4.0 } },
        new GArray
        {
            "cloud_lighting",
            "Cloud self-shadow approximation",
            false,
            "Cloud rendering",
            new Settings { ["tooltip"] = "Six bounded density samples toward the strongest directional light. An artistic single-light approximation over native volumetric lighting, not full multiple scattering." }
        },
        new GArray
        {
            "cloud_shadow_strength",
            "Internal shadow strength",
            1.0,
            "Cloud rendering",
            new Settings { ["min"] = 0.0, ["max"] = 4.0 }
        },
        new GArray
        {
            "silver_lining",
            "Backlit silver lining",
            0.0,
            "Cloud rendering",
            new Settings { ["min"] = 0.0, ["max"] = 8.0 }
        },
        new GArray { "title", "Name", "Fog Appearance", "Preset", new Settings() },
        new GArray { "color", "Base color", Colors.White, "Color", new Settings() },
        new GArray { "secondary", "Secondary color", new Color(.65f, .8f, 1f), "Color", new Settings() },
        new GArray { "third_color", "Third color", new Color(.7f, .6f, 1f), "Color", new Settings() },
        new GArray { "fourth_color", "Fourth color", Colors.White, "Color", new Settings() },
        new GArray { "gradient_stops", "Color stops", 2, "Color", new Settings { ["min"] = 2, ["max"] = 4 } },
        new GArray { "stop_2", "Second stop position", .33, "Color", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "stop_3", "Third stop position", .66, "Color", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray
        {
            "gradient",
            "Gradient",
            0,
            "Color",
            new Settings { ["choices"] = new GArray { "Solid", "Vertical", "Horizontal", "Radial", "Directional" } }
        },
        new GArray { "direction", "Gradient direction", Vector3.Up, "Color", new Settings() },
        new GArray { "gradient_start", "Gradient start", 0.0, "Color", new Settings() },
        new GArray { "gradient_end", "Gradient end", 1.0, "Color", new Settings() },
        new GArray { "gradient_falloff", "Gradient falloff", 1.0, "Color", new Settings { ["min"] = .01, ["max"] = 16.0 } },
        new GArray { "world_space", "World mapping", false, "Mapping", new Settings() },
        new GArray { "density_multiplier", "Density multiplier", 1.0, "Optical", new Settings { ["min"] = 0.0, ["max"] = 64.0 } },
        new GArray { "contrast", "Density contrast", 1.0, "Optical", new Settings { ["min"] = .01, ["max"] = 16.0 } },
        new GArray { "offset", "Density offset", 0.0, "Optical", new Settings { ["min"] = -16.0, ["max"] = 16.0 } },
        new GArray { "threshold", "Density threshold", 0.0, "Optical", new Settings { ["min"] = 0.0, ["max"] = 16.0 } },
        new GArray { "maximum", "Density maximum", 64.0, "Optical", new Settings { ["min"] = 0.0, ["max"] = 128.0 } },
        new GArray
        {
            "opacity",
            "Opacity / extinction",
            1.0,
            "Optical",
            new Settings { ["min"] = 0.0, ["max"] = 1.0, ["tooltip"] = "Multiplies extinction. Longer paths through fog still attenuate more strongly." }
        },
        new GArray
        {
            "scattering",
            "Scattering albedo",
            1.0,
            "Optical",
            new Settings { ["min"] = 0.0, ["max"] = 1.0, ["tooltip"] = "Fraction of extinguished light scattered; the remainder is absorbed." }
        },
        new GArray
        {
            "absorption",
            "Additional absorption",
            0.0,
            "Optical",
            new Settings { ["min"] = 0.0, ["max"] = 16.0, ["tooltip"] = "Adds extinction while preserving the scattering coefficient." }
        },
        new GArray { "emission", "Emission", Colors.Black, "Optical", new Settings() },
        new GArray { "emission_energy", "Emission energy", 1.0, "Optical", new Settings { ["min"] = 0.0, ["max"] = 64.0 } },
        new GArray { "texture_scale", "Texture scale", Vector3.One, "Mapping", new Settings() },
        new GArray { "texture_offset", "Texture offset", Vector3.Zero, "Mapping", new Settings() },
        new GArray { "texture_rotation", "Texture rotation (°)", Vector3.Zero, "Mapping", new Settings() },
        new GArray
        {
            "texture_mapping",
            "2D mapping",
            0,
            "Mapping",
            new Settings { ["choices"] = new GArray { "Planar XY", "Triplanar" } }
        },
        new GArray { "texture_strength", "Texture strength", 1.0, "Mapping", new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "texture_contrast", "Texture contrast", 1.0, "Mapping", new Settings { ["min"] = .01, ["max"] = 16.0 } },
        new GArray { "texture_tiling", "Tile textures", true, "Mapping", new Settings() }
    };

    public static ActorObjectDefinition definition() => (ActorObjectDefinition)Operations.definition();

    public static ActorObjectData preset(int index) => (ActorObjectData)Operations.preset(index);

    public static double optical_density(double field, Settings values) => Operations.optical_density(field, values);
}
