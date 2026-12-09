using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class BasicActorOperations
{
    private readonly ModelNaturalRender _naturalRender=new();private readonly FogMotionRenderOperations _fogMotion=new();private readonly GrowthInstanceRuntime _growthInstances=new();
    public void apply_environment(Node3D owner,Variant value){var data=Resolve(owner,value);var world=runtime_world(owner,true);if(world==null)return;if(data==null||data.Get("type_id").AsString()!="environment"){restore_environment(owner);return;}var environment=owner.Get("_world_environment_resource").As<Godot.Environment>();if(!owner.Get("_previous_environment_captured").AsBool()){owner.Set("_previous_environment",world.Environment!=null?Variant.From(world.Environment):default);owner.Set("_previous_environment_captured",true);}world.Environment=environment;configure_environment(owner,environment,data);}
    public void configure_environment(Node3D owner,Godot.Environment environment,Resource data){apply_environment_background(owner,environment,data);var values=data.Get("values").AsGodotDictionary();foreach(var row in Constant("ENVIRONMENT_PROPERTIES").AsGodotDictionary())if(values.TryGetValue(row.Key,out var value))environment.Set(row.Value.AsString(),value);foreach(string key in new[]{"volumetric_fog_temporal_reprojection_enabled","volumetric_fog_temporal_reprojection_amount","volumetric_fog_ambient_inject"})if(values.TryGetValue(key,out var value))environment.Set(key,value);}
    public void apply_environment_background(Node3D owner, Godot.Environment environment, Resource data)
    {
        using var values = data.Get("values").AsGodotDictionary();
        int mode = Get(values, "background_mode", 0).AsInt32();
        environment.BackgroundEnergyMultiplier = Get(values, "background_energy", 1.0).AsSingle();
        if (mode == 0)
        {
            environment.BackgroundMode = Godot.Environment.BGMode.Color;
            environment.BackgroundColor = Get(values, "background_color", new Color("20252d")).AsColor();
            environment.Sky = null;
            return;
        }

        // One sky owns the radiance textures for this environment. Updating a
        // color or moving the playhead should not allocate another radiance map.
        var sky = environment.Sky ?? new Sky();
        if (mode == 1)
        {
            var panorama = sky.SkyMaterial as PanoramaSkyMaterial;
            if (panorama == null)
            {
                panorama = new PanoramaSkyMaterial();
                sky.SkyMaterial = panorama;
            }
            var texture = texture_for_value(owner, Get(values, "background_image", ""));
            if (panorama.Panorama != texture) panorama.Panorama = texture;
        }
        else if (mode == 2)
        {
            if (sky.SkyMaterial is not ProceduralSkyMaterial procedural)
            {
                procedural = new ProceduralSkyMaterial();
                sky.SkyMaterial = procedural;
            }
            ApplyRows(procedural, values, Constant("PROCEDURAL_SKY_ROWS").AsGodotArray());
        }
        else ApplySkyShader(owner, sky, Resolve(owner, Get(values, "sky_material")));

        var program = sky.SkyMaterial as ShaderMaterial;
        bool animated = program != null && program.GetMeta("kiwi_time_uniform", "").AsString().Length > 0;
        var process = animated
            ? RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility" ? Sky.ProcessModeEnum.Incremental : Sky.ProcessModeEnum.Realtime
            : Sky.ProcessModeEnum.Automatic;
        if (sky.ProcessMode != process) sky.ProcessMode = process;
        if (environment.Sky != sky) environment.Sky = sky;
        environment.BackgroundMode = Godot.Environment.BGMode.Sky;
    }

    private void ApplySkyShader(Node3D owner, Sky sky, Resource? data)
    {
        if (data == null || data.Get("type_id").AsString() != "shader_material")
        {
            sky.SkyMaterial = null;
            return;
        }
        using var values = data.Get("values").AsGodotDictionary();
        var source = Get(values, "shader_path", "");
        string key = shader_source_key(owner, source);
        if (sky.SkyMaterial is not ShaderMaterial program || program.GetMeta("kiwi_program_source", "").AsString() != key)
        {
            program = runtime_shader_material(shader_from_value(owner, source), "sky", false);
            program.SetMeta("kiwi_program_source", key);
            sky.SkyMaterial = program;
        }
        if (program.Shader == null) return;
        using var authored = Get(values, "uniforms", new Settings()).AsGodotDictionary();
        using var uniforms = program.Shader.GetShaderUniformList();
        string sceneTime = program.GetMeta("kiwi_time_uniform", "").AsString();
        foreach (var entry in uniforms)
        {
            using var uniform = entry.AsGodotDictionary();
            string name = Get(uniform, "name", "").AsString();
            if (name.Length == 0 || name == sceneTime) continue;
            authored.TryGetValue(new StringName(name), out var value);
            if (value.VariantType != Variant.Type.Nil && Get(uniform, "type", 0).AsInt32() == (int)Variant.Type.Object)
                value = texture_for_value(owner, value) is { } texture ? Variant.From(texture) : default;
            program.SetShaderParameter(name, value);
        }
    }
    public void restore_environment(Node3D owner)
    {
        if (!owner.Get("_previous_environment_captured").AsBool()) return;
        var world = runtime_world(owner, false);
        if (world != null && world.Environment == owner.Get("_world_environment_resource").As<Godot.Environment>())
            world.Environment = owner.Get("_previous_environment").As<Godot.Environment>();
        owner.Set("_previous_environment_captured", false);
    }
    private static bool Growth(Node node){var script=node.GetScript().As<Script>();while(script!=null){if(script.ResourcePath=="res://Workspaces/ModelWorkspace/growth/KiwiSurfaceGrowthInstance.cs")return true;script=script.GetBaseScript();}return false;}
    public void set_timeline_time(Node3D owner,double time)
    {
        _particleShader.SetTime(time);
        var content=Content(owner);if(content!=null)_naturalRender.time(content,time,new Settings());if(content is FogVolume){var actor=Actor(owner);double local=actor.Get("animation_time").AsDouble();if(double.IsNaN(local))local=time;_fogMotion.procedural(owner,_animation.sampled_values(actor,local),local);}foreach(var node in owner.FindChildren("*","MeshInstance3D",true,false))if(Growth(node))_growthInstances.set_growth_time((MeshInstance3D)node,time);void SetTime(ShaderMaterial? material,bool requireShader){if(material==null||requireShader&&material.Shader==null)return;string uniform=material.GetMeta("kiwi_time_uniform","").AsString();if(uniform.Length>0)material.SetShaderParameter(uniform,time);}foreach(string key in new[]{"shader_material","camera_shader_material","fog_shader_material"})SetTime(owner.Get(key).As<ShaderMaterial>(),true);var environment=owner.Get("_world_environment_resource").As<Godot.Environment>();SetTime(environment?.Sky?.SkyMaterial as ShaderMaterial,false);
    }
}
