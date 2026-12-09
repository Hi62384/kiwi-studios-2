using System;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderSolver : RefCounted
{
    private static readonly PowderSolverOperations Operations = new();

    internal const int MaxPairs = 1000000;
    internal const int MaxBondsPerActor = 65536;
    public Vector3[] positions { get; set; } = System.Array.Empty<Vector3>();
    public Vector3[] previous { get; set; } = System.Array.Empty<Vector3>();
    public Vector3[] velocities { get; set; } = System.Array.Empty<Vector3>();
    public float[] radii { get; set; } = System.Array.Empty<float>();
    public float[] masses { get; set; } = System.Array.Empty<float>();
    public float[] inverse_masses { get; set; } = System.Array.Empty<float>();
    public int[] owners { get; set; } = System.Array.Empty<int>();
    public int[] slots { get; set; } = System.Array.Empty<int>();
    public int[] contacts { get; set; } = System.Array.Empty<int>();
    public GArray batches { get; set; } = new();
    public int[] pairs { get; set; } = System.Array.Empty<int>();
    public float[] lambdas { get; set; } = System.Array.Empty<float>();
    public long checks { get; set; } = 0;
    public long elapsed_usec { get; set; } = 0;
    public string error { get; set; } = "";

    public void solve(GArray input, Variant collide, Variant reaction, Variant prepare) => Operations.solve(this, input, collide, reaction, prepare);
    public void solve(GArray input, Variant collide, Variant reaction) => solve(input, collide, reaction, default);

    internal void Solve(GArray input, PowderSolverOperations.CollisionQuery collide,
        Action<Settings, Vector3, Vector3>? reaction, Action<double>? prepare)
        => Operations.Solve(this, input, collide, reaction, prepare);

    public void _prune_bonds() => Operations.prune_bonds(this);

    public bool _neighbors(double max_radius) => Operations.neighbors(this, max_radius);

    public void _contact(int pair, int iterations, int substeps, bool count_contact) => Operations.contact(this, pair, iterations, substeps, count_contact);

    public void _boundary(int i, Settings hit, double h, Variant reaction, bool count_contact) => Operations.boundary(this, i, hit, h, reaction, count_contact);

    public void _reaction(Variant callback, int i, Settings hit, Vector3 correction, double h) => Operations.reaction(this, callback, i, hit, correction, h);

    public void _velocity_contact(int pair, Vector3[] incoming) => Operations.velocity_contact(this, pair, incoming);
}
