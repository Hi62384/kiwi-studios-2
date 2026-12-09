using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;

public partial class TransformationSessionOperations
{
    private static Resource MakeComponent(Vector2I size,string title)=>KiwiTransformationImage2D.make_component(size,title);
    public Resource? add_component(RefCounted owner){if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before adding a component.");return null;}var item=MakeComponent(Document(owner).Get("canvas_size").AsVector2I(),"Drawing "+(Components(owner).Count+1));begin(owner);Components(owner).Add(item);Assign(Array(owner,"selected"),new[]{item.Get("id")});ClearPreviousComponentSelection(owner);commit(owner,"Add component");return item;}
    private static void ClearPreviousComponentSelection(RefCounted owner)
    {
        Array(owner,"selected_keys").Clear();
        owner.Set("pixel_mask",default(Variant));
        Dict(owner,"pixel_reference").Clear();
    }
    public void reset_state(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before resetting a state.");return;}
        var item=primary(owner);var state=active_state(owner,item);
        if(item==null||state==null||item.Get("locked").AsBool())return;
        var artwork=state.Get("artwork").As<Resource>();Vector2 dimensions=item.Get("base_size").AsVector2();
        if(!GodotObject.IsInstanceValid(artwork)){owner.Set("message","The current state has no usable artwork.");return;}
        var properties=artwork.Get("properties").AsGodotDictionary();
        bool transformed=properties.GetValueOrDefault("basis_x",Vector2.Right).AsVector2()!=Vector2.Right||
            properties.GetValueOrDefault("basis_y",Vector2.Down).AsVector2()!=Vector2.Down||
            properties.GetValueOrDefault("flip_x",false).AsBool()||properties.GetValueOrDefault("flip_y",false).AsBool()||
            properties.GetValueOrDefault("yaw_up_down",0.0).AsDouble()!=0||properties.GetValueOrDefault("yaw_left_right",0.0).AsDouble()!=0;
        if(!transformed&&artwork.Get("position").AsVector2()==Vector2.Zero&&artwork.Get("rotation").AsDouble()==0&&artwork.Get("dimensions").AsVector2()==dimensions&&artwork.Get("opacity").AsDouble()==1&&artwork.Get("visible").AsBool()&&state.Get("pivot").AsVector2()==new Vector2(.5f,.5f))return;
        begin(owner);artwork.Set("position",Vector2.Zero);artwork.Set("rotation",0.0);artwork.Set("dimensions",dimensions);artwork.Set("opacity",1.0);artwork.Set("visible",true);foreach(string key in new[]{"basis_x","basis_y","flip_x","flip_y","yaw_up_down","yaw_left_right"})properties.Remove(key);state.Set("pivot",new Vector2(.5f,.5f));state.Set("revision",state.Get("revision").AsInt64()+1);commit(owner,"Reset state properties");
    }
    public void delete_components(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before deleting components.");return;}
        using var selected = Array(owner, "selected");
        if (selected.Count == 0) return;
        using var components = Components(owner);
        using var selectedKeys = Array(owner, "selected_keys");
        using var editStates = Dict(owner, "edit_states");
        var removed = new HashSet<string>(StringComparer.Ordinal);
        for (int index = components.Count - 1; index >= 0; index--)
        {
            var item = components[index].As<Resource>();
            var id = item.Get("id");
            if (!Contains(selected, id.AsString()) || item.Get("locked").AsBool()) continue;
            if (removed.Count == 0) begin(owner);
            removed.Add(id.AsString());
            using var keys = item.Get("keys").AsGodotArray();
            foreach (var key in keys) selectedKeys.Remove(key.AsGodotObject().Get("id"));
            selected.Remove(id);
            editStates.Remove(id);
            components.RemoveAt(index);
        }
        if (removed.Count == 0) return;

        TransformationComponentEvents.RemoveDependentTransfers(Document(owner), removed);
        PromoteSelectedKeyComponent(owner, selectedKeys);
        using var pixelReference = Dict(owner, "pixel_reference");
        if (pixelReference.TryGetValue("pixel_selection_owner", out var maskOwner) &&
            maskOwner.VariantType == Variant.Type.String && removed.Contains(maskOwner.AsString()))
        {
            // A mask is in its component's coordinate space. Retaining it
            // after deleting that component could affect an unrelated drawing.
            owner.Set("pixel_mask", default(Variant));
            pixelReference.Clear();
        }
        commit(owner, "Delete components");
    }
    private static bool HasCopyableComponents(RefCounted owner,GArray selected)
    {
        foreach(var raw in Components(owner))
        {
            if(raw.AsGodotObject() is not KiwiTransformationComponent component||!GodotObject.IsInstanceValid(component))continue;
            string candidate=component.id;
            if(!string.IsNullOrEmpty(candidate)&&Contains(selected,candidate))return true;
        }
        return false;
    }
    public void copy_components(RefCounted owner)
    {
        using var clipboard = Array(owner, "clipboard");
        using var clipboardEvents = Array(owner, "clipboard_events");
        using var clipboardMaterials = Array(owner, "clipboard_live_materials");
        using var selected = Array(owner, "selected");
        // A copy command with no usable selection is a no-op. Keep the
        // previous clipboard available instead of silently destroying it.
        if(!HasCopyableComponents(owner,selected))return;
        clipboard.Clear();
        clipboardEvents.Clear();
        clipboardMaterials.Clear();
        var copiedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in Components(owner))
        {
            var component = raw.As<Resource>();
            if(component is not KiwiTransformationComponent||!GodotObject.IsInstanceValid(component))continue;
            string id = component.Get("id").AsString();
            if(string.IsNullOrEmpty(id))continue;
            if (!Contains(selected, id)||copiedIds.Contains(id)) continue;
            // Keep the copied IDs for event remapping, but freeze the pixel
            // data at copy time. Otherwise an in-place texture update in the
            // source document also changes what a later paste will create.
            var copy = component.Call("copy_component", false).As<KiwiTransformationComponent>();
            if(copy==null)continue;
            // An event is complete only when every referenced component was
            // actually copied, not merely selected. Otherwise a failed copy
            // can put a dangling split/merge event on the clipboard.
            copiedIds.Add(id);
            foreach(var state in copy.states)
                if(state?.artwork is { } artwork)
                    TransformationResourceOperations.detach_artwork_textures(artwork);
            clipboard.Add(copy);
        }
        var requiredMaterials = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in clipboard)
            foreach (var state in raw.AsGodotObject().Get("states").AsGodotArray())
            {
                var stateObject = state.AsGodotObject();
                var artwork = GodotObject.IsInstanceValid(stateObject) ? stateObject.Get("artwork").AsGodotObject() : null;
                if (!GodotObject.IsInstanceValid(artwork)) continue;
                foreach (var paint in artwork!.Get("live_paint").AsGodotArray())
                    if (paint.AsGodotObject() is KiwiLivePaintRegion region && GodotObject.IsInstanceValid(region) && region.template_id.Length > 0)
                        requiredMaterials.Add(region.template_id);
            }
        using (var materialOps = new ImageMaterialResourceOperations())
            foreach (var raw in Document(owner).Get("live_materials").AsGodotArray())
                if (raw.AsGodotObject() is KiwiLiveMaterialTemplate material && requiredMaterials.Remove(material.id))
                {
                    var copy=(KiwiLiveMaterialTemplate)materialOps.copy_template(material);
                    TransformationResourceOperations.detach_material_textures(copy);
                    clipboardMaterials.Add(copy);
                }
        using var events = Document(owner).Get("component_events").AsGodotArray();
        var copiedEventIds=new HashSet<string>(StringComparer.Ordinal);
        var copies = new Dictionary<string, KiwiTransformationComponent>(StringComparer.Ordinal);
        foreach (var raw in clipboard)
            if (raw.AsGodotObject() is KiwiTransformationComponent copy) copies[copy.id] = copy;
        var copiedMasks=new Dictionary<ulong,Texture2D>();
        foreach (var raw in events)
        {
            if(raw.VariantType!=Variant.Type.Dictionary)continue;
            using var entry = raw.AsGodotDictionary();
            if(!entry.TryGetValue("target",out var target)||target.VariantType!=Variant.Type.String||
                !entry.TryGetValue("sources",out var sources)||sources.VariantType!=Variant.Type.PackedStringArray)continue;
            if(!entry.TryGetValue("id",out var eventId)||eventId.VariantType!=Variant.Type.String||
                string.IsNullOrEmpty(eventId.AsString())||!copiedEventIds.Add(eventId.AsString()))continue;
            bool complete = copiedIds.Contains(target.AsString()) && System.Array.TrueForAll(sources.AsStringArray(), copiedIds.Contains);
            if (complete)
            {
                var eventCopy=entry.Duplicate();
                if(eventCopy.TryGetValue("mask",out var eventMask)&&eventMask.VariantType==Variant.Type.Object&&
                    eventMask.AsGodotObject() is Texture2D texture&&GodotObject.IsInstanceValid(texture))
                    eventCopy["mask"]=TransformationResourceOperations.detached_texture(texture,copiedMasks);
                clipboardEvents.Add(eventCopy);
            }
            else if (entry.TryGetValue("time", out var when) && when.VariantType is Variant.Type.Float or Variant.Type.Int &&
                double.IsFinite(when.AsDouble()) && when.AsDouble() >= 0 && entry.TryGetValue("kind", out var kind) && kind.VariantType == Variant.Type.String)
            {
                double at = when.AsDouble();
                if (copies.TryGetValue(target.AsString(), out var born)) born.visible_from = Math.Max(born.visible_from, at);
                foreach (string sourceId in sources.AsStringArray())
                {
                    if (!copies.TryGetValue(sourceId, out var source)) continue;
                    if (kind.AsString() == "Merge") source.visible_until = source.visible_until < 0 ? at : Math.Min(source.visible_until, at);
                    else if (kind.AsString() == "Split" && entry.TryGetValue("mask", out var mask) && mask.VariantType == Variant.Type.Object &&
                        mask.AsGodotObject() is Texture2D texture && GodotObject.IsInstanceValid(texture))
                        source.local_masks.Add(new Settings { ["time"] = at, ["mask"] = texture });
                }
            }
        }
        foreach(var raw in clipboard)
            if(raw.AsGodotObject() is KiwiTransformationComponent copy)
                TransformationResourceOperations.detach_component_masks(copy);
    }

    public void paste_components(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before pasting components.");return;}
        using var clipboard = Array(owner, "clipboard");
        if (clipboard.Count == 0) return;
        using var selected = Array(owner, "selected");
        using var components = Components(owner);
        using var clipboardEvents = Array(owner, "clipboard_events");
        using var clipboardMaterials = Array(owner, "clipboard_live_materials");
        using var events = Document(owner).Get("component_events").AsGodotArray();
        double pasteDuration=Document(owner).Get("duration").AsDouble();
        if(!double.IsFinite(pasteDuration)||pasteDuration<=0||pasteDuration>86400)
        {owner.Set("message","The animation duration is invalid.");return;}
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        var clipboardIds=new HashSet<string>(StringComparer.Ordinal);
        var materialIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in clipboardMaterials)
        {
            if (raw.AsGodotObject() is not KiwiLiveMaterialTemplate material || !GodotObject.IsInstanceValid(material) ||
                string.IsNullOrEmpty(material.id) || !materialIds.Add(material.id))
            { owner.Set("message", "Copied live-paint materials are invalid."); return; }
        }
        foreach(var raw in clipboard)
        {
            var component=raw.AsGodotObject();
            if(component is not KiwiTransformationComponent||!GodotObject.IsInstanceValid(component)||
                string.IsNullOrEmpty(component.Get("id").AsString())||!clipboardIds.Add(component.Get("id").AsString()))
            {owner.Set("message","Copied components are no longer valid.");return;}
            if(component.Call("state_for_id",component.Get("default_state_id")).AsGodotObject()==null)
            {owner.Set("message","A copied component has no default state.");return;}
            var baseSize=component.Get("base_size").AsVector2();
            if(!baseSize.IsFinite()||baseSize.X<=0||baseSize.Y<=0)
            {owner.Set("message","A copied component has invalid dimensions.");return;}
            var copiedComponent = (KiwiTransformationComponent)component;
            if (!double.IsFinite(copiedComponent.visible_from) || copiedComponent.visible_from < 0 || copiedComponent.visible_from > 86400 ||
                !double.IsFinite(copiedComponent.visible_until) || copiedComponent.visible_until < -1 || copiedComponent.visible_until > 86400 ||
                copiedComponent.visible_until >= 0 && copiedComponent.visible_until < copiedComponent.visible_from || copiedComponent.local_masks.Count > TransformationTransferMaskArray.MaximumLayers)
            { owner.Set("message", "A copied component has invalid visibility timing or too many masks."); return; }
            foreach (var local in copiedComponent.local_masks)
            {
                if (!local.TryGetValue("time", out var when) || when.VariantType is not (Variant.Type.Float or Variant.Type.Int) ||
                    !double.IsFinite(when.AsDouble()) || when.AsDouble() < 0 || when.AsDouble() > 86400 ||
                    !local.TryGetValue("mask", out var value) || value.VariantType != Variant.Type.Object ||
                    value.AsGodotObject() is not Texture2D mask || !GodotObject.IsInstanceValid(mask) ||
                    mask.GetWidth() < 1 || mask.GetHeight() < 1 || mask.GetWidth() > 8192 || mask.GetHeight() > 8192 ||
                    (long)mask.GetWidth() * mask.GetHeight() > 16777216)
                { owner.Set("message", "A copied component has an invalid local mask."); return; }
            }
            var stateIds=new HashSet<string>(StringComparer.Ordinal);
            using var copiedStates=component.Get("states").AsGodotArray();
            foreach(var rawState in copiedStates)
            {
                var state=rawState.AsGodotObject();
                if(state is not KiwiTransformationState||!GodotObject.IsInstanceValid(state)||
                    string.IsNullOrEmpty(state.Get("id").AsString())||!stateIds.Add(state.Get("id").AsString()))
                {owner.Set("message","A copied component has invalid state IDs.");return;}
                var pivot=state.Get("pivot").AsVector2();
                if(!pivot.IsFinite()||pivot.X<0||pivot.X>1||pivot.Y<0||pivot.Y>1)
                {owner.Set("message","A copied state has an invalid pivot.");return;}
                var artwork=state.Get("artwork").AsGodotObject();
                if(artwork is not KiwiImageLayer||!GodotObject.IsInstanceValid(artwork))
                {owner.Set("message","A copied state has no artwork.");return;}
                if(artwork.Get("id").AsString()!=component.Get("id").AsString()||artwork.Get("parent_id").AsString().Length>0)
                {owner.Set("message","A copied state has invalid artwork ownership.");return;}
                if(artwork.Get("kind").AsString()!="basic")
                {owner.Set("message","A copied state has an unsupported artwork type.");return;}
                foreach (var rawPaint in artwork.Get("live_paint").AsGodotArray())
                {
                    var paint = rawPaint.AsGodotObject();
                    if (paint is not KiwiLivePaintRegion || !GodotObject.IsInstanceValid(paint))
                    { owner.Set("message", "A copied live-paint region is invalid."); return; }
                    string materialId = paint.Get("template_id").AsString();
                    if (materialId.Length > 0 && !materialIds.Contains(materialId))
                    { owner.Set("message", "A copied live-paint material is missing."); return; }
                }
                var dimensions=artwork.Get("dimensions").AsVector2();
                if(!dimensions.IsFinite()||dimensions.X<=0||dimensions.Y<=0||
                    !artwork.Get("position").AsVector2().IsFinite()||!double.IsFinite(artwork.Get("rotation").AsDouble()))
                {owner.Set("message","A copied state has an invalid transform.");return;}
                double opacity=artwork.Get("opacity").AsDouble();
                if(!double.IsFinite(opacity)||opacity<0||opacity>1)
                {owner.Set("message","A copied state has invalid opacity.");return;}
                var texture=artwork.Get("texture").As<Texture2D>();
                if(texture==null||!GodotObject.IsInstanceValid(texture)||texture.GetWidth()<1||texture.GetHeight()<1)
                {owner.Set("message","A copied state has no usable image.");return;}
                if(texture.GetWidth()>8192||texture.GetHeight()>8192||(long)texture.GetWidth()*texture.GetHeight()>16777216)
                {owner.Set("message","A copied state image exceeds the supported size.");return;}
            }
            using var copiedKeys=component.Get("keys").AsGodotArray();
            var copiedKeyIds=new HashSet<string>(StringComparer.Ordinal);
            var copiedKeyTimes=new HashSet<double>();
            foreach(var rawKey in copiedKeys)
            {
                var key=rawKey.AsGodotObject();
                if(key is not KiwiTransformationKey||!GodotObject.IsInstanceValid(key))
                {owner.Set("message","A copied component has an invalid keyframe.");return;}
                if(string.IsNullOrEmpty(key.Get("id").AsString())||!copiedKeyIds.Add(key.Get("id").AsString()))
                {owner.Set("message","A copied component has invalid keyframe IDs.");return;}
                double keyTime=key.Get("time").AsDouble();
                if(!double.IsFinite(keyTime)||keyTime<0||keyTime>86400)
                {owner.Set("message","A copied keyframe has an invalid time.");return;}
                if(!copiedKeyTimes.Add(Mathf.Snapped(keyTime,.000001)))
                {owner.Set("message","A copied component has overlapping keyframes.");return;}
                if(component.Call("state_for_id",key.Get("state_id")).AsGodotObject()==null)
                {owner.Set("message","A copied keyframe references a missing state.");return;}
            }
        }
        var transferIds=new HashSet<string>(StringComparer.Ordinal);
        var transferTargets=new HashSet<string>(StringComparer.Ordinal);
        var splitCounts=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach (var raw in clipboard)
        {
            var component = raw.As<KiwiTransformationComponent>();
            splitCounts[component.id] = component.local_masks.Count;
        }
        foreach(var raw in clipboardEvents)
        {
            if(raw.VariantType!=Variant.Type.Dictionary){owner.Set("message","Copied transfers are invalid.");return;}
            using var entry=raw.AsGodotDictionary();
            if(!entry.TryGetValue("id",out var eventId)||eventId.VariantType!=Variant.Type.String||
                string.IsNullOrEmpty(eventId.AsString())||!transferIds.Add(eventId.AsString()))
            {owner.Set("message","Copied transfers have invalid IDs.");return;}
            if(!entry.TryGetValue("kind",out var kind)||kind.VariantType!=Variant.Type.String||
                kind.AsString() is not ("Split" or "Merge"))
            {owner.Set("message","A copied transfer has an invalid kind.");return;}
            if(kind.AsString()=="Split"&&(!entry.TryGetValue("mask",out var mask)||
                mask.VariantType!=Variant.Type.Object||mask.AsGodotObject() is not Texture2D texture||!GodotObject.IsInstanceValid(texture)))
            {owner.Set("message","A copied split has no usable mask.");return;}
            if(kind.AsString()=="Split")
            {
                var splitMask=entry["mask"].As<Texture2D>();
                int width=splitMask.GetWidth(),height=splitMask.GetHeight();
                if(width<1||height<1||width>8192||height>8192||(long)width*height>16777216)
                {owner.Set("message","A copied split mask exceeds the supported image size.");return;}
            }
            if(!entry.TryGetValue("time",out var copiedTime)||copiedTime.VariantType is not (Variant.Type.Float or Variant.Type.Int)||
                !double.IsFinite(copiedTime.AsDouble())||copiedTime.AsDouble()<0||copiedTime.AsDouble()>86400)
            {owner.Set("message","A copied transfer has an invalid time.");return;}
            if(!entry.TryGetValue("target",out var target)||target.VariantType!=Variant.Type.String||!clipboardIds.Contains(target.AsString())||
                !entry.TryGetValue("sources",out var sources)||sources.VariantType!=Variant.Type.PackedStringArray||
                !System.Array.TrueForAll(sources.AsStringArray(),clipboardIds.Contains))
            {owner.Set("message","Copied transfers reference missing components.");return;}
            if(!transferTargets.Add(target.AsString()))
            {owner.Set("message","Copied transfers contain duplicate targets.");return;}
            var sourceIds=sources.AsStringArray();
            int sourceCount=sourceIds.Length;
            if(kind.AsString()=="Split"?sourceCount!=1:sourceCount<2)
            {owner.Set("message","A copied transfer has an invalid number of sources.");return;}
            var uniqueSources=new HashSet<string>(sourceIds,StringComparer.Ordinal);
            if(uniqueSources.Count!=sourceCount||uniqueSources.Contains(target.AsString()))
            {owner.Set("message","A copied transfer has conflicting component references.");return;}
            if(kind.AsString()=="Split")
            {
                string sourceId=sourceIds[0];
                splitCounts[sourceId]=splitCounts.GetValueOrDefault(sourceId)+1;
                if(splitCounts[sourceId]>TransformationTransferMaskArray.MaximumLayers){owner.Set("message","A copied component has too many split masks.");return;}
            }
        }
        // A pasted component must be renderable before we commit it. Count
        // both inherited masks and copied split events using the same packing
        // budget as the renderer and document validator.
        foreach(var raw in clipboard)
        {
            var component=raw.As<KiwiTransformationComponent>();
            int count=0,width=0,height=0;
            void Include(Texture2D texture)
            {count++;width=Math.Max(width,texture.GetWidth());height=Math.Max(height,texture.GetHeight());}
            foreach(var local in component.local_masks)Include(local["mask"].As<Texture2D>());
            foreach(var transfer in clipboardEvents)
            {
                var entry=transfer.AsGodotDictionary();
                if(entry["kind"].AsString()=="Split"&&System.Array.IndexOf(entry["sources"].AsStringArray(),component.id)>=0)
                    Include(entry["mask"].As<Texture2D>());
            }
            if(!TransformationTransferMaskArray.Fits(count,width,height))
            {owner.Set("message","Copied transfer masks exceed the preview memory limit.");return;}
        }
        begin(owner);
        selected.Clear();
        var copiedMaterialIds = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var materialOps = new ImageMaterialResourceOperations())
            foreach (var raw in clipboardMaterials)
            {
                var material = raw.As<KiwiLiveMaterialTemplate>();
                var copy = materialOps.copy_template(material);
                TransformationResourceOperations.detach_material_textures((KiwiLiveMaterialTemplate)copy);
                string id = NewId(); copiedMaterialIds[material.id] = id; copy.Set("id", id);
                Document(owner).Get("live_materials").AsGodotArray().Add(copy);
            }
        foreach (var raw in clipboard)
        {
            var original = raw.AsGodotObject();
            var copy = original.Call("copy_component", true).As<Resource>();
            foreach (var state in copy.Get("states").AsGodotArray())
                foreach (var paint in state.AsGodotObject().Get("artwork").AsGodotObject().Get("live_paint").AsGodotArray())
                {
                    var region = paint.AsGodotObject(); string oldId = region.Get("template_id").AsString();
                    if (oldId.Length > 0) region.Set("template_id", copiedMaterialIds[oldId]);
                }
            copy.Set("title", copy.Get("title").AsString() + " copy");
            string newId = copy.Get("id").AsString();
            ids[original.Get("id").AsString()] = newId;
            components.Add(copy);
            selected.Add(newId);
        }
        double duration = Document(owner).Get("duration").AsDouble();
        var pastedMasks=new Dictionary<ulong,Texture2D>();
        foreach (var raw in clipboardEvents)
        {
            using var original = raw.AsGodotDictionary();
            using var copy = original.Duplicate();
            copy["id"] = NewId();
            copy["target"] = ids[original["target"].AsString()];
            copy["sources"] = System.Array.ConvertAll(original["sources"].AsStringArray(), id => ids[id]);
            if(copy.TryGetValue("mask",out var eventMask)&&eventMask.VariantType==Variant.Type.Object&&
                eventMask.AsGodotObject() is Texture2D texture&&GodotObject.IsInstanceValid(texture))
                copy["mask"]=TransformationResourceOperations.detached_texture(texture,pastedMasks);
            events.Add(copy);
            duration = Math.Max(duration, copy["time"].AsDouble());
        }
        foreach (var raw in clipboard)
        {
            var component = raw.As<KiwiTransformationComponent>();
            duration = Math.Max(duration, component.visible_from);
            if (component.visible_until >= 0) duration = Math.Max(duration, component.visible_until);
            foreach (var local in component.local_masks) duration = Math.Max(duration, local["time"].AsDouble());
            using var keys = raw.AsGodotObject().Get("keys").AsGodotArray();
            foreach (var key in keys)
                duration = Math.Max(duration, key.AsGodotObject().Get("time").AsDouble());
        }
        Document(owner).Set("duration", duration);
        ClearPreviousComponentSelection(owner);
        commit(owner, "Paste components");
    }
    public void duplicate_components(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before duplicating components.");return;}
        using var selected=Array(owner,"selected");
        if(!HasCopyableComponents(owner,selected))return;
        // Duplication uses the same complete remapping as paste, but it must
        // not replace the user's previously copied components, events or
        // live-paint materials. Shallow snapshots retain the existing frozen
        // clipboard resources without copying their image data again.
        using var clipboard=Array(owner,"clipboard");
        using var events=Array(owner,"clipboard_events");
        using var materials=Array(owner,"clipboard_live_materials");
        using var savedClipboard=clipboard.Duplicate();
        using var savedEvents=events.Duplicate();
        using var savedMaterials=materials.Duplicate();
        try { copy_components(owner);paste_components(owner); }
        finally
        {
            Assign(clipboard,savedClipboard);
            Assign(events,savedEvents);
            Assign(materials,savedMaterials);
        }
    }
    public void copy_state_to_clipboard(RefCounted owner)
    {
        var state = active_state(owner, null);
        if (state == null || state.Get("artwork").AsGodotObject() is not KiwiImageLayer artwork) return;
        var copy=state.Call("copy_state", false).As<KiwiTransformationState>();
        if(copy?.artwork==null)return;
        TransformationResourceOperations.detach_artwork_textures(copy.artwork);
        owner.Set("state_clipboard",copy);
        using var clipboardMaterials = Array(owner, "state_clipboard_materials");
        clipboardMaterials.Clear();
        var required = new HashSet<string>(StringComparer.Ordinal);
        foreach (var region in artwork.live_paint)
            if (region != null && GodotObject.IsInstanceValid(region) && region.template_id.Length > 0) required.Add(region.template_id);
        using var materialOps = new ImageMaterialResourceOperations();
        foreach (var raw in Document(owner).Get("live_materials").AsGodotArray())
            if (raw.AsGodotObject() is KiwiLiveMaterialTemplate material && required.Remove(material.id))
            {
                var template=(KiwiLiveMaterialTemplate)materialOps.copy_template(material);
                TransformationResourceOperations.detach_material_textures(template);
                clipboardMaterials.Add(template);
            }
    }
    public string paste_state_from_clipboard(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0)return "Finish the current edit before pasting a state.";
        var item = primary(owner);
        if (item == null || item.Get("locked").AsBool()) return "Select an unlocked component first.";
        var clipboard = owner.Get("state_clipboard").As<KiwiTransformationState>();
        if (clipboard == null || !GodotObject.IsInstanceValid(clipboard) || clipboard.artwork == null)
            return "Copy a state first.";
        using var materials = Array(owner, "state_clipboard_materials");
        var materialIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in materials)
        {
            if (raw.AsGodotObject() is not KiwiLiveMaterialTemplate material || !GodotObject.IsInstanceValid(material) ||
                string.IsNullOrEmpty(material.id) || !materialIds.Add(material.id)) return "Copied live-paint materials are invalid.";
        }
        foreach (var region in clipboard.artwork.live_paint)
            if (region == null || !GodotObject.IsInstanceValid(region) ||
                region.template_id.Length > 0 && !materialIds.Contains(region.template_id))
                return "A copied live-paint material is missing.";
        begin(owner);
        var remapped = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var materialOps = new ImageMaterialResourceOperations())
            foreach (var raw in materials)
            {
                var material = raw.As<KiwiLiveMaterialTemplate>();
                var copy = materialOps.copy_template(material);
                TransformationResourceOperations.detach_material_textures((KiwiLiveMaterialTemplate)copy);
                string id = NewId(); remapped[material.id] = id; copy.Set("id", id);
                Document(owner).Get("live_materials").AsGodotArray().Add(copy);
            }
        var state = clipboard.copy_state(true);
        state.artwork!.id = item.Get("id").AsString();
        foreach (var region in state.artwork.live_paint)
            if (region.template_id.Length > 0) region.template_id = remapped[region.template_id];
        item.Get("states").AsGodotArray().Add(state);
        Dict(owner, "edit_states")[item.Get("id")] = state.id;
        owner.Set("pixel_mask", default(Variant)); Dict(owner, "pixel_reference").Clear();
        commit(owner, "Paste state");
        return "";
    }
    public void reorder(RefCounted owner,string id,int target){if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before reordering components.");return;}var item=Component(owner,id);if(item==null||item.Get("locked").AsBool())return;var components=Components(owner);int old=components.IndexOf(item);target=Math.Clamp(target,0,components.Count-1);if(old==target)return;begin(owner);components.RemoveAt(old);components.Insert(target,item);commit(owner,"Reorder component");}
    public Resource? add_state(RefCounted owner,bool blank)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before creating a state.");return null;}
        var item=primary(owner);var current=active_state(owner,item);if(item==null||current==null||item.Get("locked").AsBool())return null;var states=item.Get("states").AsGodotArray();
        Resource state;
        if(blank)
        {
            // A blank state must not deep-copy the current full-resolution
            // artwork only to discard it below. Keep just its pose metadata.
            state=new KiwiTransformationState();state.Set("id",NewId());state.Set("title","Empty");state.Set("pivot",current.Get("pivot"));
        }
        else
        {
            state=current.Call("copy_state",true).As<Resource>();state.Set("title","State "+(states.Count+1));
        }
        if(blank)
        {
            var source=current.Get("artwork").As<Resource>();
            if(source==null||!GodotObject.IsInstanceValid(source))
            {owner.Set("message","The current state has no usable artwork.");state.Dispose();return null;}
            var texture=source.Get("texture").As<Texture2D>();
            if(texture==null||!GodotObject.IsInstanceValid(texture)||texture.GetWidth()<1||texture.GetHeight()<1||
                texture.GetWidth()>8192||texture.GetHeight()>8192||(long)texture.GetWidth()*texture.GetHeight()>16777216)
            {owner.Set("message","The current state's artwork has no usable image resolution.");state.Dispose();return null;}
            // Display dimensions and pixel resolution are independent. A
            // scaled or imported state must create its blank drawing at the
            // source texture's resolution, not at its size on the canvas.
            var art=KiwiImageLayer.create("basic",new Vector2I(texture.GetWidth(),texture.GetHeight()));
            art.Set("id",item.Get("id"));
            foreach(string property in new[]{"position","rotation","dimensions","opacity","visible"})
                art.Set(property,source.Get(property));
            // A blank state inherits the placement, not the source drawing's
            // material, masks or color adjustments. Those can reference live
            // artwork and would make the supposedly empty state appear painted.
            var sourceProperties=source.Get("properties").AsGodotDictionary();
            var blankProperties=art.Get("properties").AsGodotDictionary();
            foreach(string property in new[]{"basis_x","basis_y","flip_x","flip_y","yaw_up_down","yaw_left_right","keep_aspect"})
                if(sourceProperties.TryGetValue(property,out var value))blankProperties[property]=value;
            state.Set("artwork",art);state.Set("title","Empty");
        }
        begin(owner);states.Add(state);Dict(owner,"edit_states")[item.Get("id")]=state.Get("id");owner.Set("pixel_mask",default(Variant));Dict(owner,"pixel_reference").Clear();commit(owner,"Create state");return state;
    }
    public void delete_state(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before deleting a state.");return;}
        var item = primary(owner);
        var state = active_state(owner, item);
        if (item == null || state == null || item.Get("locked").AsBool()) return;
        using var states = item.Get("states").AsGodotArray();
        if (states.Count < 2)
        {
            owner.Set("message", "Keep at least one state per component.");
            return;
        }

        begin(owner);
        states.Remove(state);
        using var keys = item.Get("keys").AsGodotArray();
        using var selectedKeys = Array(owner, "selected_keys");
        string id = state.Get("id").AsString();
        for (int index = keys.Count - 1; index >= 0; index--)
        {
            var key = keys[index].AsGodotObject();
            if (key.Get("state_id").AsString() != id) continue;
            selectedKeys.Remove(key.Get("id"));
            keys.RemoveAt(index);
        }
        PromoteSelectedKeyComponent(owner, selectedKeys);
        var fallback = item.Get("default_state_id");
        if (fallback.AsString() == id)
        {
            fallback = states[0].AsGodotObject().Get("id");
            item.Set("default_state_id", fallback);
        }
        Dict(owner, "edit_states")[item.Get("id")] = fallback;
        // Pixel masks and their reference image belong to the state that was
        // being edited. Do not carry them onto the fallback state's artwork.
        owner.Set("pixel_mask", default(Variant));
        Dict(owner, "pixel_reference").Clear();
        commit(owner, "Delete state and its keys");
    }
    public void insert_key(RefCounted owner){if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before inserting a key.");return;}var item=primary(owner);var state=active_state(owner,item);if(item==null||state==null||item.Get("locked").AsBool())return;double time=owner.Get("playhead").AsDouble(),duration=Document(owner).Get("duration").AsDouble();if(!double.IsFinite(time)||!double.IsFinite(duration)||duration<=0||duration>86400||time<0||time>duration){owner.Set("message","The playhead is outside the valid animation duration.");return;}begin(owner);var key=key_at(item,time);if(key==null){key=new KiwiTransformationKey();key.Set("id",NewId());key.Set("time",time);item.Get("keys").AsGodotArray().Add(key);}key.Set("state_id",state.Get("id"));Assign(Array(owner,"selected_keys"),new[]{key.Get("id")});commit(owner,"Insert state key");}
    public void delete_keys(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before deleting keys.");return;}
        using var selected=Array(owner,"selected_keys");
        if(selected.Count==0)return;
        var removable=new Dictionary<Resource,HashSet<string>>();
        foreach(var raw in Components(owner))
        {
            if(raw.AsGodotObject() is not KiwiTransformationComponent item||!GodotObject.IsInstanceValid(item)||item.locked)continue;
            foreach(var value in item.Get("keys").AsGodotArray())
            {
                if(value.AsGodotObject() is not KiwiTransformationKey key||!GodotObject.IsInstanceValid(key))continue;
                string id=key.Get("id").AsString();
                if(Contains(selected,id))
                {
                    if(!removable.TryGetValue(item,out var ids))removable[item]=ids=new HashSet<string>(StringComparer.Ordinal);
                    ids.Add(id);
                }
            }
        }
        if(removable.Count==0){owner.Set("message","No editable selected keys are available to delete.");return;}
        begin(owner);
        foreach(var group in removable)
        {
            using var keys=group.Key.Get("keys").AsGodotArray();
            for(int index=keys.Count-1;index>=0;index--)
            {
                if(keys[index].AsGodotObject() is KiwiTransformationKey key&&group.Value.Contains(key.Get("id").AsString()))
                    keys.RemoveAt(index);
            }
            foreach(string id in group.Value)selected.Remove(id);
        }
        PromoteSelectedKeyComponent(owner, selected);
        commit(owner,"Delete state keys");
    }
    private static void PromoteSelectedKeyComponent(RefCounted owner, GArray selected)
    {
        if (selected.Count > 0)
        {
            string primaryKey = selected[0].AsString();
            foreach (var raw in Components(owner))
            {
                if (raw.AsGodotObject() is not KiwiTransformationComponent component || !GodotObject.IsInstanceValid(component)) continue;
                bool ownsKey = false;
                foreach (var key in component.Get("keys").AsGodotArray())
                    if (key.AsGodotObject() is KiwiTransformationKey frame && GodotObject.IsInstanceValid(frame) && frame.id == primaryKey) { ownsKey = true; break; }
                if (!ownsKey) continue;
                var componentSelection = Array(owner, "selected");
                var componentId = component.Get("id");
                componentSelection.Remove(componentId);
                componentSelection.Add(componentId);
                break;
            }
        }
    }
    public void duplicate_keys(RefCounted owner)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before duplicating keys.");return;}
        using var selected = Array(owner, "selected_keys");
        if (selected.Count == 0) return;
        var originals = new List<(Resource Component, Resource Key, double Time)>();
        var selectedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in selected)
            if(id.VariantType==Variant.Type.String&&!string.IsNullOrEmpty(id.AsString()))selectedIds.Add(id.AsString());
        if(selectedIds.Count==0)return;
        double duration = Document(owner).Get("duration").AsDouble();
        if(!double.IsFinite(duration)||duration<=0||duration>86400){owner.Set("message","The animation duration is invalid.");return;}
        double earliest = duration;
        double latest = 0;
        foreach (var raw in Components(owner))
        {
            var item = raw.As<Resource>();
            if(item is not KiwiTransformationComponent||!GodotObject.IsInstanceValid(item))continue;
            if (item.Get("locked").AsBool()) continue;
            using var keys = item.Get("keys").AsGodotArray();
            foreach (var value in keys)
            {
                var key = value.As<Resource>();
                if(key is not KiwiTransformationKey||!GodotObject.IsInstanceValid(key))continue;
                if (!selectedIds.Contains(key.Get("id").AsString())) continue;
                double time = key.Get("time").AsDouble();
                if(!double.IsFinite(time)||time<0||time>duration){owner.Set("message","A selected key lies outside the animation duration.");return;}
                originals.Add((item, key, time));
                earliest = Math.Min(earliest, time);
                latest = Math.Max(latest, time);
            }
        }
        if (originals.Count == 0)
        {
            owner.Set("message", "No editable selected keys are available to duplicate.");
            return;
        }

        // Keys are validated in one-microsecond buckets. A larger fixed gap
        // incorrectly prevented duplication when a valid neighboring bucket
        // was available near the start or end of the animation.
        const double clearance = .000001;
        double FindOffset(double direction, double room, double preferred)
        {
            double distance = Math.Min(preferred, room);
            // Distinct source keys can straddle a rounding boundary by much
            // less than a microsecond. Translating them by a fractional bucket
            // can make the *copies* overlap each other even when neither lands
            // on an existing key. Check both kinds of collision before editing.
            // Adjacent time buckets can be separated by less than one
            // microsecond near their shared boundary. The collision checks
            // below, rather than a minimum offset, decide whether a placement
            // is valid.
            for (int attempt=0;attempt<1024 && distance > 0 && distance <= room;attempt++)
            {
                double next = distance;
                var targets = new Dictionary<(Resource Component,double Bucket),double>();
                foreach (var original in originals)
                {
                    double target = original.Time + direction * distance;
                    double bucket=Mathf.Snapped(target,.000001);
                    var slot=(original.Component,bucket);
                    if (targets.TryGetValue(slot,out double other))
                    {
                        double boundary=bucket+direction*clearance*.5;
                        double crossing=Math.Min(direction*(boundary-target),direction*(boundary-other));
                        // Move just past the first rounding boundary; a fixed
                        // half-bucket step can repeatedly land in the same
                        // collision pattern for very closely spaced keys.
                        double margin=Math.Max(Math.Abs(Math.BitIncrement(boundary)-boundary),
                            Math.Abs(Math.BitIncrement(distance)-distance))*4;
                        next=Math.Max(next,distance+Math.Max(0,crossing)+margin);
                    }
                    else targets.Add(slot,target);
                    var occupied = key_at(original.Component, target);
                    if (occupied != null)
                        next = Math.Max(next, direction * (occupied.Get("time").AsDouble() - original.Time) + clearance);
                }
                if (next == distance) return direction * distance;
                distance = next;
            }
            return 0;
        }

        // The preferred distance can land on an occupied key at a timeline
        // boundary. Searching only farther away then falls back to a nearly
        // invisible microsecond offset, despite ample room just before it.
        // Walk toward the original keys through the same collision buckets
        // and choose the closest available offset to the preferred one.
        double FindOffsetBelow(double direction, double room, double preferred)
        {
            double distance = Math.Min(preferred, room);
            for (int attempt = 0; attempt < 1024 && distance > 0; attempt++)
            {
                double next = distance;
                var targets = new Dictionary<(Resource Component, double Bucket), double>();
                foreach (var original in originals)
                {
                    double target = original.Time + direction * distance;
                    double bucket = Mathf.Snapped(target, clearance);
                    double boundary = bucket - direction * clearance * .5;
                    double margin = Math.Max(Math.Abs(Math.BitIncrement(boundary) - boundary),
                        Math.Abs(Math.BitIncrement(distance) - distance)) * 4;
                    var slot = (original.Component, bucket);
                    if (targets.TryGetValue(slot, out double other))
                    {
                        double crossing = Math.Min(direction * (target - boundary), direction * (other - boundary));
                        next = Math.Min(next, distance - Math.Max(0, crossing) - margin);
                    }
                    else targets.Add(slot, target);
                    if (key_at(original.Component, target) != null)
                        next = Math.Min(next, direction * (boundary - original.Time) - margin);
                }
                if (next == distance) return direction * distance;
                distance = next;
            }
            return 0;
        }

        double offset = FindOffset(1, duration - latest, .1);
        if (offset == 0) offset = FindOffsetBelow(1, duration - latest, .1);
        if (offset == 0) offset = FindOffset(-1, earliest, .1);
        if (offset == 0) offset = FindOffsetBelow(-1, earliest, .1);
        if (offset == 0) offset = FindOffset(1, duration - latest, clearance);
        if (offset == 0) offset = FindOffset(-1, earliest, clearance);
        if (offset == 0)
        {
            owner.Set("message", "There is no room to duplicate the selected keys together.");
            return;
        }

        begin(owner);
        var copiesByOriginal = new Dictionary<string, Variant>(StringComparer.Ordinal);
        var ownersByOriginal = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var original in originals)
        {
            var copy = original.Key.Call("copy_key", true).As<Resource>();
            copy.Set("time", Math.Clamp(original.Time + offset, 0, duration));
            using var keys = original.Component.Get("keys").AsGodotArray();
            keys.Add(copy);
            string sourceId = original.Key.Get("id").AsString();
            copiesByOriginal[sourceId] = copy.Get("id");
            ownersByOriginal[sourceId] = original.Component.Get("id").AsString();
        }
        // The first selected key is the active one. Preserve that order even
        // when the component list is arranged differently from the selection.
        var chosen = new List<Variant>();
        var selectedComponents = Array(owner, "selected");
        string primaryComponent = "";
        foreach (var id in selected)
        {
            string sourceId = id.AsString();
            if (!copiesByOriginal.TryGetValue(sourceId, out var copyId)) continue;
            chosen.Add(copyId);
            string componentId = ownersByOriginal[sourceId];
            if (primaryComponent.Length == 0) primaryComponent = componentId;
            if (!Contains(selectedComponents, componentId)) selectedComponents.Add(componentId);
        }
        Assign(selected, chosen);
        // Component selection uses the last entry as its primary component.
        if (primaryComponent.Length > 0)
        {
            selectedComponents.Remove(primaryComponent);
            selectedComponents.Add(primaryComponent);
        }
        commit(owner, "Duplicate state keys");
    }
    public void set_duration(RefCounted owner, double value)
    {
        if(Dict(owner,"pending").Count>0){owner.Set("message","Finish the current edit before changing the duration.");return;}
        if (!double.IsFinite(value)) return;
        var document = Document(owner);
        double duration = Math.Clamp(value,.05,86400);
        foreach (var raw in Components(owner))
        {
            var component=raw.AsGodotObject();
            if(component is not KiwiTransformationComponent||!GodotObject.IsInstanceValid(component))continue;
            var native = (KiwiTransformationComponent)component;
            if (double.IsFinite(native.visible_from)) duration = Math.Max(duration, native.visible_from);
            if (double.IsFinite(native.visible_until) && native.visible_until >= 0) duration = Math.Max(duration, native.visible_until);
            foreach (var local in native.local_masks)
                if (local.TryGetValue("time", out var at) && at.VariantType is Variant.Type.Int or Variant.Type.Float && double.IsFinite(at.AsDouble()))
                    duration = Math.Max(duration, at.AsDouble());
            using var keys = component.Get("keys").AsGodotArray();
            foreach (var key in keys)
            {
                var keyObject=key.AsGodotObject();
                if(keyObject is not KiwiTransformationKey||!GodotObject.IsInstanceValid(keyObject))continue;
                double keyTime=keyObject.Get("time").AsDouble();
                if(double.IsFinite(keyTime))duration=Math.Max(duration,keyTime);
            }
        }
        foreach (var raw in document.Get("component_events").AsGodotArray())
        {
            if(raw.VariantType!=Variant.Type.Dictionary)continue;
            var entry=raw.AsGodotDictionary();
            if(!entry.TryGetValue("time",out var eventValue)||eventValue.VariantType is not (Variant.Type.Float or Variant.Type.Int))continue;
            double eventTime=eventValue.AsDouble();
            if(double.IsFinite(eventTime))duration=Math.Max(duration,eventTime);
        }
        if(duration>86400)
        {
            owner.Set("message","A keyframe or transfer lies beyond the maximum animation duration.");
            return;
        }
        if (duration == document.Get("duration").AsDouble()) return;

        begin(owner);
        document.Set("duration", duration);
        ClampPlayhead(owner);
        commit(owner, "Animation duration");
    }

    private static void ClampPlayhead(RefCounted owner)
    {
        double time = owner.Get("playhead").AsDouble();
        owner.Set("playhead", double.IsFinite(time)
            ? Math.Clamp(time, 0, Document(owner).Get("duration").AsDouble())
            : 0.0);
    }
}
