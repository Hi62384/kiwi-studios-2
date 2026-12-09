using Godot;
using System;
using System.Collections.Generic;

public partial class TransformationWorkspaceOperations
{
    private readonly record struct SelectedTransition(
        string ComponentId, string StartKeyId, string EndKeyId, double StartTime, double LimitTime, bool HasFollowingKey);

    private List<SelectedTransition> SelectedTransitions(Control owner)
    {
        var selected = new HashSet<string>(StringComparer.Ordinal);
        using var selectedKeys = Session(owner).Get("selected_keys").AsGodotArray();
        foreach (var value in selectedKeys) selected.Add(value.AsString());

        var result = new List<SelectedTransition>();
        double documentDuration = Document(owner).Get("duration").AsDouble();
        using var components = Document(owner).Get("components").AsGodotArray();
        foreach (var raw in components)
        {
            var component = raw.As<Resource>();
            if (component.Get("locked").AsBool()) continue;
            using var keys = component.Call("sorted_keys").AsGodotArray();
            for (int index = 0; index + 1 < keys.Count; index++)
            {
                var start = keys[index].As<Resource>();
                if (!selected.Contains(start.Get("id").AsString())) continue;
                var end = keys[index + 1].As<Resource>();
                bool hasFollowingKey=index+2<keys.Count;
                double limitTime = hasFollowingKey
                    ? keys[index + 2].AsGodotObject().Get("time").AsDouble()
                    : documentDuration;
                result.Add(new SelectedTransition(
                    component.Get("id").AsString(), start.Get("id").AsString(), end.Get("id").AsString(),
                    start.Get("time").AsDouble(), limitTime, hasFollowingKey));
            }
        }
        result.Sort((a, b) => a.ComponentId == b.ComponentId
            ? a.StartTime.CompareTo(b.StartTime)
            : StringComparer.Ordinal.Compare(a.ComponentId, b.ComponentId));
        return result;
    }

    private static double MaxSelectedTransitionDuration(List<SelectedTransition> transitions, double documentDuration)
    {
        double maximum = documentDuration;
        for (int index = 0; index < transitions.Count;)
        {
            int end = index + 1;
            while (end < transitions.Count &&
                transitions[end].ComponentId == transitions[end - 1].ComponentId &&
                transitions[end].StartKeyId == transitions[end - 1].EndKeyId)
                end++;
            var first = transitions[index];
            var last = transitions[end - 1];
            // A selected run of adjacent keys moves as one chain. Bound the
            // shared duration by the next untouched key (or document end),
            // so the edit cannot reorder keys and silently change transitions.
            // A key at the next untouched key's exact time is invalid. Leave
            // enough room for the document's microsecond time quantization;
            // the end of the document itself remains a valid endpoint.
            double room = Math.Max(0, last.LimitTime - first.StartTime - (last.HasFollowingKey ? .0000011 : 0));
            maximum = Math.Min(maximum, room / (end - index));
            index = end;
        }
        return Math.Max(0, maximum);
    }

    private void SetSelectedTransitionDuration(Control owner, List<SelectedTransition> transitions, double duration)
    {
        var desiredTimes = new Dictionary<(string Component, string Key), double>();
        foreach (var transition in transitions)
        {
            var start = (transition.ComponentId, transition.StartKeyId);
            double startTime = desiredTimes.TryGetValue(start, out double changedStart)
                ? changedStart
                : transition.StartTime;
            desiredTimes[(transition.ComponentId, transition.EndKeyId)] = startTime + duration;
        }

        foreach (var pair in desiredTimes)
        {
            var component = Document(owner).Call("component", pair.Key.Component).As<Resource>();
            if (component == null) continue;
            var key = component.Call("key_for_id", pair.Key.Key).As<Resource>();
            if (key != null) key.Set("time", pair.Value);
        }
    }

    public void morph_options(Control owner)
    {
        finish_pending(owner);
        if(Session(owner).Get("pending").AsGodotDictionary().Count>0)
        {
            Status(owner,"Finish the current edit before changing morph options.");
            return;
        }
        var selected = selected_key(owner);
        if (selected.Count == 0 || selected["component"].AsGodotObject().Get("locked").AsBool()) return;
        var component = selected["component"].As<Resource>();
        var frame = selected["key"].As<Resource>();
        var transitions = SelectedTransitions(owner);
        var sourceSession = Session(owner);
        bool CurrentSession()=>GodotObject.IsInstanceValid(owner)&&GodotObject.IsInstanceValid(sourceSession)&&Session(owner)==sourceSession;
        void OptionChange(Control target,string title,Action<Resource,Resource> change)
        {if(CurrentSession())ChangeKeys(target,title,change);}
        void OptionApply(Control target,Action<Resource,Resource> change)
        {if(CurrentSession())ApplySelectedKeys(target,change);}
        Godot.Range OptionNumber(Control target,Node parent,string caption,double value,double min,double max,double step,Action<double> setter)
            =>NumberControl(target,parent,caption,value,min,max,step,setter,false,true,CurrentSession);

        var popup = new PopupPanel { Name = "MorphOptions" };
        style_popup(popup);
        owner.AddChild(popup);
        var outer = Attach(popup, new VBoxContainer());
        var scroll = Attach(outer, new ScrollContainer
        {
            CustomMinimumSize = new Vector2(480, 260),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        });
        var panel = Attach(scroll, new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        Caption(panel, "MORPH SETTINGS · outgoing transition");

        if (transitions.Count > 0)
        {
            var primaryTransition = transitions.Find(transition =>
                transition.ComponentId == component.Get("id").AsString() &&
                transition.StartKeyId == frame.Get("id").AsString());
            if (primaryTransition == default) primaryTransition = transitions[0];
            double initialDuration = .1;
            var primaryComponent = Document(owner).Call("component", primaryTransition.ComponentId).As<Resource>();
            var primaryStart = primaryComponent?.Call("key_for_id", primaryTransition.StartKeyId).As<Resource>();
            var primaryEnd = primaryComponent?.Call("key_for_id", primaryTransition.EndKeyId).As<Resource>();
            if (primaryStart != null && primaryEnd != null)
                initialDuration = Math.Max(.000001, primaryEnd.Get("time").AsDouble() - primaryStart.Get("time").AsDouble());
            double maximumDuration=MaxSelectedTransitionDuration(transitions, Document(owner).Get("duration").AsDouble());
            if(maximumDuration>=.000001)
                OptionNumber(owner, panel, "Transition duration (s) · selected keys", Math.Min(initialDuration,maximumDuration),
                    .000001, maximumDuration, .001, value => SetSelectedTransitionDuration(owner, transitions, value));
            else Caption(panel,"Not enough room to retime the selected transitions.");
        }

        Caption(panel,"KEYFRAME TRANSFORM · overrides this use of the state");
        Variant StateValue(Resource item,Resource key,string field)
        {
            var state=item.Call("state_for_id",key.Get("state_id")).As<Resource>();
            if(state==null)return field=="opacity"?Variant.From(1.0):field=="rotation"?Variant.From(0.0):Variant.From(field=="pivot"?new Vector2(.5f,.5f):Vector2.One);
            if(field=="pivot")return state.Get("pivot");
            var art=state.Get("artwork").AsGodotObject();
            return art!=null?art.Get(field):default;
        }
        foreach(string field in new[]{"position","dimensions","rotation","opacity","pivot"})
        {
            string property=field;
            var values=frame.Get("transform_overrides").AsGodotDictionary();
            var initial=values.TryGetValue(property,out var overridden)?overridden:StateValue(component,frame,property);
            var enabled=Attach(panel,new CheckButton {Text="Override "+property.Capitalize(),ButtonPressed=values.ContainsKey(property)});
            var controls=Attach(panel,new HBoxContainer {Visible=enabled.ButtonPressed});
            var inputs=new List<Godot.Range>();
            enabled.Toggled+=value=>
            {
                if(!CurrentSession())return;
                OptionChange(owner,"Keyframe "+property+" override",(item,key)=>
                {
                    var overrides=key.Get("transform_overrides").AsGodotDictionary();
                    if(value&&!overrides.ContainsKey(property))overrides[property]=StateValue(item,key,property);
                    else if(!value)overrides.Remove(property);
                });
                var currentSelection=selected_key(owner);
                if(currentSelection.Count>0)
                {
                    var currentItem=currentSelection["component"].As<Resource>();
                    var currentKey=currentSelection["key"].As<Resource>();
                    var currentOverrides=currentKey.Get("transform_overrides").AsGodotDictionary();
                    bool active=currentOverrides.ContainsKey(property);
                    enabled.SetPressedNoSignal(active);controls.Visible=active;
                    var actual=active?currentOverrides[property]:StateValue(currentItem,currentKey,property);
                    if(property is "position" or "dimensions" or "pivot")
                    {
                        var vector=actual.AsVector2();for(int index=0;index<inputs.Count&&index<2;index++)inputs[index].SetValueNoSignal(vector[index]);
                    }
                    else if(inputs.Count>0)inputs[0].SetValueNoSignal(property=="rotation"?Mathf.RadToDeg(actual.AsDouble()):actual.AsDouble());
                }
                owner.Set("_render_pending",true);
            };
            if(property is "position" or "dimensions" or "pivot")
            {
                var vector=initial.AsVector2();
                for(int axis=0;axis<2;axis++)
                {
                    int index=axis;
                    double min=property=="dimensions"?.001:property=="pivot"?0:-100000;
                    double max=property=="pivot"?1:100000;
                    inputs.Add(OptionNumber(owner,controls,new[]{"X","Y"}[axis],vector[axis],min,max,.01,value=>
                        OptionApply(owner,(item,key)=>
                        {
                            var overrides=key.Get("transform_overrides").AsGodotDictionary();
                            var current=overrides.TryGetValue(property,out var stored)?stored.AsVector2():StateValue(item,key,property).AsVector2();
                            current[index]=(float)value;overrides[property]=current;
                        })));
                }
            }
            else
            {
                bool rotation=property=="rotation";
                inputs.Add(OptionNumber(owner,controls,rotation?"Degrees":"Opacity",rotation?Mathf.RadToDeg(initial.AsDouble()):initial.AsDouble(),
                    rotation?-36000:0,rotation?36000:1,rotation?.1:.01,value=>
                        OptionApply(owner,(_,key)=>key.Get("transform_overrides").AsGodotDictionary()[property]=rotation?Mathf.DegToRad(value):value)));
            }
        }
        Action(panel,"Capture state transform on selected keys",()=>
        {
            if(!CurrentSession())return;
            OptionChange(owner,"Capture keyframe transforms",(item,key)=>
            {
                var overrides=key.Get("transform_overrides").AsGodotDictionary();
                foreach(string field in new[]{"position","dimensions","rotation","opacity","pivot"})
                    overrides[field]=StateValue(item,key,field);
            });
            owner.Set("_render_pending",true);
            popup.Hide();owner.CallDeferred("morph_options");
        },"Copy each referenced state transform into its key without duplicating the artwork.");
        Action(panel,"Clear selected key overrides",()=>
        {
            if(!CurrentSession())return;
            bool hasOverrides=false;
            OptionApply(owner,(_,key)=>hasOverrides|=key.Get("transform_overrides").AsGodotDictionary().Count>0);
            if(!hasOverrides)return;
            OptionChange(owner,"Clear keyframe transform overrides",(_,key)=>key.Get("transform_overrides").AsGodotDictionary().Clear());
            owner.Set("_render_pending",true);
            popup.Hide();owner.CallDeferred("morph_options");
        },"Restore the reusable state transforms for selected keys.");

        Caption(panel, "GROWTH / REVEAL OPTIONS");
        Choice(panel, new[] { "Point", "Path", "Directional", "Shape expansion" }, frame.Get("reveal_mode").AsString(), value =>
            OptionChange(owner, "Growth method", (item, key) =>
            {
                key.Set("reveal_mode", value);
                if (key.Get("mode").AsString() == "Reveal") key.Set("mode", "Grow / Reveal");
            }));
        var origin = Attach(panel, new CheckButton
        {
            Text = "Custom morph origin (otherwise use state pivot)",
            ButtonPressed = frame.Get("origin_enabled").AsBool()
        });
        origin.Toggled += value => OptionChange(owner, "Morph origin", (item, key) => key.Set("origin_enabled", value));
        var row = Attach(panel, new HBoxContainer());
        for (int axis = 0; axis < 2; axis++)
        {
            int componentIndex = axis;
            OptionNumber(owner, row, "Origin " + new[] { "X", "Y" }[axis], frame.Get("morph_origin").AsVector2()[axis], 0, 1, .01,
                value => OptionApply(owner, (_, current) =>
                {
                    var point = current.Get("morph_origin").AsVector2();
                    point[componentIndex] = (float)value;
                    current.Set("morph_origin", point);
                }));
        }
        OptionNumber(owner, row, "Direction °", frame.Get("direction").AsDouble(), -360, 360, 1,
            value => OptionApply(owner, (_, current) => current.Set("direction", value)));

        var advanced = new VBoxContainer();
        var toggle = Attach(panel, new CheckButton { Text = "Advanced correspondence and appearance" });
        panel.AddChild(advanced);
        advanced.Hide();
        toggle.Toggled += value =>
        {
            if(!CurrentSession())return;
            advanced.Visible = value;
            scroll.CustomMinimumSize = new Vector2(scroll.CustomMinimumSize.X,
                value ? Math.Min(480, owner.GetViewportRect().Size.Y - 140) : 260);
            popup.CallDeferred("popup_centered", new Vector2I(500, (int)scroll.CustomMinimumSize.Y + 52));
        };
        Choice(advanced, new[] { "Bounds", "Local" }, frame.Get("alignment").AsString(),
            value => OptionChange(owner, "Correspondence alignment", (item, key) => key.Set("alignment", value)))
            .TooltipText = "Bounds normalizes shape comparisons; Local emphasizes original positions. Neither crops or moves the component pivot.";
        Choice(advanced, new[] { "Feature reveal", "Aligned blend" }, frame.Get("appearance").AsString(),
            value => OptionChange(owner, "Appearance transition", (item, key) => key.Set("appearance", value)));
        Choice(advanced, new[] { "Fast", "High" }, frame.Get("quality").AsString(),
            value => OptionChange(owner, "Morph quality", (item, key) => key.Set("quality", value)));
        OptionNumber(owner, advanced, "Interior feature preservation", frame.Get("preservation").AsDouble(), 0, 1, .01,
            value => OptionApply(owner, (_, current) => current.Set("preservation", value)));
        OptionNumber(owner, advanced, "Guide radius (topology)", frame.Get("guide_radius").AsDouble(), .05, 1, .01,
            value => OptionApply(owner, (_, current) => current.Set("guide_radius", value)));
        OptionNumber(owner, advanced, "Topology expansion bias", frame.Get("topology_bias").AsDouble(), -.15, .15, .005,
            value => OptionApply(owner, (_, current) => current.Set("topology_bias", value)));
        Action(outer, "Done", () => popup.Hide());
        popup.PopupHide += () => popup.QueueFree();
        popup.PopupCentered(new Vector2I(500, 312));
    }

    public void match_dialog(Control owner)
    {
        // Finish the current canvas gesture before
        // capturing the key and opening a separate correspondence editor.
        // Otherwise its edits can accidentally share or cancel that gesture.
        finish_pending(owner);
        if(Session(owner).Get("pending").AsGodotDictionary().Count>0)
        {
            Status(owner,"Finish the current edit before matching points.");
            return;
        }
        var selected = selected_key(owner);
        if (selected.Count == 0 || selected["component"].AsGodotObject().Get("locked").AsBool()) return;
        var item = selected["component"].As<Resource>();
        var key = selected["key"].As<Resource>();
        var keys = item.Call("sorted_keys").AsGodotArray();
        int index = keys.IndexOf(key);
        if (index < 0 || index + 1 >= keys.Count)
        {
            Status(owner, "Add another state key to the right before matching a transition.");
            return;
        }
        var popup = new KiwiTransformationMatchEditor();
        popup.Set("workspace", owner);
        popup.Set("component_id", item.Get("id"));
        popup.Set("key_id", key.Get("id"));
        popup.Set("source_state_id", key.Get("state_id"));
        popup.Set("next_key_id", keys[index + 1].AsGodotObject().Get("id"));
        popup.Set("next_state_id", keys[index + 1].AsGodotObject().Get("state_id"));
        owner.AddChild(popup);
        popup.Call("open");
    }
}
