using Godot;
using System.Threading.Tasks;

[GlobalClass]
public partial class TextureMaterialRenderer : RefCounted
{
    public static ShaderMaterial material(KiwiTextureMaterial value, Vector2 extent, Transform2D frame, bool straight_output)
    {
        using var operations = new ImageTextureMaterialRendererOperations();
        return operations.material(value, extent, frame, straight_output);
    }

    public static ShaderMaterial material(KiwiTextureMaterial value, Vector2 extent, Transform2D frame) =>
        material(value, extent, frame, false);

    public static ShaderMaterial material(KiwiTextureMaterial value, Vector2 extent) =>
        material(value, extent, Transform2D.Identity, false);

    internal static async Task<Image?> ReadPreview(Node host, Resource value, Vector2I size,
        Vector2 extent, Transform2D frame, Texture2D? coordinates, Rect2 coordinateRect)
    {
        if (DisplayServer.GetName() == "headless" || !host.IsInsideTree()) return null;

        using var operations = new ImageTextureMaterialRendererOperations();
        var surface = operations.prepare_preview(host, value, size, extent, frame, coordinates, coordinateRect);
        var server = Engine.GetSingleton("RenderingServer");
        for (int index = 0; index < 3; index++)
        {
            await host.ToSignal(server, RenderingServer.SignalName.FramePostDraw);
            if (!IsInstanceValid(surface) || surface.IsQueuedForDeletion())
                return null;
            if (!IsInstanceValid(host) || !host.IsInsideTree() || host.IsQueuedForDeletion())
            {
                surface.QueueFree();
                return null;
            }
        }
        return operations.complete_preview(surface);
    }

    public static Variant preview(Node host, KiwiTextureMaterial value, Vector2I size, Vector2 extent,
        Transform2D frame, Texture2D? coordinates, Rect2 coordinate_rect) =>
        GodotAsyncResult.Start(ReadPreview(host, value, size, extent, frame, coordinates, coordinate_rect));

    public static Variant preview(Node host, KiwiTextureMaterial value, Vector2I size, Vector2 extent,
        Transform2D frame, Texture2D? coordinates) => preview(host, value, size, extent, frame, coordinates, new Rect2(0, 0, 1, 1));

    public static Variant preview(Node host, KiwiTextureMaterial value, Vector2I size, Vector2 extent, Transform2D frame) =>
        preview(host, value, size, extent, frame, null);

    public static Variant preview(Node host, KiwiTextureMaterial value, Vector2I size, Vector2 extent) =>
        preview(host, value, size, extent, Transform2D.Identity);

    public static Variant preview(Node host, KiwiTextureMaterial value, Vector2I size) =>
        preview(host, value, size, Vector2.Zero);

    public static Variant preview(Node host, KiwiTextureMaterial value) =>
        preview(host, value, new Vector2I(256, 256));
}
