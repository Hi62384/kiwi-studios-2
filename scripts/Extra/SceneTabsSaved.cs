using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class SceneTabsOperations
{
    private readonly GrowthMaterialOperations _growthMaterials=new();private readonly EnvironmentAssetOperations _environmentAssets=new();private readonly TimelinePhysicsOperations _physics=new();private readonly ActorTransformationStateOperations _transformStates=new();
    private void InvalidateEnvironment(string path) => KiwiEnvironmentAssets.invalidate(path);
    private static bool NodeScript(Node node,string path){var script=node.GetScript().As<Script>();while(script!=null){if(script.ResourcePath==path||script.ResourcePath==LegacyResourceLoader.NativeScriptPath(path))return true;script=script.GetBaseScript();}return false;}
    public void active_workspace_changed(TabBar owner,string kind){int index=Active(owner);var documents=Documents(owner);if(owner.Get("_switching").AsBool()||index<0||index>=documents.Count)return;var document=documents[index].AsGodotDictionary();if(Kind(document)!=kind)return;var workspace=Workspace(owner,kind);if(workspace==null)return;document["dirty"]=kind is "shader" or "image"?Variant.From(true):kind is "compositing" or "tracking"?workspace.Get("dirty"):workspace.Get("session").AsGodotObject().Get("dirty");documents[index]=document;refresh_titles(owner);}
    private int SavedIndex(TabBar owner,string kind,GodotObject saved,string stateField){var documents=Documents(owner);var workspace=Workspace(owner,kind);for(int i=0;i<documents.Count;i++){var document=documents[i].AsGodotDictionary();if(Kind(document)!=kind)continue;var value=document.GetValueOrDefault("state",new Settings()).AsGodotDictionary().GetValueOrDefault(stateField);if(value.VariantType==Variant.Type.Object&&value.AsGodotObject()==saved||i==Active(owner)&&workspace!=null&&workspace.Get(stateField).AsGodotObject()==saved)return i;}return -1;}
    private void SaveSessionPath(TabBar owner,int index,string path,Variant dirty){var documents=Documents(owner);var document=documents[index].AsGodotDictionary();document["source"]=path;document["path"]=path;document["identity"]=ProjectSettings.GlobalizePath(path).Replace('\\','/').SimplifyPath();document["name"]=path.GetFile();document["dirty"]=dirty;document["state"].AsGodotDictionary()["path"]=path;documents[index]=document;}
    public void compositing_saved(TabBar owner,string path,Resource saved){int index=SavedIndex(owner,"compositing",saved,"document");if(index>=0){var document=Documents(owner)[index].AsGodotDictionary();document["source"]=path;document["path"]=path;document["identity"]=ProjectSettings.GlobalizePath(path).Replace('\\','/').SimplifyPath();document["name"]=saved.Get("title");document["dirty"]=false;}refresh_titles(owner);}
    public void tracking_saved(TabBar owner, string path, Resource saved)
    {
        int index = SavedIndex(owner, "tracking", saved, "document");
        if (index >= 0)
        {
            SaveSessionPath(owner, index, path, false);
            var entry = Documents(owner)[index].AsGodotDictionary();
            entry["name"] = saved.Get("title");
        }
        refresh_titles(owner);
    }
    public void environment_saved(TabBar owner,string path,RefCounted session){int index=SavedIndex(owner,"environment",session,"session");if(index>=0)SaveSessionPath(owner,index,path,session.Get("dirty"));InvalidateEnvironment(path);refresh_titles(owner);owner.GetTree().CallGroup("environment_asset_actors","reload_environment",path);var timeline=Timeline(owner);if(timeline!=null){_physics.invalidate_asset(timeline.Get("physics").As<KiwiTimelinePhysics>(),path);_editor.evaluate_runtimes(timeline);}}
    public void transformation_saved(TabBar owner,string path,RefCounted session)
    {
        _transformStates.invalidate(ActorTransformationStates.Assets,path);
        var timeline=Timeline(owner);
        if(timeline!=null)
        {
            timeline.Get("model").AsGodotObject().EmitSignal("changed");
            _editor.evaluate_runtimes(timeline);
            var inspector=timeline.Get("inspector").As<ActorInspector>();
            var actor=inspector?._actor;
            string savedPath=ProjectSettings.GlobalizePath(path).Replace('\\','/').SimplifyPath();
            var comparison=OS.GetName()=="Windows"?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
            if(actor!=null&&actor.type_id.ToString()=="transform_image_2d"&&
                string.Equals(_transformStates.source_path(actor),savedPath,comparison))
                inspector!._queue_rebuild_selected();
        }
        int index=SavedIndex(owner,"transformation",session,"session");
        if(index>=0){SaveSessionPath(owner,index,path,session.Get("dirty"));refresh_titles(owner);}
    }
    public void model_saved(TabBar owner,string path,RefCounted session){Workspace(owner,"environment")?.Get("canvas").AsGodotObject().Call("request_sync");int index=SavedIndex(owner,"model",session,"session");if(index<0)return;SaveSessionPath(owner,index,path,session.Get("dirty"));refresh_titles(owner);GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/ModuleLinksUi.cs").Call("refresh_open",owner,path);owner.GetTree().CallGroup("model_instance_runtimes","refresh_model_binding",path);owner.GetTree().CallGroup("actor_shader_runtimes","refresh_saved_model",path);var timeline=Timeline(owner);if(timeline!=null){_physics.invalidate_asset(timeline.Get("physics").As<KiwiTimelinePhysics>(),path);_editor.evaluate_runtimes(timeline);}}
    public void image_saved(TabBar owner,Variant source)
    {
        _growthMaterials.invalidate_source(source);if(source.VariantType==Variant.Type.String){InvalidateEnvironment(source.AsString());Workspace(owner,"environment")?.Get("canvas").AsGodotObject().Call("request_sync");}int index=Active(owner);var documents=Documents(owner);if(index<0||index>=documents.Count)return;var document=documents[index].AsGodotDictionary();if(Kind(document)!="image")return;document["source"]=source;string path=source.VariantType==Variant.Type.String?source.AsString():"";document["path"]=path;document["identity"]=image_identity(source);document["name"]=path.Length>0?path.GetFile():"Embedded Image";document["dirty"]=false;documents[index]=document;refresh_titles(owner);var image=Workspace(owner,"image")!;string output=image.Get("document").AsGodotObject().Get("output_path").AsString();Variant refreshed=output.Length>0?Variant.From(output):source;owner.GetTree().CallGroup("actor_shader_runtimes","refresh_saved_image",refreshed);var timeline=Timeline(owner);if(timeline==null)return;_editor.evaluate_runtimes(timeline);var inspector=timeline.Get("inspector").As<Control>();if(inspector==null)return;inspector.Call("refresh");if(refreshed.VariantType!=Variant.Type.String)return;string full=ProjectSettings.GlobalizePath(refreshed.AsString()).Replace('\\','/');foreach(var child in inspector.Get("fields").As<Control>().GetChildren()){if(!NodeScript(child,"res://scripts/actors/core/ActorMediaPreview.cs")||ProjectSettings.GlobalizePath(child.Get("path").AsString()).Replace('\\','/')!=full)continue;using var bitmap=Image.LoadFromFile(refreshed.AsString());if(bitmap!=null)child.Get("image").As<TextureRect>().Texture=ImageTexture.CreateFromImage(bitmap);}
    }
    public void connect_compact_shader_editor(TabBar owner){foreach(var node in owner.GetTree().GetNodesInGroup("shader_code_editor")){if(!NodeScript(node,"res://Workspaces/SceneWorkspace/scripts/ShaderEditor/shader_code_editor.gd")||node.Get("dedicated_mode").AsBool())continue;var callback=new Callable(owner,"_external_shader_changed");if(!node.IsConnected("shader_changed",callback))node.Connect("shader_changed",callback);}}
    public void external_shader_changed(TabBar owner,Variant source){string identity=shader_identity(source);var documents=Documents(owner);for(int i=0;i<documents.Count;i++){var document=documents[i].AsGodotDictionary();if(Kind(document)!="shader"||document.GetValueOrDefault("identity","").AsString()!=identity)continue;document["source"]=source;document["state"]=synchronized_shader_state(document.GetValueOrDefault("state",new Settings()).AsGodotDictionary(),source,default);document["dirty"]=false;documents[i]=document;}refresh_titles(owner);}
    public void shader_saved(TabBar owner,Variant source)
    {
        _growthMaterials.invalidate_source(source);var resource=source.VariantType==Variant.Type.Object?source.AsGodotObject() as Resource:null;string environmentSource=source.VariantType==Variant.Type.String?source.AsString():resource?.ResourcePath??"";if(environmentSource.Length>0){InvalidateEnvironment(environmentSource);owner.GetTree().CallGroup("environment_asset_actors","refresh_saved_model",environmentSource);Workspace(owner,"environment")?.Get("canvas").AsGodotObject().Call("request_sync");}int index=Active(owner);var documents=Documents(owner);if(index<0||index>=documents.Count)return;var document=documents[index].AsGodotDictionary();if(Kind(document)!="shader")return;document["source"]=source;document["path"]=source.VariantType==Variant.Type.String?source.AsString():"";document["identity"]=shader_identity(source);document["name"]=source.VariantType==Variant.Type.String?source.AsString().GetFile():Workspace(owner,"shader")!.Call("_document_title").AsString();document["dirty"]=false;documents[index]=document;refresh_titles(owner);foreach(var compact in owner.GetTree().GetNodesInGroup("shader_code_editor")){if(!NodeScript(compact,"res://Workspaces/SceneWorkspace/scripts/ShaderEditor/shader_code_editor.gd")||compact.Get("dedicated_mode").AsBool())continue;bool same=source.VariantType==Variant.Type.Object&&source.AsGodotObject() is Shader shader&&compact.Get("current_shader").AsGodotObject()==shader||source.VariantType==Variant.Type.String&&compact.Get("current_path").AsString().Replace('\\','/').SimplifyPath()==source.AsString().Replace('\\','/').SimplifyPath();if(same)compact.Call("open_shader",source);}owner.GetTree().CallGroup("actor_timeline_editors","refresh_saved_shader",source);
    }
}
