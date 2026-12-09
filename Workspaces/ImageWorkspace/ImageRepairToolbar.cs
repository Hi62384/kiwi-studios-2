using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ImageRepairToolbar : RefCounted
{
    public static string[] modes() => new[] { "spot", "heal", "clone", "pattern_heal", "pattern_fill", "procedural", "patch" };

    public static void build(Control workspace)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.repair_build(workspace);
    }

    public static void number(Node parent, string caption, double value, double minimum, double maximum, double step, Variant changed)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.repair_number(parent, caption, value, minimum, maximum, step, changed);
    }

    public static void setting(Node parent, string caption, double value, Variant changed)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.repair_setting(parent, caption, value, changed);
    }

    public static void option(Node parent, GArray captions, GArray ids, string current, Variant changed)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.repair_option(parent, captions, ids, current, changed);
    }

    public static void options(Control workspace)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.repair_options(workspace);
    }

    public static Variant load_pattern(Control workspace) => GodotAsyncResult.StartVariant(LoadPattern(workspace));
    public static Variant save_pattern(Control workspace) => GodotAsyncResult.StartVariant(SavePattern(workspace));

    private static bool Current(Control workspace) =>
        IsInstanceValid(workspace) && workspace.IsInsideTree() && !workspace.IsQueuedForDeletion();

    private static async Task<Variant> LoadPattern(Control workspace)
    {
        using var operations = new ImageWorkspaceUiOperations();
        var picker = ActorProjectFilePicker.open(workspace, (ActorProperty)operations.repair_pattern_property(), "Load pattern image or preset", false);
        var result = await workspace.ToSignal(picker, ActorProjectFilePicker.SignalName.finished);
        if (Current(workspace)) operations.load_repair_pattern(workspace, result[0].AsString());
        return default;
    }

    private static async Task<Variant> SavePattern(Control workspace)
    {
        using var operations = new ImageWorkspaceUiOperations();
        var request = operations.prepare_repair_pattern_save(workspace);
        if (request.Count == 0) return default;

        var picker = ActorProjectResourceSaveDialog.open(workspace, "Save pattern preset", "Pattern", "tres", false, new[] { "tres" }, default);
        var result = await workspace.ToSignal(picker, ActorProjectResourceSaveDialog.SignalName.finished);
        if (Current(workspace)) operations.complete_repair_pattern_save(workspace, request, result[0].AsGodotDictionary());
        return default;
    }
}
