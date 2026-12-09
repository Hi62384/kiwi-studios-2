using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiSurfaceGrowthInstance : MeshInstance3D
{
    private readonly GrowthInstanceRuntime _operations = new();

    public KiwiSurfaceGrowthData? data { get; set; }
    public Skeleton3D? growth_skeleton { get; set; }
    public long pose_signature { get; set; } = 0;
    public KiwiGrowthGpuAttachment gpu { get; set; } = new();
    public long gpu_bones_key { get; set; } = 0;
    public Vector3[] gpu_points { get; set; } = Array.Empty<Vector3>();
    public ShaderMaterial? appearance_instance { get; set; }
    public long appearance_key { get; set; } = -1;
    public Resource? appearance_source { get; set; }

    public override void _Process(double delta) => update_growth();

    public Material? base_override() => _operations.base_override(this);
    public void set_growth_time(double time) => _operations.set_growth_time(this, time);
    public void configure(KiwiModelComponent component, bool independent) => _operations.configure(this, component, independent);
    public void configure(KiwiModelComponent component) => configure(component, false);
    public void update_growth() => _operations.update_growth(this);
    public void update_lod() => _operations.update_lod(this);
}
