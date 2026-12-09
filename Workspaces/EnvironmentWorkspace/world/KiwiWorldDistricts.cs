using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldDistricts : RefCounted
{
    private static readonly WorldDistrictOperations Operations = new();
    internal static readonly GArray Categories = new GArray
    {
        "Residential",
        "Commercial",
        "Industrial",
        "Downtown",
        "Suburban",
        "Mixed Use",
        "Civic",
        "Park/Green Space",
        "Agricultural",
        "Custom"
    };
    public static GArray categories_options() => Categories.Duplicate();

    public static Settings create(string category, Vector2[] polygon) => Operations.create(category, polygon, BuildingStyles.Presets);

    public static string[] validate(Settings settlement) => Operations.validate(settlement);

    public static string[] _validate_rules(Settings settings) => Operations.validate_rules(settings);

    public static Settings rules(Settings block, Settings settlement) => Operations.rules(block, settlement);

    public static Settings effective(Settings settlement, Settings settings) => Operations.effective(settlement, settings);

    public static bool accept(Settings plot, Settings settings) => Operations.accept(plot, settings);

    public static double _area(Vector2[] polygon) => Operations.area(polygon);

    public static bool _simple(Vector2[] polygon) => Operations.simple(polygon);
}
