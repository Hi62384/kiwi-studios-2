using Godot;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class ModelHierarchy : Tree
{
    public RefCounted? session {get;set;}
    public override void _ExitTree() => session=null;
    public override Variant _GetDragData(Vector2 position)
    {
        var row=GetItemAtPosition(position);if(row==null||session==null||GetColumnAtPosition(position)!=0)return default;
        string id=row.GetMetadata(0).AsString();var selected=session.Get("selected").AsGodotArray<string>();var ids=selected.Contains(id)?new Godot.Collections.Array<string>(selected):new Godot.Collections.Array<string>{id};
        SetDragPreview(new Label{Text="↳ "+ids.Count+" component(s)"});return new Settings{["kiwi_model_tree"]=GetInstanceId(),["ids"]=ids};
    }
    public override bool _CanDropData(Vector2 position,Variant data)
    {
        DropModeFlags=(int)(DropModeFlagsEnum.OnItem|DropModeFlagsEnum.Inbetween);if(data.VariantType!=Variant.Type.Dictionary||session==null)return false;var payload=data.AsGodotDictionary();
        if(!payload.TryGetValue("kiwi_model_tree",out var origin)||origin.AsUInt64()!=GetInstanceId()||!payload.ContainsKey("ids"))return false;
        var row=GetItemAtPosition(position);if(row==null){DropModeFlags=(int)DropModeFlagsEnum.OnItem;return session.Call("can_reparent",payload["ids"],"").AsBool();}
        var rect=GetItemAreaRect(row,0,-1);float fraction=rect.Size.Y>0?(position.Y-rect.Position.Y)/rect.Size.Y:.5f;
        if(fraction<.25f||fraction>.75f)return session.Call("can_reorder_components",payload["ids"],row.GetMetadata(0).AsString()).AsBool();
        DropModeFlags=(int)DropModeFlagsEnum.OnItem;return session.Call("can_reparent",payload["ids"],row.GetMetadata(0).AsString()).AsBool();
    }
    public override void _DropData(Vector2 position,Variant data)
    {
        if(!_CanDropData(position,data)||session==null)return;var row=GetItemAtPosition(position);var ids=data.AsGodotDictionary()["ids"];
        if(row==null){session.Call("reparent_components",ids,"");return;}
        var rect=GetItemAreaRect(row,0,-1);float fraction=rect.Size.Y>0?(position.Y-rect.Position.Y)/rect.Size.Y:.5f;
        if(fraction<.25f||fraction>.75f)session.Call("reorder_components",ids,row.GetMetadata(0).AsString(),fraction<.5f);
        else session.Call("reparent_components",ids,row.GetMetadata(0).AsString());
    }
}
