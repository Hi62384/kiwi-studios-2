using Godot;
using System;
using System.Collections.Generic;

// Runtime-only material overrides. Never edit or replace the authored source
// resource. Custom shader materials are intentionally left intact.
internal sealed class ParticleDissolveVisual
{
    private sealed class SpatialEntry
    {
        public MeshInstance3D Mesh = null!;
        public int Surface;
        public Material? Original;
        public ShaderMaterial Replacement = null!;
        public int Mode;
        public Material? Current() => Surface < 0 ? Mesh.MaterialOverride : Mesh.GetSurfaceOverrideMaterial(Surface);
        public void Set(Material? material)
        {
            if (Surface < 0) Mesh.MaterialOverride = material;
            else if (Mesh.Mesh != null && Surface < Mesh.Mesh.GetSurfaceCount()) Mesh.SetSurfaceOverrideMaterial(Surface, material);
        }
    }
    private static readonly Dictionary<int, Shader> Shaders = new();
    private static readonly Dictionary<ulong, ParticleDissolveVisual> Owners = new();
    private readonly List<SpatialEntry> _entries = new();
    private ActorUIVisual? _canvas;
    private Material? _canvasOriginal;
    private ShaderMaterial? _canvasReplacement;
    private ulong _ownerId;

    private static Shader ShaderFor(int mode)
    {
        if (Shaders.TryGetValue(mode, out var shader)) return shader;
        const string common = """
            uniform float progress : hint_range(0.0,1.0) = 0.0;
            uniform float slice_low = 0.0;
            uniform float slice_high = 1.0;
            uniform vec3 slice_axis = vec3(0,1,0);
            uniform vec4 edge_color : source_color = vec4(1.0,0.35,0.05,1.0);
            uniform float edge_width = 0.03;
            uniform int dissolve_mode = 0;
            uniform int dissolve_seed = 0;
            uniform float noise_scale = 8.0;
            uniform float noise_mix = 0.45;
            uniform bool reverse_pattern = false;
            uniform bool canvas_source = false;
            uniform vec3 bounds_min = vec3(0.0);
            uniform vec3 bounds_size = vec3(1.0);
            uniform sampler2D dissolve_mask : hint_default_white, filter_nearest, repeat_disable;
            varying vec3 dissolve_local;
            float field_hash(ivec3 cell) {
                uint h = uint(cell.x)*374761393u ^ uint(cell.y)*668265263u ^ uint(cell.z)*2246822519u ^ uint(dissolve_seed)*3266489917u;
                h ^= h >> 16u; h *= 2146121005u; h ^= h >> 15u; h *= 2221713035u; h ^= h >> 16u;
                return float(h >> 8u)*(1.0/16777216.0);
            }
            float field_noise(vec3 p) {
                vec3 grid = p*noise_scale;
                ivec3 cell = ivec3(floor(grid));
                vec3 t = fract(grid);
                t = t*t*(3.0-2.0*t);
                float a = mix(mix(field_hash(cell),field_hash(cell+ivec3(1,0,0)),t.x),
                    mix(field_hash(cell+ivec3(0,1,0)),field_hash(cell+ivec3(1,1,0)),t.x),t.y);
                float b = mix(mix(field_hash(cell+ivec3(0,0,1)),field_hash(cell+ivec3(1,0,1)),t.x),
                    mix(field_hash(cell+ivec3(0,1,1)),field_hash(cell+ivec3(1,1,1)),t.x),t.y);
                return mix(a,b,t.z);
            }
            float field_threshold() {
                float plane = clamp((dot(dissolve_local,slice_axis)-slice_low)/max(0.00001,slice_high-slice_low),0.0,1.0);
                if (dissolve_mode == 0) { return plane; }
                vec3 p = clamp((dissolve_local-bounds_min)/max(bounds_size,vec3(0.00001)),vec3(0.0),vec3(1.0));
                float pattern = 0.0;
                if (dissolve_mode == 1 || dissolve_mode == 2) { pattern = field_noise(p); }
                else {
                    vec2 uv = canvas_source || abs(slice_axis.z)>0.5 ? p.xy : abs(slice_axis.x)>0.5 ? p.yz : p.xz;
                    ivec2 extent = textureSize(dissolve_mask,0);
                    ivec2 pixel = clamp(ivec2(uv*vec2(extent)),ivec2(0),extent-ivec2(1));
                    pattern = texelFetch(dissolve_mask,pixel,0).r;
                }
                if (reverse_pattern) { pattern = 1.0-pattern; }
                return dissolve_mode == 2 || dissolve_mode == 4 ? mix(plane,pattern,noise_mix) : pattern;
            }
            float dissolve_edge() {
                float f = field_threshold();
                if (progress >= 1.0 || (progress > 0.0 && f < progress)) { discard; }
                return progress > 0.0 ? 1.0-smoothstep(0.0,max(edge_width,0.00001),f-progress) : 0.0;
            }
            """;
        if (mode == 8)
        {
            shader = new Shader { Code = "shader_type canvas_item;\n" + common + """
                void vertex() { dissolve_local = vec3(VERTEX,0.0); }
                void fragment() {
                    float rim = dissolve_edge();
                    COLOR.rgb = mix(COLOR.rgb,edge_color.rgb,rim*edge_color.a);
                }
                """ };
        }
        else
        {
            string flags = (mode & 1) != 0 ? "cull_disabled" : "cull_back";
            if ((mode & 2) != 0) flags += ",unshaded";
            string alpha = (mode & 4) != 0 ? "ALPHA = base.a;" : "";
            shader = new Shader { Code = "shader_type spatial;\nrender_mode " + flags + ";\n" + common + """
                uniform mat4 source_inverse;
                uniform vec4 base_color : source_color = vec4(1.0);
                uniform sampler2D base_texture : source_color, hint_default_white;
                uniform vec2 texture_scale = vec2(1.0);
                uniform vec2 texture_offset = vec2(0.0);
                uniform float roughness_value = 1.0;
                uniform float metallic_value = 0.0;
                uniform vec3 emission_value : source_color = vec3(0.0);
                uniform bool use_vertex_color = false;
                void vertex() {
                    dissolve_local = (source_inverse * MODEL_MATRIX * vec4(VERTEX,1.0)).xyz;
                }
                void fragment() {
                    float rim = dissolve_edge();
                    vec4 base = texture(base_texture, UV*texture_scale+texture_offset)*base_color;
                    if (use_vertex_color) base *= COLOR;
                    ALBEDO = base.rgb;
                    ROUGHNESS = roughness_value;
                    METALLIC = metallic_value;
                    EMISSION = emission_value + edge_color.rgb*edge_color.a*rim*2.0;
                """ + alpha + "\n}" };
        }
        Shaders.Add(mode, shader);
        return shader;
    }

    private static int Mode(StandardMaterial3D? material)
    {
        if (material == null) return 0;
        return (material.CullMode == BaseMaterial3D.CullModeEnum.Disabled ? 1 : 0) |
            (material.ShadingMode == BaseMaterial3D.ShadingModeEnum.Unshaded ? 2 : 0) |
            (material.Transparency != BaseMaterial3D.TransparencyEnum.Disabled ? 4 : 0);
    }

    private static void SetCommon(ShaderMaterial material, ParticleLinkedSurface.Snapshot snapshot, float progress, float edge, Color color)
    {
        material.SetShaderParameter("progress", progress);
        material.SetShaderParameter("slice_low", snapshot.Low); material.SetShaderParameter("slice_high", snapshot.High);
        material.SetShaderParameter("slice_axis", snapshot.Axis);
        var field = snapshot.Field;
        material.SetShaderParameter("dissolve_mode", field.Mode);
        material.SetShaderParameter("dissolve_seed", field.Seed);
        material.SetShaderParameter("noise_scale", field.NoiseScale);
        material.SetShaderParameter("noise_mix", field.NoiseMix);
        material.SetShaderParameter("reverse_pattern", field.Reverse);
        material.SetShaderParameter("canvas_source", field.Canvas);
        material.SetShaderParameter("bounds_min", snapshot.BoundsMin);
        material.SetShaderParameter("bounds_size", snapshot.BoundsSize);
        material.SetShaderParameter("dissolve_mask", field.MaskTexture != null ? Variant.From(field.MaskTexture) : default);
        material.SetShaderParameter("edge_width", edge); material.SetShaderParameter("edge_color", color);
    }

    private static void SetAppearance(ShaderMaterial shader, StandardMaterial3D? material)
    {
        shader.SetShaderParameter("base_color", material?.AlbedoColor ?? Colors.White);
        shader.SetShaderParameter("base_texture", material?.AlbedoTexture != null ? Variant.From(material.AlbedoTexture) : default);
        var scale = material?.Uv1Scale ?? Vector3.One;
        var offset = material?.Uv1Offset ?? Vector3.Zero;
        shader.SetShaderParameter("texture_scale", new Vector2(scale.X, scale.Y));
        shader.SetShaderParameter("texture_offset", new Vector2(offset.X, offset.Y));
        shader.SetShaderParameter("roughness_value", material?.Roughness ?? 1);
        shader.SetShaderParameter("metallic_value", material?.Metallic ?? 0);
        Color emission = material is { EmissionEnabled: true } ? material.Emission * material.EmissionEnergyMultiplier : Colors.Black;
        shader.SetShaderParameter("emission_value", new Vector3(emission.R, emission.G, emission.B));
        shader.SetShaderParameter("use_vertex_color", material?.VertexColorUseAsAlbedo ?? false);
    }

    internal void Apply(ActorRuntime source, ParticleLinkedSurface.Snapshot snapshot, float progress, float edge, Color color)
    {
        if (!float.IsFinite(progress) || progress <= 0 || !GodotObject.IsInstanceValid(source)) { Restore(); return; }
        ulong id = source.GetInstanceId();
        if (_ownerId != id) Restore();
        if (Owners.TryGetValue(id, out var owner) && owner != this) return;
        Owners[id] = this; _ownerId = id;
        progress = Math.Clamp(progress, 0, 1);
        if (snapshot.Canvas is { } canvas)
        {
            if (_canvas != canvas)
            {
                RestoreCanvas();
                _canvas = canvas;
            }
            if (canvas.Material != _canvasReplacement) _canvasOriginal = canvas.Material;
            if (_canvasOriginal != null && _canvasOriginal is not CanvasItemMaterial) { RestoreCanvas(); return; }
            _canvasReplacement ??= new ShaderMaterial { Shader = ShaderFor(8) };
            SetCommon(_canvasReplacement, snapshot, progress, edge, color);
            canvas.Material = _canvasReplacement;
            return;
        }
        var live = new HashSet<SpatialEntry>();
        foreach (var mesh in snapshot.Meshes)
        {
            if (!GodotObject.IsInstanceValid(mesh) || mesh.Mesh == null) continue;
            bool hasOverride = mesh.MaterialOverride != null;
            int surfaces = hasOverride ? 1 : mesh.Mesh.GetSurfaceCount();
            for (int index = 0; index < surfaces; index++)
            {
                int surface = hasOverride ? -1 : index;
                var existing = _entries.Find(item => item.Mesh == mesh && item.Surface == surface);
                Material? current = surface < 0 ? mesh.MaterialOverride : mesh.GetSurfaceOverrideMaterial(surface);
                Material? original = existing != null && current == existing.Replacement ? existing.Original : current;
                Material? effective = original ?? (surface >= 0 ? mesh.Mesh.SurfaceGetMaterial(surface) : null);
                if (effective != null && effective is not StandardMaterial3D) continue;
                var standard = effective as StandardMaterial3D;
                int mode = Mode(standard);
                if (existing == null)
                {
                    existing = new SpatialEntry { Mesh = mesh, Surface = surface, Original = original,
                        Mode = mode, Replacement = new ShaderMaterial { Shader = ShaderFor(mode) } };
                    _entries.Add(existing);
                }
                else
                {
                    existing.Original = original;
                    if (existing.Mode != mode) { existing.Mode = mode; existing.Replacement.Shader = ShaderFor(mode); }
                }
                SetAppearance(existing.Replacement, standard);
                SetCommon(existing.Replacement, snapshot, progress, edge, color);
                existing.Replacement.SetShaderParameter("source_inverse", snapshot.Pose.AffineInverse());
                existing.Set(existing.Replacement);
                live.Add(existing);
            }
        }
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            if (live.Contains(_entries[i])) continue;
            Restore(_entries[i]); _entries.RemoveAt(i);
        }
    }

    private static void Restore(SpatialEntry entry)
    {
        if (GodotObject.IsInstanceValid(entry.Mesh) && (entry.Surface < 0 ||
            entry.Mesh.Mesh != null && entry.Surface < entry.Mesh.Mesh.GetSurfaceCount()) &&
            entry.Current() == entry.Replacement) entry.Set(entry.Original);
        entry.Replacement.Dispose();
    }

    private void RestoreCanvas()
    {
        if (_canvas != null && GodotObject.IsInstanceValid(_canvas) && _canvas.Material == _canvasReplacement)
            _canvas.Material = _canvasOriginal;
        _canvasReplacement?.Dispose(); _canvas = null; _canvasOriginal = null; _canvasReplacement = null;
    }

    internal void Restore()
    {
        foreach (var entry in _entries) Restore(entry);
        _entries.Clear();
        RestoreCanvas();
        if (_ownerId != 0 && Owners.TryGetValue(_ownerId, out var current) && current == this) Owners.Remove(_ownerId);
        _ownerId = 0;
    }
}
