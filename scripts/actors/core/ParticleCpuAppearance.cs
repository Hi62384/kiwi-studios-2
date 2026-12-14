using Godot;
using System;
using System.Collections.Generic;

// One material per active layer, shared shader variants, and no per-particle
// resources. Frame selection uses reconstructed particle age, not wall time.
internal sealed class ParticleCpuAppearance
{
    private static readonly Dictionary<(bool Canvas, ParticleBlend.Mode Blend, bool Lit, int Kind, bool Prepass), Shader> Shaders = new();
    private KiwiSpriteSheet? _sheet;
    private Texture2D? _trailTexture;
    private string _sheetPath = "", _trailPath = "", _materialPath = "";
    private StandardMaterial3D? _trailSource;
    private ulong _materialStamp;
    private bool _materialCanvas;
    internal bool HasSheet => _sheet != null;
    internal ShaderMaterial? SheetMaterial { get; private set; }
    internal ShaderMaterial? TrailMaterial { get; private set; }

    private static T? Load<T>(string path) where T : Resource =>
        path.Length > 0 && ResourceLoader.Exists(path) ? ResourceLoader.Load(path) as T : null;

    internal void ConfigureSheet(string path, bool canvas, bool additive, bool lit, float depth, bool prepass = false, int priority = 0,
        ParticleBlend.Mode? blend = null, int coverage = 0, float cutoff = .5f)
    {
        if (path != _sheetPath)
        {
            _sheetPath = path;
            _sheet = Load<KiwiSpriteSheet>(path);
            if (_sheet is not { IsUsable: true }) _sheet = null;
        }
        if (_sheet == null) { SheetMaterial = null; return; }
        SheetMaterial = MaterialFor(SheetMaterial, canvas, blend ?? ParticleBlend.FromLegacy(additive), lit, 0, prepass);
        ParticleBlend.Configure(SheetMaterial, coverage, cutoff);
        if (!canvas) SheetMaterial.RenderPriority = priority;
        SheetMaterial.SetShaderParameter("image_texture", _sheet.Atlas);
        SheetMaterial.SetShaderParameter("atlas_size", _sheet.Atlas!.GetSize());
        SheetMaterial.SetShaderParameter("frame_size", (Vector2)_sheet.FrameSize);
        SheetMaterial.SetShaderParameter("pivot", _sheet.Pivot);
        SheetMaterial.SetShaderParameter("padding", (float)_sheet.Padding);
        if (!canvas) SheetMaterial.SetShaderParameter("soft_distance", depth);
    }

    internal Color FrameData(double age)
    {
        if (_sheet == null) return Colors.Transparent;
        return TileData(_sheet, age);
    }

    internal static Color TileData(KiwiSpriteSheet sheet, double age)
    {
        int frame = sheet.FrameAt(age);
        int column = sheet.ColumnMajor ? frame / sheet.Grid.Y : frame % sheet.Grid.X;
        int row = sheet.ColumnMajor ? frame % sheet.Grid.Y : frame / sheet.Grid.X;
        // Normalized coordinates survive Compatibility's half-precision custom data.
        return new Color(column / 511f, row / 511f, 0, 1);
    }

    internal void ConfigureTrail(int kind, bool canvas, bool additive, bool lit, float depth, string path,
        float repeats, float tailWidth, float taper, Color head, Color tail, string materialPath = "",
        bool prepass = false, int priority = 0, ParticleBlend.Mode? blend = null, int coverage = 0, float cutoff = .5f)
    {
        if (kind == 0) { TrailMaterial = null; _trailTexture = null; _trailPath = ""; _trailSource = null; _materialPath = ""; _materialStamp = 0; return; }
        if (path != _trailPath) { _trailPath = path; _trailTexture = Load<Texture2D>(path); }
        ulong stamp = !canvas && materialPath.Length > 0 && Godot.FileAccess.FileExists(materialPath)
            ? Godot.FileAccess.GetModifiedTime(materialPath) : 0;
        if (_materialPath != materialPath || _materialStamp != stamp || _materialCanvas != canvas)
        {
            _materialPath = materialPath; _materialStamp = stamp; _materialCanvas = canvas;
            _trailSource = canvas || materialPath.Length == 0 || !ResourceLoader.Exists(materialPath) ? null :
                ResourceLoader.Load(materialPath, cacheMode: ResourceLoader.CacheMode.Replace) as StandardMaterial3D;
        }
        var source = _trailSource;
        TrailMaterial = MaterialFor(TrailMaterial, canvas, blend ?? ParticleBlend.FromLegacy(additive), lit, kind, prepass);
        ParticleBlend.Configure(TrailMaterial, coverage, cutoff);
        if (!canvas) TrailMaterial.RenderPriority = Math.Clamp(priority + (source?.RenderPriority ?? 0), -128, 127);
        TrailMaterial.SetShaderParameter("image_texture", _trailTexture ?? source?.AlbedoTexture);
        if (!canvas)
        {
            TrailMaterial.SetShaderParameter("material_tint", source?.AlbedoColor ?? Colors.White);
            TrailMaterial.SetShaderParameter("material_roughness", source?.Roughness ?? 1f);
            TrailMaterial.SetShaderParameter("material_metallic", source?.Metallic ?? 0f);
            TrailMaterial.SetShaderParameter("material_emission", source is { EmissionEnabled: true } ? source.Emission : Colors.Black);
            TrailMaterial.SetShaderParameter("material_emission_energy", source is { EmissionEnabled: true } ? source.EmissionEnergyMultiplier : 0f);
            TrailMaterial.SetShaderParameter("material_uv_scale", source is { } m ? new Vector2(m.Uv1Scale.X, m.Uv1Scale.Y) : Vector2.One);
            TrailMaterial.SetShaderParameter("material_uv_offset", source is { } o ? new Vector2(o.Uv1Offset.X, o.Uv1Offset.Y) : Vector2.Zero);
            ApplyTrailPbr(TrailMaterial, source);
        }
        TrailMaterial.SetShaderParameter("repeats", repeats);
        TrailMaterial.SetShaderParameter("tail_width", tailWidth);
        TrailMaterial.SetShaderParameter("taper", taper);
        TrailMaterial.SetShaderParameter("head_tint", head);
        TrailMaterial.SetShaderParameter("tail_tint", tail);
        if (!canvas) TrailMaterial.SetShaderParameter("soft_distance", depth);
    }

    private static void ApplyTrailPbr(ShaderMaterial shader, StandardMaterial3D? source)
    {
        void Map(string name, string flag, Texture2D? texture)
        {
            shader.SetShaderParameter(name, texture == null ? default : Variant.From(texture));
            shader.SetShaderParameter(flag, texture != null);
        }
        Map("roughness_map","has_roughness_map",source?.RoughnessTexture);
        Map("metallic_map","has_metallic_map",source?.MetallicTexture);
        Map("normal_map","has_normal_map",source is { NormalEnabled:true } ? source.NormalTexture : null);
        // Procedural trail meshes have one age-based UV set. Do not
        // accidentally interpret an authored UV2 map as a valid UV1 map.
        Map("ao_map","has_ao_map",source != null && source.Get("ao_enabled").AsBool() &&
            !source.Get("ao_on_uv2").AsBool() ? source.Get("ao_texture").AsGodotObject() as Texture2D : null);
        Map("emissive_map","has_emissive_map",source is { EmissionEnabled:true } &&
            !source.Get("emission_on_uv2").AsBool() ? source.EmissionTexture : null);
        shader.SetShaderParameter("roughness_channel",source == null ? 0 : (int)source.RoughnessTextureChannel);
        shader.SetShaderParameter("metallic_channel",source == null ? 0 : (int)source.MetallicTextureChannel);
        shader.SetShaderParameter("ao_channel",source == null ? 0 : source.Get("ao_texture_channel").AsInt32());
        shader.SetShaderParameter("normal_strength",source?.NormalScale ?? 1f);
        shader.SetShaderParameter("ao_light",source == null ? 0f : source.Get("ao_light_affect").AsSingle());
        shader.SetShaderParameter("material_specular",source?.MetallicSpecular ?? .5f);
        shader.SetShaderParameter("emission_multiply",source != null && (int)source.EmissionOperator == 1);
    }

    private static ShaderMaterial MaterialFor(ShaderMaterial? material, bool canvas, ParticleBlend.Mode blend, bool lit, int kind, bool prepass)
    {
        lit = !canvas && lit && blend != ParticleBlend.Mode.Multiply;
        prepass = !canvas && blend == ParticleBlend.Mode.Alpha && prepass;
        var key = (canvas, blend, lit, kind, prepass);
        if (!Shaders.TryGetValue(key, out var shader))
        {
            string mode = ParticleBlend.ShaderMode(blend);
            string header = canvas ? "shader_type canvas_item;\nrender_mode " + mode + ";\n" :
                "shader_type spatial;\nrender_mode " + mode + ", cull_disabled" + (lit ? "" : ", unshaded") +
                    (prepass ? ", depth_prepass_alpha" : "") + ";\n";
            string source = header + (kind == 0 ? SheetVertex(canvas) : TrailVertex(kind == 2, canvas)) +
                ParticleBlend.Fragment(canvas ? CanvasFragment : kind == 0 ? SpatialFragment : TrailSpatialFragment, canvas, blend);
            shader = new Shader { Code = source };
            Shaders.Add(key, shader);
        }
        return material?.Shader == shader ? material : new ShaderMaterial { Shader = shader };
    }

    private static string SheetVertex(bool canvas) => """
        uniform sampler2D image_texture : source_color, hint_default_white, repeat_disable, filter_linear;
        uniform vec2 frame_size;
        uniform vec2 atlas_size;
        uniform vec2 pivot;
        uniform float padding;
        void vertex() {
            vec2 tile = round(INSTANCE_CUSTOM.xy * 511.0);
            vec2 origin = vec2(padding) + tile * (frame_size + vec2(padding));
            vec2 aspect = frame_size / max(frame_size.x, frame_size.y);
        """ + (canvas
            ? "VERTEX = (VERTEX + (vec2(0.5) - pivot) * 2.0) * aspect;\n"
            : "VERTEX.xy = (VERTEX.xy + vec2(0.5 - pivot.x, pivot.y - 0.5) * 2.0) * aspect;\n") + """
            UV = (origin + vec2(0.5) + UV * (frame_size - vec2(1.0))) / atlas_size;
        }
        """;

    private static string TrailVertex(bool tube, bool canvas) => """
        uniform sampler2D image_texture : source_color, hint_default_white, repeat_enable, filter_linear;
        uniform float repeats = 1.0;
        uniform float tail_width = 0.02;
        uniform float taper = 1.0;
        uniform vec4 head_tint : source_color = vec4(1.0);
        uniform vec4 tail_tint : source_color = vec4(1.0, 1.0, 1.0, 0.0);
        void vertex() {
        """ + (tube ? "float t = clamp(VERTEX.y + 0.5, 0.0, 1.0);\n"
                    : "float t = clamp(VERTEX.x + 0.5, 0.0, 1.0);\n") + """
            float weight = clamp(mix(INSTANCE_CUSTOM.x, INSTANCE_CUSTOM.y, t), 0.0, 1.0);
            float width = mix(tail_width, 1.0, pow(weight, taper));
            COLOR *= mix(tail_tint, head_tint, weight);
        """ + (tube ? "VERTEX.xz *= width; UV = vec2(weight * repeats, UV.x);\n"
                    : (canvas ? "VERTEX.y *= width; UV.x = weight * repeats;\n" : "VERTEX.yz *= width; UV.x = weight * repeats;\n")) + "}\n";

    private const string CanvasFragment = """
        void fragment() { COLOR *= texture(image_texture, UV); }
        """;

    // Only trail variants carry the additional PBR samplers. Sprite
    // sheets retain their original small shader and uniform layout.
    private static readonly string TrailSpatialFragment = SpatialFragment
        .Replace("void fragment() {", TrailPbrUniforms + "\nvoid fragment() {")
        .Replace("vec4 pixel = texture(image_texture, UV * material_uv_scale + material_uv_offset) * COLOR * material_tint;",
            "vec2 material_uv = UV * material_uv_scale + material_uv_offset;\nvec4 pixel = texture(image_texture, material_uv) * COLOR * material_tint;")
        .Replace("ROUGHNESS = material_roughness;", TrailPbrBody)
        .Replace("METALLIC = material_metallic;", "")
        .Replace("EMISSION = material_emission.rgb * material_emission_energy * pixel.a;", "");
    
    private const string TrailPbrUniforms = """
        uniform sampler2D roughness_map : hint_default_white, repeat_enable, filter_linear;
        uniform sampler2D metallic_map : hint_default_white, repeat_enable, filter_linear;
        uniform sampler2D normal_map : hint_normal, repeat_enable, filter_linear;
        uniform sampler2D ao_map : hint_default_white, repeat_enable, filter_linear;
        uniform sampler2D emissive_map : source_color, hint_default_black, repeat_enable, filter_linear;
        uniform bool has_roughness_map = false;
        uniform bool has_metallic_map = false;
        uniform bool has_normal_map = false;
        uniform bool has_ao_map = false;
        uniform bool has_emissive_map = false;
        uniform int roughness_channel = 0;
        uniform int metallic_channel = 0;
        uniform int ao_channel = 0;
        uniform float normal_strength = 1.0;
        uniform float ao_light = 0.0;
        uniform float material_specular = 0.5;
        uniform bool emission_multiply = false;
        float trail_channel(vec4 value, int channel) {
            if (channel == 1) { return value.g; }
            if (channel == 2) { return value.b; }
            if (channel == 3) { return value.a; }
            if (channel == 4) { return (value.r + value.g + value.b) / 3.0; }
            return value.r;
        }
        """;

    private const string TrailPbrBody = """
        ROUGHNESS = clamp(material_roughness * (has_roughness_map ? trail_channel(texture(roughness_map, material_uv), roughness_channel) : 1.0), 0.0, 1.0);
        METALLIC = clamp(material_metallic * (has_metallic_map ? trail_channel(texture(metallic_map, material_uv), metallic_channel) : 1.0), 0.0, 1.0);
        SPECULAR = material_specular;
        if (has_normal_map) { NORMAL_MAP = texture(normal_map, material_uv).rgb; NORMAL_MAP_DEPTH = normal_strength; }
        AO = has_ao_map ? trail_channel(texture(ao_map, material_uv), ao_channel) : 1.0;
        AO_LIGHT_AFFECT = ao_light;
        vec3 emitted = has_emissive_map ? texture(emissive_map, material_uv).rgb : (emission_multiply ? vec3(1.0) : vec3(0.0));
        EMISSION = (emission_multiply ? material_emission.rgb * emitted : material_emission.rgb + emitted) * material_emission_energy * pixel.a;
        """;

    internal const string SpatialFragment = """
        uniform sampler2D scene_depth : hint_depth_texture, repeat_disable, filter_nearest;
        uniform float soft_distance = 0.0;
        uniform vec4 material_tint : source_color = vec4(1.0);
        uniform float material_roughness = 1.0;
        uniform float material_metallic = 0.0;
        uniform vec4 material_emission : source_color = vec4(0.0);
        uniform float material_emission_energy = 0.0;
        uniform vec2 material_uv_scale = vec2(1.0);
        uniform vec2 material_uv_offset = vec2(0.0);
        void fragment() {
            vec4 pixel = texture(image_texture, UV * material_uv_scale + material_uv_offset) * COLOR * material_tint;
            ALBEDO = pixel.rgb;
            ALPHA = pixel.a;
            ROUGHNESS = material_roughness;
            METALLIC = material_metallic;
            EMISSION = material_emission.rgb * material_emission_energy * pixel.a;
            if (soft_distance > 0.0) {
                float d = texture(scene_depth, SCREEN_UV).r;
                #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
                    vec3 ndc = vec3(SCREEN_UV, d) * 2.0 - 1.0;
                #else
                    vec3 ndc = vec3(SCREEN_UV * 2.0 - 1.0, d);
                #endif
                vec4 view = INV_PROJECTION_MATRIX * vec4(ndc, 1.0);
                if (abs(view.w) > 0.000001)
                    ALPHA *= clamp((VERTEX.z - view.z / view.w) / soft_distance, 0.0, 1.0);
            }
        }
        """;
}
