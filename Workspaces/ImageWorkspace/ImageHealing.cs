using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ImageHealing : RefCounted
{
    public static Color mean(Image image, Rect2I area, Rect2I excluded)
    {
        using var operations = new ImageHealingOperations();
        return operations.mean(image, area, excluded);
    }

    public static Color mean(Image image, Rect2I area) => mean(image, area, default);

    public static Color adapt(Color sample, Color source_mean, Color destination_mean, double preserve)
    {
        using var operations = new ImageHealingOperations();
        return operations.adapt(sample, source_mean, destination_mean, preserve);
    }

    public static Image spot_patch(Image image, Rect2I area, Settings settings, Rect2I excluded)
    {
        using var operations = new ImageHealingOperations();
        return operations.spot_patch(image, area, settings, excluded, EngineVariantDispatch.CallableValid(settings.TryGetValue("cancelled", out var callback) ? callback : default));
    }
}
