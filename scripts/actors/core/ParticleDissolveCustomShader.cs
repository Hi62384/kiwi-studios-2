using Godot;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

// Non-destructive injection for standard local/world-coordinate custom shader
// entry points. Deliberately reject ambiguous preprocessors, clip-space
// overrides and additional passes instead of silently breaking a material.
internal sealed class ParticleDissolveCustomShader : IDisposable
{
    internal const string Prefix = "kiwi_vfx_dissolve_";
    private readonly Shader _source;
    private readonly string _sourceCode;
    internal readonly Shader Program;
    private readonly string[] _uniforms;
    private static readonly Regex Header = new(@"\bshader_type\s+(spatial|canvas_item)\s*;", RegexOptions.CultureInvariant);
    private static readonly Regex Render = new(@"\brender_mode\s+[^;]+;", RegexOptions.CultureInvariant);
    private static readonly Regex Directives = new(@"(?m)^\s*#", RegexOptions.CultureInvariant);
    private static readonly Regex Reserved = new(@"\b(?:skip_vertex_transform|POSITION)\b", RegexOptions.CultureInvariant);
    private static readonly Regex CommonIdentifiers = new(
        @"\b(progress|slice_low|slice_high|slice_axis|edge_color|edge_width|dissolve_mode|dissolve_seed|noise_scale|noise_mix|reverse_pattern|canvas_source|bounds_min|bounds_size|dissolve_mask|dissolve_local|field_hash|field_noise|field_threshold|dissolve_edge)\b",
        RegexOptions.CultureInvariant);
    private ParticleDissolveCustomShader(Shader source, Shader program, string[] uniforms)
    {
        _source = source; _sourceCode = source.Code; Program = program; _uniforms = uniforms;
    }

    internal bool Matches(ShaderMaterial source) => source.Shader == _source &&
        source.NextPass == null && _source.Code == _sourceCode;

    // Keep authored function bodies verbatim except for the two inserted
    // snippets. A conditional early return must not bypass the snippets.
    private static bool InsertEntry(ref string source, string entry, string first, string last)
    {
        string masked = ShaderIncludes.MaskComments(source);
        var entries = Regex.Matches(masked, @"\bvoid\s+" + entry + @"\s*\(\s*\)\s*\{");
        if (entries.Count > 1) return false;
        if (entries.Count == 0)
        {
            if (Regex.IsMatch(masked, @"\bvoid\s+" + entry + @"\s*\(")) return false;
            source += "\nvoid " + entry + "() {\n" + first + "\n" + last + "\n}\n";
            return true;
        }
        int open = entries[0].Index + entries[0].Length - 1, close = open + 1, depth = 1;
        while (close < masked.Length)
        {
            char ch = masked[close];
            if (ch == '{') depth++;
            else if (ch == '}' && --depth == 0) break;
            close++;
        }
        if (depth != 0 || close >= masked.Length) return false;
        string body = source.Substring(open + 1, close - open - 1);
        string parsed = masked.Substring(open + 1, close - open - 1);
        var returns = Regex.Matches(parsed, @"\breturn\s*;");
        for (int n = returns.Count - 1; n >= 0; n--)
        {
            var match = returns[n];
            body = body.Remove(match.Index, match.Length)
                .Insert(match.Index, "{\n" + last + "\nreturn;\n}");
        }
        source = source[..(open + 1)] + "\n" + first + "\n" + body + "\n" + last + "\n" + source[close..];
        return true;
    }

    internal static ParticleDissolveCustomShader? Create(ShaderMaterial material, bool canvas, string common)
    {
        if (material.Shader is not { } original || material.NextPass != null) return null;
        string code = ShaderIncludes.Expand(original);
        if (code.Length == 0 || code.Length > 262144) return null;
        string masked = ShaderIncludes.MaskComments(code);
        var header = Header.Match(masked);
        if (!header.Success || header.Groups[1].Value != (canvas ? "canvas_item" : "spatial") ||
            Directives.IsMatch(masked) || Reserved.IsMatch(masked) || masked.Contains(Prefix, StringComparison.Ordinal)) return null;

        string P(string name) => Prefix + name;
        bool world = Regex.IsMatch(masked, @"\bworld_vertex_coords\b");
        string position = canvas ? "vec3(VERTEX,0.0)" : world ?
            "(" + P("source_inverse") + "*vec4(VERTEX,1.0)).xyz" :
            "(" + P("source_inverse") + "*MODEL_MATRIX*vec4(VERTEX,1.0)).xyz";
        string vertex = P("dissolve_local") + "=" + position + ";";
        string first = "float " + P("rim") + "=" + P("dissolve_edge") + "();";
        string color = canvas ?
            "COLOR.rgb=mix(COLOR.rgb," + P("edge_color") + ".rgb," + P("rim") + "*" + P("edge_color") + ".a);" :
            "EMISSION+=" + P("edge_color") + ".rgb*" + P("edge_color") + ".a*" + P("rim") + "*2.0;";
        if (!InsertEntry(ref code, "vertex", "", vertex) || !InsertEntry(ref code, "fragment", first, color)) return null;
        string globals = CommonIdentifiers.Replace(common, m => P(m.Value));
        if (!canvas) globals += "\nuniform mat4 " + P("source_inverse") + ";\n";
        // All render_mode declarations remain ahead of injected uniforms.
        int at = header.Index + header.Length;
        foreach (Match render in Render.Matches(masked)) at = Math.Max(at, render.Index + render.Length);
        code = code.Insert(at, "\n" + globals + "\n");
        var names = new List<string>();
        using (var uniforms = original.GetShaderUniformList())
        {
            if (uniforms.Count > 256) return null;
            foreach (var raw in uniforms)
            {
                using var uniform = raw.AsGodotDictionary();
                string name = uniform.GetValueOrDefault("name", "").AsString();
                if (name.Length > 0) names.Add(name);
            }
        }
        Shader shader = ShaderIncludes.RuntimeCopy(original, code);
        // Force reflection while the replacement is prepared. Unsupported
        // programs are kept on the original material, never applied as blanks.
        using var reflected = shader.GetShaderUniformList();
        bool found = false;
        foreach (var raw in reflected)
        {
            using var uniform = raw.AsGodotDictionary();
            if (uniform.GetValueOrDefault("name", "").AsString() == P("progress")) { found = true; break; }
        }
        if (!found) { shader.Dispose(); return null; }
        return new ParticleDissolveCustomShader(original, shader, names.ToArray());
    }

    internal void CopyParameters(ShaderMaterial source, ShaderMaterial target)
    {
        foreach (string name in _uniforms) target.SetShaderParameter(name, source.GetShaderParameter(name));
        target.RenderPriority = source.RenderPriority;
    }

    public void Dispose() => Program.Dispose();
}
