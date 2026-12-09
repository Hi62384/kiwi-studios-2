using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class RigEditor : RefCounted
{
    private const int SparseFitSampleThreshold = 512;
    private const int SurfaceTriangleSampleCap = 2048;
    private const int SurfaceFitSampleTarget = 2048;
    public RefCounted? session { get; set; }
    public string rig_id { get; set; } = "";
    public bool enabled { get; set; }
    public string mode { get; set; } = "Edit";
    public bool symmetry { get; set; }
    public int symmetry_axis { get; set; }
    public double symmetry_offset { get; set; }
    public bool show_bones { get; set; } = true;
    public bool only_chain { get; set; }
    public bool reach_pose { get; set; }
    public bool connected { get; set; } = true;
    public bool busy { get; set; }
    public string message { get; set; } = "";
    public int selected_bone
    {
        get { if (session == null) return 0; var selection = session.Get("rig_selection").AsGodotDictionary(); return selection.TryGetValue(rig_id, out var value) ? value.AsInt32() : 0; }
        set { if (session == null) return; var selection = session.Get("rig_selection").AsGodotDictionary(); selection[rig_id] = value; session.Set("rig_selection", selection); }
    }
    public int[] selected_bones
    {
        get
        {
            if (session == null) return new[] { selected_bone };
            var all = session.Get("rig_multi_selection").AsGodotDictionary();
            if (!all.TryGetValue(rig_id, out var stored) || stored.VariantType != Variant.Type.Array) return new[] { selected_bone };
            return stored.AsGodotArray().Select(value => value.AsInt32()).Distinct().ToArray();
        }
    }
    public void select_only(int index)
    {
        selected_bone = index;
        if (session == null) return;
        var all = session.Get("rig_multi_selection").AsGodotDictionary(); all[rig_id] = new Godot.Collections.Array<int> { index }; session.Set("rig_multi_selection", all);
    }
    public void toggle_selected(int index)
    {
        var selected = selected_bones.ToList();
        if (selected.Contains(index)) { if (selected.Count > 1) selected.Remove(index); }
        else selected.Add(index);
        selected_bone = selected.Contains(index) ? index : selected.LastOrDefault();
        if (session == null) return;
        var all = session.Get("rig_multi_selection").AsGodotDictionary(); all[rig_id] = new Godot.Collections.Array<int>(selected); session.Set("rig_multi_selection", all);
    }
    public void select_many(IEnumerable<int> indices, bool additive)
    {
        var selected = additive ? selected_bones.ToList() : new List<int>();
        foreach (int index in indices) if (index >= 0 && !selected.Contains(index)) selected.Add(index);
        if (selected.Count == 0) return;
        selected_bone = selected[^1];
        if (session == null) return;
        var all = session.Get("rig_multi_selection").AsGodotDictionary(); all[rig_id] = new Godot.Collections.Array<int>(selected); session.Set("rig_multi_selection", all);
    }
    // Keep the bone the artist started from active while expanding its
    // selection. Pose controls and numeric fields use the active bone as
    // their reference, even though the gesture affects every selected bone.
    public void select_hierarchy(string scope)
    {
        var armature = rig();
        if (armature == null) return;
        var bones = armature.Get("bones").AsGodotArray();
        int primary = selected_bone;
        if ((uint)primary >= (uint)bones.Count) return;
        var result = new List<int>();
        if (scope == "descendants")
        {
            foreach (int index in _math.descendants(armature, primary))
                if (index != primary) result.Add(index);
        }
        else if (scope == "children")
        {
            for (int index = 0; index < bones.Count; index++)
                if (bones[index].AsGodotDictionary().GetValueOrDefault("parent", -1).AsInt32() == primary)
                    result.Add(index);
        }
        else if (scope == "ancestors")
        {
            var seen = new HashSet<int> { primary };
            int parent = bones[primary].AsGodotDictionary().GetValueOrDefault("parent", -1).AsInt32();
            while ((uint)parent < (uint)bones.Count && seen.Add(parent))
            {
                result.Add(parent);
                parent = bones[parent].AsGodotDictionary().GetValueOrDefault("parent", -1).AsInt32();
            }
        }
        else return;
        result.Add(primary);
        select_many(result, false);
    }
    private RefCounted Owner => session ?? throw new InvalidOperationException("The rig editor has no model session.");
    private Resource Document => Owner.Get("document").As<Resource>();
    private readonly RigMath _math = new();
    private readonly RigArmatureEdits _edits = new();
    private readonly RigBindingWeights _bindings = new();
    private readonly RigBindingImport _importer = new();
    private static string Text(Resource value, string property) => value.Get(property).AsString();
    private Resource? Component(string id) => Document.Call("component", id).As<Resource>();
    private bool Action(string label, Action operation)
    {
        var originalDocument = Document;
        // A pending source operation owns its cancellation even when a model
        // gesture is already open. Cancel it before deciding whether this is
        // an inspector preview, then reject captured references if it restored
        // the model document.
        if (Owner.Call("_pending_source_valid").AsBool())
        {
            Owner.Call("_invoke_pending_source_cancel");
            if (Document != originalDocument)
            {
                message = "The model changed while a pending edit was canceled. Try the rig operation again.";
                return false;
            }
        }
        if (Owner.Get("_gesture").AsGodotDictionary().Count > 0)
        {
            // The inspector owns the transaction while a numeric field is
            // dragged. Apply previews inside it without committing each tick;
            // its drag-finished handler will commit or cancel the whole edit.
            operation();
            return true;
        }
        Owner.Call("begin");
        // Beginning an action may cancel a pending source edit and restore a
        // document snapshot. References captured by the caller would then
        // point into the discarded document rather than the current model.
        if (Document != originalDocument)
        {
            Owner.Call("cancel");
            message = "The model changed while a pending edit was canceled. Try the rig operation again.";
            return false;
        }
        try { operation(); } catch { Owner.Call("cancel"); throw; }
        Owner.Call("commit", label);
        return true;
    }
    public Resource? rig()
    {
        var primary = Owner.Call("primary").As<Resource>();
        if (rig_id.Length == 0 && primary != null)
        { if (primary.Get("is_skeleton").AsBool()) rig_id = Text(primary, "id"); else if (Text(primary, "skeleton_id").Length > 0) rig_id = Text(primary, "skeleton_id"); }
        var result = Component(rig_id);
        if (result == null) foreach (Variant value in Document.Get("components").AsGodotArray())
        { var item = value.As<Resource>(); if (item.Get("is_skeleton").AsBool()) { result = item; rig_id = Text(item, "id"); break; } }
        if (result != null) { _math.ensure(result); int count=result.Get("bones").AsGodotArray().Count; selected_bone = Math.Clamp(selected_bone, 0, Math.Max(0, count - 1)); var chosen=selected_bones.Where(index=>index>=0&&index<count).ToList(); if(chosen.Count==0) chosen.Add(selected_bone); if(!chosen.Contains(selected_bone))chosen.Add(selected_bone); var all=Owner.Get("rig_multi_selection").AsGodotDictionary(); all[rig_id]=new Godot.Collections.Array<int>(chosen); Owner.Set("rig_multi_selection",all); }
        return result;
    }
    internal Godot.Collections.Array<Resource> selected_meshes()
    {
        var result = new Godot.Collections.Array<Resource>();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in Owner.Get("selected").AsGodotArray())
            if (value.VariantType == Variant.Type.String && value.AsString().Length > 0) selected.Add(value.AsString());
        if (selected.Count == 0) return result;
        var lookup = ModelDocumentOperations.Lookup(Document);
        foreach (Variant value in Document.Get("components").AsGodotArray())
        {
            var item = value.As<Resource>();
            if (item.Get("mesh").As<Resource>() == null || !ModelDocumentOperations.Accessible(lookup, item, true)) continue;
            bool included = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            Resource? current = item;
            while (current != null)
            {
                string id = Text(current, "id");
                if (!seen.Add(id)) break;
                if (selected.Contains(id)) { included = true; break; }
                lookup.TryGetValue(Text(current, "parent_id"), out current);
            }
            if (included) result.Add(item);
        }
        return result;
    }
    public Godot.Collections.Array<Resource> meshes()
    {
        var result = selected_meshes();
        if (result.Count == 0 && rig() != null)
        {
            var lookup = ModelDocumentOperations.Lookup(Document);
            foreach (Variant value in Document.Get("components").AsGodotArray())
            {
                var item = value.As<Resource>();
                if (item.Get("mesh").As<Resource>() != null && Text(item, "skeleton_id") == rig_id &&
                    ModelDocumentOperations.Accessible(lookup, item, true)) result.Add(item);
            }
        }
        return result;
    }
    public Aabb bounds() => Bounds(false);
    internal Aabb fit_bounds() => Bounds(true);
    private Aabb Bounds(bool evaluatedGeometry)
    {
        bool first = true; var result = new Aabb(Vector3.One * -.5f, Vector3.One);
        foreach (var item in meshes())
        {
            using var evaluated = evaluatedGeometry ? FitGeometry(item) : null;
            var mesh = evaluated ?? item.Get("mesh").As<KiwiModelMesh>();
            if (mesh == null) continue;
            var box = Document.Call("world_transform", item).AsTransform3D() * mesh.bounds();
            result = first ? box : result.Merge(box); first = false;
        }
        return result;
    }

    private KiwiModelMesh? FitGeometry(Resource item)
    {
        // Auto-rig and template fitting should use the same evaluated shape
        // the artist sees, including arrays, Boolean cuts and retopology fits.
        // Bound meshes retain their authored bind geometry instead.
        if (item is not KiwiModelComponent component || component.binding != null || component.skin_mesh != null ||
            (!ModelRetopologyFit.Active(component) && !component.modifiers.Any(entry => entry.GetValueOrDefault("enabled", true).AsBool())))
            return null;
        using var modifiers = new ModelModifiers();
        var evaluated = modifiers.EvaluateInDocument(component, ModelDocumentOperations.Lookup(Document));
        if (evaluated is KiwiModelMesh mesh && !mesh.HasMeta("boolean_error")) return mesh;
        evaluated?.Dispose();
        return null;
    }
    internal Vector3[] sample_selected_geometry(int limit = 15000)
    {
        limit = Math.Max(0, limit);
        var samples = new List<Vector3>(Math.Max(0, limit));
        var selected=selected_meshes();
        for(int itemIndex=0;itemIndex<selected.Count;itemIndex++)
        {
            if (samples.Count >= limit) break;
            var item=selected[itemIndex];
            using var evaluated = FitGeometry(item);
            var mesh = evaluated ?? item.Get("mesh").As<KiwiModelMesh>();
            if (mesh == null) continue;
            var world = Document.Call("world_transform", item).AsTransform3D();
            if (!world.IsFinite()) continue;
            int remaining = limit - samples.Count;
            // Reserve part of the sample budget for each remaining selected
            // mesh. Previously a dense first mesh could consume the whole
            // budget, leaving a character's other parts invisible to auto rig.
            int quota=Math.Max(1,remaining/(selected.Count-itemIndex));
            int componentStart=samples.Count;
            int endCount=Math.Min(limit,samples.Count+quota);
            int vertexCount=mesh.vertices.Length;
            // A fixed integer stride can repeatedly hit the same side of a
            // mesh when vertex ordering alternates across a symmetric model.
            // A coprime jump visits each vertex at most once while spreading
            // the limited sample across the complete buffer.
            int jump=1;
            if(vertexCount>quota)
            {
                jump=Math.Clamp((int)(vertexCount*.6180339887498949),1,vertexCount-1);
                static int GreatestCommonDivisor(int a,int b){while(b!=0)(a,b)=(b,a%b);return a;}
                while(GreatestCommonDivisor(jump,vertexCount)!=1)jump=jump==vertexCount-1?1:jump+1;
            }
            int vertexLimit=Math.Min(vertexCount,quota);
            for (int sampleIndex=0;sampleIndex<vertexLimit&&samples.Count<endCount;sampleIndex++)
            {
                int index=(int)((long)sampleIndex*jump%vertexCount);
                var point = world * mesh.vertices[index];
                if (point.IsFinite()) samples.Add(point);
            }

            // Low-poly sources (a box may only have eight vertices) still need
            // enough geometric samples for template fitting. Sample triangle
            // interiors only when vertex sampling is sparse, and cap retained
            // triangles so complex ngons cannot create a large temporary set.
            var surfaceTriangles = new List<(Vector3 A, Vector3 B, Vector3 C, double Area)>();
            if (samples.Count-componentStart < SparseFitSampleThreshold && samples.Count<endCount && mesh.faces.Count > 0)
            {
                // Keep a bounded, deterministic reservoir while walking the
                // mesh once. Counting and tessellating every face first made
                // sparse meshes with many polygons pay for triangulation twice.
                long seen=0;var random=new Random(0x4b1+itemIndex);
                for (int faceIndex = 0; faceIndex < mesh.faces.Count; faceIndex++)
                {
                    int[] face = mesh.faces[faceIndex];
                    // Triangulation dereferences the face's vertex IDs. A
                    // stale or damaged face must not abort quick-rig fitting
                    // for the rest of the selected geometry.
                    if(face.Length<3||Array.Exists(face,index=>(uint)index>=(uint)vertexCount))continue;
                    int[] indices = mesh.triangles(faceIndex);
                    for (int offset = 0; offset + 2 < indices.Length; offset += 3)
                    {
                        int ia = indices[offset], ib = indices[offset + 1], ic = indices[offset + 2];
                        if ((uint)ia >= (uint)face.Length || (uint)ib >= (uint)face.Length || (uint)ic >= (uint)face.Length) continue;
                        if((uint)face[ia]>=(uint)vertexCount||(uint)face[ib]>=(uint)vertexCount||(uint)face[ic]>=(uint)vertexCount)continue;
                        Vector3 a = world * mesh.vertices[face[ia]], b = world * mesh.vertices[face[ib]], c = world * mesh.vertices[face[ic]];
                        double abX=(double)b.X-a.X,abY=(double)b.Y-a.Y,abZ=(double)b.Z-a.Z;
                        double acX=(double)c.X-a.X,acY=(double)c.Y-a.Y,acZ=(double)c.Z-a.Z;
                        double x=abY*acZ-abZ*acY,y=abZ*acX-abX*acZ,z=abX*acY-abY*acX;
                        double area=.5*Math.Sqrt(x*x+y*y+z*z);
                        if (a.IsFinite() && b.IsFinite() && c.IsFinite() && double.IsFinite(area) && area > 0)
                        {
                            seen++;
                            if(surfaceTriangles.Count<SurfaceTriangleSampleCap)surfaceTriangles.Add((a,b,c,area));
                            else {long index=random.NextInt64(seen);if(index<SurfaceTriangleSampleCap)surfaceTriangles[(int)index]=(a,b,c,area);}
                        }
                    }
                }
            }
            // Give each sparse component its own bounded surface samples. A
            // dense mesh earlier in the selection must not prevent a small
            // low-poly limb from contributing to the fitted armature.
            if (surfaceTriangles.Count > 0 && samples.Count < endCount)
            {
            int wanted = Math.Min(endCount - samples.Count, Math.Max(SurfaceFitSampleTarget - (samples.Count-componentStart), surfaceTriangles.Count));
            double totalArea = surfaceTriangles.Sum(triangle => triangle.Area);
            if (wanted > 0 && totalArea > 0 && double.IsFinite(totalArea))
            {
                var counts = new int[surfaceTriangles.Count];
                var fractions = new double[surfaceTriangles.Count];
                int assigned = 0;
                for (int index = 0; index < surfaceTriangles.Count; index++)
                {
                    double triangleQuota = wanted * surfaceTriangles[index].Area / totalArea;
                    counts[index] = (int)Math.Floor(triangleQuota);
                    fractions[index] = triangleQuota - counts[index];
                    assigned += counts[index];
                }
                foreach (int index in Enumerable.Range(0, fractions.Length).OrderByDescending(index => fractions[index]).Take(wanted - assigned))
                    counts[index]++;

                const double goldenRatioConjugate = .6180339887498949;
                for (int triangleIndex = 0; triangleIndex < surfaceTriangles.Count && samples.Count < endCount; triangleIndex++)
                {
                    var triangle = surfaceTriangles[triangleIndex];
                    int count = counts[triangleIndex];
                    for (int sample = 0; sample < count && samples.Count < endCount; sample++)
                    {
                        double u = Math.Sqrt((sample + .5) / count);
                        double v = ((sample + .5) * goldenRatioConjugate) % 1.0;
                        Vector3 point = triangle.A * (float)(1 - u) + triangle.B * (float)(u * (1 - v)) + triangle.C * (float)(u * v);
                        if (point.IsFinite()) samples.Add(point);
                    }
                }
            }
            }
        }
        return samples.ToArray();
    }
    private static (Vector2 Axis, Vector2 Center, float Length, float Width) HorizontalFrame(Vector3[] points, Aabb fallback)
    {
        float minimumExtent=Math.Max(float.Epsilon,Math.Max(Math.Abs(fallback.Size.X),Math.Max(Math.Abs(fallback.Size.Y),Math.Abs(fallback.Size.Z)))*1e-6f);
        if (points.Length < 2)
        {
            bool xMajor = fallback.Size.X > fallback.Size.Z;
            return (xMajor ? Vector2.Right : Vector2.Down, new Vector2(fallback.GetCenter().X, fallback.GetCenter().Z),
                Math.Max(minimumExtent, xMajor ? fallback.Size.X : fallback.Size.Z),
                Math.Max(minimumExtent, xMajor ? fallback.Size.Z : fallback.Size.X));
        }
        double meanX = 0, meanZ = 0;
        foreach (var point in points) { meanX += point.X; meanZ += point.Z; }
        meanX /= points.Length; meanZ /= points.Length;
        double xx = 0, zz = 0, xz = 0;
        foreach (var point in points)
        {
            double x = point.X - meanX, z = point.Z - meanZ;
            xx += x * x; zz += z * z; xz += x * z;
        }
        double angle = .5 * Math.Atan2(2 * xz, xx - zz);
        var axis = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
        // Canonicalize the otherwise arbitrary eigenvector sign so a Z-axis
        // model keeps the template's forward direction and X-axis models
        // consistently map their front toward +X.
        if (axis.Y > 1e-5f || Math.Abs(axis.Y) <= 1e-5f && axis.X < 0) axis = -axis;
        double minimumAlong = double.PositiveInfinity, maximumAlong = double.NegativeInfinity;
        double minimumAcross = double.PositiveInfinity, maximumAcross = double.NegativeInfinity;
        foreach (var point in points)
        {
            double x = point.X - meanX, z = point.Z - meanZ;
            double along = x * axis.X + z * axis.Y;
            double across = -x * axis.Y + z * axis.X;
            minimumAlong = Math.Min(minimumAlong, along); maximumAlong = Math.Max(maximumAlong, along);
            minimumAcross = Math.Min(minimumAcross, across); maximumAcross = Math.Max(maximumAcross, across);
        }
        float length = (float)(maximumAlong - minimumAlong), width = (float)(maximumAcross - minimumAcross);
        if (!axis.IsFinite() || !float.IsFinite(length) || !float.IsFinite(width) || length < minimumExtent || width < minimumExtent)
        {
            bool xMajor = fallback.Size.X > fallback.Size.Z;
            axis = xMajor ? Vector2.Right : Vector2.Down;
            length = Math.Max(minimumExtent, xMajor ? fallback.Size.X : fallback.Size.Z);
            width = Math.Max(minimumExtent, xMajor ? fallback.Size.Z : fallback.Size.X);
        }
        return (axis, new Vector2((float)meanX, (float)meanZ), length, width);
    }
    internal readonly record struct RigPrincipalAxes(Vector3 Major,Vector3 Middle,Vector3 Minor,
        float MajorExtent,float MiddleExtent,float MinorExtent);
    private readonly record struct RigHumanoidFrame(Vector3 Up,Vector3 Lateral,Vector3 Depth,
        Vector3 Center,float UpExtent,float LateralExtent,float DepthExtent,double Score,bool Valid);
    private readonly record struct RigQuadrupedFrame(Vector3 Forward,Vector3 Up,Vector3 Right,
        Vector3 Center,Vector3 Size,double Score,bool Valid);

    // World-axis AABB centers do not generally coincide with the center of
    // a rotated asymmetric body in its principal frame. Compute the actual
    // projected bounds, using a nearby origin for numerical stability.
    private static (Vector3 Center,Vector3 Size) ProjectedBounds(Vector3[] points,Vector3 origin,
        Vector3 right,Vector3 up,Vector3 forward)
    {
        Vector3 minimum=Vector3.One*float.PositiveInfinity,maximum=Vector3.One*float.NegativeInfinity;
        foreach(var point in points)
        {
            if(!point.IsFinite())continue;
            var delta=point-origin;
            var projected=new Vector3(delta.Dot(right),delta.Dot(up),delta.Dot(forward));
            if(!projected.IsFinite())continue;
            minimum=minimum.Min(projected);maximum=maximum.Max(projected);
        }
        if(!minimum.IsFinite()||!maximum.IsFinite())return (origin,Vector3.Zero);
        var middle=minimum*.5f+maximum*.5f;
        return (origin+right*middle.X+up*middle.Y+forward*middle.Z,maximum-minimum);
    }

    private static RigQuadrupedFrame DetectQuadrupedFrame(Vector3[] points,RigPrincipalAxes axes,Vector3 center)
    {
        var best=new RigQuadrupedFrame(Vector3.Zero,Vector3.Zero,Vector3.Zero,center,Vector3.Zero,double.NegativeInfinity,false);
        if(points.Length<100)return best;
        int minimum=Math.Max(3,points.Length/350);
        Vector3 forward=axes.Major;
        // PCA gives axis lines, not their anatomical signs. The thinner
        // transverse axis can be height or width; evaluate both, and both
        // upright directions, using the torso and four separated feet.
        foreach(var upright in new[]{axes.Middle,axes.Minor})
        foreach(float sign in new[]{1f,-1f})
        {
            Vector3 up=upright*sign,right=forward.Cross(up).Normalized();
            if(right.IsZeroApprox()||!right.IsFinite())continue;
            var frame=ProjectedBounds(points,center,right,up,forward);
            var size=frame.Size;
            if(!size.IsFinite()||size.X<=0||size.Y<=0||size.Z<1.2f*size.Y||size.Z<1.2f*size.X)continue;
            int body=0,front=0,rear=0,lowerCenter=0;
            var legs=new int[4];
            foreach(var point in points)
            {
                var delta=point-frame.Center;
                double x=2.0*delta.Dot(right)/size.X,y=(double)delta.Dot(up)/size.Y+.5;
                double z=2.0*delta.Dot(forward)/size.Z;
                if(Math.Abs(z)<.38&&y>.38&&y<.80&&Math.Abs(x)<.55)body++;
                if(z>.38&&y>.48&&Math.Abs(x)<.55)front++;
                if(z<-.38&&y>.48&&Math.Abs(x)<.55)rear++;
                if(y<.34&&Math.Abs(z)<.20)lowerCenter++;
                if(y<.43&&Math.Abs(z)>.18&&Math.Abs(x)>.10)
                    legs[(z>0?2:0)+(x>0?1:0)]++;
            }
            int smallest=legs.Min(),largest=legs.Max(),head=Math.Max(front,rear);
            if(smallest<minimum||largest>4*smallest||body<minimum*2||head<minimum||
               lowerCenter>smallest*.65)continue;
            double score=(body*2.0+smallest*4.0+head-lowerCenter*3.0)/points.Length;
            if(score<=best.Score)continue;
            // Only reverse the canonical axis with positive head evidence.
            // Similar masses at both ends cannot establish a facing.
            bool reverse=rear>front*1.20;
            var facing=reverse?-forward:forward;
            best=new RigQuadrupedFrame(facing,up,facing.Cross(up).Normalized(),frame.Center,size,score,true);
        }
        return best;
    }
    private static RigHumanoidFrame DetectHumanoidFrame(Vector3[] points,RigPrincipalAxes axes,Vector3 center)
    {
        Vector3[] directions={axes.Major,axes.Middle,axes.Minor};
        float[] extents={axes.MajorExtent,axes.MiddleExtent,axes.MinorExtent};
        var best=new RigHumanoidFrame(Vector3.Zero,Vector3.Zero,Vector3.Zero,center,0,0,0,double.NegativeInfinity,false);
        if(points.Length<100)return best;
        int minimum=Math.Max(3,points.Length/200);
        bool Balanced(int first,int second)=>Math.Min(first,second)>=minimum&&Math.Max(first,second)<=4*Math.Min(first,second);
        for(int upIndex=0;upIndex<3;upIndex++)
        for(int signIndex=0;signIndex<2;signIndex++)
        {
            var remaining=Enumerable.Range(0,3).Where(index=>index!=upIndex).ToArray();
            int lateralIndex=extents[remaining[0]]>=extents[remaining[1]]?remaining[0]:remaining[1];
            int depthIndex=remaining.First(index=>index!=lateralIndex);
            Vector3 up=directions[upIndex]*(signIndex==0?1:-1),lateral=directions[lateralIndex];
            Vector3 depth=lateral.Cross(up).Normalized();
            if(depth.IsZeroApprox()||!depth.IsFinite())continue;
            var projected=ProjectedBounds(points,center,lateral,up,depth);
            if(projected.Size.X<=0||projected.Size.Y<=0||projected.Size.Z<=0)continue;
            // A conventional upright humanoid has a distinct lateral and
            // depth dimension. Thick rectangular solids provide samples in
            // every nominal body region but are not anatomical evidence.
            if(projected.Size.Z>.82f*Math.Min(projected.Size.X,projected.Size.Y))continue;
            int torso=0,head=0,headOutside=0,leftArm=0,rightArm=0,leftLeg=0,rightLeg=0,legGap=0;
            foreach(Vector3 point in points)
            {
                Vector3 delta=point-projected.Center;
                double x=2.0*delta.Dot(lateral)/projected.Size.X;
                double y=(double)delta.Dot(up)/projected.Size.Y+.5;
                if(y>.48&&y<.78&&Math.Abs(x)<.16)torso++;
                if(y>.84&&Math.Abs(x)<.18)head++;
                if(y>.84&&Math.Abs(x)>.30)headOutside++;
                if(y>.52&&y<.83&&x<-.24)leftArm++;
                if(y>.52&&y<.83&&x>.24)rightArm++;
                if(y>.05&&y<.42&&x<-.04&&x>-.30)leftLeg++;
                if(y>.05&&y<.42&&x>.04&&x<.30)rightLeg++;
                if(y>.05&&y<.35&&Math.Abs(x)<.035)legGap++;
            }
            // Positive samples alone also occur on a box or a thick slab.
            // Require a narrower head and evidence of separated lower limbs.
            if(!Balanced(leftArm,rightArm)||!Balanced(leftLeg,rightLeg)||torso<minimum||head<minimum||
               headOutside>head*2||legGap>Math.Min(leftLeg,rightLeg)*.85)continue;
            double score=(torso*3.0+head*4.0+(leftArm+rightArm)+(leftLeg+rightLeg)*1.5-headOutside*2.0-legGap*2.0)/points.Length;
            if(score>best.Score)best=new RigHumanoidFrame(up,lateral,depth,projected.Center,projected.Size.Y,
                projected.Size.X,projected.Size.Z,score,true);
        }
        return best;
    }
    internal static RigPrincipalAxes PrincipalAxes(Vector3[] points,Aabb fallback)
    {
        Vector3 center=fallback.GetCenter();
        Vector3[] samples=points.Where(point=>point.IsFinite()).ToArray();
        if(samples.Length<3)
        {
            samples=new Vector3[8];
            for(int index=0;index<8;index++)samples[index]=fallback.Position+new Vector3(
                (index&1)!=0?fallback.Size.X:0,(index&2)!=0?fallback.Size.Y:0,(index&4)!=0?fallback.Size.Z:0);
        }
        // Principal axes must be computed around the sample centroid. Using
        // the bounding-box center biases the covariance toward whichever side
        // has more surface samples, especially for asymmetrical characters.
        var mean=new double[3];
        foreach(Vector3 point in samples)
            for(int axis=0;axis<3;axis++)mean[axis]+=point[axis];
        for(int axis=0;axis<3;axis++)mean[axis]/=samples.Length;
        var covariance=new double[3,3];
        foreach(Vector3 point in samples)
        {
            for(int row=0;row<3;row++)for(int column=row;column<3;column++)
                covariance[row,column]+=((double)point[row]-mean[row])*((double)point[column]-mean[column]);
        }
        for(int row=0;row<3;row++)for(int column=0;column<row;column++)covariance[row,column]=covariance[column,row];
        var eigenvectors=new double[3,3];for(int index=0;index<3;index++)eigenvectors[index,index]=1;
        for(int iteration=0;iteration<32;iteration++)
        {
            int p=0,q=1;
            if(Math.Abs(covariance[0,2])>Math.Abs(covariance[p,q])){p=0;q=2;}
            if(Math.Abs(covariance[1,2])>Math.Abs(covariance[p,q])){p=1;q=2;}
            double off=covariance[p,q];
            double scale=Math.Max(1e-300,Math.Max(Math.Abs(covariance[0,0]),Math.Max(Math.Abs(covariance[1,1]),Math.Abs(covariance[2,2]))));
            if(!double.IsFinite(off)||Math.Abs(off)<=scale*1e-13)break;
            double tau=(covariance[q,q]-covariance[p,p])/(2*off);
            double t=(tau>=0?1:-1)/(Math.Abs(tau)+Math.Sqrt(1+tau*tau));
            double cosine=1/Math.Sqrt(1+t*t),sine=t*cosine;
            double pp=covariance[p,p],qq=covariance[q,q];
            covariance[p,p]=pp-t*off;covariance[q,q]=qq+t*off;covariance[p,q]=covariance[q,p]=0;
            for(int axis=0;axis<3;axis++)
            {
                if(axis!=p&&axis!=q)
                {
                    double ap=covariance[axis,p],aq=covariance[axis,q];
                    covariance[axis,p]=covariance[p,axis]=cosine*ap-sine*aq;
                    covariance[axis,q]=covariance[q,axis]=sine*ap+cosine*aq;
                }
                double vp=eigenvectors[axis,p],vq=eigenvectors[axis,q];
                eigenvectors[axis,p]=cosine*vp-sine*vq;
                eigenvectors[axis,q]=sine*vp+cosine*vq;
            }
        }
        int[] order=Enumerable.Range(0,3).OrderByDescending(index=>covariance[index,index]).ToArray();
        Vector3 Axis(int column)
        {
            var value=new Vector3((float)eigenvectors[0,column],(float)eigenvectors[1,column],(float)eigenvectors[2,column]).Normalized();
            int dominant=Mathf.Abs(value.X)>=Mathf.Abs(value.Y)&&Mathf.Abs(value.X)>=Mathf.Abs(value.Z)?0:
                Mathf.Abs(value.Y)>=Mathf.Abs(value.Z)?1:2;
            if(value[dominant]<0)value=-value;
            return value;
        }
        Vector3 major=Axis(order[0]),middle=Axis(order[1]);
        // Keep a proper right-handed frame regardless of eigenvector sign.
        Vector3 minor=middle.Cross(major).Normalized();
        float Extent(Vector3 axis)
        {
            double minimum=double.PositiveInfinity,maximum=double.NegativeInfinity;
            foreach(Vector3 point in samples)
            {
                double projection=(point-center).Dot(axis);
                minimum=Math.Min(minimum,projection);maximum=Math.Max(maximum,projection);
            }
            // Principal extents are world-space lengths. A fixed minimum
            // enlarges small models and can place the entire quick rig well
            // outside its selected mesh.
            return float.IsFinite((float)(maximum-minimum))?Math.Max(float.Epsilon,(float)(maximum-minimum)):float.Epsilon;
        }
        return new RigPrincipalAxes(major,middle,minor,Extent(major),Extent(middle),Extent(minor));
    }
    internal void fit_rig_to_surface(Resource item, Vector3[] samples, Aabb target)
    {
        var bones = item.Get("bones").AsGodotArray();
        float size = Math.Max(target.Size.X, Math.Max(target.Size.Y, target.Size.Z));
        if (!float.IsFinite(size) || size <= 0 || samples.Length < 100) return;
        Vector3 Fit(Vector3 joint, Vector3 direction)
        {
            if (!joint.IsFinite() || !direction.IsFinite()) return joint;
            double length=RigMath.PointDistance(direction,Vector3.Zero);
            if(!double.IsFinite(length)||length<=size*1e-6||length>float.MaxValue)return joint;
            float boneLength = (float)length;
            direction /= boneLength;
            float slab = Math.Clamp(boneLength * .15f, size * .005f, size * .025f);
            float radius = Math.Clamp(boneLength * .8f, size * .015f, size * .12f);
            Vector3 sum = Vector3.Zero; float weight = 0; int nearby = 0;
            foreach (var point in samples)
            {
                var delta = point - joint; float along = delta.Dot(direction);
                if (Math.Abs(along) > slab) continue;
                var radial = delta - direction * along; double distance = RigMath.PointDistance(radial,Vector3.Zero);
                if (distance > radius) continue;
                float current = 1f - Math.Abs(along) / slab;
                sum += radial * current; weight += current; nearby++;
            }
            if (nearby < 6 || weight < .001f) return joint;
            var correction = sum / weight;
            float limit = Math.Min(size * .05f, boneLength * .3f);
            double correctionLength=RigMath.PointDistance(correction,Vector3.Zero);
            if (correctionLength > limit) correction *= (float)(limit/correctionLength);
            return joint + correction;
        }
        var initialWorld = _math.globals(bones, false);
        var fittedHeads = new Vector3[bones.Count];
        var fittedTails = new Vector3[bones.Count];
        var hasConnectedChild = new bool[bones.Count];
        for(int index=0;index<bones.Count;index++)
        {
            var bone=bones[index].AsGodotDictionary();
            int parent=bone["parent"].AsInt32();
            if((uint)parent<(uint)bones.Count&&bone.GetValueOrDefault("connected",false).AsBool())
                hasConnectedChild[parent]=true;
        }
        for (int index = 0; index < bones.Count; index++)
        {
            var bone = bones[index].AsGodotDictionary();
            var pose = initialWorld[index];
            var head = pose.Origin;
            var tail = _math.tail(bone, pose);
            fittedHeads[index] = Fit(head, tail - head);
            // A connected child owns the parent tail position. Free ends
            // (hands, feet, fins and tentacle tips) need their own fit.
            fittedTails[index] = hasConnectedChild[index]?tail:Fit(tail,tail-head);
        }
        // Compute every target from one consistent rest-pose snapshot. Applying
        // a parent correction changes descendant globals, but move_joint takes
        // absolute targets and keeps connected joints joined as we proceed.
        // Visit parents first even when an imported skeleton's array is not in
        // topological order.
        var order = new List<int>(bones.Count);
        var visitState = new byte[bones.Count];
        for (int start = 0; start < bones.Count; start++)
        {
            var chain = new List<int>();
            int current = start;
            while ((uint)current < (uint)bones.Count && visitState[current] == 0)
            {
                visitState[current] = 1;
                chain.Add(current);
                current = bones[current].AsGodotDictionary()["parent"].AsInt32();
            }
            // Reversing the ancestor walk places each parent before its child.
            // If an invalid cycle is encountered, each node is still emitted
            // once and the fitting operation remains bounded.
            for (int index = chain.Count - 1; index >= 0; index--)
            {
                int bone = chain[index];
                visitState[bone] = 2;
                order.Add(bone);
            }
        }
        foreach (int index in order)
        {
            if (!fittedHeads[index].IsFinite() || RigMath.PointDistance(fittedHeads[index],initialWorld[index].Origin)<=size*1e-7) continue;
            _math.move_joint(item, index, false, fittedHeads[index], true);
        }
        foreach(int index in order)
        {
            if(hasConnectedChild[index]||!fittedTails[index].IsFinite())continue;
            var oldTail=_math.tail(bones[index].AsGodotDictionary(),initialWorld[index]);
            if(RigMath.PointDistance(fittedTails[index],oldTail)>size*1e-7)
                _math.move_joint(item,index,true,fittedTails[index],true);
        }
    }
    // Conservative, geometry-based suggestion only. An ambiguous model still
    // offers the generic chain and hand-drawn tools in the quick-rig menu.
    public string suggest_template()
    {
        var selected = selected_meshes();
        if (selected.Count == 0) return "";
        var box = fit_bounds();
        if (!box.Position.IsFinite() || !box.Size.IsFinite() || box.Size.Y <= 0 ||
            box.Size.X <= 0 || box.Size.Z <= 0) return "";
        var points = sample_selected_geometry();
        Vector3 center = box.GetCenter();
        var principal=PrincipalAxes(points,box);
        int sampled=points.Length;
        if(sampled<100)return "";
        // Principal directions are unstable on nearly isotropic geometry
        // (cubes, spheres and dense round objects). Their arbitrarily rotated
        // bounding box can look like a head and limbs in a few sample bins.
        // The covariance spectrum, unlike its chosen axis directions, is
        // rotation-invariant; defer to the generic chain for these shapes.
        var axes=new[]{principal.Major,principal.Middle,principal.Minor};
        var sum=new double[3];var squares=new double[3];
        foreach(var point in points)
        {
            var delta=point-center;
            for(int axis=0;axis<3;axis++)
            {
                double value=(double)delta.X*axes[axis].X+(double)delta.Y*axes[axis].Y+(double)delta.Z*axes[axis].Z;
                sum[axis]+=value;squares[axis]+=value*value;
            }
        }
        var variances=Enumerable.Range(0,3).Select(axis=>Math.Max(0,squares[axis]/sampled-Math.Pow(sum[axis]/sampled,2))).ToArray();
        double spread=variances.Max();
        if(!double.IsFinite(spread)||spread<=0||variances.Min()>=spread*.68)return "";
        var humanoidFrame=DetectHumanoidFrame(points,principal,center);
        int body = 0, forwardHead = 0, rearHead = 0, arthropodBody = 0;
        int fishBody = 0, fishCore = 0, fishEnds = 0;
        int birdTorso = 0, birdLeftWing = 0, birdRightWing = 0, birdLegs = 0;
        var legs = new int[2, 2];
        var arthropodLegs = new int[7, 2];
        var snakeBodyBins = new int[8];
        bool quadrupedShape = principal.MajorExtent >= principal.MiddleExtent * 1.2f;
        if (sampled > 0)
        {
            // Revisit the bounded sample set and classify body regions around
            // the principal plane axes, including Z-up/X-up imports.
            foreach (var point in points)
            {
                Vector3 delta=point-center;
                double y=delta.Dot(principal.Middle)/Math.Max((double)float.Epsilon,principal.MiddleExtent)+.5;
                double along=delta.Dot(principal.Major)/Math.Max((double)float.Epsilon,(double)principal.MajorExtent*.5);
                double across=delta.Dot(principal.Minor)/Math.Max((double)float.Epsilon,(double)principal.MinorExtent*.5);
                double birdY=delta.Dot(principal.Minor)/Math.Max((double)float.Epsilon,principal.MinorExtent)+.5;
                double birdAlong=along;
                double birdAcross=delta.Dot(principal.Middle)/Math.Max((double)float.Epsilon,(double)principal.MiddleExtent*.5);
                if (y > .2f && y < .8f && Math.Abs(across) < .38f)
                {
                    int segment = Math.Clamp((int)((along + 1) * .5 * snakeBodyBins.Length), 0, snakeBodyBins.Length - 1);
                    snakeBodyBins[segment]++;
                }
                if (Math.Abs(along) < .62f && y > .22f && y < .78f && Math.Abs(across) < .48f) fishBody++;
                if (Math.Abs(along) < .42f && y > .30f && y < .70f && Math.Abs(across) < .30f) fishCore++;
                if (Math.Abs(along) > .72f && y > .28f && y < .72f) fishEnds++;
                if (Math.Abs(birdAlong) < .24f && birdY > .32f && birdY < .82f && Math.Abs(birdAcross) < .62f) birdTorso++;
                if (birdAlong < -.28f && birdAlong > -.92f && birdY > .32f && birdY < .86f && Math.Abs(birdAcross) < .58f) birdLeftWing++;
                if (birdAlong > .28f && birdAlong < .92f && birdY > .32f && birdY < .86f && Math.Abs(birdAcross) < .58f) birdRightWing++;
                if (birdY < .38f && Math.Abs(birdAlong) < .26f && Math.Abs(birdAcross) < .62f) birdLegs++;
                if (Math.Abs(along) < .38f && y > .38f && y < .78f && Math.Abs(across) < .45f) body++;
                if (along < -.38f && y > .48f) forwardHead++;
                if (along > .38f && y > .48f) rearHead++;
                if (y < .43f && Math.Abs(along) > .18f && Math.Abs(across) > .10f)
                    legs[along < 0 ? 0 : 1, across < 0 ? 0 : 1]++;
                if (y > .34f && y < .78f && Math.Abs(along) < .24f && Math.Abs(across) < .22f) arthropodBody++;
                if (y > .10f && y < .68f && Math.Abs(along) < .48f && Math.Abs(across) > .20f)
                {
                    int longitudinal = Math.Clamp((int)((along + .5f) * arthropodLegs.GetLength(0)), 0, arthropodLegs.GetLength(0) - 1);
                    arthropodLegs[longitudinal, across < 0 ? 0 : 1]++;
                }
            }
        }
        if (sampled < 100) return "";
        if (humanoidFrame.Valid)
            return "Humanoid";
        if(DetectQuadrupedFrame(points,principal,center).Valid)
            return "Quadruped";
        int quadrupedMinimum = Math.Max(3, sampled / 350);
        int birdMinimum = Math.Max(3, sampled / 600);
        bool birdSpan = principal.MajorExtent >= Math.Max(principal.MiddleExtent * 1.35f, principal.MinorExtent * .95f);
        bool balancedWings = Math.Min(birdLeftWing, birdRightWing) >= birdMinimum &&
            Math.Max(birdLeftWing, birdRightWing) <= 4 * Math.Min(birdLeftWing, birdRightWing);
        if (birdSpan && birdTorso >= birdMinimum * 2 && balancedWings && birdLegs >= birdMinimum)
            return "Bird";
        int arthropodMinimum = Math.Max(3, sampled / 500);
        int pairedLegSections = 0;
        bool balancedArthropod = true;
        for (int section = 0; section < arthropodLegs.GetLength(0); section++)
        {
            int left = arthropodLegs[section, 0], right = arthropodLegs[section, 1];
            if (Math.Min(left, right) < arthropodMinimum) continue;
            pairedLegSections++;
            balancedArthropod &= Math.Max(left, right) <= 5 * Math.Min(left, right);
        }
        if (quadrupedShape && pairedLegSections >= 4 && arthropodBody >= arthropodMinimum * 2 && balancedArthropod)
            return "Spider";
        if (quadrupedShape && pairedLegSections >= 3 && arthropodBody >= arthropodMinimum * 2 && balancedArthropod)
            return "Insect";
        // Recommend the existing fish rig only for a clearly elongated,
        // horizontally oriented body with a dense central mass and geometry
        // reaching both ends. This deliberately avoids guessing for short,
        // upright, or sparsely sampled meshes.
        bool fishShape = principal.MajorExtent >= Math.Max(principal.MiddleExtent, principal.MinorExtent) * 1.6f;
        if (fishShape && fishBody >= quadrupedMinimum * 2 && fishCore >= quadrupedMinimum &&
            fishEnds >= quadrupedMinimum * 2)
            return "Fish";
        int snakeMinimum = Math.Max(2, sampled / 2000);
        int coveredSnakeSegments = snakeBodyBins.Count(count => count >= snakeMinimum);
        bool evenSnakeCoverage = snakeBodyBins.Where(count => count >= snakeMinimum).DefaultIfEmpty(0).Max() <=
            snakeBodyBins.Where(count => count >= snakeMinimum).DefaultIfEmpty(0).Min() * 12;
        bool snakeShape = principal.MajorExtent >= Math.Max(principal.MiddleExtent, principal.MinorExtent) * 1.8f;
        if (snakeShape && coveredSnakeSegments >= 6 && evenSnakeCoverage)
            return "Snake";
        bool balancedLegs = true;
        int smallest = int.MaxValue, largest = 0;
        for (int longitudinal = 0; longitudinal < 2; longitudinal++)
        for (int lateral = 0; lateral < 2; lateral++)
        {
            int count = legs[longitudinal, lateral];
            balancedLegs &= count >= quadrupedMinimum;
            smallest = Math.Min(smallest, count);
            largest = Math.Max(largest, count);
        }
        return quadrupedShape && body >= quadrupedMinimum &&
            Math.Max(forwardHead, rearHead) >= quadrupedMinimum && balancedLegs &&
            largest <= 4 * Math.Max(1, smallest) ? "Quadruped" : "";
    }
    public Resource create(string kind, int count)
    {
        if (kind is "Humanoid" or "Simple humanoid" or "Humanoid with fingers and toes" or "Quadruped" or "Bird" or "Insect" or "Spider" or "Fish" or "Snake")
            return create_suggested_template(count, kind);
        var target = fit_bounds();
        var samples=sample_selected_geometry(30000);
        var templateBounds=target;
        Basis orientation=Basis.Identity;
        if(kind=="Flexible chain"&&samples.Length>=3)
        {
            var principal=PrincipalAxes(samples,target);
            int axis=(int)target.Size.MaxAxisIndex();
            Vector3 from=Vector3.Zero;from[axis]=1;
            var size=target.Size;size[axis]=principal.MajorExtent;
            templateBounds=new Aabb(target.GetCenter()-size*.5f,size);
            orientation=new Basis(new Quaternion(from,principal.Major));
        }
        var item = new RigTemplates().create(kind, templateBounds, count);
        if(orientation!=Basis.Identity)
        {
            var bones=item.Get("bones").AsGodotArray();
            var original=_math.globals(bones,false);
            var oriented=new Transform3D[original.Count];
            for(int i=0;i<oriented.Length;i++)
                oriented[i]=new Transform3D(orientation*original[i].Basis,
                    target.GetCenter()+orientation*(original[i].Origin-target.GetCenter()));
            for(int i=0;i<oriented.Length;i++)
            {
                var bone=bones[i].AsGodotDictionary();int parent=bone["parent"].AsInt32();
                _math.set_rest(bone,parent>=0&&parent<oriented.Length?oriented[parent].AffineInverse()*oriented[i]:oriented[i],false);
            }
        }
        if(kind=="Flexible chain")
        {
            var bones=item.Get("bones").AsGodotArray();
            var poses=_math.globals(bones,false);
            if(bones.Count>0&&poses.Count==bones.Count)
            {
                var joints=new Vector3[bones.Count+1];
                for(int i=0;i<bones.Count;i++)joints[i]=poses[i].Origin;
                joints[^1]=_math.tail(bones[bones.Count-1].AsGodotDictionary(),poses[poses.Count-1]);
                var centers=RigFlexibleChainFitting.Centers(samples,joints[^1]-joints[0],joints);
                if(centers!=null)
                {
                    for(int i=0;i<bones.Count;i++)_math.move_joint(item,i,false,centers[i],true);
                    _math.move_joint(item,bones.Count-1,true,centers[^1],true);
                }
            }
        }
        fit_rig_to_surface(item, samples, target);
        if (!Action("Create " + kind + " rig", () => Document.Get("components").AsGodotArray().Add(item))) return null!;
        rig_id = Text(item, "id"); select_only(0); enabled = true; mode = "Edit"; message = "Approximate surface fit created. Inspect and adjust the joints before binding."; return item;
    }
    internal Resource create_suggested_humanoid(int count, string kind = "Humanoid") => create_suggested_template(count, kind);
    internal Resource create_suggested_template(int count, string kind = "Humanoid")
    {
        var box = fit_bounds();
        var geometrySamples=sample_selected_geometry(30000);
        bool alignHumanoid = kind is "Humanoid" or "Simple humanoid" or "Humanoid with fingers and toes";
        bool alignAnimal = kind is "Quadruped" or "Bird" or "Insect" or "Spider" or "Fish" or "Snake";
        var templateBox = box;
        var principal=PrincipalAxes(geometrySamples,box);
        var detectedHumanoid=DetectHumanoidFrame(geometrySamples,principal,box.GetCenter());
        var quadruped=kind=="Quadruped"?DetectQuadrupedFrame(geometrySamples,principal,box.GetCenter()):default;
        Vector3 fitCenter=box.GetCenter();
        Vector3 rigRight=Vector3.Right,rigUp=Vector3.Up,rigBackward=Vector3.Back;
        bool orientRig=alignHumanoid||alignAnimal;
        if (alignHumanoid)
        {
            rigRight=detectedHumanoid.Valid?detectedHumanoid.Lateral:principal.Middle;
            rigUp=detectedHumanoid.Valid?detectedHumanoid.Up:principal.Major;
            rigBackward=rigRight.Cross(rigUp).Normalized();
            Vector3 canonicalSize=new(detectedHumanoid.Valid?detectedHumanoid.LateralExtent:principal.MiddleExtent,
                detectedHumanoid.Valid?detectedHumanoid.UpExtent:principal.MajorExtent,
                detectedHumanoid.Valid?detectedHumanoid.DepthExtent:principal.MinorExtent);
            if(detectedHumanoid.Valid)fitCenter=detectedHumanoid.Center;
            templateBox = new Aabb(fitCenter - canonicalSize * .5f, canonicalSize);
        }
        if (quadruped.Valid)
        {
            fitCenter=quadruped.Center;
            rigRight=quadruped.Right;rigUp=quadruped.Up;rigBackward=-quadruped.Forward;
            templateBox=new Aabb(fitCenter-quadruped.Size*.5f,quadruped.Size);
        }
        else if (alignAnimal)
        {
            Vector3 center=box.GetCenter();
            float canonicalWidth,canonicalLength;
            if(kind=="Bird")
            {
                canonicalWidth=principal.MajorExtent;canonicalLength=principal.MiddleExtent;
                rigUp=principal.Minor;rigRight=principal.Major;
                rigBackward=rigRight.Cross(rigUp).Normalized();
            }
            else
            {
                canonicalWidth=principal.MinorExtent;canonicalLength=principal.MajorExtent;
                rigUp=principal.Middle;rigRight=principal.Major.Cross(rigUp).Normalized();
                rigBackward=-principal.Major;
            }
            Vector3 canonicalSize=new(canonicalWidth,kind=="Bird"?principal.MinorExtent:principal.MiddleExtent,canonicalLength);
            templateBox=new Aabb(center-canonicalSize*.5f,canonicalSize);
        }
        var item = new RigTemplates().create(kind, templateBox, count);
        if (orientRig)
        {
            var orientation = new Basis(rigRight,rigUp,rigBackward);
            var templateBones = item.Get("bones").AsGodotArray();
            var before = _math.globals(templateBones, false);
            var after = new Transform3D[templateBones.Count];
            for (int index = 0; index < templateBones.Count; index++)
            {
                var pose = before[index];
                after[index] = new Transform3D(orientation * pose.Basis,
                    fitCenter + orientation * (pose.Origin - fitCenter));
            }
            for (int index = 0; index < templateBones.Count; index++)
            {
                var bone = templateBones[index].AsGodotDictionary();
                int parent = bone["parent"].AsInt32();
                _math.set_rest(bone, parent >= 0 && parent < after.Length
                    ? after[parent].AffineInverse() * after[index] : after[index], false);
            }
        }
        fit_rig_to_surface(item, geometrySamples, box);
        if (!Action("Create fitted " + kind + " rig", () => Document.Get("components").AsGodotArray().Add(item))) return null!;
        rig_id = Text(item, "id"); select_only(0); enabled = true; mode = "Edit";
        message = kind is "Insect" or "Spider"
            ? "Approximate multi-legged surface fit. Inspect and adjust the joints before binding."
            : kind == "Quadruped"
            ? "Approximate four-legged surface fit. Inspect and adjust the joints before binding."
            : kind == "Bird"
            ? "Approximate bird rig aligned to the detected body and wingspan. Inspect and adjust the joints before binding."
            : kind == "Snake"
            ? "Approximate flexible-body chain aligned to the selected mesh. Inspect and adjust the joints before binding."
            : "Approximate surface fit. Inspect and adjust the joints before binding.";
        return item;
    }
    public Resource empty_rig()
    {
        var item = new KiwiModelComponent(); item.Set("id", Guid.NewGuid().ToString("N")); item.Set("title", "Armature"); item.Set("is_skeleton", true);
        if (!Action("Create armature", () => Document.Get("components").AsGodotArray().Add(item))) return null!; rig_id = Text(item, "id"); enabled = true; mode = "Draw"; return item;
    }
    public string bind(string method, int influences)
    {
        var armature = rig(); var prepared = _importer.prepare_bind(Document, armature, new GArray(meshes().Select(value => Variant.From(value))), selected_bone, method, influences);
        return prepared["message"].AsString().Length > 0 ? prepared["message"].AsString() : install_bindings(Text(armature!, "id"), prepared["bindings"].AsGodotDictionary());
    }
    public string install_bindings(string id, Settings bindings)
    {
        var armature = Component(id); if (armature == null) return "Armature no longer exists.";
        string error = _bindings.prepare_install(Document, armature, bindings); if (error.Length > 0) return error;
        if (!Action("Bind meshes to armature", () => _bindings.install_bindings(Document, armature, bindings))) return message;
        message = "Bound " + bindings.Count + " mesh(es). Pose the bones to test deformation."; return "";
    }
    public bool can_edit_rig()
    {
        var armature=rig();if(armature==null)return false;
        if(Document.Call("editable_component",armature).AsBool())return true;
        message="Make the armature and its parents visible and unlocked before editing it.";return false;
    }
    public bool can_edit_rest()
    {
        var armature = rig(); if (armature == null) return true;
        if(!can_edit_rig())return false;
        foreach (Variant value in Document.Get("components").AsGodotArray())
        {
            var item = value.As<Resource>();
            if (Text(item, "skeleton_id") == Text(armature, "id") && item.Get("skin_mesh").As<Mesh>() != null && item.Get("binding").As<Resource>() == null)
            { message = "Adopt imported weights in Weight mode before editing this rig's rest structure, or explicitly rebind its meshes. Original custom binds are preserved."; return false; }
        }
        return true;
    }
    public void add(Vector3 head, Vector3 tail, int parent)
    {
        double length=RigMath.PointDistance(head,tail);
        if(!head.IsFinite()||!tail.IsFinite()||!double.IsFinite(length))
        {message="Choose finite positions for both ends of the bone.";return;}
        if (!can_edit_rest()) return; var armature = rig() ?? empty_rig(); if (armature == null) return;
        bool mirror = symmetry && (uint)symmetry_axis < 3 && double.IsFinite(symmetry_offset) &&
            !RigMath.OnMirrorPlane(head,tail,symmetry_axis,symmetry_offset);
        string title = mirror ? ((head[symmetry_axis] + tail[symmetry_axis]) * .5 >= symmetry_offset ? "Bone_L" : "Bone_R") : "Bone";
        Action("Draw bone", () => { int added=_math.add_bone(armature, head, tail, parent, title); if(added<0){message="The parent bone has an invalid transform.";return;} select_only(added); if (mirror) mirror_chain(armature, new[] { selected_bone }, true); _bindings.refresh_bindings(Document, armature, true, new Settings()); });
    }
    public void move_joint(int index, bool end, Vector3 point)
    {
        if(!point.IsFinite()){message="Choose a finite position for the joint.";return;}
        if (!can_edit_rest()) return; var armature = rig(); if (armature == null) return;
        _edits.move_joint(armature, index, end, point, connected, symmetry, symmetry_axis, symmetry_offset); _bindings.refresh_bindings(Document, armature, false, new Settings()); Owner.EmitSignal("changed");
    }
    public void set_roll(int index, double radians)
    {
        if (!can_edit_rest() || rig() is not Resource armature) return;
        if (!_math.SetRoll(armature, index, radians))
        {
            message = "The bone's rest axes could not be changed; check its joint and parent transforms.";
            return;
        }
        _bindings.refresh_bindings(Document, armature, false, new Settings());
        Owner.EmitSignal("changed");
    }
    public void reset_pose(bool all)
    {
        var armature = rig(); if (armature == null) return;
        if(!Document.Call("editable_component",armature).AsBool()){message="Make the armature and its parents visible and unlocked before posing it.";return;}
        int[] selection=selected_bones;
        Action("Reset rig pose", () =>
        {
            if(all)_edits.reset_pose(armature,selected_bone,true);
            else _edits.ResetSelectedPose(armature,selection);
        });
    }
    public void mirror_pose()
    {
        var armature = rig();
        if (armature == null)
            return;
        if(!Document.Call("editable_component",armature).AsBool()){message="Make the armature and its parents visible and unlocked before posing it.";return;}
        Action("Mirror rig pose", () => message = _edits.MirrorPose(armature, symmetry_axis, symmetry_offset)
            ? "Mirrored the pose across the rig’s symmetry plane."
            : "No pose was mirrored. Check the bone pairs and ensure the armature has valid, nonzero transforms.");
    }
    public void pose(string channel, Vector3 value)
    {
        if(channel is not ("position" or "rotation" or "scale")||!value.IsFinite())return;
        if(channel=="scale")for(int axis=0;axis<3;axis++)
            if(Mathf.Abs(value[axis])<.001f)value[axis]=value[axis]<0?-.001f:.001f;
        var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return;
        if(!Document.Call("editable_component",armature).AsBool()){message="Make the armature and its parents visible and unlocked before posing it.";return;}
        Action("Pose bone", () =>
        {
            var bone = armature.Get("bones").AsGodotArray()[selected_bone].AsGodotDictionary();
            bone[channel] = channel == "rotation" ? RigJointLimits.Clamp(bone, value) : value;
        });
    }
    public void set_rotation_limits_enabled(bool enabled)
    {
        var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return;
        if(!can_edit_rig())return;
        Action(enabled ? "Enable bone rotation limits" : "Disable bone rotation limits", () =>
            armature.Get("bones").AsGodotArray()[selected_bone].AsGodotDictionary()["rotation_limits_enabled"] = enabled);
    }
    public void set_rotation_limits(string bound, Vector3 value)
    {
        if (bound is not ("rotation_limits_min" or "rotation_limits_max")) return;
        var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0 || !value.IsFinite()) return;
        if(!can_edit_rig())return;
        value = new Vector3(Mathf.Clamp(value.X, -360, 360), Mathf.Clamp(value.Y, -360, 360), Mathf.Clamp(value.Z, -360, 360));
        Action("Set bone rotation limits", () => armature.Get("bones").AsGodotArray()[selected_bone].AsGodotDictionary()[bound] = value);
    }
    public void set_driver_property(string property, Variant value)
    {
        if (property is not ("driver_enabled" or "driver_source" or "driver_input_axis" or "driver_output_axis" or "driver_output_mode" or
            "driver_input_min" or "driver_input_max" or "driver_output_min" or "driver_output_max")) return;
        var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return;
        if(!can_edit_rig())return;
        if(property=="driver_enabled"&&value.VariantType!=Variant.Type.Bool)return;
        if(property is "driver_input_axis" or "driver_output_axis")
        {if(value.VariantType!=Variant.Type.Int||value.AsInt32()<0||value.AsInt32()>2)return;}
        if(property=="driver_source")
        {if(value.VariantType!=Variant.Type.Int||value.AsInt32()<0||value.AsInt32()>=armature.Get("bones").AsGodotArray().Count||value.AsInt32()==selected_bone)return;}
        if(property=="driver_output_mode"&&(value.VariantType!=Variant.Type.String||value.AsString() is not ("Rotation" or "Translation")))return;
        if(property is "driver_input_min" or "driver_input_max" or "driver_output_min" or "driver_output_max")
        {if(value.VariantType is not (Variant.Type.Int or Variant.Type.Float)||!double.IsFinite(value.AsDouble()))return;}
        var bone = armature.Get("bones").AsGodotArray()[selected_bone].AsGodotDictionary();
        if(property is "driver_enabled" or "driver_source")
        {
            var bones=armature.Get("bones").AsGodotArray();
            bool enabled=property=="driver_enabled"?value.AsBool():bone.GetValueOrDefault("driver_enabled",false).AsBool();
            if(enabled)
            {
                int source=property=="driver_source"?value.AsInt32():bone.GetValueOrDefault("driver_source",-1).AsInt32();
                if(source<0)source=selected_bone>0?0:bones.Count>1?1:-1;
                if(source<0||source>=bones.Count||source==selected_bone)
                {message="Choose another bone to drive this bone.";return;}
                var visited=new HashSet<int>{selected_bone};
                while(source>=0&&source<bones.Count)
                {
                    if(!visited.Add(source)){message="This driver would create a dependency cycle.";return;}
                    var upstream=bones[source].AsGodotDictionary();
                    if(!upstream.GetValueOrDefault("driver_enabled",false).AsBool())break;
                    int next=upstream.GetValueOrDefault("driver_source",-1).AsInt32();
                    if(next<0)next=source>0?0:bones.Count>1?1:-1;
                    source=next;
                }
            }
        }
        Action("Configure mechanical bone driver", () =>
        {
            bone[property] = value;
            if (property == "driver_output_mode" && value.AsString() == "Translation" &&
                Mathf.IsEqualApprox(bone.GetValueOrDefault("driver_output_min", 0.0).AsSingle(), 0) &&
                Mathf.IsEqualApprox(bone.GetValueOrDefault("driver_output_max", 90.0).AsSingle(), 90))
                bone["driver_output_max"] = .25;
        });
    }
    internal int CopyPose(string sourceId, string targetId, bool rootMotion, bool scale, bool normalizeNames = false, bool jointMotion = false, int[]? targetBones = null, int manualTarget = -1, int manualSource = -1, bool manualBranch = false, float influence = 1f,IReadOnlyDictionary<int,int>? explicitMap=null)
    {
        if (sourceId == targetId || Component(sourceId) is not KiwiModelComponent { is_skeleton: true } source ||
            Component(targetId) is not KiwiModelComponent { is_skeleton: true } target ||
            !Document.Call("editable_component", target).AsBool()) return 0;
        if(explicitMap!=null&&(explicitMap.Any(pair=>pair.Key<0||pair.Key>=target.bones.Count||pair.Value<0||pair.Value>=source.bones.Count)||
            explicitMap.Keys.Distinct().Count()!=explicitMap.Count||explicitMap.Values.Distinct().Count()!=explicitMap.Count))
        {message="The retarget map contains invalid or duplicate bone assignments.";return 0;}
        if(!float.IsFinite(influence))return 0;influence=Mathf.Clamp(influence,0,1);if(influence<=0)return 0;
        var transferred = RigPoseTransfer.Build(source, target, rootMotion, scale, normalizeNames, jointMotion,manualTarget,manualSource,manualBranch,explicitMap);
        if(targetBones!=null){var chosen=targetBones.ToHashSet();transferred=transferred.Where(pose=>chosen.Contains(pose.Bone)).ToArray();}
        if (transferred.Length == 0) return 0;
        if (!Action("Copy rig pose", () =>
        {
            foreach (var pose in transferred)
            {
                var bone = target.bones[pose.Bone];
                var rotation=bone["rotation"].AsVector3();var position=bone["position"].AsVector3();var boneScale=bone["scale"].AsVector3();
                if(influence<1 && rotation.IsFinite() && position.IsFinite() && boneScale.IsFinite())
                {
                    var from=Quaternion.FromEuler(rotation*(Mathf.Pi/180));
                    var to=Quaternion.FromEuler(pose.Rotation*(Mathf.Pi/180));
                    bone["rotation"]=RigJointLimits.Clamp(bone, from.Slerp(to,influence).Normalized().GetEuler()*(180/Mathf.Pi));
                    bone["position"]=position.Lerp(pose.Position,influence);
                    bone["scale"]=boneScale.Lerp(pose.Scale,influence);
                }
                else {bone["rotation"] = RigJointLimits.Clamp(bone, pose.Rotation);bone["position"] = pose.Position;bone["scale"] = pose.Scale;}
            }
        })) return 0;
        return transferred.Length;
    }
    public void rename(string title)
    {
        var armature = rig(); title = title.Trim(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0 || title.Length == 0) return;
        if(!can_edit_rig())return;
        if (title.Contains(':') || title.Contains('/')) { message = "Bone names cannot contain ':' or '/'."; return; }
        var bones = armature.Get("bones").AsGodotArray();
        for (int i = 0; i < bones.Count; i++) if (i != selected_bone && bones[i].AsGodotDictionary()["name"].AsString() == title) { message = "Bone names must be unique."; return; }
        Action("Rename bone", () => bones[selected_bone].AsGodotDictionary()["name"] = title);
    }
    public void set_bone_semantic_role(string role)
    {
        var armature = rig();
        var bones = armature?.Get("bones").AsGodotArray();
        if (bones == null || (uint)selected_bone >= (uint)bones.Count) return;
        if(!can_edit_rig())return;
        role = role.Trim();
        if (role.Length > 64) role = role[..64];
        var bone = bones[selected_bone].AsGodotDictionary();
        if (role.Length > 0 && Enumerable.Range(0, bones.Count).Any(index => index != selected_bone &&
            string.Equals(bones[index].AsGodotDictionary().GetValueOrDefault("semantic_role", "").AsString().Trim(),
                role, StringComparison.OrdinalIgnoreCase)))
        {
            message = "Semantic roles must be unique within a rig.";
            return;
        }
        if (bone.GetValueOrDefault("semantic_role", "").AsString() == role) return;
        Action("Set bone semantic role", () => bone["semantic_role"] = role);
    }
    public void parent(int parent, bool connect)
    {
        if (!can_edit_rest()) return; var armature = rig(); if (armature == null) return;
        if (selected_bone >= armature.Get("bones").AsGodotArray().Count || parent < -1 || parent >= armature.Get("bones").AsGodotArray().Count || _math.descendants(armature, selected_bone).Contains(parent)) { message = "A bone cannot be parented to itself or its descendants."; return; }
        Action("Parent bone", () =>
        {
            if (!_math.parent_bone(armature, selected_bone, parent, connect))
            {
                message = "Cannot reparent this bone. Check the new parent and its scale.";
                return;
            }
            _bindings.refresh_bindings(Document, armature, false, new Settings());
        });
    }
    public void disconnect_joint()
    {
        if (!can_edit_rest()) return;
        var armature = rig();
        if (armature == null) return;
        var bones = armature.Get("bones").AsGodotArray();
        int index = selected_bone;
        if ((uint)index >= (uint)bones.Count) return;
        var bone = bones[index].AsGodotDictionary();
        if (!bone.GetValueOrDefault("connected", false).AsBool()) return;
        Action("Disconnect joint", () => bone["connected"] = false);
    }
    public void delete_bone()
    {
        if (!can_edit_rest()) return; var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return;
        if (armature.Get("bones").AsGodotArray().Count == 1) foreach (Variant value in Document.Get("components").AsGodotArray())
            if (Text(value.As<Resource>(), "skeleton_id") == Text(armature, "id")) { message = "Detach the meshes before deleting the last bone."; return; }
        int removed = selected_bone;
        var bones=armature.Get("bones").AsGodotArray();
        if((uint)removed>=(uint)bones.Count)return;
        if(!_edits.CanDeleteBone(armature,removed))
        {message="Cannot delete this bone without changing the current rig pose. Reset or adjust scaled poses or drivers first.";return;}
        string removedId=bones[removed].AsGodotDictionary()["id"].AsString();
        bool hasAttachment=Document.Get("components").AsGodotArray().Any(value=>
        {
            var item=value.As<Resource>();var binding=item.Get("binding").As<Resource>();
            return Text(item,"skeleton_id")==Text(armature,"id")&&binding!=null&&binding.Get("rigid_bone_id").AsString()==removedId;
        });
        if(hasAttachment)
        {
            using var math=new RigMath();var rest=math.globals(bones,false);var posed=math.globals(bones,true);
            if(rest.Count!=bones.Count||posed.Count!=bones.Count||rest.Any(value=>!RigBindingGeometry.ValidTransform(value))||posed.Any(value=>!RigBindingGeometry.ValidTransform(value)))
            {message="Fix invalid bone transforms before deleting a bone with a rigid attachment.";return;}
        }
        if (!Action("Delete bone", () => { var fallback = _edits.delete_bone(Document, armature, removed); _bindings.refresh_bindings(Document, armature, true, fallback); })) return;
        select_only(Math.Clamp(removed, 0, Math.Max(0, armature.Get("bones").AsGodotArray().Count - 1)));
    }
    public void insert_joint()
    {
        if (!can_edit_rest()) return; var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return; int old = selected_bone;
        if(!_edits.CanInsertJoint(armature,old))
        {message="Cannot insert a joint without changing the current rig pose. Reset or adjust scaled poses or drivers first.";return;}
        Action("Insert bone joint", () => { int inserted=_edits.insert_joint(armature, old); select_only(inserted); _bindings.refresh_bindings(Document, armature, true, new Settings()); });
    }
    public void duplicate_chain(bool mirror)
    {
        if (!can_edit_rest()) return; var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return; int[] chosen = _math.descendants(armature, selected_bone);
        if(chosen.Length==0){message="Select a bone before duplicating its chain.";return;}
        Action(mirror ? "Mirror bones" : "Duplicate bone chain", () =>
        {
            int before = armature.Get("bones").AsGodotArray().Count;
            mirror_chain(armature, chosen, mirror);
            if (armature.Get("bones").AsGodotArray().Count == before)
            {
                message = "Could not duplicate the chain. Check the bones and mirrored parent's rest transforms.";
                return;
            }
            _bindings.refresh_bindings(Document, armature, true, new Settings());
        });
    }
    public void mirror_chain(Resource armature, int[] chosen, bool reflect) => _math.duplicate_chain(armature, chosen, reflect, symmetry_axis, symmetry_offset);
    public Resource preset() { var result = new RigPreset(); _math.capture_preset(result, rig()); return result; }
    public bool load_preset(Resource? value, bool fit)
    {
        if (value == null || value is not RigPreset && value.GetScript().As<Script>()?.ResourcePath != "res://Workspaces/ModelWorkspace/rig/rig_preset.gd" || _math.validate(value.Get("bones").AsGodotArray()).Length > 0) return false;
        bool fitToSelection = fit && selected_meshes().Count > 0;
        var target = fitToSelection ? fit_bounds() : new Aabb();
        var armature = _math.create_preset_armature(value, fitToSelection, target);
        if (fitToSelection) fit_rig_to_surface(armature, sample_selected_geometry(30000), target);
        if (!Action("Load rig preset", () => Document.Get("components").AsGodotArray().Add(armature))) return false; rig_id = Text(armature, "id"); enabled = true; mode = "Edit"; return true;
    }
    public string adopt_imported()
    { var armature = rig(); if (armature == null) return "Select an armature."; var prepared = _importer.prepare_import(Document, armature, new GArray(meshes().Select(value => Variant.From(value)))); return prepared["message"].AsString().Length > 0 ? prepared["message"].AsString() : install_bindings(Text(armature, "id"), prepared["bindings"].AsGodotDictionary()); }
    public string cleanup(string kind)
        => Cleanup(kind, null);

    internal string Cleanup(string kind, Settings? region, double minimumWeight = 0, int maximumInfluences = 8)
    {
        if(Owner.Get("_gesture").AsGodotDictionary().Count>0||Owner.Call("_pending_source_valid").AsBool())
            return "Finish the current edit before changing weights.";
        var armature = rig(); if (armature == null) return "Select an armature first.";
        if (region?.Count == 0) return "Select vertices or faces to repair first.";
        if(region!=null)RigPaintGeometry.ExpandSplitRegion(Document,region);
        if ((kind == "Mirror weights" || kind == "Clear influence") &&
            (selected_bone < 0 || selected_bone >= armature.Get("bones").AsGodotArray().Count))
            return "Select a bone first.";
        using var targets = new GArray(meshes().Select(value => Variant.From(value)));
        using var sources = kind == "Mirror weights" ? Document.Get("components").AsGodotArray() : null;
        using var weighting = new RigWeighting();
        var prepared = weighting.PrepareCleanup(armature, targets, selected_bone, symmetry_axis, symmetry_offset,
            kind, region, minimumWeight, maximumInfluences, sources);
        var before = prepared["before"].AsGodotDictionary(); var after = prepared["after"].AsGodotDictionary();
        int skipped = prepared.GetValueOrDefault("skipped", 0).AsInt32();
        int lockedLimitSkipped = prepared.GetValueOrDefault("locked_limit_skipped", 0).AsInt32();
        string skippedSummary = string.Join(" ", new[]
        {
            lockedLimitSkipped > 0
                ? $"{lockedLimitSkipped} vertex/vertices exceeded the limit because they contain more locked influences than the requested maximum. Unlock influences or raise the maximum."
                : "",
            skipped > lockedLimitSkipped
                ? $"{skipped - lockedLimitSkipped} invalid or unrepairable item(s) were skipped; validate weights or rebind."
                : ""
        }.Where(part => part.Length > 0));
        if (after.Count == 0) return skipped > 0
            ? "No weights changed. " + skippedSummary
            : "No weights needed changing.";
        var weak = GodotObject.WeakRef(Owner) ?? throw new InvalidOperationException("The model session is no longer available."); var handler = _bindings;
        handler.apply_weight_patch(Owner, after);
        var undo = Callable.From(() => handler.apply_weight_patch(weak, before)); var redo = Callable.From(() => handler.apply_weight_patch(weak, after));
        Owner.Call("custom_action", kind, undo, redo, before.Count * 16L);
        return skipped > 0 ? $"Updated {after.Count} vertices. {skippedSummary}" : "";
    }
    public void fill_region(Settings region, double amount)
    {
        if(Owner.Get("_gesture").AsGodotDictionary().Count>0||Owner.Call("_pending_source_valid").AsBool())
        {message="Finish the current edit before changing weights.";return;}
        var armature = rig(); if (armature == null || armature.Get("bones").AsGodotArray().Count == 0) return;
        if (region.Count == 0) { message = "Select vertices or faces before assigning weights."; return; }
        RigPaintGeometry.ExpandSplitRegion(Document,region);
        var prepared = new RigWeighting().prepare_region(Document,armature,selected_bone,region,amount);
        var before = prepared["before"].AsGodotDictionary(); var after = prepared["after"].AsGodotDictionary();
        if (after.Count == 0) { message = "No editable selected weights changed. Check the selected bone, locks, and vertex weights."; return; }
        var weak = GodotObject.WeakRef(Owner) ?? throw new InvalidOperationException("The model session is no longer available."); var handler = _bindings;
        handler.apply_weight_patch(Owner,after);
        Owner.Call("custom_action","Assign selected vertex weights",Callable.From(()=>handler.apply_weight_patch(weak,before)),Callable.From(()=>handler.apply_weight_patch(weak,after)),before.Count * 16L);
    }

    internal string MatchSelectedSeamWeights(Settings region)
    {
        if(Owner.Get("_gesture").AsGodotDictionary().Count>0||Owner.Call("_pending_source_valid").AsBool())
            return "Finish the current edit before changing weights.";
        var armature=rig();if(armature==null)return "Select an armature first.";
        if(region.Count==0)return "Select seam vertices before matching weights.";
        RigPaintGeometry.ExpandSplitRegion(Document,region);
        using var targets=new GArray(meshes().Select(value=>Variant.From(value)));
        using var weighting=new RigWeighting();using var prepared=weighting.PrepareSeamMatch(armature,targets,region);
        var before=prepared["before"].AsGodotDictionary();var after=prepared["after"].AsGodotDictionary();
        int skipped=prepared["skipped"].AsInt32(),groups=prepared["groups"].AsInt32();
        if(after.Count==0)return skipped>0?"No seam weights changed; some selected weights or locks could not be matched.":
            "No selected coincident vertices needed matching.";
        var weak=GodotObject.WeakRef(Owner)??throw new InvalidOperationException("The model session is no longer available.");
        var handler=_bindings;handler.apply_weight_patch(Owner,after);
        Owner.Call("custom_action","Match seam weights",Callable.From(()=>handler.apply_weight_patch(weak,before)),
            Callable.From(()=>handler.apply_weight_patch(weak,after)),before.Count*16L);
        return $"Matched {groups:N0} seam group(s)."+(skipped>0?$" Skipped {skipped:N0} invalid selections or lock-conflicting groups.":"");
    }
    public void detach()
    { var targets = meshes(); Action("Detach rig meshes", () => { foreach (var item in targets) { item.Set("binding", default(Variant)); item.Set("skin", default(Variant)); item.Set("skin_mesh", default(Variant)); item.Set("skeleton_id", ""); } }); }
}
