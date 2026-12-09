using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class ModelViewportPicking : RefCounted
{
    private const int TriangleCacheCapacity = 8;
    private sealed class TriangleCacheEntry : IDisposable
    {
        public Mesh Source;
        public TriangleMesh Triangles;
        public long Used;
        public float[] ShapeWeights;
        private readonly ModelRetopologyDraftResources _changes = new();
        public bool Dirty => _changes.Dirty;
        public TriangleCacheEntry(Mesh source, TriangleMesh triangles, long used, float[] shapeWeights)
        { Source = source; Triangles = triangles; Used = used; ShapeWeights = shapeWeights; _changes.Watch(source); }
        public void Dispose() { _changes.Dispose(); Triangles.Dispose(); }
    }
    private readonly Dictionary<ulong, TriangleCacheEntry> _triangleCache = new();
    private readonly HashSet<ulong> _liveMeshIds = new();
    private readonly List<ulong> _staleMeshIds = new();
    private long _triangleClock;
    private readonly ModelSkinDisplayCache _skinDisplay = new();
    private readonly ModelImportedSkinProjectionCache _importedSkinProjection = new();
    internal TriangleMesh? ImportedSkinTriangles(MeshInstance3D visual) => _importedSkinProjection.Get(visual);
    private KiwiModelMesh? _shapeDisplay;
    private readonly ModelRetopologyDraftResources _shapeChanges = new();
    private ulong _shapeComponentId, _shapeMeshId, _shapeSourceId;
    private float[] _shapeWeights = Array.Empty<float>();
    private Vector3[] _shapeOffsets = Array.Empty<Vector3>();
    private long _shapePointHash = long.MinValue;

    internal static bool CanonicalSkin(KiwiRigBinding binding,KiwiModelComponent rig,Skin? skin)
    {
        if(skin==null||!GodotObject.IsInstanceValid(skin)||skin.GetBindCount()!=binding.bone_ids.Length)return false;
        var bones=rig.Get("bones").AsGodotArray();var rest=KiwiRigMath.globals(bones,false);
        for(int slot=0;slot<binding.bone_ids.Length;slot++)
        {
            int bone=skin.GetBindBone(slot);
            if(bone<0||bone>=bones.Count||bones[bone].AsGodotDictionary().GetValueOrDefault("id","").AsString()!=binding.bone_ids[slot]||
                !RigBindingGeometry.ValidTransform(rest[bone])||skin.GetBindPose(slot)!=rest[bone].AffineInverse())return false;
        }
        return true;
    }

    internal static bool PosedReferenceGeometry(Control canvas,Resource item,MeshInstance3D visual,
        out TriangleMesh? triangles,out Transform3D transform)
    {
        triangles=null;transform=visual.GlobalTransform;
        if(item.Get("binding").As<KiwiRigBinding>() is not { rigid_bone_id.Length: 0 } binding||
           canvas.Get("session").As<RefCounted>() is not { } session||
           session.Get("document").As<Resource>().Call("component",item.Get("skeleton_id")).As<Resource>() is not KiwiModelComponent rig||
           visual.GetNodeOrNull<Skeleton3D>(visual.Skeleton) is not { } skeleton||
           canvas.Get("rig_tool").As<KiwiRigViewport>() is not { } rigTool)return false;
        // A detached skeleton can report cached bone poses from an earlier
        // scene-tree update. Do not project onto a surface built from them.
        if(!GodotObject.IsInstanceValid(skeleton)||!skeleton.IsInsideTree()||
           !rig.is_skeleton||binding.validate(rig).Length>0||!CanonicalSkin(binding,rig,visual.Skin))return false;
        // Skinning uses the actual skeleton pose, including animation and
        // drivers. Refuse a mismatched rig or rest basis rather than tracing
        // against geometry that differs from the visible surface.
        var bones=rig.Get("bones").AsGodotArray();var rest=KiwiRigMath.globals(bones,false);
        if(skeleton.GetBoneCount()!=rest.Count)return false;
        for(int i=0;i<rest.Count;i++)
            if(skeleton.GetBoneName(i).ToString()!=bones[i].AsGodotDictionary().GetValueOrDefault("name","").AsString()||
                !skeleton.GetBoneGlobalRest(i).IsEqualApprox(rest[i]))return false;
        float[]? blendWeights=null;
        if(visual.Mesh is ArrayMesh mesh&&mesh.GetBlendShapeCount()>0)
        {
            if(binding.source_mesh is not ArrayMesh source||source.GetBlendShapeCount()!=mesh.GetBlendShapeCount())return false;
            blendWeights=new float[mesh.GetBlendShapeCount()];
            for(int i=0;i<blendWeights.Length;i++)
            {
                if(source.GetBlendShapeName(i)!=mesh.GetBlendShapeName(i))return false;
                blendWeights[i]=visual.GetBlendShapeValue(i);
                if(!float.IsFinite(blendWeights[i]))return false;
            }
        }
        using var painter=new RigPaintGeometry();
        var data=painter.geometry(item,rig,false,false,rigTool._native.geometry_cache,rigTool._native.stroke_geometry,skeleton,blendWeights);
        triangles=data.TryGetValue("mesh",out var result)?result.As<TriangleMesh>():null;
        return triangles!=null&&GodotObject.IsInstanceValid(triangles)&&RigBindingGeometry.ValidTransform(transform);
    }

    internal static Resource? EditableDisplayMesh(Control canvas, Resource item)
    {
        var source = item.Get("mesh").As<Resource>();
        if (source == null) return null;
        if(canvas is KiwiModelViewport extrusionView && extrusionView._extruding &&
            extrusionView.ExtrusionDisplay is { } extrusion &&
            (item.HasMeta("skin_extrusion_preview") || item.HasMeta("shape_extrusion_preview"))) return extrusion;
        if (item is KiwiModelComponent { binding: { rigid_bone_id.Length: 0 } } soft && canvas is KiwiModelViewport viewport)
        {
            // Object selection already uses the rendered skin triangles and
            // does not need a second full editable copy of the posed mesh.
            if(viewport.session?.mode=="Object" && !viewport.show_normals && !item.HasMeta("skin_transform_preview"))return source;
            var picking=canvas.Get("_picking_native").As<ModelViewportPicking>();
            return picking?._skinDisplay.Display(viewport,soft,out _);
        }
        if (item.Get("skin_mesh").AsGodotObject() != null || ModelRetopologyFit.Active(item)) return source;
        // A rigid attachment still uses the component's local mesh; unlike a
        // soft skin, its displayed vertices need no per-vertex bone inverse.
        if (item.Get("binding").AsGodotObject() != null &&
            (item is not KiwiModelComponent { binding: { } binding } component ||
             binding.rigid_bone_id.Length == 0 || binding.source_mesh != component.geometry_source)) return source;
        bool any = false;
        foreach (var value in item.Get("modifiers").AsGodotArray())
        {
            if (value.VariantType != Variant.Type.Dictionary) return source;
            using var modifier = value.AsGodotDictionary();
            if (!modifier.GetValueOrDefault("enabled", true).AsBool()) continue;
            if (modifier.GetValueOrDefault("type", "").AsString() is not ("Twist" or "Taper")) return source;
            any = true;
        }
        if (!any)
        {
            var picking = canvas.Get("_picking_native").As<ModelViewportPicking>();
            return picking?.ShapeDisplay(canvas, item) ?? source;
        }
        using var evaluated = canvas.Get("evaluated").AsGodotDictionary();
        return evaluated.TryGetValue(item.Get("id"), out var valueMesh) && valueMesh.AsGodotObject() is Resource mesh && !mesh.HasMeta("boolean_error")
            ? mesh : source;
    }

    internal static Transform3D DisplayedTransform(Control canvas, Resource item, Dictionary<string,Resource> lookup)
    {
        if (item is KiwiModelComponent { binding: { rigid_bone_id.Length: > 0 } } &&
            canvas.Get("visuals").AsGodotDictionary().TryGetValue(item.Get("id"), out var raw) &&
            raw.VariantType == Variant.Type.Object && raw.AsGodotObject() is MeshInstance3D visual &&
            GodotObject.IsInstanceValid(visual) && RigBindingGeometry.ValidTransform(visual.Transform))
            return visual.Transform;
        return ModelDocumentOperations.WorldTransform(lookup, item);
    }

    internal static float[] ShapeWeights(KiwiModelComponent item, ArrayMesh source)
    {
        var weights = new float[source.GetBlendShapeCount()];
        for (int index = 0; index < weights.Length; index++)
            weights[index] = (float)ModelBlendShapeValues.Read(item, source.GetBlendShapeName(index).ToString());
        return weights;
    }

    internal static bool SameShapeValues(KiwiModelComponent first, KiwiModelComponent last)
    {
        if (first.geometry_source is not ArrayMesh firstSource || last.geometry_source is not ArrayMesh lastSource ||
            firstSource != lastSource || firstSource.GetBlendShapeCount() != lastSource.GetBlendShapeCount()) return false;
        for (int index = 0; index < firstSource.GetBlendShapeCount(); index++)
            if (firstSource.GetBlendShapeName(index) != lastSource.GetBlendShapeName(index)) return false;
        return ShapeWeights(first, firstSource).AsSpan().SequenceEqual(ShapeWeights(last, lastSource));
    }

    internal KiwiModelMesh? ShapeDisplay(Control canvas, Resource rawItem)
    {
        if (rawItem is not KiwiModelComponent { mesh: { } mesh, geometry_source: ArrayMesh source } item ||
            (item.binding != null && (item.binding.rigid_bone_id.Length == 0 || item.binding.source_mesh != source)) ||
            item.skin_mesh != null || source.GetBlendShapeCount() == 0 ||
            mesh.vertices.Length == 0 || mesh.vertices.Length > 100_000) return null;
        float[] weights = ShapeWeights(item, source);
        if (!weights.Any(value => value != 0)) return null;
        bool dragging = (canvas.Get("_drag").AsBool() ||
            (canvas.Get("_pressed").AsBool() && canvas.Get("sculpt").AsString().Length>0)) &&
            item.HasMeta("imported_morph_transform_preview");
        using var hashData = new Godot.Collections.Array { mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors };
        long actualHash = GD.Hash(hashData);
        bool same = !_shapeChanges.Dirty && _shapeDisplay != null && _shapeComponentId == item.GetInstanceId() &&
            _shapeMeshId == mesh.GetInstanceId() && _shapeSourceId == source.GetInstanceId() &&
            _shapeWeights.AsSpan().SequenceEqual(weights) && _shapeOffsets.Length == mesh.vertices.Length;
        if (!dragging && item.geometry_source_hash != actualHash) return null;
        if (!same)
        {
            // The source's base positions must still match before calculating
            // offsets. During a drag, only a previously validated mapping may
            // be reused while the editable vertices are changing.
            if (dragging || item.geometry_source_hash != actualHash ||
                !ModelViewportInput.ProjectionBlendOffsets(source, mesh.vertices,
                    Enumerable.Range(0, mesh.vertices.Length), weights, out var offsets)) return null;
            using var operations = new ModelMeshOperations();
            _shapeChanges.Clear();
            _shapeChanges.Watch(source);
            _shapeDisplay?.Dispose();
            _shapeDisplay = (KiwiModelMesh)operations.copy_mesh(mesh);
            _shapeDisplay.SetMeta("kiwi_shape_display", true);
            _shapeOffsets = new Vector3[mesh.vertices.Length];
            for (int index = 0; index < _shapeOffsets.Length; index++) _shapeOffsets[index] = offsets[index];
            _shapeComponentId = item.GetInstanceId(); _shapeMeshId = mesh.GetInstanceId(); _shapeSourceId = source.GetInstanceId();
            _shapeWeights = weights; _shapePointHash = long.MinValue;
        }
        using var displayState = new Godot.Collections.Array { mesh.vertices, mesh.corner_normals };
        long pointHash = GD.Hash(displayState);
        if (_shapePointHash != pointHash)
        {
            var points = new Vector3[mesh.vertices.Length];
            for (int index = 0; index < points.Length; index++)
            {
                points[index] = mesh.vertices[index] + _shapeOffsets[index];
                if (!points[index].IsFinite()) return null;
            }
            _shapeDisplay!.vertices = points;
            var normals=new Godot.Collections.Array<Vector3[]>();
            foreach(var corners in mesh.corner_normals)normals.Add((Vector3[])corners.Clone());
            _shapeDisplay.corner_normals=normals;
            _shapePointHash = pointHash;
        }
        return _shapeDisplay;
    }

    internal bool TryShapeOffsets(Control canvas, Resource item, out Vector3[] offsets)
    {
        offsets = Array.Empty<Vector3>();
        if (ShapeDisplay(canvas, item) == null) return false;
        offsets = _shapeOffsets;
        return true;
    }

    internal bool TrySkinProjection(Control canvas, Resource item, out ModelSkinEditProjection? projection)
    {
        projection=null;
        return canvas is KiwiModelViewport viewport && item is KiwiModelComponent component &&
            _skinDisplay.Display(viewport,component,out projection)!=null && projection!=null;
    }

    internal bool TrySkinExtrusion(Control canvas, Resource item, out ModelSkinEditProjection? projection)
    {
        projection=null;
        return canvas is KiwiModelViewport viewport && item is KiwiModelComponent component &&
            _skinDisplay.FrozenExtrusion(viewport,component,out projection);
    }

    internal void clear_shape_display()
    {
        _skinDisplay.Clear();
        _shapeChanges.Clear();
        _shapeDisplay?.Dispose(); _shapeDisplay = null;
        _shapeComponentId = _shapeMeshId = _shapeSourceId = 0;
        _shapeWeights = Array.Empty<float>(); _shapeOffsets = Array.Empty<Vector3>();
        _shapePointHash = long.MinValue;
    }


    public void clear_triangle_cache()
    {
        foreach (var entry in _triangleCache.Values) entry.Dispose();
        _triangleCache.Clear();
        _importedSkinProjection.Dispose();
    }

    private void PruneTriangleCache(Godot.Collections.Dictionary visuals)
    {
        _liveMeshIds.Clear();
        foreach (Variant value in visuals.Values)
        {
            var mesh = value.As<MeshInstance3D>()?.Mesh;
            if (mesh != null) _liveMeshIds.Add(mesh.GetInstanceId());
        }
        _staleMeshIds.Clear();
        foreach (var pair in _triangleCache)
            if (!_liveMeshIds.Contains(pair.Key)) _staleMeshIds.Add(pair.Key);
        foreach (ulong id in _staleMeshIds)
            if (_triangleCache.Remove(id, out var entry)) entry.Dispose();
    }

    internal static TriangleMesh? BuildShapeTriangles(ArrayMesh mesh, float[] weights)
    {
        if (weights.Length != mesh.GetBlendShapeCount() || weights.Any(value => !float.IsFinite(value))) return null;
        var faces = new List<Vector3>();
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (mesh.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) continue;
            using var arrays = mesh.SurfaceGetArrays(surface);
            if (arrays.Count != (int)Mesh.ArrayType.Max || arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array) return null;
            var original = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var vertices = (Vector3[])original.Clone();
            var shapes = mesh.SurfaceGetBlendShapeArrays(surface);
            if (shapes.Count != weights.Length) return null;
            for (int shape = 0; shape < weights.Length; shape++)
            {
                if (weights[shape] == 0) continue;
                if (shapes[shape].Count != (int)Mesh.ArrayType.Max) return null;
                Variant value = shapes[shape][(int)Mesh.ArrayType.Vertex];
                if (value.VariantType == Variant.Type.Nil) continue;
                if (value.VariantType != Variant.Type.PackedVector3Array) return null;
                var target = value.AsVector3Array();
                if (target.Length != vertices.Length) return null;
                for (int index = 0; index < vertices.Length; index++)
                {
                    vertices[index] += (mesh.BlendShapeMode == Mesh.BlendShapeMode.Relative ? target[index] : target[index] - original[index]) * weights[shape];
                    if (!vertices[index].IsFinite()) return null;
                }
            }
            Variant rawIndices = arrays[(int)Mesh.ArrayType.Index];
            if (rawIndices.VariantType is not (Variant.Type.Nil or Variant.Type.PackedInt32Array)) return null;
            var indices = rawIndices.VariantType == Variant.Type.Nil ? Array.Empty<int>() : rawIndices.AsInt32Array();
            int count = indices.Length == 0 ? vertices.Length : indices.Length;
            // Bound the temporary CPU mesh used for interactive picking.
            if (count % 3 != 0 || (long)faces.Count + count > 600_000) return null;
            for (int index = 0; index < count; index++)
            {
                int vertex = indices.Length == 0 ? index : indices[index];
                if ((uint)vertex >= (uint)vertices.Length || !vertices[vertex].IsFinite()) return null;
                faces.Add(vertices[vertex]);
            }
        }
        if (faces.Count == 0) return null;
        var triangles = new TriangleMesh();
        triangles.CreateFromFaces(faces.ToArray());
        return triangles;
    }

    internal static TriangleMesh? ReferenceTriangles(MeshInstance3D visual)
    {
        if (visual.Mesh is not { } mesh) return null;
        if (mesh is not ArrayMesh array || array.GetBlendShapeCount() == 0) return mesh.GenerateTriangleMesh();
        var weights = new float[array.GetBlendShapeCount()];
        for (int index = 0; index < weights.Length; index++) weights[index] = visual.GetBlendShapeValue(index);
        return weights.Any(value => value != 0) ? BuildShapeTriangles(array, weights) : mesh.GenerateTriangleMesh();
    }

    internal TriangleMesh? TriangleMeshFor(Mesh mesh, MeshInstance3D? visual, out bool shaped)
    {
        float[] weights = Array.Empty<float>();
        if (visual != null && mesh is ArrayMesh shapedMesh && shapedMesh.GetBlendShapeCount() > 0)
        {
            weights = new float[shapedMesh.GetBlendShapeCount()];
            for (int index = 0; index < weights.Length; index++) weights[index] = visual.GetBlendShapeValue(index);
        }
        shaped = weights.Any(value => value != 0);
        if (!shaped) weights = Array.Empty<float>();
        ulong id = mesh.GetInstanceId();
        if (_triangleCache.TryGetValue(id, out var cached) && cached.Source == mesh && !cached.Dirty &&
            cached.ShapeWeights.AsSpan().SequenceEqual(weights) && GodotObject.IsInstanceValid(cached.Triangles))
        {
            cached.Used = ++_triangleClock;
            return cached.Triangles;
        }
        if (_triangleCache.Remove(id, out cached)) cached.Dispose();
        // Dynamic array meshes may retain an engine-generated triangle cache after
        // a vertex-region update. Read fresh surface arrays for these meshes.
        bool dynamic = mesh is ArrayMesh dynamicArray && Enumerable.Range(0,dynamicArray.GetSurfaceCount())
            .Any(surface => (dynamicArray.SurfaceGetFormat(surface) & Mesh.ArrayFormat.FlagUseDynamicUpdate) != 0);
        var triangles = mesh is ArrayMesh array && (shaped || dynamic)
            ? BuildShapeTriangles(array, shaped ? weights : new float[array.GetBlendShapeCount()])
            : mesh.GenerateTriangleMesh();
        if (triangles == null) return null;
        if (_triangleCache.Count >= TriangleCacheCapacity)
        {
            ulong oldest = 0;
            long leastUsed = long.MaxValue;
            foreach (var pair in _triangleCache)
                if (pair.Value.Used < leastUsed) { oldest = pair.Key; leastUsed = pair.Value.Used; }
            if (_triangleCache.Remove(oldest, out var evicted)) evicted.Dispose();
        }
        _triangleCache[id] = new TriangleCacheEntry(mesh, triangles, ++_triangleClock, weights);
        return triangles;
    }

    internal static bool IntersectsRay(Aabb bounds, Vector3 origin, Vector3 direction)
    {
        if(!origin.IsFinite()||!direction.IsFinite())return false;
        // Invalid bounds cannot safely reject a valid triangle intersection.
        if(!bounds.Position.IsFinite()||!bounds.End.IsFinite())return true;
        double near = 0, far = double.PositiveInfinity;
        for (int axis = 0; axis < 3; axis++)
        {
            if (direction[axis] == 0) { if (origin[axis] < bounds.Position[axis] || origin[axis] > bounds.End[axis]) return false; continue; }
            double a = ((double)bounds.Position[axis] - origin[axis]) / direction[axis], b = ((double)bounds.End[axis] - origin[axis]) / direction[axis];
            near = Math.Max(near, Math.Min(a, b)); far = Math.Min(far, Math.Max(a, b)); if (near > far) return false;
        }
        return true;
    }
    public Vector2 project(Control canvas, Vector3 point) => canvas.Get("camera").As<Camera3D>().UnprojectPosition(point) * canvas.Size / (Vector2)canvas.Get("viewport").As<SubViewport>().Size;
    public Settings ray(Control canvas, Vector2 point)
    {
        var camera = canvas.Get("camera").As<Camera3D>();
        Vector2 p = point * (Vector2)canvas.Get("viewport").As<SubViewport>().Size / canvas.Size;
        return new Settings { ["origin"] = camera.ProjectRayOrigin(p), ["direction"] = camera.ProjectRayNormal(p) };
    }
    internal static bool ClipRayToNearPlane(ref Vector3 origin,Vector3 direction,Transform3D cameraInverse,float near)
    {
        if(!origin.IsFinite()||!direction.IsFinite()||!cameraInverse.IsFinite()||!float.IsFinite(near)||near<=0)return false;
        double depth=-(cameraInverse*origin).Z;
        double rate=-(cameraInverse.Basis*direction).Z;
        if(!double.IsFinite(depth)||!double.IsFinite(rate)||rate<=0)return false;
        if(depth>=near)return true;
        double distance=(near-depth)/rate;
        double x=origin.X+direction.X*distance,y=origin.Y+direction.Y*distance,z=origin.Z+direction.Z*distance;
        if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z)||
           Math.Abs(x)>float.MaxValue||Math.Abs(y)>float.MaxValue||Math.Abs(z)>float.MaxValue)return false;
        origin=new Vector3((float)x,(float)y,(float)z);
        return origin.IsFinite();
    }
    public Settings pick(Control canvas, Vector2 point, Godot.Collections.Array<string> excluded)
        => PickSurface(canvas, point, excluded, false);

    public Settings pick_reference(Control canvas, Vector2 point, Godot.Collections.Array<string> excluded)
        => PickSurface(canvas, point, excluded, true);

    private Settings PickSurface(Control canvas, Vector2 point, Godot.Collections.Array<string> excluded, bool includeLocked)
    {
        var visuals = canvas.Get("visuals").AsGodotDictionary();
        if (canvas.Get("_pending_sync").AsBool() && (visuals.Count == 0 || (!canvas.Get("_pressed").AsBool() && !canvas.Get("_drag").AsBool() && !canvas.Get("_extruding").AsBool())))
        { canvas.Call("sync"); clear_triangle_cache(); visuals = canvas.Get("visuals").AsGodotDictionary(); }
        PruneTriangleCache(visuals);
        var session = canvas.Get("session").As<RefCounted>();
        var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
        var hidden = canvas.Get("preview_hidden").AsGodotDictionary();
        using var r = ray(canvas, point); Vector3 origin = r["origin"].AsVector3(), direction = r["direction"].AsVector3();
        var camera=canvas.Get("camera").As<Camera3D>();var cameraInverse=camera.GlobalTransform.AffineInverse();
        if(!ClipRayToNearPlane(ref origin,direction,cameraInverse,camera.Near))return new Settings();
        double best = double.PositiveInfinity; var result = new Settings();
        var excludedIds=excluded.ToHashSet(StringComparer.Ordinal);
        foreach (var item in lookup.Values)
        {
            string id = item.Get("id").AsString();
            if (excludedIds.Contains(id) || hidden.ContainsKey(id) || !ModelDocumentOperations.Accessible(lookup, item, !includeLocked) || !visuals.TryGetValue(id, out var value)) continue;
            var visual = value.As<MeshInstance3D>(); var mesh = visual.Mesh; Transform3D transform = visual.Transform;
            if (!visual.IsVisibleInTree() || mesh == null || mesh.GetSurfaceCount() == 0 || !RigBindingGeometry.ValidTransform(transform)) continue;
            TriangleMesh? triangles;bool shaped=false;
            if(visual.Skin!=null)
            {
                if(!PosedReferenceGeometry(canvas,item,visual,out triangles,out transform))
                {
                    transform=visual.GlobalTransform;
                    triangles=item is KiwiModelComponent { binding:null,skin_mesh:{ } imported,skin:{ } importedSkin } &&
                        imported==mesh && importedSkin==visual.Skin ? ImportedSkinTriangles(visual) : null;
                    // A reference projection must never silently use an
                    // unposed surface if the imported skin cannot be read.
                    if(triangles==null)
                    {
                        if(includeLocked)continue;
                        triangles=TriangleMeshFor(mesh,visual,out shaped);
                    }
                }
            }
            else triangles=TriangleMeshFor(mesh,visual,out shaped);
            Transform3D inverse = transform.AffineInverse(); Vector3 localOrigin = inverse * origin, localDirection = (inverse.Basis * direction).Normalized();
            if (visual.Skin==null&&!shaped&&!IntersectsRay(mesh.GetAabb(), localOrigin, localDirection)) continue;
            if (triangles == null) continue;
            using var hit = triangles.IntersectRay(localOrigin, localDirection); if (hit.Count == 0) continue;
            Vector3 local = hit["position"].AsVector3(), world = transform * local; double distance = RigMath.PointDistance(origin,world);
            float cameraDepth=-(cameraInverse*world).Z;
            if (!double.IsFinite(distance) || distance >= best || !float.IsFinite(cameraDepth) || cameraDepth>camera.Far) continue;
            best = distance; result.Dispose(); result = new Settings { ["id"] = id, ["point"] = world, ["normal"] = (transform.Basis.Inverse().Transposed() * hit["normal"].AsVector3()).Normalized(), ["local"] = local };
        }
        return result;
    }
    public int face_at(Control canvas, Resource item, Vector2 point)
    {
        var session = canvas.Get("session").As<RefCounted>(); var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
        if(!ModelDocumentOperations.Accessible(lookup,item,true))return -1;
        var transform = DisplayedTransform(canvas, item, lookup); if (!RigBindingGeometry.ValidTransform(transform)) return -1;
        var display=EditableDisplayMesh(canvas,item);if(display==null)return -1;
        using var r = ray(canvas, point); var inverse = transform.AffineInverse(); Vector3 origin = inverse * r["origin"].AsVector3(), direction = (inverse.Basis * r["direction"].AsVector3()).Normalized();
        var camera=canvas.Get("camera").As<Camera3D>();var cameraInverse=camera.GlobalTransform.AffineInverse();
        var data = new ModelMeshOperations.Snapshot(display); float best = float.PositiveInfinity; int chosen = -1;
        for (int f = 0; f < data.Faces.Length; f++)
        {
            int[] face = data.Faces[f], triangles = data.Triangles(f);
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Variant hit = Geometry3D.RayIntersectsTriangle(origin, direction, data.Vertices[face[triangles[i]]], data.Vertices[face[triangles[i + 1]]], data.Vertices[face[triangles[i + 2]]]);
                if (hit.VariantType == Variant.Type.Nil) continue;
                Vector3 localHit=hit.AsVector3();float distance=origin.DistanceTo(localHit);
                if(distance>=best)continue;
                Vector3 worldHit=transform*localHit;
                if(!worldHit.IsFinite()||-(cameraInverse*worldHit).Z<camera.Near||!visible_point(canvas,worldHit))continue;
                best=distance;chosen=f;
            }
        }
        return chosen;
    }
    public bool visible_point(Control canvas, Vector3 point)
    {
        var camera = canvas.Get("camera").As<Camera3D>(); if (camera.IsPositionBehind(point)) return false;
        float cameraDepth=-(camera.GlobalTransform.AffineInverse()*point).Z;
        if(!float.IsFinite(cameraDepth)||cameraDepth<camera.Near||cameraDepth>camera.Far)return false;
        if (canvas.Get("xray").AsBool()) return true;
        var hit = canvas.Call("pick", project(canvas, point), new Godot.Collections.Array<string>()).AsGodotDictionary();
        if (hit.Count == 0) return true;
        double depth = RigMath.PointDistance(camera.GlobalPosition,point);
        double hitDepth = RigMath.PointDistance(camera.GlobalPosition,hit["point"].AsVector3());
        if(!double.IsFinite(depth)||!double.IsFinite(hitDepth))return false;
        // A fixed world-space allowance makes the back of a small object
        // appear visible. Keep a small allowance for floating-point error,
        // scaling it with the camera distance instead of the model size.
        double tolerance = Math.Max(1e-45, Math.Max(depth, hitDepth) * 2e-6);
        return depth <= hitDepth + tolerance;
    }
    public int element_at(Control canvas, Vector2 point)
    {
        var session = canvas.Get("session").As<RefCounted>(); var item = session.Call("primary").As<Resource>(); var mesh = item == null ? null : EditableDisplayMesh(canvas, item); if (mesh == null) return -1;
        string mode = session.Get("mode").AsString(); if (mode == "Face") return face_at(canvas, item!, point);
        var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());if(!ModelDocumentOperations.Accessible(lookup,item,true))return -1; Transform3D transform = DisplayedTransform(canvas, item!, lookup);
        var data = new ModelMeshOperations.Snapshot(mesh); float best = 11; int chosen = -1;
        if (mode == "Vertex")
        {
            for (int i = 0; i < data.Vertices.Length; i++) { Vector3 p = transform * data.Vertices[i]; float distance = project(canvas, p).DistanceTo(point); if (distance < best && visible_point(canvas, p)) { best = distance; chosen = i; } }
        }
        else
        {
            var edges = ModelGeometryOperations.Edges(data.Faces);
            var camera=canvas.Get("camera").As<Camera3D>();
            var cameraInverse=camera.GlobalTransform.AffineInverse();
            bool perspective=camera.Projection!=Camera3D.ProjectionType.Orthogonal;
            for (int i = 0; i < edges.Count; i++)
            {
                var edge=edges[i];Vector3 a=transform*data.Vertices[edge.A],b=transform*data.Vertices[edge.B];
                if(!ClipSegmentToDepthRange(ref a,ref b,cameraInverse,camera.Near,camera.Far))continue;
                Vector2 projectedA=project(canvas,a),projectedB=project(canvas,b);
                if(!projectedA.IsFinite()||!projectedB.IsFinite())continue;
                Vector2 closest=Geometry2D.GetClosestPointToSegment(point,projectedA,projectedB);
                float distance=closest.DistanceTo(point);
                if(distance>=best)continue;
                Vector2 segment=projectedB-projectedA;float length=segment.LengthSquared();
                float t=length>0?Mathf.Clamp((closest-projectedA).Dot(segment)/length,0,1):.5f;
                Vector3 hit=ScreenWeightedPoint(a,b,a,new Vector3(1-t,t,0),cameraInverse,perspective);
                // A long edge can be partly hidden; test visibility at the
                // clicked location rather than at its unrelated midpoint.
                if(visible_point(canvas,hit)){best=distance;chosen=i;}
            }
        }
        return chosen;
    }
    public void select_at(Control canvas, Vector2 point, bool additive)
    {
        var session = canvas.Get("session").As<RefCounted>();
        if (session.Get("mode").AsString() == "Object")
        {
            var hit=canvas.Call("pick",point,new Godot.Collections.Array<string>()).AsGodotDictionary();
            string chosen=hit.TryGetValue("id",out var id)?id.AsString():"";
            var lookup=ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
            var hidden=canvas.Get("preview_hidden").AsGodotDictionary();
            var camera=canvas.Get("camera").As<Camera3D>();float nearest=100;
            foreach(var item in lookup.Values)
            {
                string candidate=item.Get("id").AsString();
                if(item.Get("mesh").As<Resource>()!=null||hidden.ContainsKey(candidate)||
                    !ModelDocumentOperations.Accessible(lookup,item,true))continue;
                Vector3 origin=ModelDocumentOperations.WorldTransform(lookup,item).Origin;
                if(!origin.IsFinite()||camera.IsPositionBehind(origin))continue;
                Vector2 screen=project(canvas,origin);if(!screen.IsFinite())continue;
                float distance=screen.DistanceSquaredTo(point);
                if(distance>=nearest||!visible_point(canvas,origin))continue;
                nearest=distance;chosen=candidate;
            }
            session.Call("select",chosen,additive);return;
        }
        int index = element_at(canvas, point); var elements = additive ? session.Get("elements").AsInt32Array().ToList() : new List<int>();
        if (index >= 0 && !elements.Remove(index)) elements.Add(index);
        session.Set("elements", elements.ToArray()); session.EmitSignal("changed");
    }
    internal static List<float> SegmentBoxSamples(Rect2 box,Vector2 a,Vector2 b)
    {
        var samples=new List<float>(6);var direction=b-a;float lengthSquared=direction.LengthSquared();
        if(box.HasPoint(a))samples.Add(0);
        if(box.HasPoint(b))samples.Add(1);
        Vector2[] corners={box.Position,new(box.End.X,box.Position.Y),box.End,new(box.Position.X,box.End.Y)};
        if(lengthSquared>0)for(int side=0;side<4;side++)
        {
            var hit=Geometry2D.SegmentIntersectsSegment(a,b,corners[side],corners[(side+1)%4]);
            if(hit.VariantType==Variant.Type.Vector2)
                samples.Add(Mathf.Clamp((hit.AsVector2()-a).Dot(direction)/lengthSquared,0,1));
        }
        if(samples.Count>1)samples.Add((samples.Min()+samples.Max())*.5f);
        return samples;
    }
    internal static List<Vector3> TriangleBoxSamples(Rect2 box,Vector2 a,Vector2 b,Vector2 c)
    {
        var samples=new List<Vector3>(12);Vector2[] points={a,b,c};
        if(box.HasPoint(a))samples.Add(new Vector3(1,0,0));
        if(box.HasPoint(b))samples.Add(new Vector3(0,1,0));
        if(box.HasPoint(c))samples.Add(new Vector3(0,0,1));
        Vector2[] corners={box.Position,new(box.End.X,box.Position.Y),box.End,new(box.Position.X,box.End.Y)};
        double determinant=(double)(b.X-a.X)*(c.Y-a.Y)-(double)(b.Y-a.Y)*(c.X-a.X);
        if(double.IsFinite(determinant)&&determinant!=0)foreach(var corner in corners)
        {
            double x=(double)corner.X-a.X,y=(double)corner.Y-a.Y;
            double wb=(x*(c.Y-a.Y)-y*(c.X-a.X))/determinant;
            double wc=((b.X-a.X)*y-(b.Y-a.Y)*x)/determinant;
            double wa=1-wb-wc;
            if(wa>=0&&wb>=0&&wc>=0)samples.Add(new Vector3((float)wa,(float)wb,(float)wc));
        }
        for(int edge=0;edge<3;edge++)foreach(float t in SegmentBoxSamples(box,points[edge],points[(edge+1)%3]))
        {
            var weights=Vector3.Zero;weights[edge]=1-t;weights[(edge+1)%3]=t;samples.Add(weights);
        }
        if(samples.Count>1)
        {
            Vector3 center=Vector3.Zero;foreach(var weights in samples)center+=weights/samples.Count;
            samples.Add(center);
        }
        return samples;
    }
    internal static Vector3 ScreenWeightedPoint(Vector3 a,Vector3 b,Vector3 c,Vector3 weights,Transform3D cameraInverse,bool perspective)
    {
        if(perspective)
        {
            double wa=weights.X,wb=weights.Y,wc=weights.Z;
            double da=-(cameraInverse*a).Z,db=-(cameraInverse*b).Z,dc=-(cameraInverse*c).Z;
            if((wa==0||da>0)&&(wb==0||db>0)&&(wc==0||dc>0))
            {
                wa=wa==0?0:wa/da;wb=wb==0?0:wb/db;wc=wc==0?0:wc/dc;
                double total=wa+wb+wc;
                if(double.IsFinite(total)&&total>0)weights=new Vector3((float)(wa/total),(float)(wb/total),(float)(wc/total));
            }
        }
        return a*weights.X+b*weights.Y+c*weights.Z;
    }
    internal static int ClipTriangleToNearPlane(Vector3 a,Vector3 b,Vector3 c,Transform3D cameraInverse,float near,Span<Vector3> output)
    {
        if(output.Length<4||!a.IsFinite()||!b.IsFinite()||!c.IsFinite()||!cameraInverse.IsFinite()||!float.IsFinite(near)||near<=0)return 0;
        Span<Vector3> input=stackalloc Vector3[3] {a,b,c};
        int count=0;Vector3 previous=input[2];double previousDepth=-(cameraInverse*previous).Z;
        if(!double.IsFinite(previousDepth))return 0;
        bool previousInside=previousDepth>=near;
        for(int index=0;index<3;index++)
        {
            Vector3 current=input[index];double depth=-(cameraInverse*current).Z;
            if(!double.IsFinite(depth))return 0;
            bool inside=depth>=near;
            if(inside!=previousInside)
            {
                double t=(near-previousDepth)/(depth-previousDepth);
                if(!double.IsFinite(t))return 0;
                Vector3 intersection=previous.Lerp(current,(float)Math.Clamp(t,0,1));
                if(!intersection.IsFinite())return 0;
                output[count++]=intersection;
            }
            if(inside)output[count++]=current;
            previous=current;previousDepth=depth;previousInside=inside;
        }
        return count;
    }
    internal static bool ClipSegmentToNearPlane(ref Vector3 a,ref Vector3 b,Transform3D cameraInverse,float near)
    {
        if(!a.IsFinite()||!b.IsFinite()||!cameraInverse.IsFinite()||!float.IsFinite(near)||near<=0)return false;
        double first=-(cameraInverse*a).Z,last=-(cameraInverse*b).Z;
        if(!double.IsFinite(first)||!double.IsFinite(last)||first<near&&last<near)return false;
        if(first>=near&&last>=near)return true;
        double t=(near-first)/(last-first);
        if(!double.IsFinite(t))return false;
        Vector3 clipped=a.Lerp(b,(float)Math.Clamp(t,0,1));
        if(!clipped.IsFinite())return false;
        if(first<near)a=clipped;else b=clipped;
        return true;
    }
    internal static bool ClipSegmentToDepthRange(ref Vector3 a,ref Vector3 b,Transform3D cameraInverse,float near,float far)
    {
        if(!float.IsFinite(far)||far<=near||!ClipSegmentToNearPlane(ref a,ref b,cameraInverse,near))return false;
        double first=-(cameraInverse*a).Z,last=-(cameraInverse*b).Z;
        if(!double.IsFinite(first)||!double.IsFinite(last)||first>far&&last>far)return false;
        if(first<=far&&last<=far)return true;
        double t=(far-first)/(last-first);
        if(!double.IsFinite(t))return false;
        Vector3 clipped=a.Lerp(b,(float)Math.Clamp(t,0,1));
        if(!clipped.IsFinite())return false;
        if(first>far)a=clipped;else b=clipped;
        return true;
    }
    internal static int ClipTriangleToDepthRange(Vector3 a,Vector3 b,Vector3 c,Transform3D cameraInverse,float near,float far,Span<Vector3> output)
    {
        if(output.Length<5||!float.IsFinite(far)||far<=near)return 0;
        Span<Vector3> nearClipped=stackalloc Vector3[4];
        int inputCount=ClipTriangleToNearPlane(a,b,c,cameraInverse,near,nearClipped);
        if(inputCount<3)return 0;
        int count=0;Vector3 previous=nearClipped[inputCount-1];double previousDepth=-(cameraInverse*previous).Z;
        if(!double.IsFinite(previousDepth))return 0;
        bool previousInside=previousDepth<=far;
        for(int index=0;index<inputCount;index++)
        {
            Vector3 current=nearClipped[index];double depth=-(cameraInverse*current).Z;
            if(!double.IsFinite(depth))return 0;
            bool inside=depth<=far;
            if(inside!=previousInside)
            {
                double t=(far-previousDepth)/(depth-previousDepth);
                if(!double.IsFinite(t))return 0;
                Vector3 intersection=previous.Lerp(current,(float)Math.Clamp(t,0,1));
                if(!intersection.IsFinite())return 0;
                output[count++]=intersection;
            }
            if(inside)output[count++]=current;
            previous=current;previousDepth=depth;previousInside=inside;
        }
        return count;
    }
    private bool TriangleInSelection(Control canvas,Rect2 rect,Vector3 a,Vector3 b,Vector3 c,
        Transform3D cameraInverse,bool perspective,float near,float far)
    {
        Span<Vector3> clipped=stackalloc Vector3[5];
        int count=ClipTriangleToDepthRange(a,b,c,cameraInverse,near,far,clipped);
        for(int index=1;index+1<count;index++)
        {
            Vector3 first=clipped[0],second=clipped[index],third=clipped[index+1];
            Vector2 pa=project(canvas,first),pb=project(canvas,second),pc=project(canvas,third);
            if(!pa.IsFinite()||!pb.IsFinite()||!pc.IsFinite()||
               !new Rect2(pa,Vector2.Zero).Expand(pb).Expand(pc).Intersects(rect,true))continue;
            foreach(var weights in TriangleBoxSamples(rect,pa,pb,pc))
                if(visible_point(canvas,ScreenWeightedPoint(first,second,third,weights,cameraInverse,perspective)))return true;
        }
        return false;
    }
    public void box_select(Control canvas, Rect2 rect, bool additive)
    {
        var session = canvas.Get("session").As<RefCounted>(); var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
        string mode = session.Get("mode").AsString();
        if (mode == "Object")
        {
            var selected = session.Get("selected").AsGodotArray<string>(); if (!additive) selected.Clear();
            var hidden = canvas.Get("preview_hidden").AsGodotDictionary();
            var evaluated=canvas.Get("evaluated").AsGodotDictionary();
            var visuals=canvas.Get("visuals").AsGodotDictionary();
            var camera=canvas.Get("camera").As<Camera3D>();rect=rect.Abs();
            var cameraInverse=camera.GlobalTransform.AffineInverse();bool perspective=camera.Projection!=Camera3D.ProjectionType.Orthogonal;
            foreach (var item in lookup.Values)
            {
                string id = item.Get("id").AsString(); var mesh = item.Get("mesh").As<Resource>();
                if (hidden.ContainsKey(id) || !ModelDocumentOperations.Accessible(lookup, item, true)) continue;
                if(mesh==null)
                {
                    // Armatures, hierarchy points and other non-mesh nodes
                    // still have an editable origin. Include it in object
                    // selection so they can be selected and parented without
                    // relying on the hierarchy panel.
                    Vector3 origin=ModelDocumentOperations.WorldTransform(lookup,item).Origin;
                    if(origin.IsFinite()&&!camera.IsPositionBehind(origin))
                    {
                        Vector2 point=project(canvas,origin);
                        if(point.IsFinite()&&rect.HasPoint(point)&&visible_point(canvas,origin)&&!selected.Contains(id))selected.Add(id);
                    }
                    continue;
                }
                if(visuals.TryGetValue(id,out var visualValue)&&visualValue.AsGodotObject() is MeshInstance3D visual&&
                   GodotObject.IsInstanceValid(visual)&&visual.IsVisibleInTree()&&visual.Mesh is ArrayMesh rendered)
                {
                    TriangleMesh? triangles=null;Transform3D shapeTransform=visual.GlobalTransform;
                    bool useRendered=visual.Skin!=null&&PosedReferenceGeometry(canvas,item,visual,out triangles,out shapeTransform);
                    if(visual.Skin==null&&rendered.GetBlendShapeCount()>0)
                    {
                        triangles=TriangleMeshFor(rendered,visual,out bool shaped);
                        useRendered=shaped;
                    }
                    if(useRendered)
                    {
                        bool shapeHit=false;
                        if(triangles!=null)
                        {
                            var faces=triangles.GetFaces();
                            for(int index=0;index+2<faces.Length&&!shapeHit;index+=3)
                            {
                                Vector3 a=shapeTransform*faces[index],b=shapeTransform*faces[index+1],c=shapeTransform*faces[index+2];
                                shapeHit=TriangleInSelection(canvas,rect,a,b,c,cameraInverse,perspective,camera.Near,camera.Far);
                            }
                        }
                        if(shapeHit&&!selected.Contains(id))selected.Add(id);
                        continue;
                    }
                }
                if(evaluated.TryGetValue(id,out var displayed)&&displayed.VariantType==Variant.Type.Object&&
                    displayed.AsGodotObject() is Resource displayMesh&&!displayMesh.HasMeta("boolean_error"))mesh=displayMesh;
                var data=new ModelMeshOperations.Snapshot(mesh);if(data.Vertices.Length==0)continue;
                var transform=DisplayedTransform(canvas,item,lookup);
                var world=new Vector3[data.Vertices.Length];var screen=new Vector2[data.Vertices.Length];var inFront=new bool[data.Vertices.Length];
                Rect2 projectedBounds=default;bool hasBounds=false,requiresClipping=false;
                for(int i=0;i<world.Length;i++)
                {
                    world[i]=transform*data.Vertices[i];
                    if(!world[i].IsFinite())continue;
                    float depth=-(cameraInverse*world[i]).Z;
                    if(depth<camera.Near||depth>camera.Far){requiresClipping=true;continue;}
                    screen[i]=project(canvas,world[i]);inFront[i]=screen[i].IsFinite();
                    if(inFront[i]){projectedBounds=hasBounds?projectedBounds.Expand(screen[i]):new Rect2(screen[i],Vector2.Zero);hasBounds=true;}
                }
                if(!requiresClipping&&(!hasBounds||!projectedBounds.Intersects(rect,true)))continue;
                bool hit=false;
                for(int faceIndex=0;faceIndex<data.Faces.Length&&!hit;faceIndex++)
                {
                    var face=data.Faces[faceIndex];Rect2 faceBounds=default;bool hasFaceBounds=false,faceClipped=false;
                    foreach(int vertex in face)if((uint)vertex<(uint)screen.Length&&inFront[vertex])
                    {faceBounds=hasFaceBounds?faceBounds.Expand(screen[vertex]):new Rect2(screen[vertex],Vector2.Zero);hasFaceBounds=true;}
                    else faceClipped=true;
                    if(!faceClipped&&(!hasFaceBounds||!faceBounds.Intersects(rect,true)))continue;
                    var triangles=data.Triangles(faceIndex);
                    for(int index=0;index+2<triangles.Length&&!hit;index+=3)
                    {
                        int ia=face[triangles[index]],ib=face[triangles[index+1]],ic=face[triangles[index+2]];
                        if(inFront[ia]&&inFront[ib]&&inFront[ic])
                        {
                            Vector2 a=screen[ia],b=screen[ib],c=screen[ic];
                            if(!new Rect2(a,Vector2.Zero).Expand(b).Expand(c).Intersects(rect,true))continue;
                            foreach(var weights in TriangleBoxSamples(rect,a,b,c))
                                if(visible_point(canvas,ScreenWeightedPoint(world[ia],world[ib],world[ic],weights,cameraInverse,perspective)))
                                {hit=true;break;}
                        }
                        else hit=TriangleInSelection(canvas,rect,world[ia],world[ib],world[ic],cameraInverse,perspective,camera.Near,camera.Far);
                    }
                }
                if(hit&&!selected.Contains(id))selected.Add(id);
            }
        }
        else
        {
            var item = session.Call("primary").As<Resource>(); var mesh = item == null ? null : EditableDisplayMesh(canvas, item); if (mesh == null) return;
            if(!ModelDocumentOperations.Accessible(lookup,item,true))return;
            var data = new ModelMeshOperations.Snapshot(mesh); Transform3D transform = DisplayedTransform(canvas, item!, lookup);
            var elements = additive ? session.Get("elements").AsInt32Array().ToList() : new List<int>(); var selected = new HashSet<int>(elements);
            var camera=canvas.Get("camera").As<Camera3D>();rect=rect.Abs();
            var cameraInverse=camera.GlobalTransform.AffineInverse();bool perspective=camera.Projection!=Camera3D.ProjectionType.Orthogonal;
            var worldPoints=new Vector3[data.Vertices.Length];var projected=new Vector2[data.Vertices.Length];var inFront=new bool[data.Vertices.Length];
            for(int i=0;i<data.Vertices.Length;i++)
            {
                var point=transform*data.Vertices[i];worldPoints[i]=point;
                float depth=-(cameraInverse*point).Z;
                if(!point.IsFinite()||depth<camera.Near||depth>camera.Far)continue;
                projected[i]=project(canvas,point);inFront[i]=projected[i].IsFinite();
            }
            if(mode=="Vertex")
            {
                for(int i=0;i<data.Vertices.Length;i++)
                    if(inFront[i]&&rect.HasPoint(projected[i])&&visible_point(canvas,worldPoints[i])&&selected.Add(i))elements.Add(i);
            }
            else if(mode=="Edge")
            {
                var edges=ModelGeometryOperations.Edges(data.Faces);
                for(int i=0;i<edges.Count;i++)
                {
                    var edge=edges[i];
                    Vector3 a=worldPoints[edge.A],b=worldPoints[edge.B];Vector2 pa,pb;
                    if(inFront[edge.A]&&inFront[edge.B]){pa=projected[edge.A];pb=projected[edge.B];}
                    else
                    {
                        if(!ClipSegmentToDepthRange(ref a,ref b,cameraInverse,camera.Near,camera.Far))continue;
                        pa=project(canvas,a);pb=project(canvas,b);
                        if(!pa.IsFinite()||!pb.IsFinite())continue;
                    }
                    if(!new Rect2(pa,pb-pa).Abs().Intersects(rect,true))continue;
                    foreach(float t in SegmentBoxSamples(rect,pa,pb))
                        if(visible_point(canvas,ScreenWeightedPoint(a,b,Vector3.Zero,new Vector3(1-t,t,0),cameraInverse,perspective))){if(selected.Add(i))elements.Add(i);break;}
                }
            }
            else if(mode=="Face")
            {
                for(int faceIndex=0;faceIndex<data.Faces.Length;faceIndex++)
                {
                    var face=data.Faces[faceIndex];var triangles=data.Triangles(faceIndex);bool hit=false;
                    for(int index=0;index+2<triangles.Length&&!hit;index+=3)
                    {
                        int ia=face[triangles[index]],ib=face[triangles[index+1]],ic=face[triangles[index+2]];
                        if(inFront[ia]&&inFront[ib]&&inFront[ic])
                        {
                            Vector3 a=worldPoints[ia],b=worldPoints[ib],c=worldPoints[ic];Vector2 pa=projected[ia],pb=projected[ib],pc=projected[ic];
                            if(!new Rect2(pa,Vector2.Zero).Expand(pb).Expand(pc).Intersects(rect,true))continue;
                            foreach(var weights in TriangleBoxSamples(rect,pa,pb,pc))
                                if(visible_point(canvas,ScreenWeightedPoint(a,b,c,weights,cameraInverse,perspective))){hit=true;break;}
                        }
                        else hit=TriangleInSelection(canvas,rect,worldPoints[ia],worldPoints[ib],worldPoints[ic],cameraInverse,perspective,camera.Near,camera.Far);
                    }
                    if(hit&&selected.Add(faceIndex))elements.Add(faceIndex);
                }
            }
            session.Set("elements", elements.ToArray());
        }
        session.EmitSignal("changed");
    }
    internal static int[] SelectedForViewport(RefCounted session) => session is KiwiModelSession native
        ? native.SelectedVerticesForEdit() : session.Call("selected_vertices").AsInt32Array();

    public Settings geometry(Control canvas)
    {
        var session = canvas.Get("session").As<RefCounted>(); var item = session.Call("primary").As<Resource>();
        if (item == null || canvas.Get("sculpt").AsString().Length > 0) return new();
        var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>()); if (!ModelDocumentOperations.Accessible(lookup, item, true)) return new();
        // Rigid attachments can be displaced by the current bone pose even in
        // Object mode; their handles must follow the visible attachment.
        Transform3D transform = DisplayedTransform(canvas, item, lookup); Vector3 pivot = transform * item.Get("pivot").AsVector3();
        var mesh = EditableDisplayMesh(canvas, item);
        if (session.Get("mode").AsString() != "Object" && mesh == null) return new();
        if (session.Get("mode").AsString() != "Object" && mesh != null)
        {
            int[] indices = SelectedForViewport(session); if (indices.Length == 0) return new();
            Vector3[] vertices = mesh.Get("vertices").AsVector3Array(); pivot = Vector3.Zero;
            foreach (int index in indices) pivot += transform * vertices[index] / indices.Length;
        }
        Basis basis = canvas.Get("local_axes").AsBool() ? transform.Basis.Orthonormalized() : Basis.Identity;
        return GizmoAt(canvas, pivot, basis, 85);
    }

    internal Settings GizmoAt(Control canvas, Vector3 pivot, Basis basis, float size)
    {
        var camera = canvas.Get("camera").As<Camera3D>();
        if (camera.IsPositionBehind(pivot)) return new();
        float depth = -(camera.GlobalTransform.AffineInverse() * pivot).Z;
        float length = camera.ProjectPosition(camera.UnprojectPosition(pivot) + new Vector2(size, 0), depth).DistanceTo(pivot);
        var axes = new Godot.Collections.Array<Vector3> { basis.X, basis.Y, basis.Z }; var ends = new Vector2[3]; var rings = new Godot.Collections.Array<Vector2[]>();
        for (int i = 0; i < 3; i++)
        {
            ends[i] = project(canvas, pivot + axes[i] * length); var ring = new Vector2[65];
            for (int j = 0; j < ring.Length; j++) { float angle = Mathf.Tau * j / 64; ring[j] = project(canvas, pivot + (axes[(i + 1) % 3] * Mathf.Cos(angle) + axes[(i + 2) % 3] * Mathf.Sin(angle)) * length); }
            rings.Add(ring);
        }
        return new Settings { ["pivot"] = pivot, ["center"] = project(canvas, pivot), ["length"] = length, ["axes"] = axes, ["ends"] = ends, ["rings"] = rings };
    }
    public int handle_at(Control canvas, Vector2 point, Settings data) =>
        HandleAt(point, data, canvas.Get("tool").AsString() == "Rotate");

    internal static int HandleAt(Vector2 point, Settings data, bool rotate)
    {
        if (data.Count == 0) return -2; Vector2 center = data["center"].AsVector2();
        if (!rotate && point.DistanceTo(center) < 9) return -1;
        float best = 9; int index = -2; var rings = data["rings"].AsGodotArray(); var ends = data["ends"].AsVector2Array();
        for (int i = 0; i < 3; i++)
        {
            if (rotate)
            {
                var ring = rings[i].AsVector2Array(); for (int j = 0; j < ring.Length - 1; j++) { float d = point.DistanceTo(Geometry2D.GetClosestPointToSegment(point, ring[j], ring[j + 1])); if (d < best) { best = d; index = i; } }
            }
            else
            {
                if (center.DistanceTo(ends[i]) < 15) continue; float d = point.DistanceTo(Geometry2D.GetClosestPointToSegment(point, center.Lerp(ends[i], .25f), ends[i])); if (d < best) { best = d; index = i; }
            }
        }
        return index;
    }
}
