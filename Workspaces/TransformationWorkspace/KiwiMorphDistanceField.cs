using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiMorphDistanceField : RefCounted
{
    public static Image build(Image image, Settings analysis, GArray other_palette)
    {
        using var field = new MorphDistanceFieldOperations();
        return field.build(image, analysis, other_palette);
    }

    public static Vector2[] propagate(Vector2[] field, Vector2I size)
    {
        using var operations = new MorphDistanceFieldOperations();
        return operations.propagate(field, size);
    }
}
