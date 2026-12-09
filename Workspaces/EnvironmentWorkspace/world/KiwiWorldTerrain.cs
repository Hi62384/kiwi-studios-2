using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldTerrain : RefCounted
{
    private static readonly WorldTerrainOperations Operations = new();

    public static Settings context(KiwiEnvironmentSession session, string id, Resource source) => Operations.context(session, id, source);

    public static Settings sample(Settings info, Vector2 point) => Operations.sample(info, point);

    public static Settings fit(KiwiEnvironmentSession session, string id, Resource source, int index, bool automatic) => Operations.fit(session, id, source, index, automatic);
    public static Settings fit(KiwiEnvironmentSession session, string id, Resource source, int index) => fit(session, id, source, index, false);

    public static string grade(KiwiEnvironmentSession session, string id, Resource source, bool remove) => Operations.grade(session, id, source, remove);
    public static string grade(KiwiEnvironmentSession session, string id, Resource source) => grade(session, id, source, false);

    public static Settings grading_plan(KiwiEnvironmentSession session, string id, Resource source, bool remove) => Operations.grading_plan(session, id, source, remove);
    public static Settings grading_plan(KiwiEnvironmentSession session, string id, Resource source) => grading_plan(session, id, source, false);

    public static Settings tunnels_plan(KiwiEnvironmentSession session, string id, Resource source) => Operations.tunnels_plan(session, id, source);
}
