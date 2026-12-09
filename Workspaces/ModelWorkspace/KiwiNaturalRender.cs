using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiNaturalRender : RefCounted
{
    public static ArrayMesh prepare(ArrayMesh source, Resource item)
    {
        using var operations = new ModelNaturalRender();
        return operations.prepare(source, item);
    }

    public static void time(Node root, double value) => time(root, value, new Settings());

    public static void time(Node root, double value, Settings visited)
    {
        using var operations = new ModelNaturalRender();
        operations.time(root, value, visited);
    }
}
