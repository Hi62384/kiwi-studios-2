using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class GrowthMaterialOperations : RefCounted
{
    private static readonly Dictionary<string, long> Versions = new(StringComparer.Ordinal);
    private static readonly object VersionLock = new();
    private Shader? _shader;
    private readonly Dictionary<int, Shader> _variants = new();
    private static readonly string[] TextureFields = { "albedo_texture", "roughness_texture", "normal_texture", "alpha_texture" };
    private static readonly (StringName Name, Func<KiwiGrowthMaterial, Variant> Read)[] Uniforms =
    {
        (nameof(KiwiGrowthMaterial.root_color), source => source.root_color),
        (nameof(KiwiGrowthMaterial.tip_color), source => source.tip_color),
        (nameof(KiwiGrowthMaterial.highlight_color), source => source.highlight_color),
        (nameof(KiwiGrowthMaterial.roughness), source => source.roughness),
        (nameof(KiwiGrowthMaterial.specular), source => source.specular),
        (nameof(KiwiGrowthMaterial.secondary_highlight), source => source.secondary_highlight),
        (nameof(KiwiGrowthMaterial.highlight_shift), source => source.highlight_shift),
        (nameof(KiwiGrowthMaterial.backlight), source => source.backlight),
        (nameof(KiwiGrowthMaterial.opacity), source => source.opacity),
        (nameof(KiwiGrowthMaterial.emission), source => source.emission),
        (nameof(KiwiGrowthMaterial.variation), source => source.variation),
        (nameof(KiwiGrowthMaterial.bands), source => source.bands),
        (nameof(KiwiGrowthMaterial.edge_softness), source => source.edge_softness),
        (nameof(KiwiGrowthMaterial.outline), source => source.outline),
        (nameof(KiwiGrowthMaterial.outline_color), source => source.outline_color),
        (nameof(KiwiGrowthMaterial.shaft_color), source => source.shaft_color),
        (nameof(KiwiGrowthMaterial.feather_detail), source => source.feather_detail),
        (nameof(KiwiGrowthMaterial.feather_barb_count), source => source.feather_barb_count),
        (nameof(KiwiGrowthMaterial.feather_barb_sweep), source => source.feather_barb_sweep),
        (nameof(KiwiGrowthMaterial.feather_barb_separation), source => source.feather_barb_separation),
        (nameof(KiwiGrowthMaterial.iridescence), source => source.iridescence),
        (nameof(KiwiGrowthMaterial.feather_pattern), source => source.feather_pattern),
        (nameof(KiwiGrowthMaterial.feather_pattern_color), source => source.feather_pattern_color),
        (nameof(KiwiGrowthMaterial.feather_pattern_scale), source => source.feather_pattern_scale),
        (nameof(KiwiGrowthMaterial.feather_pattern_width), source => source.feather_pattern_width),
        (nameof(KiwiGrowthMaterial.left_vane_color), source => source.left_vane_color),
        (nameof(KiwiGrowthMaterial.right_vane_color), source => source.right_vane_color),
        (nameof(KiwiGrowthMaterial.shaft_roughness), source => source.shaft_roughness),
        (nameof(KiwiGrowthMaterial.pattern), source => source.pattern),
        (nameof(KiwiGrowthMaterial.pattern_color), source => source.pattern_color),
        (nameof(KiwiGrowthMaterial.pattern_scale), source => source.pattern_scale),
        (nameof(KiwiGrowthMaterial.pattern_rotation), source => source.pattern_rotation),
        (nameof(KiwiGrowthMaterial.pattern_mix), source => source.pattern_mix),
        (nameof(KiwiGrowthMaterial.pattern_seed), source => source.pattern_seed),
        (nameof(KiwiGrowthMaterial.texture_scale), source => source.texture_scale),
        (nameof(KiwiGrowthMaterial.texture_offset), source => source.texture_offset),
        (nameof(KiwiGrowthMaterial.texture_rotation), source => source.texture_rotation),
    };
    private static Variant Get(Settings values, Variant key, Variant fallback = default) => values.TryGetValue(key, out var value) ? value : fallback;
    private static Variant ObjectValue(GodotObject? value) => value != null ? Variant.From(value) : default;
    private static long Hash(Variant value) => unchecked((uint)GD.Hash(value));
    private static string Identity(string path) => ProjectSettings.GlobalizePath(path).Replace('\\', '/').SimplifyPath();
    public long source_version(string path) { lock (VersionLock) return Versions.GetValueOrDefault(Identity(path)); }
    public void invalidate_source(Variant source)
    {
        string path = source.VariantType == Variant.Type.Object && source.AsGodotObject() is Resource resource ? resource.ResourcePath : source.AsString();
        if (path.Length == 0) return; string identity = Identity(path); lock (VersionLock) Versions[identity] = Versions.GetValueOrDefault(identity) + 1;
    }
    public Resource copy_material(Resource source, bool unique)
    {
        var material = (KiwiGrowthMaterial)source;
        var result = (KiwiGrowthMaterial)material.Duplicate(false);
        if (unique)
        {
            result.asset_id = Guid.NewGuid().ToString("N");
            result.linked_source = "";
            result.custom_asset = material.custom_asset?.copy_object();
            result.custom = material.custom?.Duplicate(false) as Material;
        }
        result.texture_sources = material.texture_sources.Duplicate(true);
        result.texture_stamps = material.texture_stamps.Duplicate();
        result.gradient = material.gradient?.Duplicate(true) as Gradient;
        foreach (string field in TextureFields)
            if (ReadTexture(material, field) is NoiseTexture2D noise)
                SetTexture(result, field, noise.Duplicate(true) as NoiseTexture2D);
        return result;
    }
    public GArray noise_signature(NoiseTexture2D texture)
    {
        var settings = new GArray();
        if (texture.Noise != null)
        {
            foreach (var property in texture.Noise.GetPropertyList())
            {
                if ((property["usage"].AsInt64() & (long)PropertyUsageFlags.Storage) == 0) continue; Variant value = texture.Noise.Get(property["name"].AsStringName());
                if (value.VariantType is Variant.Type.Float or Variant.Type.Int or Variant.Type.Bool or Variant.Type.Vector3) settings.Add(new GArray { property["name"], value });
            }
        }
        return new GArray { texture.Width, texture.Height, texture.AsNormalMap, texture.BumpStrength, texture.Seamless, settings };
    }
    public long signature(Resource source)
    {
        var material = (KiwiGrowthMaterial)source;
        using var values = new GArray { material.title, material.asset_id, material.linked_source,
            material.mode, material.coverage, ObjectValue(material.custom), ObjectValue(material.custom_asset),
            material.texture_sources };
        foreach (var uniform in Uniforms) values.Add(uniform.Read(material));
        foreach (string field in TextureFields)
        {
            var texture = ReadTexture(material, field);
            values.Add(texture is NoiseTexture2D noise ? noise_signature(noise) : ObjectValue(texture));
        }
        if (material.gradient is Gradient gradient)
            values.Add(new GArray { gradient.Colors, gradient.Offsets,
                (int)gradient.InterpolationMode, (int)gradient.InterpolationColorSpace });
        return Hash(values);
    }

    private static Texture2D? ReadTexture(KiwiGrowthMaterial source, string slot) => slot switch
    {
        "albedo_texture" => source.albedo_texture,
        "roughness_texture" => source.roughness_texture,
        "normal_texture" => source.normal_texture,
        "alpha_texture" => source.alpha_texture,
        _ => null
    };

    private static void SetTexture(KiwiGrowthMaterial source, string slot, Texture2D? texture)
    {
        switch (slot)
        {
            case "albedo_texture": source.albedo_texture = texture; break;
            case "roughness_texture": source.roughness_texture = texture; break;
            case "normal_texture": source.normal_texture = texture; break;
            case "alpha_texture": source.alpha_texture = texture; break;
        }
    }

    public Variant asset_values(Variant value, int depth)
    {
        if (depth > 12) return default;
        if (value.VariantType == Variant.Type.Object)
        {
            switch (value.AsGodotObject())
            {
                case ActorObjectData data:
                    return new GArray { data.type_id, asset_values(data.values, depth + 1) };
                case ActorObjectReference reference:
                    return asset_values(ObjectValue(ActorAnimation.resolve_reference(reference)), depth + 1);
                case Shader shader:
                    return shader.Code;
            }
        }
        if (value.VariantType == Variant.Type.String && value.AsString().GetExtension().Equals("gdshader", StringComparison.OrdinalIgnoreCase))
        {
            string path = value.AsString();
            return new GArray { value, Godot.FileAccess.GetModifiedTime(path), source_version(path) };
        }
        if (value.VariantType == Variant.Type.Dictionary)
        {
            var result = new Settings();
            using var source = value.AsGodotDictionary();
            foreach (var pair in source) result[pair.Key] = asset_values(pair.Value, depth + 1);
            return result;
        }
        if (value.VariantType == Variant.Type.Array)
        {
            var result = new GArray();
            using var source = value.AsGodotArray();
            foreach (var child in source) result.Add(asset_values(child, depth + 1));
            return result;
        }
        return value;
    }

    public Material? from_asset(Resource? resource)
    {
        if (resource is Material material) return material;
        if (resource is not ActorObjectData data) return null;
        string type = data.type_id;
        if (type == "natural_material")
            return NaturalMaterialEngine.create_spatial_material(data.get_value("material_settings", new Settings()).AsGodotDictionary());
        var adapter = new BasicActorRuntime();
        Material? result = null;
        try
        {
            if (type == "shader_material") result = adapter._create_shader_material(data);
            else if (type == "material")
            {
                adapter.material = new StandardMaterial3D();
                adapter._apply_standard_material(data);
                result = adapter.material;
            }
        }
        finally { adapter.Free(); }
        if (result is ShaderMaterial shaderMaterial && shaderMaterial.Shader?.GetMode() != Shader.Mode.Spatial) return null;
        return result;
    }

    public Material prepare_custom(Resource resource)
    {
        var source = (KiwiGrowthMaterial)resource;
        var custom = source.custom;
        if (custom is not ShaderMaterial material)
        {
            source.runtime_key = Hash(ObjectValue(custom));
            return custom!;
        }
        var shader = material.Shader;
        if (shader == null) return material;
        using var uniforms = new Settings();
        foreach (var row in shader.GetShaderUniformList())
        {
            using var property = row.AsGodotDictionary();
            var name = property["name"].AsStringName();
            uniforms[name] = material.GetShaderParameter(name);
        }
        using var signature = new GArray { shader.Code, uniforms };
        long key = Hash(signature);
        if (source.custom_runtime is ShaderMaterial copy && key == source.custom_key) return copy;
        using var prepared = ActorShaderTime.prepare(shader.Code);
        copy = source.custom_runtime as ShaderMaterial ?? new ShaderMaterial();
        string code = prepared["code"].AsString();
        if (copy.Shader?.Code != code) copy.Shader = new Shader { Code = code };
        foreach (var uniform in uniforms) copy.SetShaderParameter(uniform.Key.AsStringName(), uniform.Value);
        string time = prepared["uniform"].AsString();
        if (time.Length == 0) time = material.GetMeta("kiwi_time_uniform", "").AsString();
        copy.SetMeta("kiwi_time_uniform", time);
        source.custom_runtime = copy;
        source.custom_key = source.runtime_key = key;
        return copy;
    }

    public Resource preset(string name)
    {
        var result = new KiwiGrowthMaterial(); result.Set("title", name);
        void Set(string field, Variant value) => result.Set(field, value);
        switch (name)
        {
            case "Black hair": Set("root_color", new Color(.012f, .009f, .008f)); Set("tip_color", new Color(.055f, .03f, .02f)); Set("roughness", .4); Set("specular", .35); break;
            case "Warm hair": Set("root_color", new Color(.08f, .025f, .01f)); Set("tip_color", new Color(.32f, .12f, .035f)); Set("roughness", .45); break;
            case "Pale fur": Set("root_color", new Color(.28f, .25f, .22f)); Set("tip_color", new Color(.75f, .72f, .65f)); Set("roughness", .8); break;
            case "Striped coat": Set("root_color", new Color(.3f, .18f, .065f)); Set("tip_color", new Color(.65f, .42f, .15f)); Set("pattern", 1); Set("pattern_color", new Color(.025f, .02f, .01f)); Set("pattern_scale", 3.0); Set("roughness", .7); break;
            case "Flight feathers": Set("root_color", new Color(.42f, .23f, .08f)); Set("tip_color", new Color(.12f, .055f, .02f)); Set("feather_pattern", 1); Set("feather_pattern_width", .3); Set("specular", .2); break;
            case "Iridescent feathers": Set("root_color", new Color(.015f, .07f, .08f)); Set("tip_color", new Color(.12f, .2f, .25f)); Set("iridescence", .8); Set("roughness", .28); break;
            case "Stylized ink": Set("mode", 1); Set("root_color", new Color(.025f, .03f, .06f)); Set("tip_color", new Color(.13f, .18f, .3f)); Set("bands", 3); Set("outline", .04); Set("specular", .15); break;
        }
        return result;
    }
    public Resource style_preset(string name)
    {
        var result = new KiwiGrowthStyle();
        var presets = KiwiGrowthStyle.presets(); result.Set("title", name); result.Set("values", Get(presets, name, new Settings()).AsGodotDictionary().Duplicate(true)); return result;
    }
    public Material material(Resource resource)
    {
        var source = (KiwiGrowthMaterial)resource;
        if (source.mode == 2)
        {
            if (source.custom_asset is ActorObjectData asset)
            {
                long key = Hash(asset_values(asset, 0));
                if (key != source.custom_asset_key)
                {
                    source.custom_asset_key = key;
                    source.custom = from_asset(asset);
                }
            }
            if (source.custom != null) return prepare_custom(source);
        }
        UpdateTextures(source);
        _shader ??= GD.Load<Shader>("res://Workspaces/ModelWorkspace/growth/growth_surface.gdshader");
        int coverage = (int)source.coverage;
        int variant = coverage == 0 && source.opacity < .999 ? 1 : coverage;
        if (variant > 0 && !_variants.ContainsKey(variant))
        {
            string code = _shader.Code;
            code = variant == 1 ? code.Replace("ALPHA_SCISSOR_THRESHOLD=.4;", "ALPHA_HASH_SCALE=1.;", StringComparison.Ordinal) :
                code.Replace("depth_prepass_alpha;", "depth_prepass_alpha, alpha_to_coverage;", StringComparison.Ordinal)
                    .Replace("ALPHA_SCISSOR_THRESHOLD=.4;", "ALPHA_SCISSOR_THRESHOLD=.4; ALPHA_ANTIALIASING_EDGE=.3;", StringComparison.Ordinal);
            _variants[variant] = new Shader { Code = code };
        }
        var selected = _variants.GetValueOrDefault(variant, _shader);
        var runtime = source.runtime ??= new ShaderMaterial();
        bool shaderChanged = runtime.Shader != selected;
        if (shaderChanged) runtime.Shader = selected;
        long next = signature(source);
        if (!shaderChanged && next == source.runtime_key) return runtime;
        source.runtime_key = next;
        foreach (var uniform in Uniforms) runtime.SetShaderParameter(uniform.Name, uniform.Read(source));
        runtime.SetShaderParameter("stylized", source.mode == 1);
        foreach (string slot in TextureFields)
        {
            var texture = ReadTexture(source, slot);
            runtime.SetShaderParameter("use_" + slot, texture != null);
            runtime.SetShaderParameter(slot, ObjectValue(texture));
        }
        var gradient = source.gradient;
        runtime.SetShaderParameter("use_gradient", gradient != null);
        runtime.SetShaderParameter("gradient_texture",
            ObjectValue(gradient != null ? new GradientTexture1D { Gradient = gradient } : null));
        return runtime;
    }

    private void UpdateTextures(KiwiGrowthMaterial source)
    {
        var stamps = source.texture_stamps;
        foreach (var pair in source.texture_sources)
        {
            string slot = pair.Key.AsString();
            string path = pair.Value.AsString();
            bool resourceFile = path.GetExtension().ToLowerInvariant() is "tres" or "res";
            using var stamp = new GArray { Godot.FileAccess.GetModifiedTime(path), source_version(path) };
            var cached = resourceFile && ResourceLoader.Exists(path) ? ResourceLoader.Load(path) : null;
            if (cached is ActorObjectData data) stamp.Add(Hash(asset_values(data, 0)));
            using var previous = Get(stamps, slot, new GArray()).AsGodotArray();
            bool same = previous.Count == stamp.Count;
            for (int i = 0; same && i < stamp.Count; i++) same = previous[i].AsInt64() == stamp[i].AsInt64();
            if (same) continue;
            Texture2D? texture;
            if (resourceFile)
            {
                if (cached != null && (previous.Count < 2 || previous[0].AsInt64() != stamp[0].AsInt64() ||
                    previous[1].AsInt64() != stamp[1].AsInt64()))
                    cached = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Replace);
                if (cached is ActorObjectData imageData)
                {
                    texture = ActorImageGenerator.texture_for_object(imageData);
                    if (stamp.Count > 2) stamp[2] = Hash(asset_values(imageData, 0));
                }
                else texture = cached as Texture2D;
            }
            else
            {
                using var image = Image.LoadFromFile(path);
                texture = null;
                if (image != null && !image.IsEmpty())
                {
                    image.GenerateMipmaps();
                    texture = ImageTexture.CreateFromImage(image);
                }
            }
            stamps[slot] = stamp;
            SetTexture(source, slot, texture);
        }
    }
}
