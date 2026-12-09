using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldPropLibrary : RefCounted
{
    private static readonly WorldPropLibraryOperations Operations = new();
    internal static readonly GArray Names = new GArray
    {
        "Park bench",
        "Street lamp",
        "Bollard",
        "Direction sign",
        "Wood fence",
        "Stone boundary",
        "Supply crates",
        "Rock cluster"
    };
    public static GArray names_options() => Names.Duplicate();

    public static KiwiModelDocument model(string kind) => (KiwiModelDocument)Operations.model(kind);

    public static StandardMaterial3D _material(Color color) => Operations.material(color);

    public static void _part(KiwiModelDocument document, string title, string shape, Settings settings, Vector3 position, Material material) => Operations.part(document, title, shape, settings, position, material);

    public static Resource add(Resource source, string kind) => Operations.add(source, kind);
}
