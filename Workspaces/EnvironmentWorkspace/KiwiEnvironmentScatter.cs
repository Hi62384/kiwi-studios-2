using Godot;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiEnvironmentScatter : Resource
{
    private static readonly EnvironmentScatterOperations Operations = new();

    [Export] public string terrain_id { get; set; } = "";
    [Export] public GArray palette { get; set; } = new();
    [Export] public Rect2 region { get; set; } = new Rect2(-8,-8,16,16);
    [Export] public double density { get; set; } = .25;
    [Export(PropertyHint.Range,"0,1,0.01")] public float density_base_weight { get; set; } = 1;
    [Export] public GArray density_strokes { get; set; } = new();
    [Export] public double minimum_distance { get; set; } = 1.0;
    [Export] public long seed { get; set; } = 1;
    [Export] public Vector2 scale_range { get; set; } = new Vector2(.8f,1.2f);
    [Export] public Vector2 yaw_range { get; set; } = new Vector2(-180,180);
    [Export] public bool align_normal { get; set; } = true;
    [Export] public Vector2 height_range { get; set; } = new Vector2(-10000,10000);
    [Export] public Vector2 slope_range { get; set; } = new Vector2(0,60);
    [Export(PropertyHint.Enum, "None,Erosion,Deposition,Water accumulation")] public int terrain_erosion_filter { get; set; }
    [Export] public Vector2 terrain_erosion_range { get; set; } = new Vector2(0,1000000);
    [Export] public float terrain_erosion_falloff { get; set; }
    [Export] public int budget { get; set; } = 10000;
    [Export] public GArray paint_regions { get; set; } = new();
    [Export] public GArray erase_regions { get; set; } = new();
    [Export] public GArray exclude_polygons { get; set; } = new();
    [Export] public GArray include_polygons { get; set; } = new();
    [Export] public double exclusion_margin { get; set; } = 0.0;
    [Export] public double patch_scale { get; set; } = 0.0;
    [Export] public double patch_strength { get; set; } = 0.0;
    [Export] public bool use_anchors { get; set; } = false;
    [Export] public GArray anchor_points { get; set; } = new();
    [Export] public string[] anchor_ids { get; set; } = System.Array.Empty<string>();
    [Export(PropertyHint.Enum, "Terrain height,Offset from terrain,Authored anchor height")] public int anchor_height_mode { get; set; } = 0;
    [Export] public bool collisions { get; set; } = false;
    [Export] public double render_cluster_size { get; set; } = 0.0;
    [Export] public double render_distance { get; set; } = 0.0;
    [Export] public bool lod_enabled { get; set; } = false;
    [Export] public double lod_bias { get; set; } = 1.0;
    [Export] public bool stream_instances { get; set; } = false;
    [Export] public string[] biome_ids { get; set; } = System.Array.Empty<string>();
    [Export] public double minimum_biome_weight { get; set; } = .05;
    [Export] public int cluster_count { get; set; } = 0;
    [Export] public double cluster_radius { get; set; } = 4.0;
    [Export] public Vector2 temperature_range { get; set; } = new Vector2(-10000,10000);
    [Export] public Vector2 humidity_range { get; set; } = new Vector2(0,1);
    [Export] public Vector2 shore_range { get; set; } = new Vector2(0,1000000);
    [Export] public Vector2 water_depth_range { get; set; } = new Vector2(0,1000000);
    [Export(PropertyHint.Enum, "Any ground,Base ground,Painted ground")] public int ground_filter { get; set; }
    [Export] public float ground_coverage { get; set; } = .5f;
    [Export] public Vector2 sunlight_range { get; set; } = new(0, 1);
    [Export] public string ecology_layer { get; set; } = "";
    [Export(PropertyHint.Enum, "Avoid nearby,Prefer nearby,Prefer canopy shade,Avoid canopy shade,Root competition,Root facilitation")] public int ecology_mode { get; set; }
    internal const int RootCompetition = 4;
    internal bool UsesCanopy => ecology_mode is 2 or 3;
    [Export] public float ecology_radius { get; set; } = 2;
    [Export] public float canopy_height { get; set; } = 3;
    [Export] public float ecology_strength { get; set; } = 1;
    // Keep the original single relationship fields for existing resources.
    // Additional companion rules are independent and combined multiplicatively.
    [Export] public GArray ecology_relations { get; set; } = new();
    internal const int MaxExtraRelations = 7;
    internal const int RootFacilitation = 5;
    internal ScatterRelation PrimaryRelation => new(ecology_layer,ecology_mode,ecology_radius,ecology_strength,canopy_height);
    internal IEnumerable<ScatterRelation> Relations(bool activeOnly=true)
    {
        var primary=PrimaryRelation;
        if(activeOnly?primary.Active:primary.Layer.Length>0)yield return primary;
        foreach(var value in ecology_relations)
        {
            if(value.VariantType!=Variant.Type.Dictionary)continue;
            using var entry=value.AsGodotDictionary();
            var rule=ScatterRelation.From(entry);
            if(activeOnly?rule.Active:rule.Layer.Length>0)yield return rule;
        }
    }
    internal string[] Dependencies(bool activeOnly=true) => Relations(activeOnly).Select(rule=>rule.Layer).Distinct(System.StringComparer.Ordinal).ToArray();
    internal void RemapEcology(System.Func<string,string> remap)
    {
        ecology_layer=remap(ecology_layer);
        var next=new GArray();
        foreach(var value in ecology_relations)
        {
            if(value.VariantType!=Variant.Type.Dictionary)continue;
            using var entry=value.AsGodotDictionary().Duplicate();
            string layer=entry.GetValueOrDefault("layer","").AsString();
            string mapped=remap(layer);
            if(layer.Length>0&&mapped.Length==0)continue;
            entry["layer"]=mapped;next.Add(entry);
        }
        ecology_relations=next;
    }
    [Export] public Settings overrides { get; set; } = new();
    [Export(PropertyHint.Enum, "Terrain,Cave floor,Cave ceiling,Cave wall,Mesh snapshot")] public int surface_domain { get; set; } = 0;
    [Export(PropertyHint.Enum, "Random / spaced,Jittered grid")] public int distribution_mode { get; set; }
    [Export] public double grid_spacing { get; set; } = 2;
    [Export(PropertyHint.Range,"0,1,0.01")] public float grid_jitter { get; set; } = .35f;
    // Captured in layer-local coordinates, not a reference to mutable editor nodes.
    [Export] public Vector3[] mesh_surface_faces { get; set; } = System.Array.Empty<Vector3>();
    [Export] public string mesh_surface_name { get; set; } = "";
    internal bool GridActive => distribution_mode == 1 && surface_domain == 0 && !use_anchors;
    internal bool MeshSurface => surface_domain == 4;

    // Called by the instance editor; the environment session owns undo history.
    public bool lock_instance(string identity, Transform3D pose, int paletteIndex)
    {
        if (string.IsNullOrWhiteSpace(identity) || paletteIndex < 0 || paletteIndex >= palette.Count ||
            !pose.IsFinite() || System.Math.Abs(pose.Basis.Determinant()) < 1e-8f) return false;
        using var entry = overrides.GetValueOrDefault(identity, new Settings()).AsGodotDictionary().Duplicate();
        if (entry.GetValueOrDefault("promotion_id", "").AsString().Length > 0) return false;
        entry["transform"] = pose;
        entry["palette"] = paletteIndex;
        entry["locked"] = true;
        entry.Remove("deleted");
        entry.Remove("reserve_slot");
        overrides[identity] = entry;
        return true;
    }

    public long signature() => Operations.signature(this);

    public string[] validate() => Operations.validate(this);

    public long render_signature() => Operations.render_signature(this);

    public Settings _mask_index() => Operations.mask_index(this);

    public int _unique_anchor_count() => Operations.unique_anchor_count(this);

    public bool _excluded(Vector2 point, Settings index) => Operations.excluded(this, point, index);

    public Settings _cave_surface(Resource terrain, RandomNumberGenerator rng, GArray caves) => Operations.cave_surface(this, terrain, rng, caves);

    public static double _cave_distance(Vector3 point, GArray caves) => Operations.cave_distance(point, caves);

    public Settings generate(Resource? terrain) => generate(terrain, default);
    public Settings generate(Resource? terrain, Variant cancel) =>
        Operations.generate(this, terrain, new Settings { ["enabled"] = cancel.VariantType == Variant.Type.Callable, ["callback"] = cancel });
}
