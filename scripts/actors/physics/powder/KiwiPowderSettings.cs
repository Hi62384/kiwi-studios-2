using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPowderSettings : RefCounted
{
    private static readonly PowderSettingsOperations Operations = new();

    public static double number(Settings values, string key, double fallback, double low, double high) => Operations.number(values, key, fallback, low, high);

    public static Settings effective(Settings values) => Operations.effective(values);

    public static void switch_mode(RefCounted model, GArray actors, bool advanced) => Operations.switch_mode(model, actors, advanced);

    public static void assign(Variant reference, GArray entries) => Operations.assign(reference, entries);
}
