using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

// Appearance-only blend and coverage. Zero preserves older additive flags.
internal static class ParticleBlend
{
    internal const string BlendField = "particle_blend", CoverageField = "particle_coverage",
        CutoffField = "particle_alpha_cutoff";
    internal enum Mode { Legacy, Alpha, Add, Subtract, Premultiplied, Multiply }
    internal static readonly string[] Names = { "Legacy (additive flag)", "Alpha", "Additive", "Subtract", "Premultiplied alpha", "Multiply" };
    internal static readonly string[] CoverageNames = { "Smooth transparency", "Alpha clip", "Ordered dither" };
    private static readonly Dictionary<Mode, Shader> CanvasShaders = new();
    private static readonly Dictionary<(Mode, bool, bool), Shader> SpatialShaders = new();

    internal static Mode Authored(Settings row) => (Mode)Math.Clamp(row.GetValueOrDefault(BlendField, 0).AsInt32(), 0, 5);
    internal static Mode Resolve(Settings row) => Authored(row) == Mode.Legacy
        ? FromLegacy(row.GetValueOrDefault("additive", false).AsBool()) : Authored(row);
    internal static int Coverage(Settings row) => Math.Clamp(row.GetValueOrDefault(CoverageField, 0).AsInt32(), 0, 2);
    internal static float Cutoff(Settings row) => ParticleEmitterStack.Number(row, CutoffField, .5f, .001f, 1);
    internal static Mode FromLegacy(bool additive) => additive ? Mode.Add : Mode.Alpha;
    internal static bool BackgroundDependent(Mode mode) => mode is Mode.Subtract or Mode.Multiply;
    internal static string ShaderMode(Mode mode) => mode switch
    {
        Mode.Add => "blend_add", Mode.Subtract => "blend_sub", Mode.Premultiplied => "blend_premul_alpha",
        Mode.Multiply => "blend_mul", _ => "blend_mix"
    };
    // Native GPU trail meshes keep their standard material and deformation.
    // Premultiply/multiply on these meshes fall back to ordinary alpha;
    // plain heads and CPU history trails have the full shader path.
    internal static BaseMaterial3D.BlendModeEnum StandardMode(Mode mode) => mode switch
    {
        Mode.Add => BaseMaterial3D.BlendModeEnum.Add, Mode.Subtract => BaseMaterial3D.BlendModeEnum.Sub,
        _ => BaseMaterial3D.BlendModeEnum.Mix
    };
    internal static bool RequiresSpatialShader(Settings row) => Resolve(row) is Mode.Premultiplied or Mode.Multiply ||
        (Resolve(row) != Mode.Alpha && Coverage(row) != 0);

    internal static void ApplyStandard(StandardMaterial3D material, Settings row, bool prepass,
        BaseMaterial3D.BlendModeEnum? authoredBlend = null, BaseMaterial3D.TransparencyEnum? authoredTransparency = null)
    {
        bool legacy = Authored(row) == Mode.Legacy;
        var blend = legacy && authoredBlend.HasValue ? authoredBlend.Value : StandardMode(Resolve(row));
        material.BlendMode = blend;
        int coverage = Coverage(row);
        material.Transparency = blend == BaseMaterial3D.BlendModeEnum.Mix && coverage == 1
            ? BaseMaterial3D.TransparencyEnum.AlphaScissor
            : blend == BaseMaterial3D.BlendModeEnum.Mix && coverage == 2
                ? BaseMaterial3D.TransparencyEnum.AlphaHash
                : prepass ? BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass
                    : legacy && authoredTransparency.HasValue ? authoredTransparency.Value : BaseMaterial3D.TransparencyEnum.Alpha;
        if (coverage == 1) material.Set("alpha_scissor_threshold", Cutoff(row));
    }

    // Coverage is applied after texture, tint and soft depth fade. Dither
    // uses a stable 4x4 screen-pixel Bayer pattern, independent of time.
    internal static string Fragment(string source, bool canvas, Mode mode)
    {
        string alpha = canvas ? "COLOR.a" : "ALPHA";
        string finish = "\n" + "if (kiwi_coverage == 1) { if (" + alpha +
            " < kiwi_cutoff) { discard; } " + alpha + " = 1.0; }\n" +
            "if (kiwi_coverage == 2) { vec2 p = floor(FRAGCOORD.xy); " +
            "float threshold = (4.0 * kiwi_bayer(mod(p, 2.0)) + kiwi_bayer(mod(floor(p * 0.5), 2.0)) + 0.5) / 16.0; " +
            "if (" + alpha + " < threshold) { discard; } " + alpha + " = 1.0; }\n";
        if (mode == Mode.Premultiplied)
            finish += canvas ? "COLOR.rgb *= COLOR.a;\n" : "PREMUL_ALPHA_FACTOR = ALPHA;\n";
        if (mode == Mode.Multiply)
            finish += canvas
                ? "if (COLOR.a <= 0.0) { discard; } COLOR.rgb = mix(vec3(1.0), COLOR.rgb, clamp(COLOR.a, 0.0, 1.0)); COLOR.a = 1.0;\n"
                : "if (ALPHA <= 0.0) { discard; } ALBEDO = mix(vec3(1.0), ALBEDO, clamp(ALPHA, 0.0, 1.0)); EMISSION = vec3(0.0); ALPHA = 1.0;\n";
        const string declarations = """
            uniform int kiwi_coverage = 0;
            uniform float kiwi_cutoff = 0.5;
            float kiwi_bayer(vec2 p) { return mod(p.x + p.y, 2.0) * 2.0 + p.y; }
            """;
        int end = source.LastIndexOf('}');
        if (end < 0) throw new ArgumentException("Expected a complete fragment shader.");
        return declarations + "\n" + source.Insert(end, finish);
    }

    internal static void Configure(ShaderMaterial material, int coverage, float cutoff)
    {
        material.SetShaderParameter("kiwi_coverage", Math.Clamp(coverage, 0, 2));
        material.SetShaderParameter("kiwi_cutoff", float.IsFinite(cutoff) ? Math.Clamp(cutoff, .001f, 1) : .5f);
    }
    internal static void Configure(ShaderMaterial material, Settings row) => Configure(material, Coverage(row), Cutoff(row));

    internal static Material? CanvasHead(Settings row, Material? previous)
    {
        Mode mode = Resolve(row);
        if (Coverage(row) == 0 && (mode is Mode.Alpha or Mode.Add or Mode.Subtract))
        {
            if (mode == Mode.Alpha) return null;
            var native = previous as CanvasItemMaterial ?? new CanvasItemMaterial();
            native.BlendMode = mode == Mode.Add ? CanvasItemMaterial.BlendModeEnum.Add : CanvasItemMaterial.BlendModeEnum.Sub;
            return native;
        }
        if (!CanvasShaders.TryGetValue(mode, out var shader))
        {
            shader = new Shader { Code = "shader_type canvas_item;\nrender_mode " + ShaderMode(mode) + ";\n" +
                Fragment("void fragment() { }", true, mode) };
            CanvasShaders.Add(mode, shader);
        }
        var material = previous is ShaderMaterial prior && prior.Shader == shader ? prior : new ShaderMaterial { Shader = shader };
        Configure(material, row);
        return material;
    }

    internal static ShaderMaterial SpatialHead(Settings row, bool billboard, Texture2D? texture, ShaderMaterial? previous)
    {
        var mode = Resolve(row);
        bool lit = mode != Mode.Multiply && (row.GetValueOrDefault("lighting", false).AsBool() || ParticleRenderStyle.Mode(row) == 5);
        var key = (mode, billboard, lit);
        if (!SpatialShaders.TryGetValue(key, out var shader))
        {
            shader = new Shader { Code = "shader_type spatial;\nrender_mode " + ShaderMode(mode) +
                ", cull_disabled, shadows_disabled" + (lit ? "" : ", unshaded") + ";\n" +
                (billboard ? ParticleRenderStyle.BillboardVertex : "") +
                "uniform sampler2D image_texture : source_color, hint_default_white, repeat_disable, filter_linear;\n" +
                Fragment(ParticleCpuAppearance.SpatialFragment, false, mode) };
            SpatialShaders.Add(key, shader);
        }
        var material = previous?.Shader == shader ? previous : new ShaderMaterial { Shader = shader };
        Configure(material, row);
        material.RenderPriority = ParticleRenderOrder.Priority(row);
        material.SetShaderParameter("image_texture", texture == null ? default : Variant.From(texture));
        material.SetShaderParameter("soft_distance", ParticleEmitterStack.Number(row, "depth_fade", 0, 0, 1000));
        material.SetShaderParameter("material_emission", Colors.White);
        material.SetShaderParameter("material_emission_energy", ParticleRenderStyle.Mode(row) == 5
            ? ParticleEmitterStack.Number(row, "style_emission", 0, 0, 8) : 0f);
        return material;
    }
}
