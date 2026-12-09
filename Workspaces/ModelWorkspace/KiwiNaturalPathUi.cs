using Godot;

[GlobalClass]
public partial class KiwiNaturalPathUi : RefCounted
{
    public static void open(Control workspace, string id)
    {
        using var operations = new ModelNaturalUi();
        operations.open_path(workspace, id);
    }
}
