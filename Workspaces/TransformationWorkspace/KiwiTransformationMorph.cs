using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiTransformationMorph : RefCounted
{
    public const int GRID = 20;

    public static Settings silhouette(Image image)
    {
        using var morph = new TransformationMorphOperations();
        return morph.silhouette(image);
    }

    public static double axis_map(double value, double lo_a, double hi_a, double lo_b, double hi_b)
    {
        using var morph = new TransformationMorphOperations();
        return morph.axis_map(value, lo_a, hi_a, lo_b, hi_b);
    }

    public static Vector2 mapped(Vector2 point, Vector2[] a, Vector2[] b)
    {
        using var morph = new TransformationMorphOperations();
        return morph.mapped(point, a, b);
    }

    public static Settings identity()
    {
        using var morph = new TransformationMorphOperations();
        return morph.identity();
    }

    public static Settings prepare(Image? image_a, Image? image_b, Vector2[] pins_a, Vector2[] pins_b, Settings settings, Settings basis)
    {
        using var morph = new TransformationMorphOperations();
        return morph.prepare(image_a, image_b, pins_a, pins_b, settings, basis);
    }

    public static Settings prepare(Image? image_a, Image? image_b, Vector2[] pins_a, Vector2[] pins_b, Settings settings) =>
        prepare(image_a, image_b, pins_a, pins_b, settings, new Settings());

    public static Settings prepare(Image? image_a, Image? image_b, Vector2[] pins_a, Vector2[] pins_b) =>
        prepare(image_a, image_b, pins_a, pins_b, new Settings());

    public static Settings prepare(Image? image_a, Image? image_b, Vector2[] pins_a) =>
        prepare(image_a, image_b, pins_a, Array.Empty<Vector2>());

    public static Settings prepare(Image? image_a, Image? image_b) =>
        prepare(image_a, image_b, Array.Empty<Vector2>(), Array.Empty<Vector2>());

    public static Image bounded(Image image, int limit)
    {
        using var morph = new TransformationMorphOperations();
        return morph.bounded(image, limit);
    }
}
