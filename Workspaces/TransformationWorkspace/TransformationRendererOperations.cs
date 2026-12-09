using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationRendererOperations : RefCounted
{
    private static GodotObject Artwork(Resource state)=>state.Get("artwork").AsGodotObject();
    private static Vector2 YawAngles(GodotObject artwork)
    {
        var properties=artwork.Get("properties").AsGodotDictionary();
        double Angle(string name){var value=properties.GetValueOrDefault(name,0.0);double degrees=value.VariantType is Variant.Type.Float or Variant.Type.Int?value.AsDouble():0;return double.IsFinite(degrees)?Mathf.DegToRad(Math.IEEERemainder(degrees,360)):0;}
        return new Vector2((float)Angle("yaw_up_down"),(float)Angle("yaw_left_right"));
    }
    private static Vector2 InterpolateYaw(GodotObject a,GodotObject b,float t)
    {
        var first=YawAngles(a);var last=YawAngles(b);
        return new Vector2(Mathf.LerpAngle(first.X,last.X,t),Mathf.LerpAngle(first.Y,last.Y,t));
    }
    internal static Vector2 ProjectPivot(Vector2 pivot,Vector2 size,Vector2 yaw)
    {
        double cy=Math.Cos(yaw.Y),sy=Math.Sin(yaw.Y),cx=Math.Cos(yaw.X),sx=Math.Sin(yaw.X);
        var p=pivot-Vector2.One*.5f;double dx=-sy*.5,dy=cy*sx*.5;
        double denominator=1+dx*p.X+dy*p.Y,fit=1+(Math.Abs(dx)+Math.Abs(dy))*.5;
        if(!double.IsFinite(denominator)||Math.Abs(denominator)<1e-10)return size*pivot;
        return new Vector2((float)((cy*p.X+sy*sx*p.Y)/denominator/fit+.5),(float)(cx*p.Y/denominator/fit+.5))*size;
    }
    public void ready(Node owner,string code){var shader=owner.Get("shader").As<Shader>();shader.Code=code;var viewport=owner.Get("viewport").As<SubViewport>();viewport.Disable3D=true;viewport.World2D=new World2D();viewport.TransparentBg=true;viewport.RenderTargetUpdateMode=SubViewport.UpdateMode.Always;owner.AddChild(viewport);owner.AddChild(owner.Get("cache").As<Node>());}
    private static void ReleaseView(Settings view)
    {
        var node=view["node"].As<MeshInstance2D>();
        var mesh=node.Mesh;var material=node.Material;
        node.Mesh=null;node.Material=null;
        node.Free();
        mesh?.Dispose();material?.Dispose();
        if(view.TryGetValue("transfer_mask_array",out var masks)&&masks.AsGodotObject() is Texture2DArray array)array.Dispose();
    }
    public void clear_views(Node owner){var views=owner.Get("views").AsGodotDictionary();foreach(var value in views.Values)ReleaseView(value.AsGodotDictionary());views.Clear();TransformationMorphCacheOperations.ClearPreview(owner.Get("cache").As<Node>());owner.Set("status","");}
    public Settings transform_at(Resource first,Resource last,double time,int turns)
    {
        // Playback and external callers may sample outside the transition or
        // provide a non-finite time. Keep transform interpolation bounded so
        // dimensions and opacity cannot extrapolate into invalid values.
        time=double.IsFinite(time)?Math.Clamp(time,0,1):0;
        float t=(float)time;var a=Artwork(first);var b=Artwork(last);var sizeA=a.Get("dimensions").AsVector2();var sizeB=b.Get("dimensions").AsVector2();var dimensions=sizeA.Lerp(sizeB,t);var pivotA=first.Get("pivot").AsVector2();var pivotB=last.Get("pivot").AsVector2();var pivot=pivotA.Lerp(pivotB,t);float rotationA=a.Get("rotation").AsSingle(),rotationB=b.Get("rotation").AsSingle(),rotation=rotationA+(Mathf.Wrap(rotationB-rotationA,-Mathf.Pi,Mathf.Pi)+turns*Mathf.Tau)*t;var frameA=a.Call("local_transform").AsTransform2D();var frameB=b.Call("local_transform").AsTransform2D();var anchor=(frameA*ProjectPivot(pivotA,sizeA,YawAngles(a))).Lerp(frameB*ProjectPivot(pivotB,sizeB,YawAngles(b)),t);var residualA=new Transform2D(rotationA,Vector2.Zero).AffineInverse()*new Transform2D(frameA.X,frameA.Y,Vector2.Zero);var residualB=new Transform2D(rotationB,Vector2.Zero).AffineInverse()*new Transform2D(frameB.X,frameB.Y,Vector2.Zero);var basis=new Transform2D(rotation,Vector2.Zero)*new Transform2D(residualA.X.Lerp(residualB.X,t),residualA.Y.Lerp(residualB.Y,t),Vector2.Zero);basis.Origin=anchor-basis.BasisXform(ProjectPivot(pivot,dimensions,InterpolateYaw(a,b,t)));double opacityA=a.Get("visible").AsBool()?a.Get("opacity").AsDouble():0,opacityB=b.Get("visible").AsBool()?b.Get("opacity").AsDouble():0;return new Settings {["transform"]=basis,["dimensions"]=dimensions,["opacity"]=Mathf.Lerp(opacityA,opacityB,time)};
    }
    internal Settings TransformAtKeyed(Resource first,Resource last,double time,int turns,Resource? firstKey,Resource? lastKey)
    {
        var firstOverrides=firstKey?.Get("transform_overrides").AsGodotDictionary();
        var lastOverrides=lastKey?.Get("transform_overrides").AsGodotDictionary();
        if((firstOverrides==null||firstOverrides.Count==0)&&(lastOverrides==null||lastOverrides.Count==0))
            return transform_at(first,last,time,turns);
        (Vector2 Size,Vector2 Pivot,float Rotation,Vector2 Anchor,Transform2D Residual,double Opacity) Effective(Resource state,Settings? overrides)
        {
            var art=Artwork(state);Vector2 size=art.Get("dimensions").AsVector2(),position=art.Get("position").AsVector2(),pivot=state.Get("pivot").AsVector2();
            float originalRotation=art.Get("rotation").AsSingle(),rotation=originalRotation;
            double opacity=art.Get("visible").AsBool()?art.Get("opacity").AsDouble():0;
            if(overrides!=null)
            {
                if(overrides.TryGetValue("position",out var p)&&p.VariantType==Variant.Type.Vector2&&p.AsVector2().IsFinite())position=p.AsVector2();
                if(overrides.TryGetValue("dimensions",out var d)&&d.VariantType==Variant.Type.Vector2&&d.AsVector2().IsFinite()&&d.AsVector2().X>0&&d.AsVector2().Y>0)size=d.AsVector2();
                if(overrides.TryGetValue("pivot",out var v)&&v.VariantType==Variant.Type.Vector2&&v.AsVector2().IsFinite())pivot=v.AsVector2().Clamp(Vector2.Zero,Vector2.One);
                if(overrides.TryGetValue("rotation",out var r)&&(r.VariantType is Variant.Type.Float or Variant.Type.Int)&&double.IsFinite(r.AsDouble())&&Math.Abs(r.AsDouble())<=float.MaxValue)rotation=(float)r.AsDouble();
                if(art.Get("visible").AsBool()&&overrides.TryGetValue("opacity",out var o)&&(o.VariantType is Variant.Type.Float or Variant.Type.Int)&&double.IsFinite(o.AsDouble()))opacity=Math.Clamp(o.AsDouble(),0,1);
            }
            var frame=art.Call("local_transform").AsTransform2D();
            var residual=new Transform2D(originalRotation,Vector2.Zero).AffineInverse()*new Transform2D(frame.X,frame.Y,Vector2.Zero);
            var effectiveBasis=new Transform2D(rotation,Vector2.Zero)*residual;
            var half=size*.5f;var relative=ProjectPivot(pivot,size,YawAngles(art))-half;
            var anchor=position+half+effectiveBasis.BasisXform(relative);
            return(size,pivot,rotation,anchor,residual,opacity);
        }
        time=double.IsFinite(time)?Math.Clamp(time,0,1):0;float t=(float)time;
        var a=Effective(first,firstOverrides);var b=Effective(last,lastOverrides);
        var size=a.Size.Lerp(b.Size,t);var pivot=a.Pivot.Lerp(b.Pivot,t);var anchor=a.Anchor.Lerp(b.Anchor,t);
        float rotation=a.Rotation+(Mathf.Wrap(b.Rotation-a.Rotation,-Mathf.Pi,Mathf.Pi)+turns*Mathf.Tau)*t;
        var basis=new Transform2D(rotation,Vector2.Zero)*new Transform2D(a.Residual.X.Lerp(b.Residual.X,t),a.Residual.Y.Lerp(b.Residual.Y,t),Vector2.Zero);
        basis.Origin=anchor-basis.BasisXform(ProjectPivot(pivot,size,InterpolateYaw(Artwork(first),Artwork(last),t)));
        return new Settings {["transform"]=basis,["dimensions"]=size,["opacity"]=Mathf.Lerp(a.Opacity,b.Opacity,time)};
    }
    public ArrayMesh mesh_for(Settings mapping,Vector2 extent)
    {
        if(!extent.IsFinite()||extent.X<=0||extent.Y<=0)return new ArrayMesh();
        var sourceValue=mapping.GetValueOrDefault("uv_a",Array.Empty<Vector2>());
        var targetValue=mapping.GetValueOrDefault("uv_b",Array.Empty<Vector2>());
        var indexValue=mapping.GetValueOrDefault("indices",Array.Empty<int>());
        var source=sourceValue.VariantType==Variant.Type.PackedVector2Array?sourceValue.AsVector2Array():Array.Empty<Vector2>();
        var targetPoints=targetValue.VariantType==Variant.Type.PackedVector2Array?targetValue.AsVector2Array():Array.Empty<Vector2>();
        var triangles=indexValue.VariantType==Variant.Type.PackedInt32Array?indexValue.AsInt32Array():Array.Empty<int>();
        static bool ValidUv(Vector2 point)=>point.IsFinite()&&point.X>=0&&point.X<=1&&point.Y>=0&&point.Y<=1;
        bool repeatedCorner=false;
        // The generated high-quality grid has at most 25,921 vertices. Keep
        // headroom for detailed guides while bounding corrupt cached input.
        bool oversized=source.Length>65536||targetPoints.Length>65536||triangles.Length>393216;
        for(int i=0;!oversized&&i+2<triangles.Length;i+=3)
            if(triangles[i]==triangles[i+1]||triangles[i+1]==triangles[i+2]||triangles[i+2]==triangles[i])
            { repeatedCorner=true; break; }
        bool invalid=oversized||source.Length<3||source.Length!=targetPoints.Length||triangles.Length<3||triangles.Length%3!=0||
            Array.Exists(source,point=>!ValidUv(point))||Array.Exists(targetPoints,point=>!ValidUv(point))||
            repeatedCorner||Array.Exists(triangles,index=>index<0||index>=source.Length);
        if(!invalid)
        {
            // Cached mappings must pass the same checks as newly generated
            // correspondence before they become viewport geometry.
            using var validator=new MorphDeformationOperations();
            using var quality=validator.validate(source,targetPoints,triangles);
            invalid=!quality.GetValueOrDefault("valid",false).AsBool();
        }
        if(invalid)
        {
            using var fallback=new TransformationMorphOperations();
            using var identity=fallback.identity();
            var safeMesh=mesh_for(identity,extent);
            safeMesh.SetMeta("correspondence_fallback",true);
            return safeMesh;
        }
        var first=source;var last=targetPoints;var positions=new Vector3[first.Length];var colors=new Color[first.Length];
        var deltaScale=Vector2.Zero;
        for(int index=0;index<first.Length;index++)deltaScale=deltaScale.Max((last[index]-first[index]).Abs());
        static int Pack(float delta,float scale)=>scale>0?Math.Clamp((int)Math.Round(delta/scale*32767,MidpointRounding.AwayFromZero)+32768,1,65535):32768;
        for(int index=0;index<first.Length;index++)
        {
            var uv=first[index];var delta=last[index]-uv;positions[index]=new Vector3(uv.X*extent.X,uv.Y*extent.Y,0);
            int x=Pack(delta.X,deltaScale.X),y=Pack(delta.Y,deltaScale.Y);
            colors[index]=new Color((x>>8)/255f,(y>>8)/255f,(x&255)/255f,(y&255)/255f);
        }
        var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);arrays[(int)Mesh.ArrayType.Vertex]=positions;arrays[(int)Mesh.ArrayType.Color]=colors;arrays[(int)Mesh.ArrayType.TexUV]=first;arrays[(int)Mesh.ArrayType.Index]=triangles;var mesh=new ArrayMesh();mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);mesh.SetMeta("morph_delta_scale",deltaScale);return mesh;
    }
    public Settings evaluate_events(Resource document,string id,double time) => EvaluateEvents(document, id, time, null);
    internal Settings EvaluateEvents(Resource document,string id,double time,KiwiTransformationComponent? component)
    {
        if(!double.IsFinite(time))time=0;
        bool visible=true;
        var masks=new Godot.Collections.Array<Texture2D>();
        component ??= document.Call("component", id).As<KiwiTransformationComponent>();
        if (component != null)
        {
            if (time < component.visible_from || component.visible_until >= 0 && time >= component.visible_until) visible = false;
            foreach (var local in component.local_masks)
                if (local.TryGetValue("time", out var when) &&
                    when.VariantType is Variant.Type.Float or Variant.Type.Int && double.IsFinite(when.AsDouble()) && time >= when.AsDouble() &&
                    local.TryGetValue("mask", out var value) && value.VariantType == Variant.Type.Object &&
                    value.AsGodotObject() is Texture2D mask && GodotObject.IsInstanceValid(mask)) masks.Add(mask);
        }
        foreach(var raw in document.Get("component_events").AsGodotArray())
        {
            if(raw.VariantType!=Variant.Type.Dictionary)continue;
            var item=raw.AsGodotDictionary();
            if(!item.TryGetValue("time",out var timeValue)||timeValue.VariantType is not (Variant.Type.Float or Variant.Type.Int)||
               !item.TryGetValue("kind",out var kindValue)||kindValue.VariantType!=Variant.Type.String||
               !item.TryGetValue("target",out var targetValue)||targetValue.VariantType!=Variant.Type.String||
               !item.TryGetValue("sources",out var sourcesValue)||sourcesValue.VariantType!=Variant.Type.PackedStringArray)continue;
            double at=timeValue.AsDouble();
            string kind=kindValue.AsString();
            if(!double.IsFinite(at)||kind is not ("Split" or "Merge"))continue;
            if(targetValue.AsString()==id&&time<at)visible=false;
            if(time>=at&&Array.IndexOf(sourcesValue.AsStringArray(),id)>=0)
            {
                if(kind=="Merge")visible=false;
                else if(item.TryGetValue("mask",out var maskValue)&&maskValue.VariantType==Variant.Type.Object&&maskValue.AsGodotObject() is Texture2D mask&&GodotObject.IsInstanceValid(mask))masks.Add(mask);
            }
        }
        return new Settings {["visible"]=visible,["masks"]=masks};
    }
}
