using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogRenderSettings : RefCounted
{
    private static readonly FogRenderSettingsOperations Operations = new();
    internal static readonly GArray PRESETS = new GArray { new Vector2I(64, 32), new Vector2I(128, 64), new Vector2I(192, 96), new Vector2I(256, 128) };
    internal static readonly GArray NAMES = new GArray { "Fast", "Balanced", "Detailed", "Final render" };

    public static void apply(Settings values) => Operations.apply(values);

    public static void attach(Node tabs) => Operations.attach(tabs);

    public static void assign(Project project, Settings values) => Operations.assign(project, values);

    public static void apply_scene_shadow(Node tabs) => Operations.apply_scene_shadow(tabs);

    public static void edit(Node tabs, Settings values) => Operations.edit(tabs, values);

    public static void show_menu(Button button, Node tabs) => Operations.show_menu(button, tabs);
}
