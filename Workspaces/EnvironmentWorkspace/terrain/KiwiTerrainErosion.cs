using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTerrainErosion : Resource
{
    private static readonly TerrainErosionOperations Operations = new();
    private static readonly EnvironmentDataHash Hash = new();
    internal static readonly GArray Directions = new GArray { new Vector2I(-1, 0), new Vector2I(1, 0), new Vector2I(0, -1), new Vector2I(0, 1) };

    [Export] public string operation_id { get; set; } = ActorData.new_id();
    [Export] public bool enabled { get; set; } = true;
    [Export] public bool include_sculpt { get; set; }
    [Export(PropertyHint.Enum, "Hydraulic,Thermal")] public int mode { get; set; } = 0;
    [Export] public int iterations { get; set; } = 40;
    [Export] public double rainfall { get; set; } = .02;
    [Export] public double initial_water { get; set; }
    [Export] public double strength { get; set; } = .25;
    [Export] public double sediment_capacity { get; set; } = 4.0;
    [Export] public double deposition_rate { get; set; } = .25;
    [Export] public double evaporation { get; set; } = .08;
    [Export] public double flow_rate { get; set; } = .5;
    [Export] public bool flow_distance_weighted { get; set; }
    [Export] public bool flow_diagonal { get; set; }
    [Export] public double minimum_slope { get; set; } = .01;
    [Export] public double talus_angle { get; set; } = 35.0;
    [Export] public double mobility { get; set; } = .5;
    [Export] public bool thermal_diagonal { get; set; }
    [Export] public long seed { get; set; } = 1;
    [Export] public Settings mask { get; set; } = new();

    public long signature() => Hash.value(new GArray { operation_id, enabled, include_sculpt, mode, iterations, rainfall, initial_water, strength, sediment_capacity, deposition_rate, evaporation, flow_rate, flow_distance_weighted, flow_diagonal, minimum_slope, talus_angle, mobility, thermal_diagonal, seed, mask });

    public static bool _cancel_requested(Settings state) => WorldGenerationCallbacks.Cancelled(state);

    public Settings apply(float[] source, int n, Vector2 dimensions, Variant cancel) => Operations.apply(this, source, n, dimensions, WorldGenerationCallbacks.Cancellation(cancel));
    public Settings apply(float[] source, int n, Vector2 dimensions) => apply(source, n, dimensions, default);
}
