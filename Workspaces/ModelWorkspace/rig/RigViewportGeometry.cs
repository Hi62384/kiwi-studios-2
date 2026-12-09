using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using Transforms = Godot.Collections.Array<Godot.Transform3D>;

public partial class RigViewportGeometry : RefCounted
{
    private readonly RigMath _math=new();
    public Transforms world_bones(Control canvas,RigEditor editor,bool compareRest)
    {
        var armature=editor.rig(); if(armature==null) return new();
        var result=_math.globals(armature.Get("bones").AsGodotArray(),!compareRest && editor.mode is "Pose" or "Weight");
        var document=canvas.Get("session").As<RefCounted>().Get("document").As<Resource>(); var transform=document.Call("world_transform",armature).AsTransform3D();
        for(int i=0;i<result.Count;i++) result[i]=transform*result[i]; return result;
    }
    private static Vector2 Project(Control canvas,Vector3 point)=>canvas.Call("project",point).AsVector2();
    internal HashSet<int>? VisibleBones(RigEditor editor,Resource armature)
    {
        if(!editor.show_bones&&editor.mode!="Draw")return new HashSet<int>();
        if(!editor.only_chain)return null;
        var visible=new HashSet<int>(_math.descendants(armature,editor.selected_bone));
        visible.UnionWith(editor.selected_bones);
        return visible;
    }
    internal static bool PreferBoneHit(float distance,double depth,float bestDistance,double bestDepth)
    {
        if(!float.IsFinite(distance)||!double.IsFinite(depth)||distance>=11)return false;
        // Treat subpixel differences as a tie so a bone behind another one
        // does not win solely because of raster rounding.
        return distance<bestDistance-.25f||Math.Abs(distance-bestDistance)<=.25f&&depth<bestDepth;
    }
    internal static Vector3 SegmentPoint(Vector3 first,Vector3 last,float screenAmount,double firstDepth,double lastDepth,bool perspective)
    {
        double amount=Math.Clamp(screenAmount,0,1);
        if(perspective && firstDepth>0 && lastDepth>0 && double.IsFinite(firstDepth) && double.IsFinite(lastDepth))
        {
            // A screen-space fraction is not a world-space fraction in a
            // perspective view. Recover the perspective-correct position so
            // overlapping bone lines are compared at the point clicked.
            double firstWeight=(1-amount)/firstDepth,lastWeight=amount/lastDepth;
            double total=firstWeight+lastWeight;
            if(double.IsFinite(total)&&total>0)amount=lastWeight/total;
        }
        return first.Lerp(last,(float)amount);
    }
    public Settings pick_bone(Control canvas,RigEditor editor,bool compareRest,Vector2 point,bool jointsOnly)
    {
        if(!editor.show_bones && editor.mode!="Draw") return new(); var armature=editor.rig(); if(armature==null) return new();
        var bones=armature.Get("bones").AsGodotArray(); var world=world_bones(canvas,editor,compareRest); var camera=canvas.Get("camera").As<Camera3D>();var visible=VisibleBones(editor,armature); float best=11;double bestDepth=double.PositiveInfinity; var result=new Settings();
        var inverse=camera.GlobalTransform.AffineInverse();
        for(int i=0;i<world.Count;i++)
        {
            if(visible!=null&&!visible.Contains(i))continue;
            Vector3 end=_math.tail(bones[i].AsGodotDictionary(),world[i]);
            for(int endpoint=0;endpoint<2;endpoint++)
            {
                Vector3 p=endpoint==1?end:world[i].Origin;float cameraDepth=-(inverse*p).Z;
                if(!p.IsFinite()||!float.IsFinite(cameraDepth)||cameraDepth<camera.Near||cameraDepth>camera.Far)continue;
                float distance=Project(canvas,p).DistanceTo(point);
                double depth=RigMath.PointDistance(camera.GlobalPosition,p);
                if(PreferBoneHit(distance,depth,best,bestDepth)) { best=distance;bestDepth=depth; result=new Settings { ["bone"]=i,["end"]=endpoint==1 }; }
            }
        }
        if(result.Count>0 || jointsOnly) return result;
        for(int i=0;i<world.Count;i++)
        {
            if(visible!=null&&!visible.Contains(i))continue;
            Vector3 start=world[i].Origin,end=_math.tail(bones[i].AsGodotDictionary(),world[i]);
            if(!ModelViewportPicking.ClipSegmentToDepthRange(ref start,ref end,inverse,camera.Near,camera.Far))continue;
            Vector2 a=Project(canvas,start),b=Project(canvas,end),closest=Geometry2D.GetClosestPointToSegment(point,a,b);
            float distance=closest.DistanceTo(point),length=(b-a).LengthSquared();
            float amount=length>0?Mathf.Clamp((closest-a).Dot(b-a)/length,0,1):0;
            double firstDepth=-(inverse*start).Z,lastDepth=-(inverse*end).Z;
            Vector3 hit=SegmentPoint(start,end,amount,firstDepth,lastDepth,camera.Projection!=Camera3D.ProjectionType.Orthogonal);
            double depth=RigMath.PointDistance(camera.GlobalPosition,hit);
            if(PreferBoneHit(distance,depth,best,bestDepth)) { best=distance;bestDepth=depth; result=new Settings { ["bone"]=i,["end"]=false,["line"]=true }; }
        }
        return result;
    }
    public Variant plane_hit(Control canvas,Vector2 point,Vector3 origin,Vector3 normal)
    {
        var ray=canvas.Call("ray",point).AsGodotDictionary();
        return IntersectConstructionPlane(ray["origin"].AsVector3(),ray["direction"].AsVector3(),origin,normal);
    }
    internal static Variant IntersectConstructionPlane(Vector3 start,Vector3 direction,Vector3 origin,Vector3 normal)
    {
        if(!start.IsFinite()||!direction.IsFinite()||!origin.IsFinite()||!normal.IsFinite())return default;
        double denominator=(double)normal.X*direction.X+(double)normal.Y*direction.Y+(double)normal.Z*direction.Z;
        if(denominator==0||!double.IsFinite(denominator))return default;
        double numerator=(double)normal.X*((double)origin.X-start.X)+(double)normal.Y*((double)origin.Y-start.Y)+
            (double)normal.Z*((double)origin.Z-start.Z);
        double distance=numerator/denominator;
        if(!double.IsFinite(distance)||distance<0)return default;
        double x=start.X+direction.X*distance,y=start.Y+direction.Y*distance,z=start.Z+direction.Z*distance;
        if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z)||Math.Abs(x)>float.MaxValue||Math.Abs(y)>float.MaxValue||Math.Abs(z)>float.MaxValue)return default;
        return new Vector3((float)x,(float)y,(float)z);
    }
    public Vector3 placement(Control canvas,RigEditor editor,bool compareRest,Vector2 point,string construction,double depth)
    {
        var snap=pick_bone(canvas,editor,compareRest,point,true);
        if(snap.Count>0)
        {
            var world=world_bones(canvas,editor,compareRest); int bone=snap["bone"].AsInt32();
            return snap["end"].AsBool()?_math.tail(editor.rig()!.Get("bones").AsGodotArray()[bone].AsGodotDictionary(),world[bone]):world[bone].Origin;
        }
        Vector3 anchor=editor.bounds().GetCenter(); var camera=canvas.Get("camera").As<Camera3D>(); Vector3 normal=camera.GlobalBasis.Z;
        if(construction is "Inside mesh" or "Surface")
        {
            var hit=canvas.Call("pick",point).AsGodotDictionary();
            if(hit.Count>0)
            {
                Vector3 hitPoint=hit["point"].AsVector3(); if(construction=="Surface") return hitPoint;
                var visual=canvas.Get("visuals").AsGodotDictionary()[hit["id"]].As<MeshInstance3D>();
                var mesh=visual.Mesh;if(mesh==null)return hitPoint;
                var ray=canvas.Call("ray",point).AsGodotDictionary();Vector3 direction=ray["direction"].AsVector3();
                TriangleMesh? geometry;Transform3D surfaceTransform=visual.GlobalTransform;bool ownsGeometry=false;
                if(visual.Skin!=null)
                {
                    var document=canvas.Get("session").As<RefCounted>().Get("document").As<Resource>();
                    var item=document.Call("component",hit["id"]).As<Resource>();
                    if(item==null||!ModelViewportPicking.PosedReferenceGeometry(canvas,item,visual,out geometry,out surfaceTransform))return hitPoint;
                }
                else
                {
                    geometry=ModelViewportPicking.ReferenceTriangles(visual);ownsGeometry=true;
                    bool shaped=mesh is ArrayMesh array&&Enumerable.Range(0,array.GetBlendShapeCount()).Any(index=>visual.GetBlendShapeValue(index)!=0);
                    if(geometry!=null&&!shaped)geometry.SetMeta("kiwi_deformed_bounds",mesh.GetAabb());
                }
                if(geometry==null)return hitPoint;
                try{return InsideMeshPoint(geometry,surfaceTransform,hitPoint,direction);}
                finally{if(ownsGeometry)geometry.Dispose();}
            }
        }
        else if(construction=="XY") { normal=Vector3.Back;anchor.Z=(float)depth; }
        else if(construction=="YZ") { normal=Vector3.Right;anchor.X=(float)depth; }
        else if(construction=="XZ") { normal=Vector3.Up;anchor.Y=(float)depth; }
        if(construction=="View plane") anchor+=normal*(float)depth;
        Variant value=plane_hit(canvas,point,anchor,normal); return value.VariantType==Variant.Type.Vector3?value.AsVector3():anchor;
    }
    internal static Vector3 InsideMeshPoint(TriangleMesh geometry,Transform3D transform,Vector3 hitPoint,Vector3 direction)
    {
        if(!RigBindingGeometry.ValidTransform(transform)||!hitPoint.IsFinite()||!direction.IsFinite())return hitPoint;
        var inverse=transform.AffineInverse();var localDirection=inverse.Basis*direction;
        float scale=Math.Max(Math.Abs(localDirection.X),Math.Max(Math.Abs(localDirection.Y),Math.Abs(localDirection.Z)));
        if(!float.IsFinite(scale)||scale<=0)return hitPoint;
        localDirection=(localDirection/scale).Normalized();var localHit=inverse*hitPoint;
        if(!localHit.IsFinite()||!localDirection.IsFinite())return hitPoint;
        // Bound the reverse ray by the actual displayed triangles, which may
        // extend well beyond the undeformed source mesh in a posed rig.
        double farthest=0;
        bool Include(Vector3 vertex)
        {
            if(!vertex.IsFinite())return false;
            double projection=((double)vertex.X-localHit.X)*localDirection.X+
                ((double)vertex.Y-localHit.Y)*localDirection.Y+((double)vertex.Z-localHit.Z)*localDirection.Z;
            farthest=Math.Max(farthest,projection);
            return true;
        }
        var rawBounds=geometry.HasMeta("kiwi_deformed_bounds")?geometry.GetMeta("kiwi_deformed_bounds"):default;
        if(rawBounds.VariantType==Variant.Type.Aabb&&rawBounds.AsAabb() is var bounds&&bounds.Position.IsFinite()&&bounds.End.IsFinite())
        {for(int corner=0;corner<8;corner++)if(!Include(bounds.GetEndpoint(corner)))return hitPoint;}
        else foreach(var vertex in geometry.GetFaces())if(!Include(vertex))return hitPoint;
        double distance=farthest+Math.Max(1e-30,Math.Abs(farthest)*1e-5);
        if(!double.IsFinite(distance)||distance>float.MaxValue)return hitPoint;
        var far=localHit+localDirection*(float)distance;if(!far.IsFinite())return hitPoint;
        using var exit=geometry.IntersectRay(far,-localDirection);
        if(!exit.TryGetValue("position",out var value)||value.VariantType!=Variant.Type.Vector3)return hitPoint;
        var back=transform*value.AsVector3();return back.IsFinite()?hitPoint.Lerp(back,.5f):hitPoint;
    }
    public Settings handles(Control canvas,RigEditor editor,bool compareRest)
    {
        var world=world_bones(canvas,editor,compareRest); if(editor.selected_bone<0 || editor.selected_bone>=world.Count) return new();
        Vector3 origin=world[editor.selected_bone].Origin; var camera=canvas.Get("camera").As<Camera3D>(); if(camera.IsPositionBehind(origin)) return new();
        float distance=Mathf.Max(.001f,-(camera.GlobalTransform.AffineInverse()*origin).Z);
        Vector2 point=camera.UnprojectPosition(origin); float length=camera.ProjectPosition(point+new Vector2(75,0),distance).DistanceTo(origin);
        var axes=new Godot.Collections.Array<Vector3> { Vector3.Right,Vector3.Up,Vector3.Back };
        if(canvas.Get("tool").AsString()=="Scale") { var basis=world[editor.selected_bone].Basis.Orthonormalized(); axes=new(){basis.X,basis.Y,basis.Z}; }
        var rings=new Godot.Collections.Array<Vector2[]>(); var ends=new Vector2[3];
        for(int i=0;i<3;i++)
        {
            ends[i]=Project(canvas,origin+axes[i]*length); var ring=new Vector2[65];
            for(int j=0;j<65;j++) { float angle=j*Mathf.Tau/64; ring[j]=Project(canvas,origin+(axes[(i+1)%3]*Mathf.Cos(angle)+axes[(i+2)%3]*Mathf.Sin(angle))*length*.8f); }
            rings.Add(ring);
        }
        // The outer ring rotates around the viewing direction. It remains
        // separate from the three world-axis rings even when one is edge-on.
        var viewRing=new Vector2[65];var viewBasis=camera.GlobalBasis.Orthonormalized();
        for(int j=0;j<viewRing.Length;j++)
        {
            float angle=j*Mathf.Tau/64;
            viewRing[j]=Project(canvas,origin+(viewBasis.X*Mathf.Cos(angle)+viewBasis.Y*Mathf.Sin(angle))*length*1.15f);
        }
        return new(){["origin"]=origin,["center"]=Project(canvas,origin),["length"]=length,["axes"]=axes,["ends"]=ends,["rings"]=rings,["view_ring"]=viewRing};
    }
    public int handle_at(string tool,Vector2 point,Settings geometry)
    {
        if(geometry.Count==0) return -2; Vector2 center=geometry["center"].AsVector2(); if(tool!="Rotate" && point.DistanceTo(center)<8) return -1;
        float best=8; int result=-2; var ends=geometry["ends"].AsVector2Array(); var rings=geometry["rings"].AsGodotArray();
        for(int i=0;i<3;i++)
        {
            if(tool=="Rotate")
            {
                var ring=rings[i].AsVector2Array();
                for(int j=0;j<64;j++) { float distance=point.DistanceTo(Geometry2D.GetClosestPointToSegment(point,ring[j],ring[j+1])); if(distance<best) {best=distance;result=i;} }
            }
            else { float distance=point.DistanceTo(Geometry2D.GetClosestPointToSegment(point,center.Lerp(ends[i],.3f),ends[i])); if(distance<best) {best=distance;result=i;} }
        }
        if(tool=="Rotate"&&geometry.TryGetValue("view_ring",out var viewValue))
        {
            var viewRing=viewValue.AsVector2Array();
            for(int j=1;j<viewRing.Length;j++)
            {
                float distance=point.DistanceTo(Geometry2D.GetClosestPointToSegment(point,viewRing[j-1],viewRing[j]));
                if(distance<best){best=distance;result=-1;}
            }
        }
        return result;
    }
}
