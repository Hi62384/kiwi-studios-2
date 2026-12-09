using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDebrisBridge : RefCounted
{
    private static readonly DebrisBridgeOperations Operations = new();
    public Settings bodies { get; set; } = new();
    public Settings renderers { get; set; } = new();
    public Settings meshes { get; set; } = new();
    public long elapsed_usec { get; set; } = 0;

    public void reset() => Operations.reset(this);

    public void refresh(KiwiTimelinePhysics controller, double time) => Operations.refresh(this, controller, time);

    public Settings lookup(KiwiTimelinePhysics controller, string id) => Operations.lookup(this, controller, id);

    public Settings settings(KiwiTimelinePhysics controller, string id, double time) => Operations.settings(this, controller, id, time);

    public void emit(KiwiTimelinePhysics controller, string owner, string source, string kind, double time, Vector3 point, Vector3 normal, Vector3 velocity, double energy) => Operations.emit(this, controller, owner, source, kind, time, point, normal, velocity, energy);

    public void step(KiwiTimelinePhysics controller, double time, double dt) => Operations.step(this, controller, time, dt);

    public GArray secondary(KiwiTimelinePhysics controller, Settings entry, Settings parent, Settings hit, double energy, double time) => Operations.secondary(this, controller, entry, parent, hit, energy, time);
}
