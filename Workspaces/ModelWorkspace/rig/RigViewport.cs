using Godot;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class RigViewport : RefCounted
{
    public Control canvas {get;set;}=null!;
    public RigEditor editor {get;set;}=null!;
    public Settings nodes {get;set;}=new();
    public Settings signatures {get;set;}=new();
    public Settings heat_signature {get;set;}=new();
    public string construction {get;set;}="Inside mesh";
    public double depth {get;set;}
    public double brush_radius {get;set;}=.3;
    public double brush_strength {get;set;}=.25;
    public double brush_value {get;set;}=1;
    public string brush_mode {get;set;}="Add";
    public bool paint_hidden {get;set;}
    public Variant chain {get;set;}
    public int chain_parent {get;set;}=-1;
    public bool placing {get;set;}
    public Vector3 cursor {get;set;}
    public Vector2 mouse {get;set;}
    public string drag {get;set;}="";
    public bool drag_end {get;set;}
    public int drag_axis {get;set;}=-1;
    public Vector3 drag_origin {get;set;}
    public Vector3 drag_point {get;set;}
    public Vector2 drag_mouse {get;set;}
    public Vector3 drag_normal {get;set;}=Vector3.Forward;
    public Godot.Collections.Array<Settings> drag_before {get;set;}=new();
    public Godot.Collections.Array<int> drag_bones {get;set;}=new();
    public Godot.Collections.Array<Vector3> drag_axes {get;set;}=new();
    public double drag_length {get;set;}=1;
    public RefCounted? gesture_session {get;set;}
    public Resource? gesture_document {get;set;}
    public Resource? gesture_rig {get;set;}
    public string gesture_token {get;set;}="";
    public Settings weight_before {get;set;}=new();
    public Settings weight_after {get;set;}=new();
    public Settings touched {get;set;}=new();
    public Settings geometry_cache {get;set;}=new();
    public Settings stroke_geometry {get;set;}=new();
    public long last_paint {get;set;}
    public long last_geometry_refresh {get;set;}
    public long last_hover {get;set;}
    public Variant last_paint_position {get;set;}
    public Settings hover_hit {get;set;}=new();
    public bool compare_rest {get;set;}
    public RefCounted? stroke_session {get;set;}
    public Resource? stroke_document {get;set;}
    public Resource? stroke_rig {get;set;}
    public Variant stroke_cancel {get;set;}
    public string weight_tool {get;set;}="Brush";
    public bool selected_only {get;set;}
    public Settings region {get;set;}=new();
    public Vector2 region_start {get;set;}
    public bool region_additive {get;set;}
    private readonly RigViewportGeometry _geometry=new();
    private readonly RigViewportSync _sync=new();
    private readonly RigPaintGeometry _paint=new();
    private readonly RigViewportGestures _gestures=new();
    private readonly RigViewportOverlay _overlay=new();
    private readonly RigViewportInput _input=new();
    private readonly Dictionary<string,Mesh> _regionSources=new();
    private RefCounted? _regionSession;
    public void sync()
    {
        TrackRegionSources();
        var active=editor.enabled?editor.rig():null;
        if(active!=null&&chain_parent>=active.Get("bones").AsGodotArray().Count){chain=default;chain_parent=-1;placing=false;}
        _sync.sync(canvas,editor,compare_rest,nodes,signatures,heat_signature,geometry_cache);
    }
    public Godot.Collections.Array<Transform3D> world_bones()=>_geometry.world_bones(canvas,editor,compare_rest);
    public Settings pick_bone(Vector2 point,bool jointsOnly)=>_geometry.pick_bone(canvas,editor,compare_rest,point,jointsOnly);
    public Variant plane_hit(Vector2 point,Vector3 origin,Vector3 normal)=>_geometry.plane_hit(canvas,point,origin,normal);
    public Vector3 placement(Vector2 point)=>_geometry.placement(canvas,editor,compare_rest,point,construction,depth);
    public Settings handles()=>_geometry.handles(canvas,editor,compare_rest);
    public int handle_at(Vector2 point,Settings geometry)=>_geometry.handle_at(canvas.Get("tool").AsString(),point,geometry);
    public void draw()=>_overlay.draw(canvas,editor,this);
    public void begin_joint(int index,bool end,Vector2 point)=>_gestures.begin_joint(canvas,editor,this,index,end,point);
    public bool begin_pose(int index,Vector2 point)=>_gestures.begin_pose(canvas,editor,this,index,point);
    public void update_drag(Vector2 point,bool snap)=>_gestures.update_drag(canvas,editor,this,point,snap);
    public Settings _paint_geometry(Resource item)=>_paint.geometry(item,editor.rig()!,compare_rest,drag=="weight",geometry_cache,stroke_geometry);
    public void paint(Vector2 point,bool subtract,bool force)=>_paint.paint(canvas,editor,this,point,subtract,force);
    public void finish(bool cancel)=>_gestures.finish(canvas,this,cancel);
    public bool handle_event(InputEvent input)=>_input.handle_event(canvas,editor,this,input);
    public void select_region(Rect2 rect,bool additive)
    {
        TrackRegionSources();
        _paint.select_region(canvas,editor,this,rect,additive);
        TrackRegionSources();
    }
    private void TrackRegionSources()
    {
        var session=canvas.Get("session").As<RefCounted>();
        if(session!=_regionSession){_regionSources.Clear();_regionSession=session;}
        if(region.Count==0){_regionSources.Clear();return;}
        var document=session.Get("document").As<Resource>();var ids=new HashSet<string>();
        foreach(var value in region.Values)
            if(value.VariantType==Variant.Type.Dictionary)
            {
                using var entry=value.AsGodotDictionary();
                string id=entry.GetValueOrDefault("id","").AsString();if(id.Length>0)ids.Add(id);
            }
        foreach(string id in ids)
        {
            var item=document.Call("component",id).As<Resource>();
            var current=item?.Get("binding").As<Resource>()?.Get("source_mesh").As<Mesh>();
            if(_regionSources.TryGetValue(id,out var previous)&&previous!=current&&GodotObject.IsInstanceValid(previous))
                RigPaintGeometry.RemapSplitRegion(id,previous,current,region);
            if(current==null)_regionSources.Remove(id);else _regionSources[id]=current;
        }
        foreach(string stale in _regionSources.Keys.Where(id=>!ids.Contains(id)).ToArray())_regionSources.Remove(stale);
    }
    public void select_bones_in_region(Rect2 rect,bool additive)
    {
        if(editor.rig() is not Resource armature)return;
        var bones=armature.Get("bones").AsGodotArray();var world=_geometry.world_bones(canvas,editor,compare_rest);var camera=canvas.Get("camera").As<Camera3D>();var found=new List<int>();var visible=_geometry.VisibleBones(editor,armature);
        var inverse=camera.GlobalTransform.AffineInverse();rect=rect.Abs();using var math=new RigMath();
        for(int i=0;i<bones.Count&&i<world.Count;i++)
        {
            if(visible!=null&&!visible.Contains(i))continue;
            Vector3 head=world[i].Origin,tail=math.tail(bones[i].AsGodotDictionary(),world[i]);
            if(!ModelViewportPicking.ClipSegmentToDepthRange(ref head,ref tail,inverse,camera.Near,camera.Far))continue;
            Vector2 a=canvas.Call("project",head).AsVector2(),b=canvas.Call("project",tail).AsVector2();bool hit=rect.HasPoint(a)||rect.HasPoint(b);
            if(!hit){Vector2[] corners={rect.Position,new(rect.End.X,rect.Position.Y),rect.End,new(rect.Position.X,rect.End.Y)};for(int edge=0;edge<4&&!hit;edge++)hit=Geometry2D.SegmentIntersectsSegment(a,b,corners[edge],corners[(edge+1)%4]).VariantType!=Variant.Type.Nil;}
            if(hit)found.Add(i);
        }
        editor.select_many(found.ToArray(),additive);canvas.EmitSignal("gesture_finished");
    }
    public void fill_region()=>editor.fill_region(region,brush_value);
    public void release()
    {
        // A tab can close while the pointer is still down. Roll back the
        // unfinished stroke or pose before discarding its history buffers.
        if(drag.Length>0&&GodotObject.IsInstanceValid(canvas)&&GodotObject.IsInstanceValid(editor))
            _gestures.finish(canvas,this,true);
        // A managed editor must not keep an entire GDScript document graph alive
        // until Godot has already unloaded those scripts during engine shutdown.
        stroke_session=null;stroke_document=null;stroke_rig=null;stroke_cancel=default;gesture_session=null;gesture_document=null;gesture_rig=null;gesture_token="";chain=default;drag="";
        if(editor!=null)editor.session=null;
        editor=null!;canvas=null!;
        nodes.Clear();signatures.Clear();heat_signature.Clear();drag_before.Clear();drag_bones.Clear();
        weight_before.Clear();weight_after.Clear();touched.Clear();geometry_cache.Clear();
        stroke_geometry.Clear();hover_hit.Clear();region.Clear();_regionSources.Clear();_regionSession=null;
    }
}
