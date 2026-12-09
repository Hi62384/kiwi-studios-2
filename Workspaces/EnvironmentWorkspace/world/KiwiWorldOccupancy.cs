using Godot;

public partial class KiwiWorldOccupancy : RefCounted
{
    private static readonly WorldPlacementOperations Operations = new();

    public static string capture(KiwiEnvironmentSession session, string id, Resource source) =>
        Operations.capture(session, id, source);
    public static bool _moved(KiwiModelComponent item, Transform3D pose) => Operations.moved(item, pose);
}
