using Godot;
using System.Threading.Tasks;

[GlobalClass]
public partial class ImageWarpToolbar : RefCounted
{
    public static void build(Control workspace)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.warp_build(workspace);
    }

    public static void setting_slider(Control workspace, string caption, double value, Variant setter)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.warp_setting_slider(workspace, caption, value, setter);
    }

    public static void bake(Control workspace)
    {
        using var operations = new ImageWorkspaceUiOperations();
        operations.warp_bake(workspace);
    }

    public static Variant _bake_confirmed(Control workspace, string id) =>
        GodotAsyncResult.StartVariant(BakeLayer(workspace, id));

    private static async Task<Variant> BakeLayer(Control workspace, string id)
    {
        using var operations = new ImageWorkspaceUiOperations();
        var request = operations.prepare_warp_bake(workspace, id);
        if (request.Count == 0) return default;

        var renderer = request["renderer"].As<KiwiImageRenderer>();
        var image = await renderer.ReadFlattened();
        if (IsInstanceValid(workspace) && workspace.IsInsideTree() && !workspace.IsQueuedForDeletion())
            operations.complete_warp_bake(workspace, request, image);
        else if (IsInstanceValid(renderer))
            renderer.QueueFree();
        return default;
    }
}
