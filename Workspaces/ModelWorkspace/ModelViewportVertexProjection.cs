using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ModelViewportInput
{
    private static bool SourceUsedVertices(Godot.Collections.Array arrays,int count,out bool[]? used)
    {
        used=null;
        if(arrays.Count<=(int)Mesh.ArrayType.Index)return false;
        var value=arrays[(int)Mesh.ArrayType.Index];
        if(value.VariantType==Variant.Type.Nil)return true;
        if(value.VariantType!=Variant.Type.PackedInt32Array)return false;
        var indices=value.AsInt32Array();if(indices.Length==0)return true;
        used=new bool[count];
        foreach(int index in indices){if((uint)index>=(uint)count)return false;used[index]=true;}
        return true;
    }
    internal static bool ProjectionSkinFrames(KiwiRigBinding binding,Skeleton3D skeleton,Skin skin,
        Vector3[] vertices,IEnumerable<int> selected,out Dictionary<int,Transform3D> frames)
    {
        frames=new Dictionary<int,Transform3D>();
        // Most meshes have one editable vertex per position. A separate List
        // for every position is expensive on large skins; keep the selected
        // indices compact and map duplicate positions back in a final pass.
        int[] selectedIndices=selected.Distinct().ToArray();
        var wanted=new HashSet<Vector3>();
        foreach(int index in selectedIndices)
        {
            if((uint)index>=(uint)vertices.Length||!vertices[index].IsFinite())return false;
            wanted.Add(vertices[index]);
        }
        if(!ProjectionSkinFramesByPosition(binding,skeleton,skin,wanted,out var found))return false;
        foreach(int index in selectedIndices)
        {
            if(!found.TryGetValue(vertices[index],out var frame))return false;
            frames[index]=frame;
        }
        return true;
    }
    internal static bool ProjectionSkinFramesByPosition(KiwiRigBinding binding,Skeleton3D skeleton,Skin skin,
        HashSet<Vector3> wanted,out Dictionary<Vector3,Transform3D> found)
    {
        found=new Dictionary<Vector3,Transform3D>();
        if(!GodotObject.IsInstanceValid(skeleton)||!skeleton.IsInsideTree()||
            binding.source_mesh is not ArrayMesh source||binding.influence_count is not (4 or 8)||
            binding.indices.Count!=source.GetSurfaceCount()||binding.weights.Count!=source.GetSurfaceCount())return false;
        var boneFrames=new Transform3D[binding.bone_ids.Length];
        if(skin.GetBindCount()!=boneFrames.Length)return false;
        for(int slot=0;slot<boneFrames.Length;slot++)
        {
            int bone=skin.GetBindBone(slot);if(bone<0||bone>=skeleton.GetBoneCount())return false;
            boneFrames[slot]=skeleton.GetBoneGlobalPose(bone)*skin.GetBindPose(slot)*binding.mesh_to_rig;
            if(!boneFrames[slot].IsFinite())return false;
        }
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            var arrays=source.SurfaceGetArrays(surface);
            if(arrays.Count<=(int)Mesh.ArrayType.Vertex||arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)return false;
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if(!SourceUsedVertices(arrays,points.Length,out var used))return false;
            var ids=binding.indices[surface];var amounts=binding.weights[surface];
            if((long)points.Length*binding.influence_count!=ids.LongLength||ids.Length!=amounts.Length)return false;
            for(int vertex=0;vertex<points.Length;vertex++)
            {
                Vector3 point=points[vertex];if(used!=null&&!used[vertex]||!wanted.Contains(point))continue;
                if(RigBindingGeometry.VertexWeightError(ids,amounts,binding.influence_count,boneFrames.Length,vertex)!=null)return false;
                Vector3 x=Vector3.Zero,y=Vector3.Zero,z=Vector3.Zero,origin=Vector3.Zero;double total=0;
                for(int influence=0;influence<binding.influence_count;influence++)
                {
                    int offset=vertex*binding.influence_count+influence;float weight=amounts[offset];if(weight<=0)continue;
                    var pose=boneFrames[ids[offset]];x+=pose.Basis.X*weight;y+=pose.Basis.Y*weight;z+=pose.Basis.Z*weight;origin+=pose.Origin*weight;total+=weight;
                }
                if(!double.IsFinite(total)||total<=0)return false;
                float inverse=(float)(1/total);var frame=new Transform3D(new Basis(x*inverse,y*inverse,z*inverse),origin*inverse);
                if(!RigBindingGeometry.ValidTransform(frame)||(found.TryGetValue(point,out var previous)&&previous!=frame))return false;
                found[point]=frame;
            }
        }
        return found.Count==wanted.Count;
    }
    internal static bool ProjectionBlendOffsets(ArrayMesh source,Vector3[] vertices,IEnumerable<int> selected,float[] weights,
        out Dictionary<int,Vector3> offsets)
    {
        offsets=new Dictionary<int,Vector3>();
        int[] selectedIndices=selected.Distinct().ToArray();
        var wanted=new HashSet<Vector3>();
        foreach(int index in selectedIndices)
        {
            if((uint)index>=(uint)vertices.Length||!vertices[index].IsFinite())return false;
            wanted.Add(vertices[index]);
        }
        if(!ProjectionBlendOffsetsByPosition(source,wanted,weights,out var found))return false;
        foreach(int index in selectedIndices)
        {
            if(!found.TryGetValue(vertices[index],out var delta))return false;
            offsets[index]=delta;
        }
        return true;
    }
    internal static bool ProjectionBlendOffsetsByPosition(ArrayMesh source,HashSet<Vector3> wanted,float[] weights,
        out Dictionary<Vector3,Vector3> found)
    {
        found=new Dictionary<Vector3,Vector3>();
        if(weights.Length!=source.GetBlendShapeCount()||weights.Any(weight=>!float.IsFinite(weight)))return false;
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            var arrays=source.SurfaceGetArrays(surface);
            if(arrays.Count<=(int)Mesh.ArrayType.Vertex||arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)return false;
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if(!SourceUsedVertices(arrays,points.Length,out var used))return false;
            var selectedSource=new List<int>();
            for(int vertex=0;vertex<points.Length;vertex++)if((used==null||used[vertex])&&wanted.Contains(points[vertex]))selectedSource.Add(vertex);
            if(selectedSource.Count==0)continue;
            var deltas=new Vector3[selectedSource.Count];var shapes=source.SurfaceGetBlendShapeArrays(surface);
            if(shapes.Count!=weights.Length)return false;
            for(int shape=0;shape<weights.Length;shape++)
            {
                if(weights[shape]==0)continue;
                var shapeArrays=shapes[shape];if(shapeArrays.Count<=(int)Mesh.ArrayType.Vertex)return false;
                var value=shapeArrays[(int)Mesh.ArrayType.Vertex];
                if(value.VariantType==Variant.Type.Nil)continue;
                if(value.VariantType!=Variant.Type.PackedVector3Array)return false;
                var target=value.AsVector3Array();if(target.Length!=points.Length)return false;
                for(int selectedIndex=0;selectedIndex<selectedSource.Count;selectedIndex++)
                {
                    int vertex=selectedSource[selectedIndex];
                    deltas[selectedIndex]+=(source.BlendShapeMode==Mesh.BlendShapeMode.Relative?target[vertex]:target[vertex]-points[vertex])*weights[shape];
                }
            }
            for(int selectedIndex=0;selectedIndex<selectedSource.Count;selectedIndex++)
            {
                var point=points[selectedSource[selectedIndex]];var delta=deltas[selectedIndex];
                if(!delta.IsFinite()||(found.TryGetValue(point,out var previous)&&previous!=delta))return false;
                found[point]=delta;
            }
        }
        return found.Count==wanted.Count;
    }
    private static Vector3[] RetopologyVertexNormals(KiwiModelMesh mesh,Vector3[]? positions=null)
    {
        positions??=mesh.vertices;
        var normals = new Vector3[positions.Length];
        var sumX=new double[normals.Length];var sumY=new double[normals.Length];var sumZ=new double[normals.Length];
        foreach (int[] face in mesh.faces)
        {
            if (face.Length < 3) continue;
            int originIndex = face[0];
            if ((uint)originIndex >= (uint)positions.Length) continue;
            Vector3 origin = positions[originIndex];
            if (!origin.IsFinite()) continue;
            double normalX = 0, normalY = 0, normalZ = 0;
            for (int corner = 1; corner + 1 < face.Length; corner++)
            {
                int current = face[corner], next = face[corner + 1];
                if ((uint)current >= (uint)positions.Length || (uint)next >= (uint)positions.Length) continue;
                Vector3 a = positions[current], b = positions[next];
                if (!a.IsFinite() || !b.IsFinite()) continue;
                double ax=(double)a.X-origin.X,ay=(double)a.Y-origin.Y,az=(double)a.Z-origin.Z;
                double bx=(double)b.X-origin.X,by=(double)b.Y-origin.Y,bz=(double)b.Z-origin.Z;
                normalX+=ay*bz-az*by;normalY+=az*bx-ax*bz;normalZ+=ax*by-ay*bx;
            }
            if(!double.IsFinite(normalX)||!double.IsFinite(normalY)||!double.IsFinite(normalZ))continue;
            foreach(int vertex in face)
            {
                if((uint)vertex >= (uint)normals.Length)continue;
                sumX[vertex]+=normalX;sumY[vertex]+=normalY;sumZ[vertex]+=normalZ;
            }
        }
        for(int index=0;index<normals.Length;index++)
        {
            // Normalize in double precision. Fixed area thresholds and float
            // accumulation made small but valid surfaces lose their normals,
            // forcing a view-ray fallback during retopology refits.
            double x=sumX[index],y=sumY[index],z=sumZ[index];
            double magnitude=Math.Sqrt(x*x+y*y+z*z);
            if(double.IsFinite(magnitude)&&magnitude>0)
                normals[index]=new Vector3((float)(x/magnitude),(float)(y/magnitude),(float)(z/magnitude));
        }
        return normals;
    }

    private static bool ProjectVerticesInput(KiwiModelViewport canvas, InputEvent input, bool refit = false)
    {
        void Stop()
        {
            canvas._create = "";
            canvas.EmitSignal("gesture_finished");
            canvas.overlay.QueueRedraw();
        }

        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape })
        {
            Stop();
            return true;
        }
        bool useSaved = refit && input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter or Key.KpEnter };
        var click = input as InputEventMouseButton;
        if (!useSaved && click is not { Pressed: true, ButtonIndex: MouseButton.Left }) return true;
        if (canvas.session is not { } session || session.mode != (refit ? "Object" : "Vertex") || session.primary() is not
                { mesh: { } mesh } component ||
            (refit ? mesh.vertices.Length is < 1 or > 4096 ||
                     !component.parameters.GetValueOrDefault("retopology_surface", false).AsBool() ||
                     component.binding != null || component.skin_mesh != null
                   : session.elements.Length is < 1 or > 512 ||
                     component.binding == null && component.skin_mesh != null))
        {
            canvas.EmitSignal("notice", refit ? "Select an unbound retopology object with up to 4,096 vertices." :
                "Select 1 to 512 vertices on an editable mesh with an adopted skin.");
            Stop();
            return true;
        }
        var lookup = ModelDocumentOperations.Lookup(session.document);
        if (!ModelDocumentOperations.Accessible(lookup, component, true))
        {
            Stop();
            return true;
        }
        var excluded = new Godot.Collections.Array<string>(lookup.Keys.Where(id =>
            id == component.id || ModelDocumentOperations.Descendant(lookup, id, component.id)));
        if (useSaved && canvas.Get("_pending_sync").AsBool()) canvas.Call("sync");
        using var hit = useSaved ? null : canvas.pick_reference(click!.Position, excluded);
        string referenceId = useSaved ? component.parameters.GetValueOrDefault("retopology_reference", "").AsString() :
            hit is { Count: > 0 } ? hit["id"].AsString() : "";
        using var visuals = canvas.Get("visuals").AsGodotDictionary();
        if (referenceId.Length == 0 || excluded.Contains(referenceId) ||
            !lookup.TryGetValue(referenceId, out var referenceComponent) ||
            !ModelDocumentOperations.Accessible(lookup, referenceComponent, false) ||
            !visuals.TryGetValue(referenceId, out var visual) ||
            visual.As<MeshInstance3D>() is not { Mesh: { } } reference ||
            !reference.IsVisibleInTree())
        {
            canvas.EmitSignal("notice", useSaved ? "The saved reference is unavailable. Click a visible reference to replace it." :
                "Click a visible reference mesh on another component.");
            return true;
        }
        using var ownedProjection = reference.Skin==null?ModelViewportPicking.ReferenceTriangles(reference):null;
        TriangleMesh? projectionMesh=ownedProjection;
        var referencePose=reference.GlobalTransform;
        if(reference.Skin!=null&&!ModelViewportPicking.PosedReferenceGeometry(canvas,referenceComponent,reference,out projectionMesh,out referencePose))
        {
            projectionMesh=referenceComponent is KiwiModelComponent { binding:null,skin_mesh:{ } imported,skin:{ } importedSkin } &&
                imported==reference.Mesh&&importedSkin==reference.Skin ? canvas.ImportedSkinTriangles(reference) : null;
            referencePose=reference.GlobalTransform;
            if(projectionMesh==null)
            {
                canvas.EmitSignal("notice","The posed reference cannot be matched safely. Use a compatible bound mesh or show its rest pose.");
                return true;
            }
        }
        if(projectionMesh==null){canvas.EmitSignal("notice","The reference has no usable triangle surface.");return true;}
        Dictionary<int,Vector3>? blendOffsets=null;
        if(visuals.TryGetValue(component.id,out var sourceValue)&&sourceValue.As<MeshInstance3D>() is { Mesh: ArrayMesh sourceMesh } sourceNode)
        {
            var weights=new float[sourceMesh.GetBlendShapeCount()];
            for(int shape=0;shape<weights.Length;shape++)weights[shape]=sourceNode.GetBlendShapeValue(shape);
            if(weights.Any(weight=>weight!=0))
            {
                if(component.geometry_source is not ArrayMesh source||source.GetBlendShapeCount()!=weights.Length||
                    component.binding!=null&&component.binding.source_mesh!=source||
                    Enumerable.Range(0,weights.Length).Any(index=>source.GetBlendShapeName(index)!=sourceMesh.GetBlendShapeName(index))||
                    !ProjectionBlendOffsets(source,mesh.vertices,refit?Enumerable.Range(0,mesh.vertices.Length):session.elements,weights,out blendOffsets))
                {
                    canvas.EmitSignal("notice","The source blend shapes cannot be matched uniquely to its editable vertices.");
                    return true;
                }
            }
        }
        var sourcePose = ModelDocumentOperations.WorldTransform(lookup, component);
        Dictionary<int,Transform3D>? skinFrames=null;
        if (component.binding is { rigid_bone_id.Length: > 0 })
        {
            // A rigid attachment follows its bone, so the component's rest
            // transform alone does not describe the visible posed geometry.
            if (!visuals.TryGetValue(component.id, out var sourceVisual) ||
                sourceVisual.As<MeshInstance3D>() is not { } rigidVisual || !rigidVisual.IsVisibleInTree())
            {
                canvas.EmitSignal("notice", "The rigid mesh preview is unavailable for projection.");
                return true;
            }
            sourcePose = rigidVisual.GlobalTransform;
        }
        else if (component.binding is { rigid_bone_id.Length: 0 } softBinding)
        {
            if (!visuals.TryGetValue(component.id, out var sourceVisual) ||
                sourceVisual.As<MeshInstance3D>() is not { } softVisual || !softVisual.IsVisibleInTree() ||
                softVisual.GetNodeOrNull<Skeleton3D>(softVisual.Skeleton) is not { } skeleton ||
                !lookup.TryGetValue(component.skeleton_id,out var rawRig) || rawRig is not KiwiModelComponent rig ||
                !ModelViewportPicking.CanonicalSkin(softBinding,rig,softVisual.Skin))
            {
                canvas.EmitSignal("notice", "The skin preview is unavailable for projection.");
                return true;
            }
            if(!rig.is_skeleton||softBinding.validate(rig).Length>0||
                !ProjectionSkinFrames(softBinding,skeleton,softVisual.Skin!,mesh.vertices,session.elements,out skinFrames))
            {
                canvas.EmitSignal("notice", "The posed skin cannot be mapped uniquely to the selected editable vertices.");
                return true;
            }
            sourcePose = softVisual.GlobalTransform;
        }
        static bool Invertible(Transform3D pose)
        {
            double determinant=pose.Basis.Determinant();
            double volume=(double)pose.Basis.X.Length()*pose.Basis.Y.Length()*pose.Basis.Z.Length();
            return pose.IsFinite()&&double.IsFinite(determinant)&&double.IsFinite(volume)&&volume>0&&
                Math.Abs(determinant)>volume*1e-7;
        }
        if (!Invertible(sourcePose) || !Invertible(referencePose))
        {
            canvas.EmitSignal("notice", "Projection needs a valid transform on both meshes.");
            return true;
        }
        var toSource = sourcePose.AffineInverse() * referencePose;
        var toReference = referencePose.AffineInverse();
        var vertices = (Vector3[])mesh.vertices.Clone();
        var previousFaceNormals = mesh.corner_normals.Count > 0
            ? ModelCornerNormalDeformation.CaptureFaceNormals(mesh, vertices) : Array.Empty<Vector3>();
        Vector3[]? displayedVertices=null;
        if(refit&&blendOffsets!=null)
        {
            displayedVertices=(Vector3[])mesh.vertices.Clone();
            foreach(var entry in blendOffsets)displayedVertices[entry.Key]+=entry.Value;
        }
        var vertexNormals = refit ? RetopologyVertexNormals(mesh,displayedVertices) : Array.Empty<Vector3>();
        var sourceNormalBasis = sourcePose.Basis.Inverse().Transposed();
        var camera = canvas.camera;
        int moved = 0, covered = 0;
        var indices = refit ? Enumerable.Range(0, vertices.Length) : session.elements.Distinct();
        foreach (int index in indices)
        {
            if (index < 0 || index >= vertices.Length) continue;
            Vector3 offset=blendOffsets!=null?blendOffsets[index]:Vector3.Zero;
            Transform3D frame=skinFrames!=null?skinFrames[index]:Transform3D.Identity;
            var world = sourcePose * (frame*(vertices[index]+offset));
            if (!world.IsFinite()) continue;
            Vector3 hitPosition = Vector3.Zero, hitNormal = Vector3.Zero;
            bool hasHit = false;
            double closestHit = double.PositiveInfinity;
            if (refit && index < vertexNormals.Length && !vertexNormals[index].IsZeroApprox())
            {
                Vector3 worldNormal = (sourceNormalBasis * vertexNormals[index]).Normalized();
                if (worldNormal.IsFinite() && !worldNormal.IsZeroApprox())
                {
                    Vector3 localOrigin = toReference * world;
                    // Avoid allocating a two-item array for every vertex; a
                    // refit may process several thousand vertices at once.
                    for (int directionIndex = 0; directionIndex < 2; directionIndex++)
                    {
                        float sign = directionIndex == 0 ? 1f : -1f;
                        Vector3 localDirection = (toReference.Basis * (worldNormal * sign)).Normalized();
                        if (!localOrigin.IsFinite() || !localDirection.IsFinite() || localDirection.IsZeroApprox()) continue;
                        using var normalHit = projectionMesh.IntersectRay(localOrigin, localDirection);
                        if (normalHit.Count == 0) continue;
                        Vector3 candidate = normalHit["position"].AsVector3();
                        Vector3 candidateWorld = referencePose * candidate;
                        double distance = world.DistanceSquaredTo(candidateWorld);
                        if (!candidate.IsFinite() || !double.IsFinite(distance) || distance >= closestHit) continue;
                        closestHit = distance;
                        hitPosition = candidate;
                        hitNormal = normalHit["normal"].AsVector3();
                        hasHit = true;
                    }
                }
            }
            // If the source has no usable normal or its normal misses the
            // reference, preserve the original view-ray projection behavior.
            if (!hasHit)
            {
                if (camera.IsPositionBehind(world)) continue;
                Vector2 pixel = camera.UnprojectPosition(world);
                var origin = toReference * camera.ProjectRayOrigin(pixel);
                var direction = (toReference.Basis * camera.ProjectRayNormal(pixel)).Normalized();
                if (!origin.IsFinite() || !direction.IsFinite() || direction.IsZeroApprox()) continue;
                using var viewHit = projectionMesh.IntersectRay(origin, direction);
                if (viewHit.Count == 0) continue;
                hitPosition = viewHit["position"].AsVector3();
                hitNormal = viewHit["normal"].AsVector3();
                hasHit = true;
            }
            if (!hasHit) continue;
            var position = frame.AffineInverse()*(toSource * hitPosition)-offset;
            if (refit && canvas.RetopologyOffset != 0)
            {
                var normal = (toReference.Basis.Transposed() * hitNormal).Normalized();
                position += sourcePose.Basis.Inverse() * (normal * canvas.RetopologyOffset);
            }
            if (!position.IsFinite()) continue;
            covered++;
            if (position == vertices[index]) continue;
            vertices[index] = position;
            moved++;
        }
        if (refit && covered != vertices.Length)
        {
            canvas.EmitSignal("notice", $"Only {covered} of {vertices.Length} vertices reached the reference. Change the view or project selected vertices.");
            return true;
        }
        bool referenceChanged = refit && component.parameters.GetValueOrDefault("retopology_reference", "").AsString() != referenceId;
        if (moved == 0 && !referenceChanged)
        {
            canvas.EmitSignal("notice", "No selected vertices reached a new point on that surface.");
            return true;
        }
        var projected = mesh.copy_mesh();
        projected.vertices = vertices;
        if (projected.validate() is { Length: > 0 } errors)
        {
            projected.Dispose();
            canvas.EmitSignal("notice", "Projection would damage the mesh. " + errors[0]);
            return true;
        }
        if (previousFaceNormals.Length > 0)
            ModelCornerNormalDeformation.FollowFaces(projected, previousFaceNormals, vertices, mesh.vertices);
        if (component.geometry_source is ArrayMesh || component.binding != null)
        {
            // Rebuild the imported surfaces and shape targets against the old
            // topology before committing; cancel if correspondence is unsafe.
            session.Call("begin");
            try
            {
                // Beginning a gesture can cancel another pending edit and
                // restore the document. Do not mutate a detached component.
                if (session.primary() != component)
                {
                    session.Call("cancel");
                    projected.Dispose();
                    canvas.EmitSignal("notice", "The selection changed; project the vertices again.");
                    return true;
                }
                var source = session.Get("_gesture").AsGodotDictionary()["document"].As<Resource>();
                component.mesh = projected;
                component.generator = "";
                if (refit) component.parameters["retopology_reference"] = referenceId;
                string method = component.binding is { rigid_bone_id.Length: > 0 } ? "complete_rigid_vertex_transform" :
                    component.binding != null ? "complete_weighted_vertex_transform" : "complete_imported_morph_vertex_transform";
                string error = session.Call(method, source).AsString();
                if (error.Length > 0)
                {
                    session.Call("cancel");
                    canvas.EmitSignal("notice", error);
                    return true;
                }
                session.Call("commit", refit ? "Refit retopology mesh" : "Project vertices to surface");
            }
            catch (Exception error)
            {
                session.Call("cancel");
                canvas.EmitSignal("notice", "Projection was canceled: " + error.Message);
                return true;
            }
        }
        else session.action(refit ? "Refit retopology mesh" : "Project vertices to surface", Callable.From(() =>
        {
            component.mesh = projected;
            component.generator = "";
            if (refit) component.parameters["retopology_reference"] = referenceId;
        }));
        Stop();
        canvas.EmitSignal("notice", $"Projected {moved} vertices.");
        return true;
    }
}
