using Godot;
using System;
using System.Text.RegularExpressions;
using Settings = Godot.Collections.Dictionary;

// Per-layer material copies keep the authored resource and other instances
// unchanged. The material owns its complete shader, including UVs, lighting,
// blending and any billboard/trail vertex behavior.
internal sealed class ParticleCustomMaterial
{
    internal const string HeadField = "particle_shader_material", TrailField = "particle_trail_shader_material";
    private string _path = "", _shaderPath = "";
    private ulong _checkedAt, _stamp, _shaderStamp;
    private bool _exists, _canvas, _nativeTrail;
    private int _sourcePriority;
    private ShaderMaterial? _material;
    internal ClockBinding Clock { get; private set; }

    // Explicit shader clocks are in actor source-clip seconds and elapsed
    // effect seconds (a native secondary chain shares the root burst clock).
    // No global uniforms, wall time, or per-frame resource construction.
    internal const string ClipClock = "kiwi_clip_time", EffectClock = "kiwi_effect_time";
    internal readonly record struct ClockBinding(ShaderMaterial? Material, bool Clip, bool Effect)
    {
        internal bool Active => Material != null && (Clip || Effect);
        internal static ClockBinding Bind(ShaderMaterial? material)
        {
            if (material?.Shader is not { } shader) return default;
            string code = WithoutComments(shader.Code);
            bool Declared(string name) => Regex.IsMatch(code, @"(?<![\w])uniform\s+float\s+" + name + @"\s*(?:[;:=])") &&
                !Regex.IsMatch(code, @"\b(?:global|instance)\s+uniform\s+float\s+" + name + @"\b");
            bool clip = Declared(ClipClock), effect = Declared(EffectClock);
            return clip || effect ? new(material, clip, effect) : default;
        }
        internal void Sample(double clipTime, double effectTime)
        {
            if (!Active) return;
            static float Finite(double time) => double.IsFinite(time) ? (float)Math.Clamp(time, -1e7, 1e7) : 0;
            if (Clip) Material!.SetShaderParameter(ClipClock, Finite(clipTime));
            if (Effect) Material!.SetShaderParameter(EffectClock, Finite(Math.Max(0, effectTime)));
        }
        internal ClockBinding IndependentCopy()
        {
            if (!Active || Material!.Duplicate(false) is not ShaderMaterial copy) return default;
            return new(copy, Clip, Effect);
        }
    }

    private static string WithoutComments(string code) => Regex.Replace(code, @"/\*[\s\S]*?\*/|//[^\r\n]*", "");

    private static string LocalPath(string path)
    {
        if (path.StartsWith("uid://", StringComparison.Ordinal))
        {
            long uid = ResourceUid.TextToId(path);
            return ResourceUid.HasId(uid) ? ResourceUid.GetIdPath(uid) : "";
        }
        if (path.Length == 0 || path.StartsWith("res://", StringComparison.Ordinal) ||
            path.StartsWith("user://", StringComparison.Ordinal)) return path;
        string resolved = ProjectAssetReference.Resolve(path, ProjectAssetReference.Root());
        return resolved.Length == 0 ? "" : ProjectSettings.LocalizePath(resolved);
    }
    private static ulong Stamp(string path) => path.Length > 0 && Godot.FileAccess.FileExists(path)
        ? Godot.FileAccess.GetModifiedTime(path) : 0;
    internal static bool Compatible(ShaderMaterial? material, bool canvas, bool nativeTrail)
    {
        if (material?.Shader is not { } shader || (int)shader.GetMode() != (canvas ? 1 : 0)) return false;
        return !nativeTrail || canvas || Regex.IsMatch(shader.Code, @"\brender_mode\s+[^;]*\bparticle_trails\b");
    }

    internal ShaderMaterial? Resolve(string path, bool canvas, bool nativeTrail, int priority)
    {
        if (path.Length == 0)
        {
            _path = _shaderPath = ""; _material = null; Clock = default; _exists = false; _stamp = _shaderStamp = 0;
            return null;
        }
        ulong now = Time.GetTicksMsec();
        bool changed = path != _path || canvas != _canvas || nativeTrail != _nativeTrail;
        if (changed || now - _checkedAt >= 1000)
        {
            _checkedAt = now;
            string local = LocalPath(path);
            bool exists = local.Length > 0 && ResourceLoader.Exists(local);
            ulong stamp = Stamp(local), shaderStamp = Stamp(_shaderPath);
            bool reload = changed || exists != _exists || stamp != _stamp || shaderStamp != _shaderStamp;
            _path = path; _canvas = canvas; _nativeTrail = nativeTrail; _exists = exists; _stamp = stamp;
            if (reload)
            {
                _material = null; Clock = default; _shaderPath = ""; _shaderStamp = 0;
                if (exists)
                {
                    using var loaded = ResourceLoader.Load(local, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                    if (loaded is ShaderMaterial source && Compatible(source, canvas, nativeTrail))
                    {
                        _sourcePriority = source.RenderPriority;
                        _shaderPath = LocalPath(source.Shader!.ResourcePath);
                        _shaderStamp = Stamp(_shaderPath);
                        _material = source.Duplicate(false) as ShaderMaterial;
                        Clock = ClockBinding.Bind(_material);
                    }
                }
            }
        }
        if (_material != null && !canvas)
            _material.RenderPriority = Math.Clamp(_sourcePriority + priority, -128, 127);
        return _material;
    }

    // Isolated deterministic captures cannot encode screen-dependent blends
    // or arbitrary wall-clock/global shader evaluation. Inspect direct code;
    // includes are deliberately rejected because they are not inspected here.
    internal static string BakeError(string path, bool canvas)
    {
        var resolver = new ParticleCustomMaterial();
        var material = resolver.Resolve(path, canvas, false, 0);
        if (material?.Shader is not { } shader) return "A custom particle shader material is missing or incompatible.";
        string code = WithoutComments(shader.Code);
        if (Regex.IsMatch(code, @"\b(TIME|hint_screen_texture|blend_sub|blend_mul)\b|#\s*include|\bglobal\s+uniform\b"))
            return "This custom shader depends on wall-clock, scene background or external shader state. Use uniform float kiwi_clip_time or kiwi_effect_time instead of TIME, or use scene rendering.";
        return "";
    }
}
