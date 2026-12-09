using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class KiwiWorldTerrainField : WorldTerrainField
{
    private static readonly WorldTerrainFieldOperations Operations = new();
    private static readonly Settings Cache = new();

    public static long signature(Resource terrain) => Operations.signature(terrain);
    public static Settings capture(KiwiEnvironmentSession session, string id, Resource source) =>
        Operations.capture(session, id, source, Cache);
}
