using Godot;
using System.Threading.Tasks;

public partial class BuildingUi : RefCounted
{
    private static readonly BuildingUiOperations Operations = new();

    public static Variant create(Control workspace) => create(workspace, 1);
    public static Variant create(Control workspace, int levels) => start_plan(workspace, "create", null, 1, true, levels);

    public static Variant show_plan(Control workspace, KiwiModelComponent root) => show_plan(workspace, root, 1, true);
    public static Variant show_plan(Control workspace, KiwiModelComponent root, int mode) => show_plan(workspace, root, mode, true);
    public static Variant show_plan(Control workspace, KiwiModelComponent root, int mode, bool fit_first) =>
        start_plan(workspace, "show", root, mode, fit_first, 1);

    public static void cancel(Control workspace) => Operations.cancel(workspace);
    public static Variant restore(Control workspace) => start_plan(workspace, "restore", null, 1, false, 1);
    public static void _frame(Control workspace) => Operations.frame(workspace);
    public static bool properties(Control workspace, KiwiModelComponent item, Node parent) => Operations.properties(workspace, item, parent);
    public static void _anchors(Control workspace, string id) => Operations.anchors(workspace, id);
    public static void _wall_properties(Control workspace, string id, Resource source, int level, int index, int selected, Node parent) =>
        Operations.wall_properties(workspace, id, source, level, index, selected, parent);
    public static void _stair_properties(Control workspace, string id, Resource source, int index, Node parent) =>
        Operations.stair_properties(workspace, id, source, index, parent);

    public static Resource? _source(Control workspace, string id) => Operations.source(workspace, id);
    public static Variant choose_material(Control workspace, string id, int index) => start_file(workspace, "material", id, index);
    public static Variant _insert_model(Control workspace, string id) => start_file(workspace, "module", id, 0);

    public static Variant _apply(Control workspace, string id, Resource source, string label)
    {
        var job = new BuildingUiApplyJob();
        workspace.AddChild(job);
        job.start(workspace, id, source, label);
        return job.finished ? default : Variant.From(new Signal(job, BuildingUiApplyJob.SignalName.completed));
    }

    private static Variant start_file(Control workspace, string kind, string id, int index)
    {
        var job = new BuildingUiFileJob();
        workspace.AddChild(job);
        job.start(workspace, kind, id, index);
        return job.finished ? default : Variant.From(new Signal(job, BuildingUiFileJob.SignalName.completed));
    }

    private static Variant start_plan(Control workspace, string kind, KiwiModelComponent? root, int mode, bool fitFirst, int levels) =>
        GodotAsyncResult.StartVariant(RunPlan(workspace, kind, root, mode, fitFirst, levels));

    private static async Task<Variant> RunPlan(Control workspace, string kind, KiwiModelComponent? root, int mode, bool fitFirst, int levels)
    {
        var job = new BuildingUiPlanJob();
        workspace.AddChild(job);
        job.start(workspace, kind, root, mode, fitFirst, levels);
        if (!job.finished) await job.ToSignal(job, BuildingUiPlanJob.SignalName.completed);
        return GodotObject.IsInstanceValid(job.result) ? Variant.From(job.result) : default;
    }
}
