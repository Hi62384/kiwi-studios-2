using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

public partial class TransformationWorkspaceOperations
{
    internal void clear_pixel_selection(Control owner)
    {
        finish_pending(owner);
        var session=Session(owner);
        if(session.Get("pending").AsGodotDictionary().Count>0)
        {
            Status(owner,"Finish the current edit before clearing the selection.");
            return;
        }
        var reference=session.Get("pixel_reference").AsGodotDictionary();
        if(session.Get("pixel_mask").AsGodotObject()==null&&reference.Count==0)return;
        session.Call("begin_selection");
        session.Set("pixel_mask",default(Variant));
        reference.Clear();
        session.Call("commit","Clear pixel selection");
    }
    public void refresh_tools(Control owner)
    {
        var panel=Item<HBoxContainer>(owner,"tool_context");Clear(panel);var canvas=Item<Control>(owner,"canvas");string tool=canvas.Get("tool").AsString();if(tool is "brush" or "eraser" or "fill" or "shape"){var color=Attach(panel,new ColorPickerButton {Color=canvas.Get("color").AsColor(),CustomMinimumSize=new Vector2(42,28)});color.ColorChanged+=value=>canvas.Set("color",value);var selectedOnly=Attach(panel,new CheckButton {Text="Selection only",ButtonPressed=canvas.Get("paint_selection_only").AsBool(),TooltipText="Limit drawing to selected pixels, including their partial coverage."});selectedOnly.Toggled+=value=>{canvas.Set("paint_selection_only",value);canvas.QueueRedraw();};}if(tool is "brush" or "eraser"){NumberControl(owner,panel,"Size · Shift+wheel",canvas.Get("brush_size").AsDouble(),1,500,1,value=>canvas.Set("brush_size",value),false,false);NumberControl(owner,panel,"Opacity",canvas.Get("brush_opacity").AsDouble(),0,1,.01,value=>canvas.Set("brush_opacity",value),false,false);Choice(panel,new[]{"Normal","Stroke correct"},canvas.Get("stroke_correct").AsBool()?"Stroke correct":"Normal",value=>{canvas.Set("stroke_correct",value=="Stroke correct");owner.Set("_ui_pending",true);});if(canvas.Get("stroke_correct").AsBool())Action(panel,"Correction…",()=>{var popup=Attach(owner,new PopupPanel());var body=Attach(popup,new VBoxContainer{CustomMinimumSize=new Vector2(260,0)});Caption(body,"STROKE CORRECTION");NumberControl(owner,body,"Strength",canvas.Get("correction_strength").AsDouble(),0,1,.01,value=>canvas.Set("correction_strength",value),false,false);NumberControl(owner,body,"Scale",canvas.Get("correction_scale").AsDouble(),.1,16,.1,value=>canvas.Set("correction_scale",value),false,false);popup.PopupHide+=()=>popup.QueueFree();popup.PopupCentered();});}else if(tool=="fill")NumberControl(owner,panel,"Threshold · Shift+wheel",canvas.Get("fill_threshold").AsDouble(),0,1,.01,value=>canvas.Set("fill_threshold",value),false,false);else if(tool=="shape")Choice(panel,new[]{"Rectangle","Ellipse"},owner.Get("shape_kind").AsString().Capitalize(),value=>owner.Set("shape_kind",value.ToLowerInvariant()));else if(tool=="pixel_select"){string current=canvas.Get("pixel_box_select").AsBool()?"Box (Shift: lasso)":canvas.Get("pixel_mode").AsString().Capitalize();Choice(panel,new[]{"Brush","Erase","Fill","Box (Shift: lasso)"},current,value=>{canvas.Set("pixel_mode",value=="Erase"?"erase":value=="Fill"?"fill":"brush");canvas.Set("pixel_box_select",value.StartsWith("Box",StringComparison.Ordinal));owner.Set("_ui_pending",true);});
            if(!canvas.Get("pixel_box_select").AsBool() && canvas.Get("pixel_mode").AsString() is "brush" or "erase")
                NumberControl(owner,panel,"Selection size · Shift+wheel",canvas.Get("brush_size").AsDouble(),1,500,1,value=>canvas.Set("brush_size",value),false,false);
            if(!canvas.Get("pixel_box_select").AsBool() && canvas.Get("pixel_mode").AsString()=="fill")
                NumberControl(owner,panel,"Threshold · Shift+wheel",canvas.Get("fill_threshold").AsDouble(),0,1,.01,value=>canvas.Set("fill_threshold",value),false,false);
            NumberControl(owner,panel,"Selection strength",canvas.Get("selection_alpha").AsDouble(),0,1,.01,value=>canvas.Set("selection_alpha",value),false,false);
            NumberControl(owner,panel,"Edge falloff",canvas.Get("selection_falloff").AsDouble(),0,1,.01,value=>canvas.Set("selection_falloff",value),false,false);
            Action(panel,"Extract selection",()=>owner.Call("extract_selection"),"Move the selected pixels into a new independent component");Action(panel,"Detach at playhead",()=>owner.Call("detach_at_playhead"),"Non-destructive timed split; source drawings stay intact");Action(panel,"Clear",()=>clear_pixel_selection(owner));}else{Action(panel,"Fit",()=>canvas.Call("fit"));Caption(panel,"Drag handles · W draw / V move · P pivot");}
    }
    private void ApplySelectedKeys(Control owner, Action<Resource, Resource> operation)
    {
        using var selection = Session(owner).Get("selected_keys").AsGodotArray();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in selection) selected.Add(id.AsString());
        using var components = Document(owner).Get("components").AsGodotArray();
        foreach (var raw in components)
        {
            var component = raw.As<Resource>();
            if (component.Get("locked").AsBool()) continue;
            using var keys = component.Get("keys").AsGodotArray();
            foreach (var rawKey in keys)
            {
                var key = rawKey.As<Resource>();
                if (selected.Contains(key.Get("id").AsString())) operation(component, key);
            }
        }
    }

    private bool ChangeKeys(Control owner,string title,Action<Resource,Resource> operation)
    {
        var session=Session(owner);
        if(session.Get("pending").AsGodotDictionary().Count>0)
        {
            Status(owner,"Finish the current edit before changing keyframes.");
            return false;
        }
        session.Call("begin");ApplySelectedKeys(owner, operation);var errors=Document(owner).Call("validate").AsStringArray();if(errors.Length>0){session.Call("cancel");Item<Label>(owner,"status").Text=errors[0];return false;}session.Call("commit",title);return true;
    }
    public void refresh_keys(Control owner)
    {
        var panel=Item<HBoxContainer>(owner,"key_fields");Clear(panel);Action(panel,"Events…",()=>owner.Call("events_dialog"));var selection=selected_key(owner);if(selection.Count==0){Caption(panel,"I inserts selected state · Shift-drag empty timeline to box-select · Ctrl+Shift adds · Ctrl+A selects component keys · Drag diamonds to move · Ctrl+D duplicate · Delete removes keys");return;}var key=selection["key"].As<Resource>();var item=selection["component"].As<Resource>();if(item.Get("locked").AsBool()){Caption(panel,"Unlock this component to edit its keyframes.");return;}var times = new Dictionary<string, double>(StringComparer.Ordinal);
        using var selectedKeys = Session(owner).Get("selected_keys").AsGodotArray();
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in selectedKeys) chosen.Add(id.AsString());
        var selectionSession=Session(owner);
        bool CurrentKeys()
        {
            if(Session(owner)!=selectionSession||!GodotObject.IsInstanceValid(key))return false;
            using var now=selectionSession.Get("selected_keys").AsGodotArray();
            if(now.Count!=chosen.Count)return false;
            foreach(var id in now)if(!chosen.Contains(id.AsString()))return false;
            using var current=selected_key(owner);
            return current.Count>0&&current["key"].AsGodotObject()==key;
        }
        double duration = Document(owner).Get("duration").AsDouble();
        double first = duration;
        double last = 0;
        foreach (var raw in Document(owner).Get("components").AsGodotArray())
        {
            var component = raw.As<Resource>();
            if (component.Get("locked").AsBool()) continue;
            using var keys = component.Get("keys").AsGodotArray();
            foreach (var frameRaw in keys)
            {
                var frame = frameRaw.As<Resource>();
                string id = frame.Get("id").AsString();
                if (!chosen.Contains(id)) continue;
                double at = frame.Get("time").AsDouble();
                times[id] = at;
                first = Math.Min(first, at);
                last = Math.Max(last, at);
            }
        }

        double anchor = key.Get("time").AsDouble();
        NumberControl(owner, panel, "Key time (s)", anchor, anchor - first, anchor + (duration - last), .01, value =>
        {
            double delta = Math.Clamp(value - anchor, -first, duration - last);
            ApplySelectedKeys(owner, (_, frame) =>
            {
                if (times.TryGetValue(frame.Get("id").AsString(), out var at))
                    frame.Set("time", Math.Clamp(at + delta, 0, duration));
            });
        },allowed:CurrentKeys);
        var statePicker = Attach(panel, new OptionButton
        {
            ClipText = true,
            FitToLongestItem = false,
            CustomMinimumSize = new Vector2(100, 0)
        });
        using var states = item.Get("states").AsGodotArray();
        string keyStateId = key.Get("state_id").AsString();
        foreach (var entry in states)
        {
            var state = entry.As<Resource>();
            statePicker.AddItem(state.Get("title").AsString());
            int index = statePicker.ItemCount - 1;
            var id = state.Get("id");
            statePicker.SetItemMetadata(index, id);
            if (id.AsString() == keyStateId) statePicker.Select(index);
        }
        statePicker.ItemSelected += index =>
        {
            if(!CurrentKeys())return;
            string name = statePicker.GetItemText((int)index);
            var id = statePicker.GetItemMetadata((int)index);
            var matches=new Dictionary<ulong,Variant>();
            var incompatible=new Dictionary<string,string>(StringComparer.Ordinal);
            using(var all=Document(owner).Get("components").AsGodotArray())
                foreach(var entry in all)
                {
                    var component=entry.As<Resource>();
                    if(!component.Get("locked").AsBool())continue;
                    using var keys=component.Get("keys").AsGodotArray();
                    foreach(var rawKey in keys)
                        if(chosen.Contains(rawKey.AsGodotObject().Get("id").AsString()))
                        {incompatible[component.Get("id").AsString()]=component.Get("title").AsString()+" (locked)";break;}
                }
            ApplySelectedKeys(owner,(component,_)=>
            {
                if(component==item)return;
                ulong componentId=component.GetInstanceId();
                if(matches.ContainsKey(componentId)||incompatible.ContainsKey(component.Get("id").AsString()))return;
                using var candidates=component.Get("states").AsGodotArray();
                Variant found=default;int count=0;
                foreach(var entry in candidates)
                {
                    var state=entry.As<Resource>();
                    if(state.Get("title").AsString()!=name)continue;
                    found=state.Get("id");count++;
                }
                if(count==1)matches[componentId]=found;
                else incompatible[component.Get("id").AsString()]=component.Get("title").AsString();
            });
            if(incompatible.Count>0)
            {
                Item<Label>(owner,"status").Text=$"Each selected component must be unlocked and have exactly one state named ‘{name}’. Check: {string.Join(", ",incompatible.Values)}. No keyframes were changed.";
                for(int option=0;option<statePicker.ItemCount;option++)
                    if(statePicker.GetItemMetadata(option).AsString()==keyStateId){statePicker.Select(option);break;}
                return;
            }
            ChangeKeys(owner, "Key state", (component, frame) =>
            {
                if (component == item)
                {
                    frame.Set("state_id", id);
                    return;
                }
                frame.Set("state_id",matches[component.GetInstanceId()]);
            });
        };
        var modes=new[]{"Auto Morph","Shape Morph","Guided Morph","Grow / Reveal","Step","Crossfade"};
        string mode=key.Get("mode").AsString();
        string display=System.Array.IndexOf(modes,mode)>=0?mode:mode=="Reveal"?"Grow / Reveal":"Auto Morph";
        Choice(panel,modes,display,value=>{if(CurrentKeys())ChangeKeys(owner,"Transition mode",(component,frame)=>frame.Set("mode",value));});
        Action(panel,"Curve…",()=>{if(CurrentKeys())owner.Call("curve_dialog");});
        Action(panel,"Match points…",()=>{if(CurrentKeys())owner.Call("match_dialog");});
        Action(panel,"Key / Morph…",()=>{if(CurrentKeys())owner.Call("morph_options");},"Edit key transform overrides and its outgoing morph");
        NumberControl(owner,panel,"Extra turns",key.Get("turns").AsDouble(),-20,20,1,value=>ApplySelectedKeys(owner,(_,frame)=>frame.Set("turns",(long)Math.Round(value,MidpointRounding.AwayFromZero))),allowed:CurrentKeys);
        Action(panel,"Reveal path",()=>{if(!CurrentKeys())return;edit_key_state(owner);owner.Call("set_tool","reveal_path");},"Click to add, Shift-click a segment to insert, drag to move, or right-click to remove a point.");
        Action(panel,"Remove last point",()=>{if(CurrentKeys())ChangeKeys(owner,"Remove reveal path point",(component,frame)=>{var path=frame.Get("reveal_path").AsVector2Array();if(path.Length>0)frame.Set("reveal_path",path[..^1]);});});
        Action(panel,"Clear path",()=>{if(CurrentKeys())ChangeKeys(owner,"Clear reveal path",(component,frame)=>frame.Set("reveal_path",System.Array.Empty<Vector2>()));});
        NumberControl(owner,panel,"Reveal width",key.Get("reveal_width").AsDouble(),.01,2,.01,value=>ApplySelectedKeys(owner,(_,frame)=>frame.Set("reveal_width",value)),allowed:CurrentKeys);
        Action(panel,"⌫",()=>{if(CurrentKeys())Session(owner).Call("delete_keys");},"Delete selected keyframes");
    }
}
