using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiStructureBridge : RefCounted
{
    private static readonly StructureBridgeOperations Operations = new();
    public Settings nodes { get; set; } = new();
    public GArray edges { get; set; } = new();
    public Settings islands { get; set; } = new();
    public long graph_key { get; set; } = 0;
    public long graph_builds { get; set; } = 0;
    public long elapsed_usec { get; set; } = 0;
    public bool enabled { get; set; } = false;
    public Settings excluded { get; set; } = new();
    public double excluded_time { get; set; } = double.NaN;

    public void reset() => Operations.reset(this);

    public Godot.Collections.Array<string> exclusions(KiwiTimelinePhysics controller, string id, double time) => new(Operations.exclusions(this, controller, id, time));

    public void add_node(KiwiTimelinePhysics controller, string id, string owner, Settings state, Settings config, int role, Aabb bounds, double mass, bool locked) => Operations.add_node(this, controller, id, owner, state, config, role, bounds, mass, locked);
    public void add_node(KiwiTimelinePhysics controller, string id, string owner, Settings state, Settings config, int role, Aabb bounds, double mass) => add_node(controller, id, owner, state, config, role, bounds, mass, false);

    public Settings endpoint(string owner, Vector3 local) => Operations.endpoint(this, owner, local);

    public void step(KiwiTimelinePhysics controller, double time, double dt) => Operations.step(this, controller, time, dt);

    public void rotate(Settings node, Vector3 delta) => Operations.rotate(node, delta);

    public void solve(Settings edge, double dt) => Operations.solve(this, edge, dt);

    public void assess(KiwiTimelinePhysics controller, Settings edge, double time, double dt) => Operations.assess(this, controller, edge, time, dt);

    public void update_islands(KiwiTimelinePhysics controller) => Operations.update_islands(this, controller);
}
