using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class KiwiWorldVisualEdit : RefCounted
{
    private static readonly WorldVisualEditOperations Operations = new();

    public static Settings snapshot(KiwiEnvironmentSession session, string id, Resource desired) =>
        Operations.snapshot(session, id, desired);
}
