using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationComponentEvents : RefCounted
{
    internal static int RemoveDependentTransfers(Resource document, HashSet<string> unavailable)
    {
        using var events = document.Get("component_events").AsGodotArray();
        int removed = 0;
        bool expanded;
        do
        {
            expanded = false;
            for (int index = events.Count - 1; index >= 0; index--)
            {
                using var entry = events[index].AsGodotDictionary();
                string target = entry["target"].AsString();
                if (!unavailable.Contains(target)
                    && !Array.Exists(entry["sources"].AsStringArray(), unavailable.Contains)) continue;
                expanded |= unavailable.Add(target);
                events.RemoveAt(index);
                removed++;
            }
        }
        while (expanded);

        foreach (string target in unavailable)
            document.Call("component", target).AsGodotObject()?.Set("visible", false);
        return removed;
    }
    private static Resource Document(RefCounted session)=>session.Get("document").As<Resource>();
    private static Resource? Component(RefCounted session,string id)=>Document(session).Call("component",id).As<Resource>();
    private static string NewId()=>ActorData.new_id();
    private static Resource Born(Resource target,double at){var key=new KiwiTransformationKey();key.Set("id",NewId());key.Set("time",at);key.Set("state_id",target.Get("default_state_id"));target.Get("keys").AsGodotArray().Add(key);return key;}
    private static void Select(RefCounted session,Resource target)
    {
        var selected=session.Get("selected").AsGodotArray();selected.Clear();selected.Add(target.Get("id"));
        // Keys and pixel selections belong to the source component. Leaving
        // them active after selecting the newly born component can target the
        // old track or apply a mask in the wrong coordinate space.
        session.Get("selected_keys").AsGodotArray().Clear();
        session.Set("pixel_mask",default(Variant));
        session.Get("pixel_reference").AsGodotDictionary().Clear();
    }
    private static bool MaskLivePaint(GodotObject artwork, Image selection, out bool anyVisible)
    {
        anyVisible=false;
        // The copied layer retains editable live-paint regions. Mask those as
        // well as its base texture, otherwise detached material strokes appear
        // outside the selected region when the layer is opened for editing.
        foreach(var value in artwork.Get("live_paint").AsGodotArray())
        {
            var region=value.AsGodotObject();
            if(region==null||!GodotObject.IsInstanceValid(region))return false;
            string field=region.Get("template_id").AsString().Length>0?"coverage":"raster";
            var source=region.Get(field).As<Texture2D>();
            if(source==null)continue;
            using var image=source.GetImage();
            if(image==null||image.IsEmpty())return false;
            using var resized=(Image)selection.Duplicate();
            if(resized.GetSize()!=image.GetSize())resized.Resize(image.GetWidth(),image.GetHeight(),Image.Interpolation.Bilinear);
            image.Convert(Image.Format.Rgba8);resized.Convert(Image.Format.Rgba8);
            if(image.GetFormat()!=Image.Format.Rgba8||resized.GetFormat()!=Image.Format.Rgba8)return false;
            byte[] pixels=image.GetData(),mask=resized.GetData();
            if(pixels.Length!=mask.Length)return false;
            for(int offset=3;offset<pixels.Length;offset+=4)
            {
                pixels[offset]=(byte)((pixels[offset]*mask[offset]+127)/255);
                anyVisible|=pixels[offset]>0;
            }
            image.SetData(image.GetWidth(),image.GetHeight(),false,Image.Format.Rgba8,pixels);
            region.Set(field,ImageTexture.CreateFromImage(image));
        }
        return true;
    }
    public string check_time(RefCounted session,string[] ids,double at)
    {
        if(session.Get("pending").AsGodotDictionary().Count>0)
            return "Finish the current edit before splitting or merging components.";
        var document=Document(session);
        double duration=document.Get("duration").AsDouble();
        if(!double.IsFinite(duration)||duration<=0||duration>86400||!double.IsFinite(at)||at<0||at>duration)
            return "Transfer time is outside the animation.";
        var seen=new HashSet<string>();
        foreach(string id in ids)
        {
            if(string.IsNullOrEmpty(id)||Component(session,id) is not KiwiTransformationComponent component)
                return "A transfer source is unavailable.";
            if(!component.visible||at<component.visible_from||component.visible_until>=0&&at>=component.visible_until)
                return "This component is not visible at the playhead.";
            if(!seen.Add(id))return "A transfer cannot contain duplicate sources.";
            foreach(var raw in document.Get("component_events").AsGodotArray())
            {
                using var entry=raw.AsGodotDictionary();
                double eventTime=entry["time"].AsDouble();
                if(entry["target"].AsString()==id&&eventTime>at)
                    return "A transfer cannot occur before its source component is born.";
                if(entry["kind"].AsString()=="Merge"&&eventTime<=at&&Array.IndexOf(entry["sources"].AsStringArray(),id)>=0)
                    return "This component has already been merged at the playhead. Select the merged component instead.";
            }
        }
        return "";
    }
    public string detach(RefCounted session,Image? mask)
    {
        var item=session.Call("primary").As<Resource>();var state=session.Call("active_state",default(Variant)).As<Resource>();if(item==null||state==null||item.Get("locked").AsBool()||mask==null||mask.IsEmpty())return "Select an unlocked component and some pixels first.";double time=session.Get("playhead").AsDouble();string id=item.Get("id").AsString();string timeError=check_time(session,new[]{id},time);if(timeError.Length>0)return timeError;var sample=session.Call("sampled",item,time).AsGodotDictionary();
        var first=sample.TryGetValue("a",out var firstValue)?firstValue.AsGodotObject():null;
        var last=sample.TryGetValue("b",out var lastValue)?lastValue.AsGodotObject():null;
        if(first==null||last==null||!GodotObject.IsInstanceValid(first)||!GodotObject.IsInstanceValid(last))
            return "The component has no valid state at the playhead.";
        if(first.Get("id").AsString()!=state.Get("id").AsString()||(first!=last&&sample["t"].AsDouble()>0))return "Detach at an exact state key (or the default state), then choose Edit state.";
        var active=new List<Texture2D>();
        {
            if (item is KiwiTransformationComponent localSource)
                foreach (var local in localSource.local_masks)
                {
                    if (!local.TryGetValue("mask", out var value) || value.VariantType != Variant.Type.Object ||
                        value.AsGodotObject() is not Texture2D localTexture || !GodotObject.IsInstanceValid(localTexture))
                        return "Existing detach mask is unavailable.";
                    active.Add(localTexture);
                }
            foreach(var raw in Document(session).Get("component_events").AsGodotArray())
            {
                var entry=raw.AsGodotDictionary();
                if(entry["kind"].AsString()!="Split"||Array.IndexOf(entry["sources"].AsStringArray(),id)<0)continue;
                if(!entry.TryGetValue("mask",out var maskValue)||maskValue.VariantType!=Variant.Type.Object)
                    return "Existing detach mask is unavailable.";
                var existingMask=maskValue.As<Texture2D>();
                if(existingMask==null||!GodotObject.IsInstanceValid(existingMask))return "Existing detach mask is unavailable.";
                active.Add(existingMask);
            }
            if(active.Count>=TransformationTransferMaskArray.MaximumLayers)return "This component has reached the maximum number of detached regions.";
            int packedWidth=mask.GetWidth(),packedHeight=mask.GetHeight();
            foreach(var prior in active){packedWidth=Math.Max(packedWidth,prior.GetWidth());packedHeight=Math.Max(packedHeight,prior.GetHeight());}
            if(active.Count>=4&&(long)packedWidth*packedHeight*(active.Count+1)>TransformationTransferMaskArray.MaximumBytes)
                return "These detach masks exceed the preview memory limit. Reduce their resolution before adding another region.";
            var sourceArtwork=state.Get("artwork").AsGodotObject();
            if(sourceArtwork==null||!GodotObject.IsInstanceValid(sourceArtwork))return "The source state has no usable artwork.";
            var sourceTexture=sourceArtwork.Get("texture").As<Texture2D>();
            if(sourceTexture==null||!GodotObject.IsInstanceValid(sourceTexture))return "The source state has no usable artwork.";
            using var image=sourceTexture.GetImage();
            if(image==null||image.IsEmpty())return "The source state has no usable artwork.";
            if(image.GetSize()!=mask.GetSize())return "Selection mask does not match this state artwork.";
            image.Convert(Image.Format.Rgba8);
            if(image.GetFormat()!=Image.Format.Rgba8)return "The source artwork cannot be converted to RGBA.";

            // Build the active transfer union once, then edit packed RGBA data.
            // GetPixel/SetPixel inside this full-canvas loop crosses the engine
            // boundary millions of times on large drawings.
            int width=image.GetWidth(),height=image.GetHeight();
            if(width>8192||height>8192||(long)width*height>16777216)
                return "The source artwork exceeds the supported image size.";
            int pixelCount=width*height;
            // Most splits are the first on a component; avoid an entire
            // canvas-sized scratch allocation when there is no prior mask.
            byte[]? occupied=active.Count>0?new byte[pixelCount]:null;
            foreach(var prior in active)
            {
                using var old=prior.GetImage();
                if(old==null||old.IsEmpty())return "Existing detach mask is unavailable.";
                // Transfer masks are sampled with linear filtering by the
                // renderer. Use the same filtering when checking overlap so
                // soft edge pixels cannot be detached a second time after a
                // state changes artwork resolution.
                if(old.GetSize()!=mask.GetSize())old.Resize(width,height,Image.Interpolation.Bilinear);
                old.Convert(Image.Format.Rgba8);
                if(old.GetFormat()!=Image.Format.Rgba8)return "An existing detach mask cannot be converted to RGBA.";
                byte[] oldData=old.GetData();
                if(oldData.LongLength<(long)pixelCount*4)return "An existing detach mask has incomplete pixel data.";
                for(int pixel=0,offset=3;pixel<pixelCount;pixel++,offset+=4)
                    if(oldData[offset]>2)occupied![pixel]=1;
            }

            Image? convertedMask=null;
            Image maskImage=mask;
            if(mask.GetFormat()!=Image.Format.Rgba8)
            {
                convertedMask=(Image)mask.Duplicate();
                convertedMask.Convert(Image.Format.Rgba8);
                maskImage=convertedMask;
            }
            if(maskImage.GetFormat()!=Image.Format.Rgba8){convertedMask?.Dispose();return "The selection mask cannot be converted to RGBA.";}
            byte[] maskData=maskImage.GetData();
            byte[] artwork=image.GetData();
            if(maskData.LongLength<(long)pixelCount*4||artwork.LongLength<(long)pixelCount*4)
            { convertedMask?.Dispose(); return "Artwork or selection mask has incomplete pixel data."; }
            bool anyVisible=false;
            for(int pixel=0,offset=0;pixel<pixelCount;pixel++,offset+=4)
            {
                int amount=maskData[offset+3];
                if(amount>2&&occupied!=null&&occupied[pixel]!=0){convertedMask?.Dispose();return "Detach regions must not overlap an existing transfer, including one later in the timeline.";}
                int alpha=(artwork[offset+3]*amount+127)/255;
                artwork[offset+3]=(byte)alpha;
                anyVisible|=alpha>0;
            }
            convertedMask?.Dispose();
            image.SetData(width,height,false,Image.Format.Rgba8,artwork);
            var texture=ImageTexture.CreateFromImage(image);
            using var resources=new TransformationResourceOperations();
            var child=resources.MakeComponent((Vector2I)item.Get("base_size").AsVector2(),item.Get("title").AsString()+" detached",texture);
            child.Set("base_size",item.Get("base_size"));
            var states=child.Get("states").AsGodotArray();var copied=state.Call("copy_state",true).As<Resource>();
            states[0]=copied;child.Set("default_state_id",copied.Get("id"));
            var art=copied.Get("artwork").AsGodotObject();art.Set("id",child.Get("id"));art.Set("texture",texture);art.Set("paint_base",texture);
            if(!MaskLivePaint(art,mask,out bool liveVisible))return "A live-paint region could not be detached safely.";
            // Live regions remain editable on the detached layer. The
            // animation renderer prepares their combined appearance for
            // display and morph analysis without baking the source regions.
            if(!anyVisible&&!liveVisible)return "The selection contains no visible artwork.";
            // A split at an authored key must inherit that instance's pose,
            // not just the reusable state's default transform.
            if(sample.TryGetValue("key",out var keyValue)&&keyValue.AsGodotObject() is KiwiTransformationKey instance)
                foreach(var pair in instance.transform_overrides)
                {
                    string field=pair.Key.AsString();
                    if(field=="pivot")copied.Set("pivot",pair.Value);
                    else if(field is "position" or "dimensions" or "rotation" or "opacity")art.Set(field,pair.Value);
                }
            var components=Document(session).Get("components").AsGodotArray();
            int sourceIndex=components.IndexOf(item);
            if(sourceIndex<0)return "The source component is no longer available.";
            Born(child,time);session.Call("begin");
            components.Insert(sourceIndex+1,child);
            Document(session).Get("component_events").AsGodotArray().Add(new Settings {["id"]=NewId(),["kind"]="Split",["time"]=time,["sources"]=new[]{id},["target"]=child.Get("id"),["mask"]=ImageTexture.CreateFromImage(mask)});
            Select(session,child);session.Call("commit","Detach region at playhead");return "";
        }
    }
    public string merge(RefCounted session,string[] ids,Image? image,double at)
    {
        if(ids.Length<2||image==null||!image.GetUsedRect().HasArea())return "Choose at least two visible components.";if(image.GetSize()!=Document(session).Get("canvas_size").AsVector2I())return "Merge image must match the full canvas.";string error=check_time(session,ids,at);if(error.Length>0)return error;
        // Earlier merges must not silently invalidate transfers already authored later on.
        foreach(var raw in Document(session).Get("component_events").AsGodotArray())
        {
            var entry=raw.AsGodotDictionary();
            if(entry["time"].AsDouble()<at)continue;
            foreach(string source in entry["sources"].AsStringArray())
                if(Array.IndexOf(ids,source)>=0)return "A selected component is used by a later transfer. Move or remove that transfer first.";
        }
        var components=Document(session).Get("components").AsGodotArray();int highest=-1,lowest=components.Count;foreach(string id in ids){var item=Component(session,id);if(item==null||item.Get("locked").AsBool())return "Unlock the selected components before merging.";int index=components.IndexOf(item);if(index<0)return "A selected component is no longer available.";highest=Math.Max(highest,index);lowest=Math.Min(lowest,index);}if(highest-lowest+1!=ids.Length)return "Select adjacent components so merging cannot change unrelated compositing order.";using var resources=new TransformationResourceOperations();var target=resources.MakeComponent(image.GetSize(),"Merged component",ImageTexture.CreateFromImage(image));Born(target,at);session.Call("begin");components.Insert(highest+1,target);Document(session).Get("component_events").AsGodotArray().Add(new Settings {["id"]=NewId(),["kind"]="Merge",["time"]=at,["sources"]=ids,["target"]=target.Get("id")});Select(session,target);session.Call("commit","Merge components at playhead");return "";
    }

    internal string DetachSampled(RefCounted session, string id, double at, Image selection, Image projected, Image frame)
    {
        var item = Component(session, id);
        if (item == null || item.Get("locked").AsBool()) return "Select an unlocked component first.";
        string error = check_time(session, new[] { id }, at);
        if (error.Length > 0) return error;
        using var sample = session.Call("sampled", item, at).AsGodotDictionary();
        var sourceState = sample.TryGetValue("a", out var sourceValue) ? sourceValue.As<KiwiTransformationState>() : null;
        var sourceTexture = sourceState?.artwork?.texture;
        if (sourceTexture == null || !GodotObject.IsInstanceValid(sourceTexture) ||
            selection.GetSize() != (Vector2I)sourceTexture.GetSize())
            return "The selection does not match the outgoing state artwork.";
        Vector2I canvas = Document(session).Get("canvas_size").AsVector2I();
        if (frame.GetSize() != canvas || projected.GetSize() != canvas || selection.IsEmpty() ||
            (long)canvas.X * canvas.Y > 16777216) return "The captured split image is invalid.";
        if((long)selection.GetWidth()*selection.GetHeight()>16777216)return "The selection exceeds the supported image size.";
        using var convertedMask=selection.GetFormat()==Image.Format.Rgba8?null:(Image)selection.Duplicate();
        convertedMask?.Convert(Image.Format.Rgba8);
        var localMask=convertedMask??selection;
        if(localMask.GetFormat()!=Image.Format.Rgba8)return "The selection mask cannot be converted to RGBA.";
        byte[] selected=localMask.GetData();
        var transfers = Document(session).Get("component_events").AsGodotArray();
        var oldMasks = new List<Texture2D>();
        if (item is KiwiTransformationComponent localSource)
            foreach (var local in localSource.local_masks)
            {
                if (!local.TryGetValue("mask", out var value) || value.VariantType != Variant.Type.Object ||
                    value.AsGodotObject() is not Texture2D texture || !GodotObject.IsInstanceValid(texture))
                    return "An existing detach mask is unavailable.";
                oldMasks.Add(texture);
            }
        foreach (var raw in transfers)
        {
            using var entry = raw.AsGodotDictionary();
            if (entry["kind"].AsString() != "Split" || Array.IndexOf(entry["sources"].AsStringArray(), id) < 0) continue;
            var oldTexture = entry["mask"].As<Texture2D>();
            if (oldTexture == null || !GodotObject.IsInstanceValid(oldTexture)) return "An existing detach mask is unavailable.";
            oldMasks.Add(oldTexture);
        }
        if (oldMasks.Count >= TransformationTransferMaskArray.MaximumLayers) return "This component has reached the maximum number of detached regions.";
        int packedWidth=localMask.GetWidth(),packedHeight=localMask.GetHeight();
        foreach(var prior in oldMasks){packedWidth=Math.Max(packedWidth,prior.GetWidth());packedHeight=Math.Max(packedHeight,prior.GetHeight());}
        if(oldMasks.Count>=4&&(long)packedWidth*packedHeight*(oldMasks.Count+1)>TransformationTransferMaskArray.MaximumBytes)
            return "These detach masks exceed the preview memory limit. Reduce their resolution before adding another region.";
        foreach (var oldTexture in oldMasks)
        {
            using var old = oldTexture.GetImage();
            if (old == null || old.IsEmpty()) return "An existing detach mask is unavailable.";
            if (old.GetSize() != localMask.GetSize()) old.Resize(localMask.GetWidth(), localMask.GetHeight(), Image.Interpolation.Bilinear);
            old.Convert(Image.Format.Rgba8);
            byte[] previous = old.GetData();
            if (previous.Length != selected.Length) return "An existing detach mask is invalid.";
            for (int i = 3; i < selected.Length; i += 4)
                if (selected[i] > 2 && previous[i] > 2) return "Detach regions must not overlap an existing transfer, including one later in the timeline.";
        }
        using var convertedFrame=frame.GetFormat()==Image.Format.Rgba8?null:(Image)frame.Duplicate();
        using var convertedCoverage=projected.GetFormat()==Image.Format.Rgba8?null:(Image)projected.Duplicate();
        convertedFrame?.Convert(Image.Format.Rgba8);convertedCoverage?.Convert(Image.Format.Rgba8);
        var sourceFrame=convertedFrame??frame;var coverage=convertedCoverage??projected;
        if(sourceFrame.GetFormat()!=Image.Format.Rgba8||coverage.GetFormat()!=Image.Format.Rgba8)return "The captured split image cannot be converted to RGBA.";
        byte[] data=sourceFrame.GetData(),mask=coverage.GetData();
        if (data.Length != mask.Length) return "The captured split image is invalid.";
        bool visible = false;
        for (int i = 3; i < data.Length; i += 4)
        {
            data[i] = (byte)((data[i] * mask[i] + 127) / 255);
            visible |= data[i] != 0;
        }
        if (!visible) return "The selection contains no visible artwork at the playhead.";
        using var pixels=Image.CreateFromData(canvas.X,canvas.Y,false,Image.Format.Rgba8,data);
        using var resources = new TransformationResourceOperations();
        var child = resources.MakeComponent(canvas, item.Get("title").AsString() + " detached", ImageTexture.CreateFromImage(pixels));
        Born(child, at);
        var components = Document(session).Get("components").AsGodotArray();
        int index = components.IndexOf(item);
        if (index < 0) return "The source component is no longer available.";
        session.Call("begin");
        components.Insert(index + 1, child);
        transfers.Add(new Settings { ["id"] = NewId(), ["kind"] = "Split", ["time"] = at,
            ["sources"] = new[] { id }, ["target"] = child.Get("id"), ["mask"] = ImageTexture.CreateFromImage(localMask) });
        Select(session, child);
        session.Call("commit", "Detach region at playhead");
        return "";
    }
}
