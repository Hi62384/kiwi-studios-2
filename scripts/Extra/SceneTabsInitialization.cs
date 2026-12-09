using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class SceneTabsOperations
{
    private readonly FogRenderSettingsOperations _fogSettings=new();private readonly TransformationWorkspaceOperations _transformWorkspace=new();private readonly TransformationResourceOperations _transformResources=new();private readonly TransformationSessionOperations _transformSessions=new();
    public void ready(TabBar owner){_fogSettings.attach(owner);owner.AddToGroup("actor_scene_tabs");owner.TabCloseDisplayPolicy=TabBar.CloseButtonDisplayPolicy.ShowActiveOnly;owner.ClipTabs=true;owner.MaxTabWidth=220;owner.SelectWithRmb=true;owner.AddThemeFontSizeOverride("font_size",12);owner.Connect("tab_changed",new Callable(owner,"_tab_selected"));owner.Connect("tab_close_pressed",new Callable(owner,"close_scene"));owner.CallDeferred("_initialize_tabs");}
    public void initialize_tabs(TabBar owner)
    {
        var timeline = owner.GetNodeOrNull<ActorTimelineEditor>("../WorkspaceContainer/SceneWorkspace/VBoxContainer/HSplitContainer/VSplitContainer2/ActorTimeline")
            ?? owner.GetTree().GetFirstNodeInGroup("actor_timeline_editors") as ActorTimelineEditor;
        if (timeline == null)
            return;

        owner.Set("timeline", timeline);
        _fogSettings.apply_scene_shadow(owner);
        var scene = owner.GetNodeOrNull<Control>("../WorkspaceContainer/SceneWorkspace");
        owner.Set("scene_workspace", Variant.From(scene));
        if (scene != null)
        {
            var parent = scene.GetParent();
            AddWorkspace(owner, parent, new KiwiShaderWorkspace(), "shader", "ShaderWorkspace", "shader_saved");
            AddWorkspace(owner, parent, new KiwiImageWorkspace(), "image", "ImageWorkspace", "image_saved");
            AddWorkspace(owner, parent, new KiwiAudioWorkspace(), "audio", "AudioWorkspace", "audio_saved");
            AddWorkspace(owner, parent, new KiwiModelWorkspace(), "model", "ModelWorkspace", "model_saved");
            AddWorkspace(owner, parent, new KiwiEnvironmentWorkspace(), "environment", "EnvironmentWorkspace", "environment_saved");
            AddWorkspace(owner, parent, new KiwiTransformationWorkspace(), "transformation", "TransformationWorkspace", "asset_saved");
            AddWorkspace(owner, parent, new MotionTrackingWorkspace(), "tracking", "MotionTrackingWorkspace", "tracking_saved");
            owner.Get("tracking_workspace").As<MotionTrackingWorkspace>().Connect("use_track_in_scene", new Callable(owner, "_tracking_to_scene"));
            owner.Get("tracking_workspace").As<MotionTrackingWorkspace>().Connect("use_proxy_in_scene", new Callable(owner, "_tracking_proxy_to_scene"));
            owner.Get("tracking_workspace").As<MotionTrackingWorkspace>().Connect("use_light_in_scene", new Callable(owner, "_tracking_light_to_scene"));
            AddWorkspace(owner, parent, new CompositingWorkspace(), "compositing", "CompositingWorkspace", "composition_saved");
        }

        var files = owner.GetNodeOrNull<ProjectFileBrowser>("../WorkspaceContainer/SceneWorkspace/VBoxContainer/HSplitContainer/VSplitContainer/FileSystem");
        if (files != null)
        {
            files.Connect(ProjectFileBrowser.SignalName.file_resource_opened, new Callable(owner, "_filesystem_resource_opened"));
            files.Connect(ProjectFileBrowser.SignalName.shader_file_opened, new Callable(owner, "open_shader"));
            files.file_system_callable_actions?.Connect(ProjectFileActions.SignalName.file_path_moved,new Callable(owner,"_file_path_moved"));
        }

        owner.ClearTabs();
        add_document(owner, _editor.capture_scene_data(timeline, false), "", "Main Scene", timeline.model.history!);
        owner.Set("_active_index", 0);
        owner.CurrentTab = 0;
        timeline.model.Connect(ActorTimeline.SignalName.changed, new Callable(owner, "_active_scene_changed"));
        timeline.model.Connect(ActorTimeline.SignalName.composition_links_changed, new Callable(owner, "_active_scene_changed"));
        owner.CallDeferred("_connect_compact_shader_editor");
        refresh_titles(owner);
        ensure_new_tab(owner);
    }

    private static void AddWorkspace(TabBar owner, Node parent, Control workspace, string kind, string name, string savedSignal)
    {
        owner.Set(kind + "_workspace", workspace);
        workspace.Name = name;
        workspace.Hide();
        parent.AddChild(workspace);
        workspace.Connect("document_changed", new Callable(owner, "_active_" + kind + "_changed"));
        workspace.Connect(savedSignal, new Callable(owner, "_" + kind + "_saved"));
        if (kind is "audio" or "model" or "environment")
            workspace.Connect("use_in_scene", new Callable(owner, "_" + kind + "_to_scene"));
        if (kind == "audio")
            workspace.Connect("background_document_changed", new Callable(owner, "_background_audio_changed"));
    }

    public bool open_transformation(TabBar owner,Variant value)
    {
        var workspace=Workspace(owner,"transformation");if(workspace==null)return false;string identity=Identity(value);int found=Find(owner,"transformation",identity);if(found>=0){capture_current(owner);open_index(owner,found);return true;}var result=_transformWorkspace.resolve(value);if(result.TryGetValue("error",out var error)){workspace.Get("status").As<Label>().Text=error.AsString();var popup=new AcceptDialog{Name="TransformationOpenError",Title="Could not open Transformation Image",DialogText=error.ToString()};owner.AddChild(popup);popup.Confirmed+=popup.QueueFree;popup.Canceled+=popup.QueueFree;popup.PopupCentered(new Vector2I(420,140));return false;}capture_current(owner);var session=new KiwiTransformationSession();var document=_transformResources.snapshot(result["document"].As<Resource>());session.Set("document",document);session.Set("dirty",value.VariantType!=Variant.Type.String);var ui=document.Get("workspace_state").AsGodotDictionary();_transformSessions.restore_view_state(session,ui);string path=value.VariantType==Variant.Type.String?value.AsString():"",title=path.Length>0?path.GetFile():"Untitled Transformation";AddWorkspaceDocument(owner,new Settings{["type"]="transformation",["source"]=value,["identity"]=identity,["path"]=path,["name"]=title,["state"]=new Settings{["session"]=session,["path"]=path,["ui"]=ui},["dirty"]=session.Get("dirty")},"res://resources/Images/ActorIcons/Transformation2D.svg");return true;
    }
    public void new_transformation(TabBar owner)=>open_transformation(owner,_transformResources.blank(new Vector2I(1280,720)));
    public void new_composition(TabBar owner)=>open_simple_workspace(owner,"compositing",new CompositingDocument());
}
