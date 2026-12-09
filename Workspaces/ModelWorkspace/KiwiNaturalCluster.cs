using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiNaturalCluster : RefCounted
{
    public static GArray kinds()
    {
        using var operations = new ModelNaturalCluster();
        return operations.kinds();
    }

    public static bool accepts(Resource? item)
    {
        using var operations = new ModelNaturalCluster();
        return operations.accepts(item);
    }

    public static KiwiModelComponent add(KiwiModelSession session, string kind, Settings parameters, Vector3 position)
    {
        using var operations = new ModelNaturalCluster();
        return (KiwiModelComponent)operations.add(session, kind, parameters, position);
    }

    public static void regenerate(KiwiModelSession session, KiwiModelComponent root)
    {
        using var operations = new ModelNaturalCluster();
        operations.regenerate(session, root);
    }

    public static void properties(Control workspace, KiwiModelComponent item, Node parent)
    {
        using var operations = new ModelNaturalCluster();
        operations.properties(workspace, item, parent);
    }
}
