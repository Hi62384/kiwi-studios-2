using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class ParticleShaderBinding
{
    private readonly ActorShaderTimeOperations _time = new();
    private string? _sourceKey;
    private string _checkedPath = "";
    private string _externalKey = "";
    private ulong _nextSourceCheck;
    private ShaderMaterial? _material;
    private string _timeUniform = "";
    private readonly List<(StringName Name, bool Texture)> _uniforms = new();
    private readonly Dictionary<StringName, (Variant Value, int TextureState)> _overridden = new();
    internal long Revision { get; private set; }

    internal ShaderMaterial? Prepare(Resource? data, Func<Variant, Texture2D?> texture)
    {
        if (data is not ActorObjectData definition || definition.type_id != "particle_process_shader")
        {
            Rebuild("", null);
            return null;
        }
        var values = definition.values;
        var source = values.GetValueOrDefault("shader_path", "");
        var embedded = source.VariantType == Variant.Type.Object ? source.AsGodotObject() as Shader : null;
        string path = source.VariantType == Variant.Type.String ? source.AsString().Replace('\\', '/') : "";
        if (path.Length > 0) path = ProjectSettings.LocalizePath(path);
        string key = embedded == null ? ExternalSourceKey(path) : $"{embedded.GetInstanceId()}:{GD.Hash(embedded.Code)}";
        if (key != _sourceKey)
        {
            if (embedded == null && path.Length > 0 && ResourceLoader.Exists(path))
                embedded = ResourceLoader.Load<Shader>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Rebuild(key, embedded);
        }
        if (_material == null) return null;
        using var current = values.GetValueOrDefault("uniforms", new Settings()).AsGodotDictionary();
        foreach (var (name, sampler) in _uniforms)
        {
            if (current.TryGetValue(name, out var authored))
            {
                int textureState = sampler ? TextureState(authored) : 0;
                if (_overridden.TryGetValue(name, out var previous) && previous.Value.Equals(authored) &&
                    previous.TextureState == textureState) continue;
                _overridden[name] = (authored, textureState);
                Revision++;
                var parameter = sampler ? texture(authored) is { } image ? Variant.From(image) : default : authored;
                _material.SetShaderParameter(name, parameter);
            }
            else if (_overridden.Remove(name))
            {
                _material.SetShaderParameter(name, default);
                Revision++;
            }
        }
        return _material;
    }

    private string ExternalSourceKey(string path)
    {
        if (path.Length == 0) return "";
        ulong now = Time.GetTicksMsec();
        if (path != _checkedPath || now >= _nextSourceCheck)
        {
            _checkedPath = path;
            _nextSourceCheck = now + 500;
            ulong stamp = Godot.FileAccess.FileExists(path) ? Godot.FileAccess.GetModifiedTime(path) : 0;
            _externalKey = $"{path}@{stamp}";
        }
        return _externalKey;
    }

    private static int TextureState(Variant value)
    {
        string path = value.VariantType == Variant.Type.String ? value.AsString() : "";
        int settings = 0;
        if (value.VariantType == Variant.Type.Object)
        {
            var resource = value.AsGodotObject();
            var definition = resource as ActorObjectData;
            if (resource is ActorObjectReference reference)
            {
                definition = reference.embedded;
                if (reference.source == ActorObjectReference.Source.ASSET) path = reference.asset_id;
            }
            if (definition != null)
            {
                settings = GD.Hash(definition.values);
                if (definition.type_id == "image" && definition.get_value("source") is { VariantType: Variant.Type.String } image)
                    path = image.AsString();
            }
        }
        try
        {
            if (path.Length == 0) return settings;
            var file = new System.IO.FileInfo(ProjectSettings.GlobalizePath(path));
            return file.Exists ? HashCode.Combine(settings, file.LastWriteTimeUtc.Ticks, file.Length) : settings;
        }
        catch (Exception error) when (error is System.IO.IOException or ArgumentException or UnauthorizedAccessException) { return settings; }
    }

    private void Rebuild(string key, Shader? source)
    {
        if (_sourceKey == key && source == null) return;
        Revision++;
        _sourceKey = key;
        _material = null;
        _timeUniform = "";
        _uniforms.Clear();
        _overridden.Clear();
        if (source == null || source.GetMode() != Shader.Mode.Particles) return;
        using var prepared = _time.prepare(ShaderIncludes.Expand(source));
        var shader = ShaderIncludes.RuntimeCopy(source, prepared["code"].AsString());
        _material = new ShaderMaterial { Shader = shader };
        _timeUniform = prepared["uniform"].AsString();
        using var uniforms = shader.GetShaderUniformList();
        foreach (var raw in uniforms)
        {
            using var uniform = raw.AsGodotDictionary();
            string name = uniform.GetValueOrDefault("name", "").AsString();
            if (name.Length > 0 && name != _timeUniform)
                _uniforms.Add((new StringName(name), uniform.GetValueOrDefault("type", 0).AsInt32() == (int)Variant.Type.Object));
        }
    }

    internal void SetTime(double time)
    {
        if (_material != null && _timeUniform.Length > 0) _material.SetShaderParameter(_timeUniform, time);
    }

    internal void Invalidate()
    {
        _sourceKey = null;
        _nextSourceCheck = 0;
    }
}
