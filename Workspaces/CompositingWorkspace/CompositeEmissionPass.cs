using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

internal static class CompositeEmissionPass
{
    private static readonly Regex SpatialHeader = new(@"^\s*shader_type\s+spatial\s*;", RegexOptions.CultureInvariant);
    private static readonly Regex RenderModes = new(@"\brender_mode\s+([^;]+);", RegexOptions.CultureInvariant);
    private static readonly Regex Fragment = new(@"\bvoid\s+fragment\s*\(\s*\)\s*\{", RegexOptions.CultureInvariant);
    private static readonly Regex Alpha = new(@"\bALPHA\b", RegexOptions.CultureInvariant);
    private static readonly Regex AlphaScissor = new(@"\bALPHA_SCISSOR_THRESHOLD\b", RegexOptions.CultureInvariant);
    private static readonly Regex ReturnVoid = new(@"\breturn\s*;", RegexOptions.CultureInvariant);
    private static readonly Dictionary<(string Code, bool Identity), (Shader Shader, string Uniform)> ShaderVariants = new();

    private static (Shader Shader, string Uniform)? IsolatedVariant(string code, bool identity)
    {
        if (ShaderVariants.TryGetValue((code, identity), out var cached)) return cached;
        string sourceCode = code;
        string parsed = ShaderIncludes.MaskComments(code);
        var header = SpatialHeader.Match(parsed);
        if (!header.Success || ShaderIncludes.HasInclude(parsed)) return null;
        var declaration = RenderModes.Match(parsed, header.Length);
        var flags = declaration.Success
            ? declaration.Groups[1].Value.Split(',').Select(mode => mode.Trim()).Where(mode => mode != "unshaded").ToList()
            : new List<string>();
        foreach (string flag in new[] { "ambient_light_disabled", "fog_disabled", "shadows_disabled" })
            if (!flags.Contains(flag, StringComparer.Ordinal)) flags.Add(flag);
        string replacement = "\nrender_mode " + string.Join(", ", flags) + ";\n";
        string uniform = "";
        if (identity)
        {
            uniform = "kiwi_composite_identity";
            while (parsed.Contains(uniform, StringComparison.Ordinal)) uniform += "_";
            replacement += $"uniform vec3 {uniform};\n";
            // Keep authored vertex displacement, its varyings and the full fragment coverage logic.
            string writeId = $"\nEMISSION = {uniform};\n";
            if (Alpha.IsMatch(parsed) && !AlphaScissor.IsMatch(parsed))
                writeId += "ALPHA_SCISSOR_THRESHOLD = 0.5;\n";
            var fragment = Fragment.Match(parsed);
            if (fragment.Success)
            {
                int body = fragment.Index + fragment.Length;
                int depth = 1;
                int end = body;
                while (end < parsed.Length && depth > 0)
                {
                    if (parsed[end] == '{') depth++;
                    if (parsed[end] == '}') depth--;
                    end++;
                }
                if (depth != 0) return null;
                code = code.Insert(end - 1, writeId);
                // A return may be the unbraced body of a conditional. Wrap it so both statements
                // keep the same scope and the authored discard paths stay untouched.
                var returns = ReturnVoid.Matches(parsed, body);
                for (int index = returns.Count - 1; index >= 0; index--)
                {
                    var exit = returns[index];
                    if (exit.Index + exit.Length >= end) continue;
                    code = code.Remove(exit.Index, exit.Length).Insert(exit.Index, "{" + writeId + "return; }");
                }
            }
            else code += "\nvoid fragment() {" + writeId + "}\n";
        }
        string isolatedCode = declaration.Success
            ? code[..declaration.Index] + replacement + code[(declaration.Index + declaration.Length)..]
            : code.Insert(header.Length, replacement);
        if (ShaderVariants.Count >= 32) ShaderVariants.Clear();
        var isolated = new Shader { Code = isolatedCode };
        var result = (isolated, uniform);
        ShaderVariants.Add((sourceCode, identity), result);
        return result;
    }

    private static ShaderMaterial? IsolateShader(ShaderMaterial source, int? id)
    {
        if (source.Shader is not { } shader || IsolatedVariant(ShaderIncludes.Expand(shader), id != null) is not { } isolated) return null;
        var material = new ShaderMaterial { Shader = isolated.Shader };
        using var uniforms = shader.GetShaderUniformList();
        foreach (var raw in uniforms)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var uniform = raw.AsGodotDictionary();
            string name = uniform.GetValueOrDefault("name", "").AsString();
            if (name.Length == 0) continue;
            Variant value = source.GetShaderParameter(name);
            if (value.VariantType == Variant.Type.Nil &&
                uniform.GetValueOrDefault("type", 0).AsInt32() == (int)Variant.Type.Object &&
                shader.GetDefaultTextureParameter(name, 0) is { } defaultTexture)
                value = Variant.From(defaultTexture);
            if (value.VariantType != Variant.Type.Nil) material.SetShaderParameter(name, value);
        }
        if (id.HasValue)
        {
            Color color = CompositeObjectIds.Encode(id.Value);
            material.SetShaderParameter(isolated.Uniform, new Vector3(color.R, color.G, color.B));
        }
        return material;
    }

    internal static void Prep(SubViewport viewport, Camera3D camera, List<Action> restore,
        IReadOnlyDictionary<string, int>? objectIds = null, CompositeMaterialIds? materialIds = null)
    {
        var environment = camera.Environment;
        restore.Add(() => { if (GodotObject.IsInstanceValid(camera)) camera.Environment = environment; });
        camera.Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.ClearColor,
            AmbientLightSource = Godot.Environment.AmbientSource.Disabled,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Disabled
        };
        var copies = new Dictionary<(Material? Material, int Id), Material>();
        bool identityPass = objectIds != null || materialIds != null;
        var dark = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Black };
        Material Isolate(Material? input, int id)
        {
            var key = (input, id);
            if (copies.TryGetValue(key, out var isolated)) return isolated;
            if (input is ShaderMaterial shader && IsolateShader(shader, identityPass ? id : null) is { } custom)
            {
                copies[key] = custom;
                return custom;
            }
            if (input is BaseMaterial3D || identityPass)
            {
                var emission = input is BaseMaterial3D native ? (BaseMaterial3D)native.Duplicate() : new StandardMaterial3D();
                // The lit shader keeps emission separate while retaining texture UVs, alpha and depth behavior.
                emission.ShadingMode = BaseMaterial3D.ShadingModeEnum.PerPixel;
                emission.DisableAmbientLight = true;
                emission.DisableFog = true;
                emission.NextPass = null;
                if (identityPass)
                {
                    emission.EmissionEnabled = id != 0;
                    emission.Emission = CompositeObjectIds.Encode(id).LinearToSrgb();
                    emission.EmissionEnergyMultiplier = 1;
                    emission.EmissionTexture = null;
                    if (emission.Transparency is not (BaseMaterial3D.TransparencyEnum.Disabled or
                        BaseMaterial3D.TransparencyEnum.AlphaScissor or BaseMaterial3D.TransparencyEnum.AlphaHash))
                    {
                        emission.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                        emission.AlphaScissorThreshold = .5f;
                    }
                }
                isolated = emission;
            }
            else isolated = dark;
            copies[key] = isolated;
            return isolated;
        }

        foreach (string type in new[] { "Light3D", "ReflectionProbe", "VoxelGI", "Decal", "FogVolume" })
        foreach (var node in viewport.FindChildren("*", type, true, false))
        {
            if (node is not Node3D { Visible: true } lighting) continue;
            restore.Add(() => { if (GodotObject.IsInstanceValid(lighting)) lighting.Visible = true; });
            lighting.Visible = false;
        }
        foreach (var node in viewport.FindChildren("*", "GeometryInstance3D", true, false))
        {
            if (node is not GeometryInstance3D { Visible: true } geometry) continue;
            int id = objectIds == null ? 0 : CompositeObjectIds.ForGeometry(geometry, objectIds);
            if (geometry.MaterialOverride is { } current)
            {
                restore.Add(() => { if (GodotObject.IsInstanceValid(geometry)) geometry.MaterialOverride = current; });
                geometry.MaterialOverride = Isolate(current, materialIds?.ForSurface(geometry, -1) ?? id);
            }
            else if (geometry is MeshInstance3D { Mesh: { } surface } mesh)
            {
                for (int index = 0; index < surface.GetSurfaceCount(); index++)
                {
                    var material = mesh.GetActiveMaterial(index);
                    if (material == null && !identityPass) continue;
                    int slot = index;
                    var original = mesh.GetSurfaceOverrideMaterial(slot);
                    restore.Add(() => { if (GodotObject.IsInstanceValid(mesh)) mesh.SetSurfaceOverrideMaterial(slot, original); });
                    mesh.SetSurfaceOverrideMaterial(slot, Isolate(material, materialIds?.ForSurface(geometry, slot) ?? id));
                }
            }
            else
            {
                restore.Add(() => { if (GodotObject.IsInstanceValid(geometry)) geometry.MaterialOverride = null; });
                geometry.MaterialOverride = identityPass ? Isolate(null, materialIds?.ForSurface(geometry, -1) ?? id) : dark;
            }
            if (geometry.MaterialOverlay is not { } overlay) continue;
            restore.Add(() => { if (GodotObject.IsInstanceValid(geometry)) geometry.MaterialOverlay = overlay; });
            geometry.MaterialOverlay = null;
        }
    }
}
