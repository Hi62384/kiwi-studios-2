using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationTimelineOperations : RefCounted
{
    private const float Row=26;
    private static RefCounted? Session(Control owner)=>owner.Get("session").As<RefCounted>();
    private static Resource Document(Control owner)=>Session(owner)!.Get("document").As<Resource>();
    private static GArray Components(Control owner)=>Document(owner).Get("components").AsGodotArray();
    private static bool Contains(GArray values,string id){foreach(var value in values)if(value.AsString()==id)return true;return false;}
    private static int MaxVertical(Control owner,int componentCount)
    {
        // Keep the last track fully visible without scrolling an otherwise
        // empty timeline past the bottom when the panel is resized.
        int visibleRows=Math.Max(1,(int)Math.Floor(Math.Max(0,owner.Size.Y-28)/Row));
        return Math.Max(0,componentCount-visibleRows);
    }
    private static void ClampVertical(Control owner,int componentCount)
    {
        int current=owner.Get("vertical").AsInt32();
        int bounded=Math.Clamp(current,0,MaxVertical(owner,componentCount));
        if(current!=bounded)owner.Set("vertical",bounded);
    }
    private static void ClampHorizontal(Control owner,double duration)
    {
        double scale=owner.Get("pixels_per_second").AsDouble();
        double width=owner.Size.X-owner.Get("label_width").AsDouble();
        if(!double.IsFinite(scale)||scale<=0||!double.IsFinite(duration)||duration<0||width<=0)return;
        double current=owner.Get("offset").AsDouble();
        double bounded=Math.Clamp(double.IsFinite(current)?current:0,0,Math.Max(0,duration*scale-width));
        if(current!=bounded)owner.Set("offset",bounded);
    }
    public void ready(Control owner){owner.CustomMinimumSize=new Vector2(300,115);owner.FocusMode=Control.FocusModeEnum.All;owner.MouseFilter=Control.MouseFilterEnum.Stop;owner.ClipContents=true;owner.TooltipText="A dark dot on a key indicates per-key transform overrides.";}
    public double x(Control owner,double time)=>owner.Get("label_width").AsDouble()+time*owner.Get("pixels_per_second").AsDouble()-owner.Get("offset").AsDouble();
    public double time_at(Control owner,double value)=>Math.Clamp((value-owner.Get("label_width").AsDouble()+owner.Get("offset").AsDouble())/owner.Get("pixels_per_second").AsDouble(),0,Document(owner).Get("duration").AsDouble());
    public double row_y(Control owner,int index)=>28+(Components(owner).Count-1-index-owner.Get("vertical").AsInt32())*Row;
    public Settings hit(Control owner,Vector2 point)
    {
        if(point.X<owner.Get("label_width").AsSingle()||point.Y<28||point.Y>=owner.Size.Y)return new Settings();
        var components=Components(owner);
        // A key's hit radius is smaller than half a row, so only the row
        // under the pointer can contain the hit. Avoid walking every component
        // and every off-screen key on each timeline click.
        int rowIndex=(int)((point.Y-28)/Row);
        int index=components.Count-1-owner.Get("vertical").AsInt32()-rowIndex;
        if(index<0||index>=components.Count)return new Settings();
        var item=components[index].As<Resource>();
        float center=28+rowIndex*Row+Row*.5f;
        Resource? closest=null;
        float closestDistance=9;
        foreach(var raw in item.Get("keys").AsGodotArray())
        {
            var key=raw.As<Resource>();
            float distance=new Vector2((float)x(owner,key.Get("time").AsDouble()),center).DistanceTo(point);
            if(distance<closestDistance){closest=key;closestDistance=distance;}
        }
        return closest==null?new Settings():new Settings {["component"]=item,["key"]=closest};
    }
    public void draw(Control owner)
    {
        owner.DrawRect(new Rect2(Vector2.Zero,owner.Size),new Color("101c27"));var session=Session(owner);if(session==null)return;ClampVertical(owner,Components(owner).Count);var font=ThemeDB.FallbackFont;double scale=owner.Get("pixels_per_second").AsDouble(),tick=scale>200?.25:scale>60?1:2;float labelWidth=owner.Get("label_width").AsSingle();double duration=Document(owner).Get("duration").AsDouble();ClampHorizontal(owner,duration);double offset=owner.Get("offset").AsDouble();int firstTick=(int)Math.Max(0,Math.Floor(offset/scale/tick));int lastTick=(int)Math.Min(Math.Ceiling(duration/tick),Math.Ceiling((offset+Math.Max(0,owner.Size.X-labelWidth))/scale/tick));for(int index=firstTick;index<=lastTick;index++){float px=(float)x(owner,index*tick);if(px<labelWidth||px>owner.Size.X)continue;owner.DrawLine(new Vector2(px,0),new Vector2(px,owner.Size.Y),new Color(1,1,1,.07f));owner.DrawString(font,new Vector2(px+4,18),(index*tick).ToString("0.##",System.Globalization.CultureInfo.InvariantCulture)+"s",HorizontalAlignment.Left,-1,11,new Color("a5bfca"));}
        var selectedComponents=new HashSet<string>(StringComparer.Ordinal);foreach(var value in session.Get("selected").AsGodotArray())selectedComponents.Add(value.AsString());
        var selectedKeys=new HashSet<string>(StringComparer.Ordinal);foreach(var value in session.Get("selected_keys").AsGodotArray())selectedKeys.Add(value.AsString());
        var components=Components(owner);
        // The track list can be much larger than the visible viewport. Draw
        // only rows intersecting it, including a partially visible final row.
        int lastVisible=Math.Min(components.Count-1,components.Count-1-owner.Get("vertical").AsInt32());
        int rowsVisible=Math.Max(0,(int)Math.Ceiling(Math.Max(0,owner.Size.Y-28)/Row));
        int firstVisible=Math.Max(0,lastVisible-rowsVisible+1);
        for(int index=firstVisible;index<=lastVisible;index++){var item=components[index].As<Resource>();float y=(float)row_y(owner,index);if(y<28||y>=owner.Size.Y)continue;owner.DrawRect(new Rect2(0,y,labelWidth,Row),new Color(selectedComponents.Contains(item.Get("id").AsString())?"254b48":"1a2b38"));owner.DrawString(font,new Vector2(8,y+18),item.Get("title").AsString(),HorizontalAlignment.Left,labelWidth-16,12,new Color("d6ebe8"));owner.DrawLine(new Vector2(labelWidth,y+Row),new Vector2(owner.Size.X,y+Row),new Color(1,1,1,.08f));foreach(var raw in item.Get("keys").AsGodotArray()){var key=raw.As<Resource>();var point=new Vector2((float)x(owner,key.Get("time").AsDouble()),y+Row*.5f);if(point.X<labelWidth||point.X>owner.Size.X)continue;var color=new Color(selectedKeys.Contains(key.Get("id").AsString())?"ffce7a":"73dfc4");owner.DrawColoredPolygon(new[]{point+new Vector2(0,-6),point+new Vector2(6,0),point+new Vector2(0,6),point+new Vector2(-6,0)},color);if(key.Get("transform_overrides").AsGodotDictionary().Count>0)owner.DrawCircle(point,2,new Color("18323a"));var state=item.Call("state_for_id",key.Get("state_id")).As<Resource>();if(state!=null)owner.DrawString(font,point+new Vector2(10,4),state.Get("title").AsString(),HorizontalAlignment.Left,95,10,new Color("b7c8d2"));}}
        if(owner.Get("drag").AsString()=="box")
        {
            var start=owner.Get("start").AsVector2();var end=owner.Get("box_end").AsVector2();
            var box=new Rect2(start,end-start).Abs().Intersection(new Rect2(labelWidth,28,Math.Max(0,owner.Size.X-labelWidth),Math.Max(0,owner.Size.Y-28)));
            if(box.HasArea()){owner.DrawRect(box,new Color(.35f,.86f,.76f,.15f));owner.DrawRect(box,new Color("79dfc5"),false,1);}
        }
        owner.DrawRect(new Rect2(0,0,labelWidth,27),new Color("1b2f3d"));owner.DrawString(font,new Vector2(9,18),"COMPONENT / STATES",HorizontalAlignment.Left,-1,11,new Color("79dac2"));float head=(float)x(owner,session.Get("playhead").AsDouble());if(head>=labelWidth&&head<=owner.Size.X)owner.DrawLine(new Vector2(head,0),new Vector2(head,owner.Size.Y),new Color("ffd18b"),1.5f);
    }
    public void input(Control owner,InputEvent input)
    {
        var session=Session(owner);if(session==null)return;var components=Components(owner);ClampVertical(owner,components.Count);double scale=owner.Get("pixels_per_second").AsDouble(),duration=Document(owner).Get("duration").AsDouble(),labelWidth=owner.Get("label_width").AsDouble();ClampHorizontal(owner,duration);string drag=owner.Get("drag").AsString();var original=owner.Get("original").AsGodotDictionary();
        if(drag=="keys"&&owner is KiwiTransformationTimeline timeline&&timeline.key_gesture_started&&!timeline.OwnsKeyGesture(session))
        {
            timeline.key_gesture_started=false;timeline.key_gesture_token="";timeline.drag="";original.Clear();
            owner.EmitSignal("gesture_finished");owner.QueueRedraw();owner.AcceptEvent();return;
        }
        if(input is InputEventMouseButton mouse)
        {
            if(mouse.Pressed&&mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown){int delta=mouse.ButtonIndex==MouseButton.WheelUp?-1:1;if(mouse.CtrlPressed){double nextScale=Math.Clamp(scale*(delta<0?1.15:1/1.15),25,600);double anchor=Math.Max(0,mouse.Position.X-labelWidth);double anchorTime=(owner.Get("offset").AsDouble()+anchor)/scale;owner.Set("pixels_per_second",nextScale);owner.Set("offset",Math.Clamp(anchorTime*nextScale-anchor,0,Math.Max(0,duration*nextScale-owner.Size.X+labelWidth)));}else if(mouse.ShiftPressed)owner.Set("offset",Math.Clamp(owner.Get("offset").AsDouble()+delta*60,0,Math.Max(0,duration*scale-owner.Size.X+labelWidth)));else owner.Set("vertical",Math.Clamp(owner.Get("vertical").AsInt32()+delta,0,MaxVertical(owner,components.Count)));owner.QueueRedraw();owner.AcceptEvent();return;}if(mouse.ButtonIndex!=MouseButton.Left)return;owner.GrabFocus();if(mouse.Pressed){var found=hit(owner,mouse.Position);if(found.Count>0){var key=found["key"].As<Resource>();var item=found["component"].As<Resource>();string id=key.Get("id").AsString();var chosen=session.Get("selected_keys").AsGodotArray();if(!mouse.CtrlPressed&&!mouse.ShiftPressed&&!Contains(chosen,id))chosen.Clear();if((mouse.CtrlPressed||mouse.ShiftPressed)&&Contains(chosen,id)){for(int index=chosen.Count-1;index>=0;index--)if(chosen[index].AsString()==id)chosen.RemoveAt(index);}else if(!Contains(chosen,id))chosen.Add(id);if(Contains(chosen,id)){for(int selectedIndex=chosen.Count-1;selectedIndex>=0;selectedIndex--)if(chosen[selectedIndex].AsString()==id)chosen.RemoveAt(selectedIndex);chosen.Insert(0,id);}SyncSelectedComponents(session,components,chosen,item);owner.EmitSignal("selection_changed");owner.Set("drag","keys");owner.Set("start",mouse.Position);original=new Settings();owner.Set("original",original);foreach(var raw in components){var component=raw.As<Resource>();foreach(var frameRaw in component.Get("keys").AsGodotArray()){var frame=frameRaw.As<Resource>();if(Contains(chosen,id)&&Contains(chosen,frame.Get("id").AsString())&&!component.Get("locked").AsBool())original[frame.Get("id")]=frame.Get("time");}}owner.Set("key_gesture_started",false);}else if(mouse.Position.X<labelWidth){if(mouse.Position.Y<28){owner.AcceptEvent();return;}int index=components.Count-1-owner.Get("vertical").AsInt32()-(int)((mouse.Position.Y-28)/Row);if(index>=0&&index<components.Count){session.Get("selected_keys").AsGodotArray().Clear();session.Call("select",components[index].AsGodotObject().Get("id"),false);owner.EmitSignal("selection_changed");}}else if(mouse.ShiftPressed&&mouse.Position.Y>=28){owner.Set("drag","box");owner.Set("start",mouse.Position);owner.Set("box_end",mouse.Position);owner.Set("box_additive",mouse.CtrlPressed);}else{owner.Set("drag","seek");owner.EmitSignal("seek",time_at(owner,mouse.Position.X));}}
            else
            {
                if (drag == "box")
                {
                    SelectKeysInBox(owner,session,components,owner.Get("start").AsVector2(),mouse.Position,
                        owner.Get("box_additive").AsBool());
                    owner.EmitSignal("selection_updated");
                }
                if (drag == "keys" && original.Count > 0 && owner.Get("key_gesture_started").AsBool())
                {
                    if (!KeyTimesChanged(components, original))
                    {
                        session.Call("cancel");
                    }
                    else
                    {
                        string[] errors=Document(owner).Call("validate").AsStringArray();
                        if(errors.Length>0)
                        {
                            session.Set("message", "Key move canceled: "+errors[0]);
                            session.Call("cancel");
                        }
                        else session.Call("commit", "Move state keys");
                    }
                }
                owner.Set("drag", "");
                owner.Set("key_gesture_started", false);
                owner.Set("key_gesture_token", "");
                original.Clear();
                owner.EmitSignal("gesture_finished");
            }
            owner.QueueRedraw();
            owner.AcceptEvent();
        }
        else if(input is InputEventMouseMotion motion)
        {
            if(drag=="seek")owner.EmitSignal("seek",time_at(owner,motion.Position.X));
            else if(drag=="box")owner.Set("box_end",motion.Position);
            else if(drag=="keys"&&original.Count>0)
            {
                double delta=(motion.Position.X-owner.Get("start").AsVector2().X)/scale;
                if(!motion.CtrlPressed)delta=Mathf.Snapped(delta,1.0/30);
                double lo=double.NegativeInfinity,hi=double.PositiveInfinity;
                foreach(var value in original.Values){double at=value.AsDouble();lo=Math.Max(lo,-at);hi=Math.Min(hi,duration-at);}
                delta=Math.Clamp(delta,lo,hi);
                // Do not place keys on top of one another, even temporarily.
                // Retain the last valid preview instead of canceling the
                // entire drag on release. Moving past a key remains possible.
                if(KeyDeltaValid(components,original,delta))
                {
                    if(Math.Abs(delta)>.0000005&&!owner.Get("key_gesture_started").AsBool())
                    {
                        if(session.Get("pending").AsGodotDictionary().Count>0)
                        {
                            session.Set("message","Finish the current edit before moving keys.");
                            owner.EmitSignal("notice", "Finish the current edit before moving keys.");
                            original.Clear();owner.Set("drag","");
                            owner.EmitSignal("gesture_finished");
                            owner.QueueRedraw();owner.AcceptEvent();return;
                        }
                        session.Call("begin");
                        string token=Guid.NewGuid().ToString("N");
                        session.Get("pending").AsGodotDictionary()["timeline_transaction_id"]=token;
                        owner.Set("key_gesture_token",token);owner.Set("key_gesture_started",true);
                    }
                    if(owner.Get("key_gesture_started").AsBool())
                    {
                        foreach(var raw in components)foreach(var keyRaw in raw.AsGodotObject().Get("keys").AsGodotArray())
                        {var key=keyRaw.As<Resource>();if(original.TryGetValue(key.Get("id"),out var at))key.Set("time",at.AsDouble()+delta);}
                        owner.EmitSignal("gesture_changed");
                    }
                }
            }
            owner.QueueRedraw();owner.AcceptEvent();
        }
        else if(input is InputEventKey key&&key.Pressed&&!key.Echo){if(key.Keycode==Key.Escape&&drag.Length>0){if(drag=="keys"&&owner.Get("key_gesture_started").AsBool())session.Call("cancel");owner.Set("key_gesture_started",false);owner.Set("key_gesture_token","");original.Clear();owner.Set("drag","");owner.EmitSignal("gesture_finished");}else if(drag.Length>0){owner.AcceptEvent();return;}else if(key.Keycode is Key.Delete or Key.Backspace){session.Call("delete_keys");owner.EmitSignal("selection_changed");}else if(key.CtrlPressed&&key.Keycode==Key.A){SelectComponentKeys(session,components);owner.EmitSignal("selection_updated");}else if(key.CtrlPressed&&key.Keycode==Key.D){session.Call("duplicate_keys");owner.EmitSignal("selection_changed");}else return;owner.QueueRedraw();owner.AcceptEvent();}
    }
    private static bool KeyDeltaValid(GArray components,Settings original,double delta)
    {
        foreach(var raw in components)
        {
            using var keys=raw.AsGodotObject().Get("keys").AsGodotArray();
            bool affected=false;
            foreach(var rawKey in keys)
                if(original.ContainsKey(rawKey.AsGodotObject().Get("id"))){affected=true;break;}
            if(!affected)continue;
            var buckets=new HashSet<double>();
            foreach(var rawKey in keys)
            {
                var key=rawKey.AsGodotObject();
                double time=original.TryGetValue(key.Get("id"),out var at)?at.AsDouble()+delta:key.Get("time").AsDouble();
                if(!double.IsFinite(time)||!buckets.Add(Mathf.Snapped(time,.000001)))return false;
            }
        }
        return true;
    }
    private static void SyncSelectedComponents(RefCounted session, GArray components, GArray keys, Resource fallback)
    {
        string previous=TransformationSessionOperations.PrimarySelection(session);
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var raw in components)
        {
            var component = raw.As<Resource>();
            string componentId = component.Get("id").AsString();
            foreach (var rawKey in component.Get("keys").AsGodotArray())
                owners[rawKey.AsGodotObject().Get("id").AsString()] = componentId;
        }
        var selected = session.Get("selected").AsGodotArray();
        selected.Clear();
        var added = new HashSet<string>(StringComparer.Ordinal);
        // The key list stores its active key first, while component selection
        // uses its last entry as the primary component. Walk backwards so
        // state editing and the inspector target the clicked key's owner.
        for (int index = keys.Count - 1; index >= 0; index--)
            if (owners.TryGetValue(keys[index].AsString(), out string? componentId))
            {
                if (!added.Add(componentId)) selected.Remove(componentId);
                selected.Add(componentId);
            }
        if (selected.Count == 0) selected.Add(fallback.Get("id"));
        TransformationSessionOperations.ClearMaskOnPrimaryChange(session,previous);
    }
    private static void SelectComponentKeys(RefCounted session,GArray components)
    {
        var selected=session.Get("selected").AsGodotArray();
        var keys=session.Get("selected_keys").AsGodotArray();
        string primary=selected.Count>0?selected[selected.Count-1].AsString():"";
        keys.Clear();
        // Preserve the active component as the source of the primary key,
        // regardless of the component's position in the track list.
        for(int pass=0;pass<2;pass++)foreach(var raw in components)
        {
            var component=raw.As<Resource>();
            string id=component.Get("id").AsString();
            if(selected.Count>0&&!Contains(selected,id))continue;
            if((pass==0)!=(id==primary))continue;
            foreach(var rawKey in component.Get("keys").AsGodotArray())keys.Add(rawKey.AsGodotObject().Get("id"));
        }
        if(keys.Count>0&&components.Count>0)SyncSelectedComponents(session,components,keys,components[0].As<Resource>());
    }
    private void SelectKeysInBox(Control owner,RefCounted session,GArray components,Vector2 start,Vector2 end,bool additive)
    {
        float labelWidth=owner.Get("label_width").AsSingle();
        var bounds=new Rect2(start,end-start).Abs().Intersection(new Rect2(labelWidth,28,
            Math.Max(0,owner.Size.X-labelWidth),Math.Max(0,owner.Size.Y-28)));
        var keys=session.Get("selected_keys").AsGodotArray();
        var selected=session.Get("selected").AsGodotArray();
        bool resetComponents=!additive;
        if(!additive)keys.Clear();
        if(!bounds.HasArea())return;
        for(int index=0;index<components.Count;index++)
        {
            var component=components[index].As<Resource>();float row=(float)row_y(owner,index);
            if(row<28||row>=owner.Size.Y)continue;
            foreach(var raw in component.Get("keys").AsGodotArray())
            {
                var key=raw.As<Resource>();var position=new Vector2((float)x(owner,key.Get("time").AsDouble()),row+Row*.5f);
                if(position.X<labelWidth||position.X>owner.Size.X||!bounds.HasPoint(position))continue;
                string keyId=key.Get("id").AsString(),componentId=component.Get("id").AsString();
                if(resetComponents){selected.Clear();resetComponents=false;}
                if(!Contains(keys,keyId))keys.Add(keyId);
                if(!Contains(selected,componentId))selected.Add(componentId);
            }
        }
        if (keys.Count > 0 && components.Count > 0)
            SyncSelectedComponents(session, components, keys, components[0].As<Resource>());
    }
    internal static bool KeyTimesChanged(Godot.Collections.Array components, Settings original)
    {
        foreach (var raw in components)
        {
            using var keys = raw.AsGodotObject().Get("keys").AsGodotArray();
            foreach (var value in keys)
            {
                var key = value.AsGodotObject();
                // Any representable change matters. Validation permits keys
                // in adjacent microsecond buckets, and a fixed tolerance here
                // silently canceled precisely those fine-grained moves.
                if (original.TryGetValue(key.Get("id"), out var at)
                    && at.AsDouble() != key.Get("time").AsDouble())
                    return true;
            }
        }
        return false;
    }
}
