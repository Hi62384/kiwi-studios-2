using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTerrainHydrology : Resource
{
    private static readonly TerrainHydrologyOperations Operations = new();
    internal static readonly GArray Directions = new GArray
    {
        new Vector2I(-1, 0),
        new Vector2I(1, 0),
        new Vector2I(0, -1),
        new Vector2I(0, 1),
        new Vector2I(1, -1),
        new Vector2I(-1, 1)
    };

    [Export] public bool enabled { get; set; } = true;
    [Export] public bool automatic_rivers { get; set; } = true;
    [Export] public double catchment_threshold { get; set; } = 20.0;
    [Export] public double river_width { get; set; } = 1.0;
    [Export] public double river_depth { get; set; } = 1.0;
    [Export] public double flow_speed { get; set; } = 1.0;
    [Export] public double rainfall { get; set; } = 1.0;
    [Export] public double rainfall_variation { get; set; } = .2;
    [Export] public double minimum_river_slope { get; set; } = .002;
    [Export] public int maximum_rivers { get; set; } = 64;
    [Export] public int mesh_vertex_budget { get; set; } = 500000;
    [Export] public double waterfall_drop { get; set; } = 2.0;
    [Export] public bool automatic_lakes { get; set; } = true;
    [Export] public double lake_minimum_depth { get; set; } = .4;
    [Export] public bool ocean_enabled { get; set; } = false;
    [Export] public double sea_level { get; set; } = 0.0;
    [Export] public double moisture_radius { get; set; } = 8.0;
    [Export] public GArray manual_rivers { get; set; } = new();
    [Export] public GArray manual_lakes { get; set; } = new();
    [Export] public Color water_color { get; set; } = new Color(.12f, .46f, .8f, .9f);
    [Export] public double roughness { get; set; } = .16;
    [Export] public double wave_strength { get; set; } = .03;
    [Export] public double wave_scale { get; set; } = 1.0;
    [Export] public Vector2 wave_direction { get; set; } = new Vector2(.8f, .3f);
    [Export] public string material_asset { get; set; } = "";
    [Export] public bool water_physics { get; set; } = true;
    [Export] public double water_density { get; set; } = 1000.0;
    [Export] public double water_drag { get; set; } = 1.0;
    [Export] public Color foam_color { get; set; } = new Color(.94f, .98f, 1.0f, 1.0f);
    [Export] public double foam_amount { get; set; } = .45;
    [Export] public bool waterfall_spray { get; set; } = true;
    [Export] public int spray_per_fall { get; set; } = 24;
    [Export] public double spray_size { get; set; } = .12;
    [Export] public double spray_lifetime { get; set; } = 1.2;
    public int _n { get; set; } = 0;
    public Vector2 _dimensions { get; set; } = Vector2.One;
    public Vector2 _spacing { get; set; } = Vector2.One;
    public float[] _ground { get; set; } = Array.Empty<float>();
    public Vector3[] _vertices { get; set; } = Array.Empty<Vector3>();
    public Vector3[] _normals { get; set; } = Array.Empty<Vector3>();
    public Vector2[] _uv { get; set; } = Array.Empty<Vector2>();
    public Vector2[] _uv2 { get; set; } = Array.Empty<Vector2>();
    public Color[] _colors { get; set; } = Array.Empty<Color>();
    public int[] _indices { get; set; } = Array.Empty<int>();
    public string _mesh_error { get; set; } = "";

    public long geometry_signature() => Operations.geometry_signature(this);

    public long signature() => Operations.signature(this);

    public string[] validate() => Operations.validate(this);

    public Settings generate(float[] source, int n, Vector2 dimensions, long seed, Variant cancel) => Operations.generate(this, source, n, dimensions, seed, WorldGenerationCallbacks.Cancellation(cancel));
    public Settings generate(float[] source, int n, Vector2 dimensions, long seed) => generate(source, n, dimensions, seed, default);

    public Vector3 _point(int index) => Operations.point(this, index);

    public int _cell(Vector2 point) => Operations.cell(this, point);

    public double _sample(float[] values, Vector2 point) => Operations.sample(this, values, point);

    public Godot.Collections.Array<Settings> _rivers(float[] source, float[] filled, int[] downstream, float[] accumulation, float[] levels, Variant cancel) => new(Operations.rivers(this, source, filled, downstream, accumulation, levels, WorldGenerationCallbacks.Cancellation(cancel)));

    public float[] _distance(byte[] wet, bool to_water, Variant cancel) => Operations.distance(this, wet, to_water, WorldGenerationCallbacks.Cancellation(cancel));

    public void _build_water(GArray paths, float[] ground, float[] levels, byte[] kinds, Variant cancel) => Operations.build_water(this, paths, ground, levels, kinds, WorldGenerationCallbacks.Cancellation(cancel));
}
