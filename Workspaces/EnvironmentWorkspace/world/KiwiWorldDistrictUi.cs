using Godot;
using System.Linq;

public partial class KiwiWorldDistrictUi : RefCounted
{
    private static readonly WorldUiOperations Operations = new();

    public static void properties(Control workspace, string id, Resource source, Node parent) =>
        Operations.districts(workspace, id, source, parent, BuildingStyles.Presets, KiwiWorldDistricts.Categories.Select(value => value.AsString()).ToArray());
    public static void _set_district(Control workspace, string id, int settlement, int district, string field, Variant value) =>
        Operations.set_district(workspace, id, settlement, district, field, value);
    public static void _block(Control workspace, string id, int settlement, string block, string field, Variant value) =>
        Operations.block(workspace, id, settlement, block, field, value);
}
