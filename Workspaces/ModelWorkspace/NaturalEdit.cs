using Godot;
using System.Threading.Tasks;

[GlobalClass]
public partial class NaturalEdit : RefCounted
{
    public static Node? _controller(Control workspace) => _controller(workspace, true);

    public static Node? _controller(Control workspace, bool create)
    {
        using var operations = new NaturalEditApiOperations();
        return operations.controller(workspace, create);
    }

    public static void request(Control workspace, string id, string key, Variant value, bool finished)
    {
        using var operations = new NaturalEditApiOperations();
        operations.request(workspace, id, key, value, finished);
    }

    public static void finish(Control workspace)
    {
        using var operations = new NaturalEditApiOperations();
        operations.finish(workspace);
    }

    public static void cancel(Control workspace)
    {
        using var operations = new NaturalEditApiOperations();
        operations.cancel(workspace);
    }

    public static Variant flush(Control workspace) => GodotAsyncResult.Start(Flush(workspace));

    internal static async Task<bool> Flush(Control workspace)
    {
        var session = workspace.Get("session").As<KiwiModelSession>();
        if (session == null || !await WorldRecipes.Flush(session) || !await WorldEdit.Flush(session)
            || !await BuildingEdit.Flush(session) || !ProjectFileThumbnailRequest.Current(workspace))
            return false;

        using var operations = new NaturalEditApiOperations();
        var state = operations.begin_flush(workspace);
        var tree = workspace.GetTree();
        while (!operations.flush_done(workspace, state))
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        return operations.finish_flush(workspace, state);
    }
}
