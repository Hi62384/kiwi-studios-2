using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderBridge : RefCounted
{
    private static readonly PowderBridgeOperations Operations = new();
    public Settings volumes { get; set; } = new();
    public long generation_count { get; set; } = 0;
    public KiwiPowderSolver solver { get; set; } = new();
    public Settings reactions { get; set; } = new();
    internal readonly PowderSurfaceWear SurfaceWear = new();

    public void reset() => Operations.reset(this);

    public static Settings values(KiwiTimelinePhysics controller, string id, double time) => Operations.values(controller, id, time);

    public static Transform3D source(KiwiTimelinePhysics controller, string id, Settings config, double time) => Operations.source(controller, id, config, time);

    public void initialize(KiwiTimelinePhysics controller, string id, Settings state, Settings config, double time) => Operations.initialize(this, controller, id, state, config, time);

    public void step(KiwiTimelinePhysics controller, string id, Settings state, Settings config, double time, double dt) => Operations.step(this, controller, id, state, config, time, dt);

    public void simulate(KiwiTimelinePhysics controller, Settings steps, double time, double dt, Settings old_poses) => Operations.simulate(this, controller, steps, time, dt, old_poses);
    internal void SimulateWithStepConfigs(KiwiTimelinePhysics controller, Settings steps, double time, double dt, Settings oldPoses, Settings stepConfigs) => Operations.simulate(this, controller, steps, time, dt, oldPoses, stepConfigs);
}
