using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationWorkspaceOperations : RefCounted
{
    private static T Item<[MustBeVariant] T>(Control owner,string name) where T:GodotObject=>owner.Get(name).As<T>();
    private static RefCounted Session(Control owner)=>Item<RefCounted>(owner,"session");
    private static Resource Document(Control owner)=>Session(owner).Get("document").As<Resource>();
    private static Resource? Active(Control owner,Variant item=default)=>Session(owner).Call("active_state",item).As<Resource>();
    private static bool Flag(Control owner,string name)=>owner.Get(name).AsBool();
    private static void Pending(Control owner){owner.Set("_render_pending",true);owner.Set("_ui_pending",true);}
    private static void QueuePixelSource(Control owner)
    {
        var canvas=Item<Control>(owner,"canvas");
        if(Flag(owner,"previewing")||canvas.Get("tool").AsString()!="pixel_select")return;
        canvas.Set("pixel_source",default(Variant));
        const string pending="transformation_pixel_source_pending";
        if(owner.HasMeta(pending))return;
        owner.SetMeta(pending,true);
        Callable.From(()=>
        {
            if(!GodotObject.IsInstanceValid(owner))return;
            owner.RemoveMeta(pending);
            if(!owner.IsInsideTree())return;
            var current=Item<Control>(owner,"canvas");
            if(!Flag(owner,"previewing")&&current.Get("tool").AsString()=="pixel_select")owner.Call("set_tool","pixel_select");
        }).CallDeferred();
    }
    public void changed(Control owner){Pending(owner);owner.EmitSignal("document_changed");}
    public void process(Control owner,double delta)
    {
        var edit=Item<Node>(owner,"edit_renderer");var animation=Item<Node>(owner,"animation_renderer");bool preview=Flag(owner,"previewing"),visible=owner.IsVisibleInTree();edit.Call("set_enabled",visible&&!preview);var previewViewport=animation.Get("viewport").As<SubViewport>();if(!visible||!preview)previewViewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;else if(Flag(owner,"playing"))previewViewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Always;else if(Flag(owner,"_render_pending")||previewViewport.RenderTargetUpdateMode==SubViewport.UpdateMode.Always)previewViewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Once;if(!visible){owner.Set("playing",false);return;}var session=Session(owner);double duration=Document(owner).Get("duration").AsDouble();if(!double.IsFinite(duration)||duration<=0)duration=0;else duration=Math.Min(duration,86400);if(Flag(owner,"playing")){double current=session.Get("playhead").AsDouble();if(!double.IsFinite(current))current=0;double step=double.IsFinite(delta)?Math.Max(0,delta):0;double time=Math.Clamp(current,0,duration)+step;if(duration<=0){time=0;owner.Set("playing",false);}else if(time>=duration){if(Flag(owner,"loop"))time=Mathf.PosMod(time,duration);else{time=duration;owner.Set("playing",false);}}session.Set("playhead",time);owner.Set("_render_pending",true);}
        var canvas=Item<Control>(owner,"canvas");var timeline=Item<Control>(owner,"timeline");if(Flag(owner,"_render_pending")){owner.Set("_render_pending",false);if(preview){animation.Call("sync",session,session.Get("playhead"),new Settings());canvas.Set("preview",animation.Call("texture"));}else{if(!Flag(owner,"_gesture"))sync_edit_document(owner);if(Flag(owner,"_gesture")&&canvas.Get("_drag").AsString().StartsWith("resize",StringComparison.Ordinal))edit.Call("sync_transforms",owner.Get("edit_document"));else edit.Call("sync",owner.Get("edit_document"));canvas.Set("preview",edit.Call("texture"));}canvas.Set("previewing",preview);if(canvas is KiwiTransformationCanvas pathCanvas && !preview && pathCanvas.tool=="reveal_path"){using var selectedPath=selected_key(owner);pathCanvas.RevealPath=selectedPath.Count>0?selectedPath["key"].AsGodotObject().Get("reveal_path").AsVector2Array():Array.Empty<Vector2>();}canvas.QueueRedraw();timeline.QueueRedraw();Item<Godot.Range>(owner,"time_control").SetValueNoSignal(session.Get("playhead").AsDouble());Item<Button>(owner,"play_button").Text=Flag(owner,"playing")?"Ⅱ":"▶";var state=Active(owner);Item<Label>(owner,"mode_label").Text=preview?"ANIMATION PREVIEW":state!=null?"EDIT STATE · "+state.Get("title").AsString():"EDIT STATE";Item<Label>(owner,"status").TooltipText=preview?animation.Get("preview_metrics").AsString():"";if(preview){string status=animation.Get("status").AsString();Item<Label>(owner,"status").Text=status.Length>0?status:"Preview · state artwork is unchanged · Edit state to continue drawing";}}
        if(owner.HasMeta("transformation_notice")){Status(owner,owner.GetMeta("transformation_notice").AsString());owner.RemoveMeta("transformation_notice");}
        if(Flag(owner,"_ui_pending")&&!Flag(owner,"_gesture")&&!Flag(owner,"_number_drag")&&timeline.Get("drag").AsString().Length==0){owner.Set("_ui_pending",false);owner.Call("_refresh");}
    }
    public void sync_edit_document(Control owner)
    {
        var session=Session(owner);var document=new KiwiImageDocument();document.Set("canvas_size",Document(owner).Get("canvas_size"));foreach(var raw in Document(owner).Get("live_materials").AsGodotArray())if(raw.AsGodotObject() is KiwiLiveMaterialTemplate template)document.live_materials.Add(template);foreach(var raw in Document(owner).Get("components").AsGodotArray()){var item=raw.As<Resource>();var state=Active(owner,item);if(state==null)continue;var artwork=state.Get("artwork").AsGodotObject();if(!GodotObject.IsInstanceValid(artwork))continue;var art=artwork!.Call("copy_layer").As<Resource>();if(art==null)continue;art.Set("label",item.Get("title"));art.Set("visible",art.Get("visible").AsBool()&&item.Get("visible").AsBool());art.Set("locked",item.Get("locked"));document.Get("layers").AsGodotArray().Add(art);}owner.Set("edit_document",document);var canvas=Item<Control>(owner,"canvas");canvas.Set("document",document);var selected=canvas.Get("selected").AsGodotArray();selected.Clear();foreach(var id in session.Get("selected").AsGodotArray())selected.Add(id);canvas.Set("preview_screen_space",false);var active=Active(owner);canvas.Set("pivot_uv",active!=null?active.Get("pivot"):Variant.From(new Vector2(.5f,.5f)));var reference=session.Get("pixel_reference").AsGodotDictionary();foreach(var pair in reference)document.Set(pair.Key.AsStringName(),pair.Value);var selection=canvas.Get("selection").As<Image>();var mask=session.Get("pixel_mask").As<Image>();if(selection!=mask){canvas.Call("clear_selection");if(mask!=null){canvas.Set("selection",Variant.From(mask));if(reference.Count==0)canvas.Call("_update_selection_preview");}}if(mask!=null&&reference.Count>0)canvas.Call("sync_pixel_selection");canvas.Set("onion",default(Variant));var primary=session.Call("primary").As<Resource>();if(Flag(owner,"onion")&&primary!=null)
        {
            var states=primary.Get("states").AsGodotArray();int index=states.IndexOf(Variant.From(active));
            if(index>0 && states[index-1].AsGodotObject() is KiwiTransformationState previous && GodotObject.IsInstanceValid(previous))
            {
                if(owner.Get("animation_renderer").AsGodotObject() is KiwiTransformationRenderer renderer &&
                    Document(owner) is KiwiTransformationImage2D nativeDocument)
                    previous=renderer.ResolveAuxiliaryLiveArtwork(previous,nativeDocument);
                canvas.Set("onion",previous.artwork!=null?Variant.From(previous.artwork):default);
            }
        }
    }
    public void begin_gesture(Control owner)
    {
        if(Flag(owner,"previewing"))return;
        // The session snapshot already holds the complete pre-gesture state.
        // Paint replaces its writable texture and the live eraser creates new
        // region textures, so the snapshot can share all untouched sources.
        var session=Session(owner);var canvas=Item<Control>(owner,"canvas");
        if(session.Get("pending").AsGodotDictionary().Count>0)
        {
            Status(owner,"Finish the current edit before changing the canvas.");
            owner.Set("_render_pending",true);
            return;
        }
        string tool=canvas.Get("tool").AsString();
        var selected=canvas.Get("selected").AsGodotArray();
        var affected=owner.Get("_gesture_components").AsGodotArray<string>();affected.Clear();
        if(tool is "brush" or "eraser" or "fill")
        {
            if(selected.Count>0)affected.Add(selected[selected.Count-1].AsString());
        }
        else foreach(var id in selected)affected.Add(id.AsString());
        session.Call(tool=="pixel_select"?"begin_selection":"begin");
        string token=Guid.NewGuid().ToString("N");
        session.Get("pending").AsGodotDictionary()["canvas_transaction_id"]=token;
        owner.Set("_gesture_token",token);owner.Set("_gesture_session",session);owner.Set("_gesture",true);
    }
    private bool CurrentGesture(Control owner)
    {
        if(!Flag(owner,"_gesture"))return false;
        var original=owner.Get("_gesture_session").As<RefCounted>();
        string token=owner.Get("_gesture_token").AsString();
        bool owns=GodotObject.IsInstanceValid(original)&&token.Length>0&&
            original!.Get("pending").AsGodotDictionary().GetValueOrDefault("canvas_transaction_id","").AsString()==token;
        if(owns&&Session(owner)==original)return true;
        // Never finish a drag against a newly selected document. Roll back the
        // original transaction and let the next render rebuild the canvas.
        owner.Set("_gesture",false);owner.Set("_gesture_session",default(Variant));owner.Set("_gesture_token","");owner.Get("_gesture_components").AsGodotArray<string>().Clear();
        if(owns)original!.Call("cancel");
        owner.Set("_render_pending",true);
        return false;
    }
    public void capture_art(Control owner){var canvas=Item<Control>(owner,"canvas");foreach(var id in owner.Get("_gesture_components").AsGodotArray<string>()){var item=Document(owner).Call("component",id).As<Resource>();var art=canvas.Get("document").AsGodotObject().Call("layer_for_id",id).As<Resource>();if(item==null||art==null||item.Get("locked").AsBool())continue;var state=Active(owner,item);if(state==null||state.Get("artwork").AsGodotObject() is not GodotObject previous||!GodotObject.IsInstanceValid(previous))continue;bool visible=previous.Get("visible").AsBool();var copied=art.Call("copy_layer").As<Resource>();if(copied==null)continue;state.Set("artwork",copied);copied.Set("visible",visible);copied.Set("locked",false);}}
    public void preview_gesture(Control owner)
    {
        if(!CurrentGesture(owner))return;
        var canvas=Item<Control>(owner,"canvas");
        // Selecting pixels changes the mask, not the artwork. Copying layers
        // on every selection motion needlessly replaces state resources and
        // invalidates expensive morph caches.
        if(canvas.Get("tool").AsString()!="pixel_select")capture_art(owner);
        Session(owner).Set("pixel_mask",canvas.Get("selection"));
        owner.Set("_render_pending",true);
    }
    public void finish_gesture(Control owner)
    {
        if(!CurrentGesture(owner))return;
        var canvas=Item<Control>(owner,"canvas");
        bool selectionOnly=canvas.Get("tool").AsString()=="pixel_select";
        if(!selectionOnly)capture_art(owner);
        var session=Session(owner);session.Set("pixel_mask",canvas.Get("selection"));
        foreach(string name in new[]{"pixel_selection","pixel_selection_owner","pixel_selection_reference","pixel_selection_reference_world"})
            session.Get("pixel_reference").AsGodotDictionary()[name]=canvas.Get("document").AsGodotObject().Get(name);
        if(!selectionOnly)TouchStates(owner,owner.Get("_gesture_components").AsGodotArray<string>());
        owner.Set("_gesture",false);owner.Set("_gesture_session",default(Variant));owner.Set("_gesture_token","");owner.Get("_gesture_components").AsGodotArray<string>().Clear();
        session.Call("commit",selectionOnly?"Edit pixel selection":"Edit component state");
        owner.Get("_before_art").AsGodotDictionary().Clear();
    }
    public void cancel_gesture(Control owner){if(!CurrentGesture(owner))return;var session=Session(owner);owner.Set("_gesture",false);owner.Set("_gesture_session",default(Variant));owner.Set("_gesture_token","");owner.Get("_gesture_components").AsGodotArray<string>().Clear();session.Call("cancel");owner.Get("_before_art").AsGodotDictionary().Clear();owner.Set("_render_pending",true);}
    private void TouchStates(Control owner,IEnumerable<string> ids){foreach(string id in ids){var item=Document(owner).Call("component",id).As<Resource>();if(item!=null&&!item.Get("locked").AsBool()&&Active(owner,item) is { } state&&GodotObject.IsInstanceValid(state))state.Set("revision",state.Get("revision").AsInt64()+1);}}
    public void touch_states(Control owner){var primary=Session(owner).Call("primary").As<Resource>();if(primary!=null)TouchStates(owner,new[]{primary.Get("id").AsString()});}
    public void finish_pending(Control owner){var canvas=Item<Control>(owner,"canvas");canvas.Call("confirm_stroke");string drag=canvas.Get("_drag").AsString();if(drag.Length>0&&drag!="pan")canvas.Call("_finish",canvas.Get("_last"));if(Flag(owner,"_gesture"))finish_gesture(owner);}
    public void edit_mode(Control owner){owner.Set("playing",false);owner.Set("previewing",false);Item<Control>(owner,"canvas").Set("previewing",false);Pending(owner);}
    private bool SelectStateForEditing(Control owner,RefCounted session,string componentId,string stateId)
    {
        if(Session(owner)!=session)return false;
        finish_pending(owner);
        if(Session(owner)!=session)return false;
        if(session.Get("pending").AsGodotDictionary().Count>0)
        {Status(owner,"Finish the current edit before changing states.");return false;}
        var item=session.Call("primary").As<Resource>();
        if(!GodotObject.IsInstanceValid(item)||item!.Get("id").AsString()!=componentId||
            !GodotObject.IsInstanceValid(item.Call("state_for_id",stateId).AsGodotObject()))return false;
        bool changed=Active(owner)?.Get("id").AsString()!=stateId;
        session.Get("edit_states").AsGodotDictionary()[componentId]=stateId;
        if(changed)
        {
            session.Set("pixel_mask",default(Variant));
            session.Get("pixel_reference").AsGodotDictionary().Clear();
            Item<Control>(owner,"canvas").Call("clear_selection");
        }
        edit_mode(owner);
        return true;
    }
    public void seek(Control owner,double value){finish_pending(owner);owner.Set("previewing",true);Item<Control>(owner,"canvas").Set("previewing",true);double duration=Document(owner).Get("duration").AsDouble();if(!double.IsFinite(duration)||duration<0)duration=0;duration=Math.Min(duration,86400);if(!double.IsFinite(value))value=0;Session(owner).Set("playhead",Math.Clamp(value,0,duration));Pending(owner);}
    public void toggle_play(Control owner){finish_pending(owner);owner.Set("previewing",true);Item<Control>(owner,"canvas").Set("previewing",true);bool playing=!Flag(owner,"playing");owner.Set("playing",playing);var session=Session(owner);if(playing&&session.Get("playhead").AsDouble()>=Document(owner).Get("duration").AsDouble())session.Set("playhead",0.0);Pending(owner);}
    private void InsertStateKey(Control owner)
    {
        finish_pending(owner);
        var session=Session(owner);
        session.Set("message", "");
        session.Call("insert_key");
        string message=session.Get("message").AsString();
        if(message.Length>0)Status(owner,message);
    }
    public Settings selected_key(Control owner)
    {
        var selected=new Dictionary<string,int>(StringComparer.Ordinal);int rank=0;
        foreach(var value in Session(owner).Get("selected_keys").AsGodotArray())selected.TryAdd(value.AsString(),rank++);
        if(selected.Count==0)return new Settings();
        Settings? best=null;int bestRank=int.MaxValue;
        foreach(var raw in Document(owner).Get("components").AsGodotArray())
        {
            var item=raw.As<Resource>();
            foreach(var keyRaw in item.Get("keys").AsGodotArray())
            {
                var key=keyRaw.As<Resource>();
                if(!selected.TryGetValue(key.Get("id").AsString(),out int candidate)||candidate>=bestRank)continue;
                best=new Settings {["component"]=item,["key"]=key};bestRank=candidate;
                if(candidate==0)return best;
            }
        }
        return best??new Settings();
    }
    public void key_selected(Control owner)
    {
        // Finish any active canvas edit before switching to animation preview.
        // Set the canvas flag immediately as well as the workspace flag so an
        // input arriving before the next process frame cannot edit artwork.
        var selected=selected_key(owner);
        if(selected.Count==0)
        {
            if(Session(owner).Get("pixel_mask").AsGodotObject()==null)Item<Control>(owner,"canvas").Call("clear_selection");
            Pending(owner);return;
        }
        finish_pending(owner);owner.Set("playing",false);owner.Set("previewing",true);
        var canvas=Item<Control>(owner,"canvas");
        canvas.Set("previewing",true);
        if(Session(owner).Get("pixel_mask").AsGodotObject()==null)canvas.Call("clear_selection");
        Session(owner).Set("playhead",selected["key"].AsGodotObject().Get("time"));Pending(owner);
    }
    public void edit_key_state(Control owner)
    {
        var session=Session(owner);
        finish_pending(owner);
        if(Session(owner)!=session)return;
        if(session.Get("pending").AsGodotDictionary().Count>0)
        {Status(owner,"Finish the current edit before changing states.");return;}
        var selected=selected_key(owner);
        if(selected.Count>0)
        {
            var item=selected["component"].As<Resource>();
            var key=selected["key"].As<Resource>();
            if(!GodotObject.IsInstanceValid(item)||!GodotObject.IsInstanceValid(key))return;
            string componentId=item.Get("id").AsString(),stateId=key.Get("state_id").AsString();
            if(item.Call("state_for_id",stateId).AsGodotObject()==null)
            {Status(owner,"This key references a missing state.");return;}
            var previous=session.Call("primary").As<Resource>();
            var previousState=Active(owner);
            bool changed=previous!=item||previousState?.Get("id").AsString()!=stateId;
            var chosen=session.Get("selected").AsGodotArray();chosen.Clear();chosen.Add(componentId);
            session.Get("edit_states").AsGodotDictionary()[componentId]=stateId;
            if(changed)
            {
                // Pixel masks belong to the previously edited artwork. Do
                // not silently apply one to a different key's component or
                // state when returning from animation preview.
                session.Set("pixel_mask",default(Variant));
                session.Get("pixel_reference").AsGodotDictionary().Clear();
                Item<Control>(owner,"canvas").Call("clear_selection");
            }
        }
        edit_mode(owner);
        QueuePixelSource(owner);
    }
}
