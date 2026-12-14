using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

// Appearance-only, deterministic silhouettes and internal shading. No per
// particle nodes, render targets, texture allocations or elapsed-time uniforms.
internal static class ParticleRenderStyle
{
    internal static readonly string[] Names = { "Native / realistic", "Cel shaded puff", "Anime energy", "Painterly smoke", "Pixel art", "Faceted geometry" };
    internal static readonly string[] Fields = { "style_outline", "style_outline_width", "style_detail", "style_bands", "style_pixel_grid", "style_emission" };
    private static readonly Dictionary<(bool Canvas, bool Gpu, ParticleBlend.Mode Blend, bool Lit, bool Prepass), Shader> Shaders = new();
    private static ArrayMesh? _facets;

    internal static int Mode(Settings row) => Math.Clamp(row.GetValueOrDefault("appearance_style", 0).AsInt32(), 0, Names.Length - 1);

    internal static ShaderMaterial? Configure(Settings row, bool canvas, bool gpu, ShaderMaterial? previous)
    {
        int mode = Mode(row);
        if (mode == 0 || !canvas && mode == 5) return null;
        var blend = ParticleBlend.Resolve(row);
        bool lit = !canvas && blend != ParticleBlend.Mode.Multiply && row.GetValueOrDefault("lighting", false).AsBool();
        bool prepass = ParticleRenderOrder.Prepass(row, canvas);
        var key = (canvas, gpu && !canvas, blend, lit, prepass);
        if (!Shaders.TryGetValue(key, out var shader))
        {
            string header = canvas ? "shader_type canvas_item;\nrender_mode " + ParticleBlend.ShaderMode(blend) + ";\n"
                : "shader_type spatial;\nrender_mode " + ParticleBlend.ShaderMode(blend) + ", cull_disabled, shadows_disabled" +
                    (lit ? "" : ", unshaded") + (prepass ? ", depth_prepass_alpha" : "") + ";\n";
            shader = new Shader { Code = header + (key.Item2 ? BillboardVertex : "") + ShapeCode + ParticleBlend.Fragment(canvas ? CanvasFragment : SpatialFragment, canvas, blend) };
            Shaders[key] = shader;
        }
        var material = previous?.Shader == shader ? previous : new ShaderMaterial { Shader = shader };
        ParticleBlend.Configure(material, row);
        material.SetShaderParameter("appearance_style", mode);
        material.SetShaderParameter("outline_color", ParticleEmitterStack.Tint(row, "style_outline", new Color(.08f, .08f, .13f, 1)));
        material.SetShaderParameter("outline_width", ParticleEmitterStack.Number(row, "style_outline_width", .10f, 0, .4f));
        material.SetShaderParameter("detail", ParticleEmitterStack.Number(row, "style_detail", .6f, 0, 1));
        material.SetShaderParameter("bands", ParticleEmitterStack.Number(row, "style_bands", 3, 2, 8));
        material.SetShaderParameter("pixel_grid", ParticleEmitterStack.Number(row, "style_pixel_grid", 12, 4, 64));
        if (!canvas)
        {
            material.RenderPriority = ParticleRenderOrder.Priority(row);
            material.SetShaderParameter("glow", ParticleEmitterStack.Number(row, "style_emission", 0, 0, 8));
            material.SetShaderParameter("soft_distance", ParticleEmitterStack.Number(row, "depth_fade", 0, 0, 1000));
        }
        return material;
    }

    // Real flat-normal geometry for the 3D low-poly option. Shared between
    // emitters; per-layer material overrides preserve independence.
    internal static ArrayMesh FacetedMesh()
    {
        if (_facets != null && GodotObject.IsInstanceValid(_facets)) return _facets;
        using var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        Vector3[] ring = [Vector3.Right, Vector3.Back, Vector3.Left, Vector3.Forward];
        for (int i = 0; i < ring.Length; i++)
        {
            Vector3 a = ring[i], b = ring[(i + 1) % ring.Length];
            Face(Vector3.Up, a, b);
            Face(Vector3.Down, b, a);
        }
        return _facets = surface.Commit();
        void Face(Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 normal = (c - a).Cross(b - a).Normalized(); // Godot clockwise front face
            if (normal.Dot(a + b + c) < 0) { (b, c) = (c, b); normal = -normal; }
            surface.SetNormal(normal); surface.AddVertex(a);
            surface.SetNormal(normal); surface.AddVertex(b);
            surface.SetNormal(normal); surface.AddVertex(c);
        }
    }

    internal const string BillboardVertex = """
        void vertex() {
            float c = cos(INSTANCE_CUSTOM.x), s = sin(INSTANCE_CUSTOM.x);
            VERTEX.xy = mat2(vec2(c, s), vec2(-s, c)) * VERTEX.xy;
            mat4 facing = mat4(
                vec4(INV_VIEW_MATRIX[0].xyz * length(MODEL_MATRIX[0].xyz), 0.0),
                vec4(INV_VIEW_MATRIX[1].xyz * length(MODEL_MATRIX[1].xyz), 0.0),
                vec4(INV_VIEW_MATRIX[2].xyz * length(MODEL_MATRIX[2].xyz), 0.0),
                MODEL_MATRIX[3]);
            MODELVIEW_MATRIX = VIEW_MATRIX * facing;
            MODELVIEW_NORMAL_MATRIX = mat3(MODELVIEW_MATRIX);
        }
        """;
    private const string ShapeCode = """
        uniform int appearance_style = 1;
        uniform vec4 outline_color : source_color = vec4(0.08, 0.08, 0.13, 1.0);
        uniform float outline_width = 0.1;
        uniform float detail = 0.6;
        uniform float bands = 3.0;
        uniform float pixel_grid = 12.0;
        float style_hash(vec2 p) {
            return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453);
        }
        float style_noise(vec2 p) {
            vec2 i = floor(p), f = fract(p);
            f = f * f * (3.0 - 2.0 * f);
            return mix(mix(style_hash(i), style_hash(i + vec2(1.0, 0.0)), f.x),
                       mix(style_hash(i + vec2(0.0, 1.0)), style_hash(i + vec2(1.0)), f.x), f.y);
        }
        vec4 stylize(vec2 uv, vec4 base) {
            vec2 p = uv * 2.0 - 1.0;
            if (appearance_style == 4) {
                float grid = max(4.0, floor(pixel_grid + 0.5));
                p = (floor(uv * grid) + 0.5) / grid * 2.0 - 1.0;
            }
            float angle = atan(p.y, p.x);
            float radius = length(p);
            float boundary = 0.8;
            float shade = clamp(0.55 + dot(p, vec2(-0.32, 0.40)), 0.0, 1.0);
            float alpha = 1.0;
            float edge_soft = 0.018;
            float highlight = 0.0;
            if (appearance_style == 1) {
                boundary = 0.78 + detail * (0.11 * cos(5.0 * angle) + 0.06 * cos(9.0 * angle + 0.8));
                shade = floor(shade * bands) / max(bands - 1.0, 1.0);
            } else if (appearance_style == 2) {
                vec2 q = p * vec2(0.82, 1.15);
                angle = atan(q.y, q.x);
                radius = length(q);
                boundary = 0.52 + 0.26 * pow(abs(cos(4.0 * angle)), 3.0) * (0.5 + 0.5 * detail);
                float slash = abs(q.y + q.x * 0.38);
                highlight = (1.0 - smoothstep(0.05, 0.20, slash)) * (1.0 - smoothstep(0.2, 0.68, radius));
                shade = floor(clamp(1.0 - radius * 0.7, 0.0, 1.0) * bands) / max(bands - 1.0, 1.0);
            } else if (appearance_style == 3) {
                float n = style_noise(p * 4.0);
                float fine = style_noise(p * vec2(22.0, 9.0));
                boundary = 0.66 + 0.22 * n + detail * 0.10 * sin(angle * 7.0);
                shade = clamp(0.38 + 0.42 * n + detail * 0.22 * fine, 0.0, 1.0);
                edge_soft = 0.15;
                alpha = 0.60 + fine * 0.40;
            } else if (appearance_style == 4) {
                boundary = 0.75 + detail * 0.10 * abs(cos(4.0 * angle));
                shade = floor(shade * bands) / max(bands - 1.0, 1.0);
                edge_soft = 0.001;
            } else {
                // Canvas faceted polygon; the spatial equivalent is a mesh.
                radius *= cos(mod(angle + 0.5235988, 1.0471976) - 0.5235988);
                boundary = 0.74;
                shade = 0.40 + 0.50 * style_hash(vec2(floor((angle + 3.1415927) / 1.0471976), 3.0));
            }
            float coverage = 1.0 - smoothstep(boundary - edge_soft, boundary + edge_soft, radius);
            float inside = 1.0 - smoothstep(boundary - outline_width - edge_soft, boundary - outline_width + edge_soft, radius);
            vec3 shaded = base.rgb * (0.45 + 0.65 * clamp(shade, 0.0, 1.0));
            shaded = mix(shaded, max(base.rgb, vec3(0.95)), clamp(highlight, 0.0, 1.0));
            float stroke = (1.0 - inside) * step(0.0001, outline_width) * (appearance_style == 3 ? 0.4 : 1.0);
            return vec4(mix(shaded, outline_color.rgb * base.rgb, stroke * outline_color.a), base.a * coverage * alpha);
        }
        """;
    private const string CanvasFragment = """
        void fragment() { COLOR = stylize(UV, COLOR); }
        """;
    private const string SpatialFragment = """
        uniform float glow = 0.0;
        uniform float soft_distance = 0.0;
        uniform sampler2D scene_depth : hint_depth_texture, repeat_disable, filter_nearest;
        void fragment() {
            vec4 pixel = stylize(UV, COLOR);
            ALBEDO = pixel.rgb;
            ALPHA = pixel.a;
            EMISSION = pixel.rgb * glow * pixel.a;
            if (soft_distance > 0.0) {
                float d = texture(scene_depth, SCREEN_UV).r;
                #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
                    vec3 ndc = vec3(SCREEN_UV, d) * 2.0 - 1.0;
                #else
                    vec3 ndc = vec3(SCREEN_UV * 2.0 - 1.0, d);
                #endif
                vec4 depth_view = INV_PROJECTION_MATRIX * vec4(ndc, 1.0);
                if (abs(depth_view.w) > 0.000001)
                    ALPHA *= clamp((VERTEX.z - depth_view.z / depth_view.w) / soft_distance, 0.0, 1.0);
            }
        }
        """;
}
