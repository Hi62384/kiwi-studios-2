using Godot;
using System;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class WorldForestOperations
{
    public Settings build(Resource document,Resource source,Settings layout,Settings graph,Settings cancellation)
    {if(!Get(cancellation,"enabled",false).AsBool())return Build(document,source,layout,graph,()=>false);var bridge=GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/world/KiwiWorldForests.cs");return Build(document,source,layout,graph,()=>bridge.Call("_cancel_requested",cancellation).AsBool());}
    internal Settings Build(Resource document,Resource source,Settings layout,Settings graph,Func<bool> cancelled)
    {
        var settings=new Settings();Settings Result(string[] errors)=>new() {["settings"]=settings,["errors"]=errors,["warnings"]=Array.Empty<string>()};var forests=source.Get("forests").AsGodotArray();if(forests.Count==0)return Result(Array.Empty<string>());var field=source.Get("terrain_field").As<RefCounted>();if(field==null)return Result(new[]{"Choose a terrain before generating forests."});var masks=development(source,layout,graph,field.Get("to_ground").AsTransform3D(),false);var components=document.Get("components").AsGodotArray();string owner=source.Get("world_id").AsString();
        foreach(var value in forests)
        {
            var forest=value.AsGodotDictionary();if(!Get(forest,"enabled",true).AsBool())continue;string id=forest["id"].AsString();var group=component(source,id,forest["name"].AsString(),owner);group.Get("parameters").AsGodotDictionary()["world_forest"]=forest["id"];components.Add(group);settings[group.Get("id")]=new Settings {["kind"]="group"};
            var outline=rectangle(forest["bounds"].AsRect2(),field.Get("to_ground").AsTransform3D());
            var bounds=new Rect2(outline[0],Vector2.Zero);foreach(var point in outline)bounds=bounds.Expand(point);
            // Keep masks that can affect any of the four layers, including boundary margins.
            // Do not copy the entire city road/plot mask set into every remote forest.
            var localMasks=new Godot.Collections.Array<Vector2[]>();var maskRegion=bounds.Grow(2.01f);
            foreach(var mask in masks)
            {
                if(cancelled())return new Settings {["cancelled"]=true};
                if(mask.Length<3)continue;var maskBounds=new Rect2(mask[0],Vector2.Zero);
                foreach(var point in mask)maskBounds=maskBounds.Expand(point);
                if(maskRegion.Intersects(maskBounds,true))localMasks.Add(mask);
            }
            for(int layer=0;layer<Layers.Length;layer++)
            {
                if(cancelled())return new Settings {["cancelled"]=true};var palette=new Godot.Collections.Array<Settings>();foreach(var item in Get(forest,"variants",new GArray()).AsGodotArray())
                {var variant=item.AsGodotDictionary();if(variant["layer"].AsInt32()!=layer)continue;string kind=variant["kind"].AsString();var generated=_generator.Generate(kind,variant["settings"].AsGodotDictionary(),cancelled);if(Get(generated,"cancelled",false).AsBool())return new Settings {["cancelled"]=true};var mesh=Get(generated,"mesh").As<Resource>();if(mesh==null)return new Settings {["errors"]=new[]{Get(generated,"error","Could not generate forest vegetation.").AsString()},["warnings"]=Array.Empty<string>()};var model=new KiwiModelDocument();var part=new KiwiModelComponent();part.Set("id",id+":"+layer+":"+palette.Count);part.Set("title",kind);part.Set("generator",kind);part.Set("parameters",generated["settings"]);part.Set("mesh",mesh);foreach(var material in variant["materials"].AsGodotArray())part.Get("surface_materials").AsGodotArray().Add(material);model.Get("components").AsGodotArray().Add(part);palette.Add(new Settings {["source"]=model,["weight"]=1.0});}
                if(palette.Count==0)continue;var rules=new KiwiEnvironmentScatter();rules.Set("terrain_id",source.Get("terrain_id"));rules.Set("palette",palette);rules.Set("seed",Hash(new GArray {forest["seed"],layer}));rules.Set("density",new[]{.014,.009,.035,.12}[layer]*forest["density"].AsDouble());rules.Set("minimum_distance",new[]{4.0,3,1.5,.7}[layer]);rules.Set("budget",Math.Clamp(Get(forest,"budget",2000).AsInt32(),1,20000));rules.Set("scale_range",new Vector2(.7f,1.35f));rules.Set("align_normal",layer>=2);rules.Set("patch_scale",Get(forest,"patch_scale",24.0));rules.Set("patch_strength",Get(forest,"patch_strength",.85));rules.Set("exclusion_margin",new[]{2.0,1.2,.6,.2}[layer]);rules.Set("exclude_polygons",localMasks.Duplicate());rules.Set("water_depth_range",new Vector2(0,forest["profile"].AsString()=="Swamp Forest"&&layer<3?1.5f:.03f));rules.Set("render_cluster_size",32.0);double distance=source.Get("render_distance").AsDouble();rules.Set("render_distance",distance>0?Math.Min(distance,new[]{500.0,350,200,120}[layer]):0);rules.Set("lod_enabled",true);rules.Set("stream_instances",true);foreach(string key in new[]{"height_range","slope_range","humidity_range","temperature_range","shore_range","biome_ids"})rules.Set(key,Get(forest,key,rules.Get(key)));
                rules.Get("include_polygons").AsGodotArray().Add(outline);rules.Set("region",bounds);var instance=component(source,id+":"+layer,Layers[layer],group.Get("id").AsString());instance.Set("transform",field.Get("to_world"));var parameters=instance.Get("parameters").AsGodotDictionary();parameters["world_pose"]=instance.Get("transform");var proxy=ModelPrimitives.Box(new Vector3(bounds.Size.X,.05f,bounds.Size.Y));var center=bounds.GetCenter();for(int vertex=0;vertex<proxy.Points.Count;vertex++)proxy.Points[vertex]+=new Vector3(center.X,0,center.Y);var geometry=proxy.Build();instance.Set("mesh",geometry);parameters["world_mesh_key"]=Hash(new GArray {geometry.Get("vertices"),geometry.Get("faces")});parameters["world_forest"]=forest["id"];parameters["world_scatter_defaults"]=baseline(rules);components.Add(instance);settings[instance.Get("id")]=new Settings {["kind"]="scatter",["scatter"]=rules,["collision"]=false};
            }
        }
        return Result(Array.Empty<string>());
    }
}
