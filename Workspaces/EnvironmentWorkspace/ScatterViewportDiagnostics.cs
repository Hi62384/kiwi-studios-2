using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

// Draw through the existing 2D viewport overlay, not an extra 3D hierarchy.
// Store only a bounded set of world-space lines/points for the selected layer.
internal sealed class ScatterViewportDiagnostics
{
    internal static readonly string[] Modes={"Off","Scatter density","Biome / habitat suitability","Placement masks & exclusions",
        "Object bounds","Root positions","Surface normals","LOD / render batches","Instance counts & seed","Collision geometry"};
    internal const int PointBudget=384,LineBudget=4096,BoxBudget=128;
    private readonly List<(Vector3 Point,Color Color)> _points=new(PointBudget);
    private readonly List<(Vector3 A,Vector3 B,Color Color)> _lines=new(LineBudget);
    private string _mode="",_layer="",_summary="";
    private long _key=long.MinValue;
    private ulong _node;
    private Transform3D _pose;
    private double _elapsed,_rebuildElapsed;
    private static readonly Color Green=new(.2f,1,.55f,.95f),Red=new(1,.25f,.19f,.95f),Blue=new(.25f,.75f,1,.95f),Yellow=new(1,.8f,.3f,.95f);
    internal int PointCount=>_points.Count;
    internal int LineCount=>_lines.Count;
    internal string Summary=>_summary;
    internal void Reset()
    {_points.Clear();_lines.Clear();_mode="";_layer="";_summary="";_node=0;_key=long.MinValue;_elapsed=0;_rebuildElapsed=0;}
    private void Point(Vector3 p,Color c){if(_points.Count<PointBudget&&p.IsFinite())_points.Add((p,c));}
    private void Line(Vector3 a,Vector3 b,Color c){if(_lines.Count<LineBudget&&a.IsFinite()&&b.IsFinite())_lines.Add((a,b,c));}
    private void Box(Aabb bounds,Transform3D pose,Color color)
    {
        for(int i=0;i<8;i++)
        {
            Vector3 Corner(int j)=>pose*(bounds.Position+bounds.Size*new Vector3(j&1,(j>>1)&1,(j>>2)&1));
            for(int axis=0;axis<3;axis++)if((i&(1<<axis))==0)Line(Corner(i),Corner(i|(1<<axis)),color);
        }
    }
    private static Variant Get(Settings d,string name,Variant fallback=default)=>d.TryGetValue(name,out var value)?value:fallback;
    internal static int[] SampleIndices(int count,int budget)
    {
        if(count<=0||budget<=0)return Array.Empty<int>();
        int n=Math.Min(count,budget);var indices=new int[n];
        for(int i=0;i<n;i++)indices[i]=(int)((long)i*count/n);
        return indices;
    }
    internal void Build(Node3D layer,KiwiEnvironmentScatter rules,Settings result,string mode,KiwiEnvironmentTerrain? terrain,Camera3D? camera)
    {
        _points.Clear();_lines.Clear();
        var transform=layer.GlobalTransform;
        int count=Get(result,"count",0).AsInt32();
        string prefix=$"{count:N0} instances · seed {rules.seed}";
        string error=Get(result,"error","").AsString();
        if(error.Length>0){_summary=error;return;}
        using var trace=Get(result,"diagnostics",new Settings()).AsGodotDictionary();
        using var placements=Get(result,"placements",new Settings()).AsGodotDictionary();
        if(mode=="Root positions")
        {
            var keys=placements.Keys.ToArray();
            foreach(int i in SampleIndices(keys.Length,PointBudget))
            {
                var id=keys[i];using var placement=placements[id].AsGodotDictionary();
                var point=placement["transform"].AsTransform3D().Origin;
                bool pinned=false;
                if(rules.overrides.TryGetValue(id,out var raw))
                {using var edit=raw.AsGodotDictionary();pinned=Get(edit,"locked",false).AsBool();}
                Point(transform*point,pinned?Yellow:Green);
            }
            _summary=$"{prefix} · {_points.Count} sampled roots (gold = locked)";
        }
        else if(mode=="Scatter density"||mode=="Biome / habitat suitability")
        {
            string key=mode=="Scatter density"?"density":"biome";
            var points=Get(trace,key+"_points",Array.Empty<Vector3>()).AsVector3Array();
            var scores=Get(trace,key+"_scores",Array.Empty<float>()).AsFloat32Array();
            foreach(int i in SampleIndices(Math.Min(points.Length,scores.Length),PointBudget))
                Point(transform*points[i],Red.Lerp(Green,Math.Clamp(scores[i],0,1)));
            _summary=$"{prefix} · {_points.Count} evaluated candidates · "+(key=="density"?
                "density mask: red 0 / green 1": "habitat probability: red 0 / green 1");
        }
        else if(mode=="Surface normals")
        {
            var origins=Get(trace,"normal_points",Array.Empty<Vector3>()).AsVector3Array();
            var normals=Get(trace,"normals",Array.Empty<Vector3>()).AsVector3Array();
            if(Math.Abs(transform.Basis.Determinant())>1e-8f)
            {
                var normalBasis=transform.Basis.Inverse().Transposed();
                float length=(float)Math.Clamp(rules.minimum_distance*.5,.25,3);
                foreach(int i in SampleIndices(Math.Min(origins.Length,normals.Length),PointBudget))
                {
                    var a=transform*origins[i];var normal=(normalBasis*normals[i]).Normalized();
                    Point(a,Green);Line(a,a+normal*length,Blue);
                }
            }
            _summary=$"{prefix} · {_lines.Count} sampled actual surface normals (manual poses omitted)";
        }
        else if(mode=="Placement masks & exclusions")
        {
            // The authored masks are planar in the scatter coordinate system.
            // On caves/meshes this is the projected footprint, not a volume.
            using var sampler=terrain==null?null:new EnvironmentTerrainSampler(terrain);
            Vector3 Lift(Vector2 point)=>transform*new Vector3(point.X,
                sampler!=null&&sampler.Inside(point)?(float)sampler.Height(point)+.03f:.03f,point.Y);
            void Polygon(Vector2[] vertices,Color color)
            {
                if(vertices.Length<2)return;
                foreach(int i in SampleIndices(vertices.Length,Math.Min(128,LineBudget-_lines.Count)))
                    Line(Lift(vertices[i]),Lift(vertices[(i+1)%vertices.Length]),color);
            }
            void Ring(Vector2 point,float radius,bool square,Color color)
            {
                if(_lines.Count+24>LineBudget)return;
                const int n=24;
                Vector2 At(int i){var d=Vector2.FromAngle(i*Mathf.Tau/n);if(square)d/=Math.Max(Math.Abs(d.X),Math.Abs(d.Y));return point+d*radius;}
                for(int i=0;i<n;i++)Line(Lift(At(i)),Lift(At(i+1)),color);
            }
            var rect=rules.region.Abs();Polygon(new[]{rect.Position,new Vector2(rect.End.X,rect.Position.Y),rect.End,new Vector2(rect.Position.X,rect.End.Y)},Blue);
            foreach(var raw in rules.include_polygons){if(_lines.Count>=LineBudget)break;Polygon(raw.AsVector2Array(),Green);}
            foreach(var raw in rules.exclude_polygons){if(_lines.Count>=LineBudget)break;Polygon(raw.AsVector2Array(),Red);}
            foreach(var raw in rules.paint_regions){if(_lines.Count+24>LineBudget)break;var dab=raw.AsVector3();Ring(new Vector2(dab.X,dab.Y),dab.Z,false,Green);}
            foreach(var raw in rules.erase_regions){if(_lines.Count+24>LineBudget)break;var dab=raw.AsVector3();Ring(new Vector2(dab.X,dab.Y),dab.Z,false,Red);}
            foreach(var raw in rules.density_strokes)
            {
                if(_lines.Count+24>LineBudget)break;
                using var data=raw.AsGodotDictionary();var dab=ScatterDensityField.Stroke.Read(data);
                Ring(dab.Point,dab.Radius,dab.Square,dab.Mode is 1 or 4?Red:dab.Mode is 0 or 5?Green:Yellow);
            }
            _summary=$"Masks: green include/restore · red erase/exclude · gold set/smooth · blue region; {_lines.Count:N0} sampled edges";
        }
        else if(mode is "Object bounds" or "LOD / render batches")
        {
            var batches=layer.GetChildren().OfType<MultiMeshInstance3D>().Where(b=>b.IsVisibleInTree()&&b.Multimesh?.Mesh!=null).ToArray();
            int active=0,objects=0;
            foreach(var batch in batches)
            {
                var mm=batch.Multimesh!;
                int visible=mm.VisibleInstanceCount<0?mm.InstanceCount:Math.Min(mm.VisibleInstanceCount,mm.InstanceCount);
                bool inRange=camera==null||batch.VisibilityRangeEnd<=0||
                    camera.GlobalPosition.DistanceTo(batch.GlobalTransform*batch.GetAabb().GetCenter())<=batch.VisibilityRangeEnd+batch.VisibilityRangeEndMargin;
                if(inRange){active++;objects+=visible;}
            }
            int boxes=0;
            if(mode=="LOD / render batches")
            {
                foreach(int index in SampleIndices(batches.Length,BoxBudget))
                {
                    var batch=batches[index];Box(batch.GetAabb(),batch.GlobalTransform,Blue);boxes++;
                }
                _summary=$"{prefix} · {active}/{batches.Length} batches in distance range · {objects:N0} submitted candidates · "+(rules.lod_enabled?"native mesh LOD enabled":"full source detail");
            }
            else
            {
                int perBatch=Math.Max(1,BoxBudget/Math.Max(1,batches.Length));
                foreach(int index in SampleIndices(batches.Length,BoxBudget))
                {
                    var batch=batches[index];var mm=batch.Multimesh!;
                    foreach(int i in SampleIndices(mm.InstanceCount,perBatch))
                    {if(boxes>=BoxBudget)break;Box(mm.Mesh.GetAabb(),batch.GlobalTransform*mm.GetInstanceTransform(i),Yellow);boxes++;}
                    if(boxes>=BoxBudget)break;
                }
                _summary=$"{prefix} · {boxes} sampled rendered mesh-part bounds";
            }
        }
        else if(mode=="Collision geometry")
        {
            var proxy=layer.GetNodeOrNull<MeshInstance3D>("ScatterCollision");
            var body=proxy?.GetNodeOrNull<StaticBody3D>("Collision");
            var collider=body?.GetChildren().OfType<CollisionShape3D>().FirstOrDefault();
            if(body!=null&&body.CollisionLayer!=0&&collider?.Shape is ConcavePolygonShape3D shape&&!collider.Disabled)
            {
                var faces=shape.GetFaces();int countTriangles=faces.Length/3;
                foreach(int i in SampleIndices(countTriangles,LineBudget/3))
                {
                    int k=i*3;var pose=collider.GlobalTransform;
                    var a=pose*faces[k];var b=pose*faces[k+1];var c=pose*faces[k+2];
                    Line(a,b,Green);Line(b,c,Green);Line(c,a,Green);
                }
                _summary=$"Active collision: {_lines.Count/3:N0}/{countTriangles:N0} exact sampled triangles";
            }
            else _summary="No active scatter collision (enable object collisions on the layer).";
        }
        else
        {
            int attempted=Get(result,"attempts",0).AsInt32(),masked=Get(result,"density_masked",0).AsInt32();
            _summary=$"{prefix} · {attempted:N0} attempts · {masked:N0} density-masked · {Get(result,"milliseconds",0.0).AsDouble():F1} ms";
        }
    }
    internal void Process(KiwiEnvironmentViewport canvas,KiwiEnvironmentRuntime runtime,string id,double delta)
    {
        string mode=canvas.scatter_debug_mode;
        if(!canvas.IsVisibleInTree()||mode=="Off"||!Modes.Contains(mode))
        {if(_mode.Length>0){Reset();canvas.overlay.QueueRedraw();}return;}
        _elapsed+=delta;_rebuildElapsed+=delta;
        bool changed=mode!=_mode||id!=_layer;
        _mode=mode;_layer=id;
        if(!runtime.nodes.TryGetValue(id,out var raw)||raw.As<Node3D>() is not { } node||
            !GodotObject.IsInstanceValid(node)||!node.IsVisibleInTree()||node.GetMeta("scatter_rules",default).AsGodotObject() is not KiwiEnvironmentScatter rules)
        {
            if(changed||_node!=0){_points.Clear();_lines.Clear();_node=0;_summary="Select a visible scatter layer to inspect.";canvas.overlay.QueueRedraw();}
            return;
        }
        long key=runtime.signatures.GetValueOrDefault(id,-1L).AsInt64();
        bool refresh=changed||key!=_key||_node!=node.GetInstanceId()||node.GlobalTransform!=_pose;
        // Streaming batch membership changes with the camera. Rebuild only the
        // bounded render diagnostics periodically; static trace is reused.
        if(!refresh&&_rebuildElapsed>=.5&&(mode is "Object bounds" or "LOD / render batches"))refresh=true;
        if(refresh)
        {
            _key=key;_node=node.GetInstanceId();_pose=node.GlobalTransform;_rebuildElapsed=0;
            using var result=node.GetMeta("scatter_result",new Settings()).AsGodotDictionary();
            var terrain=runtime.document?.terrain(rules.terrain_id) as KiwiEnvironmentTerrain;
            Build(node,rules,result,mode,terrain,canvas.camera);
        }
        if(refresh||_elapsed>=.2){_elapsed=0;canvas.overlay.QueueRedraw();}
    }
    internal void Draw(Control overlay,Camera3D camera)
    {
        if(_summary.Length==0)return;
        var viewport=camera.GetViewport().GetVisibleRect().Size;
        if(viewport.X<=0||viewport.Y<=0)return;
        Vector2 Project(Vector3 p)=>camera.UnprojectPosition(p)*overlay.Size/viewport;
        foreach(var (a,b,color) in _lines)
            if(!camera.IsPositionBehind(a)&&!camera.IsPositionBehind(b))
                overlay.DrawLine(Project(a),Project(b),color,1.2f,true);
        foreach(var (point,color) in _points)
            if(!camera.IsPositionBehind(point))overlay.DrawCircle(Project(point),2.5f,color);
        var font=ThemeDB.FallbackFont;const int size=13;
        float width=Math.Min(overlay.Size.X-16,font.GetStringSize(_summary,HorizontalAlignment.Left,-1,size).X+18);
        if(width<=0)return;var origin=new Vector2(8,Math.Max(8,overlay.Size.Y-83));
        overlay.DrawRect(new Rect2(origin,new Vector2(width,27)),new Color(.025f,.045f,.06f,.9f));
        overlay.DrawString(font,origin+new Vector2(8,19),_summary,HorizontalAlignment.Left,width-14,size,new Color(.84f,1,.94f));
    }
}
