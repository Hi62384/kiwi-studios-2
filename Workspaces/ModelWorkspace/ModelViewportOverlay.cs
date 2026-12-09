using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using Settings=Godot.Collections.Dictionary;

public partial class ModelViewportOverlay : RefCounted
{
    private sealed class Data
    {
        public long FaceKey=-1,PointKey=-1;
        public int[][] Faces=Array.Empty<int[]>();
        public Vector3[] Points=Array.Empty<Vector3>(),Normals=Array.Empty<Vector3>(),Centers=Array.Empty<Vector3>();
        public Aabb Bounds;
        public bool HasBounds;
        public List<ModelGeometryOperations.Edge> Edges=new();
        public bool MathReady;
        public void EnsureMath()
        {
            if(MathReady)return;Normals=new Vector3[Faces.Length];Centers=new Vector3[Faces.Length];
            for(int f=0;f<Faces.Length;f++)
            {if(Faces[f].Any(index=>index<0||index>=Points.Length))continue;Normals[f]=ModelGeometryOperations.Normal(Points,Faces[f]);Vector3 center=Vector3.Zero;foreach(int index in Faces[f])center+=Points[index];Centers[f]=center/Math.Max(1,Faces[f].Length);}MathReady=true;
        }
    }
    private readonly Dictionary<ulong,Data> _cache=new();
    private readonly HashSet<ulong> _live=new();
    private readonly Dictionary<string,bool> _markerVisibility=new(StringComparer.Ordinal);
    private long _markerVisibilityKey;
    private bool _markerVisibilityReady;
    private static readonly Color[] AxisColors={new("f3848c"),new("8bddae"),new("85bdff")};
    private Data Acquire(Resource mesh)
    {
        ulong id=mesh.GetInstanceId();_live.Add(id);if(!_cache.TryGetValue(id,out var data)){data=new();_cache[id]=data;}
        Variant faces=mesh.Get("faces"),points=mesh.Get("vertices");long faceKey=GD.Hash(faces),pointKey=GD.Hash(points);
        if(faceKey!=data.FaceKey){data.Faces=faces.AsGodotArray().Select(value=>value.AsInt32Array()).ToArray();data.Edges=ModelGeometryOperations.Edges(data.Faces);data.FaceKey=faceKey;data.MathReady=false;}
        if(pointKey!=data.PointKey)
        {
            data.Points=points.AsVector3Array();data.PointKey=pointKey;data.MathReady=false;data.HasBounds=false;
            foreach (var point in data.Points)
            {
                if (!point.IsFinite()) continue;
                if (!data.HasBounds) { data.Bounds = new Aabb(point, Vector3.Zero); data.HasBounds = true; }
                else data.Bounds = data.Bounds.Expand(point);
            }
        }
        return data;
    }
    public void draw(Control canvas)
    {
        var session=canvas.Get("session").As<RefCounted>();if(session==null){_cache.Clear();return;}
        var groom=canvas.Get("groom_tool").As<RefCounted>();if(groom!=null&&groom.Call("active").AsBool()){_cache.Clear();groom.Call("draw");return;}
        var rig=canvas.Get("rig_tool").As<RefCounted>();var rigEditor=rig?.Get("editor").As<RefCounted>()?.Get("_native").As<RigEditor>();if(rigEditor?.enabled==true){_cache.Clear();rig!.Call("draw");return;}
        var overlay=canvas.Get("overlay").As<Control>();var camera=canvas.Get("camera").As<Camera3D>();Vector2 scale=canvas.Size/(Vector2)canvas.Get("viewport").As<SubViewport>().Size;
        Vector2 Project(Vector3 point)=>camera.UnprojectPosition(point)*scale;
        var document=session.Get("document").As<Resource>();var lookup=ModelDocumentOperations.Lookup(document);var selectedIds=new HashSet<string>(session.Get("selected").AsGodotArray<string>());var primary=session.Call("primary").As<Resource>();string mode=session.Get("mode").AsString();int[] elements=session.Get("elements").AsInt32Array();var elementSet=new HashSet<int>(elements);var evaluated=canvas.Get("evaluated").AsGodotDictionary();
        bool xray=canvas.Get("xray").AsBool(),wireframe=canvas.Get("wireframe").AsBool(),showEdges=canvas.Get("show_edges").AsBool(),showNormals=canvas.Get("show_normals").AsBool();_live.Clear();
        bool pendingSync=canvas.Get("_pending_sync").AsBool();
        using var visibilityInputs=new Godot.Collections.Array {unchecked((long)document.GetInstanceId()),session.Get("revision"),canvas.Get("marker_visibility_revision"),camera.GlobalTransform,
            (int)camera.Projection,camera.Size,camera.Fov,canvas.Size,canvas.Get("preview_hidden")};
        long visibilityKey=GD.Hash(visibilityInputs);
        if(pendingSync||!_markerVisibilityReady||visibilityKey!=_markerVisibilityKey)
        {_markerVisibility.Clear();_markerVisibilityKey=visibilityKey;_markerVisibilityReady=true;}
        foreach(var item in lookup.Values)
        {
            var authored=item.Get("mesh").As<Resource>();if(!ModelDocumentOperations.Accessible(lookup,item,false))continue;string id=item.Get("id").AsString();bool selected=selectedIds.Contains(id),isPrimary=item==primary;
            if(authored==null)
            {
                // Give meshless hierarchy nodes a visible target in object
                // mode, matching the origin used by click and box selection.
                if(mode!="Object"||canvas.Get("preview_hidden").AsGodotDictionary().ContainsKey(id))continue;
                Vector3 origin=ModelDocumentOperations.WorldTransform(lookup,item).Origin;
                if(!origin.IsFinite()||camera.IsPositionBehind(origin))continue;
                Vector2 point=Project(origin);if(!point.IsFinite())continue;
                if(!new Rect2(Vector2.Zero,overlay.Size).Grow(8).HasPoint(point))continue;
                // Match the hit-testing visibility rule so an origin hidden
                // behind a mesh does not look clickable unless X-ray is on.
                if(!xray)
                {
                    if(pendingSync)continue;
                    if(!_markerVisibility.TryGetValue(id,out bool visible))
                        _markerVisibility[id]=visible=canvas.Call("visible_point",origin).AsBool();
                    if(!visible)continue;
                }
                Color color=selected?new Color("7fe6ce"):new Color("a4b8c5");
                overlay.DrawCircle(point,6,new Color("14212b"));
                overlay.DrawArc(point,6,0,Mathf.Tau,20,color,1.5f,true);
                overlay.DrawLine(point-new Vector2(3,0),point+new Vector2(3,0),color,1,true);
                overlay.DrawLine(point-new Vector2(0,3),point+new Vector2(0,3),color,1,true);
                continue;
            }
            if(!selected&&!isPrimary&&!showEdges&&!wireframe)continue;Transform3D transform=ModelViewportPicking.DisplayedTransform(canvas,item,lookup);var mesh=evaluated.TryGetValue(id,out var found)?found.As<Resource>():authored;
            if(isPrimary&&ModelViewportPicking.EditableDisplayMesh(canvas,item) is { } display&&
                (display.HasMeta("kiwi_shape_display")||display.HasMeta("kiwi_skin_display")||display.HasMeta("kiwi_extrusion_display")))mesh=display;
            var data=Acquire(mesh);Basis normalBasis=transform.Basis.Inverse().Transposed();
            var world=new Vector3[data.Points.Length];var screen=new Vector2[world.Length];var behind=new bool[world.Length];for(int i=0;i<world.Length;i++){world[i]=transform*data.Points[i];screen[i]=Project(world[i]);behind[i]=camera.IsPositionBehind(world[i]);}
            var front=new bool[data.Faces.Length];if(!xray&&!wireframe){data.EnsureMath();for(int f=0;f<front.Length;f++)front[f]=(normalBasis*data.Normals[f]).Dot(camera.Position-transform*data.Centers[f])>0;}
            if(showEdges||wireframe||selected)
            {
                var lines=new List<Vector2>();foreach(var edge in data.Edges)
                {
                    if(edge.A<0||edge.B<0||edge.A>=screen.Length||edge.B>=screen.Length||behind[edge.A]||behind[edge.B])continue;
                    if(!xray&&!wireframe){bool facing=false;foreach(int f in edge.Faces)if(f>=0&&f<front.Length&&front[f]){facing=true;break;}if(!facing)continue;}
                    lines.Add(screen[edge.A]);lines.Add(screen[edge.B]);
                }
                if(lines.Count>0)overlay.DrawMultiline(lines.ToArray(),selected?new Color(isPrimary?"e8b86f":"83bdf0"):new Color(.5f,.65f,.75f,.3f),selected?1.2f:.6f,true);
            }
            if(!isPrimary)continue;
            if (mode != "Object" && canvas is KiwiModelViewport mirrorView && mirrorView.sculpt.Length == 0 &&
                mirrorView.transform_symmetry is >= 0 and < 3 && double.IsFinite(mirrorView.transform_symmetry_offset))
            {
                var source = Acquire(authored);
                if (source.HasBounds)
                {
                    var bounds = source.Bounds;
                    int axis = mirrorView.transform_symmetry, first = (axis + 1) % 3, second = (axis + 2) % 3;
                    var center = bounds.GetCenter(); center[axis] = (float)mirrorView.transform_symmetry_offset;
                    float width = Mathf.Max(.1f, bounds.Size[first] * .55f), height = Mathf.Max(.1f, bounds.Size[second] * .55f);
                    var corners = new Vector3[4];
                    for (int i = 0; i < 4; i++)
                    {
                        var local = center; local[first] += (i is 0 or 3 ? -width : width); local[second] += (i < 2 ? -height : height);
                        corners[i] = transform * local;
                    }
                    if (corners.All(point => point.IsFinite() && !camera.IsPositionBehind(point)))
                    {
                        var line = corners.Select(Project).Append(Project(corners[0])).ToArray();
                        overlay.DrawPolyline(line, new Color(AxisColors[axis], .65f), 1.4f, true);
                    }
                }
            }
            if(mode!="Object"||showNormals)
            {
                var editable=ModelViewportPicking.EditableDisplayMesh(canvas,item);
                if(editable==null && item is KiwiModelComponent { binding: { rigid_bone_id.Length: 0 } })continue;
                var source=Acquire(editable??authored);source.EnsureMath();var sourceWorld=new Vector3[source.Points.Length];var projected=new Vector2[source.Points.Length];for(int i=0;i<sourceWorld.Length;i++){sourceWorld[i]=transform*source.Points[i];projected[i]=Project(sourceWorld[i]);}
                if(mode=="Face")foreach(int f in elements)
                {
                    if(f<0||f>=source.Faces.Length||(!xray&&(normalBasis*source.Normals[f]).Dot(camera.Position-transform*source.Centers[f])<=0))continue;
                    if(source.Faces[f].Any(index=>index<0||index>=projected.Length))continue;var polygon=source.Faces[f].Select(index=>projected[index]).ToArray();if(polygon.Length>=3&&Geometry2D.TriangulatePolygon(polygon).Length>0)overlay.DrawColoredPolygon(polygon,new Color(1,.65f,.25f,.32f));
                }
                else if(mode=="Vertex"){for(int i=0;i<sourceWorld.Length;i++)if(!camera.IsPositionBehind(sourceWorld[i]))overlay.DrawCircle(projected[i],elementSet.Contains(i)?4:2.5f,new Color(elementSet.Contains(i)?"ffcf83":"91b0c5"));}
                else if(mode=="Edge")
                {
                    if (authored is KiwiModelMesh markedMesh && markedMesh.hard_edges.Length > 0)
                    {
                        var marked = new HashSet<(int, int)>();
                        for (int pair = 0; pair + 1 < markedMesh.hard_edges.Length; pair += 2)
                            marked.Add((Math.Min(markedMesh.hard_edges[pair], markedMesh.hard_edges[pair + 1]),
                                Math.Max(markedMesh.hard_edges[pair], markedMesh.hard_edges[pair + 1])));
                        var hardLines = new List<Vector2>();
                        foreach (var edge in source.Edges)
                        {
                            if (!marked.Contains((edge.A, edge.B)) || edge.A < 0 || edge.B < 0 ||
                                edge.A >= projected.Length || edge.B >= projected.Length ||
                                camera.IsPositionBehind(sourceWorld[edge.A]) || camera.IsPositionBehind(sourceWorld[edge.B])) continue;
                            if (!xray && !wireframe && !edge.Faces.Any(face => face >= 0 && face < source.Faces.Length &&
                                (normalBasis * source.Normals[face]).Dot(camera.Position - transform * source.Centers[face]) > 0)) continue;
                            hardLines.Add(projected[edge.A]); hardLines.Add(projected[edge.B]);
                        }
                        if (hardLines.Count > 0) overlay.DrawMultiline(hardLines.ToArray(), new Color("70d9f0"), 2.4f, true);
                    }
                    var lines=new List<Vector2>();foreach(int index in elements)if(index>=0&&index<source.Edges.Count){var edge=source.Edges[index];if(edge.A>=0&&edge.B>=0&&edge.A<projected.Length&&edge.B<projected.Length){lines.Add(projected[edge.A]);lines.Add(projected[edge.B]);}}if(lines.Count>0)overlay.DrawMultiline(lines.ToArray(),new Color("ffce80"),3,true);
                }
                if(showNormals){var lines=new List<Vector2>();for(int f=0;f<source.Faces.Length;f++){Vector3 point=transform*source.Centers[f];lines.Add(Project(point));lines.Add(Project(point+transform.Basis*source.Normals[f]*.15f));}if(lines.Count>0)overlay.DrawMultiline(lines.ToArray(),new Color("85ccf1"),1,true);}
            }
        }
        foreach(ulong id in _cache.Keys.ToArray())if(!_live.Contains(id))_cache.Remove(id);draw_handles_and_navigation(canvas,"");
    }
    public void draw_handles_and_navigation(Control canvas,string customHint)
    {
        var overlay=canvas.Get("overlay").As<Control>();var camera=canvas.Get("camera").As<Camera3D>();var data=canvas.Call("geometry").AsGodotDictionary();string tool=canvas.Get("tool").AsString();var font=ThemeDB.FallbackFont;
        void Text(Vector2 p,string text,int size,Color color,float width=-1)=>overlay.DrawString(font,p,text,HorizontalAlignment.Left,width,size,color);
        if(data.Count>0)
        {
            Vector2 center=data["center"].AsVector2();var ends=data["ends"].AsVector2Array();var rings=data["rings"].AsGodotArray();
            for(int i=0;i<3;i++)
            {
                if(tool=="Rotate")overlay.DrawPolyline(rings[i].AsVector2Array(),AxisColors[i],2,true);
                else if(center.DistanceTo(ends[i])>15)
                {
                    overlay.DrawLine(center,ends[i],new Color("0b1520"),5,true);overlay.DrawLine(center,ends[i],AxisColors[i],2.4f,true);
                    if(tool=="Scale")overlay.DrawRect(new Rect2(ends[i]-new Vector2(5,5),new Vector2(10,10)),AxisColors[i]);
                    else{Vector2 direction=(ends[i]-center).Normalized(),side=direction.Orthogonal(),tip=ends[i];overlay.DrawColoredPolygon(new[]{tip+direction*4,tip-direction*9+side*5,tip-direction*9-side*5},AxisColors[i]);}
                    Text(ends[i]+new Vector2(7,-4),new[]{"X","Y","Z"}[i],12,AxisColors[i]);
                }
            }
            if(tool!="Rotate")overlay.DrawRect(new Rect2(center-new Vector2(5,5),new Vector2(10,10)),new Color("ffe1a0"));
        }
        Vector2 mouse=canvas.Get("_mouse").AsVector2();if(canvas.Get("_box").AsBool()){Vector2 start=canvas.Get("_start").AsVector2();var rect=new Rect2(start,mouse-start).Abs();overlay.DrawRect(rect,new Color(.3f,.8f,.7f,.12f));overlay.DrawRect(rect,new Color("76e2c2"),false,1);}
        Vector2 compass=new(canvas.Size.X-42,38);var axes=new[]{Vector3.Right,Vector3.Up,Vector3.Back};for(int i=0;i<3;i++){Vector3 direction=camera.Basis.Inverse()*axes[i];Vector2 end=compass+new Vector2(direction.X,-direction.Y)*22;overlay.DrawLine(compass,end,AxisColors[i],2,true);overlay.DrawCircle(end,3,AxisColors[i]);Text(end+new Vector2(4,-4),new[]{"X","Y","Z"}[i],11,AxisColors[i]);}
        if(canvas.Get("sculpt").AsString().Length>0)
        {
            var hit = canvas.Call("pick", mouse).AsGodotDictionary();
            if (hit.Count > 0 && canvas is KiwiModelViewport sculptView
                && sculptView.session?.primary() is KiwiModelComponent sculptItem
                && hit["id"].AsString() == sculptItem.id)
            {
                Vector2 scale = canvas.Size / (Vector2)sculptView.viewport.Size;
                Vector3 point = hit["point"].AsVector3();
                var ink = new Color("84e6ca");
                void DrawRadius(Vector3 center, Color color)
                {
                    Vector2 screen = camera.UnprojectPosition(center) * scale;
                    Vector3 edge = center + camera.Basis.X * (float)sculptView.radius;
                    float radius = (camera.UnprojectPosition(edge) * scale).DistanceTo(screen);
                    overlay.DrawArc(screen, radius, 0, Mathf.Tau, 64, color, 1.5f, true);
                }

                DrawRadius(point, ink);
                int symmetry = sculptView.sculpt_symmetry;
                if (symmetry is >= 0 and < 3)
                {
                    Transform3D world = sculptView.session.document.world_transform(sculptItem);
                    if (RigBindingGeometry.ValidTransform(world))
                    {
                        Vector3 counterpart = world * ModelViewportTransforms.ReflectAt(world.AffineInverse() * point, symmetry, (float)sculptView.sculpt_symmetry_offset);
                        if (!camera.IsPositionBehind(counterpart) && counterpart.DistanceSquaredTo(point) > .000001f)
                            DrawRadius(counterpart, new Color(ink, .55f));
                    }
                }
            }
        }
        string hint=customHint.Length>0?customHint:"RMB fly · MMB orbit · Shift+MMB pan · Wheel zoom · F frame · 1–4 selection · W/E/R transform";
        if (canvas is KiwiModelViewport model && model._create == "Tube")
        {
            Vector2 scale = model.Size / (Vector2)model.viewport.Size;
            var ink = new Color("84e6ca");
            foreach (Vector3 point in model.TubePath)
            {
                Vector2 projected = camera.UnprojectPosition(point) * scale;
                overlay.DrawCircle(projected, 4, ink, true, -1, true);
            }
            var controls = model.TubePath.ToList();
            if (controls.Count == 0 || controls[^1].DistanceSquaredTo(model.TubeCursor) > .000001f)
                controls.Add(model.TubeCursor);
            Vector2? previous = null;
            for (int span = 0; span + 1 < controls.Count; span++)
            {
                Vector3 a = controls[span], b = controls[span + 1];
                Vector3 before = span == 0 ? a + (a - b) : controls[span - 1];
                Vector3 after = span + 2 == controls.Count ? b + (b - a) : controls[span + 2];
                for (int step = span == 0 ? 0 : 1; step <= 4; step++)
                {
                    Vector3 point = a.CubicInterpolate(b, before, after, step / 4f);
                    Vector2 projected = camera.UnprojectPosition(point) * scale;
                    if (previous is Vector2 from)
                        overlay.DrawLine(from, projected, new Color(ink, span + 1 == controls.Count - 1 ? .55f : 1f), 2f, true);
                    previous = projected;
                }
            }
            Vector2 cursor = camera.UnprojectPosition(model.TubeCursor) * scale;
            overlay.DrawCircle(cursor, 3, ink, false, 1.5f, true);
            Vector3 tangent = controls.Count > 1 ? controls[^1] - controls[^2] : model.TubePlane.Y;
            tangent = (tangent - model.TubePlane.Z * tangent.Dot(model.TubePlane.Z)).Normalized();
            Vector3 across = tangent.Cross(model.TubePlane.Z).Normalized();
            if (!tangent.IsZeroApprox() && !across.IsZeroApprox())
            {
                Vector2? ringPrevious = null;
                for (int side = 0; side <= 24; side++)
                {
                    float angle = Mathf.Tau * side / 24;
                    Vector3 ringPoint = model.TubeCursor + model.TubeRadius *
                        (model.TubePlane.Z * Mathf.Cos(angle) + across * Mathf.Sin(angle));
                    Vector2 projected = camera.UnprojectPosition(ringPoint) * scale;
                    if (ringPrevious is Vector2 from) overlay.DrawLine(from, projected, new Color(ink, .8f), 1.4f, true);
                    ringPrevious = projected;
                }
            }
            hint = $"Tube · Wheel radius {model.TubeRadius:F2} · Click path points · Enter creates · Backspace removes point · Esc cancels";
        }
        if(canvas.Get("_drag").AsBool())hint=tool+"  "+canvas.Get("_numeric").AsString()+"  · X/Y/Z constrain · Shift+axis plane · Ctrl snap · Enter confirm · Esc cancel";
        else if(canvas.Get("_extruding").AsBool())hint="Push/pull "+canvas.Get("_extrude_amount").AsDouble().ToString("F3",CultureInfo.InvariantCulture)+" · Type a distance · Ctrl snap · Enter confirm · Esc cancel";
        else if(canvas.Get("_create_phase").AsInt32()>0)hint=canvas.Get("_create").AsString().StartsWith("Cut ",StringComparison.Ordinal)
            ?"Drag footprint, release, then set depth · Click cuts · Esc cancels"
            :"Drag footprint, release, then set height · Click confirms · Esc cancels";
        else if(canvas.Get("_create").AsString().EndsWith(" on surface",StringComparison.Ordinal))hint="Drag on a model surface · Esc cancels";
        else if(canvas.Get("_create").AsString()=="Align face")hint="Click a target surface · Esc cancels";
        else if(canvas.Get("_create").AsString()=="Project vertices")hint="Click the reference mesh · Projects along the current view · Esc cancels";
        else if(canvas.Get("_create").AsString()=="Refit retopology")hint="Enter uses saved reference · Click to choose another · Esc cancels";
        else if(canvas.Get("_create").AsString()=="Retopology face" && canvas is KiwiModelViewport retopology)
        {
            var ink = new Color("84e6ca"); Vector2? previous = null; Vector2 first = default;
            int hover=retopology.RetopologyDragPoint;float best=12f;
            if(hover<0&&!retopology.RetopologySketching)
                for(int index=0;index<retopology.RetopologyPoints.Count;index++)
                {
                    var world=retopology.RetopologyPoints[index];
                    if(retopology.camera.IsPositionBehind(world))continue;
                    float distance=retopology.project(world).DistanceTo(retopology._mouse);
                    if(float.IsFinite(distance)&&distance<best){best=distance;hover=index;}
                }
            for(int index=0;index<retopology.RetopologyPoints.Count;index++)
            {
                Vector3 world=retopology.RetopologyPoints[index];
                Vector2 point = retopology.project(world);
                if (previous is Vector2 last) overlay.DrawLine(last, point, ink, 2, true); else first = point;
                if(index==hover)overlay.DrawCircle(point,7,new Color("17342f"),true,-1,true);
                overlay.DrawCircle(point,index==hover?5:4,ink,true,-1,true);previous=point;
            }
            if (previous is Vector2 end)
            {
                if(retopology.RetopologyPoints.Count>=3)overlay.DrawLine(end,first,new Color(ink,.25f),1,true);
                if(retopology.RetopologyDragPoint<0&&!retopology.RetopologySketching&&
                    new Rect2(Vector2.Zero,overlay.Size).HasPoint(retopology._mouse))
                {
                    // Show the proposed next edge and closure without adding
                    // a point or performing a surface pick on every redraw.
                    overlay.DrawLine(end,retopology._mouse,new Color(ink,.6f),1.5f,true);
                    if(retopology.RetopologyPoints.Count>=2)
                        overlay.DrawLine(retopology._mouse,first,new Color(ink,.25f),1,true);
                }
            }
            hint=retopology.RetopologySketching?"Release to create surface sketch · 64-point limit · Esc cancels":"Trace 3–64 points · Shift-drag sketches · Alt-drag point or edge · Ctrl-click removes · Enter creates · Esc cancels";
        }
        if (canvas is KiwiModelViewport sketch && sketch._create.EndsWith("Sketch on surface", StringComparison.Ordinal))
        {
            if (sketch._create_phase is 1 or 2)
            {
                var ink = new Color("84e6ca");
                Vector2? previous = null;
                Vector2 first = default;
                foreach (Vector2 local in sketch.SurfaceSketch)
                {
                    var point = sketch.project(sketch._create_origin + sketch.CreationSurface * new Vector3(local.X, 0, local.Y));
                    if (previous is { } last) overlay.DrawLine(last, point, ink, 2, true);
                    else { first = point; overlay.DrawCircle(first, 4, ink, true, -1, true); }
                    previous = point;
                }
                if (sketch.SurfaceSketch.Count > 2 && previous is { } end)
                    overlay.DrawLine(end, first, new Color(ink, .4f), 1, true);
                if (sketch._create_phase == 2 && sketch._create_component is { } draft)
                {
                    float depth = draft.parameters["height"].AsSingle();
                    float direction = sketch._create.StartsWith("Cut ", StringComparison.Ordinal) ? -1 : 1;
                    var deep = sketch.project(sketch._create_origin + sketch.CreationSurface.Y * depth * direction);
                    overlay.DrawLine(first, deep, ink, 2, true);
                    overlay.DrawCircle(deep, 4, ink, true, -1, true);
                    Text(deep + new Vector2(8, -4), $"{depth:0.###} m", 11, ink, 100);
                }
            }
            hint = sketch._create_phase == 2 ? "Move to set depth · Click confirms · Esc cancels"
                : "Drag an outline on a surface · Release closes it · Esc cancels";
        }
        Text(new Vector2(12,canvas.Size.Y-14),hint,11,new Color("91acbc"),canvas.Size.X-24);
    }
}
