using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ModuleLinks : RefCounted
{
    private static readonly ModuleLinkOperations Operations = new();

    public static Settings _parameters(KiwiModelComponent item) => Operations.parameters(item);

    public static void bind(KiwiModelComponent item, string owner, string source_id) => Operations.bind(item, owner, source_id);

    public static long growth_key(KiwiSurfaceGrowthData? growth) => Operations.growth_key(growth);

    public static Settings _load(string path, string[] chain, Settings cache) => Operations.load(path, chain, cache);

    public static string _replace(KiwiModelDocument document, string id, KiwiModelDocument source, bool reset) => Operations.replace(document, id, source, reset);

    public static string refresh(KiwiModelSession session, string id, bool reset) => Operations.refresh(session, id, reset);
    public static string refresh(KiwiModelSession session, string id) => refresh(session, id, false);

    public static Settings resolve(KiwiModelDocument document) => Operations.resolve(document);

    public static bool depends_on(string path, string target) => Operations.depends_on(path, target);

    public static bool _depends_on(string path, string target, Settings visited) => Operations.depends_on_visited(path, target, visited);

    public static string refresh_changed(KiwiModelSession session, string path) => Operations.refresh_changed(session, path);

    public static void make_unique(KiwiModelSession session, string id) => Operations.make_unique(session, id);
}
