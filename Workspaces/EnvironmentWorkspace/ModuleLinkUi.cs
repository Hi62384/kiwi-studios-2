using Godot;
using System;
using System.Threading.Tasks;
using Settings=Godot.Collections.Dictionary;

public partial class ModuleLinkUi : RefCounted
{
    private readonly ModuleLinkOperations _links=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static BuildingEditOperations Edits()=>Engine.GetSingleton("KiwiNativeServices").Call("service","building_edit").As<BuildingEditOperations>();
    internal static async Task<bool> Flush(GodotObject waiter,RefCounted session,SceneTree tree)
    {
        bool success=true;while(true){var state=Edits().pending(session);if(state.Count==0)return success;await waiter.ToSignal(tree,SceneTree.SignalName.ProcessFrame);success&=state["success"].AsBool();}
    }
    public bool properties(Control workspace,Resource item,Node parent)
    {
        using var values = item.Get("parameters").AsGodotDictionary();
        string path = Get(values, "architecture_module_source", "").AsString();
        if (path.Length == 0) return false;
        bool linked = Get(values, "module_linked", false).AsBool();
        bool missing = EnvironmentWorkspaceOperations.MissingAsset(path);
        EnvironmentWorkspaceOperations.LinkedAssetLabel(parent,
            (linked ? "Linked model · " : "Model snapshot · ") + path.GetFile(), path, linked && missing);
        var open = new Button { Text = "Open source ↗", Disabled = missing };
        parent.AddChild(open);
        open.Pressed += () => workspace.GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_model", path);
        string id = item.Get("id").AsString();
        if (linked)
        {
            var relink = new Button { Text = missing ? "Locate linked model…" : "Relink model…" };
            parent.AddChild(relink);
            relink.Pressed += () => PickRelink(workspace, id, path);
        }
        foreach (var (title, reset) in new[] { ("Refresh from source", false), ("Reset source overrides", true) })
        {
            var button = new Button { Text = title, Disabled = !linked || missing };
            parent.AddChild(button);
            button.Pressed += () => _ = Refresh(workspace, id, reset);
        }
        var unique = new Button { Text = "Make unique" };
        parent.AddChild(unique);
        unique.Pressed += () => _links.make_unique(workspace.Get("session").As<RefCounted>(), id);
        return true;
    }

    private void PickRelink(Control workspace, string id, string expected)
    {
        var session = workspace.Get("session").As<RefCounted>();
        using var property = ActorProperty.create("module_source", "Source model", "");
        property.options["extensions"] = new[] { "tres", "res" };
        property.options["native_resource_types"] = new[] { "KiwiModelDocument" };
        var picker = ActorProjectFilePicker.open(workspace, property, "Locate the original model", false);
        picker.finished += async path =>
        {
            if (path.Length == 0 || path == "::empty-resource::" || !Current()) return;
            try
            {
                if (!await Flush(this, session, workspace.GetTree()) || !Current()) return;
                string error = _links.Relink(session, id, expected, path, workspace.Get("path").AsString());
                workspace.Get("status").As<Label>().Text = error.Length > 0 ? error : "Linked model updated";
            }
            catch (Exception failure)
            {
                if (Current()) workspace.Get("status").As<Label>().Text = failure.Message;
            }
        };

        bool Current() => GodotObject.IsInstanceValid(workspace) && workspace.IsInsideTree() &&
            workspace.Get("session").As<RefCounted>() == session;
    }
    private async Task Refresh(Control workspace,string id,bool reset)
    {
        try{var session=workspace.Get("session").As<RefCounted>();if(!await Flush(this,session,workspace.GetTree())||!GodotObject.IsInstanceValid(workspace)||!workspace.IsInsideTree()||workspace.Get("session").As<RefCounted>()!=session)return;string error=_links.refresh(session,id,reset);workspace.Get("status").As<Label>().Text=error.Length>0?error:"Linked model updated";}catch(Exception failure){if(GodotObject.IsInstanceValid(workspace)&&workspace.IsInsideTree())workspace.Get("status").As<Label>().Text=failure.Message;GD.PushError(failure.ToString());}
    }
}
