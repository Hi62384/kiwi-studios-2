using Godot;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingStyles : RefCounted
{
    private static readonly BuildingStyleOperations Operations = new();

    internal static readonly Settings Presets = new()
    {
        ["Modern"] = new GArray { 0, 15.0, .15, 5, "stone/concrete", "metal/brushed_steel" },
        ["Traditional"] = new GArray { 1, 35.0, .2, 0, "stone/brick", "wood/oak" },
        ["Cottage"] = new GArray { 1, 50.0, .25, 1, "stone/limestone", "wood/dark_aged_wood" },
        ["Cabin"] = new GArray { 1, 35.0, .24, 2, "wood/rough_timber", "wood/pine" },
        ["Industrial"] = new GArray { 2, 12.0, .18, 6, "stone/rough_concrete", "metal/rough_iron" },
        ["Medieval"] = new GArray { 3, 48.0, .35, 1, "stone/stone_bricks", "wood/dark_aged_wood" },
        ["Gothic-Inspired"] = new GArray { 1, 65.0, .4, 3, "stone/limestone", "stone/limestone" },
        ["Classical-Inspired"] = new GArray { 0, 15.0, .3, 4, "stone/marble", "stone/marble" },
        ["Minimalist"] = new GArray { 0, 10.0, .12, 0, "stone/concrete", "metal/aluminum" },
        ["Stylized/Cartoon"] = new GArray { 3, 45.0, .3, 2, "stone/brick", "wood/painted_wood" },
        ["Fantasy"] = new GArray { 3, 65.0, .3, 7, "stone/sandstone", "metal/copper" },
        ["Futuristic"] = new GArray { 2, 18.0, .16, 5, "metal/brushed_steel", "metal/aluminum" },
    };

    public static Settings presets() => Presets.Duplicate(true);
    public static string[] preset_names() => Presets.Keys.Select(key => key.AsString()).ToArray();

    public static Resource? apply(Resource authored, string name) => Operations.apply(authored, name, Presets);

    public static KiwiModelMesh facade(Resource source, Settings floor, Settings wall) => (KiwiModelMesh)Operations.facade(source, floor, wall);

    public static void _beam(KiwiModelMesh mesh, Vector3 a, Vector3 b, double width) => Operations.beam(mesh, a, b, width);
}
