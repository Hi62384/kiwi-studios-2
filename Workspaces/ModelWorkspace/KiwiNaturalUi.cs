using Godot;

[GlobalClass]
public partial class KiwiNaturalUi : RefCounted
{
    public static void properties(Control workspace, KiwiModelComponent item, Node parent)
    {
        using var operations = new ModelNaturalUi();
        operations.properties(workspace, item, parent);
    }

    public static void appearance(Control workspace, string id, string key, Variant value)
    {
        using var operations = new ModelNaturalUi();
        operations.appearance(workspace, id, key, value);
    }

    public static void branches(Control workspace, string id)
    {
        using var operations = new ModelNaturalUi();
        operations.branches(workspace, id);
    }

    public static void change_branch(Control workspace, string id, string identity, string key, Variant value)
    {
        using var operations = new ModelNaturalUi();
        operations.change_branch(workspace, id, identity, key, value);
    }
}
