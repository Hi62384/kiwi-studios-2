using Godot;

public partial class ModuleLinksUi : RefCounted
{
    private static readonly ModuleLinkUi Operations = new();

    public static bool properties(Control workspace, KiwiModelComponent item, Node parent) =>
        Operations.properties(workspace, item, parent);

    public static Variant refresh_open(Node tabs, string path)
    {
        var job = new ModuleLinkRefreshJob();
        tabs.AddChild(job);
        job.start(tabs, path);
        return job.finished ? default : Variant.From(new Signal(job, ModuleLinkRefreshJob.SignalName.completed));
    }
}
