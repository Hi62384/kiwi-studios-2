using Godot;
using System;
using System.Threading.Tasks;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentWorkspaceFileJob : Node
{
    [Signal] public delegate void completedEventHandler();
    public bool finished {get;private set;}
    public string result {get;private set;}="";
    private bool _running;
    public void start(Control owner,string kind,string id,int index,int materialSlot=-1){if(_running)return;_running=true;_ = Run(owner,kind,id,index,materialSlot);}
    private static Settings Options(string[] extensions,string[] native,string[]? accepted=null,string[]? raw=null)
    {var options=new Settings {["extensions"]=extensions,["native_resource_types"]=native};if(accepted!=null)options["accepted_object_types"]=accepted;if(raw!=null)options["raw_extensions"]=raw;return options;}
    private async Task Run(Control owner,string kind,string id,int index,int materialSlot)
    {
        var session=owner.Get("session").As<RefCounted>();try
        {
            bool relink = kind is "replace_asset" or "replace_palette";
            var startedDocument = session.Get("document").As<Resource>();
            var biomeRules = kind == "biome" && startedDocument is KiwiEnvironmentDocument environment
                ? environment.terrain(id)?.Get("biomes").As<Resource>() : null;
            var paintTerrain=kind=="terrain_layer"&&startedDocument is KiwiEnvironmentDocument paintDocument?paintDocument.terrain(id) as KiwiEnvironmentTerrain:null;
            string paintLayer=paintTerrain!=null&&index>=0&&index<paintTerrain.paint_layers.Count?paintTerrain.paint_layers[index].AsGodotDictionary()["id"].AsString():"";
            Variant expected = relink ? EnvironmentWorkspaceOperations.LinkedModel(startedDocument, kind, id, index) : default;
            if (relink && expected.VariantType == Variant.Type.Nil) return;
            Settings options;string title;
            switch(kind)
            {
                case "terrain_layer":options=Options(new[]{"tres","res","png","jpg","jpeg","webp"},new[]{"Material","Texture2D"},new[]{"material","natural_material","image","noise_image"});title="Choose terrain paint layer material";break;
                case "biome":options=Options(new[]{"tres","res","png","jpg","jpeg","webp"},new[]{"Material","Texture2D"},new[]{"material","natural_material","image","noise_image"});title=materialSlot<0?"Choose biome surface":"Choose replacement biome surface";break;
                case "ground":case "paint":options=Options(new[]{"tres","res","png","jpg","jpeg","webp"},new[]{"Material","Texture2D"},new[]{"material","natural_material","shader_material","image","noise_image"});title="Choose ground material";break;
                case "stamp":options=Options(new[]{"png","jpg","jpeg","webp"},new[]{"Texture2D"},null,new[]{"png","jpg","jpeg","webp"});title="Choose a terrain height stamp";break;
                case "world":options=Options(new[]{"tres","res"},new[]{"Environment"},new[]{"environment"});title="Choose world / sky environment";break;
                case "open":options=Options(new[]{"tres","res"},new[]{"KiwiEnvironmentDocument"});title="Open environment";break;
                case "asset":case "palette":case "scatter":case "replace_asset":case "replace_palette":
                    options=Options(new[]{"tres","res","mesh","glb","gltf","obj"},new[]{"KiwiModelDocument","Mesh","PackedScene"},null,new[]{"glb","gltf","obj"});title=relink?"Choose the replacement model":"Choose an environment model";break;
                default:options=Options(new[]{"tres","res"},new[]{"Material"},new[]{"material","natural_material","shader_material"});title="Choose water material";break;
            }
            var property=new ActorProperty();property.Set("options",options);var bridge=new ModelWorkspaceRequest();AddChild(bridge);bridge.Call("run","pick_file",owner,new GArray {property,title});var returned=await ToSignal(bridge,"completed");if(!GodotObject.IsInstanceValid(owner)||!owner.IsInsideTree()||owner.Get("session").As<RefCounted>()!=session||returned.Length==0||returned[0].VariantType!=Variant.Type.String)return;string path=returned[0].AsString();if(path.Length==0)return;bool empty=path=="::empty-resource::";
            var native=Engine.GetSingleton("KiwiNativeServices").Call("service","environment_workspace").As<EnvironmentWorkspaceOperations>();var document=session.Get("document").As<Resource>();
            switch(kind)
            {
                case "terrain_layer":
                    if(!empty&&document==startedDocument&&paintTerrain!=null&&document is KiwiEnvironmentDocument live&&live.terrain(id)==paintTerrain)
                    {
                        if(KiwiEnvironmentAssets.material(path) is not BaseMaterial3D){owner.Get("status").As<Label>().Text="Choose a compatible PBR material.";break;}
                        using var layer=TerrainMaterialLayers.Find(paintTerrain,paintLayer);
                        if(index<0&&paintTerrain.paint_layers.Count<TerrainMaterialLayers.MaxLayers)
                        {
                            session.Call("begin");string added=TerrainMaterialLayers.Add(paintTerrain,path,path.GetFile().GetBaseName());session.Call("commit","Add terrain material layer");
                            var paintCanvas=owner.Get("canvas").As<Control>();paintCanvas.Set("material_brush_layer",added);paintCanvas.Set("environment_tool","Paint material");native.refresh_context(owner);
                        }
                        else if(layer!=null){session.Call("begin");layer["source"]=path;layer["name"]=path.GetFile().GetBaseName();session.Call("commit","Relink terrain material layer");}
                    }
                    break;
                case "biome":
                    if (!empty && document == startedDocument && biomeRules != null)
                        native.SetBiomeMaterial(owner, id, biomeRules, index, materialSlot, path);
                    break;
                case "ground":case "paint":
                    var all=document.Get("component_settings").AsGodotDictionary();if(!all.ContainsKey(id))return;session.Call("begin");all[id].AsGodotDictionary()[kind=="paint"?"paint_material":"material"]=empty?default:Variant.From(path);session.Call("commit","Assign terrain material");break;
                case "world":session.Call("begin");document.Set("environment_source",empty?"":path);session.Call("commit","Assign world environment");break;
                case "stamp":
                    var canvas=owner.Get("canvas").As<Control>();canvas.Set("stamp_path",empty?"":path);canvas.Set("stamp_image",empty?default:GD.Load<CSharpScript>("res://scripts/actors/core/ActorImageGenerator.cs").Call("image_from_value",path));native.refresh_context(owner);break;
                case "open":if(!empty)owner.GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_environment",path);break;
                case "replace_asset":case "replace_palette":
                    if (!empty && document == startedDocument && native.RelinkModel(owner, document, kind, id, index, expected, path))
                        result = path;
                    break;
                case "asset":case "palette":case "scatter":
                    if(empty||!native.choose_asset_path(owner,path))return;result=path;if(kind=="palette")native.add_palette_path(owner,id,path);else if(kind=="scatter")owner.Get("status").As<Label>().Text=session.Call("add_scatter",id,path).AsString();break;
                default:native.EditWater(owner,id,next=>next.Set("material_asset",empty?"":path));break;
            }
        }
        catch(Exception error){GD.PushError(error.ToString());}
        finally{finished=true;if(GodotObject.IsInstanceValid(this)){EmitSignal(SignalName.completed);if(IsInsideTree())QueueFree();}}
    }
}
