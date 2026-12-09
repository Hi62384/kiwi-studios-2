using Godot;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class NaturalMaterialPresets : RefCounted
{
    public static ConfigFile _config()
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.config();
    }

    public static Error _write()
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.write();
    }

    public static Godot.Collections.Array<Settings> list_presets()
    {
        using var operations = new NaturalMaterialPresetOperations();
        var result = new Godot.Collections.Array<Settings>();
        foreach (var value in operations.list_presets()) result.Add(value.AsGodotDictionary());
        return result;
    }

    public static KiwiTextureMaterial? load_material(string id)
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.load_material(id) as KiwiTextureMaterial;
    }

    public static string save_material(KiwiTextureMaterial value, string id)
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.save_material(value, id);
    }

    public static string save_material(KiwiTextureMaterial value) => save_material(value, "");

    public static Error remove(string id)
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.remove(id);
    }

    public static string import_file(string path)
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.import_file(path);
    }

    public static Error export_file(string id, string path)
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.export_file(id, path);
    }

    public static GArray favorites()
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.favorites();
    }

    public static void set_favorite(string id, bool enabled)
    {
        using var operations = new NaturalMaterialPresetOperations();
        operations.set_favorite(id, enabled);
    }

    public static GArray recent()
    {
        using var operations = new NaturalMaterialPresetOperations();
        return operations.recent();
    }

    public static void mark_used(string id)
    {
        using var operations = new NaturalMaterialPresetOperations();
        operations.mark_used(id);
    }

}
