using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTerrainBiomes : Resource
{
    private static readonly TerrainBiomeOperations Operations = new();
    internal static readonly GArray Names = new GArray
    {
        "Grassland",
        "Forest",
        "Desert",
        "Tropical",
        "Jungle",
        "Savanna",
        "Swamp",
        "Snow / tundra",
        "Alpine",
        "Rocky mountains",
        "Badlands",
        "Volcanic",
        "Coastal beach",
        "Rocky coast",
        "Wet sand",
        "Wet rock",
        "Shallow seabed"
    };
    public static GArray names_options() => Names.Duplicate();
    internal static readonly GArray CaveNames = new GArray { "Dry cave", "Damp cave", "Flooded cave", "Cold cave", "Limestone cave", "Volcanic cave" };
    public static GArray cave_names_options() => CaveNames.Duplicate();

    [Export] public GArray definitions { get; set; } = new();
    [Export] public string fallback_id { get; set; } = "grassland";
    [Export] public string cave_fallback_id { get; set; } = "cave_dry";
    [Export] public double sea_temperature { get; set; } = 24.0;
    [Export] public Vector2 latitude_range { get; set; } = new Vector2(-30f, 30f);
    [Export] public double altitude_lapse { get; set; } = .0065;
    [Export] public double base_humidity { get; set; } = .45;
    [Export] public double climate_region_size { get; set; } = 100.0;
    [Export] public Settings paint_masks { get; set; } = new();

    public long landform_signature() => Operations.landform_signature(this);

    public Settings apply_landforms(float[] heights, int n, Vector2 dimensions, long seed, Variant cancel, int geology) => Operations.apply_landforms(this, heights, n, dimensions, seed, WorldGenerationCallbacks.Cancellation(cancel), geology);
    public Settings apply_landforms(float[] heights, int n, Vector2 dimensions, long seed) => apply_landforms(heights, n, dimensions, seed, default, 0);
    public Settings apply_landforms(float[] heights, int n, Vector2 dimensions, long seed, Variant cancel) => apply_landforms(heights, n, dimensions, seed, cancel, 0);

    public long signature() => Operations.signature(this);

    public long climate_signature() => Operations.climate_signature(this);

    public static Settings starter(int index) => Operations.starter(index);

    public static Settings cave_starter(int index) => Operations.cave_starter(index);

    public string[] validate() => Operations.validate(this);

    public Settings generate(Resource terrain, long seed, Variant cancel) => Operations.generate(this, terrain, seed, WorldGenerationCallbacks.Cancellation(cancel));
    public Settings generate(Resource terrain, long seed) => generate(terrain, seed, default);

    public Settings noise_fields(long seed, string domain) => Operations.noise_fields(this, seed, domain);
    public Settings noise_fields(long seed) => noise_fields(seed, "surface");

    public Settings _weights_sample(Vector2 point, double elevation, double slope, double temperature, double humidity, double shore, double roughness, int index, int n, Settings noises, Settings features) => Operations.weights_sample(this, point, elevation, slope, temperature, humidity, shore, roughness, index, n, noises, features);
    public Settings _weights_sample(Vector2 point, double elevation, double slope, double temperature, double humidity, double shore, double roughness, int index, int n, Settings noises) => _weights_sample(point, elevation, slope, temperature, humidity, shore, roughness, index, n, noises, new Settings());

    public void refresh_samples(Resource terrain, GArray indices, Settings noises) => Operations.refresh_samples(this, terrain, indices, noises);

    public bool has_cave_rules() => Operations.has_cave_rules(this);

    public static double _range(double value, Vector2 limits, double transition) => Operations.range(value, limits, transition);

    public static double _mask_at(float[] mask, int x, int z, int n) => Operations.mask_at(mask, x, z, n);

    internal const int FormatVersion = 4;
}
