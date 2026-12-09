using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class GrowthInstanceRuntime : RefCounted
{
    private readonly SurfaceGrowthGeometry _geometry = new();
    private readonly SurfaceGrowthSettings _settings = new();
    private readonly GrowthGpuRuntime _gpu = new();
    private static Variant Get(Settings values, Variant key, Variant fallback = default) => values.TryGetValue(key, out var value) ? value : fallback;
    private static long Hash(Variant value) => unchecked((uint)GD.Hash(value));
    private static bool HasRegions(KiwiSurfaceGrowthData data) => data.regions.Count > 0;
    public Material? base_override(MeshInstance3D mesh)
    {
        if (mesh is not KiwiSurfaceGrowthInstance instance || instance.data?.appearance is not { } appearance) return null;
        var source = appearance.material();
        if (source is not ShaderMaterial material) return source;
        var copy = instance.appearance_instance ??= new ShaderMaterial();
        if (copy.Shader != material.Shader) { copy.Shader = material.Shader; instance.appearance_key = -1; }
        if (instance.appearance_source != appearance || instance.appearance_key != appearance.runtime_key)
        {
            foreach (var row in material.Shader!.GetShaderUniformList()) { var property = row.AsGodotDictionary(); StringName name = property["name"].AsStringName(); copy.SetShaderParameter(name, material.GetShaderParameter(name)); }
            copy.SetMeta("kiwi_time_uniform", material.GetMeta("kiwi_time_uniform", ""));
            instance.appearance_source = appearance;
            instance.appearance_key = appearance.runtime_key;
        }
        return copy;
    }
    public void set_growth_time(MeshInstance3D instance, double time)
    {
        void Set(Material? material)
        {
            if (material is not ShaderMaterial shader) return; string uniform = shader.GetMeta("kiwi_time_uniform", "").AsString(); if (uniform.Length > 0) shader.SetShaderParameter(uniform, time);
        }
        if (instance.MaterialOverride != null) Set(instance.MaterialOverride);
        else if (instance.Mesh != null) for (int surface = 0; surface < instance.Mesh.GetSurfaceCount(); surface++) Set(instance.GetSurfaceOverrideMaterial(surface) ?? instance.Mesh.SurfaceGetMaterial(surface));
    }
    public void configure(MeshInstance3D mesh, Resource component, bool independent)
    {
        if (mesh is not KiwiSurfaceGrowthInstance instance || component is not KiwiModelComponent { growth: { } growth }) return;
        var data = independent ? growth.copy_data() : growth;
        instance.data = data;
        instance.pose_signature = 0;
        instance.gpu_bones_key = 0;
        instance.gpu_points = Array.Empty<Vector3>();
        instance.Mesh = _geometry.render(data, Array.Empty<Vector3>());
        instance.Layers = 1;
    }
    public void update_lod(MeshInstance3D mesh)
    {
        if (mesh is not KiwiSurfaceGrowthInstance { data: { } data } instance) return;
        var appearance = data.appearance; var rendering = data.rendering;
        bool final = instance.IsInsideTree() && instance.GetViewport().GetMeta("kiwi_final_growth", false).AsBool();
        data.render_final = final;
        double density = 1; int detail = 0;
        if (instance.IsInsideTree() && Get(rendering, "automatic_lod", true).AsBool() && appearance != null && appearance.mode != 2 && !final)
        {
            var camera = instance.GetViewport().GetCamera3D(); if (camera != null)
            {
                double near = Get(rendering, "near", 4.0).AsDouble(), far = Get(rendering, "far", 16.0).AsDouble();
                double minimum = Get(rendering, "minimum_density", .15).AsDouble();
                near = double.IsFinite(near) ? Math.Max(.1, near) : 4;
                far = double.IsFinite(far) ? Math.Max(near + .1, far) : Math.Max(near + .1, 16);
                minimum = double.IsFinite(minimum) ? Math.Clamp(minimum, .05, 1) : .15;
                float distance = camera.GlobalPosition.DistanceTo(instance.GlobalPosition);
                double progress = float.IsFinite(distance) ? Mathf.SmoothStep(near, far, distance) : 0;
                density = Mathf.Lerp(1, minimum, progress); detail = progress < .3 ? 0 : progress < .8 ? 1 : 2;
            }
        }
        if (appearance?.mode == 1) density *= .55;
        data.lod_density = density;
        data.lod_upper = Math.Min(1, Math.Ceiling((density + .05) * 4) / 4);
        data.lod_detail = detail;
        void Uniforms(ShaderMaterial material) { material.SetShaderParameter("lod_density", density); material.SetShaderParameter("coverage_scale", Math.Min(4, 1 / Math.Sqrt(density))); }
        if (appearance == null || appearance.mode == 2) return;
        if (instance.MaterialOverride is ShaderMaterial shader) Uniforms(shader);
        if (HasRegions(data))
            for (int region = -1; region < data.regions.Count; region++)
                if (_settings.region_material(data, region) is ShaderMaterial material && material.Shader == appearance.runtime?.Shader) Uniforms(material);
    }
    public void update_growth(MeshInstance3D mesh)
    {
        if (mesh is not KiwiSurfaceGrowthInstance { data: { } data } instance) return;
        if (data.appearance != null) instance.MaterialOverride = HasRegions(data) ? null : base_override(instance);
        update_lod(instance); var skeleton = instance.growth_skeleton; if (!GodotObject.IsInstanceValid(skeleton)) skeleton = null;
        var gpu = instance.gpu;
        bool skinning = skeleton != null && data.source_skin != null && data.source_weights.Count > 0 && data.rigid_bone < 0;
        bool useGpu = DisplayServer.GetName() != "headless" && data.roots.Count >= Get(data.rendering, "gpu_threshold", 3000).AsInt32() &&
            _gpu.supports(data) && (skinning || data.motion_guides.Count > 0);
        if (data.gpu_motion && !useGpu && instance.Mesh != null)
            for (int surface = 0; surface < instance.Mesh.GetSurfaceCount(); surface++) instance.SetSurfaceOverrideMaterial(surface, null);
        if (data.gpu_motion != useGpu) instance.pose_signature = 0;
        data.gpu_motion = useGpu;
        int rigidBone = (int)data.rigid_bone;
        GArray Poses(Skeleton3D rig) { var poses = new GArray(); for (int i = 0; i < rig.GetBoneCount(); i++) poses.Add(rig.GetBoneGlobalPose(i)); return poses; }
        long skinKey = 0;
        if (skinning && data.source_skin is Skin skin)
        {
            // Bind poses may be edited on the same Skin resource, so object
            // identity and skeleton poses alone are not a sufficient key.
            using var binds = new GArray();
            for (int i = 0; i < skin.GetBindCount(); i++)
            { binds.Add(skin.GetBindBone(i)); binds.Add(skin.GetBindName(i)); binds.Add(skin.GetBindPose(i)); }
            skinKey = Hash(binds);
        }
        if (useGpu)
        {
            if (skeleton != null) instance.GlobalTransform = rigidBone >= 0 && rigidBone < skeleton.GetBoneCount() ? skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(rigidBone) * data.rigid_offset : skeleton.GlobalTransform;
            if (skinning)
            {
                using var poses = Poses(skeleton!);
                // A stationary rig still needs a fresh pose when weights or
                // the source skin change during editing.
                using var input = new GArray { poses, data.source_points, data.revision, skinKey };
                long key = Hash(input);
                if (key != instance.gpu_bones_key || instance.gpu_points.Length == 0)
                { instance.gpu_bones_key = key; instance.gpu_points = _geometry.posed_points(data, skeleton); }
            }
            else instance.gpu_points = data.source_points;
            _gpu.update(gpu, instance, instance.gpu_points, skinning);
            instance.Mesh = _geometry.render(data, Array.Empty<Vector3>()); _gpu.bind_regions(gpu, instance, true); return;
        }
        instance.CustomAabb = new Aabb();
        void Bind() { if (HasRegions(data)) _gpu.bind_regions(gpu, instance, false); }
        if (skeleton == null) { instance.Mesh = _geometry.render(data, Array.Empty<Vector3>()); Bind(); return; }
        if (rigidBone >= 0 && rigidBone < skeleton.GetBoneCount()) { instance.GlobalTransform = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(rigidBone) * data.rigid_offset; instance.Mesh = _geometry.render(data, Array.Empty<Vector3>()); Bind(); return; }
        using var sample = Poses(skeleton);
        using var keyInput = new GArray { sample, data.revision, skinKey, data.settings, data.groom_enabled, data.motion_guides,
            data.lod_upper, data.lod_detail, data.render_final };
        // Paused poses still need to reflect authored styles and directed
        // simulation influence changes. Hash only the bounded style signatures,
        // not a copy of the entire root dictionary.
        _settings.prepare_regions(data);
        keyInput.Add(data.base_signature); keyInput.Add(data.region_signature);
        keyInput.Add(data.generation_key); keyInput.Add(data.motion_binding); keyInput.Add(data.motion_influence);
        keyInput.Add(data.gpu_motion);
        long poseKey = Hash(keyInput); instance.GlobalTransform = skeleton.GlobalTransform;
        if (poseKey == instance.pose_signature) { Bind(); return; }
        instance.pose_signature = poseKey; instance.Mesh = _geometry.render(data, _geometry.posed_points(data, skeleton)); Bind();
    }
}
