using Godot;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class UiActorOperations
{
    public string resource_path(string path){string normalized=path.Replace('\\','/');return normalized.StartsWith("res://",StringComparison.Ordinal)||normalized.StartsWith("user://",StringComparison.Ordinal)?normalized:ProjectSettings.LocalizePath(normalized);}
    public Resource? load_object_resource(string path){string localized=resource_path(path);if(!ResourceLoader.Exists(localized))return null;var value=ResourceLoader.Load(localized,"",ResourceLoader.CacheMode.Ignore);return ActorDataOperations.ScriptIs(value,"res://scripts/actors/core/actor_object_data.gd")?value:null;}
    private Resource? Resolve(Variant value)
    {
        if(value.VariantType!=Variant.Type.Object||value.AsGodotObject() is not Resource reference||!ActorDataOperations.ScriptIs(reference,"res://scripts/actors/core/actor_object_reference.gd"))return null;var resource=reference.Get("source").AsInt32()==1?load_object_resource(reference.Get("asset_id").AsString()):reference.Get("embedded").As<Resource>();return resource!=null&&resource.Get("type_id").AsString()==reference.Get("object_type").AsString()?resource:null;
    }
    public Texture2D? texture_for_value(Variant value)
    {
        if(value.VariantType==Variant.Type.Object){var obj=value.AsGodotObject();if(obj is Texture2D texture)return texture;if(obj is Resource resource){if(ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_reference.gd"))return _images.texture_for_object(Resolve(value));if(ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_data.gd"))return _images.texture_for_object(resource);}}string path=resource_path(value.ToString());if(path.Length==0)return null;string extension=path.GetExtension().ToLowerInvariant();if(extension is "png" or "jpg" or "jpeg" or "webp" or "bmp" or "tga" or "svg" or "hdr" or "exr"){var image=_images.image_from_value(path);return image!=null&&!image.IsEmpty()?ImageTexture.CreateFromImage(image):null;}var loaded=ResourceLoader.Load(path,"",ResourceLoader.CacheMode.Ignore);return loaded is Texture2D texture2D?texture2D:ActorDataOperations.ScriptIs(loaded,"res://scripts/actors/core/actor_object_data.gd")?_images.texture_for_object(loaded):null;
    }
    public bool is_canvas_shader(string code)=>Regex.IsMatch(code,@"^\s*shader_type\s+canvas_item\s*;",RegexOptions.Multiline);
    private readonly List<(StringName Name, bool Sampler)> _canvasUniforms = new();
    private readonly HashSet<StringName> _authoredCanvasUniforms = new();

    public void apply_canvas_material(Node3D owner, Variant value)
    {
        var visual = Visual(owner);
        var particles = owner.Get("particles_2d").As<GpuParticles2D>();
        var data = Resolve(value);
        ShaderMaterial? material = null;
        if (data != null && data.Get("type_id").AsString() == "canvas_shader_material")
        {
            using var settings = data.Get("values").AsGodotDictionary();
            var source = settings.GetValueOrDefault("shader_path", "");
            var shader = source.VariantType == Variant.Type.Object ? source.AsGodotObject() as Shader : null;
            string path = source.VariantType == Variant.Type.String && source.AsString().Length > 0
                ? resource_path(source.AsString()) : "";
            string key = shader != null ? shader.GetInstanceId() + ":" + GD.Hash(shader.Code)
                : path.Length > 0 && Godot.FileAccess.FileExists(path) ? path + ":" + Godot.FileAccess.GetSha256(path)
                : "missing:" + path;
            material = owner.Get("canvas_shader_material").As<ShaderMaterial>();
            if (material == null || key != owner.Get("_canvas_shader_key").AsString())
            {
                if (shader == null && path.Length > 0 && ResourceLoader.Exists(path))
                    shader = ResourceLoader.Load<Shader>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                material = BuildCanvasMaterial(shader);
                owner.Set("canvas_shader_material", material);
                owner.Set("_canvas_shader_key", key);
            }
            if (material.Shader != null)
            {
                using var values = settings.GetValueOrDefault("uniforms", new Settings()).AsGodotDictionary();
                foreach (var (name, sampler) in _canvasUniforms)
                {
                    if (values.TryGetValue(name, out var uniform))
                    {
                        _authoredCanvasUniforms.Add(name);
                        if (sampler) uniform = texture_for_value(uniform) is { } texture ? Variant.From(texture) : default;
                        using var previous = material.GetShaderParameter(name);
                        if (!previous.Equals(uniform)) material.SetShaderParameter(name, uniform);
                    }
                    else if (_authoredCanvasUniforms.Remove(name))
                        material.SetShaderParameter(name, default);
                }
            }
        }
        else if (owner.Get("canvas_shader_material").As<ShaderMaterial>() != null)
        {
            owner.Set("canvas_shader_material", default(Variant));
            owner.Set("_canvas_shader_key", "");
            ClearCanvasUniforms();
        }
        Material? visible = material?.Shader != null ? material : null;
        if (visual.Material != visible) visual.Material = visible;
        if (particles != null && particles.Material != visible) particles.Material = visible;
    }

    private ShaderMaterial BuildCanvasMaterial(Shader? source)
    {
        ClearCanvasUniforms();
        var material = new ShaderMaterial();
        if (source == null || !is_canvas_shader(source.Code)) return material;
        using var timed = _shaderTime.prepare(ShaderIncludes.Expand(source));
        var shader = new Shader { Code = timed["code"].AsString() };
        material.Shader = shader;
        string clock = timed["uniform"].AsString();
        material.SetMeta("kiwi_time_uniform", clock);
        using var uniforms = shader.GetShaderUniformList();
        foreach (var row in uniforms)
        {
            using var info = row.AsGodotDictionary();
            string name = info.GetValueOrDefault("name", "").AsString();
            if (name.Length == 0 || name == clock) continue;
            _canvasUniforms.Add((new StringName(name), info.GetValueOrDefault("type", 0).AsInt32() == (int)Variant.Type.Object));
        }
        return material;
    }

    private void ClearCanvasUniforms()
    {
        _authoredCanvasUniforms.Clear();
        foreach (var (name, _) in _canvasUniforms) name.Dispose();
        _canvasUniforms.Clear();
    }

    private readonly ParticleShaderBinding _particleShader = new();

    public void apply_particles_2d(Node3D owner,Settings values)
    {
        var particles=owner.Get("particles_2d").As<GpuParticles2D>();var material=owner.Get("particle_material_2d").As<ParticleProcessMaterial>();if(particles==null||material==null)return;
        var customProcess = _particleShader.Prepare(Resolve(Get(values, "process_shader")), texture_for_value);
        if (owner is ActorRuntime runtime) runtime.ParticleShaderRevision = _particleShader.Revision;
        Material process = (Material?)customProcess ?? material;
        if (particles.ProcessMaterial != process) particles.ProcessMaterial = process;
        bool emitting=Get(values,"emitting",true).AsBool()&&ParticleEmitterStack.BaseEnabled(values);owner.Set("_particles_emitting",emitting);bool active=owner.Get("active").AsBool();if(particles.Emitting!=(active&&emitting))particles.Emitting=active&&emitting;long signature=GD.Hash(new GArray{Get(values,"amount",64),Get(values,"lifetime",1.0),Get(values,"one_shot",false),Get(values,"explosiveness",0.0),Get(values,"direction",-90.0),Get(values,"spread",30.0),Get(values,"velocity",120.0),Get(values,"gravity",new Vector2(0,98)),Get(values,"color",Colors.White),Get(values,"particle_size",1.0)});if(signature==owner.Get("_particle_settings_hash").AsInt64())return;owner.Set("_particle_settings_hash",signature);particles.Amount=Math.Max(1,Get(values,"amount",64).AsInt32());particles.Lifetime=Math.Max(.05,Get(values,"lifetime",1.0).AsDouble());particles.OneShot=Get(values,"one_shot",false).AsBool();particles.Explosiveness=Get(values,"explosiveness",0.0).AsSingle();float angle=Mathf.DegToRad(Get(values,"direction",-90.0).AsSingle());material.Direction=new Vector3(Mathf.Cos(angle),Mathf.Sin(angle),0);material.Spread=Get(values,"spread",30.0).AsSingle();float velocity=Get(values,"velocity",120.0).AsSingle();material.InitialVelocityMin=velocity;material.InitialVelocityMax=velocity;var gravity=Get(values,"gravity",new Vector2(0,98)).AsVector2();material.Gravity=new Vector3(gravity.X,gravity.Y,0);material.Color=Get(values,"color",Colors.White).AsColor();float scale=Math.Max(.01f,Get(values,"particle_size",1.0).AsSingle());material.ScaleMin=scale;material.ScaleMax=scale;
    }
}
