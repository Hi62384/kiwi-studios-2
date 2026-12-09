using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiFluidCompute : RefCounted
{
    private readonly FluidComputeOperations _operations = new();

    public RenderingDevice? device { get; set; }
    public Rid shader { get; set; }
    public Rid pipeline { get; set; }
    public GArray buffers { get; set; } = new();
    public Rid uniforms { get; set; }
    public int capacity { get; set; } = -1;
    public string error { get; set; } = "";

    public KiwiFluidCompute() => _operations.initialize(this);

    public bool available() => _operations.available(this);
    public void dispose() => _operations.dispose(this);
    public void _allocate(int count) => _operations.allocate(this, count);
    public void project(Settings state, Settings settings, Vector3 gravity, double dt) =>
        _operations.project(this, state, settings, gravity, dt);
    internal void Project(Settings state, Settings settings, Vector3 gravity, double dt, float[] active) =>
        _operations.ProjectWithActive(this, state, settings, gravity, dt, active);
}
