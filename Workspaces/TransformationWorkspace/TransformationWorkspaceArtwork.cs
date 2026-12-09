using Godot;
using System;
using System.Collections.Generic;

public partial class TransformationWorkspaceOperations
{
    private static bool Locked(Control owner)=>Session(owner).Call("primary").As<Resource>() is not Resource item||item.Get("locked").AsBool();
    private static void Status(Control owner,string text)=>Item<Label>(owner,"status").Text=text;
    private static byte PixelByte(float value)=>(byte)Mathf.Clamp(Mathf.RoundToInt(value*255f),0,255);
    internal static float ExtractionRemainder(float sourceAlpha,float extractedAlpha,float opacity)
    {
        float uncovered=1-extractedAlpha*opacity;
        return uncovered>0?Mathf.Clamp((sourceAlpha-extractedAlpha)/uncovered,0,1):0;
    }
    internal static Rect2 ShapePixelBounds(ImageLayerProjection projection,Transform2D frame,Vector2 dimensions,Vector2I imageSize,Rect2 bounds)
    {
        var full=new Rect2(Vector2.Zero,(Vector2)imageSize);
        var polygon=new List<Vector2>();
        foreach(var corner in new[]{Vector2.Zero,new Vector2(dimensions.X,0),dimensions,new Vector2(0,dimensions.Y)})
        {
            var projected=frame*projection.Project(corner,new Vector2(-1,-1));
            if(!projected.IsFinite())return full;
            polygon.Add(projected);
        }
        // Clip the projected artwork to the shape before inverting its
        // perspective. Inverting the shape's off-layer corners can cross the
        // projection horizon and miss pixels on the layer entirely.
        for(int side=0;side<4;side++)
        {
            if(polygon.Count==0)return new Rect2();
            bool Inside(Vector2 p)=>side switch {0=>p.X>=bounds.Position.X,1=>p.X<=bounds.End.X,2=>p.Y>=bounds.Position.Y,_=>p.Y<=bounds.End.Y};
            float Axis(Vector2 p)=>side<2?p.X:p.Y;
            float edge=side switch {0=>bounds.Position.X,1=>bounds.End.X,2=>bounds.Position.Y,_=>bounds.End.Y};
            var clipped=new List<Vector2>();var previous=polygon[polygon.Count-1];bool previousInside=Inside(previous);
            foreach(var current in polygon)
            {
                bool currentInside=Inside(current);
                if(currentInside!=previousInside)
                {
                    float span=Axis(current)-Axis(previous);
                    if(span==0||!float.IsFinite(span))return full;
                    var crossing=previous.Lerp(current,(edge-Axis(previous))/span);
                    if(!crossing.IsFinite())return full;
                    clipped.Add(crossing);
                }
                if(currentInside)clipped.Add(current);
                previous=current;previousInside=currentInside;
            }
            polygon=clipped;
        }
        if(polygon.Count==0)return new Rect2();
        var inverse=frame.AffineInverse();var scale=dimensions/(Vector2)imageSize;
        Vector2 minimum=new(float.PositiveInfinity,float.PositiveInfinity),maximum=new(float.NegativeInfinity,float.NegativeInfinity);
        foreach(var point in polygon)
        {
            var pixel=projection.Unproject(inverse*point)/scale;
            if(!pixel.IsFinite())return full;
            minimum=minimum.Min(pixel);maximum=maximum.Max(pixel);
        }
        // Include a one-pixel margin for floating-point error at clipped edges.
        return new Rect2(minimum-Vector2.One,maximum-minimum+Vector2.One*2).Intersection(full);
    }
    private sealed class SelectionSampler
    {
        private readonly KiwiTransformationCanvas _canvas;
        private readonly byte[]? _pixels;
        private readonly int _width, _height;
        private readonly Transform2D _inverse;
        public SelectionSampler(KiwiTransformationCanvas canvas)
        {
            _canvas=canvas;_inverse=canvas.selection_inverse;
            if(canvas.selection is not { } mask||canvas._has_selection_warp(true))return;
            _width=mask.GetWidth();_height=mask.GetHeight();
            if(mask.GetFormat()==Image.Format.Rgba8)_pixels=mask.GetData();
            else
            {
                using var copy=(Image)mask.Duplicate();copy.Convert(Image.Format.Rgba8);
                _pixels=copy.GetData();
            }
        }
        public float Coverage(Vector2 point)
        {
            if(!point.IsFinite())return 0;
            if(_pixels==null)return Mathf.Clamp((float)_canvas.selection_coverage(point),0,1);
            var at=(_inverse*point).Floor();
            if(!at.IsFinite()||at.X<0||at.Y<0||at.X>=_width||at.Y>=_height)return 0;
            return _pixels[((int)at.Y*_width+(int)at.X)*4+3]/255f;
        }
    }
    public void shape_created(Control owner,string kind,Rect2 bounds)
    {
        var state=Active(owner);if(kind!="shape"||state==null||Locked(owner)||Flag(owner,"previewing"))return;
        if(Session(owner).Get("pending").AsGodotDictionary().Count>0)
        {Status(owner,"Finish the current edit before drawing a shape.");return;}
        var canvas=Item<KiwiTransformationCanvas>(owner,"canvas");
        if(canvas.paint_selection_only&&canvas.selection==null){Status(owner,"Select pixels first, or turn off Selection only.");return;}
        var art=state.Get("artwork").As<Resource>();if(!GodotObject.IsInstanceValid(art)){Status(owner,"This state has no usable artwork to draw on.");return;}using var image=art!.Get("texture").As<Texture2D>()?.GetImage();
        if(image==null||image.IsEmpty()){Status(owner,"This state has no usable artwork to draw on.");return;}
        image.Convert(Image.Format.Rgba8);var frame=art.Call("local_transform").AsTransform2D();var dimensions=art.Get("dimensions").AsVector2();
        if(!frame.IsFinite()||!float.IsFinite(frame.Determinant())||Math.Abs(frame.Determinant())<1e-10||!dimensions.IsFinite()||Math.Abs(dimensions.X)<1e-6f||Math.Abs(dimensions.Y)<1e-6f){Status(owner,"The state transform or dimensions are invalid.");return;}
        var scale=dimensions/(Vector2)image.GetSize();if(bounds.Size.X<=0||bounds.Size.Y<=0)return;
        var projection=new ImageLayerProjection(art);
        var region=ShapePixelBounds(projection,frame,dimensions,image.GetSize(),bounds);
        string shape=owner.Get("shape_kind").AsString();var color=canvas.color;
        int width=image.GetWidth(),height=image.GetHeight();byte[] pixels=image.GetData();bool changed=false;
        var selection=canvas.paint_selection_only?new SelectionSampler(canvas):null;
        for(int y=Math.Max(0,(int)Math.Floor(region.Position.Y));y<Math.Min(height,(int)Math.Ceiling(region.End.Y));y++)
        for(int x=Math.Max(0,(int)Math.Floor(region.Position.X));x<Math.Min(width,(int)Math.Ceiling(region.End.X));x++)
        {
            var point=frame*projection.Project(new Vector2(x+.5f,y+.5f)*scale,new Vector2(-1,-1));if(!point.IsFinite()||!bounds.HasPoint(point))continue;
            if(shape=="ellipse"&&((point-bounds.GetCenter())/(bounds.Size*.5f)).LengthSquared()>1)continue;
            var paint=color;if(selection!=null)paint.A*=selection.Coverage(point);
            if(paint.A<=0)continue;
            int offset=(y*width+x)*4;var previous=new Color(pixels[offset]/255f,pixels[offset+1]/255f,pixels[offset+2]/255f,pixels[offset+3]/255f);
            var next=previous.Blend(paint);byte red=PixelByte(next.R),green=PixelByte(next.G),blue=PixelByte(next.B),alpha=PixelByte(next.A);
            if(pixels[offset]==red&&pixels[offset+1]==green&&pixels[offset+2]==blue&&pixels[offset+3]==alpha)continue;
            pixels[offset]=red;pixels[offset+1]=green;pixels[offset+2]=blue;pixels[offset+3]=alpha;changed=true;
        }
        if(!changed)return;
        image.SetData(width,height,false,Image.Format.Rgba8,pixels);
        var session=Session(owner);session.Call("begin");art.Set("texture",ImageTexture.CreateFromImage(image));state.Set("revision",state.Get("revision").AsInt64()+1);session.Call("commit","Draw "+shape);
    }
    public void extract_selection(Control owner)
    {
        finish_pending(owner);if(Session(owner).Get("pending").AsGodotDictionary().Count>0){Status(owner,"Finish the current edit before extracting pixels.");return;}var state=Active(owner);var item=Session(owner).Call("primary").As<Resource>();var canvas=Item<KiwiTransformationCanvas>(owner,"canvas");if(state==null||item==null||item.Get("locked").AsBool()||canvas.Get("selection").As<Image>()==null){Status(owner,"Select pixels on an unlocked drawing first.");return;}var art=state.Get("artwork").As<Resource>();if(!GodotObject.IsInstanceValid(art)){Status(owner,"The source state has no usable artwork.");return;}using var old=art!.Get("texture").As<Texture2D>()?.GetImage();if(old==null||old.IsEmpty()){Status(owner,"The source state has no usable artwork.");return;}if((long)old.GetWidth()*old.GetHeight()>16_777_216){Status(owner,"Selection extraction is limited to 16 megapixels to protect memory.");return;}old.Convert(Image.Format.Rgba8);var dimensions=art.Get("dimensions").AsVector2();var frame=art.Call("local_transform").AsTransform2D();if(!dimensions.IsFinite()||Math.Abs(dimensions.X)<1e-6f||Math.Abs(dimensions.Y)<1e-6f||!frame.IsFinite()||!float.IsFinite(frame.Determinant())||Math.Abs(frame.Determinant())<1e-10){Status(owner,"The artwork transform is invalid; reset its size or rotation before extracting pixels.");return;}var scale=dimensions/(Vector2)old.GetSize();float opacity = art.Get("opacity").AsSingle();
        int width=old.GetWidth(),height=old.GetHeight();var keptData=old.GetData();var cutData=(byte[])keptData.Clone();
        var selection=new SelectionSampler(canvas);var projection=new ImageLayerProjection(art);bool anyVisible=false;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float coverage = selection.Coverage(frame * projection.Project(new Vector2(x + .5f, y + .5f) * scale,new Vector2(-1,-1)));
            int alpha=(y*width+x)*4+3;float sourceAlpha=keptData[alpha]/255f,cutAlpha=sourceAlpha*coverage;
            // Solve source-over for the remaining alpha since the cut is placed above it.
            keptData[alpha]=PixelByte(ExtractionRemainder(sourceAlpha,cutAlpha,opacity));
            cutData[alpha]=PixelByte(cutAlpha);anyVisible|=cutData[alpha]>0;
        }
        // Live-painted regions are rendered separately from the base raster.
        // A component may therefore be visibly painted even when every base
        // pixel is transparent. Check those regions before rejecting the cut.
        if(!anyVisible)anyVisible=HasSelectedLivePaint(art,frame,selection);
        if(!anyVisible){Status(owner,"The selection contains no visible pixels.");return;}
        old.SetData(width,height,false,Image.Format.Rgba8,keptData);using var extracted=Image.CreateFromData(width,height,false,Image.Format.Rgba8,cutData);
        using var resources=new TransformationResourceOperations();var extractedTexture=ImageTexture.CreateFromImage(extracted);var copy=resources.MakeComponent((Vector2I)item.Get("base_size").AsVector2(),"Extracted drawing",extractedTexture);copy.Set("base_size",item.Get("base_size"));var copiedState=copy.Get("states").AsGodotArray()[0].AsGodotObject();var copiedArt=art.Call("copy_layer").As<Resource>();copiedArt.Set("id",copy.Get("id"));copiedArt.Set("texture",extractedTexture);copiedArt.Set("paint_base",extractedTexture);copiedState.Set("artwork",copiedArt);copiedState.Set("pivot",state.Get("pivot"));var session=Session(owner);session.Call("begin");var remainingTexture=ImageTexture.CreateFromImage(old);var originalTexture=art.Get("texture").As<Texture2D>();var paintBase=art.Get("paint_base").As<Texture2D>();art.Set("texture",remainingTexture);if(paintBase==null||paintBase==originalTexture)art.Set("paint_base",remainingTexture);SplitLivePaint(art,copiedArt,frame,selection,opacity);state.Set("revision",state.Get("revision").AsInt64()+1);using var components = Document(owner).Get("components").AsGodotArray();
        components.Insert(components.IndexOf(item) + 1, copy);
        using var selected = session.Get("selected").AsGodotArray();
        selected.Clear();
        selected.Add(copy.Get("id"));
        session.Get("selected_keys").AsGodotArray().Clear();
        ClearArtworkSelection(session);
        session.Call("commit", "Extract selected pixels");
    }
    private static bool HasSelectedLivePaint(Resource source,Transform2D frame,SelectionSampler selection)
    {
        var projection=new ImageLayerProjection(source);
        foreach(var raw in source.Get("live_paint").AsGodotArray())
        {
            if(raw.AsGodotObject() is not Resource region||!GodotObject.IsInstanceValid(region))continue;
            string field=region.Get("template_id").AsString().Length>0?"coverage":"raster";
            var texture=region.Get(field).As<Texture2D>();
            if(texture==null||!GodotObject.IsInstanceValid(texture))continue;
            using var image=texture.GetImage();
            if(image==null||image.IsEmpty())continue;
            image.Convert(Image.Format.Rgba8);
            int width=image.GetWidth(),height=image.GetHeight();
            var pixels=image.GetData();
            var scale=source.Get("dimensions").AsVector2()/(Vector2)image.GetSize();
            var bounds=image.GetUsedRect();
            for(int y=bounds.Position.Y;y<bounds.End.Y;y++)
            for(int x=bounds.Position.X;x<bounds.End.X;x++)
                if(PixelByte(pixels[(y*width+x)*4+3]/255f*selection.Coverage(frame*projection.Project(new Vector2(x+.5f,y+.5f)*scale,new Vector2(-1,-1))))>0)
                    return true;
        }
        return false;
    }
    private static void SplitLivePaint(Resource source,Resource extracted,Transform2D frame,SelectionSampler selection,float opacity)
    {
        var projection=new ImageLayerProjection(source);var originalRegions=source.Get("live_paint").AsGodotArray();var extractedRegions=extracted.Get("live_paint").AsGodotArray();int count=Math.Min(originalRegions.Count,extractedRegions.Count);
        for(int index=0;index<count;index++)
        {
            var original=originalRegions[index].As<Resource>();var moved=extractedRegions[index].As<Resource>();string field=original.Get("template_id").AsString().Length>0?"coverage":"raster";var texture=original.Get(field).As<Texture2D>();if(texture==null)continue;
            using var input=texture.GetImage();if(input==null||input.IsEmpty())continue;input.Convert(Image.Format.Rgba8);int width=input.GetWidth(),height=input.GetHeight();var remaining=input.GetData();var movedPixels=(byte[])remaining.Clone();var layerScale=source.Get("dimensions").AsVector2()/(Vector2)input.GetSize();
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)
            {
                var point=frame*projection.Project(new Vector2(x+.5f,y+.5f)*layerScale,new Vector2(-1,-1));float coverage=selection.Coverage(point);int alpha=(y*width+x)*4+3;float sourceAlpha=remaining[alpha]/255f;float movedAlpha=sourceAlpha*coverage;
                movedPixels[alpha]=PixelByte(movedAlpha);
                // The extracted layer is drawn over the source layer. Solve
                // source-over for its remaining alpha, just as for the base
                // raster, so a soft selection does not fade the paint.
                remaining[alpha]=PixelByte(ExtractionRemainder(sourceAlpha,movedAlpha,opacity));
            }
            input.SetData(width,height,false,Image.Format.Rgba8,remaining);using var selected=Image.CreateFromData(width,height,false,Image.Format.Rgba8,movedPixels);
            original.Set(field,ImageTexture.CreateFromImage(input));moved.Set(field,ImageTexture.CreateFromImage(selected));
        }
    }
    public void detach_at_playhead(Control owner)
    {
        finish_pending(owner);var state=Active(owner);var canvas=Item<KiwiTransformationCanvas>(owner,"canvas");if(state==null||canvas.Get("selection").As<Image>()==null){Status(owner,"Select pixels on a component first.");return;}var art=state.Get("artwork").As<Resource>();using var image=art.Get("texture").As<Texture2D>()?.GetImage();if(image==null||image.IsEmpty()){Status(owner,"The source state has no usable artwork.");return;}
        int width=image.GetWidth(),height=image.GetHeight();if((long)width*height>16_777_216){Status(owner,"Selection extraction is limited to 16 megapixels to protect memory.");return;}
        var frame=art.Call("local_transform").AsTransform2D();var dimensions=art.Get("dimensions").AsVector2();
        if(!frame.IsFinite()||!float.IsFinite(frame.Determinant())||Math.Abs(frame.Determinant())<1e-10||
            !dimensions.IsFinite()||Math.Abs(dimensions.X)<1e-6f||Math.Abs(dimensions.Y)<1e-6f)
        {Status(owner,"The artwork transform is invalid; reset its size or rotation before detaching pixels.");return;}
        var pixels=new byte[width*height*4];var scale=dimensions/(Vector2)image.GetSize();var selection=new SelectionSampler(canvas);var projection=new ImageLayerProjection(art);
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){int offset=(y*width+x)*4;pixels[offset]=pixels[offset+1]=pixels[offset+2]=255;pixels[offset+3]=PixelByte(selection.Coverage(frame*projection.Project(new Vector2(x+.5f,y+.5f)*scale,new Vector2(-1,-1))));}
        using var mask=Image.CreateFromData(width,height,false,Image.Format.Rgba8,pixels);
        var session=Session(owner);var item=session.Call("primary").As<Resource>();
        if(item!=null)
        {
            using var sample=session.Call("sampled",item,session.Get("playhead")).AsGodotDictionary();
            var first=sample["a"].As<Resource>();var last=sample["b"].As<Resource>();
            if(first!=null&&last!=null&&first!=last&&sample["t"].AsDouble()>.00001)
            {
                if(first.Get("id").AsString()!=state.Get("id").AsString())
                {Status(owner,"Select pixels in the outgoing state before detaching at this time.");return;}
                var job=new TransformationWorkspaceJob {detach_mask=(Image)mask.Duplicate()};
                owner.AddChild(job);job.start(owner,"detach",item.Get("id").AsString());return;
            }
        }
        using var events=new TransformationComponentEvents();string message=events.detach(session,mask);if(message.Length>0)Status(owner,message);else{seek(owner,session.Get("playhead").AsDouble());Status(owner,"Region detached at the playhead. Original states are unchanged; edit the new component's states to animate it.");}
    }
    public void import_image(Control owner,string source, bool asComponent = false)
    {
        if (!asComponent && (Active(owner) == null || Locked(owner))) return;
        using var image = Image.LoadFromFile(source);
        if (image == null || image.IsEmpty())
        {
            Status(owner, "This image could not be read.");
            return;
        }
        if (image.GetWidth() > 8192 || image.GetHeight() > 8192 || (long)image.GetWidth() * image.GetHeight() > 16777216)
        {
            Status(owner, "Maximum state artwork is 8192 pixels per side / 16 megapixels.");
            return;
        }

        finish_pending(owner);
        var session = Session(owner);
        if(session.Get("pending").AsGodotDictionary().Count>0)
        {
            Status(owner,"Finish the current edit before importing artwork.");
            return;
        }
        var texture = ImageTexture.CreateFromImage(image);
        edit_mode(owner);
        if (asComponent)
        {
            using var resources = new TransformationResourceOperations();
            var component = resources.MakeComponent(image.GetSize(), source.GetFile().GetBaseName(), texture);
            session.Call("begin");
            Document(owner).Get("components").AsGodotArray().Add(component);
            using var selection = session.Get("selected").AsGodotArray();
            selection.Clear();
            selection.Add(component.Get("id"));
            ClearArtworkSelection(session);
            session.Call("commit", "Import image as component");
            return;
        }

        var active = Active(owner);
        if (active == null || Locked(owner)) return;
        session.Call("begin");
        var activeArtwork = active.Get("artwork").AsGodotObject();
        if(!GodotObject.IsInstanceValid(activeArtwork))
        {
            var component=session.Call("primary").As<Resource>();
            if(component==null){session.Call("cancel");return;}
            // The imported texture replaces the initial blank immediately.
            // Avoid allocating a second full-sized image during recovery.
            var replacement=KiwiImageLayer.create("basic",Vector2I.One);
            replacement.id=component.Get("id").AsString();
            replacement.dimensions=(Vector2)image.GetSize();
            var dimensions=component.Get("base_size").AsVector2();
            if(dimensions.IsFinite()&&dimensions.X>0&&dimensions.Y>0)replacement.dimensions=dimensions;
            active.Set("artwork",replacement);
            activeArtwork=replacement;
        }
        activeArtwork!.Set("texture", texture);
        activeArtwork.Set("paint_base", texture);
        // Loading replaces the state's drawing. Paint regions from its former
        // artwork must not remain overlaid on the newly imported image.
        activeArtwork.Get("live_paint").AsGodotArray().Clear();
        active.Set("revision", active.Get("revision").AsInt64() + 1);
        ClearArtworkSelection(session);
        session.Call("commit", "Load state artwork");
        QueuePixelSource(owner);
    }

    public void import_dropped_images(Control owner, string[] paths, Vector2 position)
    {
        if (paths.Length == 0 || !position.IsFinite()) return;
        finish_pending(owner);
        var session = Session(owner);
        if (session.Get("pending").AsGodotDictionary().Count > 0)
        {
            Status(owner, "Finish the current edit before importing artwork.");
            return;
        }

        // Prepare the images before opening the transaction: unreadable files
        // must not leave an empty undo step or replace existing artwork.
        var components = new List<Resource>();
        int skipped = 0;
        using var resources = new TransformationResourceOperations();
        foreach (string path in paths)
        {
            using var image = Image.LoadFromFile(path);
            if (image == null || image.IsEmpty() || image.GetWidth() > 8192 || image.GetHeight() > 8192 ||
                (long)image.GetWidth() * image.GetHeight() > 16777216)
            {
                skipped++;
                continue;
            }
            var texture = ImageTexture.CreateFromImage(image);
            var component = resources.MakeComponent(image.GetSize(), path.GetFile().GetBaseName(), texture);
            var state = component.Get("states").AsGodotArray()[0].As<Resource>();
            var artwork = state.Get("artwork").AsGodotObject();
            var offset = new Vector2(components.Count * 20, components.Count * 20);
            artwork.Set("position", position - (Vector2)image.GetSize() * .5f + offset);
            components.Add(component);
        }
        if (components.Count == 0)
        {
            Status(owner, "No readable images were dropped. Images are limited to 8192 pixels per side and 16 megapixels.");
            return;
        }

        edit_mode(owner);
        session.Call("begin");
        using var destination = Document(owner).Get("components").AsGodotArray();
        using var selection = session.Get("selected").AsGodotArray();
        selection.Clear();
        foreach (var component in components)
        {
            destination.Add(component);
            selection.Add(component.Get("id"));
        }
        ClearArtworkSelection(session);
        session.Call("commit", components.Count == 1 ? "Drop image component" : "Drop image components");
        Status(owner, skipped > 0 ? $"Imported {components.Count} image(s); skipped {skipped} unreadable or oversized file(s)." :
            $"Imported {components.Count} image component(s).");
    }

    private static void ClearArtworkSelection(RefCounted session)
    {
        session.Set("pixel_mask", default(Variant));
        using var reference = session.Get("pixel_reference").AsGodotDictionary();
        reference.Clear();
    }
    public void add_reveal_point(Control owner,Vector2 value){var selected=selected_key(owner);if(selected.Count==0){Status(owner,"Select the outgoing keyframe first.");return;}ChangeKeys(owner,"Reveal path point",(item,key)=>{var points=new List<Vector2>(key.Get("reveal_path").AsVector2Array());if(points.Count>=64)return;points.Add(value);key.Set("reveal_path",points.ToArray());key.Set("mode","Grow / Reveal");key.Set("reveal_mode","Path");});}
    private void EditRevealPoint(Control owner, int index, Vector2? position, bool insert = false)
    {
        using var selected = selected_key(owner);
        if (selected.Count == 0) return;
        var active = selected["key"].AsGodotObject();
        ChangeKeys(owner, insert ? "Insert reveal path point" : position.HasValue ? "Move reveal path point" : "Remove reveal path point", (_, key) =>
        {
            if (key != active) return;
            var path = new List<Vector2>(key.Get("reveal_path").AsVector2Array());
            if ((uint)index >= (uint)path.Count) return;
            if (insert)
            {
                if (position is { } inserted && path.Count < 64) path.Insert(index, inserted);
            }
            else if (position is { } point) path[index] = point;
            else path.RemoveAt(index);
            key.Set("reveal_path", path.ToArray());
        });
    }
    public void remove_component_event(Control owner, string id)
    {
        var document = Document(owner);
        using var events = document.Get("component_events").AsGodotArray();
        var unavailable = new HashSet<string>();
        foreach (var raw in events)
        {
            using var entry = raw.AsGodotDictionary();
            if (entry["id"].AsString() != id) continue;
            unavailable.Add(entry["target"].AsString());
            break;
        }
        if (unavailable.Count == 0) return;

        var session = Session(owner);
        session.Call("begin");
        int removed = TransformationComponentEvents.RemoveDependentTransfers(document, unavailable);
        session.Call("commit", removed == 1 ? "Delete component event" : "Delete dependent component events");
    }
}
