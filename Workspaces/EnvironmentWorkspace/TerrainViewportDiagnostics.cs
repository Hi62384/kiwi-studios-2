using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Only EnvironmentViewportRuntime owns this helper. Nothing is inserted into
// the environment document, its actor runtime, or the scene collision world.
internal sealed class TerrainViewportDiagnostics
{
    internal const string CollisionMode="Collision geometry", LodMode="LOD wireframe", FullMode="LOD full detail";
    internal const int TriangleBudget=32768, ChunkBudget=8;
    private sealed record Entry(ulong ShapeId,MeshInstance3D Visual,int Triangles);
    private readonly Dictionary<ulong,Entry> _entries=new();
    private readonly HashSet<ulong> _oversized=new();
    private Node3D? _root;
    private StandardMaterial3D? _material;
    private Viewport.DebugDrawEnum _baseDraw;
    private float _baseThreshold;
    private bool _lodActive;
    private string _mode="";
    private string _summary="";
    private double _elapsed;
    internal int CollisionTriangles { get; private set; }
    internal int CollisionChunks=>_entries.Count;
    internal string Summary=>_summary;
    internal static bool IsLod(string mode)=>mode is LodMode or FullMode;
    internal bool BaseWireframe(SubViewport view)=>(_lodActive?_baseDraw:view.DebugDraw)==Viewport.DebugDrawEnum.Wireframe;

    internal void ToggleBaseWireframe(SubViewport view)
    {
        var next=BaseWireframe(view)?Viewport.DebugDrawEnum.Disabled:Viewport.DebugDrawEnum.Wireframe;
        if(_lodActive)_baseDraw=next;else view.DebugDraw=next;
    }

    internal void ApplyLod(SubViewport view,string mode)
    {
        if(!IsLod(mode))
        {
            if(_lodActive){view.DebugDraw=_baseDraw;view.MeshLodThreshold=_baseThreshold;_lodActive=false;}
            return;
        }
        if(!_lodActive){_baseDraw=view.DebugDraw;_baseThreshold=view.MeshLodThreshold;_lodActive=true;}
        // Godot selects the actual per-surface indices on the GPU renderer.
        // Do not manufacture a purported per-chunk LOD number in the editor.
        // The native wireframe displays the submitted topology on Forward+.
        view.DebugDraw=mode==LodMode&&RenderingServer.GetCurrentRenderingMethod()=="forward_plus"
            ?Viewport.DebugDrawEnum.Wireframe:_baseDraw;
        view.MeshLodThreshold=mode==FullMode?0:Math.Max(.001f,_baseThreshold);
    }

    internal static Vector3[] WireVertices(Vector3[] faces)
    {
        if(faces.Length%3!=0||faces.Length/3>TriangleBudget)return Array.Empty<Vector3>();
        var wire=new Vector3[faces.Length*2];
        for(int i=0;i<faces.Length;i+=3)
        {
            int j=i*2;wire[j]=faces[i];wire[j+1]=faces[i+1];wire[j+2]=faces[i+1];
            wire[j+3]=faces[i+2];wire[j+4]=faces[i+2];wire[j+5]=faces[i];
        }
        return wire;
    }

    internal void SyncCollision(Node world,Node3D? terrain,Camera3D camera)
    {
        if(terrain==null||!GodotObject.IsInstanceValid(terrain)||!terrain.IsVisibleInTree())
        {ClearCollision();_summary="Select a visible terrain to inspect collision.";return;}
        if(_root==null||!GodotObject.IsInstanceValid(_root))
        {
            _root=new Node3D {Name="TerrainCollisionDebug"};_root.SetMeta("kiwi_physics_excluded",true);world.AddChild(_root);
            _material=new StandardMaterial3D {AlbedoColor=new Color(.15f,1f,.76f,.85f),ShadingMode=BaseMaterial3D.ShadingModeEnum.Unshaded,NoDepthTest=true,Transparency=BaseMaterial3D.TransparencyEnum.Alpha};
        }
        var candidates=new List<(MeshInstance3D Chunk,CollisionShape3D Collider,ConcavePolygonShape3D Shape,float Distance)>();
        foreach(var child in terrain.GetChildren())
        {
            if(child is not MeshInstance3D chunk||!chunk.IsVisibleInTree()||chunk.Mesh==null||!chunk.HasMeta("terrain_key"))continue;
            var body=chunk.GetNodeOrNull<StaticBody3D>("Collision");
            var collider=body?.GetNodeOrNull<CollisionShape3D>("Shape");
            if(body==null||body.CollisionLayer==0||collider==null||collider.Disabled||collider.Shape is not ConcavePolygonShape3D shape)continue;
            var box=chunk.GlobalTransform*chunk.GetAabb();var nearest=camera.GlobalPosition.Clamp(box.Position,box.End);
            candidates.Add((chunk,collider,shape,camera.GlobalPosition.DistanceSquaredTo(nearest)));
        }
        candidates.Sort((a,b)=>{int order=a.Distance.CompareTo(b.Distance);return order!=0?order:a.Chunk.GetInstanceId().CompareTo(b.Chunk.GetInstanceId());});
        var live=new HashSet<ulong>();int used=0,shown=0;
        foreach(var candidate in candidates)
        {
            if(shown>=ChunkBudget||used>=TriangleBudget)break;
            var (chunk,collider,shape,_)=candidate;ulong id=chunk.GetInstanceId(),shapeId=shape.GetInstanceId();
            if(_entries.TryGetValue(id,out var prior)&&prior.ShapeId!=shapeId){Drop(id);prior=null;}
            int triangles=prior?.Triangles??collider.GetMeta("terrain_collision_triangles",0).AsInt32();
            if(_oversized.Contains(shapeId)||triangles>TriangleBudget-used)continue;
            if(prior==null)
            {
                var faces=shape.GetFaces();triangles=faces.Length/3;
                if(triangles>TriangleBudget){_oversized.Add(shapeId);continue;}
                if(triangles==0||triangles>TriangleBudget-used)continue;
                var wire=WireVertices(faces);if(wire.Length==0)continue;
                using var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex]=wire;
                using var mesh=new ArrayMesh();mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Lines,arrays);
                var visual=new MeshInstance3D {Name="Collision_"+id,Mesh=mesh,MaterialOverride=_material,CastShadow=GeometryInstance3D.ShadowCastingSetting.Off};
                visual.SetMeta("kiwi_physics_excluded",true);_root.AddChild(visual);
                prior=new Entry(shapeId,visual,triangles);_entries[id]=prior;
            }
            prior.Visual.GlobalTransform=collider.GlobalTransform;
            used+=prior.Triangles;shown++;live.Add(id);
        }
        foreach(ulong id in _entries.Keys.Where(id=>!live.Contains(id)).ToArray())Drop(id);
        // Cache only failures from currently live shapes, not retired terrain versions.
        _oversized.IntersectWith(candidates.Select(candidate=>candidate.Shape.GetInstanceId()));
        CollisionTriangles=used;
        _summary=$"Exact active colliders: {shown}/{candidates.Count} chunks · {used:N0} triangles"+(shown<candidates.Count?" (nearest within budget)":"");
    }

    private void Drop(ulong id)
    {
        if(!_entries.Remove(id,out var entry))return;
        if(GodotObject.IsInstanceValid(entry.Visual))
        {
            entry.Visual.Hide();entry.Visual.Mesh=null;entry.Visual.MaterialOverride=null;
            entry.Visual.GetParent()?.RemoveChild(entry.Visual);entry.Visual.QueueFree();
        }
    }

    internal void ClearCollision()
    {
        foreach(var id in _entries.Keys.ToArray())Drop(id);
        _oversized.Clear();CollisionTriangles=0;
        if(_root!=null&&GodotObject.IsInstanceValid(_root))
        {
            // Remove from the world immediately. QueueFree alone leaves the old
            // named node discoverable until the end of the frame and conflicts
            // with re-opening collision diagnostics in the same frame.
            _root.Hide();_root.GetParent()?.RemoveChild(_root);_root.QueueFree();
        }
        _root=null;_material?.Dispose();_material=null;
    }
    internal void Reset(SubViewport view)
    {ApplyLod(view,"Off");ClearCollision();_mode="";_summary="";_elapsed=0;}

    internal void Process(KiwiEnvironmentViewport canvas,KiwiEnvironmentRuntime runtime,double delta)
    {
        var mode=canvas.terrain_debug_mode;var view=canvas.viewport;
        if(!canvas.IsVisibleInTree()){Reset(view);return;}
        bool changed=mode!=_mode;_mode=mode;_elapsed+=delta;
        if(changed){ApplyLod(view,mode);if(mode!=CollisionMode)ClearCollision();_summary="";}
        if(!changed&&_elapsed<.2)return;
        _elapsed=0;
        if(mode==CollisionMode)
        {
            Node3D? terrain=runtime.nodes.TryGetValue(runtime.terrain_debug_id,out var node)?node.As<Node3D>():null;
            SyncCollision(canvas.world,terrain,canvas.camera);
        }
        else if(IsLod(mode))
        {
            int primitives=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.PrimitivesInFrame);
            int draws=view.GetRenderInfo(Viewport.RenderInfoType.Visible,Viewport.RenderInfo.DrawCallsInFrame);
            string method=RenderingServer.GetCurrentRenderingMethod();
            string label=mode==FullMode?"Full-detail comparison":method=="forward_plus"?"Actual renderer wireframe":"Automatic LOD (wireframe requires Forward+)";
            _summary=$"{label} · viewport visible primitives: {primitives:N0} · draws: {draws:N0}";
        }
        else _summary="";
        if(changed||mode==CollisionMode||IsLod(mode))canvas.overlay.QueueRedraw();
    }

    internal void Draw(Control overlay)
    {
        if(_summary.Length==0)return;
        var font=ThemeDB.FallbackFont;
        const int size=13;float width=Math.Min(overlay.Size.X-16,font.GetStringSize(_summary,HorizontalAlignment.Left,-1,size).X+18);
        if(width<=0)return;
        var origin=new Vector2(8,Math.Max(8,overlay.Size.Y-52));
        overlay.DrawRect(new Rect2(origin,new Vector2(width,27)),new Color(.025f,.045f,.06f,.9f));
        overlay.DrawString(font,origin+new Vector2(8,19),_summary,HorizontalAlignment.Left,width-14,size,new Color(.84f,1f,.94f));
    }
}
