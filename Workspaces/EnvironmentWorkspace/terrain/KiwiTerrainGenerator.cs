using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTerrainGenerator : Resource
{
    private static readonly TerrainGenerationOperations Operations = new();
    internal static readonly GArray Profiles = new GArray
    {
        "Flat",
        "Rolling Hills",
        "Mountainous",
        "Island",
        "Archipelago",
        "Desert",
        "Canyon",
        "Plateau",
        "Coastal",
        "Custom"
    };
    public static GArray profiles_options() => Profiles.Duplicate();
    internal static readonly GArray Landforms = new GArray
    {
        "Mountain range",
        "Mountain",
        "Ridge",
        "Valley",
        "Canyon",
        "Cliff",
        "Plateau",
        "Mesa",
        "Hill",
        "Basin",
        "Crater",
        "Dunes"
    };
    public static GArray landforms_options() => Landforms.Duplicate();

    [Export] public int profile { get; set; } = 1;
    [Export(PropertyHint.Enum, "Simplex,Perlin,Ridged,Cellular,Domain warped")] public int noise_type { get; set; } = 0;
    [Export] public int octaves { get; set; } = 4;
    [Export] public double lacunarity { get; set; } = 2.0;
    [Export] public double gain { get; set; } = .5;
    [Export] public double medium_weight { get; set; } = .3;
    [Export] public double fine_weight { get; set; } = .06;
    [Export] public double warp_strength { get; set; } = 0.0;
    [Export] public double sharpness { get; set; } = 2.0;
    [Export] public double direction { get; set; } = 0.0;
    [Export] public double island_radius { get; set; } = .8;
    [Export] public double transition { get; set; } = .25;
    [Export] public GArray layers { get; set; } = new();
    [Export] public float[] foundation_edits { get; set; } = Array.Empty<float>();
    public GArray _noise { get; set; } = new();
    public FastNoiseLite? _warp { get; set; }
    public long _key { get; set; } = 0;

    public string[] validate() => Operations.validate(this);

    public long signature() => Operations.signature(this);

    public void prepare(long seed, double frequency) => Operations.prepare(this, seed, frequency);

    public double value(Vector2 point, Vector2 dimensions, double amplitude, double base_height) => Operations.value(this, point, dimensions, amplitude, base_height);

    public float[] apply_foundations(float[] heights, int resolution, Vector2 dimensions, Variant cancel) => Operations.apply_foundations(this, heights, resolution, dimensions, WorldGenerationCallbacks.Cancellation(cancel));
    public float[] apply_foundations(float[] heights, int resolution, Vector2 dimensions) => apply_foundations(heights, resolution, dimensions, default);

    public static double mask(Vector2 point, Settings settings) => Operations.mask(point, settings);

    public static double _landform(Vector2 point, Settings settings) => Operations.landform(point, settings);

    public static KiwiTerrainGenerator preset(int index) => (KiwiTerrainGenerator)Operations.preset(index);
}
