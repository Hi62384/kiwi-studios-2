using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogEnvironmentCoordinator : Node
{
    private static readonly FogEnvironmentOperations Operations = new();
    internal static bool SupportsRendering => RenderingServer.GetCurrentRenderingMethod() == "forward_plus";
    public World3D? world { get; set; }
    public Godot.Environment? source { get; set; }
    public Godot.Environment? overlay { get; set; }
    public bool source_dirty { get; set; } = true;
    public Godot.Collections.Array<WeakRef> entries { get; set; } = new();
    public WeakRef? camera_ref { get; set; }
    public Godot.Environment? camera_source { get; set; }
    public Godot.Environment? camera_overlay { get; set; }
    public bool camera_dirty { get; set; } = true;
    public long source_signature { get; set; } = 0;
    public long camera_signature { get; set; } = 0;
    internal static string[] environment_keys { get; set; } = System.Array.Empty<string>();
    public Godot.Collections.Array<WeakRef> lights { get; set; } = new();
    public long shadow_signature { get; set; } = -1;
    public int resize_frame { get; set; } = -1;
    public double original_scale { get; set; } = 1.0;
    public double temporary_scale { get; set; } = 1.0;

    public override void _Ready() => Operations.ready(this);

    public void _light_added(Node node) => Operations.light_added(this, node);

    public void _sync_shadow_buffers() => Operations.sync_shadow_buffers(this);

    public static void attach(Node runtime) => Operations.attach(runtime);

    public override void _Process(double _delta) => Operations.process(this, _delta);

    public void _sync_camera(bool global_fog) => Operations.sync_camera(this, global_fog);

    public void _camera_changed() => camera_dirty = true;

    public void _restore_camera() => Operations.restore_camera(this);

    public static long environment_signature(Godot.Environment? environment) => Operations.environment_signature(environment);

    public void _dirty() => source_dirty = true;

    public override void _ExitTree() => Operations.exit_tree(this);
}
