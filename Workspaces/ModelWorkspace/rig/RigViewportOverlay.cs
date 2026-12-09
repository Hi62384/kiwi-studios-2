using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class RigViewportOverlay : RefCounted
{
    private readonly RigViewportGeometry _geometry=new();
    private readonly RigMath _math=new();
    private readonly RigPaintGeometry _paint=new();
    private static readonly Color[] AxisColors={new("f3848c"),new("8bddae"),new("85bdff")};
    private static Vector2 Project(Control canvas,Vector3 point)=>canvas.Call("project",point).AsVector2();
    public void draw(Control canvas,RigEditor editor,RefCounted state)
    {
        if(!editor.enabled) return;var overlay=canvas.Get("overlay").As<Control>();var camera=canvas.Get("camera").As<Camera3D>();var armature=editor.rig();bool compare=state.Get("compare_rest").AsBool();var world=_geometry.world_bones(canvas,editor,compare);var font=ThemeDB.FallbackFont;
        void Text(Vector2 position,string text,Color color)=>overlay.DrawString(font,position,text,HorizontalAlignment.Left,-1,12,color);
        if(armature!=null&&editor.show_bones)
        {
            var bones=armature.Get("bones").AsGodotArray();var selected=new HashSet<int>(editor.selected_bones);var chain=new HashSet<int>(bones.Count>0?_math.descendants(armature,editor.selected_bone):Array.Empty<int>());
            var cameraInverse=camera.GlobalTransform.AffineInverse();
            for(int i=0;i<world.Count;i++)
            {
                if(editor.only_chain&&!chain.Contains(i)&&!selected.Contains(i)) continue;var bone=bones[i].AsGodotDictionary();Vector3 originalStart=world[i].Origin,originalEnd=_math.tail(bone,world[i]);Vector3 start=originalStart,end=originalEnd;
                if(!ModelViewportPicking.ClipSegmentToDepthRange(ref start,ref end,cameraInverse,camera.Near,camera.Far))continue;
                Vector2 a=Project(canvas,start),b=Project(canvas,end);Color color=i==editor.selected_bone?new Color("ffce80"):selected.Contains(i)?new Color("8caeff"):new Color("79dfc5");
                overlay.DrawLine(a,b,new Color("0c1721"),7,true);overlay.DrawLine(a,b,color,3,true);
                if(start==originalStart){overlay.DrawCircle(a,6,new Color("0c1721"));overlay.DrawCircle(a,3.5f,color);}
                if(end==originalEnd){overlay.DrawCircle(b,6,new Color("0c1721"));overlay.DrawCircle(b,3.5f,color);}
                if(i==editor.selected_bone)
                {
                    Text(b+new Vector2(8,-8),bone["name"].AsString(),color);
                    if (end==originalEnd && editor.mode == "Pose" && editor.reach_pose && !compare && RigTwoBoneReach.CanReach(bones, i))
                        overlay.DrawArc(b, 10, 0, Mathf.Tau, 32, Colors.White, 2.5f, true);
                    if(editor.mode=="Envelope")
                    {
                        Vector3 center=originalStart.Lerp(originalEnd,.5f);float depth=-(cameraInverse*center).Z;
                        if(depth>=camera.Near&&depth<=camera.Far){float pixels=Project(canvas,center+camera.GlobalBasis.X*(float)bone["radius"].AsDouble()).DistanceTo(Project(canvas,center));
                        overlay.DrawArc(Project(canvas,center),pixels,0,Mathf.Tau,48,new Color("7bc8ff"),2,true);}
                    }
                }
            }
            if(selected.Count>1)Text(new Vector2(12,44),$"{selected.Count} bones selected · Shift-click to add or remove · Move/Rotate/Scale applies to the selection",new Color("b8caff"));
            var geometry=_geometry.handles(canvas,editor,compare);
            if(geometry.Count>0&&(editor.mode == "Weight" || editor.mode == "Pose" && !editor.reach_pose))
            {
                var ends=geometry["ends"].AsVector2Array();var rings=geometry["rings"].AsGodotArray();
                for(int i=0;i<3;i++)
                    if(canvas.Get("tool").AsString()=="Rotate") overlay.DrawPolyline(rings[i].AsVector2Array(),AxisColors[i],2,true);
                    else {overlay.DrawLine(geometry["center"].AsVector2(),ends[i],AxisColors[i],2.5f,true);overlay.DrawCircle(ends[i],5,AxisColors[i]);}
                if(canvas.Get("tool").AsString()=="Rotate"&&geometry.TryGetValue("view_ring",out var viewRing))
                    overlay.DrawPolyline(viewRing.AsVector2Array(),new Color("d8e6ea"),1.5f,true);
            }
        }
        if(editor.mode=="Draw")
        {
            Vector2 p=Project(canvas,state.Get("cursor").AsVector3());
            var joint=_geometry.pick_bone(canvas,editor,compare,state.Get("mouse").AsVector2(),true);
            bool snapped=joint.Count>0 && armature!=null;
            overlay.DrawCircle(p,5,snapped?new Color("7cf4ce"):new Color("ffce80"));overlay.DrawArc(p,snapped?11:8,0,Mathf.Tau,24,snapped?new Color("7cf4ce"):new Color("0c1721"),2,true);
            if(snapped)
            {
                int index=joint["bone"].AsInt32();
                var bones=armature!.Get("bones").AsGodotArray();
                if(index>=0 && index<bones.Count)
                    Text(p+new Vector2(13,-12),"Snap: "+bones[index].AsGodotDictionary()["name"].AsString()+(joint["end"].AsBool()?" tip":" root"),new Color("b1ffe8"));
            }
            if(state.Get("chain").VariantType==Variant.Type.Vector3) overlay.DrawLine(Project(canvas,state.Get("chain").AsVector3()),p,new Color("ffce80"),2,true);
            Text(new Vector2(12,24),"Draw: "+state.Get("construction").AsString()+" · click / release joints · Enter ends chain · RMB cancels point",new Color("ffe0a1"));
        }
        else if(editor.mode=="Weight")
        {
            var handles=_geometry.handles(canvas,editor,compare);float length=handles.TryGetValue("length",out var value)?(float)value.AsDouble():1;
            float brushRadius=(float)state.Get("brush_radius").AsDouble();
            float radius=brushRadius*75/Mathf.Max(.0001f,length);Vector2 mouse=state.Get("mouse").AsVector2();
            var document=canvas.Get("session").As<RefCounted>().Get("document").As<Resource>();Transform3D transform=armature==null?Transform3D.Identity:document.Call("world_transform",armature).AsTransform3D();
            var hover=state.Get("hover_hit").AsGodotDictionary();
            Variant hit=default;
            string activeDrag=state.Get("drag").AsString();
            bool hasHit=(activeDrag.Length==0||activeDrag=="weight") && hover.TryGetValue("point",out hit) && hit.VariantType==Variant.Type.Vector3 &&
                hover.TryGetValue("screen",out var sampledScreen) && sampledScreen.VariantType==Variant.Type.Vector2 &&
                sampledScreen.AsVector2().DistanceSquaredTo(mouse)<24*24;
            Vector3 brushPoint=hasHit?hit.AsVector3():Vector3.Zero;
            if(hasHit&&brushPoint.IsFinite()&&!camera.IsPositionBehind(brushPoint))
                radius=Project(canvas,brushPoint+camera.GlobalBasis.X*brushRadius).DistanceTo(Project(canvas,brushPoint));
            if(state.Get("weight_tool").AsString()=="Brush")
                overlay.DrawArc(mouse,Mathf.Clamp(radius,3,600),0,Mathf.Tau,64,new Color("f3f5ff"),1.5f,true);
            if(hasHit&&brushPoint.IsFinite()&&armature!=null&&editor.symmetry&&(uint)editor.symmetry_axis<3&&
                double.IsFinite(editor.symmetry_offset)&&RigBindingGeometry.ValidTransform(transform))
            {
                var bones=armature.Get("bones").AsGodotArray();
                if((uint)editor.selected_bone<(uint)bones.Count)
                {
                    var bone=bones[editor.selected_bone].AsGodotDictionary();
                    bool paired=bone.GetValueOrDefault("mirror_id","").AsString().Length>0;
                    if(!paired)
                    {
                        var rest=_math.globals(bones,false);
                        Vector3 head=rest[editor.selected_bone].Origin,tail=_math.tail(bone,rest[editor.selected_bone]);
                        paired=RigMath.OnMirrorPlane(head,tail,editor.symmetry_axis,editor.symmetry_offset);
                    }
                    if(paired)
                    {
                        Vector3 local=transform.AffineInverse()*brushPoint;
                        local[editor.symmetry_axis]=(float)(2*editor.symmetry_offset-local[editor.symmetry_axis]);
                        Vector3 reflected=transform*local;
                        if(reflected.IsFinite()&&!camera.IsPositionBehind(reflected))
                        {
                            Vector2 center=Project(canvas,reflected);
                            float reflectedRadius=Project(canvas,reflected+camera.GlobalBasis.X*brushRadius).DistanceTo(center);
                            overlay.DrawArc(center,Mathf.Clamp(reflectedRadius,3,600),0,Mathf.Tau,64,new Color("79dfc5"),1.5f,true);
                        }
                    }
                }
            }
            Text(new Vector2(12,24),"Weight: "+state.Get("brush_mode").AsString()+" · Shift+wheel radius · Ctrl subtracts · W/E/R pose handles",new Color("b7e5ff"));
            var regionGeometry=new Dictionary<string,Vector3[][]>();
            foreach(var pair in state.Get("region").AsGodotDictionary())
            {
                var entry=pair.Value.AsGodotDictionary();string id=entry["id"].AsString();var item=document.Call("component",id).As<Resource>();
                if(item==null||item.Get("binding").As<Resource>()==null||armature==null||item.Get("skeleton_id").AsString()!=armature.Get("id").AsString()) continue;
                if(!regionGeometry.TryGetValue(id,out var surfaces)) {var data=_paint.geometry(item,armature,compare,state.Get("drag").AsString()=="weight",state.Get("geometry_cache").AsGodotDictionary(),state.Get("stroke_geometry").AsGodotDictionary());if(!data.TryGetValue("points",out var pointsValue)||pointsValue.VariantType!=Variant.Type.Array)continue;surfaces=pointsValue.AsGodotArray().Select(value=>value.AsVector3Array()).ToArray();regionGeometry[id]=surfaces;}
                int surface=entry["surface"].AsInt32(),vertex=entry["vertex"].AsInt32();if(surface<0||surface>=surfaces.Length) continue;var points=surfaces[surface];if(vertex<0||vertex>=points.Length) continue;
                Vector3 point=transform*points[vertex];if(!camera.IsPositionBehind(point)) overlay.DrawCircle(Project(canvas,point),3,Colors.White);
            }
            if(state.Get("drag").AsString() is "region" or "bone_region") {Vector2 start=state.Get("region_start").AsVector2();var rect=new Rect2(start,mouse-start).Abs();overlay.DrawRect(rect,new Color(.3f,.7f,1,.15f));overlay.DrawRect(rect,new Color("9bdcff"),false,1);}
        }
        else Text(new Vector2(12,24), editor.mode == "Pose" && editor.reach_pose
            ? "Reach · Drag the tip of a connected bone · Ctrl snap · Esc cancels"
            : "Rig "+editor.mode+" · drag joints · W/E/R pose tools · Esc cancels · Delete bone",new Color("b7e5ff"));
    }
}
