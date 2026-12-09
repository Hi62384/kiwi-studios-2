using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGrowthGpuAttachment : RefCounted
{
    private readonly GrowthGpuRuntime _operations = new();

    public ShaderMaterial? material { get; set; }
    public long base_key { get; set; } = -1;
    public long roots_key { get; set; } = 0;
    public long binding_key { get; set; } = 0;
    public long source_key { get; set; } = 0;
    public long motion_key { get; set; } = 0;
    public Settings textures { get; set; } = new();
    public GArray guide_ids { get; set; } = new();
    public int uploads { get; set; } = 0;
    public long uploaded_bytes { get; set; } = 0;
    public Aabb bounds { get; set; } = new();
    public Settings regional { get; set; } = new();
    public double growth_extent { get; set; } = .01;

    public static bool supports(KiwiSurfaceGrowthData data)
    {
        using var operations = new GrowthGpuRuntime();
        return operations.supports(data);
    }
    public Texture2D upload(string name, float[] values) => _operations.upload(this, name, values);
    public float[] point_table(Vector3[] points) => _operations.point_table(points);
    public void update(MeshInstance3D instance, Vector3[] posed, bool skinned) => _operations.update(this, instance, posed, skinned);
    public void bind_regions(MeshInstance3D instance, bool deformed) => _operations.bind_regions(this, instance, deformed);
    public void bind_regions(MeshInstance3D instance) => bind_regions(instance, true);
}
