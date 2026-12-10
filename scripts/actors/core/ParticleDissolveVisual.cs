using Godot;
using System;
using System.Collections.Generic;

// Runtime-only material overrides. Never edit or replace the authored source
// resource. Compatible custom shader programs receive a temporary copy.
internal sealed class ParticleDissolveVisual
{
    private sealed class SpatialEntry
    {
        public MeshInstance3D Mesh = null!;
        public int Surface;
        public Material? Original;
        public ShaderMaterial Replacement = null!;
        public int Mode;
        public ParticleDissolveCustomShader? Custom;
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
    private ParticleDissolveCustomShader? _canvasCustom;
    private ulong _ownerId;

    private const string Common = """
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

    private static Shader ShaderFor(int mode)
    {
        if (Shaders.TryGetValue(mode, out var shader)) return shader;
        if (mode == 256)
        {
            shader = new Shader { Code = "shader_type canvas_item;\n" + Common + """
                void vertex() { dissolve_local = vec3(VERTEX,0.0); }
                void fragment() {
                    float rim = dissolve_edge();
                    COLOR.rgb = mix(COLOR.rgb,edge_color.rgb,rim*edge_color.a);
                }
                """ };
        }
        else
        {
            int cull = mode & 3, shading = (mode >> 2) & 3, transparency = (mode >> 4) & 7;
            string flags = cull == 2 ? "cull_disabled" : cull == 1 ? "cull_front" : "cull_back";
            if (shading == 0) flags += ",unshaded";
            else if (shading == 2) flags += ",vertex_lighting";
            if (transparency == 4) flags += ",depth_prepass_alpha";
            string alpha = transparency switch
            {
                1 or 4 => "ALPHA = base.a;",
                2 => "ALPHA = base.a; ALPHA_SCISSOR_THRESHOLD = alpha_cutoff;",
                3 => "ALPHA = base.a; ALPHA_HASH_SCALE = alpha_hash;",
                _ => ""
            };
            shader = new Shader { Code = "shader_type spatial;\nrender_mode " + flags + ";\n" + Common + """
                uniform mat4 source_inverse;
                uniform vec4 base_color : source_color = vec4(1.0);
                uniform sampler2D base_texture : source_color, hint_default_white;
                uniform vec2 texture_scale = vec2(1.0);
                uniform vec2 texture_offset = vec2(0.0);
                uniform float roughness_value = 1.0;
                uniform float metallic_value = 0.0;
                uniform float specular_value = 0.5;
                uniform float alpha_cutoff = 0.5;
                uniform float alpha_hash = 1.0;
                uniform vec2 texture_scale2 = vec2(1.0);
                uniform vec2 texture_offset2 = vec2(0.0);
                uniform sampler2D roughness_map : hint_default_white;
                uniform sampler2D metallic_map : hint_default_white;
                uniform sampler2D normal_map : hint_normal;
                uniform sampler2D ao_map : hint_default_white;
                uniform sampler2D emissive_map : source_color, hint_default_black;
                uniform bool has_roughness = false;
                uniform bool has_metallic = false;
                uniform bool has_normal = false;
                uniform bool has_ao = false;
                uniform bool has_emissive = false;
                uniform bool ao_uv2 = false;
                uniform bool emission_uv2 = false;
                uniform int roughness_channel = 0;
                uniform int metallic_channel = 0;
                uniform int ao_channel = 0;
                uniform float normal_strength = 1.0;
                uniform float ao_light = 0.0;
                uniform vec3 emission_value : source_color = vec3(0.0);
                uniform float emission_energy = 0.0;
                uniform bool emission_multiply = false;
                uniform bool use_vertex_color = false;
                float map_channel(vec4 value, int channel) {
                    if (channel == 1) { return value.g; }
                    if (channel == 2) { return value.b; }
                    if (channel == 3) { return value.a; }
                    if (channel == 4) { return (value.r+value.g+value.b)/3.0; }
                    return value.r;
                }
                void vertex() {
                    dissolve_local = (source_inverse * MODEL_MATRIX * vec4(VERTEX,1.0)).xyz;
                }
                void fragment() {
                    float rim = dissolve_edge();
                    vec2 uv = UV*texture_scale+texture_offset;
                    vec2 uv2 = UV2*texture_scale2+texture_offset2;
                    vec4 base = texture(base_texture,uv)*base_color;
                    if (use_vertex_color) base *= COLOR;
                    ALBEDO = base.rgb;
                    ROUGHNESS = roughness_value*(has_roughness ? map_channel(texture(roughness_map,uv),roughness_channel) : 1.0);
                    METALLIC = metallic_value*(has_metallic ? map_channel(texture(metallic_map,uv),metallic_channel) : 1.0);
                    SPECULAR = specular_value;
                    if (has_normal) { NORMAL_MAP = texture(normal_map,uv).rgb; NORMAL_MAP_DEPTH = normal_strength; }
                    AO = has_ao ? map_channel(texture(ao_map,ao_uv2 ? uv2 : uv),ao_channel) : 1.0;
                    AO_LIGHT_AFFECT = ao_light;
                    vec3 emissive = has_emissive ? texture(emissive_map,emission_uv2 ? uv2 : uv).rgb :
                        (emission_multiply ? vec3(1.0) : vec3(0.0));
                    vec3 original_emission = emission_multiply ? emission_value*emissive : emission_value+emissive;
                    EMISSION = original_emission*emission_energy + edge_color.rgb*edge_color.a*rim*2.0;
                """ + alpha + "\n}" };
        }
        Shaders.Add(mode, shader);
        return shader;
    }

    private static int Mode(StandardMaterial3D? material)
    {
        if (material == null) return 4; // Default: back cull, per-pixel, opaque.
        return ((int)material.CullMode & 3) | (((int)material.ShadingMode & 3) << 2) |
            (((int)material.Transparency & 7) << 4);
    }

    private static void SetCommon(ShaderMaterial material, ParticleLinkedSurface.Snapshot snapshot, float progress, float edge, Color color,
        string prefix = "")
    {
        material.SetShaderParameter(prefix + "progress", progress);
        material.SetShaderParameter(prefix + "slice_low", snapshot.Low); material.SetShaderParameter(prefix + "slice_high", snapshot.High);
        material.SetShaderParameter(prefix + "slice_axis", snapshot.Axis);
        var field = snapshot.Field;
        material.SetShaderParameter(prefix + "dissolve_mode", field.Mode);
        material.SetShaderParameter(prefix + "dissolve_seed", field.Seed);
        material.SetShaderParameter(prefix + "noise_scale", field.NoiseScale);
        material.SetShaderParameter(prefix + "noise_mix", field.NoiseMix);
        material.SetShaderParameter(prefix + "reverse_pattern", field.Reverse);
        material.SetShaderParameter(prefix + "canvas_source", field.Canvas);
        material.SetShaderParameter(prefix + "bounds_min", snapshot.BoundsMin);
        material.SetShaderParameter(prefix + "bounds_size", snapshot.BoundsSize);
        material.SetShaderParameter(prefix + "dissolve_mask", field.MaskTexture != null ? Variant.From(field.MaskTexture) : default);
        material.SetShaderParameter(prefix + "edge_width", edge); material.SetShaderParameter(prefix + "edge_color", color);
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
        shader.SetShaderParameter("specular_value", material?.MetallicSpecular ?? .5f);
        shader.SetShaderParameter("alpha_cutoff", material?.AlphaScissorThreshold ?? .5f);
        shader.SetShaderParameter("alpha_hash", material?.AlphaHashScale ?? 1);
        var scale2 = material == null ? Vector3.One : material.Get("uv2_scale").AsVector3();
        var offset2 = material == null ? Vector3.Zero : material.Get("uv2_offset").AsVector3();
        shader.SetShaderParameter("texture_scale2", new Vector2(scale2.X, scale2.Y));
        shader.SetShaderParameter("texture_offset2", new Vector2(offset2.X, offset2.Y));
        void Map(string name, string present, Texture2D? map)
        {
            shader.SetShaderParameter(name, map == null ? default : Variant.From(map));
            shader.SetShaderParameter(present, map != null);
        }
        Map("roughness_map", "has_roughness", material?.RoughnessTexture);
        Map("metallic_map", "has_metallic", material?.MetallicTexture);
        Map("normal_map", "has_normal", material is { NormalEnabled: true } ? material.NormalTexture : null);
        Map("ao_map", "has_ao", material != null && material.Get("ao_enabled").AsBool() ? material.Get("ao_texture").AsGodotObject() as Texture2D : null);
        Map("emissive_map", "has_emissive", material is { EmissionEnabled: true } ? material.EmissionTexture : null);
        shader.SetShaderParameter("roughness_channel", material == null ? 0 : (int)material.RoughnessTextureChannel);
        shader.SetShaderParameter("metallic_channel", material == null ? 0 : (int)material.MetallicTextureChannel);
        shader.SetShaderParameter("ao_channel", material == null ? 0 : material.Get("ao_texture_channel").AsInt32());
        shader.SetShaderParameter("normal_strength", material?.NormalScale ?? 1);
        shader.SetShaderParameter("ao_light", material == null ? 0f : material.Get("ao_light_affect").AsSingle());
        shader.SetShaderParameter("ao_uv2", material != null && material.Get("ao_on_uv2").AsBool());
        shader.SetShaderParameter("emission_uv2", material != null && material.Get("emission_on_uv2").AsBool());
        Color emission = material is { EmissionEnabled: true } ? material.Emission : Colors.Black;
        shader.SetShaderParameter("emission_value", new Vector3(emission.R, emission.G, emission.B));
        shader.SetShaderParameter("emission_energy", material is { EmissionEnabled: true } ? material.EmissionEnergyMultiplier : 0);
        shader.SetShaderParameter("emission_multiply", material != null && (int)material.EmissionOperator == 1);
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
            if (_canvasOriginal is ShaderMaterial authored)
            {
                if (_canvasCustom == null || !_canvasCustom.Matches(authored))
                {
                    var prepared = ParticleDissolveCustomShader.Create(authored, true, Common);
                    if (prepared == null) { RestoreCanvas(); return; }
                    _canvasReplacement ??= new ShaderMaterial();
                    _canvasReplacement.Shader = prepared.Program;
                    _canvasCustom?.Dispose(); _canvasCustom = prepared;
                }
                _canvasCustom.CopyParameters(authored, _canvasReplacement!);
                SetCommon(_canvasReplacement!, snapshot, progress, edge, color, ParticleDissolveCustomShader.Prefix);
            }
            else
            {
                if (_canvasOriginal != null && _canvasOriginal is not CanvasItemMaterial) { RestoreCanvas(); return; }
                _canvasReplacement ??= new ShaderMaterial();
                _canvasReplacement.Shader = ShaderFor(256);
                _canvasCustom?.Dispose(); _canvasCustom = null;
                SetCommon(_canvasReplacement, snapshot, progress, edge, color);
            }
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
                if (effective is ShaderMaterial authoredShader)
                {
                    var custom = existing?.Custom;
                    if (custom == null || !custom.Matches(authoredShader))
                    {
                        var prepared = ParticleDissolveCustomShader.Create(authoredShader, false, Common);
                        if (prepared == null) continue;
                        if (existing == null)
                        {
                            existing = new SpatialEntry { Mesh = mesh, Surface = surface, Original = original,
                                Mode = -1, Replacement = new ShaderMaterial() };
                            _entries.Add(existing);
                        }
                        existing.Replacement.Shader = prepared.Program;
                        custom?.Dispose(); custom = prepared; existing.Custom = prepared;
                    }
                    existing!.Mode = -1;
                    existing.Original = original;
                    custom.CopyParameters(authoredShader, existing.Replacement);
                    SetCommon(existing.Replacement, snapshot, progress, edge, color, ParticleDissolveCustomShader.Prefix);
                    existing.Replacement.SetShaderParameter(ParticleDissolveCustomShader.Prefix + "source_inverse", snapshot.Pose.AffineInverse());
                    existing.Set(existing.Replacement);
                    live.Add(existing);
                    continue;
                }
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
                    existing.Custom?.Dispose(); existing.Custom = null;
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
        entry.Custom?.Dispose(); entry.Custom = null;
    }

    private void RestoreCanvas()
    {
        if (_canvas != null && GodotObject.IsInstanceValid(_canvas) && _canvas.Material == _canvasReplacement)
            _canvas.Material = _canvasOriginal;
        _canvasReplacement?.Dispose(); _canvasCustom?.Dispose();
        _canvas = null; _canvasOriginal = null; _canvasReplacement = null; _canvasCustom = null;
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
