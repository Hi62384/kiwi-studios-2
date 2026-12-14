using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldTerrainFieldOperations : RefCounted
{
    internal const long CacheLimit = 32L * 1024 * 1024;
    private const int CacheEntries = 8;
    private static long Hash(Variant value) => unchecked((uint)GD.Hash(value));
    internal static long Signature(Resource source)
    {
        using var values = new GArray { source.Call("signature"), source.Get("water_key"), source.Get("water_delta") };
        return Hash(values);
    }
    public long signature(Resource source) => Signature(source);
    private static Settings Result(string error, WorldTerrainField? field = null) =>
        new() { ["error"] = error, ["field"] = field != null ? Variant.From(field) : default };

    internal static long CacheBytes(Settings cache)
    {
        long bytes = 0;
        foreach (var value in cache.Values)
            if (value.As<WorldTerrainField>() is { } field) bytes += field.SampleBytes;
        return bytes;
    }

    // Eviction drops only the cache's reference. Active generation workers
    // may still own an immutable older snapshot and must remain unaffected.
    internal static void StoreCached(Settings cache, long key, WorldTerrainField field, long budget = CacheLimit)
    {
        cache.Remove(key);
        if (field.SampleBytes > budget) return;
        long bytes = CacheBytes(cache);
        while (cache.Count > 0 && (cache.Count >= CacheEntries || bytes + field.SampleBytes > budget))
        {
            var oldest = cache.Keys.First();
            if (cache[oldest].As<WorldTerrainField>() is { } evicted) bytes -= evicted.SampleBytes;
            cache.Remove(oldest);
        }
        cache[key] = field;
    }

    public Settings capture(RefCounted session, string id, Resource source, Settings cache)
    {
        string terrainId = source.Get("terrain_id").AsString();
        if (terrainId.Length == 0) return Result("");
        if (session is not KiwiEnvironmentSession editor) return Result("Open an environment before sampling its terrain.");
        using var info = KiwiWorldTerrain.context(editor, id, source);
        string error = info["error"].AsString();
        if (error.Length > 0) return Result(error);
        if (info["terrain"].As<KiwiEnvironmentTerrain>() is not { } terrain) return Result("The terrain reference is invalid.");
        var toGround = info["to_ground"].AsTransform3D();
        var toWorld = info["to_world"].AsTransform3D();
        long sourceKey = Signature(terrain), revision = terrain.revision;
        using var snapshotFields = new GArray { sourceKey, toGround, toWorld, id, terrainId };
        long snapshotKey = Hash(snapshotFields);
        using var cacheFields = new GArray { unchecked((long)terrain.GetInstanceId()), snapshotKey, revision };
        long cacheKey = Hash(cacheFields);
        bool wet = terrain.hydrology != null && terrain.hydrology.Get("enabled").AsBool();
        if (wet && !terrain.water_valid()) return Result("Wait for terrain and water generation to finish before updating this world.");
        // Hashes are cache hints, not identity. Reject a colliding entry that
        // belongs to another terrain, world, revision or coordinate system.
        if (cache.TryGetValue(cacheKey, out var existing) && existing.As<WorldTerrainField>() is { } cached &&
            cached.InputInstanceId == terrain.GetInstanceId() && cached.InputRevision == revision &&
            cached.source_signature == sourceKey && cached.root_id == id && cached.terrain_id == terrainId &&
            cached.to_ground == toGround && cached.to_world == toWorld)
            return Result("", cached);

        var native = terrain.CaptureNativeHeights();
        var field = new WorldTerrainField
        {
            key = snapshotKey, root_id = id, terrain_id = terrainId, InputInstanceId = terrain.GetInstanceId(),
            InputRevision = revision, source_signature = sourceKey, to_ground = toGround, to_world = toWorld,
            dimensions = terrain.dimensions, resolution = Math.Min(129, native.Resolution),
            native_resolution = native.Resolution, native_base = native.Base,
            native_edits = native.Edits, native_water = native.Water
        };
        var samples = new float[field.resolution * field.resolution];
        for (int z = 0; z < field.resolution; z++)
            for (int x = 0; x < field.resolution; x++)
            {
                var point = new Vector2(x, z) / (field.resolution - 1) * (field.native_resolution - 1);
                var cell = new Vector2I((int)Math.Floor(point.X), (int)Math.Floor(point.Y));
                var f = point - (Vector2)cell;
                samples[x + z * field.resolution] = (float)Mathf.Lerp(
                    Mathf.Lerp(field._sample_height(cell.X, cell.Y), field._sample_height(cell.X + 1, cell.Y), f.X),
                    Mathf.Lerp(field._sample_height(cell.X, cell.Y + 1), field._sample_height(cell.X + 1, cell.Y + 1), f.X), f.Y);
            }
        field.heights = samples;
        int count = native.Resolution * native.Resolution;
        if (wet && terrain.water_data.TryGetValue("levels", out var levels) && terrain.water_data.TryGetValue("depth", out var depths))
        {
            var levelData = levels.AsFloat32Array();
            var depthData = depths.AsFloat32Array();
            if (levelData.Length == count && depthData.Length == count)
            {
                field.water_resolution = native.Resolution;
                field.water_levels = levelData;
                field.water_depths = depthData;
            }
        }
        StoreCached(cache, cacheKey, field);
        return Result("", field);
    }
}
