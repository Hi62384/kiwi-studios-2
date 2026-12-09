using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingMeshes : RefCounted
{
    private static readonly BuildingMeshCache Cache = new();

    public static KiwiModelMesh? mesh(string kind, GArray fields, Variant build) =>
        Cache.GetOrBuild(kind, fields, () => EngineVariantDispatch.InvokeCallable(build, new GArray()).As<Resource>()) as KiwiModelMesh;
    public static long memory_limit() => BuildingMeshCache.Limit;
    public static void clear() => BuildingMeshCache.ClearCache();
    public static Settings statistics() => Cache.statistics();
}

