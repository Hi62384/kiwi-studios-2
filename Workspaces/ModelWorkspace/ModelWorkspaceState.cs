using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceOperations
{
    private readonly ModelImport _imports = new();
    private static bool ScriptType(GodotObject? value, string path)
    { if (value == null) return false; var script = value.GetScript().As<Script>(); while (script != null) { if(script.ResourcePath==path||script.ResourcePath==LegacyResourceLoader.NativeScriptPath(path))return true; script = script.GetBaseScript(); } return false; }
    private static Variant Value(Settings state, string key, Variant fallback) => state.TryGetValue(key, out var value) ? value : fallback;
    internal static string[] RestoredSelection(Settings saved, Godot.Collections.Array items)
    {
        var available=new HashSet<string>(StringComparer.Ordinal);
        string first="";
        foreach(var raw in items)
            if(raw.VariantType==Variant.Type.Object&&raw.AsGodotObject() is KiwiModelComponent component&&GodotObject.IsInstanceValid(component)&&component.id.Length>0)
            {if(first.Length==0)first=component.id;available.Add(component.id);}
        bool present=saved.TryGetValue("selected",out var chosen)&&
            chosen.VariantType is Variant.Type.Array or Variant.Type.PackedStringArray;
        if(!present)return first.Length==0?Array.Empty<string>():new[]{first};
        IEnumerable<string> ids=chosen.VariantType==Variant.Type.PackedStringArray?chosen.AsStringArray():
            chosen.AsGodotArray().Where(value=>value.VariantType==Variant.Type.String).Select(value=>value.AsString());
        return ids.Where(available.Contains).Distinct(StringComparer.Ordinal).ToArray();
    }
    public void open_source(Control workspace, Variant value, Settings state)
    {
        // The workspace control is reused between tabs. Keep Repeat tied to
        // the model being edited instead of inheriting another tab's action.
        workspace.Set("_last_geometry",Value(state,"last_geometry","").AsString());
        double lastAmount=Value(state,"last_amount",.2).AsDouble();
        double lastShape=Value(state,"last_bevel_shape",.5).AsDouble();
        workspace.Set("_last_amount",double.IsFinite(lastAmount)?lastAmount:.2);
        workspace.Set("_last_bevel_segments",Math.Clamp(Value(state,"last_bevel_segments",3).AsInt32(),1,16));
        // Quad Remesh reuses this argument for its angle in degrees.
        double shapeLimit=workspace.Get("_last_geometry").AsString()=="Quad Remesh"?60:1;
        workspace.Set("_last_bevel_shape",double.IsFinite(lastShape)?Math.Clamp(lastShape,0,shapeLimit):.5);
        if (state.TryGetValue("recent", out var savedRecent))
        {
            IEnumerable<string> commands = savedRecent.VariantType == Variant.Type.PackedStringArray
                ? savedRecent.AsStringArray()
                : savedRecent.VariantType == Variant.Type.Array
                    ? savedRecent.AsGodotArray().Select(entry => entry.AsString())
                    : System.Array.Empty<string>();
            // Materialize before clearing: older saved tab states can point
            // at the same mutable array as the workspace itself.
            var restored=commands.Where(command=>!string.IsNullOrWhiteSpace(command)).Distinct().Take(8).ToArray();
            var recent = workspace.Get("_recent").AsGodotArray<string>();
            recent.Clear();
            foreach (string command in restored)
                recent.Add(command);
        }
        else workspace.Get("_recent").AsGodotArray<string>().Clear();
        var buildings = GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/BuildingUi.cs"); buildings.Call("cancel", workspace); workspace.Get("rig_ui").As<RefCounted>()?.Call("cancel_job"); var session = Session(workspace); var canvas = workspace.Get("canvas").As<Control>(); var changed = new Callable(workspace, "_changed"); var sync = new Callable(canvas, "request_sync"); if (session.IsConnected("changed", changed)) session.Disconnect("changed", changed); if (session.IsConnected("changed", sync)) session.Disconnect("changed", sync);
        var retained = state.TryGetValue("session", out var stored) && stored.VariantType == Variant.Type.Object ? stored.AsGodotObject() as RefCounted : null;
        if (ScriptType(retained, "res://Workspaces/ModelWorkspace/model_session.gd")) session = retained!;
        else
        {
            session = new KiwiModelSession(); var loaded = _imports.load_document(value); session.Set("document", loaded); session.Set("dirty", value.VariantType != Variant.Type.String); var linked = GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/ModuleLinks.cs").Call("resolve", loaded).AsGodotDictionary(); if (linked["document"].As<Resource>() is Resource resolved) session.Set("document", resolved); else Status(workspace, linked["error"].AsString() + " Saved instance geometry is retained.");
            var document = session.Get("document").As<Resource>(); var saved = document.Get("workspace_state").AsGodotDictionary(); var selected = session.Get("selected").AsGodotArray<string>(); var restored=RestoredSelection(saved,document.Get("components").AsGodotArray()); selected.Clear(); foreach(string id in restored)selected.Add(id); session.Set("mode", Value(saved, "mode", "Object").AsString()); session.Set("elements", Value(saved, "elements", Array.Empty<int>()));
        }
        workspace.Set("session", session); canvas.Set("session", session); var rig = canvas.Get("rig_tool").As<RefCounted>(); var editor = rig.Get("editor").As<RefCounted>(); editor.Set("session", session); var workspaceState = session.Get("document").As<Resource>().Get("workspace_state").AsGodotDictionary(); var rigState = Value(state, "rig", Value(workspaceState, "rig", new Settings())).AsGodotDictionary(); editor.Set("enabled", Value(rigState, "enabled", false)); editor.Set("rig_id", Value(rigState, "id", "")); editor.Set("selected_bone", Value(rigState, "bone", 0)); editor.Set("mode", Value(rigState, "mode", "Edit")); var savedMulti=Value(rigState,"bones",new Godot.Collections.Array<int>{Value(rigState,"bone",0).AsInt32()});var multiMap=session.Get("rig_multi_selection").AsGodotDictionary();multiMap[Value(rigState,"id","").AsString()]=savedMulti;session.Set("rig_multi_selection",multiMap);rig.Get("geometry_cache").AsGodotDictionary().Clear(); rig.Get("heat_signature").AsGodotDictionary().Clear(); rig.Get("region").AsGodotDictionary().Clear(); rig.Set("chain", default(Variant));
        editor.Set("symmetry", Value(rigState,"symmetry",false));
        rig.Get("hover_hit").AsGodotDictionary().Clear();rig.Set("last_hover",0L);
        editor.Set("symmetry_axis", Math.Clamp(Value(rigState,"symmetry_axis",0).AsInt32(),0,2));
        double symmetryOffset=Value(rigState,"symmetry_offset",0.0).AsDouble();
        editor.Set("symmetry_offset", double.IsFinite(symmetryOffset)?Math.Clamp(symmetryOffset,-10000,10000):0);
        editor.Set("show_bones", Value(rigState,"show_bones",true));
        editor.Set("only_chain", Value(rigState,"only_chain",false));
        editor.Set("connected", Value(rigState,"connected",true));
        editor.Set("reach_pose", Value(rigState,"reach_pose",false));
        var toolDefaults=new Settings { ["construction"]="Inside mesh", ["depth"]=0.0, ["brush_radius"]=.3,
            ["brush_strength"]=.25, ["brush_value"]=1.0, ["brush_mode"]="Add", ["paint_hidden"]=false,
            ["weight_tool"]="Brush", ["selected_only"]=false, ["compare_rest"]=false };
        foreach(var pair in toolDefaults)rig.Set(pair.Key.AsStringName(),Value(rigState,pair.Key.AsString(),pair.Value));
        var rigUi=workspace.Get("rig_ui").As<RefCounted>();
        string bindingMethod=Value(rigState,"binding_method","Automatic").AsString();
        rigUi.Set("method",RigUiToolbar.BindingMethods.Contains(bindingMethod)?bindingMethod:"Automatic");
        rigUi.Set("chain_count",Math.Clamp(Value(rigState,"chain_count",6).AsInt32(),1,64));
        rigUi.Set("test_axis",Math.Clamp(Value(rigState,"test_axis",2).AsInt32(),0,2));
        if(state.TryGetValue("rig_region",out var savedRegion)&&savedRegion.VariantType==Variant.Type.Dictionary)
            rig.Set("region",savedRegion.AsGodotDictionary().Duplicate(true));
        if (!session.IsConnected("changed", changed)) session.Connect("changed", changed); if (!session.IsConnected("changed", sync)) session.Connect("changed", sync); string nativePath = "", rejected = "";
        if (value.VariantType == Variant.Type.String && value.AsString().GetExtension() is "tres" or "res")
        {
            var candidate = KiwiModelSourceLink.load_resource(value.AsString()); if (ScriptType(candidate, "res://Workspaces/ModelWorkspace/model_document.gd")) { string[] errors = _documents.validate(candidate!); if (errors.Length == 0) nativePath = value.AsString(); else rejected = errors[0]; }
        }
        workspace.Set("source", value); workspace.Set("path", Value(state, "path", nativePath).AsString()); if (value.VariantType == Variant.Type.String && nativePath.Length == 0 && session.Get("document").As<Resource>().Get("components").AsGodotArray().Count == 0) Status(workspace, "No editable geometry found. GLB/GLTF work at runtime; other formats need a Godot-imported resource. Original file unchanged."); if (rejected.Length > 0 && !state.ContainsKey("session")) { workspace.Set("path", ""); Status(workspace, "Model rejected: " + rejected + ". Original file unchanged; Save requires a new destination."); }
        canvas.Call("restore_state", Value(state, "view", Value(workspaceState, "view", new Settings()))); workspace.Call("_refresh"); canvas.Call("request_sync"); var panels = Value(state, "panels", Value(workspaceState, "panels", new Settings())); if (workspace.Get("_layout_ready").AsBool()) workspace.Call("_restore_panels", panels); else workspace.Set("_pending_panels", panels); buildings.Call("restore", workspace);
    }
    public Settings capture_state(Control workspace)
    {
        GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/BuildingUi.cs").Call("cancel", workspace);
        foreach (Node number in workspace.FindChildren("*", "SpinBox", true, false)) if (ScriptType(number, "res://Workspaces/SceneWorkspace/scripts/Timeline/drag_number.gd") && number.Get("_pressed").AsBool()) number.Call("cancel_drag"); var canvas = workspace.Get("canvas").As<Control>(); canvas.Call("cancel_all"); workspace.Set("_property_gesture", false);
        var rigTool=canvas.Get("rig_tool").As<RefCounted>();
        return new Settings { ["session"] = Session(workspace), ["path"] = workspace.Get("path"), ["view"] = canvas.Call("capture_state"), ["panels"] = workspace.Call("_capture_panels"), ["rig"] = workspace.Call("_rig_state"), ["rig_region"] = rigTool.Get("region").AsGodotDictionary().Duplicate(true), ["recent"] = workspace.Get("_recent").AsGodotArray<string>().Duplicate(), ["last_geometry"] = workspace.Get("_last_geometry"), ["last_amount"] = workspace.Get("_last_amount"), ["last_bevel_segments"] = workspace.Get("_last_bevel_segments"), ["last_bevel_shape"] = workspace.Get("_last_bevel_shape") };
    }
    public Settings rig_state(Control workspace)
    {
        var tool = workspace.Get("canvas").As<Control>().Get("rig_tool").As<RefCounted>();
        var rig = tool.Get("editor").As<RefCounted>();
        var id=rig.Get("rig_id").AsString();var map=Session(workspace).Get("rig_multi_selection").AsGodotDictionary();
        Variant bones=map.TryGetValue(id,out var selected)?selected:new Godot.Collections.Array<int>{rig.Get("selected_bone").AsInt32()};
        var result=new Settings { ["enabled"] = rig.Get("enabled"), ["id"] = id, ["bone"] = rig.Get("selected_bone"), ["bones"] = bones, ["mode"] = rig.Get("mode") };
        foreach(string field in new[]{"symmetry","symmetry_axis","symmetry_offset","show_bones","only_chain","connected","reach_pose"})result[field]=rig.Get(field);
        foreach(string field in new[]{"construction","depth","brush_radius","brush_strength","brush_value","brush_mode","paint_hidden","weight_tool","selected_only","compare_rest"})result[field]=tool.Get(field);
        var ui=workspace.Get("rig_ui").As<RefCounted>();
        result["binding_method"]=ui.Get("method");result["chain_count"]=ui.Get("chain_count");result["test_axis"]=ui.Get("test_axis");
        return result;
    }
    public void exit_tree(Control workspace) => workspace.Get("rig_ui").As<RefCounted>()?.Call("cancel_job");
    public void key_input(Control workspace, InputEvent input)
    {
        if (!workspace.IsVisibleInTree() || input is not InputEventKey { Pressed: true, Echo: false } key) return; var focused = workspace.GetViewport().GuiGetFocusOwner(); if (focused == null || !workspace.IsAncestorOf(focused) || workspace.Get("_property_gesture").AsBool()) return;
        if (key.CtrlPressed && key.Keycode == Key.S) workspace.Call(key.ShiftPressed ? "save_as" : "save");
        else if (focused is not LineEdit && focused is not TextEdit) { var session = Session(workspace); if (key.CtrlPressed && key.Keycode == Key.Z) session.Call(key.ShiftPressed ? "redo" : "undo"); else if (key.CtrlPressed && key.Keycode == Key.Y) session.Call("redo"); else if (key.Keycode == Key.Delete || key.Keycode == Key.Backspace) Status(workspace, session.Call("delete_selected").AsString()); else return; }
        else return; workspace.GetViewport().SetInputAsHandled();
    }
}
