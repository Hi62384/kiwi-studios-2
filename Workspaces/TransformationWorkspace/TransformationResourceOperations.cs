using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationResourceOperations : RefCounted
{
    private static string NewId()=>ActorData.new_id();
    private static Resource New(string name)=>name switch { "transformation_state"=>new KiwiTransformationState(), "transformation_key"=>new KiwiTransformationKey(), "transformation_component"=>new KiwiTransformationComponent(), "transformation_document"=>new KiwiTransformationImage2D(), _=>throw new ArgumentException("Unknown transformation resource: "+name) };
    private static void Copy(Resource first,Resource last,params string[] fields){foreach(string field in fields)last.Set(field,first.Get(field));}
    public Resource? lookup(Resource owner,string field,string id)
    {
        if(string.IsNullOrEmpty(id))return null;
        foreach(var raw in owner.Get(field).AsGodotArray())
        {
            var item=raw.As<Resource>();
            if(item!=null&&GodotObject.IsInstanceValid(item)&&item.Get("id").AsString()==id)return item;
        }
        return null;
    }
    public GArray sorted_keys(Resource owner)
    {
        var source=owner.Get("keys").AsGodotArray();
        var sorted=new List<(Variant Value,double Time,int Order)>();
        for(int index=0;index<source.Count;index++)
        {
            var key=source[index].AsGodotObject();
            if(key is not KiwiTransformationKey||!GodotObject.IsInstanceValid(key))continue;
            double time=key.Get("time").AsDouble();
            if(double.IsFinite(time))sorted.Add((source[index],time,index));
        }
        sorted.Sort((a,b)=>{int comparison=a.Time.CompareTo(b.Time);return comparison!=0?comparison:a.Order.CompareTo(b.Order);});
        var result=new GArray();foreach(var entry in sorted)result.Add(entry.Value);return result;
    }
    public Resource copy_component(Resource owner,bool newIdentity)
    {
        var result=New("transformation_component");Copy(owner,result,"title","visible","locked","base_size","visible_from","visible_until");foreach(var mask in owner.Get("local_masks").AsGodotArray().Duplicate(true))result.Get("local_masks").AsGodotArray().Add(mask);if(newIdentity)detach_component_masks(result);result.Set("id",newIdentity?Variant.From(NewId()):owner.Get("id"));var mapping=new Dictionary<string,string>();foreach(var raw in owner.Get("states").AsGodotArray()){var state=raw.As<Resource>();if(state==null){result.Get("states").AsGodotArray().Add(default(Variant));continue;}var copy=copy_state(state,newIdentity);var artwork=copy.Get("artwork").AsGodotObject();if(artwork!=null)artwork.Set("id",result.Get("id"));mapping[state.Get("id").AsString()]=copy.Get("id").AsString();result.Get("states").AsGodotArray().Add(copy);}string fallback=owner.Get("default_state_id").AsString();result.Set("default_state_id",mapping.TryGetValue(fallback,out var id)?id:fallback);foreach(var raw in owner.Get("keys").AsGodotArray()){var key=raw.As<Resource>();if(key==null){result.Get("keys").AsGodotArray().Add(default(Variant));continue;}var copy=copy_key(key,newIdentity);string stateId=key.Get("state_id").AsString();copy.Set("state_id",mapping.TryGetValue(stateId,out var mapped)?mapped:stateId);result.Get("keys").AsGodotArray().Add(copy);}return result;
    }
    internal static Texture2D? detached_texture(Texture2D? source,Dictionary<ulong,Texture2D> copies)
    {
        if(source==null)return null;
        ulong id=source.GetInstanceId();if(copies.TryGetValue(id,out var existing))return existing;
        // Deep duplication retains externally referenced resources. An atlas
        // can therefore still point at the original mutable image even though
        // the atlas itself was copied. Detach that image as well, while
        // retaining the atlas region and margin instead of baking its pixels.
        if(source is AtlasTexture atlas)
        {
            if(atlas.Duplicate(true) is not AtlasTexture result)return source;
            copies[id]=result;
            result.Atlas=detached_texture(atlas.Atlas,copies);
            return result;
        }
        if(source is CanvasTexture canvas)
        {
            if(canvas.Duplicate(true) is not CanvasTexture result)return source;
            copies[id]=result;
            result.DiffuseTexture=detached_texture(canvas.DiffuseTexture,copies);
            result.NormalTexture=detached_texture(canvas.NormalTexture,copies);
            result.SpecularTexture=detached_texture(canvas.SpecularTexture,copies);
            return result;
        }
#pragma warning disable CS0618 // Preserve existing AnimatedTexture assets, including inactive frames.
        if(source is AnimatedTexture animated)
        {
            if(animated.Duplicate(true) is not AnimatedTexture result)return source;
            copies[id]=result;
            // Inactive frame slots can be enabled later, so isolate them too.
            // The identity cache also preserves deliberately shared frames.
            for(int frame=0;frame<(int)AnimatedTexture.MaxFrames;frame++)
                if(animated.GetFrameTexture(frame) is { } original)
                    result.SetFrameTexture(frame,detached_texture(original,copies));
            return result;
        }
#pragma warning restore CS0618
        if(source is NoiseTexture2D noise)
        {
            if(noise.Duplicate(true) is not NoiseTexture2D result)return source;
            copies[id]=result;
            // Externally saved noise and gradients remain shared by Godot's
            // deep duplicate. Both are editable parts of the drawing state.
            if(noise.Noise!=null)result.Noise=noise.Noise.Duplicate(true) as Noise ?? noise.Noise;
            if(noise.ColorRamp!=null)result.ColorRamp=noise.ColorRamp.Duplicate(true) as Gradient ?? noise.ColorRamp;
            return result;
        }
        if(source is GradientTexture1D gradient1)
        {
            if(gradient1.Duplicate(true) is not GradientTexture1D result)return source;
            copies[id]=result;
            if(gradient1.Gradient!=null)result.Gradient=gradient1.Gradient.Duplicate(true) as Gradient ?? gradient1.Gradient;
            return result;
        }
        if(source is GradientTexture2D gradient2)
        {
            if(gradient2.Duplicate(true) is not GradientTexture2D result)return source;
            copies[id]=result;
            if(gradient2.Gradient!=null)result.Gradient=gradient2.Gradient.Duplicate(true) as Gradient ?? gradient2.Gradient;
            return result;
        }
        // Preserve procedural, animated and atlas texture behavior. Converting
        // those resources to an ImageTexture would freeze their current frame
        // and discard their settings. ImageTexture itself is copied by pixels
        // because its Update method mutates the existing GPU resource.
        if(source is not ImageTexture)
        {
            var resourceCopy=source.Duplicate(true) as Texture2D ?? source;
            copies[id]=resourceCopy;
            return resourceCopy;
        }
        Texture2D copy;
        using var image=source.GetImage();
        if(image!=null&&!image.IsEmpty())
        {
            using var pixels=(Image)image.Duplicate();
            copy=ImageTexture.CreateFromImage(pixels);
        }
        else copy=source.Duplicate(true) as Texture2D ?? source;
        copies[id]=copy;return copy;
    }
    public static void detach_artwork_textures(Resource artwork)
    {
        var copies=new Dictionary<ulong,Texture2D>();
        foreach(string property in new[]{"texture","paint_base","mask"})
            artwork.Set(property,detached_texture(artwork.Get(property).As<Texture2D>(),copies));
        foreach(var raw in artwork.Get("live_paint").AsGodotArray())
        {
            var region=raw.As<Resource>();
            foreach(string property in new[]{"coverage","raster","coordinates"})
                region.Set(property,detached_texture(region.Get(property).As<Texture2D>(),copies));
        }
        var properties=artwork.Get("properties").AsGodotDictionary();
        DetachNestedTextures(properties,copies,0);
        var effects=artwork.Get("effects").AsGodotArray();
        DetachNestedTextures(effects,copies,0);
        if(properties.TryGetValue("texture_material",out var materialValue) &&
            materialValue.VariantType==Variant.Type.Object && materialValue.AsGodotObject() is KiwiTextureMaterial material)
            DetachMaterialTextures(material,copies,new HashSet<ulong>());
    }
    // Layer copies already duplicate their dictionaries and arrays, but Godot
    // retains Resource references inside those containers. Shader-effect
    // uniforms and procedural settings can therefore still share a mutable
    // ImageTexture unless the nested references are detached explicitly.
    private static void DetachNestedTextures(Godot.Collections.Dictionary dictionary,Dictionary<ulong,Texture2D> copies,int depth)
    {
        if(depth>=32)return;
        var keys=new List<Variant>(dictionary.Keys);
        foreach(var key in keys)
        {
            var value=dictionary[key];
            if(value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Texture2D texture)
                dictionary[key]=Variant.From(detached_texture(texture,copies));
            else if(value.VariantType==Variant.Type.Dictionary)
                DetachNestedTextures(value.AsGodotDictionary(),copies,depth+1);
            else if(value.VariantType==Variant.Type.Array)
                DetachNestedTextures(value.AsGodotArray(),copies,depth+1);
        }
    }
    private static void DetachNestedTextures(Godot.Collections.Array array,Dictionary<ulong,Texture2D> copies,int depth)
    {
        if(depth>=32)return;
        for(int i=0;i<array.Count;i++)
        {
            var value=array[i];
            if(value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Texture2D texture)
                array[i]=Variant.From(detached_texture(texture,copies));
            else if(value.VariantType==Variant.Type.Dictionary)
                DetachNestedTextures(value.AsGodotDictionary(),copies,depth+1);
            else if(value.VariantType==Variant.Type.Array)
                DetachNestedTextures(value.AsGodotArray(),copies,depth+1);
        }
    }
    internal static void detach_component_masks(Resource component)
    {
        var copies=new Dictionary<ulong,Texture2D>();
        foreach(var entry in component.Get("local_masks").AsGodotArray())
        {
            if(entry.VariantType!=Variant.Type.Dictionary)continue;
            var mask=entry.AsGodotDictionary();
            if(mask.TryGetValue("mask",out var value)&&value.VariantType==Variant.Type.Object&&
                value.AsGodotObject() is Texture2D texture&&GodotObject.IsInstanceValid(texture))
                mask["mask"]=detached_texture(texture,copies);
        }
    }
    internal static void detach_material_textures(KiwiLiveMaterialTemplate template)
    {
        var copies=new Dictionary<ulong,Texture2D>();
        DetachMaterialTextures(template.material,copies,new HashSet<ulong>());
    }
    private static void DetachMaterialTextures(KiwiTextureMaterial? material,Dictionary<ulong,Texture2D> copies,HashSet<ulong> visited)
    {
        if(material==null||!GodotObject.IsInstanceValid(material)||!visited.Add(material.GetInstanceId()))return;
        material.image=detached_texture(material.image,copies);
        material.mix_mask=detached_texture(material.mix_mask,copies);
        material.coverage=detached_texture(material.coverage,copies);
        material.source=detached_texture(material.source,copies);
        DetachMaterialTextures(material.secondary,copies,visited);
    }
    public Resource copy_state(Resource owner,bool newIdentity)
    {
        var result=New("transformation_state");Copy(owner,result,"title","pivot","revision");result.Set("id",newIdentity?Variant.From(NewId()):owner.Get("id"));var artwork=owner.Get("artwork").AsGodotObject();
        if(artwork!=null)
        {
            var copy=artwork.Call("copy_layer").As<Resource>();
            // New states and components must own their artwork. ImageTexture
            // is mutable: sharing it lets an in-place update to one state
            // change the other state, even though their layers are distinct.
            // Undo snapshots intentionally keep the copy-on-write fast path.
            if(newIdentity&&copy!=null)detach_artwork_textures(copy);
            result.Set("artwork",copy);
        }
        return result;
    }
    public Vector2 anchor(Resource owner)
    {
        var artwork=owner.Get("artwork").As<Resource>();if(!GodotObject.IsInstanceValid(artwork))return Vector2.Zero;
        var dimensions=artwork!.Get("dimensions").AsVector2();
        var point=new ImageLayerProjection(artwork).Project(dimensions*owner.Get("pivot").AsVector2(),new Vector2(-1,-1));
        var anchor=artwork.Call("local_transform").AsTransform2D()*point;
        return anchor.IsFinite()?anchor:Vector2.Zero;
    }
    public Settings settings(Resource owner){string mode=owner.Get("mode").AsString();return new Settings {["alignment"]=owner.Get("alignment"),["preservation"]=owner.Get("preservation"),["guide_radius"]=owner.Get("guide_radius"),["quality"]=owner.Get("quality"),["strategy"]=mode is "Shape Morph" or "Guided Morph"?mode:"Auto Morph"};}
    public Resource copy_key(Resource owner,bool newIdentity){var result=New("transformation_key");Copy(owner,result,"id","time","state_id","mode","turns","curve_template","curve_parameter","reveal_width","alignment","preservation","guide_radius","appearance","quality","reveal_mode","origin_enabled","morph_origin","direction","topology_bias");result.Set("transform_overrides",owner.Get("transform_overrides").AsGodotDictionary().Duplicate(true));foreach(string field in new[]{"points_a","points_b","reveal_path"})result.Set(field,owner.Get(field).AsVector2Array());result.Set("points_paired",owner.Get("points_paired").AsByteArray());if(newIdentity)result.Set("id",NewId());var curve=owner.Get("curve").As<Curve>();result.Set("curve",curve!=null?Variant.From(curve.Duplicate()):default);return result;}
    public Vector2[] paired_points(Resource owner,bool source)
    {
        var a=owner.Get("points_a").AsVector2Array();var b=owner.Get("points_b").AsVector2Array();
        var flags=owner.Get("points_paired").AsByteArray();int count=Math.Min(a.Length,b.Length);
        if(flags.Length==0)return source?a[..count]:b[..count];
        var result=new List<Vector2>(count);for(int i=0;i<count;i++)if(i>=flags.Length||flags[i]!=0)result.Add(source?a[i]:b[i]);
        return result.ToArray();
    }
    public double progress(Resource owner, double value)
    {
        value=double.IsFinite(value)?Math.Clamp(value,0,1):0;
        // A custom curve can have endpoints away from 0 and 1. The artwork
        // must still exactly match each authored state at its keyframe.
        if (value <= 0 || value >= 1) return value;
        var curve = owner.Get("curve").As<Curve>();
        if (curve != null)
        {
            string template = owner.Get("curve_template").AsString();
            bool legacyTemplate = template.Length == 0 && curve.HasMeta("transition_template");
            if (legacyTemplate) template = curve.GetMeta("transition_template").AsString();
            if (template == "Step")
            {
                double parameter = legacyTemplate && curve.HasMeta("transition_parameter")
                    ? curve.GetMeta("transition_parameter").AsDouble()
                    : owner.Get("curve_parameter").AsDouble();
                return ValueCurveOperations.StepProgress(parameter, value);
            }
            double sampled=curve.Sample((float)value);
            double start=curve.Sample(0),end=curve.Sample(1);
            if(!double.IsFinite(sampled)||!double.IsFinite(start)||!double.IsFinite(end))return value;
            // Correct endpoint offsets gradually rather than jumping from the
            // exact keyframe to a displaced curve value immediately after it.
            double corrected=sampled-(1-value)*start+value*(1-end);
            return Math.Clamp(corrected,0,1);
        }
        // Morph strategy controls geometry, not timing. New keys have no
        // curve and therefore interpolate linearly; keep the explicitly
        // named legacy smooth mode for older saved assets.
        return owner.Get("mode").AsString()=="Smooth morph" ? Mathf.SmoothStep(0, 1, value) : value;
    }
    public Resource snapshot(Resource owner){var result=New("transformation_document");Copy(owner,result,"version","canvas_size","duration","preview_png");result.Set("workspace_state",owner.Get("workspace_state").AsGodotDictionary().Duplicate(true));result.Set("metadata",owner.Get("metadata").AsGodotDictionary().Duplicate(true));using var materials=new ImageMaterialResourceOperations();foreach(var raw in owner.Get("live_materials").AsGodotArray()){var template=raw.As<Resource>();if(template!=null)result.Get("live_materials").AsGodotArray().Add(materials.copy_template(template));}foreach(var raw in owner.Get("components").AsGodotArray()){var component=raw.As<Resource>();result.Get("components").AsGodotArray().Add(component==null?default(Variant):Variant.From(copy_component(component,false)));}var events=result.Get("component_events").AsGodotArray();foreach(var raw in owner.Get("component_events").AsGodotArray().Duplicate(true))events.Add(raw);return result;}
    public Resource make_component(Vector2I size,string title) => MakeComponent(size, title, null);
    internal Resource MakeComponent(Vector2I size, string title, Texture2D? texture)
    {
        var item = New("transformation_component");
        item.Set("id", NewId());
        item.Set("title", title);
        item.Set("base_size", (Vector2)size);
        var state = New("transformation_state");
        state.Set("id", NewId());
        state.Set("title", "Default");

        var artwork = KiwiImageLayer.create("basic", texture == null ? size : Vector2I.One);
        if (texture != null)
        {
            artwork.Set("dimensions", (Vector2)size);
            artwork.Set("texture", texture);
            artwork.Set("paint_base", texture);
        }
        artwork.Set("id", item.Get("id"));
        artwork.Set("label", title);
        state.Set("artwork", artwork);
        using var states = item.Get("states").AsGodotArray();
        states.Add(state);
        item.Set("default_state_id", state.Get("id"));
        return item;
    }
    public Resource blank(Vector2I size){var result=New("transformation_document");result.Set("canvas_size",size);result.Get("components").AsGodotArray().Add(make_component(size,"Drawing"));return result;}
    public Texture2D? thumbnail(Resource owner){var bytes=owner.Get("preview_png").AsByteArray();if(bytes.Length==0)return null;using var image=new Image();return image.LoadPngFromBuffer(bytes)==Error.Ok?ImageTexture.CreateFromImage(image):null;}
}
