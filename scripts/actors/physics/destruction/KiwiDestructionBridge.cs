using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDestructionBridge : RefCounted
{
    private static readonly DestructionBridgeOperations Operations = new();
    public Settings cache { get; set; } = new();
    public Settings nodes { get; set; } = new();
    public Settings collider_keys { get; set; } = new();
    public long builds { get; set; } = 0;
    public long elapsed_usec { get; set; } = 0;
    public Settings interiors { get; set; } = new();
    public Settings sources { get; set; } = new();
    public long cache_bytes { get; set; } = 0;

    public void reset(bool keep_prepared) => Operations.reset(this, keep_prepared);
    public void reset() => reset(false);

    public Settings source(KiwiTimelinePhysics controller, string id, Settings state) => Operations.source(this, controller, id, state);

    public void synchronize(KiwiTimelinePhysics controller, double time) => Operations.synchronize(this, controller, time);

    public Settings prepare(KiwiTimelinePhysics controller, string id, Settings state, Settings values, Settings ops) => Operations.prepare(this, controller, id, state, values, ops);

    public double mass(KiwiTimelinePhysics controller, string id, Settings state, Settings values, double fallback) => Operations.mass(this, controller, id, state, values, fallback);

    public void step(KiwiTimelinePhysics controller, double time, double dt) => Operations.step(this, controller, time, dt);

    public void sync_actor_world(KiwiTimelinePhysics controller, string id, Settings state, double time) => Operations.sync_actor_world(this, controller, id, state, time);

    public void apply(KiwiTimelinePhysics controller, double time) => Operations.apply(this, controller, time);

    public void hide() => Operations.hide(this);

    public static void interpolate(Settings result, Settings left, Settings right, double fraction) => Operations.interpolate(result, left, right, fraction);
}
