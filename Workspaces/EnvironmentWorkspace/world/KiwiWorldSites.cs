using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class KiwiWorldSites : RefCounted
{
    private static readonly WorldSiteOperations Operations = new();

    public static Settings find(Resource source, int index) => find(source, index, default);
    public static Settings find(Resource source, int index, Variant cancel) =>
        Operations.find(source, index, WorldGenerationCallbacks.Cancellation(cancel));

    public static Variant request(Control workspace, string id) => request(workspace, id, -1, "");
    public static Variant request(Control workspace, string id, int index) => request(workspace, id, index, "");
    public static Variant request(Control workspace, string id, int index, string profile)
    {
        var job = new WorldSiteRequestJob();
        workspace.AddChild(job);
        job.start(workspace, id, index, profile);
        return job.finished ? default : Variant.From(new Signal(job, WorldSiteRequestJob.SignalName.completed));
    }
}
