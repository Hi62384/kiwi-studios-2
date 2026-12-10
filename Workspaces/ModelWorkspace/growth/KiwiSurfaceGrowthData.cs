using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiSurfaceGrowthData : Resource
{
    [Export] public string source_id { get; set; } = "";
    [Export] public Settings settings { get; set; } = new();
    [Export] public int[] faces { get; set; } = Array.Empty<int>();
    [Export] public Godot.Collections.Array<Settings> roots { get; set; } = new();
    [Export] public long topology { get; set; } = 0;
    [Export] public Vector3[] source_points { get; set; } = Array.Empty<Vector3>();
    [Export] public Godot.Collections.Array<Settings> surface_triangles { get; set; } = new();
    // Compact full-surface topology for collision and occlusion, including
    // faces outside the growth mask. Older resources may rebuild on prepare.
    [Export] public int[] collision_indices { get; set; } = Array.Empty<int>();
    [Export] public Godot.Collections.Array<Settings> source_weights { get; set; } = new();
    [Export] public Skin? source_skin { get; set; } = null;
    [Export] public long rigid_bone { get; set; } = -1;
    [Export] public Transform3D rigid_offset { get; set; } = Transform3D.Identity;
    [Export] public Transform3D source_to_rig { get; set; } = Transform3D.Identity;
    [Export] public Settings groom { get; set; } = new();
    [Export] public bool groom_enabled { get; set; } = true;
    [Export] public Godot.Collections.Array<Settings> groom_layers { get; set; } = new();
    [Export] public Settings guides { get; set; } = new();
    [Export] public int[] protected_faces { get; set; } = Array.Empty<int>();
    [Export] public long generation_key { get; set; } = 0;
    [Export] public string error { get; set; } = "";
    [Export] public bool source_valid { get; set; } = true;
    [Export] public KiwiGrowthMaterial? appearance { get; set; } = null;
    [Export] public KiwiGrowthStyle? growth_style { get; set; } = null;
    [Export] public Settings rendering { get; set; } = new() { ["automatic_lod"] = true, ["near"] = 4.0, ["far"] = 16.0, ["minimum_density"] = 0.15 };
    [Export] public Godot.Collections.Array<Settings> brush_presets { get; set; } = new();
    [Export] public Settings individual { get; set; } = new();
    [Export] public Godot.Collections.Array<Settings> regions { get; set; } = new();
    public Settings root_regions { get; set; } = new();
    public Settings region_settings { get; set; } = new();
    public long region_revision { get; set; } = -1;
    public long region_base { get; set; } = 0;
    public long region_signature { get; set; } = 0;
    public Settings surface_regions { get; set; } = new();
    public double lod_density { get; set; } = 1.0;
    public double lod_upper { get; set; } = 1.0;
    public long lod_detail { get; set; } = 0;
    public bool render_final { get; set; } = false;
    public Settings base_cache { get; set; } = new();
    public long base_signature { get; set; } = 0;
    public Settings motion_guides { get; set; } = new();
    public Settings motion_weights { get; set; } = new();
    public double motion_influence { get; set; } = 1.0;
    public long motion_binding { get; set; } = 0;
    public bool gpu_motion { get; set; } = false;
    public long revision { get; set; } = 0;
    public long generated_usec { get; set; } = 0;
    public long groom_usec { get; set; } = 0;
    public Settings candidate_grid { get; set; } = new();
    public double grid_size { get; set; } = .25;
    public ArrayMesh? render_cache { get; set; } = null;
    public long render_key { get; set; } = 0;
    public Settings pending { get; set; } = new();
    public Settings effective { get; set; } = new();
    public long effective_revision { get; set; } = -1;
    public Settings chunks { get; set; } = new();
    public long chunk_signature { get; set; } = 0;
    public long chunk_revision { get; set; } = -1;
    public Settings dirty_chunks { get; set; } = new();
    public Settings surface_chunks { get; set; } = new();
    public Material? material { get; set; } = null;
    public long chunk_builds { get; set; } = 0;
    private readonly SurfaceGrowthGeometry _operations = new();
    public KiwiSurfaceGrowthData copy_data() => (KiwiSurfaceGrowthData)_operations.copy_data(this);
}
