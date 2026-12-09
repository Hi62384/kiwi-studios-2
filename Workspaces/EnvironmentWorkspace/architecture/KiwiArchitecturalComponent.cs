using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiArchitecturalComponent : RefCounted
{
    private static readonly ArchitecturalComponentOperations Operations = new();

    public static GArray kinds() => Operations.kinds();

    public static bool accepts(string kind) => Operations.accepts(kind);

    public static Settings defaults(string kind) => Operations.defaults(kind);

    public static void _box(KiwiModelMesh mesh, Vector3 size, Vector3 center, int material) => Operations.box(mesh, size, center, material);
    public static void _box(KiwiModelMesh mesh, Vector3 size, Vector3 center) => _box(mesh, size, center, 0);

    public static Settings normalize(Settings parameters) => Operations.normalize(parameters);

    public static KiwiModelMesh generate(string kind, Settings p) => (KiwiModelMesh)Operations.generate(kind, p);

    public static void _railing(KiwiModelMesh mesh, double length, double height, double depth, double spacing, int rails) => Operations.railing(mesh, length, height, depth, spacing, rails);

    public static KiwiModelComponent add(KiwiModelSession session, string kind, Settings parameters, Vector3 position) => (KiwiModelComponent)Operations.add(session, kind, parameters, position);

    public static void _door_leaf(KiwiModelSession session, KiwiModelComponent item) => Operations.door_leaf(session, item);

    public static void _window_glass(KiwiModelSession session, KiwiModelComponent item) => Operations.window_glass(session, item);

    public static void set_parameter(KiwiModelSession session, string id, string key, Variant value) => Operations.set_parameter(session, id, key, value);
}
