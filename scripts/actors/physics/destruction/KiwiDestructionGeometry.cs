using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiDestructionGeometry : RefCounted
{
    private static readonly DestructionGeometryOperations Operations = new();

    internal static readonly GArray Types = new GArray
    {
        "Plane fracture",
        "Multi-piece fracture",
        "Impact fracture",
        "Crack",
        "Bend",
        "Tear",
        "Carve sphere",
        "Carve box",
        "Carve cylinder",
        "Dent",
        "Twist",
        "Stretch",
        "Weakness region",
        "Protected region",
        "Impact impulse"
    };
    public static string item_name(int index) => Types[index].AsString();

    public static bool closed(KiwiModelMesh mesh) => Operations.closed(mesh);

    public static double volume(KiwiModelMesh mesh) => Operations.volume(mesh);
    public static Vector3 center_of_mass(KiwiModelMesh mesh) => Operations.CenterOfMass(mesh);

    public static KiwiModelMesh cut(KiwiModelMesh mesh, Vector3 normal, double distance, int interior) => (KiwiModelMesh)Operations.cut(mesh, normal, distance, interior);

    public static Godot.Collections.Array<KiwiModelMesh> split(KiwiModelMesh mesh, Vector3 normal, Vector3 point, int interior) => new(Operations.split(mesh, normal, point, interior));

    public static Godot.Collections.Array<KiwiModelMesh> subtract(KiwiModelMesh mesh, KiwiModelMesh cutter, int interior) => new(Operations.subtract(mesh, cutter, interior));

    public static Settings evaluate(KiwiModelMesh source, Settings operations, int interior)
    {
        var result = Operations.evaluate(source, operations, interior);
        result["parts"] = new Godot.Collections.Array<KiwiModelMesh>(result["parts"].AsGodotArray());
        return result;
    }

    public static Godot.Collections.Array<KiwiModelMesh> _solid_islands(KiwiModelMesh source) => new(Operations.solid_islands(source));
}
