using Godot;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class KiwiWorldUi : RefCounted
{
    private static readonly WorldUiOperations Operations = new();

    private static string[] TextOptions(GArray values) => values.Select(value => value.AsString()).ToArray();
    public static Settings capture(Control workspace) => Operations.capture(workspace);
    public static void restore(Control workspace, Settings state) => Operations.restore(workspace, state);
    public static void apply(Control workspace, string id, Resource authored) => apply(workspace, id, authored, "Edit world");
    public static void apply(Control workspace, string id, Resource authored, string label) => Operations.apply(workspace, id, authored, label);

    public static bool properties(Control workspace, KiwiModelComponent item, Node parent)
    {
        var catalog = new Settings
        {
            ["road_types"] = TextOptions(KiwiRoadSection.Types),
            ["forest_profiles"] = TextOptions(KiwiWorldForests.Profiles),
            ["props"] = TextOptions(KiwiWorldPropLibrary.Names),
            ["layers"] = TextOptions(KiwiWorldForests.Layers),
            ["recipes"] = WorldRecipes.names(),
            ["styles"] = BuildingStyles.Presets,
            ["species"] = KiwiWorldForests.Species,
            ["district_categories"] = TextOptions(KiwiWorldDistricts.Categories),
        };
        return Operations.properties(workspace, item, parent, catalog);
    }

    public static void _compact_choices(Node parent) => Operations.compact_choices(parent);
    public static void _connections(Control workspace, KiwiModelComponent item, Resource source, Node parent) =>
        Operations.connections(workspace, item, source, parent, TextOptions(KiwiRoadSection.Types));
    public static void _add_props(Control workspace, string id, string mode) => Operations.add_props(workspace, id, mode);
    public static void _props(Control workspace, string id, Resource source, Node parent) => Operations.props(workspace, id, source, parent);
    public static void _forests(Control workspace, string id, Resource source, Node parent) =>
        Operations.forests(workspace, id, source, parent, TextOptions(KiwiWorldForests.Layers));
    public static void _grade(Control workspace, string id, bool remove) => Operations.grade(workspace, id, remove);
    public static void _settlements(Control workspace, string id, Resource source, Node parent) => Operations.settlements(workspace, id, source, parent);
}
