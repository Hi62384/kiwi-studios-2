using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ImageTextureSynthesis : RefCounted
{
    public static double difference(Color a, Color b)
    {
        using var operations = new ImageTextureSynthesisOperations();
        return operations.difference(a, b);
    }

    public static bool inside_sample(Vector2 point, Rect2I area, Settings settings)
    {
        using var operations = new ImageTextureSynthesisOperations();
        return operations.inside_sample(point, area, settings);
    }

    public static bool valid_patch(Vector2I candidate, Vector2I extent, Rect2I area, Settings settings)
    {
        using var operations = new ImageTextureSynthesisOperations();
        return operations.valid_patch(candidate, extent, area, settings);
    }

    public static Image synthesize(Image destination, Image source, Rect2I source_area, Image mask, Settings settings, Vector2I origin, Rect2I excluded)
    {
        using var operations = new ImageTextureSynthesisOperations();
        return operations.synthesize(destination, source, source_area, mask, settings, origin, excluded,
            EngineVariantDispatch.CallableValid(settings.TryGetValue("cancelled", out var callback) ? callback : default));
    }

    public static Image synthesize(Image destination, Image source, Rect2I source_area, Image mask, Settings settings, Vector2I origin) =>
        synthesize(destination, source, source_area, mask, settings, origin, default);

    public static Image synthesize(Image destination, Image source, Rect2I source_area, Image mask, Settings settings) =>
        synthesize(destination, source, source_area, mask, settings, Vector2I.Zero, default);

    public static int[] seam(Image destination, Image patch, Vector2I origin, int width, bool vertical)
    {
        using var operations = new ImageTextureSynthesisOperations();
        return operations.seam(destination, patch, origin, width, vertical);
    }
}
