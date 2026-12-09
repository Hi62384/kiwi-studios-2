using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ShaderSampleCatalog : RefCounted
{
    public static Godot.Collections.Array<Settings> get_entries()
    {
        using var catalog = new ShaderSampleCatalogOperations();
        return catalog.get_entries();
    }

    public static Settings get_entry(string id)
    {
        using var catalog = new ShaderSampleCatalogOperations();
        return catalog.get_entry(id);
    }

    public static string get_code(Variant entry_or_id)
    {
        using var catalog = new ShaderSampleCatalogOperations();
        return catalog.get_code(entry_or_id);
    }

    public static Godot.Collections.Array<Settings> entries() => get_entries();
    public static Settings entry(string id) => get_entry(id);
}
