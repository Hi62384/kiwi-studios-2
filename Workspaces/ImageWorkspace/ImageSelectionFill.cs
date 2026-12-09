using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ImageSelectionFill : RefCounted
{
    public static Variant capture_local_mask(Control workspace, KiwiImageLayer layer) =>
        GodotAsyncResult.StartVariant(Capture(workspace, layer));

    public static Variant apply(Control workspace, Color color) =>
        GodotAsyncResult.StartVariant(Apply(workspace, color));

    internal static async Task<Variant> Capture(Control workspace, KiwiImageLayer layer)
    {
        using var operations = new ImageSelectionFillOperations();
        var request = operations.prepare_capture(workspace, layer);
        if (!await RenderMask(workspace, request)) return default;
        return Variant.From(operations.complete_capture(request));
    }

    private static async Task<Variant> Apply(Control workspace, Color color)
    {
        using var operations = new ImageSelectionFillOperations();
        var request = operations.prepare_apply(workspace, color);
        if (await RenderMask(workspace, request)) operations.complete_apply(workspace, request);
        return default;
    }

    private static async Task<bool> RenderMask(Control workspace, Settings request)
    {
        if (request.Count == 0) return false;
        var target = request["target"].As<SubViewport>();
        if (DisplayServer.GetName() == "headless")
        {
            target.QueueFree();
            return false;
        }

        var server = Engine.GetSingleton("RenderingServer");
        for (int frame = 0; frame < 3; frame++)
        {
            await workspace.ToSignal(server, RenderingServer.SignalName.FramePostDraw);
            if (!IsInstanceValid(target) || target.IsQueuedForDeletion())
                return false;
            if (!IsInstanceValid(workspace) || !workspace.IsInsideTree() || workspace.IsQueuedForDeletion())
            {
                target.QueueFree();
                return false;
            }
        }
        return true;
    }
}
