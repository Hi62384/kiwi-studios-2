using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

// Saved growth resources retain their legacy schema while all settings behavior
// runs here. Dictionaries remain shared with the resource, as in the editor.
public partial class SurfaceGrowthSettings : RefCounted
{
    private static Variant Get(Settings values, Variant key, Variant fallback = default) => values.TryGetValue(key, out var value) ? value : fallback;
    private static long Hash(Variant value) => unchecked((uint)GD.Hash(value));
    public Settings base_settings(GodotObject source)
    {
        var data = (KiwiSurfaceGrowthData)source;
        var style = data.growth_style?.values;
        using var input = new GArray { data.settings, style == null ? default(Variant) : Variant.From(style) };
        long signature = Hash(input);
        if (data.base_cache.Count == 0 || signature != data.base_signature)
        {
            var cache = data.settings.Duplicate();
            if (style != null) cache.Merge(style, true);
            data.base_signature = signature;
            data.base_cache = cache;
        }
        return data.base_cache;
    }
    public void prepare_regions(GodotObject source)
    {
        var data = (KiwiSurfaceGrowthData)source;
        // Refresh the style signature before testing the region cache: editing a
        // shared style must invalidate regions even without a geometry revision.
        var basis = base_settings(data);
        // Local style resources can be shared and edited without a revision
        // on this particular groom. Fingerprint the bounded region inputs
        // before returning from the cache.
        using var signatures = new GArray();
        var regions = data.regions;
        for (int index = 0; index < System.Math.Min(16, regions.Count); index++)
        {
            var region = regions[index];
            if (!Get(region, "enabled", true).AsBool()) continue;
            var style = Get(region, "style").As<KiwiGrowthStyle>()?.values;
            using var signature = new GArray { index, Get(region, "roots"), Get(region, "faces"), Get(region, "all", false),
                style == null ? default(Variant) : Variant.From(style) };
            signatures.Add(signature);
        }
        long regionSignature = Hash(signatures);
        if (data.region_revision == data.revision && data.region_base == data.base_signature && data.region_signature == regionSignature) return;
        data.region_revision = data.revision;
        data.region_base = data.base_signature;
        var roots = data.root_regions;
        roots.Clear();
        var regionSettings = data.region_settings;
        regionSettings.Clear();
        for (int index = 0; index < System.Math.Min(16, regions.Count); index++)
        {
            var region = regions[index];
            if (!Get(region, "enabled", true).AsBool()) continue;
            var style = Get(region, "style").As<KiwiGrowthStyle>()?.values;
            var settings = basis.Duplicate();
            if (style != null) settings.Merge(style, true);
            regionSettings[index] = settings;
            int[] ids = Get(region, "roots", System.Array.Empty<int>()).AsInt32Array();
            int[] faces = Get(region, "faces", System.Array.Empty<int>()).AsInt32Array();
            bool all = Get(region, "all", false).AsBool();
            foreach (int id in ids) roots[id] = index;
            if (faces.Length > 0 || all)
            {
                var faceSet = new System.Collections.Generic.HashSet<int>(faces);
                foreach (var root in data.roots)
                {
                    if (all || faceSet.Contains(root["face"].AsInt32())) roots[root["id"]] = index;
                }
            }
        }
        data.region_signature = regionSignature;
    }
    public Settings root_settings(GodotObject source, Settings root)
    {
        var data = (KiwiSurfaceGrowthData)source;
        prepare_regions(data);
        return data.root_regions.TryGetValue(root["id"], out var index) &&
            data.region_settings.TryGetValue(index, out var region) ? region.AsGodotDictionary() : data.base_cache;
    }
    public Material? region_material(GodotObject source, int index)
    {
        var data = (KiwiSurfaceGrowthData)source;
        if (index >= 0 && index < data.regions.Count && Get(data.regions[index], "material").As<KiwiGrowthMaterial>() is { } material)
            return material.material();
        return data.material;
    }
    public Settings defaults(int kind) => new()
    {
        ["type"] = kind, ["density"] = kind == 1 ? 120.0 : kind == 2 ? 12.0 : 35.0,
        ["length"] = kind == 1 ? .12 : kind == 2 ? .45 : .65, ["thickness"] = kind == 1 ? .008 : .012,
        ["seed"] = 31, ["quality"] = 1, ["shape"] = 0, ["curvature"] = .15, ["taper"] = .9,
        ["variation"] = .25, ["direction"] = Vector3.Down, ["direction_mode"] = 0, ["direction_blend"] = .4,
        ["orientation_variation"] = .15, ["width"] = .14, ["feather_type"] = 1, ["overlap"] = .3,
        ["shaft_width"] = .05, ["shaft_taper"] = 0.0, ["vane_cup"] = 0.0,
        ["arrangement"] = 0, ["rows"] = 4, ["spacing"] = 0.0, ["guard_hairs"] = .12,
        ["color"] = new Color(.28f, .12f, .055f), ["candidate_multiplier"] = 2.0
    };
}
