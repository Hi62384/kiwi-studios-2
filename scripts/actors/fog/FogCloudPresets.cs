using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogCloudPresets : RefCounted
{
    private static readonly FogCloudPresetsOperations Operations = new();
    internal static readonly GArray TITLES = new GArray
    {
        "Fair-Weather Cumulus",
        "Thick Cumulus",
        "Stratus",
        "Wispy High Clouds",
        "Storm Clouds",
        "Cartoon Clouds",
        "Anime Clouds",
        "Fantasy Clouds",
        "Morning Mist",
        "Ground Fog",
        "Valley Mist",
        "Forest Mist",
        "Thick Cave Fog",
        "Stylized Mist",
        "Clear Atmospheric Haze",
        "Distant Mountain Haze",
        "Dusty Atmosphere",
        "Humid Tropical Haze",
        "Overcast Atmosphere",
        "Stylized Atmospheric Perspective"
    };

    public static int preset_count() => TITLES.Count;

    public static Settings configuration(int index, Variant original) => Operations.configuration(index, original);
    

    public static Settings configuration(int index) => configuration(index, default);

    public static void apply(RefCounted model, ActorData actor, int index) => Operations.apply(model, actor, index);
}

