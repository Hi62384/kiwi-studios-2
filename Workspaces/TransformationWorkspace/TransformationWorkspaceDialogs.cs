using Godot;
using System;
using System.Collections.Generic;

public partial class TransformationWorkspaceOperations
{
    private void Menu(Control owner,string title,string[] options,Action<string> callback){var sourceSession=Session(owner);var popup=Attach(owner,new PopupPanel());var list=Attach(popup,new VBoxContainer {CustomMinimumSize=new Vector2(260,0)});Caption(list,title);foreach(string option in options)Action(list,option,()=>{popup.Hide();if(GodotObject.IsInstanceValid(sourceSession)&&Session(owner)==sourceSession)callback(option);});popup.PopupHide+=()=>popup.QueueFree();popup.PopupCentered();}
    public void state_menu(Control owner)
    {
        Menu(owner,"STATES",new[]{"Rename","Duplicate state","Reset state properties","Set as default state","Delete state and its keys","Copy state","Paste as new state","Move state up","Move state down"},value=>{finish_pending(owner);var session=Session(owner);if(value!="Copy state"&&session.Get("pending").AsGodotDictionary().Count>0){Status(owner,"Finish the current edit before changing states.");return;}var item=session.Call("primary").As<Resource>();var state=Active(owner);if(item==null||state==null)return;if(value=="Rename"&&Flag(owner,"previewing")){Status(owner,"Choose Edit state before renaming.");return;}if(value!="Copy state"&&Flag(owner,"previewing"))edit_mode(owner);switch(value){case "Rename":var name=Item<LineEdit>(owner,"_state_name");if(GodotObject.IsInstanceValid(name)&&!item.Get("locked").AsBool()){name.GrabFocus();name.SelectAll();}break;case "Duplicate state":
                if (!item.Get("locked").AsBool()) session.Call("add_state", false);
                break;
            case "Reset state properties":session.Call("reset_state");break;
            case "Set as default state":
                if (!item.Get("locked").AsBool() && item.Get("default_state_id").AsString() != state.Get("id").AsString())
                {
                    session.Call("begin");
                    item.Set("default_state_id", state.Get("id"));
                    session.Call("commit", "Set default state");
                }
                break;
            case "Delete state and its keys":session.Call("delete_state");break;case "Copy state":session.Call("copy_state_to_clipboard");break;case "Paste as new state":string error=session.Call("paste_state_from_clipboard").AsString();if(error.Length>0)Status(owner,error);break;default:var states=item.Get("states").AsGodotArray();int index=states.IndexOf(state),target=Math.Clamp(index+(value=="Move state up"?-1:1),0,states.Count-1);if(target!=index&&!item.Get("locked").AsBool()){session.Call("begin");states.RemoveAt(index);states.Insert(target,state);session.Call("commit","Reorder state");}break;}});
    }
    public void component_menu(Control owner){Menu(owner,"COMPONENTS",new[]{"Duplicate","Copy","Paste","Delete","Import image as component…","Merge at playhead…"},value=>{finish_pending(owner);var session=Session(owner);if(value!="Copy"&&session.Get("pending").AsGodotDictionary().Count>0){Status(owner,"Finish the current edit before changing components.");return;}switch(value){case "Duplicate":session.Call("duplicate_components");break;case "Copy":session.Call("copy_components");break;case "Paste":session.Call("paste_components");break;case "Delete":session.Call("delete_components");break;case "Import image as component…":job(owner,"import_component","");break;case "Merge at playhead…":owner.Call("merge_at_playhead");break;}});}
    public void duration_dialog(Control owner)
    {
        finish_pending(owner);
        var sourceSession=Session(owner);
        if(sourceSession.Get("pending").AsGodotDictionary().Count>0)
        {Status(owner,"Finish the current edit before changing the duration.");return;}
        var popup=Attach(owner,new AcceptDialog {Title="Animation duration"});
        var input=Attach(popup,new SpinBox {MinValue=.05,MaxValue=86400,Step=.05,Value=Document(owner).Get("duration").AsDouble()});
        popup.Confirmed+=()=>
        {
            if(!GodotObject.IsInstanceValid(sourceSession)||Session(owner)!=sourceSession){popup.QueueFree();return;}
            if(sourceSession.Get("pending").AsGodotDictionary().Count>0)
            {Status(owner,"Finish the current edit before changing the duration.");popup.QueueFree();return;}
            double requested=input.Value;
            sourceSession.Call("set_duration",requested);
            double actual=Document(owner).Get("duration").AsDouble();
            if(actual>requested+.000001)
                Status(owner,$"Duration kept at {actual:0.###} s to preserve a later keyframe or component transfer.");
            popup.QueueFree();
        };
        popup.Canceled+=()=>popup.QueueFree();
        popup.PopupCentered(new Vector2I(300,100));
    }
    public void canvas_size_dialog(Control owner){finish_pending(owner);var sourceSession=Session(owner);var popup=Attach(owner,new AcceptDialog {Title="Canvas dimensions (artwork is preserved)"});var row=Attach(popup,new HBoxContainer());var inputs=new SpinBox[2];for(int axis=0;axis<2;axis++)inputs[axis]=Attach(row,new SpinBox {MinValue=1,MaxValue=8192,Value=Document(owner).Get("canvas_size").AsVector2I()[axis]});popup.Confirmed+=()=>{if(!GodotObject.IsInstanceValid(sourceSession)||Session(owner)!=sourceSession){popup.QueueFree();return;}var size=new Vector2I((int)inputs[0].Value,(int)inputs[1].Value);if((long)size.X*size.Y<=16777216){Session(owner).Call("begin");Document(owner).Set("canvas_size",size);Session(owner).Call("commit","Canvas dimensions");Item<Control>(owner,"canvas").CallDeferred("fit");}else Status(owner,"Maximum canvas area is 16 megapixels.");popup.QueueFree();};popup.Canceled+=()=>popup.QueueFree();popup.PopupCentered(new Vector2I(360,100));}
    public void events_dialog(Control owner)
    {
        finish_pending(owner);
        var session = Session(owner);
        if (session.Get("pending").AsGodotDictionary().Count > 0)
        { Status(owner, "Finish the current edit before editing component transfers."); return; }
        bool CurrentSession() => GodotObject.IsInstanceValid(owner) && owner.IsInsideTree() &&
            GodotObject.IsInstanceValid(session) && Session(owner) == session;
        var popup = new PopupPanel();
        style_popup(popup);
        owner.AddChild(popup);
        var column = Attach(popup, new VBoxContainer { CustomMinimumSize = new Vector2(460, 100) });
        Caption(column, "Component transfers");
        var scroll = Attach(column, new ScrollContainer { CustomMinimumSize = new Vector2(460, 220) });
        var list = Attach(scroll, new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var fields = new Dictionary<string, Godot.Range>(StringComparer.Ordinal);

        var document = Document(owner);
        using var events = document.Get("component_events").AsGodotArray();
        if (events.Count == 0) Caption(list, "Detach selected pixels or merge adjacent components at the playhead.");
        foreach (var raw in events)
        {
            using var entry = raw.AsGodotDictionary();
            string id = entry["id"].AsString();
            var row = Attach(list, new HBoxContainer());
            string target = document.Call("component", entry["target"]).AsGodotObject().Get("title").AsString();
            Caption(row, entry["kind"].AsString() + " → " + target).SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            var (earliest, latest) = TransferTimeBounds(events, entry, document, document.Get("duration").AsDouble());
            fields[id] = NumberControl(owner, row, "Visibility time (s)", entry["time"].AsDouble(), earliest, latest, .01, value =>
            {
                using var currentEvents = Document(owner).Get("component_events").AsGodotArray();
                foreach (var current in currentEvents)
                {
                    using var item = current.AsGodotDictionary();
                    if (item["id"].AsString() != id) continue;
                    item["time"] = value;
                    break;
                }
            }, allowed: CurrentSession);
            fields[id].TooltipText = "Changes when the transfer becomes visible. The captured artwork stays the same.";
            Action(row, "⌫", () => { if (!CurrentSession() || session.Get("pending").AsGodotDictionary().Count > 0) return; remove_component_event(owner, id); popup.Hide(); }, "Remove transfer");
        }

        string localId = "";
        Godot.Range? startField = null, endField = null;
        var localFields = new Dictionary<int, Godot.Range>();
        if (session.Call("primary").AsGodotObject() is KiwiTransformationComponent selected)
        {
            localId = selected.id;
            Caption(list, "COMPONENT VISIBILITY · " + selected.title);
            double duration = document.Get("duration").AsDouble();
            var (latestStart, earliestEnd) = LocalVisibilityBounds(events, localId, duration);
            var timing = Attach(list, new HBoxContainer());
            startField = NumberControl(owner, timing, "Show from (s)", selected.visible_from, 0,
                Math.Min(latestStart, selected.visible_until >= 0 ? selected.visible_until : duration), .01, value =>
                {
                    if (Document(owner).Call("component", localId).AsGodotObject() is KiwiTransformationComponent current && !current.locked)
                        current.visible_from = value;
                }, allowed: CurrentSession);
            startField.Set("editable", !selected.locked);
            if (selected.visible_until >= 0)
            {
                endField = NumberControl(owner, timing, "Hide from (s)", selected.visible_until, Math.Max(selected.visible_from, earliestEnd), duration, .01, value =>
                {
                    if (Document(owner).Call("component", localId).AsGodotObject() is KiwiTransformationComponent current && !current.locked)
                        current.visible_until = value;
                }, allowed: CurrentSession);
                endField.Set("editable", !selected.locked);
            }
            var endButton = Action(timing, selected.visible_until >= 0 ? "Clear end" : "Set end", () =>
            {
                if (!CurrentSession() || session.Get("pending").AsGodotDictionary().Count > 0) return;
                if (Document(owner).Call("component", localId).AsGodotObject() is not KiwiTransformationComponent current || current.locked) return;
                session.Call("begin"); current.visible_until = current.visible_until >= 0 ? -1 : Document(owner).Get("duration").AsDouble();
                session.Call("commit", "Change copied component visibility");
                popup.Hide(); owner.CallDeferred("events_dialog");
            }, "Choose whether the copied component has an end time.");
            endButton.Disabled = selected.locked || selected.visible_until < 0 && earliestEnd > duration;
            for (int index = 0; index < selected.local_masks.Count; index++)
            {
                int maskIndex = index;
                var maskRow = Attach(list, new HBoxContainer());
                localFields[index] = NumberControl(owner, maskRow, "Remove region from (s)", selected.local_masks[index]["time"].AsDouble(), 0, duration, .01, value =>
                {
                    if (Document(owner).Call("component", localId).AsGodotObject() is KiwiTransformationComponent current &&
                        !current.locked && maskIndex < current.local_masks.Count) current.local_masks[maskIndex]["time"] = value;
                }, allowed: CurrentSession);
                localFields[index].Set("editable", !selected.locked);
                var remove = Action(maskRow, "⌫", () =>
                {
                    if (!CurrentSession() || session.Get("pending").AsGodotDictionary().Count > 0) return;
                    if (Document(owner).Call("component", localId).AsGodotObject() is not KiwiTransformationComponent current ||
                        current.locked || maskIndex >= current.local_masks.Count) return;
                    session.Call("begin"); current.local_masks.RemoveAt(maskIndex); session.Call("commit", "Remove copied region mask");
                    popup.Hide(); owner.CallDeferred("events_dialog");
                }, "Restore this region on the copied component.");
                remove.Disabled = selected.locked;
            }
        }

        var sync = Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(popup) || popup.IsQueuedForDeletion() || Session(owner) != session) return;
            var currentDocument = Document(owner);
            using var currentEvents = currentDocument.Get("component_events").AsGodotArray();
            foreach (var raw in currentEvents)
            {
                using var entry = raw.AsGodotDictionary();
                if (!fields.TryGetValue(entry["id"].AsString(), out var field)) continue;
                var (minimum, maximum) = TransferTimeBounds(currentEvents, entry, currentDocument, currentDocument.Get("duration").AsDouble());
                field.SetBlockSignals(true);
                field.MinValue = minimum;
                field.MaxValue = maximum;
                field.SetValueNoSignal(entry["time"].AsDouble());
                field.SetBlockSignals(false);
            }
            if (localId.Length > 0 && currentDocument.Call("component", localId).AsGodotObject() is KiwiTransformationComponent local)
            {
                double duration = currentDocument.Get("duration").AsDouble();
                var (latestStart, earliestEnd) = LocalVisibilityBounds(currentEvents, localId, duration);
                if (startField != null)
                {
                    startField.MaxValue = Math.Min(latestStart, local.visible_until >= 0 ? local.visible_until : duration);
                    startField.SetValueNoSignal(local.visible_from);
                }
                if (endField != null && local.visible_until >= 0)
                {
                    endField.MinValue = Math.Max(local.visible_from, earliestEnd); endField.MaxValue = duration;
                    endField.SetValueNoSignal(local.visible_until);
                }
                foreach (var pair in localFields)
                    if (pair.Key < local.local_masks.Count) { pair.Value.MaxValue = duration; pair.Value.SetValueNoSignal(local.local_masks[pair.Key]["time"].AsDouble()); }
            }
        });
        session.Connect("changed", sync, (uint)GodotObject.ConnectFlags.Deferred);
        popup.TreeExiting += () =>
        {
            if (GodotObject.IsInstanceValid(session) && session.IsConnected("changed", sync))
                session.Disconnect("changed", sync);
        };
        Action(column, "Done", () => popup.Hide());
        popup.PopupHide += () => popup.QueueFree();
        popup.PopupCentered(new Vector2I(500, 310));
    }

    private static (double LatestStart, double EarliestEnd) LocalVisibilityBounds(
        Godot.Collections.Array events, string componentId, double duration)
    {
        double latestStart = duration, earliestEnd = 0;
        foreach (var raw in events)
        {
            using var entry = raw.AsGodotDictionary();
            if (Array.IndexOf(entry["sources"].AsStringArray(), componentId) < 0) continue;
            double time = entry["time"].AsDouble();
            latestStart = Math.Min(latestStart, time);
            earliestEnd = Math.Max(earliestEnd, Math.BitIncrement(time));
        }
        return (latestStart, earliestEnd);
    }

    private static (double Earliest, double Latest) TransferTimeBounds(
        Godot.Collections.Array events, Godot.Collections.Dictionary entry, Resource document, double duration)
    {
        double earliest = 0;
        double latest = duration;
        string target = entry["target"].AsString();
        var sources = entry["sources"].AsStringArray();
        bool isMerge = entry["kind"].AsString() == "Merge";
        foreach (string source in sources)
        {
            if (document.Call("component", source).AsGodotObject() is not KiwiTransformationComponent component) continue;
            earliest = Math.Max(earliest, component.visible_from);
            if (component.visible_until >= 0) latest = Math.Min(latest, Math.BitDecrement(component.visible_until));
        }
        foreach (var raw in events)
        {
            using var other = raw.AsGodotDictionary();
            if (other["id"].AsString() == entry["id"].AsString()) continue;
            double time = other["time"].AsDouble();
            if (System.Array.IndexOf(sources, other["target"].AsString()) >= 0)
                earliest = Math.Max(earliest, time);
            if (System.Array.IndexOf(other["sources"].AsStringArray(), target) >= 0)
                latest = Math.Min(latest, time);
            // A merge consumes its sources. A split or another merge using
            // any of them must remain strictly before that merge, even when
            // neither event directly targets the other. Enforce the same
            // invariant as document validation while the control is edited,
            // instead of accepting a drag that is later silently rolled back.
            bool sharesSource = false;
            foreach (string source in other["sources"].AsStringArray())
                if (System.Array.IndexOf(sources, source) >= 0) { sharesSource = true; break; }
            if (!sharesSource) continue;
            if (isMerge) earliest = Math.Max(earliest, Math.BitIncrement(time));
            if (other["kind"].AsString() == "Merge") latest = Math.Min(latest, Math.BitDecrement(time));
        }
        return (earliest, latest);
    }
}
