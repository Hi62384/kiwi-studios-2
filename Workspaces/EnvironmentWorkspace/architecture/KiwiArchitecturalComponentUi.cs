using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiArchitecturalComponentUi : RefCounted
{
    private static readonly ArchitecturalComponentUi Operations = new();

    public static bool properties(Control workspace, KiwiModelComponent item, Node parent) => Operations.properties(workspace, item, parent);
}
