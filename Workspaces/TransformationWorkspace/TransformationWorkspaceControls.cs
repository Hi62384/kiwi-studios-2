using Godot;
using System;
using System.Collections.Generic;

public partial class TransformationWorkspaceOperations
{
    private static T Attach<T>(Node parent,T child) where T:Node{parent.AddChild(child);return child;}
    private static Label Caption(Node parent,string text){var result=Attach(parent,new Label {Text=text});result.AddThemeColorOverride("font_color",new Color("80dcca"));return result;}
    private static Button Action(Node parent,string text,Action callback,string hint=""){var result=Attach(parent,new Button {Text=text,TooltipText=hint,CustomMinimumSize=new Vector2(0,28)});result.Pressed+=callback;return result;}
    private static void Clear(Node parent){foreach(Node child in parent.GetChildren()){parent.RemoveChild(child);child.QueueFree();}}
    private static OptionButton Choice(Node parent,IReadOnlyList<string> options,string current,Action<string> callback){var result=new OptionButton {ClipText=true,CustomMinimumSize=new Vector2(100,0),SizeFlagsHorizontal=Control.SizeFlags.ExpandFill};int selected=0;for(int index=0;index<options.Count;index++){result.AddItem(options[index]);if(options[index]==current)selected=index;}result.Select(selected);parent.AddChild(result);result.ItemSelected+=index=>callback(result.GetItemText((int)index));return result;}
    private Godot.Range NumberControl(Control owner,Node parent,string caption,double value,double minimum,double maximum,double step,Action<double> setter,bool stateEdit=false,bool undoable=true,Func<bool>? allowed=null)
    {
        var controlSession=Session(owner);
        bool Allowed()=>(allowed?.Invoke()??true)&&(!undoable||Session(owner)==controlSession);
        var column=Attach(parent,new VBoxContainer {SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});Caption(column,caption).AddThemeFontSizeOverride("font_size",10);var number=new DragNumber();number.MinValue=minimum;number.MaxValue=maximum;number.Step=step;number.Value=value;var primary=Session(owner).Call("primary").As<Resource>();number.Set("editable",!(stateEdit&&(Flag(owner,"previewing")||(primary!=null&&primary.Get("locked").AsBool()))));column.AddChild(number);double lastValid=value;
        RefCounted? guardedSession=null;
        string dragToken="";
        long dragGeneration=0;
        bool OwnsDrag()
        {
            if(!undoable)return true;
            if(!GodotObject.IsInstanceValid(guardedSession)||dragToken.Length==0)return false;
            var pending=guardedSession!.Get("pending").AsGodotDictionary();
            return pending.TryGetValue("number_transaction_id",out var id)&&id.AsString()==dragToken;
        }
        void AbandonGuarded()
        {
            if(!number.GetMeta("transformation_drag",false).AsBool()&&guardedSession==null)return;
            number.SetMeta("transformation_drag",false);
            if(OwnsDrag()&&undoable)guardedSession!.Call("cancel");
            if(GodotObject.IsInstanceValid(owner))owner.Set("_number_drag",false);
            guardedSession=null;dragToken="";
        }
        if(undoable||allowed!=null)number.TreeExiting+=AbandonGuarded;
        number.Connect("interaction_started",Callable.From(()=>{if(!Allowed())return;finish_pending(owner);if(!Allowed())return;var current=Session(owner);if(undoable&&current.Get("pending").AsGodotDictionary().Count>0)return;if(undoable){current.Call("begin");dragToken=Guid.NewGuid().ToString("N");current.Get("pending").AsGodotDictionary()["number_transaction_id"]=dragToken;}if(undoable||allowed!=null){guardedSession=current;dragGeneration++;}number.SetMeta("transformation_drag",true);owner.Set("_number_drag",true);}));
        number.Connect("interaction_ended",Callable.From(()=>
        {
            if(!Allowed()){AbandonGuarded();return;}
            if(!number.GetMeta("transformation_drag",false).AsBool())return;
            number.SetMeta("transformation_drag",false);owner.Set("_number_drag",false);
            if(!undoable)return;
            var endingSession=guardedSession;
            long endingGeneration=dragGeneration;
            // DragNumber emits commit/cancel immediately after interaction_ended.
            // Only clean up if that same drag is still unfinished next frame;
            // otherwise a later, unrelated transaction could be canceled.
            Callable.From(()=>
            {
                if(endingSession==null||guardedSession!=endingSession||dragGeneration!=endingGeneration||!OwnsDrag())return;
                guardedSession=null;
                dragToken="";
                if(GodotObject.IsInstanceValid(owner)&&Session(owner)==endingSession)
                    owner.Call("_finish_number_transaction",endingSession);
                else endingSession.Call("cancel");
            }).CallDeferred();
        }));
        number.Connect("preview_changed",Callable.From<double>(next=>{if(!Allowed()||undoable&&(!OwnsDrag()||Session(owner)!=guardedSession)||allowed!=null&&guardedSession==null){number.SetValueNoSignal(lastValid);return;}setter(next);owner.Set("_render_pending",true);}));
        number.Connect("drag_committed",Callable.From<double>(next=>{if(!Allowed()||undoable&&(!OwnsDrag()||Session(owner)!=guardedSession)||allowed!=null&&guardedSession==null){AbandonGuarded();number.SetValueNoSignal(lastValid);return;}owner.Set("_number_drag",false);if(undoable){if(commit_number(owner,caption,stateEdit))lastValid=number.Value;else number.SetValueNoSignal(lastValid);}guardedSession=null;dragToken="";}));
        number.Connect("drag_cancelled",Callable.From(()=>{if(!Allowed()||undoable&&(!OwnsDrag()||Session(owner)!=guardedSession)||allowed!=null&&guardedSession==null){AbandonGuarded();number.SetValueNoSignal(lastValid);return;}owner.Set("_number_drag",false);if(undoable)Session(owner).Call("cancel");else setter(number.Value);guardedSession=null;dragToken="";owner.Set("_render_pending",true);}));
        number.ValueChanged+=next=>{if(!Allowed()||Flag(owner,"_syncing")||number.Get("dragging").AsBool())return;if(undoable&&Session(owner).Get("pending").AsGodotDictionary().Count>0){number.SetValueNoSignal(lastValid);return;}if(undoable)Session(owner).Call("begin");setter(next);owner.Set("_render_pending",true);if(undoable){if(commit_number(owner,caption,stateEdit))lastValid=number.Value;else number.SetValueNoSignal(lastValid);}};return number;
    }
    public bool commit_number(Control owner,string caption,bool stateEdit){var errors=Document(owner).Call("validate").AsStringArray();if(errors.Length>0){Session(owner).Call("cancel");owner.Set("_render_pending",true);Item<Label>(owner,"status").Text=errors[0];return false;}if(stateEdit)touch_states(owner);Session(owner).Call("commit","Change "+caption);return true;}
    public void finish_number_transaction(Control owner,RefCounted session){if(Session(owner)==session&&!Flag(owner,"_gesture")&&!Flag(owner,"_number_drag")&&Item<Control>(owner,"timeline").Get("drag").AsString().Length==0&&session.Get("pending").AsGodotDictionary().Count>0){session.Call("cancel");owner.Set("_render_pending",true);}}
    public void refresh_properties(Control owner)
    {
        var panel=Item<VBoxContainer>(owner,"properties");Clear(panel);var session=Session(owner);var item=session.Call("primary").As<Resource>();var state=Active(owner);if(item==null||state==null)return;Caption(panel,Flag(owner,"previewing")?"STATE · CHOOSE TO EDIT":"STATE DEFINITION");var picker=new OptionButton {SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,ClipText=true};picker.AddThemeConstantOverride("icon_max_width",36);var states=item.Get("states").AsGodotArray();foreach(var raw in states){var candidate=raw.As<Resource>();if(!GodotObject.IsInstanceValid(candidate)){picker.AddItem("Missing state");picker.SetItemDisabled(picker.ItemCount-1,true);continue;}var thumbnailSource=candidate!.Get("artwork").AsGodotObject();var thumbnail=GodotObject.IsInstanceValid(thumbnailSource)?thumbnailSource!.Get("texture").As<Texture2D>():null;picker.AddIconItem(thumbnail,candidate.Get("title").AsString()+(candidate.Get("id").AsString()==item.Get("default_state_id").AsString()?" · Default":""));picker.GetPopup().SetItemIconMaxWidth(picker.ItemCount-1,24);}picker.Select(states.IndexOf(state));panel.AddChild(picker);picker.ItemSelected+=index=>{if(index<0||index>=states.Count||Session(owner)!=session)return;string componentId=item.Get("id").AsString();string stateId=states[(int)index].AsGodotObject().Get("id").AsString();if(!SelectStateForEditing(owner,session,componentId,stateId))owner.Set("_ui_pending",true);};var row=Attach(panel,new HBoxContainer());void CreateState(bool blank){finish_pending(owner);if(Session(owner)!=session||Active(owner)!=state)return;if(session.Get("pending").AsGodotDictionary().Count>0){Status(owner,"Finish the current edit before creating a state.");return;}edit_mode(owner);session.Set("message","");session.Call("add_state",blank);string message=session.Get("message").AsString();if(message.Length>0)Status(owner,message);}Action(row,"＋ State",()=>CreateState(false),"Create a new state from this drawing; later painting is independent");Action(row,"＋ Blank",()=>CreateState(true));Action(row,"⋯",()=>owner.Call("state_menu"));var name=Attach(panel,new LineEdit {Text=state.Get("title").AsString(),PlaceholderText="State name",Editable=!item.Get("locked").AsBool()&&!Flag(owner,"previewing")});owner.Set("_state_name",name);void CommitStateName(){if(Session(owner)!=session||!GodotObject.IsInstanceValid(state)||Active(owner)!=state||item.Get("locked").AsBool()||Flag(owner,"previewing"))return;if(session.Get("pending").AsGodotDictionary().Count>0){name.Text=state.Get("title").AsString();Status(owner,"Finish the current edit before renaming a state.");return;}string next=name.Text.Trim();if(next.Length==0){name.Text=state.Get("title").AsString();return;}if(next==state.Get("title").AsString())return;session.Call("begin");state.Set("title",next);session.Call("commit","Rename state");}name.TextSubmitted+=_=>CommitStateName();name.FocusExited+=CommitStateName;
        var artwork=state.Get("artwork").AsGodotObject();if(!GodotObject.IsInstanceValid(artwork)){Caption(panel,"This state has no artwork.");var repair=Action(panel,"Import artwork…",()=>owner.Call("import_dialog"));repair.Disabled=item.Get("locked").AsBool()||Flag(owner,"previewing");picker.ItemSelected+=_=>QueuePixelSource(owner);return;}bool CurrentState()=>Session(owner)==session&&GodotObject.IsInstanceValid(state)&&GodotObject.IsInstanceValid(item)&&GodotObject.IsInstanceValid(artwork)&&Active(owner)==state&&!item.Get("locked").AsBool()&&!Flag(owner,"previewing");var baseSize=item.Get("base_size").AsVector2();foreach(string kind in new[]{"Position","Scale","Pivot"}){row=Attach(panel,new HBoxContainer());var vector=kind=="Position"?artwork.Get("position").AsVector2():kind=="Scale"?artwork.Get("dimensions").AsVector2()/baseSize:state.Get("pivot").AsVector2();for(int index=0;index<2;index++){int axis=index;NumberControl(owner,row,kind+" "+new[]{"X","Y"}[axis],vector[axis],kind=="Scale"?.01:kind=="Pivot"?0:-100000,kind=="Scale"?64:kind=="Pivot"?1:100000,.01,next=>{if(kind=="Pivot"){var pivot=state.Get("pivot").AsVector2();pivot[axis]=(float)next;state.Set("pivot",pivot);Item<Control>(owner,"canvas").Set("pivot_uv",pivot);}else{string field=kind=="Position"?"position":"dimensions";var value=artwork.Get(field).AsVector2();value[axis]=(float)next*(kind=="Scale"?baseSize[axis]:1);artwork.Set(field,value);}},true,allowed:CurrentState);}}
        row=Attach(panel,new HBoxContainer());NumberControl(owner,row,"Rotation °",Mathf.RadToDeg(artwork.Get("rotation").AsDouble()),-36000,36000,.1,next=>artwork.Set("rotation",Mathf.DegToRad(next)),true,allowed:CurrentState);NumberControl(owner,row,"Opacity",artwork.Get("opacity").AsDouble(),0,1,.01,next=>artwork.Set("opacity",next),true,allowed:CurrentState);var visible=Attach(panel,new CheckButton {Text="State visible",ButtonPressed=artwork.Get("visible").AsBool(),Disabled=item.Get("locked").AsBool()||Flag(owner,"previewing")});visible.Toggled+=next=>{if(Session(owner)!=session||Active(owner)!=state||!GodotObject.IsInstanceValid(artwork)||item.Get("locked").AsBool()||Flag(owner,"previewing")){visible.SetPressedNoSignal(!next);return;}if(session.Get("pending").AsGodotDictionary().Count>0){visible.SetPressedNoSignal(artwork.Get("visible").AsBool());Status(owner,"Finish the current edit before changing state visibility.");return;}session.Call("begin");artwork.Set("visible",next);session.Call("commit","State visibility");};var import=Action(panel,"Import image into this state…",()=>owner.Call("import_dialog"));var reset=Action(panel,"Reset transform",()=>session.Call("reset_state"),"Reset position, size, rotation, opacity, visibility, and pivot for this state.");import.Disabled=reset.Disabled=item.Get("locked").AsBool()||Flag(owner,"previewing");
        picker.ItemSelected+=_=>QueuePixelSource(owner);
    }
}
