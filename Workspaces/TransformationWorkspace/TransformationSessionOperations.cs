using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationSessionOperations : RefCounted
{
    private static Resource Document(RefCounted owner)=>owner.Get("document").As<Resource>();
    private static GArray Components(RefCounted owner)=>Document(owner).Get("components").AsGodotArray();
    private static GArray Array(RefCounted owner,string key)=>owner.Get(key).AsGodotArray();
    private static Settings Dict(RefCounted owner,string key)=>owner.Get(key).AsGodotDictionary();
    private static Resource? Component(RefCounted owner,string id)=>Document(owner).Call("component",id).As<Resource>();
    private static bool Contains(GArray values,string id){foreach(var value in values)if(value.AsString()==id)return true;return false;}
    internal static string PrimarySelection(RefCounted owner)
    {
        var selected=owner.Get("selected").AsGodotArray();
        return selected.Count>0?selected[selected.Count-1].AsString():"";
    }
    internal static bool ClearMaskOnPrimaryChange(RefCounted owner,string previous)
    {
        if(PrimarySelection(owner)==previous)return false;
        owner.Set("pixel_mask",default(Variant));
        owner.Get("pixel_reference").AsGodotDictionary().Clear();
        return true;
    }
    private static void Assign(GArray target,IEnumerable<Variant> source){var copy=new List<Variant>(source);target.Clear();foreach(var value in copy)target.Add(value);}
    private static void Changed(RefCounted owner)=>owner.EmitSignal("changed");
    private static string NewId()=>ActorData.new_id();
    public Resource? primary(RefCounted owner){var selected=Array(owner,"selected");return selected.Count>0?Component(owner,selected[selected.Count-1].AsString()):null;}
    public Resource? active_state(RefCounted owner,Resource? item){item??=primary(owner);if(item==null)return null;string id=item.Get("id").AsString();var edits=Dict(owner,"edit_states");var state=item.Call("state_for_id",edits.TryGetValue(id,out var edited)?edited:item.Get("default_state_id")).As<Resource>();return state??item.Call("state_for_id",item.Get("default_state_id")).As<Resource>();}
    public void restore_view_state(RefCounted owner,Settings saved)
    {
        var selected = Array(owner, "selected");
        var selectedKeys = Array(owner, "selected_keys");
        var edits = Dict(owner, "edit_states");
        selected.Clear();
        selectedKeys.Clear();
        edits.Clear();
        bool explicitlyEmptySelection=false;
        if(saved.TryGetValue("selected",out var selection))
        {
            if(selection.VariantType==Variant.Type.PackedStringArray)
            {
                var ids=selection.AsStringArray();
                explicitlyEmptySelection=ids.Length==0;
                foreach(string id in ids)
                    if(Component(owner,id)!=null&&!Contains(selected,id))selected.Add(id);
            }
            else if(selection.VariantType==Variant.Type.Array)
            {
                using var ids=selection.AsGodotArray();
                explicitlyEmptySelection=ids.Count==0;
                foreach(string id in Strings(ids))
                    if(Component(owner,id)!=null&&!Contains(selected,id))selected.Add(id);
            }
        }
        if (saved.TryGetValue("states", out var states) && states.VariantType == Variant.Type.Dictionary)
        {
            var values = states.AsGodotDictionary();
            foreach (var raw in Components(owner))
            {
                if(raw.AsGodotObject() is not KiwiTransformationComponent item||!GodotObject.IsInstanceValid(item))continue;
                string id = item.Get("id").AsString();
                if (values.TryGetValue(id, out var state) && state.VariantType == Variant.Type.String &&
                    item.Call("state_for_id", state).AsGodotObject() != null)
                    edits[id] = state;
            }
        }
        if (saved.TryGetValue("keys", out var keySelection))
        {
            IEnumerable<string> ids = keySelection.VariantType == Variant.Type.PackedStringArray
                ? keySelection.AsStringArray()
                : keySelection.VariantType == Variant.Type.Array
                    ? Strings(keySelection.AsGodotArray())
                    : System.Array.Empty<string>();
            var available = new HashSet<string>(StringComparer.Ordinal);
            foreach (var componentValue in Components(owner))
            {
                if(componentValue.AsGodotObject() is not KiwiTransformationComponent component||!GodotObject.IsInstanceValid(component))continue;
                foreach (var keyValue in component.Get("keys").AsGodotArray())
                {
                    if(keyValue.AsGodotObject() is not KiwiTransformationKey key||!GodotObject.IsInstanceValid(key))continue;
                    string id = key.Get("id").AsString();
                    if (id.Length > 0) available.Add(id);
                }
            }
            // Selection order is meaningful: the first key is the active
            // one used by the key inspector. Keep the saved order instead of
            // rebuilding it in component/track order.
            foreach (string id in ids)
                if (available.Remove(id)) selectedKeys.Add(id);
        }
        double time = 0;
        if (saved.TryGetValue("time", out var value) && value.VariantType is Variant.Type.Float or Variant.Type.Int)
        {
            time = value.AsDouble();
            if (!double.IsFinite(time)) time = 0;
        }
        double duration=Document(owner).Get("duration").AsDouble();
        if(!double.IsFinite(duration)||duration<0)duration=0;
        owner.Set("playhead", Math.Clamp(time, 0, duration));
        // An explicitly empty selection is meaningful workspace state. Only
        // choose a default for older or malformed data without a selection.
        if (!explicitlyEmptySelection && selected.Count == 0 && Components(owner).Count > 0)
            foreach(var raw in Components(owner))
                if(raw.AsGodotObject() is KiwiTransformationComponent item&&GodotObject.IsInstanceValid(item)&&item.id.Length>0)
                {selected.Add(item.id);break;}
    }
    private static IEnumerable<string> Strings(GArray values){foreach(var value in values)if(value.VariantType==Variant.Type.String)yield return value.AsString();}
    private static Variant CopySelectionMask(Variant value)
    {
        if (value.VariantType != Variant.Type.Object || value.AsGodotObject() is not Image image ||
            !GodotObject.IsInstanceValid(image)) return default;
        // Image selection tools edit their mask in place. History must own a
        // separate image, and restore must copy again before the canvas edits
        // it, otherwise undo and redo snapshots are silently overwritten.
        return Variant.From((Image)image.Duplicate());
    }
    public Settings snapshot(RefCounted owner)=>new() {["document"]=Document(owner).Call("snapshot"),["selected"]=Array(owner,"selected").Duplicate(),["states"]=Dict(owner,"edit_states").Duplicate(),["keys"]=Array(owner,"selected_keys").Duplicate(),["mask"]=CopySelectionMask(owner.Get("pixel_mask")),["pixel_reference"]=Dict(owner,"pixel_reference").Duplicate()};
    private Settings SelectionSnapshot(RefCounted owner)=>new() {["selection_only"]=true,["selected"]=Array(owner,"selected").Duplicate(),["states"]=Dict(owner,"edit_states").Duplicate(),["keys"]=Array(owner,"selected_keys").Duplicate(),["mask"]=CopySelectionMask(owner.Get("pixel_mask")),["pixel_reference"]=Dict(owner,"pixel_reference").Duplicate()};
    public void restore(RefCounted owner,Settings state){if(!state.GetValueOrDefault("selection_only",false).AsBool())owner.Set("document",state["document"].AsGodotObject().Call("snapshot"));Assign(Array(owner,"selected"),state["selected"].AsGodotArray());owner.Set("edit_states",state["states"].AsGodotDictionary().Duplicate());Assign(Array(owner,"selected_keys"),state["keys"].AsGodotArray());owner.Set("pixel_mask",state.TryGetValue("mask",out var mask)?CopySelectionMask(mask):default);owner.Set("pixel_reference",state.TryGetValue("pixel_reference",out var reference)?reference.AsGodotDictionary().Duplicate():new Settings());ClampPlayhead(owner);Changed(owner);}
    public void begin(RefCounted owner){if(Dict(owner,"pending").Count==0)owner.Set("pending",snapshot(owner));}
    public void begin_selection(RefCounted owner){if(Dict(owner,"pending").Count==0)owner.Set("pending",SelectionSnapshot(owner));}
    public void cancel(RefCounted owner){var pending=Dict(owner,"pending");if(pending.Count==0)return;owner.Set("pending",new Settings());restore(owner,pending);}
    public void commit(RefCounted owner,string label){var pending=Dict(owner,"pending");if(pending.Count==0)return;bool selectionOnly=pending.GetValueOrDefault("selection_only",false).AsBool();var undo=Array(owner,"undo_stack");undo.Add(new Settings {["before"]=pending,["after"]=selectionOnly?SelectionSnapshot(owner):snapshot(owner),["label"]=label});owner.Set("pending",new Settings());Array(owner,"redo_stack").Clear();while(undo.Count>40)undo.RemoveAt(0);while(undo.Count>1&&history_bytes(owner)>268435456)undo.RemoveAt(0);owner.Set("revision",owner.Get("revision").AsInt64()+1);if(!selectionOnly)owner.Set("dirty",true);Changed(owner);}
    public long history_bytes(RefCounted owner)
    {
        var seen = new HashSet<ulong>();
        var visitedMaterials = new HashSet<ulong>();
        long bytes = 0;
        void CountRaster(Variant value, bool retained)
        {
            if (value.VariantType != Variant.Type.Object) return;
            var raster = value.AsGodotObject();
            if (raster == null || !GodotObject.IsInstanceValid(raster) || !seen.Add(raster.GetInstanceId())) return;
            // These textures are lightweight wrappers around other images.
            // Counting only their visible dimensions misses large atlases,
            // multi-channel canvases, and inactive animation frames retained
            // by the history. Count the referenced images once instead.
            if(raster is AtlasTexture atlas)
            {
                if(atlas.Atlas!=null)CountRaster(Variant.From(atlas.Atlas),retained);
                return;
            }
            if(raster is CanvasTexture canvas)
            {
                if(canvas.DiffuseTexture!=null)CountRaster(Variant.From(canvas.DiffuseTexture),retained);
                if(canvas.NormalTexture!=null)CountRaster(Variant.From(canvas.NormalTexture),retained);
                if(canvas.SpecularTexture!=null)CountRaster(Variant.From(canvas.SpecularTexture),retained);
                return;
            }
#pragma warning disable CS0618 // Existing assets may contain AnimatedTexture.
            if(raster is AnimatedTexture animation)
            {
                for(int frame=0;frame<(int)AnimatedTexture.MaxFrames;frame++)
                    if(animation.GetFrameTexture(frame) is { } frameTexture)CountRaster(Variant.From(frameTexture),retained);
                return;
            }
#pragma warning restore CS0618
            long size = raster switch
            {
                Texture2D texture => (long)texture.GetWidth() * texture.GetHeight() * 4,
                Image image => (long)image.GetWidth() * image.GetHeight() * 4,
                _ => 0
            };
            if (size > 0 && retained) bytes += size;
        }

        void InspectMaterial(GodotObject? material,bool retained)
        {
            while(material!=null && GodotObject.IsInstanceValid(material) && visitedMaterials.Add(material.GetInstanceId()))
            {
                foreach(string property in new[]{"image","mix_mask","coverage","source"})
                    CountRaster(material.Get(property),retained);
                material=material.Get("secondary").AsGodotObject();
            }
        }

        void InspectArtwork(GodotObject artwork, bool retained)
        {
            CountRaster(artwork.Get("texture"), retained);
            CountRaster(artwork.Get("paint_base"), retained);
            CountRaster(artwork.Get("mask"), retained);
            using var properties=artwork.Get("properties").AsGodotDictionary();
            if(properties.TryGetValue("texture_material",out var material) && material.VariantType==Variant.Type.Object)
                InspectMaterial(material.AsGodotObject(),retained);
            using var livePaint = artwork.Get("live_paint").AsGodotArray();
            foreach (var paintRaw in livePaint)
            {
                var paint = paintRaw.AsGodotObject();
                if (paint == null || !GodotObject.IsInstanceValid(paint)) continue;
                CountRaster(paint.Get("coverage"), retained);
                CountRaster(paint.Get("coordinates"), retained);
                CountRaster(paint.Get("raster"), retained);
            }
        }

        void Inspect(Resource document, bool retained)
        {
            // Template images and stroke-coordinate maps can be as large as
            // the artwork itself. Account for them in the history budget so
            // editing live materials does not silently retain unbounded GPU
            // and CPU texture memory in undo snapshots.
            using var templates = document.Get("live_materials").AsGodotArray();
            foreach (var raw in templates)
            {
                var template = raw.AsGodotObject();
                InspectMaterial(template?.Get("material").AsGodotObject(),retained);
            }
            using var components = document.Get("components").AsGodotArray();
            foreach (var raw in components)
            {
                using var localMasks = raw.AsGodotObject().Get("local_masks").AsGodotArray();
                foreach (var localRaw in localMasks)
                {
                    using var local = localRaw.AsGodotDictionary();
                    if (local.TryGetValue("mask", out var localMask)) CountRaster(localMask, retained);
                }
                using var states = raw.AsGodotObject().Get("states").AsGodotArray();
                foreach (var state in states)
                {
                    var artwork = state.AsGodotObject().Get("artwork").AsGodotObject();
                    if (artwork != null && GodotObject.IsInstanceValid(artwork)) InspectArtwork(artwork, retained);
                }
            }
            using var events = document.Get("component_events").AsGodotArray();
            foreach (var raw in events)
            {
                using var entry = raw.AsGodotDictionary();
                if (entry.TryGetValue("mask", out var mask)) CountRaster(mask, retained);
            }
        }

        void InspectReference(Variant value, bool retained)
        {
            if (value.VariantType != Variant.Type.Dictionary) return;
            using var reference = value.AsGodotDictionary();
            foreach (var pair in reference)
            {
                CountRaster(pair.Value, retained);
                // A selection reference can retain a copied image layer even
                // after its source state has changed. Its raster and live
                // paint textures must count toward the undo-memory budget.
                if (pair.Value.VariantType == Variant.Type.Object && pair.Value.AsGodotObject() is KiwiImageLayer layer &&
                    GodotObject.IsInstanceValid(layer)) InspectArtwork(layer, retained);
            }
        }

        Inspect(Document(owner), false);
        CountRaster(owner.Get("pixel_mask"), false);
        InspectReference(owner.Get("pixel_reference"), false);
        foreach (string stackName in new[] { "undo_stack", "redo_stack" })
        {
            using var stack = Array(owner, stackName);
            foreach (var raw in stack)
            {
                using var entry = raw.AsGodotDictionary();
                foreach (string side in new[] { "before", "after" })
                {
                    using var state = entry[side].AsGodotDictionary();
                    if(state.TryGetValue("document",out var savedDocument)&&savedDocument.AsGodotObject() is Resource document)
                        Inspect(document, true);
                    if (state.TryGetValue("mask", out var mask)) CountRaster(mask, true);
                    if (state.TryGetValue("pixel_reference", out var reference)) InspectReference(reference, true);
                }
            }
        }
        return bytes;
    }

    public void undo(RefCounted owner){if(Dict(owner,"pending").Count>0){cancel(owner);return;}Transfer(owner,"undo_stack","redo_stack","before");}
    public void redo(RefCounted owner){if(Dict(owner,"pending").Count>0){cancel(owner);return;}Transfer(owner,"redo_stack","undo_stack","after");}
    private void Transfer(RefCounted owner,string source,string target,string which){var stack=Array(owner,source);if(stack.Count==0)return;var entry=stack[stack.Count-1];stack.RemoveAt(stack.Count-1);Array(owner,target).Add(entry);var state=entry.AsGodotDictionary()[which].AsGodotDictionary();if(!state.GetValueOrDefault("selection_only",false).AsBool())owner.Set("dirty",true);owner.Set("revision",owner.Get("revision").AsInt64()+1);restore(owner,state);}
    public void select(RefCounted owner,string id,bool additive){string previous=PrimarySelection(owner);var selected=Array(owner,"selected");if(!additive)selected.Clear();if(id.Length>0){if(Contains(selected,id)){for(int index=selected.Count-1;index>=0;index--)if(selected[index].AsString()==id)selected.RemoveAt(index);}else selected.Add(id);}ClearMaskOnPrimaryChange(owner,previous);Changed(owner);}
    public Resource? key_at(Resource item,double at)
    {
        if(!double.IsFinite(at))return null;
        double bucket=Mathf.Snapped(at,.000001);
        foreach(var raw in item.Get("keys").AsGodotArray())
        {
            var key=raw.As<Resource>();
            if(key is not KiwiTransformationKey||!GodotObject.IsInstanceValid(key))continue;
            double time=key.Get("time").AsDouble();
            if(double.IsFinite(time)&&Mathf.Snapped(time,.000001)==bucket)return key;
        }
        return null;
    }
    public Settings sampled(Resource item,double time)
    {
        // Sampling runs for every visible component on every preview frame.
        // sorted_keys() duplicates the collection and sorts it each time, even
        // though finding the two keys around the playhead only needs one pass.
        // Scan the authored order directly so playback/scrubbing allocates no
        // temporary key collection and remains correct when keys are unsorted.
        var keys=item.Get("keys").AsGodotArray();
        Resource? first=null,left=null,right=null;
        double firstTime=double.PositiveInfinity,leftTime=double.NegativeInfinity,rightTime=double.PositiveInfinity;
        if(!double.IsFinite(time))time=0;
        foreach(var raw in keys)
        {
            var key=raw.As<Resource>();
            if(key is not KiwiTransformationKey||!GodotObject.IsInstanceValid(key))continue;
            double at=key.Get("time").AsDouble();
            if(!double.IsFinite(at))continue;
            if(at<firstTime){first=key;firstTime=at;}
            if(at<=time&&at>leftTime){left=key;leftTime=at;}
            else if(at>time&&at<rightTime){right=key;rightTime=at;}
        }
        if(first==null)
        {
            var state=item.Call("state_for_id",item.Get("default_state_id"));
            return new Settings {["a"]=state,["b"]=state,["t"]=0.0,["key"]=default(Variant),["next_key"]=default(Variant)};
        }
        left??=first;
        right??=left;
        // Adjacent valid keys can be less than a microsecond apart when they
        // lie on opposite sides of a rounding boundary. Clamping their span to
        // a fixed minimum makes the transition jump at the right-hand key.
        // The scan above guarantees a positive span for two distinct keys.
        double weight=right!=left?Math.Clamp((time-leftTime)/(rightTime-leftTime),0,1):0;
        bool step=left.Get("mode").AsString()=="Step";
        var stateA=item.Call("state_for_id",left.Get("state_id"));
        var stateB=item.Call("state_for_id",right.Get("state_id"));
        // Preserve the last available drawing if a referenced state has
        // disappeared during an edit, rather than dropping the entire preview.
        if(stateA.AsGodotObject()==null)stateA=item.Call("state_for_id",item.Get("default_state_id"));
        if(stateB.AsGodotObject()==null)stateB=stateA;
        if(stateA.AsGodotObject()==null)stateA=stateB;
        return new Settings
        {
            ["a"]=stateA,
            ["b"]=stateB,
            ["t"]=step?Variant.From(0.0):left.Call("progress",weight),
            ["key"]=left,
            ["next_key"]=right
        };
    }
}
