using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiMorphAnalysis : RefCounted
{
    public static Settings analyze(Image? image)
    {
        using var analysis = new MorphAnalysisOperations();
        return analysis.analyze(image);
    }

    public static double signed_area(Vector2[] points)
    {
        using var analysis = new MorphAnalysisOperations();
        return analysis.signed_area(points);
    }

    public static Settings regions(byte[] mask, Vector2I size)
    {
        using var analysis = new MorphAnalysisOperations();
        return analysis.regions(mask, size);
    }

    public static Vector2[] resample(Vector2[] points, int count)
    {
        using var analysis = new MorphAnalysisOperations();
        return analysis.resample(points, count);
    }

    public static Settings match(Settings first, Settings last, int count, string alignment)
    {
        using var analysis = new MorphAnalysisOperations();
        return analysis.match(first, last, count, alignment);
    }

    public static Settings match(Settings first, Settings last, int count) => match(first, last, count, "Bounds");

    public static Godot.Collections.Array<Settings> landmarks(Settings first, Settings last)
    {
        using var analysis = new MorphAnalysisOperations();
        return analysis.landmarks(first, last);
    }
}
