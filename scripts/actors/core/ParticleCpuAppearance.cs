using Godot;
using System;
using System.Collections.Generic;

// One material per active layer, shared shader variants, and no per-particle
// resources. Frame selection uses reconstructed particle age, not wall time.
internal sealed class ParticleCpuAppearance
{
    private static readonly Dictionary<(bool Canvas, bool Additive, bool Lit, int Kind), Shader> Shaders = new();
    private KiwiSpriteSheet? _sheet;
    private Texture2D? _trailTexture;
    private string _sheetPath = "", _trailPath = "", _materialPath = "";
    private StandardMaterial3D? _trailSource;
    internal bool HasSheet => _sheet != null;
    internal ShaderMaterial? SheetMaterial { get; private set; }
    internal ShaderMaterial? TrailMaterial { get; private set; }

    private static T? Load<T>(string path) where T : Resource =>
        path.Length > 0 && ResourceLoader.Exists(path) ? ResourceLoader.Load(path) as T : null;

    internal void ConfigureSheet(string path, bool canvas, bool additive, bool lit, float depth)
    {
        if (path != _sheetPath)
        {
            _sheetPath = path;
            _sheet = Load<KiwiSpriteSheet>(path);
            if (_sheet is not { IsUsable: true }) _sheet = null;
        }
        if (_sheet == null) { SheetMaterial = null; return; }
        SheetMaterial = MaterialFor(SheetMaterial, canvas, additive, lit, 0);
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
        float repeats, float tailWidth, float taper, Color head, Color tail, string materialPath = "")
    {
        if (kind == 0) { TrailMaterial = null; _trailTexture = null; _trailPath = ""; _trailSource = null; _materialPath = ""; return; }
        if (path != _trailPath) { _trailPath = path; _trailTexture = Load<Texture2D>(path); }
        if (_materialPath != materialPath)
        {
            _materialPath = materialPath;
            _trailSource = canvas ? null : Load<StandardMaterial3D>(materialPath);
        }
        var source = _trailSource;
        TrailMaterial = MaterialFor(TrailMaterial, canvas, additive, lit, kind);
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
        }
        TrailMaterial.SetShaderParameter("repeats", repeats);
        TrailMaterial.SetShaderParameter("tail_width", tailWidth);
        TrailMaterial.SetShaderParameter("taper", taper);
        TrailMaterial.SetShaderParameter("head_tint", head);
        TrailMaterial.SetShaderParameter("tail_tint", tail);
        if (!canvas) TrailMaterial.SetShaderParameter("soft_distance", depth);
    }

    private static ShaderMaterial MaterialFor(ShaderMaterial? material, bool canvas, bool additive, bool lit, int kind)
    {
        var key = (canvas, additive, !canvas && lit, kind);
        if (!Shaders.TryGetValue(key, out var shader))
        {
            string mode = additive ? "blend_add" : "blend_mix";
            string header = canvas ? "shader_type canvas_item;\nrender_mode " + mode + ";\n" :
                "shader_type spatial;\nrender_mode " + mode + ", cull_disabled" + (lit ? "" : ", unshaded") + ";\n";
            string source = header + (kind == 0 ? SheetVertex(canvas) : TrailVertex(kind == 2, canvas)) +
                (canvas ? CanvasFragment : SpatialFragment);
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
