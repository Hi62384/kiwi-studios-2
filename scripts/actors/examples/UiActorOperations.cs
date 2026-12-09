using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class UiActorOperations:RefCounted
{
    private readonly ActorAnimationOperations _animation=new();private readonly ActorTextSettingsOperations _text=new();private readonly ActorImageGeneratorOperations _images=new();private readonly ActorShaderTimeOperations _shaderTime=new();
    private static Node2D Visual(Node3D owner)=>owner.Get("visual").As<Node2D>();private static Resource Actor(Node3D owner)=>owner.Get("actor").As<Resource>();private static Variant Get(Settings v,string key,Variant fallback=default)=>v.GetValueOrDefault(key,fallback);
    private static bool Runtime(Node node){var script=node.GetScript().As<Script>();while(script!=null){if(script.ResourcePath=="res://scripts/actors/core/ActorRuntime.cs")return true;script=script.GetBaseScript();}return false;}
    public void ready(Node3D owner)
    {
        owner.AddToGroup("actor_shader_runtimes");var layer=new CanvasLayer{Layer=10};owner.Set("canvas_layer",layer);owner.AddChild(layer);var anchor=owner.Get("anchor").As<Node2D>();layer.AddChild(anchor);var visual=Visual(owner);anchor.AddChild(visual);var label=owner.Get("label").As<Label>();visual.AddChild(label);label.UseParentMaterial=true;label.HorizontalAlignment=HorizontalAlignment.Center;label.VerticalAlignment=VerticalAlignment.Center;label.AutowrapMode=TextServer.AutowrapMode.WordSmart;label.MouseFilter=Control.MouseFilterEnum.Ignore;label.Visible=Actor(owner).Get("type_id").AsString()=="text_2d";if(Actor(owner).Get("type_id").AsString()=="particles_2d"){var particles=new GpuParticles2D();particles.Set("use_fixed_seed",true);particles.Set("seed",GD.Hash(Actor(owner).Get("id").AsString())&0x7fffffff);owner.Set("particles_2d",particles);var process=new ParticleProcessMaterial();process.Set("particle_flag_disable_z",true);owner.Set("particle_material_2d",process);particles.ProcessMaterial=process;var gradient=new Gradient{Colors=new[]{Colors.White,new Color(1,1,1,0)}};var texture=new GradientTexture2D{Width=32,Height=32,Gradient=gradient,FillFrom=new Vector2(.5f,.5f),FillTo=new Vector2(1,.5f)};texture.Set("fill",1);particles.Texture=texture;anchor.AddChild(particles);}
    }
    public Rect2 bounds(Node3D owner){var visual=Visual(owner);var dimensions=visual.Get("dimensions").AsVector2();var rect=new Rect2(-dimensions*(visual is ActorUIVisual ui ? ui.TexturePivot : Vector2.One/2),dimensions);var label=owner.Get("label").As<Label>();return label.Visible?rect.Merge(label.GetRect()):rect;}
    public void evaluate_transform(Node3D owner,Settings values)
    {
        var position=Get(values,"position",Vector2.Zero).AsVector2();var transform=new Transform2D(Mathf.DegToRad(Get(values,"rotation",0.0).AsSingle()),Get(values,"scale",Vector2.One).AsVector2(),0,position);var ancestor=owner.GetParent();while(ancestor!=null&&!Runtime(ancestor))ancestor=ancestor.GetParent();bool ui=false;if(ancestor!=null){var script=ancestor.GetScript().As<Script>();while(script!=null){if(script.ResourcePath=="res://scripts/actors/examples/ActorUIRuntime.cs"){ui=true;break;}script=script.GetBaseScript();}}var anchor=owner.Get("anchor").As<Node2D>();if(ui)anchor.Transform=ancestor!.Get("anchor").As<Node2D>().Transform*transform;else{transform.Origin+=owner.GetViewport().GetVisibleRect().Size/2;anchor.Transform=transform;}
    }
    public void set_active(Node3D owner,bool active){Visual(owner).Visible=active;var particles=owner.Get("particles_2d").As<GpuParticles2D>();if(particles!=null){particles.Visible=active;bool emitting=active&&owner.Get("_particles_emitting").AsBool();if(particles.Emitting!=emitting)particles.Emitting=emitting;}}
    public void evaluate(Node3D owner,double time,Settings values)
    {
        owner.Set("_time",time);owner.Set("_values",values);var visual=Visual(owner);var dimensions=Get(values,"size",new Vector2(400,240)).AsVector2().Abs().Max(Vector2.One);visual.Set("dimensions",dimensions);switch(Actor(owner).Get("type_id").AsString()){case "text_2d":var label=owner.Get("label").As<Label>();label.Text=Get(values,"text","Text").AsString();label.Position=-dimensions/2;label.Size=dimensions;var settings=_text.values(Get(values,"text_settings"));long signature=GD.Hash(settings);if(signature!=owner.Get("_text_signature").AsInt64()){owner.Set("_text_signature",signature);_text.apply_label(label,settings);}break;case "basic_shape_2d":int shape=Get(values,"shape",0).AsInt32();if(owner is ActorUIRuntime collider)collider.SyncParticleCollider(shape,dimensions,Get(values,"particle_collider",false).AsBool());visual.Set("shape",shape);visual.Set("fill",Get(values,"color",Colors.White));visual.Set("outline",Get(values,"outline_color",Colors.White));visual.Set("width",Math.Max(0,Get(values,"outline_size",0.0).AsDouble()));break;case "image_2d":if(owner is ActorUIRuntime runtime&&runtime.ApplySpriteSheet(Get(values,"sprite_sheet","").AsString(),time))break;var candidate=Get(values,"image_path");Resource? resource=candidate.VariantType==Variant.Type.Object&&candidate.AsGodotObject() is Resource reference&&ActorDataOperations.ScriptIs(reference,"res://scripts/actors/core/actor_object_reference.gd")?_animation.resolve_reference(reference):null;string imageSignature=resource!=null?GD.Hash(resource.Get("values")).ToString():"empty";if(imageSignature!=owner.Get("_image_signature").AsString()){owner.Set("_image_signature",imageSignature);var imageTexture=_images.texture_for_object(resource);visual.Set("texture",imageTexture!=null?Variant.From(imageTexture):default);}break;case "video_2d":UpdateVideo(owner,visual,values,time);break;case "line_2d":visual.Set("shape",5);visual.Set("fill",Get(values,"color",Colors.White));visual.Set("width",Math.Max(.1,Get(values,"width",4.0).AsDouble()));break;case "particles_2d":apply_particles_2d(owner,values);break;}apply_canvas_material(owner,Get(values,"material"));visual.QueueRedraw();
    }
    public void process(Node3D owner,double delta){var values=owner.Get("_values").AsGodotDictionary();if(owner.Get("active").AsBool()&&Actor(owner).Get("type_id").AsString()=="video_2d"&&values.Count>0)evaluate(owner,owner.Get("_time").AsDouble(),values);}

    private static void UpdateVideo(Node3D owner, GodotObject visual, Settings values, double time)
    {
        if (owner.HasMeta("kiwi_preview_source") &&
            owner.GetMeta("kiwi_preview_source").AsGodotObject() is ActorUIRuntime source &&
            GodotObject.IsInstanceValid(source) && GodotObject.IsInstanceValid(source.visual))
        {
            visual.Set("texture", source.visual.texture != null ? Variant.From(source.visual.texture) : default);
            return;
        }
        string path = Get(values, "video", "").AsString();
        string edit = Get(values, ActorFootagePlayback.Property, "").AsString();
        if (path != owner.Get("_video_path").AsString() || edit != owner.Get("_footage_path").AsString())
        {
            owner.Set("_video_path", path);
            owner.Set("_footage_path", edit);
            visual.Set("texture", default(Variant));
        }
        var texture = ActorVideo.FrameForActor(owner, path, time, edit);
        if (texture != null || edit.Length > 0)
            visual.Set("texture", texture != null ? Variant.From(texture) : default);
    }
    public void refresh_saved_image(Node3D owner,Variant source)=>owner.Set("_image_signature","");
    public void set_timeline_time(Node3D owner,double time){_particleShader.SetTime(time);var material=owner.Get("canvas_shader_material").As<ShaderMaterial>();if(material==null)return;string uniform=material.GetMeta("kiwi_time_uniform","").AsString();if(uniform.Length>0)material.SetShaderParameter(uniform,time);}
    public void refresh_saved_shader(Node3D owner,Variant source){_particleShader.Invalidate();owner.Set("_canvas_shader_key","");var values=owner.Get("_values").AsGodotDictionary();if(values.Count>0){apply_canvas_material(owner,Get(values,"material"));if(Actor(owner).Get("type_id").AsString()=="particles_2d")apply_particles_2d(owner,values);}}
}
