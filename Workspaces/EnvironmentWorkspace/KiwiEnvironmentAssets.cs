using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiEnvironmentAssets : RefCounted
{
    internal static readonly Settings Cache = new();
    internal static readonly Settings Revisions = new();
    internal static readonly Settings Materials = new();
    private static long _generation;

    public static long generation() => _generation;
    public static Settings _revision_state() => Revisions;

    public static void clear_caches()
    {
        Cache.Clear();
        Materials.Clear();
    }

    public static void invalidate(string path)
    {
        _generation++;
        using var operations = new EnvironmentAssetOperations();
        operations.invalidate(path, Cache, Revisions, Materials);
    }

    public static Settings load_parts(string path)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.load_parts(path, Cache, Revisions);
    }

    public static Settings load_scatter_parts(Variant value)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.load_scatter_parts(value, Cache, Revisions);
    }

    public static GArray _model_parts(KiwiModelDocument source)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.model_parts(source);
    }

    public static Material? material(Variant value)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.material(value, Materials, Revisions);
    }

    public static Material? _material(Variant value)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.raw_material(value);
    }

    public static Material? timeline_material(Material? source) => timeline_material(source, false);

    public static Material? timeline_material(Material? source, bool force_copy) => TimelineMaterial(source,force_copy,false);
    internal static Material? ScatterTimelineMaterial(Material? source) => TimelineMaterial(source,true,true);
    private static Material? TimelineMaterial(Material? source,bool force_copy,bool scatterClimate)
    {
        if (source is not ShaderMaterial authored || authored.Shader == null)
            return source;

        TimelineMaterialBinding? Link(ShaderMaterial material) =>
            material.HasMeta("kiwi_timeline_link") ? material.GetMeta("kiwi_timeline_link").As<TimelineMaterialBinding>() : null;

        var existing = Link(authored);
        if (!force_copy && existing != null && existing.active_for_id(unchecked((long)authored.GetInstanceId())))
            return authored;
        if (force_copy)
        {
            var seen = new System.Collections.Generic.HashSet<ulong>();
            while (existing != null && seen.Add(authored.GetInstanceId()))
            {
                var original = existing.authoring_source();
                if (original == null)
                    break;
                authored = original;
                existing = Link(authored);
            }
        }

        var result = (ShaderMaterial)authored.Duplicate(false);
        var link = new TimelineMaterialBinding();
        result.SetMeta("kiwi_timeline_link", link);
        link.SetupWeak(WeakRef(authored)!, WeakRef(result)!,scatterClimate);
        return result;
    }

    public static long content_stamp(Variant value) => content_stamp(value, new Settings(), 0);
    public static long content_stamp(Variant value, Settings seen) => content_stamp(value, seen, 0);
    public static long content_stamp(Variant value, Settings seen, int depth)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.content_stamp(value, seen, depth, Revisions);
    }

    public static long world_stamp(Resource document)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.world_stamp(document, Revisions);
    }

    public static Godot.Environment? world_environment(Resource document)
    {
        using var operations = new EnvironmentAssetOperations();
        return operations.world_environment(document);
    }
}
