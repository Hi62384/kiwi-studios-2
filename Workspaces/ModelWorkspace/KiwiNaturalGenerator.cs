using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiNaturalGenerator : RefCounted
{
    public static string[] trees() => (string[])ModelNaturalSettings.Trees.Clone();
    public static long cache_byte_limit() => ModelNaturalGenerator.CacheBytes;

    public static GArray kinds()
    {
        using var operations = new ModelNaturalSettings();
        return operations.kinds();
    }

    public static bool accepts(string kind) => ModelNaturalSettings.Accepts(kind);

    public static Settings defaults(string kind)
    {
        using var operations = new ModelNaturalSettings();
        return operations.defaults(kind);
    }

    public static Settings generate(string kind, Settings settings) => generate(kind, settings, default);

    public static Settings generate(string kind, Settings settings, Variant cancel)
    {
        using var operations = new ModelNaturalGenerator();
        if (!EngineVariantDispatch.CallableValid(cancel))
            return operations.Generate(kind, settings, () => false);
        using var arguments = new GArray();
        return operations.Generate(kind, settings, () => EngineVariantDispatch.InvokeCallable(cancel, arguments).AsBool());
    }

    public static Settings cache_info()
    {
        using var operations = new ModelNaturalGenerator();
        return operations.cache_info();
    }

    public static Godot.Collections.Array<Material> materials(string kind) => materials(kind, new Settings());

    public static Godot.Collections.Array<Material> materials(string kind, Settings settings)
    {
        using var operations = new ModelNaturalSettings();
        return operations.materials(kind, settings);
    }
}
