using Godot;
using Settings = Godot.Collections.Dictionary;
using Points = Godot.Collections.Array<Godot.Vector2>;

[GlobalClass]
public partial class KiwiMorphDeformation : RefCounted
{
    public static void append_pair(Points first, Points last, Vector2 p, Vector2 q)
    {
        using var deformation = new MorphDeformationOperations();
        deformation.append_pair(first, last, p, q);
    }

    public static Settings triangulate(Vector2[] first, Vector2[] last)
    {
        using var deformation = new MorphDeformationOperations();
        return deformation.triangulate(first, last);
    }

    public static Settings validate(Vector2[] first, Vector2[] last, int[] indices)
    {
        using var deformation = new MorphDeformationOperations();
        return deformation.validate(first, last, indices);
    }

    public static Settings prepare(Settings first, Settings last, Vector2[] pins_a, Vector2[] pins_b, Settings settings)
    {
        using var deformation = new MorphDeformationOperations();
        return deformation.prepare(first, last, pins_a, pins_b, settings);
    }
}
