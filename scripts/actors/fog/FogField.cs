using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogField : RefCounted
{
    private static readonly FogFieldOperations Operations = new();
    public const int MAX_CACHE = 32;
    public const int PAINT_SIZE = 32;
    internal static readonly GArray FIELD_ROWS = new GArray
    {
        new GArray { "enabled", "Enabled", true, new Settings() },
        new GArray
        {
            "mode",
            "Field",
            0,
            new Settings { ["choices"] = new GArray
            {
                "Uniform",
                "Height",
                "Radial",
                "Directional",
                "3D noise",
                "Painted / volume texture",
                "Shape mask / composite",
                "Closed mesh mask"
            } }
        },
        new GArray
        {
            "combine",
            "Combination",
            1,
            new Settings { ["choices"] = new GArray { "Add", "Multiply", "Maximum", "Minimum", "Subtract", "Replace" } }
        },
        new GArray { "target", "Affect", 0, new Settings { ["choices"] = new GArray { "Density", "Color tint", "Emission" } } },
        new GArray { "color", "Tint", Colors.White, new Settings() },
        new GArray { "strength", "Strength", 1.0, new Settings { ["min"] = 0.0, ["max"] = 8.0 } },
        new GArray { "value", "Uniform value", 1.0, new Settings { ["min"] = 0.0, ["max"] = 16.0 } },
        new GArray { "direction", "Direction", Vector3.Up, new Settings() },
        new GArray { "start", "Start", 0.0, new Settings() },
        new GArray { "end", "End", 1.0, new Settings() },
        new GArray { "falloff", "Falloff", 1.0, new Settings { ["min"] = .01, ["max"] = 16.0 } },
        new GArray { "invert", "Invert", false, new Settings() },
        new GArray { "world_space", "World coordinates", false, new Settings() },
        new GArray { "scale", "Scale", Vector3.One, new Settings() },
        new GArray { "offset", "Offset", Vector3.Zero, new Settings() },
        new GArray
        {
            "shape",
            "Mask shape",
            0,
            new Settings { ["choices"] = new GArray { "Box", "Sphere", "Ellipsoid", "Cylinder", "Cone", "Capsule" } }
        },
        new GArray { "shape_size", "Mask size", Vector3.One, new Settings { ["min"] = .001 } },
        new GArray { "shape_rotation", "Mask rotation (°)", Vector3.Zero, new Settings() },
        new GArray { "shape_edge", "Mask edge softness", .05, new Settings { ["min"] = .0001, ["max"] = 1.0 } },
        new GArray
        {
            "noise_type",
            "Noise",
            0,
            new Settings { ["choices"] = new GArray { "Smooth simplex", "Perlin", "Fractal", "Ridged", "Cellular", "Domain warped" } }
        },
        new GArray { "seed", "Seed", 1, new Settings() },
        new GArray { "frequency", "Frequency", 3.0, new Settings { ["min"] = .01, ["max"] = 64.0 } },
        new GArray { "octaves", "Octaves", 3, new Settings { ["min"] = 1, ["max"] = 8 } },
        new GArray { "lacunarity", "Lacunarity", 2.0, new Settings { ["min"] = 1.0, ["max"] = 4.0 } },
        new GArray { "gain", "Gain", .5, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "contrast", "Contrast", 1.0, new Settings { ["min"] = .01, ["max"] = 16.0 } },
        new GArray { "threshold", "Threshold", 0.0, new Settings { ["min"] = 0.0, ["max"] = .99 } },
        new GArray
        {
            "resolution",
            "Volume quality",
            1,
            new Settings { ["choices"] = new GArray { "Low · 16³", "Balanced · 32³", "High · 64³", "Custom" } }
        },
        new GArray
        {
            "custom_resolution",
            "Custom volume resolution",
            32,
            new Settings { ["min"] = 8, ["max"] = 64, ["visible_when"] = new Settings { ["property"] = "resolution", ["values"] = new GArray { 3 } } }
        }
    };
    internal static readonly GArray PAINT_ROWS = new GArray
    {
        new GArray { "brush_radius", "Paint radius (voxels)", 3.0, new Settings { ["min"] = .5, ["max"] = 16.0 } },
        new GArray { "brush_strength", "Paint strength", .5, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "brush_target", "Target density", 1.0, new Settings { ["min"] = 0.0, ["max"] = 1.0, ["visible_when"] = new Settings { ["property"] = "brush_tool", ["values"] = new GArray { 2 } } } },
        new GArray { "brush_spacing", "Brush spacing", .25, new Settings { ["min"] = .05, ["max"] = 1.0 } },
        new GArray { "brush_falloff", "Paint falloff", 1.0, new Settings { ["min"] = 0.0, ["max"] = 4.0 } },
        new GArray
        {
            "brush_tool",
            "Paint operation",
            0,
            new Settings { ["choices"] = new GArray { "Add", "Subtract", "Set", "Smooth", "Reset" } }
        },
        new GArray { "paint_plane", "Editing plane", 0, new Settings { ["choices"] = new GArray { "View", "X", "Y", "Z", "Scene surface", "3D cursor" } } },
        new GArray { "paint_depth", "Plane depth", .5, new Settings { ["min"] = 0.0, ["max"] = 1.0 } },
        new GArray { "paint_cursor", "3D cursor (volume coordinates)", Vector3.One * .5f, new Settings { ["min"] = 0.0, ["max"] = 1.0, ["visible_when"] = new Settings { ["property"] = "paint_plane", ["values"] = new GArray { 5 } } } },
        new GArray { "symmetry_x", "Mirror X", false, new Settings() },
        new GArray { "symmetry_y", "Mirror Y", false, new Settings() },
        new GArray { "symmetry_z", "Mirror Z", false, new Settings() }
    };
    internal static Settings textures { get; set; } = new();
    internal static Settings texture_images { get; set; } = new();
    internal static long builds { get; set; } = 0;

    public static ActorObjectDefinition definition() => (ActorObjectDefinition)Operations.definition();

    public static FastNoiseLite noise_for(Settings v) => Operations.noise_for(v);

    public static Texture3D? texture(Settings v, bool as_mask) => Operations.texture(v, as_mask);
    public static Texture3D? texture(Settings v) => texture(v, false);

    public static Settings prepare_cpu(Settings v, int depth) => Operations.prepare_cpu(v, depth);
    public static Settings prepare_cpu(Settings v) => prepare_cpu(v, 0);

    public static double sample_volume(Godot.Collections.Array<Image> images, Vector3 point, bool repeat) => Operations.sample_volume(images, point, repeat);
    public static double sample_volume(Godot.Collections.Array<Image> images, Vector3 point) => sample_volume(images, point, true);

    public static double sample_prepared(Settings source, Vector3 unit, Vector3 world) => Operations.sample_prepared(source, unit, world);

    public static long mask_signature(Settings v) => Operations.mask_signature(v);

    public static double sample_mask(Settings v, Vector3 point, FastNoiseLite noise, Settings paint, int size, Settings cloud) => Operations.sample_mask(v, point, noise, paint, size, cloud);
    public static double sample_mask(Settings v, Vector3 point, FastNoiseLite noise, Settings paint, int size) => sample_mask(v, point, noise, paint, size, new Settings());

    public static double shape_distance(Vector3 p, Vector3 dimensions, int shape) => Operations.shape_distance(p, dimensions, shape);

    public static Settings paint_dab(Settings source, Vector3I center, double radius, double strength, double falloff, int mode) => Operations.paint_dab(source, center, radius, strength, falloff, mode);

    public static double combine(double a, double b, int mode, double strength) => Operations.combine(a, b, mode, strength);

    public static long build_count() => builds;
}
