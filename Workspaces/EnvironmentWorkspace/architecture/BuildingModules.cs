using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingModules : RefCounted
{
    private static readonly BuildingModuleOperations Operations = new();

    public static Settings insert(KiwiModelSession session, string parent_id, string path, Transform3D pose, string own_path) => Operations.insert(session, parent_id, path, pose, own_path);
    public static Settings insert(KiwiModelSession session, string parent_id, string path) => insert(session, parent_id, path, Transform3D.Identity, "");
    public static Settings insert(KiwiModelSession session, string parent_id, string path, Transform3D pose) => insert(session, parent_id, path, pose, "");

    public static Godot.Collections.Array<Settings> anchors(KiwiModelComponent item) => new(Operations.anchors(item));

    public static string snap(KiwiModelSession session, string id, Transform3D anchor, string target_id, Transform3D target_anchor, bool mate) => Operations.snap(session, id, anchor, target_id, target_anchor, mate);
    public static string snap(KiwiModelSession session, string id, Transform3D anchor, string target_id, Transform3D target_anchor) => snap(session, id, anchor, target_id, target_anchor, true);
}

