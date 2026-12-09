using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ImageRepairEngine : Node
{
    [Signal] public delegate void previewEventHandler(Settings result);
    [Signal] public delegate void idleEventHandler();

    public GodotThread? _thread { get; set; }
    public Settings _pending { get; set; } = new();
    public Settings _job { get; set; } = new();
    public long _generation { get; set; }
    public long _sequence { get; set; }

    private readonly ImageRepairEngineOperations _operations = new();

    public void cancel() => _operations.cancel(this);
    public long submit(Settings job) => _operations.submit(this, job);
    public bool busy() => _operations.busy(this);
    public Settings _work(Settings job) => _operations.work(this, job);
    public override void _Process(double delta) => _operations.process(this);
    public override void _ExitTree() => _operations.exit_tree(this);
}
