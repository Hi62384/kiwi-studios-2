using Godot;

public partial class KiwiTerrainBake : RefCounted
{
    private static readonly TerrainBakeOperations Operations = new();
    public bool cancelled { get; set; }
    public double progress { get; set; }
    public string error { get; set; } = "";

    public void cancel() => cancelled = true;

    public Variant run(KiwiEnvironmentRuntime runtime, string id, Node owner) => run(runtime, id, owner, false);
    public Variant run(KiwiEnvironmentRuntime runtime, string id, Node owner, bool include_water)
    {
        var job = new TerrainBakeJob();
        owner.AddChild(job);
        job.start(this, runtime, id, owner, include_water);
        return Variant.From(new Signal(job, TerrainBakeJob.SignalName.completed));
    }

    public static Material? _freeze(Material? source) => Operations.freeze(source);
}
