using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class WorldBuildingStream : RefCounted
{
    private static readonly EnvironmentBuildingStreamOperations Operations = new();

    private KiwiEnvironmentRuntime? _runtime;
    public KiwiEnvironmentRuntime? runtime
    {
        get => IsInstanceValid(_runtime) ? _runtime : null;
        set => _runtime = value;
    }

    public Settings entries { get; set; } = new();
    public Godot.Collections.Array<RefCounted> retired { get; set; } = new();
    public bool physics_full { get; set; }
    public int builds { get; set; }
    public int cache_hits { get; set; }
    public long cache_bytes { get; set; }

    public string failure() => Operations.failure(this);
    public void sync(KiwiModelComponent item, Node3D node, Settings metadata) => Operations.sync(this, item, node, metadata);
    public void _retire(Settings entry) => Operations.retire(this, entry);
    public void dispose() => Operations.dispose(this);
    public bool ready(bool need_physics) => Operations.ready(this, need_physics);
    public Settings _policy(Settings entry) => Operations.policy(this, entry);
    public void process() => Operations.process(this);
}
