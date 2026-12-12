using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using Topology = ModelGeometryOperations.Topology;

public partial class ModelNaturalGenerator : RefCounted
{
    private const int MaxVertices = 200000;
    internal const long CacheBytes = 67108864;
    private static readonly object CacheLock = new();
    private static readonly Dictionary<long, (Settings Result, long Bytes)> Cache = new();
    private static long _cacheBytes;
    private readonly ModelNaturalSettings _settings = new();
    private readonly ModelMeshOperations _meshes = new();
    private sealed class Build
    {
        internal readonly Topology Mesh = new() { Smooth = true };
        internal readonly Godot.Collections.Array<Settings> Graph = new(), Leaves = new();
        internal readonly Func<bool> Cancel;
        internal ModelNaturalLeafMesh? CustomLeaf { get; set; }
        internal Build(Func<bool> cancel) { Cancel = cancel; }
        internal bool Stop() => Mesh.Points.Count > MaxVertices || Cancel();
        internal void AddLeaf(Settings settings, Vector3 position, Vector3 direction, float size,
            (float Width, int Style, float Curvature) profile)
        {
            if (CustomLeaf != null)
                CustomLeaf.Append(Mesh, position, direction, size, Mathf.Clamp(F(settings, "leaf_width", 1), .05f, 3));
            else if (profile.Style == 4)
                ModelNaturalGeometry.CompoundLeaf(Mesh, position, direction, size, profile.Width, profile.Curvature);
            else
                ModelNaturalGeometry.Leaf(Mesh, position, direction, size, profile.Width, 1, profile.Style, profile.Curvature);
        }
    }
    private static float F(Settings p, string key, float fallback = 0) => p.TryGetValue(key, out var value) ? value.AsSingle() : fallback;
    private static int I(Settings p, string key, int fallback = 0) => p.TryGetValue(key, out var value) ? value.AsInt32() : fallback;
    private static bool Conifer(string name) => name == "Pine" || name == "Spruce" || name == "Fir";
    private static Settings Cancelled() => new() { ["mesh"] = default(Variant), ["cancelled"] = true, ["error"] = "Generation cancelled." };
    private Settings Copy(Settings source) { var copy = source.Duplicate(true); copy["mesh"] = _meshes.copy_mesh(source["mesh"].As<Resource>()); return copy; }
    public static void ClearCache()
    {
        lock (CacheLock)
        {
            foreach (var entry in Cache.Values) { entry.Result.Clear(); entry.Result.Dispose(); }
            Cache.Clear(); _cacheBytes = 0;
        }
    }
    public Settings cache_info() { lock (CacheLock) return new Settings { ["bytes"] = _cacheBytes, ["entries"] = Cache.Count }; }
    public Settings generate(string kind, Settings settings, GodotObject? cancellation) => Generate(kind, settings, () => cancellation != null && cancellation.Call("cancelled").AsBool());
    internal Settings Generate(string kind, Settings settings, Func<bool> cancel)
    {
        var p = _settings.defaults(kind); p.Merge(settings, true); if (cancel()) return Cancelled();
        // Public generator inputs and loaded documents are not limited by inspector widgets.
        foreach (var (field, min, max) in new (string, double, double)[]
        {
            ("height", .02, 200), ("radius", .005, 30), ("length", .05, 1.5), ("angle", .1, 2),
            ("curve", 0, 1), ("droop", 0, 1), ("lean", -1, 1), ("taper", .1, .98),
            ("foliage", 0, 3), ("leaf_size", .01, 2), ("irregularity", 0, .8),
            ("leaf_width", .05, 3), ("leaf_curvature", -3, 3), ("leaf_tip_bias", 0, 1),
            ("leaf_branch_alignment", 0, 1), ("leaf_pitch_variation", 0, 2),
            ("crown_start", -1, .95), ("crown_height", .25, 2), ("crown_width", .2, 2.5),
            ("crown_asymmetry", 0, .8), ("crown_direction", -360, 360), ("crown_variation", 0, .6),
            ("crown_density", 0, 2), ("canopy_clump_size", .25, 2),
            ("blade_width", .1, 4), ("petal_size", .1, 3), ("petal_curvature", -3, 3),
            ("petal_width", .1, 1.5), ("stem_curve", 0, 1), ("center_size", .2, 2), ("flower_color_variation", 0, 1),
            ("angularity", 0, 1), ("fracture_depth", 0, .4), ("layering", 0, .5)
        })
        {
            if (!p.TryGetValue(field, out var value)) continue;
            if (value.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !double.IsFinite(value.AsDouble()))
                return new Settings { ["mesh"] = default(Variant), ["cancelled"] = false, ["error"] = $"Natural source parameter {field} must be finite." };
            p[field] = Math.Clamp(value.AsDouble(), min, max);
        }
        p["height"] = Math.Clamp(p["height"].AsDouble(), .02, 200); p["radius"] = Math.Clamp(p["radius"].AsDouble(), .005, 30);
        foreach (var (key, minimum, maximum) in new[] { ("segments", 4, 16), ("levels", 0, 3), ("branches", 1, kind=="Plant / Grass"?64:16), ("detail", 6, 32), ("roots", 0, 16),
            ("shrub_style",0,6),("grass_style",0,4),("petal_count",3,32),("bud_count",0,4),("crystal_count",1,12),("fracture_count",0,8) }) p[key] = Mathf.Clamp(I(p, key), minimum, maximum);
        long keyHash = new EnvironmentDataHash().value( new Godot.Collections.Array { kind, p });
        lock (CacheLock) if (Cache.TryGetValue(keyHash, out var cached)) { var copy = Copy(cached.Result); return cancel() ? Cancelled() : copy; }
        using var rng = new RandomNumberGenerator { Seed = (ulong)p["seed"].AsInt64() }; var build = new Build(cancel); string name = kind.Contains(" / ") ? kind.Split(" / ")[1] : "";
        if (kind.StartsWith("Tree", StringComparison.Ordinal) && p.TryGetValue("custom_leaf", out var authored) &&
            authored.VariantType == Variant.Type.Dictionary)
        {
            using var custom = authored.AsGodotDictionary();
            build.CustomLeaf = ModelNaturalLeafMesh.Read(custom);
            if (build.CustomLeaf == null)
                return new Settings { ["mesh"] = default(Variant), ["cancelled"] = false, ["error"] = "The custom leaf mesh is invalid." };
        }
        if(name=="Crystal") Crystal(build,p,rng);
        else if(name=="Cave column") CaveColumn(build,p,rng);
        else if(name is "Broken branch" or "Fallen tree" or "Branch pile" or "Leaf litter" or "Dead plant") Debris(build,name,p,rng);
        else if (kind.StartsWith("Rock", StringComparison.Ordinal) || name == "Stalactite" || name == "Stalagmite") Rock(build, build.Mesh, name, p, rng);
        else if (kind.StartsWith("Plant", StringComparison.Ordinal)) Plant(build, name, p, rng); else Tree(build, name, p, rng);
        if (p.TryGetValue("_error", out var error)) return new Settings { ["mesh"] = default(Variant), ["cancelled"] = false, ["error"] = error };
        if (cancel()) return Cancelled(); if (build.Mesh.Points.Count > MaxVertices) return new Settings { ["mesh"] = default(Variant), ["cancelled"] = false, ["error"] = "Natural geometry budget exceeded. Reduce branch levels, density or detail." };
        var mesh = build.Mesh; for (int f = mesh.Faces.Count - 1; f >= 0; f--) if (mesh.Faces[f].Length == 0) { mesh.Faces.RemoveAt(f); mesh.Uv.RemoveAt(f); mesh.Materials.RemoveAt(f); }
        var result = new Settings { ["mesh"] = mesh.Build(), ["branches"] = build.Graph, ["attachments"] = build.Leaves, ["settings"] = p, ["signature"] = keyHash, ["version"] = 1 };
        long bytes = mesh.Points.Count * 12L + mesh.Materials.Count * 4L + build.Leaves.Count * 96L + build.Graph.Count * 512L + mesh.Faces.Sum(face => face.Length * 12L);
        if (bytes <= CacheBytes)
        {
            var stored = Copy(result); lock (CacheLock)
            {
                if (Cache.Remove(keyHash, out var old)) { _cacheBytes -= old.Bytes; old.Result.Clear(); old.Result.Dispose(); }
                while (Cache.Count > 0 && (_cacheBytes + bytes > CacheBytes || Cache.Count >= 24)) { long oldest = Cache.Keys.First(); var evicted = Cache[oldest]; _cacheBytes -= evicted.Bytes; Cache.Remove(oldest); evicted.Result.Clear(); evicted.Result.Dispose(); }
                Cache[keyHash] = (stored, bytes); _cacheBytes += bytes;
            }
        }
        return result;
    }
}
