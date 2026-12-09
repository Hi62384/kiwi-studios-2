using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class RigPaintGeometry : RefCounted
{
    internal const int PaintBoundsBlockSize = 256;
    private readonly RigBindingGeometry _geometry=new();
    private readonly RigWeighting _weighting=new();
    public void paint(Control canvas,RigEditor editor,RefCounted state,Vector2 point,bool subtract,bool force)
    {
        if(state.Get("compare_rest").AsBool()) {editor.message="Turn off Compare rest before painting the posed mesh.";return;}
        long now=(long)Time.GetTicksMsec();if(!force&&now-state.Get("last_paint").AsInt64()<33) return;state.Set("last_paint",now);
        if(!point.IsFinite())return;
        bool stroking=state.Get("drag").AsString()=="weight";
        if(stroking)RefreshStrokeGeometry(state,now);
        double strength=state.Get("brush_strength").AsDouble();
        if(!double.IsFinite(strength)||strength<=0)
        {
            // Keep the cursor position current if strength changes during a
            // stroke, but avoid raycasts and mesh work for a no-op brush.
            if(stroking)state.Set("last_paint_position",point);
            return;
        }
        var previous=stroking?state.Get("last_paint_position"):default;
        Vector2 start=previous.VariantType==Variant.Type.Vector2?previous.AsVector2():point;
        if(!start.IsFinite())start=point;
        float distance=start.DistanceTo(point);
        // Sample the path between accepted mouse events, rather than leaving
        // unpainted gaps when pointer events are throttled. Estimate the brush
        // footprint on screen and cap the number of dabs per event so dense
        // meshes remain interactive.
        float spacing=16;
        var hover=state.Get("hover_hit").AsGodotDictionary();
        if(hover.TryGetValue("point",out var hit) && hit.VariantType==Variant.Type.Vector3 && canvas.Get("camera").As<Camera3D>() is Camera3D camera)
        {
            Vector3 world=hit.AsVector3();
            if(world.IsFinite()&&!camera.IsPositionBehind(world))
            {
                float radiusPixels=camera.UnprojectPosition(world).DistanceTo(camera.UnprojectPosition(world+camera.GlobalBasis.X*(float)state.Get("brush_radius").AsDouble()));
                if(float.IsFinite(radiusPixels))spacing=Mathf.Clamp(radiusPixels*.5f,4,32);
            }
        }
        int steps=previous.VariantType==Variant.Type.Vector2?StrokeDabCount(distance,spacing):1;
        if(force&&previous.VariantType==Variant.Type.Vector2&&distance<.01f)return;
        string mirrorId=MirrorBoneId(editor);
        bool painted=false;
        for(int i=1;i<=steps;i++)painted|=PaintDab(canvas,editor,state,start.Lerp(point,(float)i/steps),subtract,mirrorId);
        if(stroking)state.Set("last_paint_position",point);
        if(painted)canvas.Get("session").As<RefCounted>().EmitSignal("changed");
    }
    internal static int StrokeDabCount(float distance,float spacing)
    {
        if(!float.IsFinite(distance)||!float.IsFinite(spacing)||distance<=0||spacing<=0)return 1;
        // Allow ordinary fast pointer movements to retain the brush footprint
        // spacing; eight dabs could leave large holes in a single stroke.
        // The upper bound keeps unusually large events responsive.
        return (int)Math.Clamp(Math.Ceiling((double)distance/spacing),1,64);
    }
    internal static void RefreshStrokeGeometry(RefCounted state,long now)
    {
        var frozen=state.Get("stroke_geometry").AsGodotDictionary();
        if(frozen.Count==0){state.Set("last_geometry_refresh",now);return;}
        long last=state.Get("last_geometry_refresh").AsInt64();
        if(now>=last&&now-last<120)return;
        // Rebuild only components whose weights changed, and at a bounded
        // rate. The posed surface moves while painting; keeping a full-stroke
        // snapshot makes later dabs hit the old surface rather than the one
        // the artist can see.
        var touched=state.Get("touched").AsGodotDictionary();
        foreach(var id in touched.Keys)frozen.Remove(id);
        state.Set("last_geometry_refresh",now);
    }
    private static string MirrorBoneId(RigEditor editor)
    {
        if(!editor.symmetry||(uint)editor.symmetry_axis>=3||!double.IsFinite(editor.symmetry_offset))return "";
        var armature=editor.rig();if(armature==null)return "";
        var bones=armature.Get("bones").AsGodotArray();
        if((uint)editor.selected_bone>=(uint)bones.Count)return "";
        var selected=bones[editor.selected_bone].AsGodotDictionary();
        string mirrorId=selected.GetValueOrDefault("mirror_id","").AsString();
        if(mirrorId.Length>0)return mirrorId;
        // A centerline bone has no separate partner, but its weights can
        // still be painted symmetrically on opposite sides.
        using var math=new RigMath();var rest=math.globals(bones,false);
        Vector3 head=rest[editor.selected_bone].Origin,tail=math.tail(selected,rest[editor.selected_bone]);
        return RigMath.OnMirrorPlane(head,tail,editor.symmetry_axis,editor.symmetry_offset)
            ? selected.GetValueOrDefault("id","").AsString() : "";
    }
    internal static bool BrushTouchesBounds(Settings data,Transform3D transform,Vector3 center,double radius)
    {
        // Missing or invalid bounds must not make a paint target disappear.
        if(!data.TryGetValue("bounds",out var value)||value.VariantType!=Variant.Type.Aabb||
           !double.IsFinite(radius)||radius<=0)return true;
        return BrushTouchesBounds(value.AsAabb(),transform,center,radius);
    }
    internal static bool BrushTouchesBounds(Aabb localBounds,Transform3D transform,Vector3 center,double radius)
    {
        if(!double.IsFinite(radius)||radius<=0)return true;
        var bounds=transform*localBounds;var end=bounds.End;
        if(!bounds.Position.IsFinite()||!end.IsFinite())return true;
        double dx=Math.Max(0,Math.Max((double)bounds.Position.X-center.X,(double)center.X-end.X));
        double dy=Math.Max(0,Math.Max((double)bounds.Position.Y-center.Y,(double)center.Y-end.Y));
        double dz=Math.Max(0,Math.Max((double)bounds.Position.Z-center.Z,(double)center.Z-end.Z));
        return dx*dx+dy*dy+dz*dz<=radius*radius;
    }
    private bool PaintDab(Control canvas,RigEditor editor,RefCounted state,Vector2 point,bool subtract,string mirrorId)
    {
        var armature=editor.rig();if(armature==null) return false;
        var bones=armature.Get("bones").AsGodotArray();
        if(editor.selected_bone<0||editor.selected_bone>=bones.Count)
        {editor.message="Select a bone before painting weights.";return false;}
        var session=canvas.Get("session").As<RefCounted>();var document=session.Get("document").As<Resource>();var transform=document.Call("world_transform",armature).AsTransform3D();
        if(!RigBindingGeometry.ValidTransform(transform)){editor.message="The rig transform cannot be inverted; check its scale.";return false;}
        var inverse=transform.AffineInverse();var ray=canvas.Call("ray",point).AsGodotDictionary();
        Vector3 rayOrigin=ray["origin"].AsVector3(),direction=ray["direction"].AsVector3(),hitPoint=Vector3.Zero;double best=double.PositiveInfinity;Resource? chosen=null;
        var cache=state.Get("geometry_cache").AsGodotDictionary();var strokeCache=state.Get("stroke_geometry").AsGodotDictionary();bool stroking=state.Get("drag").AsString()=="weight";string rigId=armature.Get("id").AsString();
        var candidates=new List<(Resource Item,Resource Binding,Settings Geometry)>();
        foreach(var item in editor.meshes())
        {
            var binding=item.Get("binding").As<Resource>();if(binding==null||item.Get("skeleton_id").AsString()!=rigId||binding.Get("rigid_bone_id").AsString().Length>0) continue;
            var data=geometry(item,armature,false,stroking,cache,strokeCache);if(!data.TryGetValue("mesh",out var meshValue)||meshValue.AsGodotObject() is not TriangleMesh triangleMesh)continue;
            candidates.Add((item,binding,data));var hit=triangleMesh.IntersectRay(inverse*rayOrigin,(inverse.Basis*direction).Normalized());
            if(hit.Count>0) {Vector3 worldHit=transform*hit["position"].AsVector3();double distance=RigMath.PointDistance(worldHit,rayOrigin);if(distance<best){chosen=item;hitPoint=worldHit;best=distance;}}
        }
        if(chosen==null) return false;state.Set("hover_hit",new Settings{["point"]=hitPoint,["screen"]=point});
        string boneId=bones[editor.selected_bone].AsGodotDictionary()["id"].AsString();
        double brushRadius=state.Get("brush_radius").AsDouble();bool changed=false;
        foreach(var candidate in candidates)
        {
            int index=System.Array.IndexOf(candidate.Binding.Get("bone_ids").AsStringArray(),boneId);
            if(index<0||!BrushTouchesBounds(candidate.Geometry,transform,hitPoint,brushRadius))continue;
            changed|=_weighting.paint_region(candidate.Item,candidate.Geometry,index,transform,hitPoint,rayOrigin,best,brushRadius,state.Get("brush_strength").AsDouble(),state.Get("brush_value").AsDouble(),state.Get("brush_mode").AsString(),subtract,state.Get("paint_hidden").AsBool(),state.Get("selected_only").AsBool(),state.Get("region").AsGodotDictionary(),state.Get("weight_before").AsGodotDictionary(),state.Get("weight_after").AsGodotDictionary(),state.Get("touched").AsGodotDictionary());
        }
        if(mirrorId.Length>0)
        {
                int axis=editor.symmetry_axis;
                Vector3 localHit=inverse*hitPoint,localOrigin=inverse*rayOrigin;
                localHit[axis]=(float)(2*editor.symmetry_offset-localHit[axis]);
                localOrigin[axis]=(float)(2*editor.symmetry_offset-localOrigin[axis]);
                Vector3 mirroredHit=transform*localHit,mirroredOrigin=transform*localOrigin;
                if(mirroredHit.IsFinite()&&mirroredOrigin.IsFinite())
                {
                    double mirroredDistance=RigMath.PointDistance(mirroredHit,mirroredOrigin);
                    foreach(var item in editor.meshes())
                    {
                        var binding=item.Get("binding").As<Resource>();
                        if(binding==null||item.Get("skeleton_id").AsString()!=rigId||binding.Get("rigid_bone_id").AsString().Length>0)continue;
                        int mirrorIndex=System.Array.IndexOf(binding.Get("bone_ids").AsStringArray(),mirrorId);
                        if(mirrorIndex<0)continue;
                        double coincidence=Math.Max(1e-30,state.Get("brush_radius").AsDouble()*1e-4);
                        if(mirrorIndex==System.Array.IndexOf(binding.Get("bone_ids").AsStringArray(),boneId)&&
                            RigMath.PointDistance(mirroredHit,hitPoint)<coincidence)continue;
                        var mirroredGeometry=geometry(item,armature,false,stroking,cache,strokeCache);
                        if(mirroredGeometry.Count==0||!BrushTouchesBounds(mirroredGeometry,transform,mirroredHit,brushRadius))continue;
                        changed|=_weighting.paint_region(item,mirroredGeometry,mirrorIndex,transform,
                            mirroredHit,mirroredOrigin,mirroredDistance,state.Get("brush_radius").AsDouble(),state.Get("brush_strength").AsDouble(),
                            state.Get("brush_value").AsDouble(),state.Get("brush_mode").AsString(),subtract,state.Get("paint_hidden").AsBool(),
                            state.Get("selected_only").AsBool(),state.Get("region").AsGodotDictionary(),state.Get("weight_before").AsGodotDictionary(),
                            state.Get("weight_after").AsGodotDictionary(),state.Get("touched").AsGodotDictionary());
                    }
                }
        }
        return changed;
    }
    public void hover(Control canvas,RigEditor editor,RefCounted state,Vector2 point)
    {
        if(!point.IsFinite()||state.Get("weight_tool").AsString()!="Brush"||state.Get("compare_rest").AsBool())
        {state.Get("hover_hit").AsGodotDictionary().Clear();return;}
        long now=(long)Time.GetTicksMsec();if(now-state.Get("last_hover").AsInt64()<50)return;state.Set("last_hover",now);
        var armature=editor.rig();if(armature==null)return;
        var session=canvas.Get("session").As<RefCounted>();
        var document=session.Get("document").As<Resource>();
        var transform=document.Call("world_transform",armature).AsTransform3D();
        if(!RigBindingGeometry.ValidTransform(transform))return;
        var inverse=transform.AffineInverse();var ray=canvas.Call("ray",point).AsGodotDictionary();
        Vector3 origin=ray["origin"].AsVector3(),direction=ray["direction"].AsVector3();
        var cache=state.Get("geometry_cache").AsGodotDictionary();var strokeCache=state.Get("stroke_geometry").AsGodotDictionary();
        string rigId=armature.Get("id").AsString();double nearest=double.PositiveInfinity;Vector3 closest=Vector3.Zero;
        foreach(var item in editor.meshes())
        {
            var binding=item.Get("binding").As<Resource>();
            if(binding==null||item.Get("skeleton_id").AsString()!=rigId||binding.Get("rigid_bone_id").AsString().Length>0)continue;
            var data=geometry(item,armature,false,false,cache,strokeCache);
            if(!data.TryGetValue("mesh",out var meshValue)||meshValue.AsGodotObject() is not TriangleMesh triangleMesh)continue;
            var hit=triangleMesh.IntersectRay(inverse*origin,(inverse.Basis*direction).Normalized());
            if(hit.Count==0)continue;
            Vector3 world=transform*hit["position"].AsVector3();double distance=RigMath.PointDistance(world,origin);
            if(distance<nearest){nearest=distance;closest=world;}
        }
        if(double.IsFinite(nearest))state.Set("hover_hit",new Settings{["point"]=closest,["screen"]=point});
        else state.Get("hover_hit").AsGodotDictionary().Clear();
        canvas.Get("overlay").As<Control>().QueueRedraw();
    }
    public void select_region(Control canvas,RigEditor editor,RefCounted state,Rect2 rect,bool additive)
    {
        var region=state.Get("region").AsGodotDictionary();var armature=editor.rig();if(armature==null) return;
        var document=canvas.Get("session").As<RefCounted>().Get("document").As<Resource>();var transform=document.Call("world_transform",armature).AsTransform3D();
        if(!RigBindingGeometry.ValidTransform(transform)){editor.message="The rig transform cannot be inverted; check its scale.";return;}
        if(!additive)region.Clear();var inverse=transform.AffineInverse();bool click=rect.Size.Length()<5;string rigId=armature.Get("id").AsString();var camera=canvas.Get("camera").As<Camera3D>();
        bool faces=state.Get("weight_tool").AsString()=="Select faces";
        Settings? ray=faces&&click?canvas.Call("ray",rect.Position).AsGodotDictionary():null;
        var rectangleCorners=new[]{rect.Position,new Vector2(rect.End.X,rect.Position.Y),rect.End,new Vector2(rect.Position.X,rect.End.Y)};
        double nearestFace=double.PositiveInfinity;Settings? pickedFace=null;
        foreach(var item in editor.meshes())
        {
            var binding=item.Get("binding").As<Resource>();if(binding==null||binding.Get("rigid_bone_id").AsString().Length>0||item.Get("skeleton_id").AsString()!=rigId) continue;
            var data=geometry(item,armature,state.Get("compare_rest").AsBool(),state.Get("drag").AsString()=="weight",state.Get("geometry_cache").AsGodotDictionary(),state.Get("stroke_geometry").AsGodotDictionary());string id=item.Get("id").AsString();
            if(data.Count==0)continue;
            if(faces&&click)
            {
                var hit=data["mesh"].As<TriangleMesh>().IntersectRay(inverse*ray!["origin"].AsVector3(),(inverse.Basis*ray["direction"].AsVector3()).Normalized());
                if(hit.Count==0||!hit.ContainsKey("face_index")||!hit.ContainsKey("position")) continue;
                double distance=RigMath.PointDistance(transform*hit["position"].AsVector3(),ray["origin"].AsVector3());
                int faceIndex=hit["face_index"].AsInt32();var faceList=data["faces"].AsGodotArray();
                if(!double.IsFinite(distance)||distance>=nearestFace||(uint)faceIndex>=(uint)faceList.Count)continue;
                var face=faceList[faceIndex].AsGodotDictionary();nearestFace=distance;
                pickedFace=new Settings{["id"]=id,["surface"]=face["surface"],["vertices"]=face["vertices"]};
                continue;
            }
            var surfaces=data["points"].AsGodotArray();
            if(faces&&!click)
            {
                var projected=new Vector2[surfaces.Count][];var visible=new bool[surfaces.Count][];
                for(int surface=0;surface<surfaces.Count;surface++)
                {
                    var points=surfaces[surface].AsVector3Array();projected[surface]=new Vector2[points.Length];visible[surface]=new bool[points.Length];
                    for(int vertex=0;vertex<points.Length;vertex++)
                    {
                        Vector3 world=transform*points[vertex];if(!world.IsFinite()||camera.IsPositionBehind(world))continue;
                        projected[surface][vertex]=canvas.Call("project",world).AsVector2();visible[surface][vertex]=projected[surface][vertex].IsFinite();
                    }
                }
                foreach(var raw in data["faces"].AsGodotArray())
                {
                    var face=raw.AsGodotDictionary();int surface=face["surface"].AsInt32();var vertices=face["vertices"].AsInt32Array();
                    if((uint)surface>=(uint)surfaces.Count||vertices.Length!=3||Array.Exists(vertices,v=>(uint)v>=(uint)projected[surface].Length||!visible[surface][v]))continue;
                    var a=projected[surface][vertices[0]];var b=projected[surface][vertices[1]];var c=projected[surface][vertices[2]];
                    if(!new Rect2(a,Vector2.Zero).Expand(b).Expand(c).Intersects(rect,true))continue;
                    var triangle=new[]{a,b,c};
                    if(!TriangleIntersectsRect(triangle,rect,rectangleCorners))continue;
                    foreach(int vertex in vertices)region[id+":"+surface+":"+vertex]=new Settings{["id"]=id,["surface"]=surface,["vertex"]=vertex};
                }
                continue;
            }
            for(int surface=0;surface<surfaces.Count;surface++)
            {
                var points=surfaces[surface].AsVector3Array();
                for(int vertex=0;vertex<points.Length;vertex++)
                {
                    Vector3 point=transform*points[vertex];if(camera.IsPositionBehind(point)) continue;Vector2 projected=canvas.Call("project",point).AsVector2();
                    if(click?projected.DistanceTo(rect.Position)<10:rect.HasPoint(projected)) region[id+":"+surface+":"+vertex]=new Settings{["id"]=id,["surface"]=surface,["vertex"]=vertex};
                }
            }
        }
        if(pickedFace!=null)
        {
            string id=pickedFace["id"].AsString();int surface=pickedFace["surface"].AsInt32();
            foreach(int vertex in pickedFace["vertices"].AsInt32Array())
                region[id+":"+surface+":"+vertex]=new Settings{["id"]=id,["surface"]=surface,["vertex"]=vertex};
        }
        ExpandSplitRegion(document,region);
        canvas.Get("overlay").As<Control>().QueueRedraw();
    }
    internal static void ExpandSplitRegion(Resource document,Settings region)
    {
        var groupsByItem=new Dictionary<string,Dictionary<int,(int Length,int[] Siblings)>>();
        foreach(Variant key in region.Keys.ToArray())
        {
            var value=region[key];if(value.VariantType!=Variant.Type.Dictionary)continue;
            using var entry=value.AsGodotDictionary();
            if(!entry.ContainsKey("id")||!entry.ContainsKey("surface")||!entry.ContainsKey("vertex"))continue;
            string id=entry["id"].AsString();int surface=entry["surface"].AsInt32(),vertex=entry["vertex"].AsInt32();
            if(!groupsByItem.TryGetValue(id,out var groups))
            {
                groups=new Dictionary<int,(int Length,int[] Siblings)>();groupsByItem[id]=groups;
                var item=document.Call("component",id).As<Resource>();
                var source=item?.Get("binding").As<Resource>()?.Get("source_mesh").As<Mesh>();
                if(source==null||!source.HasMeta("kiwi_material_surface_lineage"))continue;
                var raw=source.GetMeta("kiwi_material_surface_lineage");
                if(raw.VariantType!=Variant.Type.PackedInt32Array)continue;
                int[] lineage=raw.AsInt32Array();if(lineage.Length!=source.GetSurfaceCount())continue;
                var points=new Vector3[lineage.Length][];
                for(int i=0;i<lineage.Length;i++)
                {
                    using var arrays=source.SurfaceGetArrays(i);
                    points[i]=arrays.Count>(int)Mesh.ArrayType.Vertex&&arrays[(int)Mesh.ArrayType.Vertex].VariantType==Variant.Type.PackedVector3Array
                        ?arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array():Array.Empty<Vector3>();
                }
                var buckets=new Dictionary<(int Lineage,long Hash),List<List<int>>>();
                for(int i=0;i<lineage.Length;i++)
                {
                    if(points[i].Length==0)continue;
                    var bucketKey=(lineage[i],(long)GD.Hash(Variant.From(points[i])));
                    if(!buckets.TryGetValue(bucketKey,out var candidates))buckets[bucketKey]=candidates=new List<List<int>>();
                    var siblings=candidates.FirstOrDefault(candidate=>points[candidate[0]].SequenceEqual(points[i]));
                    if(siblings==null)candidates.Add(siblings=new List<int>());
                    siblings.Add(i);
                }
                foreach(var candidates in buckets.Values)foreach(var siblings in candidates)
                {
                    int[] linked=siblings.ToArray();foreach(int sibling in linked)groups[sibling]=(points[sibling].Length,linked);
                }
            }
            if(vertex<0||!groups.TryGetValue(surface,out var group)||vertex>=group.Length)continue;
            foreach(int sibling in group.Siblings)
            {
                string linked=id+":"+sibling+":"+vertex;
                if(!region.ContainsKey(linked))region[linked]=new Settings{["id"]=id,["surface"]=sibling,["vertex"]=vertex};
            }
        }
    }
    internal static void RemapSplitRegion(string id,Mesh previous,Mesh? current,Settings region)
    {
        static int[] ParentMap(Mesh child,Mesh parent)
        {
            if(!child.HasMeta("_kiwi_material_parent_id")||!child.HasMeta("_kiwi_material_parent_surfaces")||
               child.GetMeta("_kiwi_material_parent_id").AsInt64()!=unchecked((long)parent.GetInstanceId()))return Array.Empty<int>();
            var raw=child.GetMeta("_kiwi_material_parent_surfaces");
            if(raw.VariantType!=Variant.Type.PackedInt32Array)return Array.Empty<int>();
            var map=raw.AsInt32Array();
            return map.Length==child.GetSurfaceCount()&&map.All(index=>index>=0&&index<parent.GetSurfaceCount())?map:Array.Empty<int>();
        }
        int[] forward=current==null?Array.Empty<int>():ParentMap(current,previous);
        int[] backward=current==null?Array.Empty<int>():ParentMap(previous,current);
        var forwardGroups=new Dictionary<int,List<int>>();
        for(int surface=0;surface<forward.Length;surface++)
        {
            if(!forwardGroups.TryGetValue(forward[surface],out var children))forwardGroups[forward[surface]]=children=new List<int>();
            children.Add(surface);
        }
        var entries=new List<(Variant Key,int Surface,int Vertex)>();
        foreach(Variant key in region.Keys.ToArray())
        {
            var value=region[key];if(value.VariantType!=Variant.Type.Dictionary)continue;
            using var entry=value.AsGodotDictionary();
            if(entry.GetValueOrDefault("id","").AsString()!=id||!entry.ContainsKey("surface")||!entry.ContainsKey("vertex"))continue;
            entries.Add((key,entry["surface"].AsInt32(),entry["vertex"].AsInt32()));
        }
        if(entries.Count==0)return;
        foreach(var entry in entries)region.Remove(entry.Key);
        if(current==null)return;
        var checkedPairs=new Dictionary<(int,int),bool>();
        bool SameDomain(int oldSurface,int newSurface,int vertex)
        {
            if((uint)oldSurface>=(uint)previous.GetSurfaceCount()||(uint)newSurface>=(uint)current.GetSurfaceCount()||vertex<0)return false;
            var pair=(oldSurface,newSurface);
            if(!checkedPairs.TryGetValue(pair,out bool same))
            {
                using var oldArrays=previous.SurfaceGetArrays(oldSurface);using var newArrays=current.SurfaceGetArrays(newSurface);
                same=oldArrays.Count>(int)Mesh.ArrayType.Vertex&&newArrays.Count>(int)Mesh.ArrayType.Vertex&&
                    oldArrays[(int)Mesh.ArrayType.Vertex].VariantType==Variant.Type.PackedVector3Array&&
                    newArrays[(int)Mesh.ArrayType.Vertex].VariantType==Variant.Type.PackedVector3Array&&
                    oldArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().SequenceEqual(newArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array());
                checkedPairs[pair]=same;
            }
            return same&&current is ArrayMesh array&&vertex<array.SurfaceGetArrayLen(newSurface);
        }
        foreach(var entry in entries)
        {
            if(forwardGroups.TryGetValue(entry.Surface,out var children))
                foreach(int surface in children)
                    if(SameDomain(entry.Surface,surface,entry.Vertex))
                        region[id+":"+surface+":"+entry.Vertex]=new Settings{["id"]=id,["surface"]=surface,["vertex"]=entry.Vertex};
            if(backward.Length>0&&(uint)entry.Surface<(uint)backward.Length)
            {
                int surface=backward[entry.Surface];
                if(SameDomain(entry.Surface,surface,entry.Vertex))
                    region[id+":"+surface+":"+entry.Vertex]=new Settings{["id"]=id,["surface"]=surface,["vertex"]=entry.Vertex};
            }
        }
    }
    private static bool TriangleIntersectsRect(Vector2[] triangle,Rect2 rect,Vector2[] corners)
    {
        var bounds=new Rect2(triangle[0],Vector2.Zero).Expand(triangle[1]).Expand(triangle[2]);
        if(!bounds.Intersects(rect,true))return false;
        foreach(var point in triangle)if(rect.HasPoint(point))return true;
        foreach(var corner in corners)if(Geometry2D.IsPointInPolygon(corner,triangle))return true;
        for(int edge=0;edge<3;edge++)for(int side=0;side<4;side++)
            if(Geometry2D.SegmentIntersectsSegment(triangle[edge],triangle[(edge+1)%3],corners[side],corners[(side+1)%4]).VariantType!=Variant.Type.Nil)return true;
        return false;
    }
    public Settings geometry(Resource item,Resource armature,bool compareRest,bool stroking,Settings cache,Settings strokeCache,Skeleton3D? displayedSkeleton=null,float[]? blendWeights=null)
    {
        // Explicit display poses are meaningful only while Godot is updating
        // the skeleton in a scene tree. Reject them before reading or caching
        // any pose; otherwise a stale cache can survive a detach/reattach.
        if(displayedSkeleton!=null&&(!GodotObject.IsInstanceValid(displayedSkeleton)||!displayedSkeleton.IsInsideTree()))
            return new Settings();
        var binding=item.Get("binding").As<Resource>();
        if(binding==null||!GodotObject.IsInstanceValid(binding)||binding.Get("source_mesh").As<Mesh>() is not Mesh mesh||!GodotObject.IsInstanceValid(mesh))return new Settings();
        // Rig paint, hover, region selection, and its overlay all need the
        // same component shape values as the skinned viewport mesh.
        if(blendWeights==null&&item is KiwiModelComponent component&&mesh is ArrayMesh shaped&&shaped.GetBlendShapeCount()>0)
            blendWeights=ModelViewportPicking.ShapeWeights(component,shaped);
        string id=item.Get("id").AsString();
        if(stroking&&strokeCache.TryGetValue(id,out var frozen))
        {
            var saved=frozen.AsGodotDictionary();
            var previous=saved.GetValueOrDefault("shape_weights",Array.Empty<float>()).AsFloat32Array();
            if(previous.AsSpan().SequenceEqual(blendWeights??Array.Empty<float>()))return saved;
            strokeCache.Remove(id);
        }
        var boneValues=new GArray();
        foreach(Variant value in armature.Get("bones").AsGodotArray())
        {
            var bone=value.AsGodotDictionary();
            boneValues.Add(new GArray{bone["rest"],bone["position"],bone["rotation"],bone["scale"],
                bone.GetValueOrDefault("rotation_limits_enabled",false),bone.GetValueOrDefault("rotation_limits_min",Vector3.One*-180),bone.GetValueOrDefault("rotation_limits_max",Vector3.One*180),
                bone.GetValueOrDefault("driver_enabled",false),bone.GetValueOrDefault("driver_source",-1),bone.GetValueOrDefault("driver_input_axis",0),bone.GetValueOrDefault("driver_output_axis",0),
                bone.GetValueOrDefault("driver_input_min",-90.0),bone.GetValueOrDefault("driver_input_max",90.0),bone.GetValueOrDefault("driver_output_mode","Rotation"),
                bone.GetValueOrDefault("driver_output_min",0.0),bone.GetValueOrDefault("driver_output_max",90.0)});
        }
        if(displayedSkeleton!=null)
            for(int index=0;index<displayedSkeleton.GetBoneCount();index++)boneValues.Add(displayedSkeleton.GetBoneGlobalPose(index));
        if(blendWeights!=null)boneValues.Add(blendWeights);
        long key=GD.Hash(new GArray{binding,binding.Get("revision"),compareRest,boneValues});
        if(cache.TryGetValue(id,out var cached)&&cached.AsGodotDictionary()["key"].AsInt64()==key)
        {if(stroking) strokeCache[id]=cached;return cached.AsGodotDictionary();}
        var surfaces=new Godot.Collections.Array<Vector3[]>();var surfaceBounds=new Godot.Collections.Array<Aabb>();var surfaceBlocks=new GArray();var triangles=new List<Vector3>();var faces=new Godot.Collections.Array<Settings>();
        var bounds=new Aabb();bool hasBounds=false;
        var transform=binding.Get("mesh_to_rig").AsTransform3D();
        for(int surface=0;surface<mesh.GetSurfaceCount();surface++)
        {
            var arrays=mesh.SurfaceGetArrays(surface);Vector3[] points;
            if(compareRest) {points=RigBindingGeometry.BlendPoints(mesh,surface,blendWeights);for(int i=0;i<points.Length;i++) points[i]=transform*points[i];}
            else points=_geometry.deformed_points(binding,armature,surface,displayedSkeleton,blendWeights);
            if(points.Length==0||Array.Exists(points,p=>!p.IsFinite())||RigBindingGeometry.SurfacePrimitive(mesh,surface)!=Mesh.PrimitiveType.Triangles)return new Settings();
            surfaces.Add(points);var surfaceBound=new Aabb(points[0],Vector3.Zero);var blocks=new Godot.Collections.Array<Aabb>();
            for(int start=0;start<points.Length;start+=PaintBoundsBlockSize)
            {
                var block=new Aabb(points[start],Vector3.Zero);
                for(int vertex=start;vertex<Math.Min(start+PaintBoundsBlockSize,points.Length);vertex++)
                {var p=points[vertex];block=block.Expand(p);surfaceBound=surfaceBound.Expand(p);bounds=hasBounds?bounds.Expand(p):new Aabb(p,Vector3.Zero);hasBounds=true;}
                blocks.Add(block);
            }
            surfaceBounds.Add(surfaceBound);surfaceBlocks.Add(blocks); int[] ids=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil?System.Array.Empty<int>():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            int count=ids.Length>0?ids.Length:points.Length;
            if(count%3!=0||Array.Exists(ids,index=>index<0||index>=points.Length))return new Settings();
            for(int i=0;i<count;i++) triangles.Add(points[ids.Length>0?ids[i]:i]);
            for(int i=0;i+2<count;i+=3) faces.Add(new Settings{["surface"]=surface,["vertices"]=ids.Length>0?new[]{ids[i],ids[i+1],ids[i+2]}:new[]{i,i+1,i+2}});
        }
        if(triangles.Count==0)return new Settings();
        var triangleMesh=new TriangleMesh();triangleMesh.CreateFromFaces(triangles.ToArray());
        var result=new Settings{["key"]=key,["shape_weights"]=blendWeights??Array.Empty<float>(),["points"]=surfaces,["surface_bounds"]=surfaceBounds,["surface_blocks"]=surfaceBlocks,["mesh"]=triangleMesh,["faces"]=faces};if(hasBounds&&bounds.Position.IsFinite()&&bounds.Size.IsFinite()&&bounds.End.IsFinite()){result["bounds"]=bounds;triangleMesh.SetMeta("kiwi_deformed_bounds",bounds);}cache[id]=result;if(stroking) strokeCache[id]=result;return result;
    }
}
