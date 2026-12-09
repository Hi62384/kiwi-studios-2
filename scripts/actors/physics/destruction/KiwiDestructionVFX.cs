using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDestructionVFX : RefCounted
{
    private static readonly DestructionVfxOperations Operations = new();
    public Settings nodes { get; set; } = new();
    public Settings resources { get; set; } = new();
    public long particle_count { get; set; } = 0;

    public void reset() => Operations.reset(this);

    public static Godot.Collections.Array<Settings> rules(Settings values) => new(Operations.rules(values));

    public static Godot.Collections.Array<Settings> particles(Settings event_data, Settings rule, Settings values, double time, int limit) => new(Operations.particles(event_data, rule, values, time, limit));
    public static Godot.Collections.Array<Settings> particles(Settings event_data, Settings rule, Settings values, double time) => particles(event_data, rule, values, time, 512);

    public Mesh mesh(int style) => Operations.mesh(this, style);

    public void apply(KiwiTimelinePhysics controller, double time) => Operations.apply(this, controller, time);
}
