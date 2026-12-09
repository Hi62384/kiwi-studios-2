using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogTransportSolver : RefCounted
{
    private static readonly FogTransportOperations Operations = new();
    public const int MAX_RESOLUTION = 32;
    internal static Settings grids { get; set; } = new();

    public static Settings grid(int n) => Operations.grid(n);

    public static Settings initialize(int n, Vector3 size, float[] density) => Operations.initialize(n, size, density);
    public static Settings initialize(int n, Vector3 size) => initialize(n, size, System.Array.Empty<float>());

    public static double total_mass(Settings state) => Operations.total_mass(state);

    public static void set_obstacles(Settings state, byte[] solid, Vector3[] boundary_velocity) => Operations.set_obstacles(state, solid, boundary_velocity);

    public static void inject(Settings state, int[] cells, float[] weights, double mass, Vector3 velocity) => Operations.inject(state, cells, weights, mass, velocity);

    public static Vector3 velocity_sample(Vector3[] velocities, byte[] solid, Vector3 point, Vector3 size, int n) => Operations.velocity_sample(velocities, solid, point, size, n);

    public static Vector3 field_acceleration(GArray fields, Vector3 point, double time) => Operations.field_acceleration(fields, point, time);

    public static void step(Settings state, Settings config, double dt) => Operations.step(state, config, dt);

    public static void substep_state(Settings state, Settings config, double dt) => Operations.substep_state(state, config, dt);

    public static Vector3[] project(Vector3[] v, byte[] solid, Vector3[] boundary, int[] neighbors, Vector3 h, double dt, int iterations, bool closed, Settings state) => Operations.project(v, solid, boundary, neighbors, h, dt, iterations, closed, state);
}
