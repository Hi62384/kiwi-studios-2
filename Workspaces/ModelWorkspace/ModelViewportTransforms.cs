using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class ModelViewportTransforms : RefCounted
{
    private static bool OwnsMeshGesture(KiwiModelViewport viewport,RefCounted session)
    {
        var gesture=session.Get("_gesture").AsGodotDictionary();
        return viewport.MeshGestureToken.Length>0&&session.Get("document").AsGodotObject()==viewport.MeshGestureDocument&&
            gesture.TryGetValue("mesh_gesture_token",out var token)&&token.AsString()==viewport.MeshGestureToken;
    }
    // Bound the interactive geodesic cache so dense meshes cannot consume an
    // unpredictable amount of memory during a viewport transform.
    private const long ProportionalCacheBudgetBytes = 64L * 1024 * 1024;
    private const float SnapRadiusPixels = 12f;
    internal static float SurfaceSupport(IEnumerable<(Transform3D World,Aabb Bounds)> geometry,
        Vector3 pivot, Basis rotation, Vector3 normal)
    {
        float support=float.PositiveInfinity;
        foreach(var (world,bounds) in geometry)
        {
            if(!world.IsFinite()||!bounds.Position.IsFinite()||!bounds.Size.IsFinite())continue;
            for(int corner=0;corner<8;corner++)
                support=Mathf.Min(support,(rotation*(world*bounds.GetEndpoint(corner)-pivot)).Dot(normal));
        }
        return support;
    }
    internal static Aabb? SurfaceGeometryBounds(Resource part,Dictionary<string,Resource> lookup)
    {
        Resource? mesh=part.Get("mesh").As<Resource>();
        Resource? ownedEvaluation=null;
        ArrayMesh? ownedShape=null;
        try
        {
            if(part is KiwiModelComponent { binding:null,skin_mesh:null,mesh:{ } native,
                    geometry_source:ArrayMesh source } shaped && source.GetBlendShapeCount()>0 &&
               !ModelRetopologyFit.Active(shaped))
            {
                using var signature=new Godot.Collections.Array { native.vertices,native.faces,native.uv,native.materials,native.corner_colors };
                if(shaped.geometry_source_hash==GD.Hash(signature))
                {
                    bool modified=ModelSessionEdits.HasActiveModifiers(shaped);
                    if(modified)ownedShape=ModelBlendShapeDeformation.Evaluate(shaped);
                    ArrayMesh? displayed=modified?ownedShape:source;
                    float[] weights=displayed!=null?ModelViewportPicking.ShapeWeights(shaped,displayed):Array.Empty<float>();
                    if(displayed!=null&&TryBlendBounds(displayed,weights,out var bounds))return bounds;
                }
            }
            if(part is KiwiModelComponent { binding:null,skin_mesh:null } editable && mesh!=null &&
               (ModelSessionEdits.HasActiveModifiers(editable)||ModelRetopologyFit.Active(editable)))
            {
                // Use the gesture snapshot: the displayed cache may already
                // reflect movement earlier in this drag.
                using var modifiers=new ModelModifiers();
                ownedEvaluation=modifiers.EvaluateInDocument(part,lookup);
                mesh=ownedEvaluation;
            }
            if(mesh!=null)
            {
                var vertices=mesh.Get("vertices").AsVector3Array();
                if(vertices.Length>0){var bounds=new Aabb(vertices[0],Vector3.Zero);foreach(var vertex in vertices)bounds=bounds.Expand(vertex);return bounds;}
            }
            if(part.Get("geometry_source").As<Mesh>() is { } imported)return imported.GetAabb();
            if(part.Get("skin_mesh").As<Mesh>() is { } skinned)return skinned.GetAabb();
            return null;
        }
        finally { ownedEvaluation?.Dispose();ownedShape?.Dispose(); }
    }
    internal static bool TryBlendBounds(ArrayMesh source,float[] weights,out Aabb bounds)
    {
        bounds=default;bool hasPoint=false;
        if(!weights.All(float.IsFinite))return false;
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            Vector3[] points=RigBindingGeometry.BlendPoints(source,surface,weights);
            if(points.Length==0)return false;
            foreach(var point in points)
            {
                if(!point.IsFinite())return false;
                bounds=hasPoint?bounds.Expand(point):new Aabb(point,Vector3.Zero);hasPoint=true;
            }
        }
        return hasPoint;
    }
    internal static bool TryRigidSurfaceBounds(Resource saved,Resource current,out Transform3D world,out Aabb bounds)
    {
        world=Transform3D.Identity;bounds=default;
        if(saved is not KiwiModelComponent { binding: { rigid_bone_id.Length:>0,source_mesh: { } source } savedBinding } savedPart ||
           current is not KiwiModelComponent { binding: { rigid_bone_id.Length:>0 } currentBinding } currentPart ||
           savedBinding.signature()!=currentBinding.signature()||savedPart.skeleton_id!=currentPart.skeleton_id||
           !current.HasMeta(RigidObjectGesture.StateKey))return false;
        var state=current.GetMeta(RigidObjectGesture.StateKey).AsGodotDictionary();
        if(!state.TryGetValue("displayed",out var displayed)||displayed.VariantType!=Variant.Type.Transform3D)return false;
        world=displayed.AsTransform3D();if(!world.IsFinite())return false;
        return TryRigidSourceBounds(savedPart,currentPart,source,out bounds);
    }
    private static bool TryRigidSourceBounds(KiwiModelComponent savedPart,KiwiModelComponent currentPart,Mesh source,out Aabb bounds)
    {
        bounds=default;
        if(source is ArrayMesh shape && shape.GetBlendShapeCount()>0)
        {
            for(int i=0;i<shape.GetBlendShapeCount();i++)
            {
                string name=shape.GetBlendShapeName(i).ToString();
                if(ModelBlendShapeValues.Read(savedPart,name)!=ModelBlendShapeValues.Read(currentPart,name))return false;
            }
            return TryBlendBounds(shape,ModelViewportPicking.ShapeWeights(savedPart,shape),out bounds);
        }
        if(source.GetSurfaceCount()==0)return false;
        bounds=source.GetAabb();return bounds.Position.IsFinite()&&bounds.Size.IsFinite();
    }
    internal static bool TryRigDrivenRigidBounds(Control canvas,Resource saved,Resource current,
        Dictionary<string,Resource> originalItems,Dictionary<string,Resource> currentItems,
        out Transform3D world,out Aabb bounds)
    {
        world=Transform3D.Identity;bounds=default;
        if(saved is not KiwiModelComponent { binding: { rigid_bone_id.Length:>0,source_mesh:{ } source } savedBinding } savedPart ||
           current is not KiwiModelComponent { binding: { rigid_bone_id.Length:>0 } currentBinding } currentPart ||
           savedBinding.signature()!=currentBinding.signature()||savedPart.skeleton_id!=currentPart.skeleton_id||
           !originalItems.TryGetValue(savedPart.skeleton_id,out var rig)||
           !currentItems.TryGetValue(savedPart.skeleton_id,out var currentRig)||
           GD.Hash(rig.Get("bones"))!=GD.Hash(currentRig.Get("bones"))||
           canvas.Get("rig_tool").As<KiwiRigViewport>() is not { } tool||
           !tool.nodes.TryGetValue(savedPart.skeleton_id,out var value)||
           value.AsGodotObject() is not Skeleton3D skeleton||!GodotObject.IsInstanceValid(skeleton)||!skeleton.IsInsideTree())return false;
        var bones=rig.Get("bones").AsGodotArray();int bone=-1;
        for(int i=0;i<bones.Count;i++)if(bones[i].AsGodotDictionary().GetValueOrDefault("id","").AsString()==savedBinding.rigid_bone_id){bone=i;break;}
        if(bone<0||bone>=skeleton.GetBoneCount())return false;
        using var math=new RigMath();var rest=math.globals(bones,false);
        if(bone>=rest.Count||!rest[bone].IsEqualApprox(skeleton.GetBoneGlobalRest(bone)))return false;
        world=ModelDocumentOperations.WorldTransform(originalItems,rig)*skeleton.GetBoneGlobalPose(bone)*savedBinding.attachment_offset;
        return world.IsFinite()&&TryRigidSourceBounds(savedPart,currentPart,source,out bounds);
    }
    internal static bool MovesWithSelection(Dictionary<string,Resource> lookup,Resource item,IEnumerable<string> selected)
    {
        string id=item.Get("id").AsString();
        bool SelectedHierarchy(string candidate)=>selected.Any(root=>root==candidate||ModelDocumentOperations.Descendant(lookup,candidate,root));
        if(SelectedHierarchy(id))return true;
        string rigId=item.Get("skeleton_id").AsString();
        return IsRigDrivenMesh(item)&&rigId.Length>0&&lookup.ContainsKey(rigId)&&SelectedHierarchy(rigId);
    }
    // Adopted bindings are explicitly placed in rig space by RigViewportSync.
    // An unadopted Skin keeps its own mesh-instance transform and does not
    // follow a separate skeleton node's world transform.
    private static bool IsRigDrivenMesh(Resource item) => item.Get("binding").As<KiwiRigBinding>()!=null;
    internal static string[] MovableSelection(Dictionary<string,Resource> lookup,IEnumerable<string> selected) =>
        selected.Where(id=>lookup.TryGetValue(id,out var item)&&ModelDocumentOperations.Accessible(lookup,item,true))
            .Distinct(StringComparer.Ordinal).ToArray();
    internal static bool SoftBindingMovesWithRig(Dictionary<string,Resource> lookup,Resource item,IEnumerable<string> selected)
    {
        string rigId=item.Get("skeleton_id").AsString();
        return rigId.Length>0&&lookup.TryGetValue(rigId,out var rig)&&rig.Get("is_skeleton").AsBool()&&
            selected.Any(id=>id==rigId||ModelDocumentOperations.Descendant(lookup,rigId,id));
    }
    private static HashSet<string> SelectedHierarchy(Dictionary<string,Resource> lookup,IEnumerable<string> selected)
    {
        var children=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        foreach(var pair in lookup)
        {
            string parent=pair.Value.Get("parent_id").AsString();
            if(parent.Length==0||!lookup.ContainsKey(parent))continue;
            if(!children.TryGetValue(parent,out var list))children[parent]=list=new List<string>();
            list.Add(pair.Key);
        }
        var moving=new HashSet<string>(StringComparer.Ordinal);
        var pending=new Queue<string>(selected.Where(lookup.ContainsKey));
        while(pending.Count>0)
        {
            string id=pending.Dequeue();if(!moving.Add(id))continue;
            if(children.TryGetValue(id,out var nested))foreach(string child in nested)pending.Enqueue(child);
        }
        return moving;
    }
    internal static bool SoftBindingTransformAllowed(Dictionary<string,Resource> lookup,IEnumerable<string> selected)
    {
        var moving=SelectedHierarchy(lookup,selected);
        foreach(string id in moving)
        {
            var item=lookup[id];
            if(item.Get("binding").As<KiwiRigBinding>() is not { rigid_bone_id.Length:0 })continue;
            string rigId=item.Get("skeleton_id").AsString();
            if(!moving.Contains(rigId)||!lookup.TryGetValue(rigId,out var rig)||!rig.Get("is_skeleton").AsBool())return false;
        }
        return true;
    }
    internal static string[] MovingSnapExclusions(Dictionary<string,Resource> lookup,IEnumerable<string> selected)
    {
        var moving=SelectedHierarchy(lookup,selected);
        // Use a separate set: a bound mesh's unrelated descendants do not
        // automatically follow its rendered bone pose in document space.
        var result=new HashSet<string>(moving,StringComparer.Ordinal);
        foreach(var pair in lookup)
            if(IsRigDrivenMesh(pair.Value)&&moving.Contains(pair.Value.Get("skeleton_id").AsString()))result.Add(pair.Key);
        return result.OrderBy(id=>id,StringComparer.Ordinal).ToArray();
    }
    internal static bool TryPosedSurfaceBounds(Control canvas,string id,
        Dictionary<string,Resource> originalItems,Dictionary<string,Resource> currentItems,
        out Transform3D world,out Aabb bounds)
    {
        world=Transform3D.Identity;bounds=default;
        if(!originalItems.TryGetValue(id,out var savedValue)||savedValue is not KiwiModelComponent
               { binding: { rigid_bone_id.Length:0 } savedBinding } saved ||
           !currentItems.TryGetValue(id,out var currentValue)||currentValue is not KiwiModelComponent
               { binding: { rigid_bone_id.Length:0 } currentBinding } current ||
           saved.skeleton_id!=current.skeleton_id||savedBinding.signature()!=currentBinding.signature()||
           !originalItems.TryGetValue(saved.skeleton_id,out var savedRig)||
           !currentItems.TryGetValue(saved.skeleton_id,out var currentRig)||
           GD.Hash(savedRig.Get("bones"))!=GD.Hash(currentRig.Get("bones")))return false;
        if(savedBinding.source_mesh is ArrayMesh source)
            for(int i=0;i<source.GetBlendShapeCount();i++)
            {
                string name=source.GetBlendShapeName(i).ToString();
                if(ModelBlendShapeValues.Read(saved,name)!=ModelBlendShapeValues.Read(current,name))return false;
            }
        var visuals=canvas.Get("visuals").AsGodotDictionary();
        if(!visuals.TryGetValue(id,out var raw)||raw.AsGodotObject() is not MeshInstance3D visual||
           !GodotObject.IsInstanceValid(visual)||
           !ModelViewportPicking.PosedReferenceGeometry(canvas,current,visual,out var triangles,out _)||
           triangles==null||!triangles.HasMeta("kiwi_deformed_bounds"))return false;
        var value=triangles.GetMeta("kiwi_deformed_bounds");
        if(value.VariantType!=Variant.Type.Aabb)return false;
        bounds=value.AsAabb();world=ModelDocumentOperations.WorldTransform(originalItems,savedRig);
        return bounds.Position.IsFinite()&&bounds.Size.IsFinite()&&world.IsFinite();
    }
    internal static bool TryImportedSkinSurfaceBounds(Control canvas,string id,
        Dictionary<string,Resource> originalItems,Dictionary<string,Resource> currentItems,
        out Transform3D world,out Aabb bounds)
    {
        world=Transform3D.Identity;bounds=default;
        if(!originalItems.TryGetValue(id,out var oldValue)||oldValue is not KiwiModelComponent
               { binding:null,skin:{ } skin,skin_mesh:{ } mesh } saved ||
           !currentItems.TryGetValue(id,out var liveValue)||liveValue is not KiwiModelComponent
               { binding:null } current || current.skin!=skin||current.skin_mesh!=mesh||saved.skeleton_id!=current.skeleton_id||
           !originalItems.TryGetValue(saved.skeleton_id,out var rig)||!currentItems.TryGetValue(saved.skeleton_id,out var liveRig)||
           GD.Hash(rig.Get("bones"))!=GD.Hash(liveRig.Get("bones")))return false;
        var visuals=canvas.Get("visuals").AsGodotDictionary();
        if(!visuals.TryGetValue(id,out var raw)||raw.AsGodotObject() is not MeshInstance3D visual||
           !GodotObject.IsInstanceValid(visual)||visual.Mesh!=mesh||visual.Skin!=skin||
           visual.GetNodeOrNull<Skeleton3D>(visual.Skeleton) is not { } skeleton)return false;
        float[] shapes=mesh is ArrayMesh shaped?ModelViewportPicking.ShapeWeights(saved,shaped):Array.Empty<float>();
        if(mesh is ArrayMesh source)
            for(int i=0;i<shapes.Length;i++)
            {
                string name=source.GetBlendShapeName(i).ToString();
                if(ModelBlendShapeValues.Read(saved,name)!=ModelBlendShapeValues.Read(current,name)||
                   !Mathf.IsEqualApprox(visual.GetBlendShapeValue(i),shapes[i]))return false;
            }
        // Unadopted skins retain the mesh instance's component transform;
        // unlike adopted skins their visual is not moved to the rig origin.
        world=ModelDocumentOperations.WorldTransform(originalItems,saved);
        return world.IsFinite()&&ModelImportedSkinBounds.TryCalculate(mesh,skin,skeleton,shapes,out bounds);
    }
    private readonly ModelGeometryOperations _geometry = new();
    private readonly ModelMeshOperations _meshes = new();
    private ulong _relaxationMeshId;
    private ulong _relaxationSessionId;
    private long _relaxationRevision = -1;
    private ModelGeometryOperations.RelaxationTopology? _relaxationTopology;
    private ulong _snapMeshId;
    private ModelMeshOperations.Snapshot? _snapMesh;
    private HashSet<(int A,int B)>? _snapEdges;
    private int[]? _snapMirrorPairs,_snapMirrorSources;
    private float[]? _snapMirrorWeights;
    private HashSet<int>? _snapMirrorVertices;
    private bool _snapMirrorProportional;
    private List<(Transform3D World,Aabb Bounds)>? _surfaceSupportGeometry;
    private string _surfaceSupportSelection="";
    private string[]? _movingSnapExclusions;
    private string _movingSnapSelection="";
    private ulong _movingSnapDocument;
    private long _movingSnapRevision;
    private ulong _deformationSourceId;
    private Vector3[]? _deformationDisplay;
    private ModelModifiers.DeformationStage[]? _deformationStages;
    private ModelModifiers.DeformationFixedBounds? _fixedDeformationBounds;
    private bool _fixedDeformationPrepared;
    internal static Vector3 MirrorShapeEdit(Vector3 original, Vector3 edited, Vector3 opposite, int axis)
    {
        Vector3 displacement = edited - original;
        displacement[axis] = -displacement[axis];
        return opposite + displacement;
    }
    private void ClearDeformationCache() { _deformationSourceId = 0; _deformationDisplay = null; _deformationStages = null; _fixedDeformationBounds = null; _fixedDeformationPrepared = false; }
    private void ClearSnapCache(){_snapMeshId=0;_snapMesh=null;_snapEdges=null;_snapMirrorPairs=null;_snapMirrorSources=null;_snapMirrorWeights=null;_snapMirrorVertices=null;_surfaceSupportGeometry=null;_surfaceSupportSelection="";_movingSnapExclusions=null;_movingSnapSelection="";_movingSnapDocument=0;}
    private static ModelViewportPicking Picking(Control canvas) => canvas.Get("_picking_native").As<ModelViewportPicking>();
    internal void clear_sculpt_cache() { _relaxationMeshId = 0; _relaxationTopology = null; }
    public Vector3 screen_plane(Control canvas, Vector2 point, Vector3 pivot, Vector3 normal)
    {
        var ray = Picking(canvas).ray(canvas, point); Vector3 direction = ray["direction"].AsVector3(), origin = ray["origin"].AsVector3();
        Vector3 n = normal == Vector3.Zero ? canvas.Get("camera").As<Camera3D>().GlobalTransform.Basis.Z : normal;
        // Use the same finite, double-precision ray/plane intersection as
        // rig editing. A fixed float epsilon incorrectly froze valid oblique
        // drags, while unchecked intersections could produce invalid geometry.
        Variant hit = RigViewportGeometry.IntersectConstructionPlane(origin, direction, pivot, n);
        return hit.VariantType == Variant.Type.Vector3 ? hit.AsVector3() : pivot;
    }
    public Settings snap_target(Control canvas, Vector2 point) => SnapTarget(canvas, point, false);
    internal Settings snap_creation_target(Control canvas, Vector2 point) => SnapTarget(canvas, point, true);
    private Settings SnapTarget(Control canvas, Vector2 point, bool creating)
    {
        var session = canvas.Get("session").As<RefCounted>(); var picking = Picking(canvas);
        string kind = canvas.Get("snap_kind").AsString();
        var primary=session.Call("primary").As<KiwiModelComponent>();
        Dictionary<string,Resource>? lookup=null;
        bool rigidOrSkinPreview=false;
        if(primary?.binding!=null&&primary.HasMeta("weighted_transform_preview")&&
           primary.GetMeta("weighted_transform_preview").AsBool()&&
           canvas.Get("visuals").AsGodotDictionary().TryGetValue(primary.id,out var displayed)&&
           displayed.AsGodotObject() is MeshInstance3D visual&&visual.Skin==null&&
           visual.HasMeta("kiwi_weighted_preview")&&visual.GetMeta("kiwi_weighted_preview").AsBool())
        {
            var document=session.Get("document").As<Resource>();
            lookup=ModelDocumentOperations.Lookup(document);
            rigidOrSkinPreview=primary.binding.rigid_bone_id.Length>0 ||
                visual.Transform.IsEqualApprox(ModelDocumentOperations.WorldTransform(lookup,primary));
        }
        bool selfFeatures=!creating&&session.Get("mode").AsString()!="Object"&&(kind is "Vertex" or "Edge")&&
            primary!=null&&(primary.binding==null&&primary.skin_mesh==null||rigidOrSkinPreview)&&
            !ModelSessionEdits.HasActiveModifiers(primary);
        var noExclusions=new Godot.Collections.Array<string>();
        if(creating&&canvas.Get("_create_component").AsGodotObject() is KiwiModelComponent creatingItem)
            noExclusions.Add(creatingItem.id);
        Variant excluded;
        if(!creating&&!selfFeatures&&session.Get("mode").AsString()=="Object")
        {
            // Do not snap a moving parent or armature onto geometry that it
            // carries, including bound meshes outside its component tree.
            var document=session.Get("document").As<Resource>();
            var selected=session.Get("selected").AsGodotArray<string>();
            string key=string.Join("\0",selected);long revision=session.Get("revision").AsInt64();
            if(!canvas.Get("_drag").AsBool()||_movingSnapExclusions==null||_movingSnapSelection!=key||
               _movingSnapDocument!=document.GetInstanceId()||_movingSnapRevision!=revision)
            {
                lookup??=ModelDocumentOperations.Lookup(document);
                _movingSnapExclusions=MovingSnapExclusions(lookup,MovableSelection(lookup,selected));
                _movingSnapSelection=key;_movingSnapDocument=document.GetInstanceId();_movingSnapRevision=revision;
            }
            foreach(string id in _movingSnapExclusions)noExclusions.Add(id);
            excluded=Variant.From(noExclusions);
        }
        else excluded=creating||selfFeatures?Variant.From(noExclusions):session.Get("selected");
        var hit = canvas.Call("pick", point, excluded).AsGodotDictionary();
        if (hit.Count == 0) return hit; if (kind == "Surface") return hit;
        lookup ??= ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
        if(!lookup.TryGetValue(hit["id"].AsString(),out var item))return new Settings();
        Transform3D transform = ModelViewportPicking.DisplayedTransform(canvas, item, lookup);
        if (kind == "Origin") { hit["point"] = transform.Origin; return hit; }
        var evaluated=canvas.Get("evaluated").AsGodotDictionary();
        var mesh=evaluated.TryGetValue(hit["id"],out var visibleMesh)?visibleMesh.As<Resource>():item.Get("mesh").As<Resource>();
        if(primary!=null&&hit["id"].AsString()==primary.id&&
           ModelViewportPicking.EditableDisplayMesh(canvas,item) is { } shapeDisplay&&(shapeDisplay.HasMeta("kiwi_shape_display") || shapeDisplay.HasMeta("kiwi_skin_display")))
            mesh=shapeDisplay;
        if (mesh == null) return hit;
        ulong meshId=mesh.GetInstanceId();
        if(!canvas.Get("_drag").AsBool()||_snapMesh==null||_snapMeshId!=meshId)
        {_snapMesh=new ModelMeshOperations.Snapshot(mesh);_snapMeshId=meshId;_snapEdges=null;}
        var data=_snapMesh!;
        bool ownMesh=selfFeatures&&primary!=null&&hit["id"].AsString()==primary.id;
        bool dragging=ownMesh&&canvas.Get("_drag").AsBool();
        var activeSelection=dragging?canvas.Get("_selected_lookup").AsGodotDictionary():null;
        var idleSelection=ownMesh&&activeSelection==null?ModelViewportPicking.SelectedForViewport(session).ToHashSet():null;
        HashSet<int>? mirroredSelection=null;
        bool proportional=dragging&&canvas.Get("proportional").AsBool();
        float[]? affected=null;
        if(proportional&&!canvas.Get("_weights_failed").AsBool()&&
           Mathf.IsEqualApprox(canvas.Get("_weights_radius").AsSingle(),canvas.Get("radius").AsSingle())&&
           canvas.Get("_weights_falloff").AsString()==canvas.Get("proportional_falloff").AsString()&&
           canvas.Get("_weights_connected").AsBool()==canvas.Get("proportional_connected").AsBool())
        {
            var weights=canvas is KiwiModelViewport modelViewport?modelViewport._weights:canvas.Get("_weights").AsFloat32Array();
            if(weights.Length==data.Vertices.Length)affected=weights;
        }
        if(dragging&&canvas is KiwiModelViewport viewport&&viewport.transform_symmetry is >=0 and <3)
        {
            if(_snapMirrorVertices==null||!ReferenceEquals(_snapMirrorPairs,viewport.TransformMirrorPairs)||
               !ReferenceEquals(_snapMirrorSources,viewport.TransformMirrorSources)||!ReferenceEquals(_snapMirrorWeights,affected)||
               _snapMirrorProportional!=proportional)
            {
                _snapMirrorPairs=viewport.TransformMirrorPairs;_snapMirrorSources=viewport.TransformMirrorSources;
                _snapMirrorWeights=affected;_snapMirrorProportional=proportional;_snapMirrorVertices=new HashSet<int>();
                for(int index=0;index<Math.Min(viewport.TransformMirrorPairs.Length,viewport.TransformMirrorSources.Length);index++)
                {
                    int source=viewport.TransformMirrorSources[index],mirror=viewport.TransformMirrorPairs[index];
                    if(mirror>=0&&(!proportional||affected!=null&&(uint)source<(uint)affected.Length&&affected[source]>0))
                        _snapMirrorVertices.Add(mirror);
                }
            }
            mirroredSelection=_snapMirrorVertices;
        }
        bool IsSelected(int vertex)=>activeSelection?.ContainsKey(vertex)==true||idleSelection?.Contains(vertex)==true||
            mirroredSelection?.Contains(vertex)==true||proportional&&(affected==null||(uint)vertex<(uint)affected.Length&&affected[vertex]>0);
        float closest = SnapRadiusPixels * SnapRadiusPixels;
        Vector3 best = hit["point"].AsVector3();
        bool foundFeature = false;
        float bestDepth = float.PositiveInfinity;
        var camera = canvas.Get("camera").As<Camera3D>();
        var inverseCamera = camera.GlobalTransform.AffineInverse();
        void Consider(Vector3 p)
        {
            if(!p.IsFinite()||-(inverseCamera*p).Z<Math.Max(camera.Near,.0001f)*.9999f)return;
            float distance=picking.project(canvas,p).DistanceSquaredTo(point);
            float depth=-(inverseCamera*p).Z;
            // Orthographic front/back vertices can project to the same
            // pixel. Pick the nearest depth rather than whichever index
            // happens to be encountered first.
            if(float.IsFinite(distance)&&(distance<closest||
                foundFeature&&Math.Abs(distance-closest)<=.0001f&&depth<bestDepth))
            {closest=distance;best=p;bestDepth=depth;foundFeature=true;}
        }
        if (kind == "Vertex") for(int index=0;index<data.Vertices.Length;index++)
        {
            if(IsSelected(index))continue;
            Consider(transform * data.Vertices[index]);
        }
        else foreach (var edge in _snapEdges??=ModelGeometryOperations.EdgeKeys(data.Faces))
        {
            if(IsSelected(edge.A)||IsSelected(edge.B))continue;
            var start = transform * data.Vertices[edge.A];
            var end = transform * data.Vertices[edge.B];
            float startDepth=-(inverseCamera*start).Z,endDepth=-(inverseCamera*end).Z;
            float near=Math.Max(camera.Near,.0001f);
            if(startDepth<near&&endDepth<near)continue;
            // Keep the visible part of an edge that crosses the near plane.
            // Dropping the entire edge makes snapping disappear near the camera.
            if(startDepth<near)
            {
                start=start.Lerp(end,(near-startDepth)/(endDepth-startDepth));
                startDepth=near;
            }
            else if(endDepth<near)
            {
                end=end.Lerp(start,(near-endDepth)/(startDepth-endDepth));
                endDepth=near;
            }
            var projected = picking.project(canvas, start);
            var segment = picking.project(canvas, end) - projected;
            if (segment.LengthSquared() < 1e-8f) continue;
            float t = Mathf.Clamp((point - projected).Dot(segment) / segment.LengthSquared(), 0f, 1f);
            if (camera.Projection == Camera3D.ProjectionType.Perspective)
            {
                // Convert the screen-linear segment parameter back to a
                // world-linear parameter. Perspective interpolation is
                // reciprocal in depth; using the opposite endpoint depth
                // moves the snap to the wrong side of the true closest point.
                float denominator = endDepth * (1f - t) + startDepth * t;
                if (denominator <= 1e-8f) continue;
                t = t * startDepth / denominator;
            }
            Consider(start.Lerp(end, t));
        }
        if (!foundFeature) return new Settings();
        var featureScreen = picking.project(canvas, best);
        using var visibleHit = canvas.Call("pick", featureScreen, excluded).AsGodotDictionary();
        // A ray exactly through a boundary vertex can miss a triangle
        // due to floating-point edge tests. Use a tiny inward nudge toward
        // the already hit face; never accept a hit on a different object.
        using var inwardHit = visibleHit.Count==0&&featureScreen.DistanceSquaredTo(point)>.0001f
            ?canvas.Call("pick",featureScreen.MoveToward(point,.25f),excluded).AsGodotDictionary():new Settings();
        var visibility=visibleHit.Count>0?visibleHit:inwardHit;
        if (!visibility.TryGetValue("id", out var visibleId) || visibleId.AsString() != hit["id"].AsString())
            return new Settings();
        Vector3 frontPoint = visibility["point"].AsVector3();
        float featureDepth = -(inverseCamera * best).Z;
        float frontDepth = -(inverseCamera * frontPoint).Z;
        if (!float.IsFinite(featureDepth) || !float.IsFinite(frontDepth) ||
            featureDepth - frontDepth > Math.Max(.0005f, featureDepth * .0001f))
            return new Settings();
        hit["point"] = best;
        return hit;
    }
    public bool begin_transform(Control canvas, int index, Vector2 point, bool modal)
    {
        ClearSnapCache();
        ClearDeformationCache();
        var session = canvas.Get("session").As<RefCounted>(); var document = session.Get("document").As<Resource>(); var lookup = ModelDocumentOperations.Lookup(document); string mode = session.Get("mode").AsString();
        if (mode == "Object")
        {
            var movable=MovableSelection(lookup,session.Get("selected").AsGodotArray<string>());
            if(!SoftBindingTransformAllowed(lookup,movable))
            { canvas.EmitSignal("notice", "Move the armature with its soft-bound mesh, or detach the mesh before changing its rest transform."); return false; }
        }
        var primaryItem = session.Call("primary").As<Resource>();
        bool rigidPreview=mode!="Object"&&primaryItem is KiwiModelComponent { binding: { rigid_bone_id.Length: > 0 } };
        bool matchingSoftImport=mode!="Object"&&primaryItem is KiwiModelComponent
            { mesh: { } importedMesh, geometry_source: ArrayMesh importedSource,
              binding: { rigid_bone_id.Length: 0 } importedBinding } importedItem &&
            importedBinding.source_mesh==importedSource && importedItem.geometry_source_hash==GD.Hash(new Godot.Collections.Array
            {importedMesh.vertices,importedMesh.faces,importedMesh.uv,importedMesh.materials,importedMesh.corner_colors});
        bool importedMorphPreview = false;
        if (mode != "Object" && primaryItem is KiwiModelComponent importedComponent &&
            importedComponent.geometry_source is ArrayMesh)
        {
            if ((importedComponent.binding != null&&!rigidPreview&&!matchingSoftImport) ||
                (importedComponent.skin_mesh != null&&!matchingSoftImport) || ModelSessionEdits.HasActiveModifiers(importedComponent) ||
                importedComponent.mesh == null || importedComponent.geometry_source_hash != GD.Hash(new Godot.Collections.Array
                {
                    importedComponent.mesh.vertices, importedComponent.mesh.faces, importedComponent.mesh.uv,
                    importedComponent.mesh.materials, importedComponent.mesh.corner_colors
                }))
            {
                canvas.EmitSignal("notice", "Imported mesh transforms need a matching source mesh and no live modifiers so surface data and shape targets can be preserved.");
                return false;
            }
            bool activeShape = importedComponent.geometry_source is ArrayMesh shapeSource &&
                ModelViewportPicking.ShapeWeights(importedComponent, shapeSource).Any(value => value != 0);
            importedMorphPreview = !matchingSoftImport && (!rigidPreview ||
                ((ArrayMesh)importedComponent.geometry_source).GetBlendShapeCount() > 0);
            if (importedMorphPreview && activeShape &&
                !Picking(canvas).TryShapeOffsets(canvas, importedComponent, out _))
            {
                canvas.EmitSignal("notice", "The active shape targets cannot be matched uniquely to editable vertices. Set their values to zero or resolve the split seam before editing.");
                return false;
            }
        }
        if(rigidPreview&&primaryItem is KiwiModelComponent rigidItem&&ModelSessionEdits.HasActiveModifiers(rigidItem))
        {canvas.EmitSignal("notice","Apply the component's modifiers before editing its rigidly attached mesh.");return false;}
        if (mode != "Object" && !rigidPreview && primaryItem != null && (primaryItem.Get("binding").As<Resource>() != null || primaryItem.Get("skin_mesh").As<Mesh>() != null))
        {
            var binding = primaryItem.Get("binding").As<KiwiRigBinding>();
            if (primaryItem is not KiwiModelComponent component || binding == null || binding.rigid_bone_id.Length > 0 ||
                binding.source_mesh is not ArrayMesh sourceSkin ||
                ((sourceSkin.GetBlendShapeCount() > 0 || component.geometry_source != null) && !matchingSoftImport) ||
                ModelSessionEdits.HasActiveModifiers(component))
            { canvas.EmitSignal("notice", "Direct vertex transforms need a matching editable skin source and no live modifiers."); return false; }
        }
        bool skinPreview = mode != "Object" && primaryItem is KiwiModelComponent { binding: { rigid_bone_id.Length: 0 } };
        if (skinPreview && !Picking(canvas).TrySkinProjection(canvas, primaryItem!, out _))
        {
            canvas.EmitSignal("notice", "The posed skin cannot be mapped safely to editable vertices. Check the binding or use a simpler mesh.");
            return false;
        }
        var data = canvas.Call("geometry").AsGodotDictionary(); if (data.Count == 0) return false;
        int[] vertices = ModelViewportPicking.SelectedForViewport(session); canvas.Set("_selected_vertices", vertices); var chosen = canvas.Get("_selected_lookup").AsGodotDictionary(); chosen.Clear(); foreach (int vertex in vertices) chosen[vertex] = true; canvas.Set("_weights_radius", -1f);
        var viewport = (KiwiModelViewport)canvas;
        viewport.TransformMirrorPairs = Array.Empty<int>();
        viewport.TransformMirrorSources = Array.Empty<int>();
        if (mode != "Object" && viewport.transform_symmetry is >= 0 and < 3 &&
            session.Call("primary").As<Resource>()?.Get("mesh").As<Resource>() is { } symmetryMesh)
        {
            var positions = symmetryMesh.Get("vertices").AsVector3Array();
            viewport.TransformMirrorSources = viewport.proportional ? Enumerable.Range(0, positions.Length).ToArray() : vertices;
            viewport.TransformMirrorPairs = MirrorPairs(positions, viewport.TransformMirrorSources, viewport.transform_symmetry, (float)viewport.transform_symmetry_offset);
            int unmatched = 0;
            if (viewport.proportional)
            {
                foreach (int selectedIndex in vertices)
                    if ((uint)selectedIndex >= viewport.TransformMirrorPairs.Length || viewport.TransformMirrorPairs[selectedIndex] < 0) unmatched++;
            }
            else foreach (int pair in viewport.TransformMirrorPairs) if (pair < 0) unmatched++;
            if (unmatched > 0)
                canvas.EmitSignal("notice", $"Mirror: {unmatched} selected vertex/vertices have no matching point across the plane.");
        }
        bool continuingGesture = session.Get("_gesture").AsGodotDictionary().Count > 0;
        if(continuingGesture&&!session.Get("_gesture").AsGodotDictionary().GetValueOrDefault("duplicate_preview",false).AsBool())
        {
            canvas.EmitSignal("notice", "Finish the current edit before transforming.");
            return false;
        }
        session.Call("begin");
        // Starting a gesture may cancel an asynchronous source edit and
        // restore the document. The handles and selection above would then
        // refer to the old document, so let the user start again safely.
        if (session.Get("document").As<Resource>() != document || session.Call("primary").As<Resource>() != primaryItem)
        {
            session.Call("cancel");
            canvas.EmitSignal("notice", "The selection changed; start the transform again.");
            return false;
        }
        // A duplicate-and-move gesture already has an undo snapshot from
        // before duplication. Transform against a separate snapshot of the
        // newly duplicated topology while keeping that original undo state.
        var owner=(KiwiModelViewport)canvas;owner.MeshGestureDocument=document as KiwiModelDocument;
        owner.MeshGestureToken=Guid.NewGuid().ToString("N");session.Get("_gesture").AsGodotDictionary()["mesh_gesture_token"]=owner.MeshGestureToken;
        var source = continuingGesture ? document.Call("snapshot").As<Resource>() :
            session.Get("_gesture").AsGodotDictionary()["document"].As<Resource>();
        if(continuingGesture)session.Get("_gesture").AsGodotDictionary().Remove("duplicate_preview");
        canvas.Set("_axis", index); canvas.Set("_pivot", data["pivot"]); var axes = canvas.Get("_axes").AsGodotArray<Vector3>(); axes.Clear(); foreach (Vector3 axis in data["axes"].AsGodotArray<Vector3>()) axes.Add(axis);
        canvas.Set("_start", point); canvas.Set("_source", source); canvas.Set("_numeric", ""); canvas.Set("_plane", false); canvas.Set("_start_world", screen_plane(canvas, point, data["pivot"].AsVector3(), Vector3.Zero));
        if(mode=="Object")
        {
            var selected=MovableSelection(lookup,session.Get("selected").AsGodotArray<string>());
            string rigidError=RigidObjectGesture.Capture(canvas,lookup,selected);
            if(rigidError.Length>0)
            {
                session.Call("cancel");owner.MeshGestureDocument=null;owner.MeshGestureToken="";
                canvas.Set("_source",default(Variant));canvas.EmitSignal("notice",rigidError);return false;
            }
        }
        if (mode != "Object" && primaryItem != null && primaryItem.Get("binding").As<Resource>() != null) primaryItem.SetMeta("weighted_transform_preview", true);
        if(rigidPreview)primaryItem!.SetMeta("rigid_transform_preview",true);
        if(skinPreview)primaryItem!.SetMeta("skin_transform_preview",true);
        if (importedMorphPreview) primaryItem!.SetMeta("imported_morph_transform_preview", true);
        canvas.Set("_transform_component_id", mode != "Object" && primaryItem != null ? primaryItem.Get("id").AsString() : "");
        canvas.Set("_drag", true); canvas.Set("_modal", modal); canvas.GrabFocus(); return true;
    }
    public void finish_transform(Control canvas, bool cancel)
    {
        if (!canvas.Get("_drag").AsBool()) return; var session = canvas.Get("session").As<RefCounted>();
        var viewport=(KiwiModelViewport)canvas;
        if(!OwnsMeshGesture(viewport,session))
        {
            ClearSnapCache();ClearDeformationCache();canvas.Set("_drag",false);canvas.Set("_modal",false);
            viewport.TransformMirrorPairs=Array.Empty<int>();viewport.TransformMirrorSources=Array.Empty<int>();
            viewport.MeshGestureDocument=null;viewport.MeshGestureToken="";
            canvas.Set("_source",default(Variant));canvas.Set("_numeric","");canvas.Set("_transform_component_id","");
            canvas.EmitSignal("gesture_finished");return;
        }
        // Undo/redo can already have rolled back the transaction while the
        // pointer is still down. Never finish or rebind that stale preview.
        cancel |= session.Get("_gesture").AsGodotDictionary().Count == 0;
        ClearSnapCache();
        ClearDeformationCache();
        var primary = session.Call("primary").As<Resource>();
        string targetId=canvas.Get("_transform_component_id").AsString();
        if(targetId.Length>0 && (primary==null || primary.Get("id").AsString()!=targetId))cancel=true;
        bool weightedPreview = primary != null && primary.HasMeta("weighted_transform_preview");
        string rigidCommitError="";
        if(!cancel&&session.Get("mode").AsString()=="Object")
            rigidCommitError=RigidObjectGesture.Commit(canvas,ModelDocumentOperations.Lookup(session.Get("document").As<Resource>()));
        foreach(var value in session.Get("document").As<Resource>().Get("components").AsGodotArray())
        {
            var item=value.As<Resource>();
            if(item.HasMeta("rigid_object_transform_preview"))item.RemoveMeta("rigid_object_transform_preview");
            if(item.HasMeta(RigidObjectGesture.StateKey))item.RemoveMeta(RigidObjectGesture.StateKey);
            if(item!=primary)foreach(string marker in new[]{"weighted_transform_preview","rigid_transform_preview","skin_transform_preview","imported_morph_transform_preview"})
                if(item.HasMeta(marker))item.RemoveMeta(marker);
        }
        bool rigidPreview=primary!=null&&primary.HasMeta("rigid_transform_preview");
        bool skinPreview=primary!=null&&primary.HasMeta("skin_transform_preview");
        if(!cancel && skinPreview && !Picking(canvas).TrySkinProjection(canvas,primary!,out _))
        { cancel=true; canvas.EmitSignal("notice", "The skin pose or binding changed during the transform; the edit was canceled."); }
        canvas.Set("_drag", false); canvas.Set("_modal", false);
        bool importedMorphPreview = primary != null && primary.HasMeta("imported_morph_transform_preview"); string transferError = rigidCommitError;
        if (!cancel && importedMorphPreview && primary is KiwiModelComponent currentShape &&
            canvas.Get("_source").AsGodotObject() is Resource sourceDocument)
        {
            var originals = ModelDocumentOperations.Lookup(sourceDocument);
            if (!originals.TryGetValue(currentShape.id, out var saved) ||
                saved is not KiwiModelComponent savedShape ||
                !ModelViewportPicking.SameShapeValues(savedShape, currentShape))
            {
                cancel = true;
                canvas.EmitSignal("notice", "The shape values changed during the transform; the edit was canceled.");
            }
        }
        if (weightedPreview) primary.RemoveMeta("weighted_transform_preview");
        if (rigidPreview) primary.RemoveMeta("rigid_transform_preview");
        if (skinPreview) primary.RemoveMeta("skin_transform_preview");
        if (importedMorphPreview) primary.RemoveMeta("imported_morph_transform_preview");
        if (!cancel && weightedPreview) transferError = session.Call(rigidPreview?"complete_rigid_vertex_transform":"complete_weighted_vertex_transform", canvas.Get("_source").As<Resource>()).AsString();
        if (!cancel && transferError.Length == 0 && importedMorphPreview && !weightedPreview)
            transferError = session.Call("complete_imported_morph_vertex_transform", canvas.Get("_source").As<Resource>()).AsString();
        if(!cancel&&transferError.Length==0&&session.Get("mode").AsString()=="Object")
            transferError=session.Call("complete_rigid_object_transforms",canvas.Get("_source").As<Resource>()).AsString();
        if (cancel || transferError.Length > 0) session.Call("cancel"); else session.Call("commit", canvas.Get("tool").AsString() + " " + session.Get("mode").AsString().ToLowerInvariant());
        if (transferError.Length > 0) canvas.EmitSignal("notice", transferError);
        ((KiwiModelViewport)canvas).TransformMirrorPairs = Array.Empty<int>();
        ((KiwiModelViewport)canvas).TransformMirrorSources = Array.Empty<int>();
        viewport.MeshGestureDocument=null;viewport.MeshGestureToken="";
        canvas.Set("_source", default(Variant)); canvas.Set("_numeric", ""); canvas.Set("_transform_component_id", ""); canvas.EmitSignal("gesture_finished");
    }
    public void update_transform(Control canvas, Vector2 point, bool ctrl)
    {
        if (!canvas.Get("_drag").AsBool()) return;
        var picking = Picking(canvas); var camera = canvas.Get("camera").As<Camera3D>(); var session = canvas.Get("session").As<RefCounted>();
        if (!OwnsMeshGesture((KiwiModelViewport)canvas,session))
        {
            finish_transform(canvas, true);
            return;
        }
        var source = canvas.Get("_source").As<Resource>(); var originalItems = ModelDocumentOperations.Lookup(source); var currentItems = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
        int axis = canvas.Get("_axis").AsInt32(); var axes = canvas.Get("_axes").AsGodotArray<Vector3>(); Vector3 pivot = canvas.Get("_pivot").AsVector3(); Vector2 start = canvas.Get("_start").AsVector2(); string tool = canvas.Get("tool").AsString(), mode = session.Get("mode").AsString();
        Transform3D cameraWorld=camera.GlobalTransform;
        Vector3 planeNormal = cameraWorld.Basis.Z;
        if (axis >= 0) { if (canvas.Get("_plane").AsBool()) planeNormal = axes[axis]; else { Vector3 normal = (cameraWorld.Origin - pivot).Slide(axes[axis]); if (normal.Length() > .00001f) planeNormal = normal.Normalized(); } }
        Vector3 delta = screen_plane(canvas, point, pivot, planeNormal) - screen_plane(canvas, start, pivot, planeNormal);
        if (axis >= 0) delta = canvas.Get("_plane").AsBool() ? delta - axes[axis] * delta.Dot(axes[axis]) : axes[axis] * delta.Dot(axes[axis]);
        bool snapping = canvas.Get("snap").AsBool() != ctrl;
        bool gridSnapping = snapping && canvas.Get("snap_kind").AsString() == "Grid";
        float gridStep = canvas.Get("grid_step").AsSingle();
        if (gridSnapping && float.IsFinite(gridStep) && gridStep > 0)
        {
            if (axis < 0) delta = delta.Snapped(Vector3.One * gridStep);
            else if (!canvas.Get("_plane").AsBool())
                delta = axes[axis] * Mathf.Snapped(delta.Dot(axes[axis]), gridStep);
            else
            {
                Vector3 constrained = Vector3.Zero;
                for (int i = 0; i < 3; i++) if (i != axis)
                    constrained += axes[i] * Mathf.Snapped(delta.Dot(axes[i]), gridStep);
                delta = constrained;
            }
        }
        Vector2 sourceScreen = picking.project(canvas, pivot); float angle = (start - sourceScreen).AngleTo(point - sourceScreen), factor = Mathf.Max(.01f, 1 + (point.X - start.X - point.Y + start.Y) / 140);
        if (axis >= 0)
        {
            var data = canvas.Call("geometry").AsGodotDictionary(); Vector2 projected = data.Count > 0 ? data["ends"].AsVector2Array()[axis] - data["center"].AsVector2() : Vector2.Zero;
            if (projected.LengthSquared() > 100) factor = Mathf.Max(.01f, 1 + (point - start).Dot(projected) / projected.LengthSquared());
            if (tool == "Rotate" && Mathf.Abs(cameraWorld.Basis.Z.Dot(axes[axis])) > .03f) { Vector3 a = screen_plane(canvas, start, pivot, axes[axis]) - pivot, b = screen_plane(canvas, point, pivot, axes[axis]) - pivot; if (a.Length() > .00001f && b.Length() > .00001f) angle = a.SignedAngleTo(b, axes[axis]); }
        }
        if (gridSnapping) { angle = Mathf.Snapped(angle, Mathf.DegToRad(15)); factor = Mathf.Max(.01f, Mathf.Snapped(factor, .1f)); }
        string numeric = canvas.Get("_numeric").AsString();
        bool hasNumeric = float.TryParse(numeric, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float number) && float.IsFinite(number);
        if (hasNumeric)
        { if (tool == "Move") delta = (axis >= 0 ? axes[axis] : cameraWorld.Basis.X) * number; else if (tool == "Rotate") angle = Mathf.DegToRad(number); else factor = number; }
        if(snapping&&!hasNumeric&&(tool is "Rotate" or "Scale")&&canvas.Get("snap_kind").AsString()!="Grid")
        {
            var target=snap_target(canvas,point);
            if(target.Count>0)
            {
                Vector3 targetVector=target["point"].AsVector3()-pivot;
                if(tool=="Rotate")
                {
                    Vector3 rotationAxis=axis>=0?axes[axis]:cameraWorld.Basis.Z.Normalized();
                    Vector3 initial=screen_plane(canvas,start,pivot,rotationAxis)-pivot;
                    Vector3 desired=targetVector.Slide(rotationAxis);
                    if(initial.LengthSquared()>1e-10f&&desired.LengthSquared()>1e-10f)
                        angle=initial.SignedAngleTo(desired,rotationAxis);
                }
                else
                {
                    Vector3 initial=screen_plane(canvas,start,pivot,planeNormal)-pivot;
                    float reference=axis>=0?initial.Dot(axes[axis]):initial.Length();
                    float desired=axis>=0?targetVector.Dot(axes[axis]):targetVector.Length();
                    if(Mathf.Abs(reference)>1e-5f&&float.IsFinite(desired))
                    {
                        float snapped=desired/reference;
                        if(float.IsFinite(snapped))factor=Mathf.Max(.01f,snapped);
                    }
                }
            }
        }
        Basis rotation = new(axis >= 0 ? axes[axis] : cameraWorld.Basis.Z, angle), placementRotation = Basis.Identity;
        var primary = session.Call("primary").As<Resource>();
        string targetId=canvas.Get("_transform_component_id").AsString();
        if(targetId.Length>0 && (primary==null || primary.Get("id").AsString()!=targetId))
        { finish_transform(canvas,true); return; }
        if (tool == "Move" && snapping && !hasNumeric && canvas.Get("snap_kind").AsString() != "Grid")
        {
            var hit = snap_target(canvas, point);
            if (hit.Count > 0)
            {
                delta = hit["point"].AsVector3() - pivot;
                if (canvas.Get("snap_kind").AsString() == "Surface" && mode == "Object")
                {
                    var original = originalItems[primary.Get("id").AsString()]; Transform3D transform = ModelDocumentOperations.WorldTransform(originalItems, original); Vector3 normal = hit["normal"].AsVector3();
                    if(primary.HasMeta(RigidObjectGesture.StateKey))
                    {
                        var gesture=primary.GetMeta(RigidObjectGesture.StateKey).AsGodotDictionary();
                        if(gesture.TryGetValue("displayed",out var shown)&&shown.VariantType==Variant.Type.Transform3D)transform=shown.AsTransform3D();
                    }
                    if (canvas.Get("align_surface").AsBool()) placementRotation = new Basis(new Quaternion(transform.Basis.Y.Normalized(), normal));
                    var selection=MovableSelection(originalItems,session.Get("selected").AsGodotArray<string>());
                    string selectionKey=string.Join("\0",selection);
                    if(_surfaceSupportGeometry==null||_surfaceSupportSelection!=selectionKey)
                    {
                        var geometry=new List<(Transform3D World,Aabb Bounds)>();
                        var previewHidden=canvas.Get("preview_hidden").AsGodotDictionary();
                        foreach(var pair in originalItems)
                        {
                            var part=pair.Value;
                            if(previewHidden.ContainsKey(pair.Key)||!ModelDocumentOperations.Accessible(originalItems,part,false) ||
                               !MovesWithSelection(originalItems,part,selection))continue;
                            if(currentItems.TryGetValue(pair.Key,out var currentPart)&&TryRigidSurfaceBounds(part,currentPart,out var rigidWorld,out var rigidBounds))
                                geometry.Add((rigidWorld,rigidBounds));
                            else if(currentItems.TryGetValue(pair.Key,out currentPart)&&TryRigDrivenRigidBounds(canvas,part,currentPart,originalItems,currentItems,out rigidWorld,out rigidBounds))
                                geometry.Add((rigidWorld,rigidBounds));
                            else if(TryPosedSurfaceBounds(canvas,pair.Key,originalItems,currentItems,out var posedWorld,out var posedBounds))
                                geometry.Add((posedWorld,posedBounds));
                            else if(TryImportedSkinSurfaceBounds(canvas,pair.Key,originalItems,currentItems,out posedWorld,out posedBounds))
                                geometry.Add((posedWorld,posedBounds));
                            else
                            {
                                Aabb? bounds=SurfaceGeometryBounds(part,originalItems);
                                if(bounds is { } valid)geometry.Add((ModelDocumentOperations.WorldTransform(originalItems,part),valid));
                            }
                        }
                        _surfaceSupportGeometry=geometry;_surfaceSupportSelection=selectionKey;
                    }
                    float support=SurfaceSupport(_surfaceSupportGeometry,pivot,placementRotation,normal);
                    if(float.IsFinite(support))delta-=normal*support;
                }
                // A target should not silently defeat an axis or plane constraint.
                if (axis >= 0)
                    delta = canvas.Get("_plane").AsBool() ? delta - axes[axis] * delta.Dot(axes[axis]) : axes[axis] * delta.Dot(axes[axis]);
            }
        }
        if (mode == "Object")
        {
            var selected = session.Get("selected").AsGodotArray<string>();
            foreach (string id in selected)
            {
                if (!originalItems.TryGetValue(id, out var original) || !currentItems.TryGetValue(id, out var item) || !ModelDocumentOperations.Accessible(currentItems, item, true) || selected.Any(parent => ModelDocumentOperations.Descendant(originalItems, id, parent))) continue;
                Transform3D world = ModelDocumentOperations.WorldTransform(originalItems, original), parentTransform = originalItems.TryGetValue(original.Get("parent_id").AsString(), out var parent) ? ModelDocumentOperations.WorldTransform(originalItems, parent) : Transform3D.Identity;
                if (tool == "Move") world = new Transform3D(placementRotation * world.Basis, pivot + placementRotation * (world.Origin - pivot) + delta);
                else if (tool == "Rotate") world = new Transform3D(rotation * world.Basis, pivot + rotation * (world.Origin - pivot));
                else { Vector3 scale = Vector3.One * factor; if (axis >= 0) { scale = Vector3.One; scale[axis] = factor; } Basis basis = new(axes[0], axes[1], axes[2]), scaling = basis * Basis.FromScale(scale) * basis.Inverse(); world = new Transform3D(scaling * world.Basis, pivot + scaling * (world.Origin - pivot)); }
                item.Set("transform", parentTransform.AffineInverse() * world);
            }
        }
        else
        {
            var original = originalItems[primary.Get("id").AsString()]; Transform3D transform = ModelViewportPicking.DisplayedTransform(canvas, primary, originalItems), inverse = transform.AffineInverse(); var mesh = primary.Get("mesh").As<Resource>(); Vector3[] vertices = original.Get("mesh").As<Resource>().Get("vertices").AsVector3Array(); var result = new Vector3[vertices.Length];
            Vector3[] displayed = vertices;
            ModelModifiers.DeformationStage[] initialStages = Array.Empty<ModelModifiers.DeformationStage>();
            if (primary.HasMeta("imported_morph_transform_preview") &&
                original is KiwiModelComponent originalShape &&
                primary is KiwiModelComponent currentShape &&
                !ModelViewportPicking.SameShapeValues(originalShape, currentShape))
            { canvas.EmitSignal("notice", "The active shape target values changed during the edit."); return; }
            var displayMesh = ModelViewportPicking.EditableDisplayMesh(canvas, primary);
            bool skinPreview = primary.HasMeta("skin_transform_preview");
            ModelSkinEditProjection? skinProjection = null;
            if (skinPreview && (!picking.TrySkinProjection(canvas, primary, out skinProjection) || skinProjection == null ||
                !skinProjection.Display(vertices, out displayed)))
            { canvas.EmitSignal("notice", "The skin pose or binding changed during the edit."); return; }
            bool shapePreview = displayMesh != null && displayMesh.HasMeta("kiwi_shape_display");
            if (!shapePreview && primary.HasMeta("imported_morph_transform_preview") &&
                primary is KiwiModelComponent { geometry_source: ArrayMesh activeSource } activeItem &&
                ModelViewportPicking.ShapeWeights(activeItem, activeSource).Any(value => value != 0))
            { canvas.EmitSignal("notice", "The active shape target mapping changed during the edit."); return; }
            bool deformed = !shapePreview && !skinPreview && displayMesh != mesh;
            Vector3[] shapeOffsets = Array.Empty<Vector3>();
            if (shapePreview)
            {
                if (!picking.TryShapeOffsets(canvas, primary, out shapeOffsets) || shapeOffsets.Length != vertices.Length)
                { canvas.EmitSignal("notice", "The shape target mapping changed during the edit."); return; }
                displayed = new Vector3[vertices.Length];
                for (int i = 0; i < vertices.Length; i++) displayed[i] = vertices[i] + shapeOffsets[i];
            }
            if (deformed)
            {
                ulong sourceId = original.Get("mesh").As<Resource>().GetInstanceId();
                if (_deformationSourceId != sourceId || _deformationDisplay == null || _deformationStages == null)
                {
                    if (original is not KiwiModelComponent originalComponent ||
                        !ModelModifiers.TryDeformationStages(vertices, originalComponent.modifiers, out displayed, out initialStages))
                    { canvas.EmitSignal("notice", "The displayed modifier stack could not be prepared for direct editing."); return; }
                    _deformationSourceId = sourceId; _deformationDisplay = displayed; _deformationStages = initialStages;
                }
                displayed = _deformationDisplay!; initialStages = _deformationStages!;
            }
            if (!deformed && !shapePreview && !skinPreview) displayed = vertices;
            bool proportional = canvas.Get("proportional").AsBool(); float radius = canvas.Get("radius").AsSingle(); int[] chosen = canvas.Get("_selected_vertices").AsInt32Array(); var selected = new HashSet<int>(chosen); float[] weights = canvas.Get("_weights").AsFloat32Array();
            string falloff = canvas.Get("proportional_falloff").AsString();
            bool connected = canvas.Get("proportional_connected").AsBool();
            bool cacheMatches = Mathf.IsEqualApprox(canvas.Get("_weights_radius").AsSingle(), radius) && canvas.Get("_weights_falloff").AsString() == falloff && canvas.Get("_weights_connected").AsBool() == connected;
            if (proportional && canvas.Get("_weights_failed").AsBool() && cacheMatches) return;
            if (proportional && !cacheMatches)
            {
                weights = connected
                    ? ProportionalWeights(displayed, new ModelMeshOperations.Snapshot(original.Get("mesh").As<Resource>()).Faces, transform, chosen, radius, falloff)
                    : SpatialProportionalWeights(displayed, transform, chosen, radius, falloff);
                if (weights.Length != vertices.Length)
                {
                    canvas.Set("_weights_radius", radius); canvas.Set("_weights_falloff", falloff); canvas.Set("_weights_connected", connected); canvas.Set("_weights_failed", true);
                    canvas.EmitSignal("notice", "This mesh exceeds the 64 MB proportional-edit cache budget. Reduce the selection mesh or turn off proportional editing.");
                    return;
                }
                canvas.Set("_weights", weights); canvas.Set("_weights_radius", radius); canvas.Set("_weights_falloff", falloff); canvas.Set("_weights_connected", connected); canvas.Set("_weights_failed", false);
            }
            var affected = deformed ? new List<int>() : null;
            var targets = deformed ? new List<Vector3>() : null;
            for (int i = 0; i < vertices.Length; i++)
            {
                float weight = proportional ? weights[i] : selected.Contains(i) ? 1 : 0; if (weight <= 0) { result[i] = vertices[i]; continue; }
                Vector3 p = transform * displayed[i], moved = p + delta;
                if (tool == "Rotate") moved = pivot + rotation * (p - pivot);
                else if (tool == "Scale") { Vector3 offset = p - pivot; moved = pivot + (axis < 0 ? offset * factor : offset + axes[axis] * offset.Dot(axes[axis]) * (factor - 1)); }
                Vector3 desired = inverse * p.Lerp(moved, weight);
                if (deformed) { affected!.Add(i); targets!.Add(desired); }
                else if (skinPreview)
                {
                    if (!skinProjection!.RestPosition(i, desired, out result[i]))
                    { canvas.EmitSignal("notice", "The posed skin could not invert this transform."); return; }
                }
                else result[i] = shapePreview ? desired - shapeOffsets[i] : desired;
            }
            if (deformed && affected!.Count > 0)
            {
                int[] affectedIndices = affected.ToArray(); Vector3[] desiredTargets = targets!.ToArray();
                bool fastEligible = !proportional && canvas.Get("transform_symmetry").AsInt32() < 0;
                if (fastEligible && !_fixedDeformationPrepared)
                {
                    _fixedDeformationBounds = ModelModifiers.PrepareFixedBounds(vertices, initialStages, affectedIndices);
                    _fixedDeformationPrepared = true;
                }
                bool matched = fastEligible && _fixedDeformationBounds != null &&
                    ModelModifiers.TrySolveFixedBounds(vertices, affectedIndices, desiredTargets, _fixedDeformationBounds, out result);
                if (!matched && !ModelModifiers.TrySolveDeformedTargets(vertices, ((KiwiModelComponent)original).modifiers,
                    affectedIndices, desiredTargets, out result, displayed, initialStages))
                { canvas.EmitSignal("notice", "This modifier stack cannot match that gesture accurately. Try a smaller movement or apply the modifiers first."); return; }
            }
            var mirrorPairs = ((KiwiModelViewport)canvas).TransformMirrorPairs;
            var mirrorSources = ((KiwiModelViewport)canvas).TransformMirrorSources;
            int symmetryAxis = canvas.Get("transform_symmetry").AsInt32();
            float mirrorPlane = canvas.Get("transform_symmetry_offset").AsSingle();
            if (symmetryAxis is >= 0 and < 3 && mirrorPairs.Length == mirrorSources.Length)
                for (int i = 0; i < mirrorSources.Length; i++)
                {
                    int sourceIndex = mirrorSources[i], mirroredIndex = mirrorPairs[i];
                    if ((uint)sourceIndex >= result.Length || (uint)mirroredIndex >= result.Length) continue;
                    float sourceWeight = proportional ? weights[sourceIndex] : selected.Contains(sourceIndex) ? 1f : 0f;
                    float mirrorWeight = proportional ? weights[mirroredIndex] : selected.Contains(mirroredIndex) ? 1f : 0f;
                    if (sourceWeight <= 0f) continue;
                    if (sourceIndex == mirroredIndex)
                    {
                        var pointOnPlane = result[sourceIndex];
                        // An active shape may already be asymmetric. Mirror
                        // the edit, not the existing shape displacement.
                        pointOnPlane[symmetryAxis] = (shapePreview || skinPreview) ? vertices[sourceIndex][symmetryAxis] : mirrorPlane;
                        result[sourceIndex] = pointOnPlane;
                    }
                    else
                    {
                        // Prefer the more strongly affected side. Break ties on
                        // the positive side to avoid overwriting either pair twice.
                        if (mirrorWeight > sourceWeight || (Mathf.IsEqualApprox(mirrorWeight, sourceWeight) &&
                            (vertices[sourceIndex][symmetryAxis] < vertices[mirroredIndex][symmetryAxis] ||
                             (Mathf.IsEqualApprox(vertices[sourceIndex][symmetryAxis], vertices[mirroredIndex][symmetryAxis]) && sourceIndex > mirroredIndex))))
                            continue;
                        if (shapePreview || skinPreview)
                        {
                            result[mirroredIndex] = MirrorShapeEdit(vertices[sourceIndex], result[sourceIndex],
                                vertices[mirroredIndex], symmetryAxis);
                        }
                        else result[mirroredIndex] = ReflectAt(result[sourceIndex], symmetryAxis, mirrorPlane);
                    }
                }
            if (deformed && symmetryAxis is >= 0 and < 3 && affected!.Count > 0)
            {
                if (!ModelModifiers.TryDeformationStages(result, ((KiwiModelComponent)original).modifiers, out var mirroredDisplay, out _))
                { canvas.EmitSignal("notice", "The mirrored modifier result could not be evaluated."); return; }
                for (int i = 0; i < affected.Count; i++)
                {
                    Vector3 expected = targets![i], actual = mirroredDisplay[affected[i]];
                    Vector3 magnitude = expected.Abs().Max(actual.Abs());
                    float scale = magnitude[(int)magnitude.MaxAxisIndex()];
                    if (actual.DistanceTo(expected) > Math.Max(1e-20f, scale * 5e-7f))
                    { canvas.EmitSignal("notice", "Symmetry and these modifiers cannot match this gesture accurately. Try a smaller movement or disable symmetry."); return; }
                }
            }
            if(mesh is KiwiModelMesh liveMesh&&original.Get("mesh").As<Resource>() is KiwiModelMesh originalMesh&&originalMesh.corner_normals.Count>0)
            {
                var normals=new Godot.Collections.Array<Vector3[]>();
                foreach(var corners in originalMesh.corner_normals)normals.Add((Vector3[])corners.Clone());
                liveMesh.corner_normals=normals;
            }
            Vector3[]? previousFaceNormals = mesh is KiwiModelMesh nativeMesh && nativeMesh.corner_normals.Count > 0
                ? ModelCornerNormalDeformation.CaptureFaceNormals(nativeMesh, vertices) : null;
            primary.Set("generator", "");
            if (previousFaceNormals != null && mesh is KiwiModelMesh editableMesh)
                ModelCornerNormalDeformation.FollowFaces(editableMesh, previousFaceNormals, result, vertices);
            mesh.Set("vertices", result);
        }
        session.EmitSignal("changed");
    }
    public bool begin_extrusion(Control canvas, Vector2 point)
    {
        var session = canvas.Get("session").As<RefCounted>(); var item = session.Call("primary").As<Resource>();
        var document=session.Get("document").As<Resource>();
        if (session.Get("mode").AsString() != "Face" || item == null || item.Get("locked").AsBool()) return false;
        if(session.Get("_gesture").AsGodotDictionary().Count>0)
        {canvas.EmitSignal("notice","Finish the current edit before extruding faces.");return false;}
        bool weighted = item.Get("skin_mesh").As<Mesh>() != null || item.Get("binding").As<Resource>() != null;
        bool rigid=item.Get("binding").As<KiwiRigBinding>() is { rigid_bone_id.Length: > 0 };
        if (weighted)
        {
            var binding=item.Get("binding").As<KiwiRigBinding>();
            if(item is not KiwiModelComponent component||binding==null||binding.source_mesh is not ArrayMesh sourceSkin||
               ModelSessionEdits.HasActiveModifiers(component)||
               (rigid&&sourceSkin.GetBlendShapeCount()>0&&component.geometry_source!=sourceSkin)||
               (!rigid&&component.geometry_source!=null&&component.geometry_source!=sourceSkin)||
               (!rigid&&sourceSkin.GetBlendShapeCount()>0&&component.geometry_source!=sourceSkin))
            {canvas.EmitSignal("notice","Live face extrusion needs a matching editable skin source without active modifiers.");return false;}
        }
        if (session.Get("elements").AsInt32Array().Length == 0) Picking(canvas).select_at(canvas, point, false);
        if (session.Get("elements").AsInt32Array().Length == 0) return false;
        bool soft=item is KiwiModelComponent { binding: { rigid_bone_id.Length: 0 } };
        bool shaped=!soft && item is KiwiModelComponent { geometry_source: ArrayMesh shapeSource } && shapeSource.GetBlendShapeCount()>0;
        var viewport=(KiwiModelViewport)canvas;
        viewport.ExtrusionDisplay?.Dispose();viewport.ExtrusionDisplay=null;viewport.ExtrusionShapeOffsets=Array.Empty<Vector3>();
        if(soft && !Picking(canvas).TrySkinProjection(canvas,item,out _))
        {canvas.EmitSignal("notice","The posed skin cannot be mapped safely for extrusion.");return false;}
        if(shaped && item is KiwiModelComponent shapedItem && shapedItem.mesh!=null && shapedItem.geometry_source is ArrayMesh source)
        {
            if(ModelSessionEdits.HasActiveModifiers(shapedItem))
            {canvas.EmitSignal("notice","Apply the mesh's modifiers before extruding imported shape targets.");return false;}
            long hash=GD.Hash(new Godot.Collections.Array {shapedItem.mesh.vertices,shapedItem.mesh.faces,shapedItem.mesh.uv,shapedItem.mesh.materials,shapedItem.mesh.corner_colors});
            if(shapedItem.geometry_source_hash!=hash)
            {canvas.EmitSignal("notice","The imported shape source is stale; restore or rebind it before extrusion.");return false;}
            if(ModelViewportPicking.ShapeWeights(shapedItem,source).Any(value=>value!=0))
            {
                if(!Picking(canvas).TryShapeOffsets(canvas,item,out var offsets))
                {canvas.EmitSignal("notice","The active shape cannot be mapped safely for extrusion.");return false;}
                viewport.ExtrusionShapeOffsets=(Vector3[])offsets.Clone();
            }
        }
        canvas.Set("_extrude_reference_face", session.Get("elements").AsInt32Array()[0]);
        // Capture the user's selection before symmetry expands it, so cancel
        // and undo restore the state that preceded the gesture.
        session.Call("begin");
        if (session.Get("document").As<Resource>() != document || session.Call("primary").As<Resource>() != item)
        {
            session.Call("cancel");
            canvas.EmitSignal("notice", "The selection changed; start the extrusion again.");
            return false;
        }
        if (canvas is KiwiModelViewport mirrorCanvas && mirrorCanvas.transform_symmetry is >= 0 and < 3)
            if (!ModelWorkspaceOperations.ExpandMirrorSelection(mirrorCanvas)) { session.Call("cancel"); return false; }
        viewport.ExtrusionFaces=session.Get("elements").AsInt32Array();
        viewport.ExtrusionWorld=ModelViewportPicking.DisplayedTransform(canvas,item,ModelDocumentOperations.Lookup(document));
        if(!RigBindingGeometry.ValidTransform(viewport.ExtrusionWorld))
        {session.Call("cancel");canvas.EmitSignal("notice","The object transform is invalid; extrusion was canceled.");return false;}
        viewport.MeshGestureDocument=document as KiwiModelDocument;viewport.MeshGestureToken=Guid.NewGuid().ToString("N");
        session.Get("_gesture").AsGodotDictionary()["mesh_gesture_token"]=viewport.MeshGestureToken;
        canvas.Set("_start", point); canvas.Set("_source", session.Get("_gesture").AsGodotDictionary()["document"]); canvas.Set("_extruding", true); canvas.Set("_extrude_amount", 0f); canvas.Set("_extrude_numeric", "");
        if(weighted)item.SetMeta("weighted_transform_preview",true);if(rigid)item.SetMeta("rigid_transform_preview",true);
        if(soft)item.SetMeta("skin_extrusion_preview",true);if(shaped)item.SetMeta("shape_extrusion_preview",true);
        canvas.Set("_transform_component_id",item.Get("id").AsString());return true;
    }
    public void update_extrusion(Control canvas, Vector2 point, bool ctrl)
    {
        var session=canvas.Get("session").As<RefCounted>();var item=session.Call("primary").As<Resource>();
        string target=canvas.Get("_transform_component_id").AsString();
        if(item==null || item.Get("id").AsString()!=target || session.Get("_gesture").AsGodotDictionary().Count==0)
        {finish_extrusion(canvas,true);return;}
        var viewport=(KiwiModelViewport)canvas;
        if(!OwnsMeshGesture(viewport,session))
        {
            finish_extrusion(canvas,true);return;
        }
        if(!session.Get("elements").AsInt32Array().SequenceEqual(viewport.ExtrusionFaces))
        {finish_extrusion(canvas,true);return;}
        var lookup=ModelDocumentOperations.Lookup(canvas.Get("_source").As<Resource>());
        if(!lookup.TryGetValue(target,out var original)){finish_extrusion(canvas,true);return;}
        bool skin=item.HasMeta("skin_extrusion_preview"),shaped=item.HasMeta("shape_extrusion_preview");
        ModelSkinEditProjection? projection=null;
        if(skin && !Picking(canvas).TrySkinExtrusion(canvas,item,out projection))
        {canvas.EmitSignal("notice","The skin pose or binding changed during extrusion.");return;}
        if(shaped && (item is not KiwiModelComponent current || original is not KiwiModelComponent saved ||
            !ModelViewportPicking.SameShapeValues(saved,current)))
        {canvas.EmitSignal("notice","The shape values changed during extrusion.");return;}
        var mesh=original.Get("mesh").As<Resource>();var data=new ModelMeshOperations.Snapshot(mesh);
        int[] selected=viewport.ExtrusionFaces;int referenceFace=canvas.Get("_extrude_reference_face").AsInt32();
        if((uint)referenceFace>=(uint)data.Faces.Length)return;
        Transform3D transform=ModelViewportPicking.DisplayedTransform(canvas,item,lookup);
        if(!RigBindingGeometry.ValidTransform(transform) || !transform.IsEqualApprox(viewport.ExtrusionWorld))
        {canvas.EmitSignal("notice","The object pose changed during extrusion.");return;}
        Vector3[] display=data.Vertices;
        if(skin && (projection==null || !projection.Display(data.Vertices,out display)))return;
        if(shaped)
        {
            if(viewport.ExtrusionShapeOffsets.Length!=0 && viewport.ExtrusionShapeOffsets.Length!=data.Vertices.Length)return;
            if(viewport.ExtrusionShapeOffsets.Length>0)
            {
                display=new Vector3[data.Vertices.Length];
                for(int index=0;index<display.Length;index++)display[index]=data.Vertices[index]+viewport.ExtrusionShapeOffsets[index];
            }
        }
        // Extrusion displaces a cap vertex along the average of its selected
        // rest-face normals. Project that exact displacement through each
        // skin frame so screen movement matches the visible posed surface.
        var normals=new Dictionary<int,Vector3>();
        foreach(int face in selected.Distinct())
        {
            if((uint)face>=(uint)data.Faces.Length)continue;
            Vector3 normal=data.Normal(face);
            foreach(int index in data.Faces[face])normals[index]=normals.GetValueOrDefault(index)+normal;
        }
        var reference=data.Faces[referenceFace];if(reference.Length==0)return;
        Vector3 center=Vector3.Zero,displacement=Vector3.Zero;
        foreach(int index in reference)
        {
            if((uint)index>=(uint)display.Length || !normals.TryGetValue(index,out var normal))return;
            center+=transform*display[index]/reference.Length;
            Vector3 local=normal.Normalized();
            if(skin && !projection!.DisplayDelta(index,local,out local))return;
            displacement+=transform.Basis*local/reference.Length;
        }
        if(!center.IsFinite() || !displacement.IsFinite() || displacement.LengthSquared()<=0)return;
        Vector2 axis=Picking(canvas).project(canvas,center+displacement)-Picking(canvas).project(canvas,center);
        Vector2 pixels=point-canvas.Get("_start").AsVector2();
        float amount=axis.Length()>12 ? pixels.Dot(axis)/axis.LengthSquared() :
            -pixels.Y*canvas.Get("distance").AsSingle()*.002f/displacement.Length();
        if(canvas.Get("snap").AsBool()!=ctrl)amount=Mathf.Snapped(amount,canvas.Get("grid_step").AsSingle());
        if(float.TryParse(canvas.Get("_extrude_numeric").AsString(),System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,out float number)&&float.IsFinite(number))amount=number;
        if(!float.IsFinite(amount))return;
        Resource candidate;int[] origins;
        if(amount==0){candidate=_meshes.copy_mesh(mesh);origins=Enumerable.Range(0,data.Vertices.Length).ToArray();}
        else
        {
            using var extrusion=_geometry.extrude(mesh,selected,amount,false);
            candidate=extrusion["mesh"].As<Resource>();origins=extrusion["vertex_origins"].AsInt32Array();
        }
        KiwiModelMesh? preview=null;
        if(skin || shaped)
        {
            if(candidate is not KiwiModelMesh topology){candidate.Dispose();return;}
            var positions=topology.vertices;Vector3[] displayed;
            if(skin)
            {
                if(projection==null || !projection.DisplayOrigins(positions,origins,out displayed)){candidate.Dispose();return;}
            }
            else
            {
                if(positions.Length!=origins.Length){candidate.Dispose();return;}
                displayed=new Vector3[positions.Length];
                for(int index=0;index<positions.Length;index++)
                {
                    int origin=origins[index];if((uint)origin>=(uint)data.Vertices.Length){candidate.Dispose();return;}
                    displayed[index]=positions[index]+(viewport.ExtrusionShapeOffsets.Length>0 ? viewport.ExtrusionShapeOffsets[origin] : Vector3.Zero);
                    if(!displayed[index].IsFinite()){candidate.Dispose();return;}
                }
            }
            preview=(KiwiModelMesh)_meshes.copy_mesh(topology);preview.vertices=displayed;
            if(skin)
            {
                if(projection==null || !projection.TransformNormals(topology,origins,out var transformedNormals))
                {preview.Dispose();candidate.Dispose();return;}
                preview.corner_normals=transformedNormals;
            }
            preview.SetMeta("kiwi_extrusion_display",true);
        }
        canvas.Set("_extrude_amount",amount);item.Set("mesh",candidate);item.Set("generator","");
        viewport.ExtrusionDisplay?.Dispose();viewport.ExtrusionDisplay=preview;session.EmitSignal("changed");
    }
    public void finish_extrusion(Control canvas, bool cancel)
    {
        if (!canvas.Get("_extruding").AsBool()) return;
        var session=canvas.Get("session").As<RefCounted>();var item=session.Call("primary").As<Resource>();
        string target=canvas.Get("_transform_component_id").AsString();
        var viewport=(KiwiModelViewport)canvas;
        if(!OwnsMeshGesture(viewport,session))
        {
            canvas.Set("_extruding",false);viewport.ExtrusionDisplay?.Dispose();viewport.ExtrusionDisplay=null;
            viewport.ExtrusionShapeOffsets=Array.Empty<Vector3>();viewport.ExtrusionFaces=Array.Empty<int>();viewport.ExtrusionWorld=Transform3D.Identity;
            viewport.MeshGestureDocument=null;viewport.MeshGestureToken="";canvas.Set("_source",default(Variant));
            canvas.Set("_transform_component_id","");canvas.Set("_extrude_reference_face",-1);canvas.EmitSignal("gesture_finished");return;
        }
        bool weighted=item!=null&&item.HasMeta("weighted_transform_preview"),rigid=item!=null&&item.HasMeta("rigid_transform_preview");
        bool skin=item!=null&&item.HasMeta("skin_extrusion_preview"),shaped=item!=null&&item.HasMeta("shape_extrusion_preview");
        string transferError="";
        if(!cancel && (item==null || item.Get("id").AsString()!=target || session.Get("_gesture").AsGodotDictionary().Count==0))
            transferError="The selection changed; the extrusion was canceled.";
        if(!cancel && transferError.Length==0 && !session.Get("elements").AsInt32Array().SequenceEqual(viewport.ExtrusionFaces))
            transferError="The face selection changed; the extrusion was canceled.";
        if(!cancel && transferError.Length==0 && item!=null)
        {
            var lookup=ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
            if(!ModelViewportPicking.DisplayedTransform(canvas,item,lookup).IsEqualApprox(viewport.ExtrusionWorld))
                transferError="The object pose changed; the extrusion was canceled.";
        }
        if(!cancel && transferError.Length==0 && skin && !Picking(canvas).TrySkinExtrusion(canvas,item!,out _))
            transferError="The skin pose or binding changed; the extrusion was canceled.";
        if(!cancel && transferError.Length==0 && shaped)
        {
            var sourceValue=canvas.Get("_source");
            if(item is not KiwiModelComponent current || sourceValue.VariantType!=Variant.Type.Object ||
                sourceValue.AsGodotObject() is not Resource sourceDocument)
                transferError="The source mesh is unavailable; the extrusion was canceled.";
            else
            {
                var originals=ModelDocumentOperations.Lookup(sourceDocument);
                if(!originals.TryGetValue(current.id,out var old) || old is not KiwiModelComponent original ||
                    !ModelViewportPicking.SameShapeValues(original,current))
                    transferError="The shape values changed; the extrusion was canceled.";
            }
        }
        canvas.Set("_extruding",false);
        foreach(var raw in session.Get("document").As<Resource>().Get("components").AsGodotArray())
        {
            var component=raw.As<Resource>();
            foreach(string marker in new[]{"weighted_transform_preview","rigid_transform_preview","skin_extrusion_preview","shape_extrusion_preview"})
                if(component.HasMeta(marker))component.RemoveMeta(marker);
        }
        if(!cancel&&transferError.Length==0&&canvas.Get("_extrude_amount").AsSingle()!=0&&item?.Get("mesh").As<KiwiModelMesh>() is { } candidate)
        {
            var errors=candidate.validate();
            if(errors.Length>0)transferError="The extrusion would create invalid geometry: "+errors[0];
        }
        if(cancel||canvas.Get("_extrude_amount").AsSingle()==0||transferError.Length>0)session.Call("cancel");
        else if(weighted){transferError=rigid?session.Call("complete_rigid_face_extrusion",canvas.Get("_source").As<Resource>(),viewport.ExtrusionFaces,canvas.Get("_extrude_amount").AsSingle(),false).AsString():session.Call("complete_weighted_face_extrusion",canvas.Get("_source").As<Resource>(),viewport.ExtrusionFaces,canvas.Get("_extrude_amount").AsSingle(),false).AsString();if(transferError.Length>0)session.Call("cancel");else session.Call("commit","Push/pull faces");}
        else if(item?.Get("geometry_source").AsGodotObject() is ArrayMesh)
        {transferError=session.Call("complete_imported_face_extrusion",canvas.Get("_source").As<Resource>(),viewport.ExtrusionFaces,canvas.Get("_extrude_amount").AsSingle(),false).AsString();if(transferError.Length>0)session.Call("cancel");else session.Call("commit","Push/pull faces");}
        else session.Call("commit", "Push/pull faces");
        if(transferError.Length>0)canvas.EmitSignal("notice",transferError);
        if(!cancel&&transferError.Length==0&&canvas.Get("_extrude_amount").AsSingle()!=0)
            canvas.EmitSignal("mesh_edit_committed", "Extrude", canvas.Get("_extrude_amount").AsDouble());
        viewport.ExtrusionDisplay?.Dispose();viewport.ExtrusionDisplay=null;viewport.ExtrusionShapeOffsets=Array.Empty<Vector3>();viewport.ExtrusionFaces=Array.Empty<int>();viewport.ExtrusionWorld=Transform3D.Identity;
        viewport.MeshGestureDocument=null;viewport.MeshGestureToken="";
        canvas.Set("_source", default(Variant)); canvas.Set("_transform_component_id", ""); canvas.Set("_extrude_reference_face", -1); canvas.EmitSignal("gesture_finished");
    }
    public void sculpt_at(Control canvas, Vector2 point, Vector2 previous, bool erase)
    {
        if (!point.IsFinite() || !previous.IsFinite()) return;
        float radius = canvas.Get("radius").AsSingle();
        if (!float.IsFinite(radius) || radius <= 0) return;
        var hit = canvas.Call("pick", point, new Godot.Collections.Array<string>()).AsGodotDictionary();
        var camera = canvas.Get("camera").As<Camera3D>();
        float spacing = 8f;
        if (hit.TryGetValue("point", out var value))
        {
            var center = value.AsVector3();
            if (center.IsFinite() && !camera.IsPositionBehind(center))
            {
                var picking = Picking(canvas);
                spacing = Mathf.Clamp(picking.project(canvas, center).DistanceTo(
                    picking.project(canvas, center + camera.GlobalTransform.Basis.X.Normalized() * radius)) * .3f, 2f, 32f);
            }
        }
        // Fill gaps between input events while bounding full-mesh scans. Dense
        // meshes get fewer samples per event so a long pointer jump remains usable.
        var session = canvas.Get("session").As<RefCounted>();
        var item = session?.Call("primary").As<Resource>();
        var mesh = item?.Get("mesh").As<Resource>();
        int vertexCount = mesh?.Call("_vertex_count").AsInt32() ?? 0;
        int limit = Math.Clamp(400000 / Math.Max(1, vertexCount), 1, 16);
        int steps = Math.Clamp((int)Math.Ceiling(point.DistanceTo(previous) / spacing), 1, limit);
        var prior = previous;
        for (int i = 1; i <= steps; i++)
        {
            var current = previous.Lerp(point, (float)i / steps);
            SculptSample(canvas, current, prior, erase);
            prior = current;
        }
    }

    private void SculptSample(Control canvas, Vector2 point, Vector2 previous, bool erase)
    {
        var session = canvas.Get("session").As<RefCounted>();
        if(canvas.Get("_pressed").AsBool() && !ModelViewportInput.OwnsSculptGesture((KiwiModelViewport)canvas,session))
        { canvas.Call("cancel_sculpt"); return; }
        var item = session.Call("primary").As<Resource>(); var hit = canvas.Call("pick", point, new Godot.Collections.Array<string>()).AsGodotDictionary(); var mesh = item?.Get("mesh").As<Resource>();
        bool boundPreview=item!=null&&item.HasMeta("weighted_transform_preview")&&item.GetMeta("weighted_transform_preview").AsBool();
        if (item == null || mesh == null || item.Get("locked").AsBool() ||
            (!boundPreview&&(item.Get("skin_mesh").As<Mesh>() != null || item.Get("binding").As<Resource>() != null)) ||
            !hit.TryGetValue("id", out var id) || id.AsString() != item.Get("id").AsString()) return;
        var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>()); Transform3D transform = ModelViewportPicking.DisplayedTransform(canvas,item,lookup); if (!RigBindingGeometry.ValidTransform(transform)) return; Transform3D inverse = transform.AffineInverse(); Vector3 center = hit["point"].AsVector3(), normal = hit["normal"].AsVector3(); string sculpt = canvas.Get("sculpt").AsString(); float strength = canvas.Get("strength").AsSingle(), radius = canvas.Get("radius").AsSingle();
        string targetId=canvas.Get("_transform_component_id").AsString();
        if(targetId.Length>0 && item.Get("id").AsString()!=targetId)return;
        bool skinPreview=item.HasMeta("skin_transform_preview");
        bool shaped=item.HasMeta("imported_morph_transform_preview");
        ModelSkinEditProjection? skinProjection=null;
        if(skinPreview && !Picking(canvas).TrySkinProjection(canvas,item,out skinProjection))return;
        if(shaped)
        {
            var gestureSource=session.Get("_gesture").AsGodotDictionary().GetValueOrDefault("document",default);
            if(gestureSource.VariantType!=Variant.Type.Object || gestureSource.AsGodotObject() is not Resource sourceDocument ||
                item is not KiwiModelComponent current || !ModelDocumentOperations.Lookup(sourceDocument).TryGetValue(current.id,out var saved) ||
                saved is not KiwiModelComponent original || !ModelViewportPicking.SameShapeValues(original,current))return;
        }
        if (!center.IsFinite() || !normal.IsFinite() || !float.IsFinite(strength) || !float.IsFinite(radius) || radius <= 0) return;
        ModelMeshOperations.Snapshot? smoothingSnapshot = null;
        Vector3[] vertices;
        Vector3[] relaxed = Array.Empty<Vector3>();
        if (sculpt is "Smooth" or "Relax")
        {
            ulong meshId = mesh.GetInstanceId();
            ulong sessionId = session.GetInstanceId();
            long revision = session.Get("revision").AsInt64();
            smoothingSnapshot = new ModelMeshOperations.Snapshot(mesh);
            vertices = smoothingSnapshot.Vertices;
            if (_relaxationMeshId != meshId || _relaxationSessionId != sessionId || _relaxationRevision != revision || _relaxationTopology == null)
            {
                _relaxationTopology = ModelGeometryOperations.BuildRelaxationTopology(smoothingSnapshot.Faces, smoothingSnapshot.Vertices.Length);
                _relaxationMeshId = meshId;
                _relaxationSessionId = sessionId;
                _relaxationRevision = revision;
            }
            relaxed = ModelGeometryOperations.SmoothPositions(smoothingSnapshot, 1, 1, sculpt == "Relax",
                topology: _relaxationTopology);
        }
        else vertices = mesh.Get("vertices").AsVector3Array();
        Vector3[] displayed=vertices, displayedRelaxed=relaxed, shapeOffsets=Array.Empty<Vector3>();
        bool shapePreview=shaped && item is KiwiModelComponent { geometry_source: ArrayMesh shapeSource } shapeItem &&
            ModelViewportPicking.ShapeWeights(shapeItem,shapeSource).Any(weight=>weight!=0);
        if(skinPreview)
        {
            if(skinProjection==null || !skinProjection.Display(vertices,out displayed) ||
                (relaxed.Length>0 && !skinProjection.Display(relaxed,out displayedRelaxed)))return;
        }
        else if(shapePreview)
        {
            if(!Picking(canvas).TryShapeOffsets(canvas,item,out shapeOffsets) || shapeOffsets.Length!=vertices.Length)return;
            displayed=new Vector3[vertices.Length];
            for(int i=0;i<vertices.Length;i++)displayed[i]=vertices[i]+shapeOffsets[i];
            if(relaxed.Length>0){displayedRelaxed=new Vector3[relaxed.Length];for(int i=0;i<relaxed.Length;i++)displayedRelaxed[i]=relaxed[i]+shapeOffsets[i];}
        }
        Vector3[]? normalSource = mesh is KiwiModelMesh nativeMesh && nativeMesh.corner_normals.Count > 0
            ? ModelCornerNormalDeformation.CaptureFaceNormals(nativeMesh, vertices) : null;
        Vector3[]? previousVertices = normalSource != null ? (Vector3[])vertices.Clone() : null;
        Vector3 delta = screen_plane(canvas, point, center, Vector3.Zero) - screen_plane(canvas, previous, center, Vector3.Zero);
        int symmetry = canvas.Get("sculpt_symmetry").AsInt32();
        float symmetryPlane = canvas.Get("sculpt_symmetry_offset").AsSingle();
        bool mirrored = symmetry is >= 0 and < 3 && float.IsFinite(symmetryPlane);
        Vector3 mirrorCenter = center, mirrorNormal = normal, mirrorDelta = delta;
        if (mirrored)
        {
            mirrorCenter = transform * ReflectAt(inverse * center, symmetry, symmetryPlane);
            mirrorNormal = (inverse.Basis.Transposed() * Reflect(transform.Basis.Transposed() * normal, symmetry)).Normalized();
            mirrorDelta = transform.Basis * Reflect(inverse.Basis * delta, symmetry);
        }

        Vector3 Deform(int index, Vector3 position, Vector3 at, Vector3 perpendicular, Vector3 motion, float weight)
        {
            return sculpt switch
            {
                "Grab" => position + motion * weight * 3,
                // Brush radius is measured in world units. Scaling the dab by
                // that radius keeps the same strength usable on a tiny part
                // and a large model instead of moving both by a fixed 0.05.
                "Inflate" => position + perpendicular * weight * radius * .05f * (erase ? -1 : 1),
                "Smooth" or "Relax" => position.Lerp(transform * displayedRelaxed[index], weight),
                "Flatten" => position - perpendicular * (position - at).Dot(perpendicular) * weight,
                "Pinch" => position.Lerp(at, weight * .15f * (erase ? -1 : 1)),
                _ => position
            };
        }

        bool changed = false;
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 position = transform * displayed[i];
            float distance = position.DistanceTo(center);
            float mirrorDistance = mirrored ? position.DistanceTo(mirrorCenter) : float.PositiveInfinity;
            float weight = FalloffWeight(Mathf.Min(distance, mirrorDistance), radius, canvas.Get("sculpt_falloff").AsString()) * strength;
            if (weight <= 0)
                continue;

            Vector3 moved;
            // Mathf.IsEqualApprox has an absolute tolerance that is larger
            // than many small models. Compare relative to the brush size so
            // distinct sides do not get averaged as if they were on the plane.
            if (mirrored && Math.Abs((double)distance - mirrorDistance) <= radius * 1e-6)
                moved = Deform(i, position, center, normal, delta, weight)
                    .Lerp(Deform(i, position, mirrorCenter, mirrorNormal, mirrorDelta, weight), .5f);
            else if (distance < mirrorDistance)
                moved = Deform(i, position, center, normal, delta, weight);
            else
                moved = Deform(i, position, mirrorCenter, mirrorNormal, mirrorDelta, weight);
            if (!moved.IsFinite() || moved == position) continue;
            Vector3 local = inverse * moved;
            Vector3 next;
            if(skinPreview)
            { if(skinProjection==null || !skinProjection.RestPosition(i,local,out next))return; }
            else next=shapePreview?local-shapeOffsets[i]:local;
            if (!next.IsFinite() || next == vertices[i]) continue;
            vertices[i] = next;
            changed = true;
        }
        // A click without a deformation (or a brush that misses every vertex)
        // must not turn a procedural primitive into an edited mesh.
        if (!changed) return;
        if (normalSource != null && mesh is KiwiModelMesh editableMesh)
            ModelCornerNormalDeformation.FollowFaces(editableMesh, normalSource, vertices, previousVertices);
        mesh.Set("vertices", vertices); item.Set("mesh", mesh); item.Set("generator", ""); session.EmitSignal("changed");
    }

    private static float FalloffWeight(float distance, float radius, string shape)
    {
        if (!float.IsFinite(distance) || !float.IsFinite(radius) || radius <= 0 || distance >= radius) return 0;
        float t = Mathf.Clamp(distance / radius, 0, 1);
        float remaining = 1f - t;
        return shape switch
        {
            "Linear" => remaining,
            "Sharp" => remaining * remaining,
            "Root" => Mathf.Sqrt(remaining),
            "Sphere" => Mathf.Sqrt(Mathf.Max(0, 1f - t * t)),
            _ => remaining * remaining * (3f - 2f * remaining)
        };
    }

    private static float[] SpatialProportionalWeights(Vector3[] vertices, Transform3D transform,
        int[] selected, float radius, string falloff)
    {
        if (vertices.Length == 0 || !float.IsFinite(radius) || radius <= 0 ||
            (long)vertices.Length * 32 + (long)selected.Length * 16 > ProportionalCacheBudgetBytes)
            return Array.Empty<float>();
        var world = new Vector3[vertices.Length];
        for (int i = 0; i < vertices.Length; i++) world[i] = transform * vertices[i];
        int[] seeds = selected.Where(i => (uint)i < (uint)vertices.Length && world[i].IsFinite()).Distinct().ToArray();
        var result = new float[vertices.Length];
        if (seeds.Length == 0) return result;
        // A balanced spatial tree keeps a large selection from turning every
        // mouse move into a vertex-by-selection quadratic scan. It is built
        // only when the transform's falloff cache is invalidated.
        var comparers = new IComparer<int>[3];
        for (int axis = 0; axis < 3; axis++)
        {
            int dimension = axis;
            comparers[axis] = Comparer<int>.Create((a,b) => world[a][dimension].CompareTo(world[b][dimension]));
        }
        void Build(int start, int count, int depth)
        {
            if (count <= 1) return;
            Array.Sort(seeds, start, count, comparers[depth % 3]);
            int left = count / 2;
            Build(start, left, depth + 1);
            Build(start + left + 1, count - left - 1, depth + 1);
        }
        Build(0, seeds.Length, 0);
        float radiusSquared = radius * radius;
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 point = world[i];
            if (!point.IsFinite()) continue;
            float best = radiusSquared;
            void Search(int start, int count, int depth)
            {
                if (count <= 0) return;
                int middle = start + count / 2, axis = depth % 3;
                Vector3 seed = world[seeds[middle]];
                float distance = point.DistanceSquaredTo(seed);
                if (distance < best) best = distance;
                float delta = point[axis] - seed[axis];
                int left = middle - start, right = count - left - 1;
                if (delta <= 0) Search(start, left, depth + 1);
                else Search(middle + 1, right, depth + 1);
                if (delta * delta < best)
                {
                    if (delta <= 0) Search(middle + 1, right, depth + 1);
                    else Search(start, left, depth + 1);
                }
            }
            Search(0, seeds.Length, 0);
            result[i] = FalloffWeight(Mathf.Sqrt(best), radius, falloff);
        }
        return result;
    }

    private static float[] ProportionalWeights(Vector3[] vertices, int[][] faces, Transform3D transform,
        int[] selected, float radius, string falloff)
    {
        if (vertices.Length == 0 || radius <= 0 || !float.IsFinite(radius)) return Array.Empty<float>();
        // Reject meshes whose fixed per-vertex buffers alone would exceed the
        // working budget before allocating world positions and adjacency.
        if ((long)vertices.Length * 48 > ProportionalCacheBudgetBytes) return Array.Empty<float>();
        var result = new float[vertices.Length];
        var degree = new int[vertices.Length];
        var worldVertices = new Vector3[vertices.Length];
        for (int index = 0; index < vertices.Length; index++) worldVertices[index] = transform * vertices[index];
        foreach (var face in faces)
        {
            if (face.Length < 2) continue;
            for (int corner = 0; corner < face.Length; corner++)
            {
                int a = face[corner], b = face[(corner + 1) % face.Length];
                if ((uint)a >= vertices.Length || (uint)b >= vertices.Length || a == b) continue;
                if (!float.IsFinite(worldVertices[a].DistanceTo(worldVertices[b]))) continue;
                if (degree[a] == int.MaxValue || degree[b] == int.MaxValue) return Array.Empty<float>();
                degree[a]++; degree[b]++;
            }
        }
        var offsets = new int[vertices.Length + 1];
        long referenceCount = 0;
        for (int index = 0; index < vertices.Length; index++)
        {
            referenceCount += degree[index];
            if (referenceCount > Array.MaxLength ||
                (long)vertices.Length * 48 + referenceCount * 8 > ProportionalCacheBudgetBytes)
                return Array.Empty<float>();
            offsets[index + 1] = (int)referenceCount;
        }
        var neighbors = new int[(int)referenceCount];
        var lengths = new float[(int)referenceCount];
        var cursor = offsets[..^1];
        foreach (var face in faces)
        {
            if (face.Length < 2) continue;
            for (int corner = 0; corner < face.Length; corner++)
            {
                int a = face[corner], b = face[(corner + 1) % face.Length];
                if ((uint)a >= vertices.Length || (uint)b >= vertices.Length || a == b) continue;
                float length = worldVertices[a].DistanceTo(worldVertices[b]);
                if (!float.IsFinite(length)) continue;
                int slot = cursor[a]++; neighbors[slot] = b; lengths[slot] = length;
                slot = cursor[b]++; neighbors[slot] = a; lengths[slot] = length;
            }
        }

        var distanceToSelection = new float[vertices.Length];
        Array.Fill(distanceToSelection, float.PositiveInfinity);
        var frontier = new PriorityQueue<int, float>();
        foreach (int index in selected)
        {
            if ((uint)index >= vertices.Length || distanceToSelection[index] == 0) continue;
            distanceToSelection[index] = 0;
            frontier.Enqueue(index, 0);
        }
        while (frontier.TryDequeue(out int current, out float distance))
        {
            if (distance > radius || distance > distanceToSelection[current]) continue;
            for (int slot = offsets[current]; slot < offsets[current + 1]; slot++)
            {
                float candidate = distance + lengths[slot];
                int neighbor = neighbors[slot];
                if (candidate > radius || candidate >= distanceToSelection[neighbor]) continue;
                distanceToSelection[neighbor] = candidate;
                frontier.Enqueue(neighbor, candidate);
            }
        }
        for (int index = 0; index < result.Length; index++)
            result[index] = FalloffWeight(distanceToSelection[index], radius, falloff);
        return result;
    }

    internal static Vector3 Reflect(Vector3 local, int axis)
    {
        local[axis] = -local[axis];
        return local;
    }

    internal static Vector3 ReflectAt(Vector3 local, int axis, float plane)
    {
        local[axis] = 2 * plane - local[axis];
        return local;
    }

    internal static int[] MirrorPairs(Vector3[] vertices, int[] selected, int axis, float plane)
    {
        var pairs = Enumerable.Repeat(-1, selected.Length).ToArray();
        if (vertices.Length == 0 || !float.IsFinite(plane)) return pairs;
        int firstFinite = Array.FindIndex(vertices, point => point.IsFinite());
        if (firstFinite < 0) return pairs;
        var bounds = new Aabb(vertices[firstFinite], Vector3.Zero);
        foreach (var point in vertices) if (point.IsFinite()) bounds = bounds.Expand(point);
        float tolerance = Mathf.Max(1e-6f, bounds.Size.Length() * 1e-5f);
        if (!float.IsFinite(tolerance)) return pairs;
        // Keep cell chains in a flat array instead of allocating one list for
        // each vertex-sized cell on dense meshes.
        var cells = new Dictionary<(long, long, long), int>();
        var next = new int[vertices.Length];
        bool TryCell(Vector3 p, out (long, long, long) cell)
        {
            double x = Math.Floor((double)p.X / tolerance), y = Math.Floor((double)p.Y / tolerance), z = Math.Floor((double)p.Z / tolerance);
            if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) ||
                Math.Abs(x) >= 9e15 || Math.Abs(y) >= 9e15 || Math.Abs(z) >= 9e15) { cell = default; return false; }
            cell = ((long)x, (long)y, (long)z);
            return true;
        }
        for (int i = 0; i < vertices.Length; i++)
        {
            if (!vertices[i].IsFinite() || !TryCell(vertices[i], out var cell)) continue;
            next[i] = cells.TryGetValue(cell, out int prior) ? prior : -1;
            cells[cell] = i;
        }
        var used = new bool[vertices.Length];
        for (int i = 0; i < selected.Length; i++)
        {
            int index = selected[i];
            if ((uint)index >= vertices.Length || !vertices[index].IsFinite()) continue;
            var target = ReflectAt(vertices[index], axis, plane);
            if (!TryCell(target, out var targetCell)) continue;
            var (x, y, z) = targetCell;
            float best = tolerance * tolerance;
            bool ambiguous = false;
            for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                if (cells.TryGetValue((x + dx, y + dy, z + dz), out int first))
                    for (int candidate = first; candidate >= 0; candidate = next[candidate])
                    {
                        if (used[candidate]) continue;
                        float distance = vertices[candidate].DistanceSquaredTo(target);
                        if (distance > tolerance * tolerance) continue;
                        float epsilon = tolerance * tolerance * 1e-6f;
                        if (pairs[i] < 0 || distance < best - epsilon)
                        { best = distance; pairs[i] = candidate; ambiguous = false; }
                        else if (Math.Abs(distance - best) <= epsilon)
                        {
                            // A vertex on the plane maps to itself even at a seam.
                            if (candidate == index) { pairs[i] = index; ambiguous = false; }
                            else if (pairs[i] != index) ambiguous = true;
                        }
                    }
            if (ambiguous) pairs[i] = -1;
            if (pairs[i] >= 0) used[pairs[i]] = true;
        }
        return pairs;
    }
}
