using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

public partial class ModelSessionEdits
{
    private readonly ModelImportedShading _importedShading = new();
    internal static bool HasActiveModifiers(KiwiModelComponent item) =>
        item.modifiers.Any(modifier => modifier.GetValueOrDefault("enabled", true).AsBool());
    // In vertex mode split the edges incident to the selected vertices.
    // Resolve their indices in the same first-seen order as Edges(), without
    // changing the session selection before the undo snapshot is captured.
    private static int[] VertexSubdivisionEdges(Resource mesh,int[] selected)
    {
        using var rawFaces=mesh.Get("faces").AsGodotArray();
        if(mesh.Get("vertices").AsVector3Array().Length>200000)return Array.Empty<int>();
        long corners=0;
        foreach(var raw in rawFaces){corners+=raw.AsInt32Array().Length;if(corners>500000)return Array.Empty<int>();}
        var wanted=selected.ToHashSet();
        var seen=new HashSet<(int,int)>();var result=new List<int>();
        int edgeIndex=0;
        foreach(var raw in rawFaces)
        {
            var face=raw.AsInt32Array();
            for(int i=0;i<face.Length;i++)
            {
                int a=face[i],b=face[(i+1)%face.Length];
                if(!seen.Add((Math.Min(a,b),Math.Max(a,b))))continue;
                if(wanted.Contains(a)||wanted.Contains(b))result.Add(edgeIndex);
                edgeIndex++;
            }
        }
        return result.ToArray();
    }

    private string SubdivideBudgetError(Resource mesh, string mode, int[] selected)
    {
        const long MaxGeneratedCorners = 500_000;
        const long MaxGeneratedVertices = 200_000;
        var sourceVertices = mesh.Get("vertices").AsVector3Array();
        var rawFaces = mesh.Get("faces").AsGodotArray();
        long sourceCorners = 0;
        foreach (var raw in rawFaces) sourceCorners += raw.AsInt32Array().Length;
        if (sourceVertices.Length > MaxGeneratedVertices || sourceCorners > MaxGeneratedCorners)
            return $"Subdivide input exceeds the interactive topology budget ({MaxGeneratedVertices:N0} vertices / {MaxGeneratedCorners:N0} face corners). Reduce or split the source mesh first.";

        long generatedCorners = 0, generatedVertices = sourceVertices.Length;
        var selectedSet = new HashSet<int>(selected);
        var split = new HashSet<(int A, int B)>();
        if (mode == "Edge" && selected.Length > 0)
        {
            // Match the edge ordering used by ModelGeometryOperations.Edges
            // without materializing its per-edge Godot dictionaries/lists.
            var seenEdges = new HashSet<(int A, int B)>();
            int edgeIndex = 0;
            foreach (var raw in rawFaces)
            {
                int[] face = raw.AsInt32Array();
                for (int corner = 0; corner < face.Length; corner++)
                {
                    int a = face[corner], b = face[(corner + 1) % face.Length];
                    var key = (Math.Min(a, b), Math.Max(a, b));
                    if (seenEdges.Add(key) && selectedSet.Contains(edgeIndex++)) split.Add(key);
                }
            }
            generatedVertices += split.Count;
        }
        else
        {
            bool fullSubdivision = mode != "Face" || selected.Length == 0;
            for (int faceIndex = 0; faceIndex < rawFaces.Count; faceIndex++)
            {
                int[] face = rawFaces[faceIndex].AsInt32Array();
                bool selectedFace = fullSubdivision || selectedSet.Contains(faceIndex);
                if (!selectedFace) continue;
                for (int corner = 0; corner < face.Length; corner++)
                    split.Add((Math.Min(face[corner], face[(corner + 1) % face.Length]),
                        Math.Max(face[corner], face[(corner + 1) % face.Length])));
            }
            generatedVertices += split.Count;
            for (int faceIndex = 0; faceIndex < rawFaces.Count; faceIndex++)
            {
                int[] face = rawFaces[faceIndex].AsInt32Array();
                bool subdivideFace = fullSubdivision || selectedSet.Contains(faceIndex);
                if (subdivideFace)
                {
                    generatedCorners += (long)face.Length * 4;
                    generatedVertices++;
                }
                else
                {
                    generatedCorners += face.Length;
                    for (int corner = 0; corner < face.Length; corner++)
                    {
                        int a = face[corner], b = face[(corner + 1) % face.Length];
                        if (split.Contains((Math.Min(a, b), Math.Max(a, b)))) generatedCorners++;
                    }
                }
            }
        }
        if (mode == "Edge" && selected.Length > 0)
        {
            for (int faceIndex = 0; faceIndex < rawFaces.Count; faceIndex++)
            {
                int[] face = rawFaces[faceIndex].AsInt32Array();
                generatedCorners += face.Length;
                for (int corner = 0; corner < face.Length; corner++)
                {
                    int a = face[corner], b = face[(corner + 1) % face.Length];
                    if (split.Contains((Math.Min(a, b), Math.Max(a, b)))) generatedCorners++;
                }
            }
        }
        if (generatedCorners > MaxGeneratedCorners || generatedVertices > MaxGeneratedVertices)
            return $"Subdivide would exceed the interactive topology budget ({MaxGeneratedVertices:N0} vertices / {MaxGeneratedCorners:N0} face corners). Reduce the selection or subdivide in smaller steps.";
        return "";
    }

    public string remesh_active(RefCounted owner, int resolution)
    {
        if (resolution is < 16 or > 48)
            return "Automatic stroke remeshing is limited to resolution 48. Use the Voxel Remesh command for higher-resolution results.";
        if (owner is not KiwiModelSession session || session._gesture.Count == 0 ||
            Primary(session) is not KiwiModelComponent item || item.mesh is not KiwiModelMesh source)
            return "There is no active sculpt stroke to remesh.";
        if (item.binding != null || item.skin_mesh != null || item.is_skeleton || item.geometry_source != null || HasActiveModifiers(item))
            return "Automatic remeshing is unavailable for rig-bound, imported, or modifier-driven meshes. Use Object mode and Voxel Remesh after applying or detaching them.";
        string[] sourceErrors = _meshes.validate(source, true);
        if (sourceErrors.Length > 0) return "Sculpted mesh is invalid: " + sourceErrors[0];
        var result = _voxelRemesh.Build(source, resolution);
        if (result.Mesh is not KiwiModelMesh remeshed) return result.Error;
        string[] outputErrors = _meshes.validate(remeshed, true);
        if (outputErrors.Length > 0) return "Remesh rejected: " + outputErrors[0];
        item.mesh = remeshed;
        item.generator = "";
        item.geometry_source_hash = -1;
        session.elements = Array.Empty<int>();
        session.EmitSignal("changed");
        return "";
    }
    // RenderMesh groups faces in first-seen order and uses material 0 when
    // a face has no explicit material entry. Use the same rule for skin
    // transfer rather than treating a missing entry as a missing surface.
    private static int[] RenderedMaterialOrder(KiwiModelMesh mesh) =>
        Enumerable.Range(0,mesh.faces.Count).Select(face=>face<mesh.materials.Length?mesh.materials[face]:0).Distinct().ToArray();

    // Native render meshes are unindexed triangle corners in material /
    // face order. Validate the original stream before deriving exact IDs;
    // positions and UVs alone cannot distinguish separately painted seams.
    private static (int[][] Remaining,int[][] Extracted)? SeparationCorners(KiwiModelMesh original,ArrayMesh source,
        int[] materials,HashSet<int> selected)
    {
        if(materials.Length!=source.GetSurfaceCount())return null;
        var data=new ModelMeshOperations.Snapshot(original);
        var kept=new int[materials.Length][];var taken=new int[materials.Length][];
        var faceGroups=Enumerable.Range(0,data.Faces.Length)
            .GroupBy(face=>face<data.Materials.Length?data.Materials[face]:0).ToDictionary(group=>group.Key,group=>group.ToArray());
        for(int surface=0;surface<materials.Length;surface++)
        {
            using var arrays=source.SurfaceGetArrays(surface);
            if(source.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles||
                arrays[(int)Mesh.ArrayType.Index].AsInt32Array().Length!=0||!faceGroups.TryGetValue(materials[surface],out var faces))return null;
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var uv=arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            if(points.Length!=uv.Length)return null;
            var remain=new List<int>();var extract=new List<int>();int offset=0;
            foreach(int face in faces)
                foreach(int corner in data.Triangles(face))
                {
                    Vector2 expectedUv=face<data.Uv.Length?data.Uv[face][corner]:Vector2.Zero;
                    if(offset>=points.Length||points[offset]!=data.Vertices[data.Faces[face][corner]]||uv[offset]!=expectedUv)return null;
                    (selected.Contains(face)?extract:remain).Add(offset++);
                }
            if(offset!=points.Length)return null;
            kept[surface]=remain.ToArray();taken[surface]=extract.ToArray();
        }
        return (kept,taken);
    }

    public string separate_faces(RefCounted owner)
    {
        if(owner is not KiwiModelSession session||session.mode!="Face"||session.primary() is not { mesh: { } mesh } item)
            return "Select faces on an editable mesh to separate.";
        if(!session.document.editable_component(item))return "Make the mesh and its parents visible and unlocked first.";
        if(item.is_skeleton||item.growth!=null)return "Separate the mesh from its rig or growth component before splitting faces.";
        if(HasActiveModifiers(item))
            return "Apply or disable the active mesh modifiers before separating faces.";
        if(item.binding is { } shapeBinding && item.geometry_source is ArrayMesh shapeSource &&
            shapeBinding.source_mesh!=shapeSource)
            return shapeSource.GetBlendShapeCount()>0
                ? "Separating this skin cannot safely match its imported blend-shape source."
                : "Separating this binding cannot safely match its imported surface source.";
        if(item.skin_mesh!=null&&item.binding==null)return "Adopt the imported skin weights before separating faces.";
        var selected=new HashSet<int>(session.elements);
        if(selected.Count==0||selected.Any(face=>face<0||face>=mesh.faces.Count))return "Select valid faces to separate.";
        if(selected.Count==mesh.faces.Count)return "Leave at least one face on the original component.";
        var errors=mesh.validate(true);
        if(errors.Length>0)return "Cannot separate an invalid mesh: "+errors[0];

        var remaining=(KiwiModelMesh)_geometry.remove_faces(mesh,selected.ToArray());
        var extracted=(KiwiModelMesh)_geometry.remove_faces(mesh,Enumerable.Range(0,mesh.faces.Count).Where(face=>!selected.Contains(face)).ToArray());
        var owned=new List<GodotObject>{remaining,extracted};bool committed=false;
        try
        {
            foreach(var part in new[]{remaining,extracted})
            {
                errors=part.validate(false);
                if(errors.Length>0)return "The separated geometry is invalid: "+errors[0];
            }
            ArrayMesh? firstImported=null,secondImported=null;
            Godot.Collections.Array<Material>? firstMaterials=null,secondMaterials=null;
            int[]? firstImportedSurfaces=null,secondImportedSurfaces=null;
            var firstImportedCorners=new List<int[]>();var secondImportedCorners=new List<int[]>();
            if(item.geometry_source is ArrayMesh imported &&
                (item.binding==null || item.binding.source_mesh==imported))
            {
                bool hasShapes=imported.GetBlendShapeCount()>0;
                long sourceHash=GD.Hash(new Godot.Collections.Array {mesh.vertices,mesh.faces,mesh.uv,mesh.materials,mesh.corner_colors});
                if(item.geometry_source_hash!=sourceHash)
                {
                    return hasShapes
                        ?"The imported blend-shape source is stale; no faces were separated."
                        :"The imported mesh source is stale; no faces were separated so its surface attributes remain intact.";
                }
                else
                {
                    firstImported=_importedShading.RebuildWithCornerMap(imported,remaining,remaining.smooth,false,mesh,false,firstImportedCorners,allowRemovedFaces:true);
                    if(firstImported!=null)owned.Add(firstImported);
                    secondImported=_importedShading.RebuildWithCornerMap(imported,extracted,extracted.smooth,false,mesh,false,secondImportedCorners,allowRemovedFaces:true);
                    if(secondImported!=null)owned.Add(secondImported);
                    if(firstImported==null||secondImported==null)
                    {
                        return hasShapes
                            ? "Could not preserve the imported blend shapes and surface attributes on both pieces."
                            : "Could not preserve the imported surface attributes on both pieces.";
                    }
                    else
                    {
                        firstImportedSurfaces=remaining.materials.Distinct().OrderBy(index=>index).ToArray();
                        secondImportedSurfaces=extracted.materials.Distinct().OrderBy(index=>index).ToArray();
                        Godot.Collections.Array<Material>? RemapSurfaces(KiwiModelMesh part,ArrayMesh rebuilt)
                        {
                            int[] retained=part.materials.Distinct().OrderBy(index=>index).ToArray();
                            if(retained.Length!=rebuilt.GetSurfaceCount()||retained.Any(index=>index<0||index>=imported.GetSurfaceCount()))return null;
                            var materials=new Godot.Collections.Array<Material>();
                            foreach(int index in retained)
                                materials.Add(index<item.surface_materials.Count?item.surface_materials[index]:imported.SurfaceGetMaterial(index));
                            var mapping=retained.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
                            part.materials=part.materials.Select(index=>mapping[index]).ToArray();
                            return materials;
                        }
                        firstMaterials=RemapSurfaces(remaining,firstImported);
                        secondMaterials=RemapSurfaces(extracted,secondImported);
                        if(firstMaterials==null||secondMaterials==null)return "Could not remap the imported material surfaces on both pieces.";
                        for(int surface=0;surface<firstMaterials.Count;surface++)firstImported.SurfaceSetMaterial(surface,firstMaterials[surface]);
                        for(int surface=0;surface<secondMaterials.Count;surface++)secondImported.SurfaceSetMaterial(surface,secondMaterials[surface]);
                    }
                }
            }
            KiwiRigBinding? firstBinding=null,secondBinding=null;Skin? firstSkin=null,secondSkin=null;
            ArrayMesh? firstRender=null,secondRender=null;
            if(item.binding is { } donor)
            {
                var rig=session.document.component(item.skeleton_id);
                if(rig is not { is_skeleton:true })return "The bound armature is unavailable; no faces were separated.";
                if(donor.source_mesh is not ArrayMesh donorMesh)
                    return "The binding source cannot be separated safely.";
                if(donor.rigid_bone_id.Length>0)
                {
                    if(donorMesh.GetBlendShapeCount()>0&&(firstImported==null||secondImported==null))
                        return "The rigid binding's blend-shape source cannot be matched safely.";
                    firstBinding=donor.copy_binding();secondBinding=donor.copy_binding();
                    owned.Add(firstBinding);owned.Add(secondBinding);
                    var firstSource=firstImported??remaining.render_mesh(item.surface_materials);
                    var secondSource=secondImported??extracted.render_mesh(item.surface_materials);
                    if(firstImported==null)owned.Add(firstSource);if(secondImported==null)owned.Add(secondSource);
                    firstBinding.source_mesh=firstSource;secondBinding.source_mesh=secondSource;
                    firstBinding._topology=new Godot.Collections.Dictionary();secondBinding._topology=new Godot.Collections.Dictionary();
                    firstBinding.revision++;secondBinding.revision++;
                    if(firstBinding.validate(rig).Length>0||secondBinding.validate(rig).Length>0)
                        return "The rigid binding could not be preserved on both separated pieces.";
                }
                else
                {
                    if(item.geometry_source!=null && (firstImported==null||secondImported==null||donorMesh!=item.geometry_source))
                        return "This imported skin's source cannot be matched safely.";
                    if(donorMesh.GetBlendShapeCount()>0&&(firstImported==null||secondImported==null))
                        return "This soft skin's blend shapes cannot be matched safely.";
                    if(firstImported!=null && (!RigBindingGeometry.PreservesRelativeDirections(firstImported,donor.mesh_to_rig) ||
                        !RigBindingGeometry.PreservesRelativeDirections(secondImported!,donor.mesh_to_rig)))
                        return "The skin transform cannot safely preserve relative blend-shape shading.";
                    int[] originalMaterials=firstImported!=null?Enumerable.Range(0,donorMesh.GetSurfaceCount()).ToArray():RenderedMaterialOrder(mesh);
                    if(originalMaterials.Length!=donorMesh.GetSurfaceCount())return "Could not match the original skin's material surfaces.";
                    var transfer=RigWeightTransfer.Create(donor,static()=>false);
                    if(transfer==null)return "The source skin is invalid or too large to transfer safely.";
                    var nativeCorners=firstImported==null?SeparationCorners(mesh,donorMesh,originalMaterials,selected):null;
                    (KiwiRigBinding? Binding,string Error) TransferPart(KiwiModelMesh part,ArrayMesh? importedSource,int[]? importedSurfaces,bool extract)
                    {
                        var source=importedSource??part.render_mesh(item.surface_materials);
                        if(importedSource==null)owned.Add(source);
                        long count=Enumerable.Range(0,source.GetSurfaceCount()).Sum(index=>(long)source.SurfaceGetArrayLen(index));
                        if(count>RigWeighting.MaxVertices)return(null,"A separated piece exceeds the skin transfer limit.");
                        int[] materials=importedSurfaces??RenderedMaterialOrder(part);
                        if(materials.Length!=source.GetSurfaceCount())return(null,"Could not match a separated material surface.");
                        int[] mapping=materials.Select(material=>Array.IndexOf(originalMaterials,material)).ToArray();
                        if(mapping.Any(index=>index<0))return(null,"A separated material has no matching source surface.");
                        IReadOnlyList<int[]>? exact=importedSource!=null?(extract?secondImportedCorners:firstImportedCorners):
                            nativeCorners is { } native?mapping.Select(index=>(extract?native.Extracted:native.Remaining)[index]).ToArray():null;
                        var result=transfer.Transfer(source,donor.mesh_to_rig,static()=>false,preserveCorners:true,
                            requireExactCorners:true,sourceSurfaces:mapping,allowUnmappedLocks:true,sourceCornerIndices:exact);
                        if(result==null)return(null,string.IsNullOrEmpty(transfer.LastError)?"The separated faces could not retain their exact skin weights.":transfer.LastError);
                        owned.Add(result);return(result,"");
                    }
                    var first=TransferPart(remaining,firstImported,firstImportedSurfaces,false);if(first.Binding==null)return first.Error;
                    firstBinding=first.Binding;
                    var missing=new HashSet<RigWeightTransfer.Corner>(transfer.LastUnmappedLocks);
                    var missingExact=new HashSet<Vector2I>(transfer.LastUnmappedExactLocks);
                    var second=TransferPart(extracted,secondImported,secondImportedSurfaces,true);if(second.Binding==null)return second.Error;
                    secondBinding=second.Binding;missing.IntersectWith(transfer.LastUnmappedLocks);
                    missingExact.IntersectWith(transfer.LastUnmappedExactLocks);
                    if(missing.Count>0||missingExact.Count>0)return "Some locked vertices are not present in either separated piece; the original skin is unchanged.";
                    firstBinding.transfer_preserves_locked_channels=true;secondBinding.transfer_preserves_locked_channels=true;
                    errors=firstBinding.validate(rig);if(errors.Length>0)return errors[0];
                    errors=secondBinding.validate(rig);if(errors.Length>0)return errors[0];
                    firstBinding.revision=donor.revision+1;secondBinding.revision=donor.revision+1;
                    firstSkin=firstBinding.make_skin(rig);owned.Add(firstSkin);
                    secondSkin=secondBinding.make_skin(rig);owned.Add(secondSkin);
                    firstRender=firstBinding.render_mesh();owned.Add(firstRender);
                    secondRender=secondBinding.render_mesh();owned.Add(secondRender);
                    if(firstRender.GetSurfaceCount()!=firstBinding.source_mesh!.GetSurfaceCount()||
                       secondRender.GetSurfaceCount()!=secondBinding.source_mesh!.GetSurfaceCount())
                        return "Could not create both separated skin meshes.";
                }
            }
            var copy=_components.copy_component(item,true);owned.Add(copy);
            copy.Set("title",item.title+" separated");copy.Set("mesh",extracted);copy.Set("generator","");
            copy.Set("geometry_source",secondImported!=null?Variant.From(secondImported):default);
            copy.Set("geometry_source_hash",secondImported!=null?GD.Hash(new Godot.Collections.Array {extracted.vertices,extracted.faces,extracted.uv,extracted.materials,extracted.corner_colors}):-1L);
            if(secondMaterials!=null)copy.Set("surface_materials",secondMaterials);
            if(secondBinding!=null){copy.Set("binding",secondBinding);copy.Set("skin",secondSkin!=null?Variant.From(secondSkin):default);copy.Set("skin_mesh",secondRender!=null?Variant.From(secondRender):default);}
            Action(owner,"Separate faces",()=>
            {
                item.mesh=remaining;item.generator="";item.geometry_source=firstImported;
                item.geometry_source_hash=firstImported!=null?GD.Hash(new Godot.Collections.Array {remaining.vertices,remaining.faces,remaining.uv,remaining.materials,remaining.corner_colors}):-1L;
                if(firstMaterials!=null)item.surface_materials=firstMaterials;
                if(firstBinding!=null){item.binding=firstBinding;item.skin=firstSkin;item.skin_mesh=firstRender;}
                session.document.components.Add((KiwiModelComponent)copy);
                session.selected.Clear();session.selected.Add(copy.Get("id").AsString());session.elements=Array.Empty<int>();
            });
            committed=true;return "";
        }
        catch(Exception error){return "Could not separate faces safely: "+error.Message;}
        finally
        {
            if(!committed)for(int index=owned.Count-1;index>=0;index--)
                if(GodotObject.IsInstanceValid(owned[index]))owned[index].Dispose();
        }
    }

    private string PrepareWeightedRemesh(KiwiModelSession session, KiwiModelComponent item, KiwiModelMesh output,
        out KiwiRigBinding? binding, out Skin? skin, out ArrayMesh? skinMesh)
    {
        binding=null;skin=null;skinMesh=null;
        if(item.binding is not { rigid_bone_id.Length: 0, source_mesh: ArrayMesh donorMesh } donor || item.mesh==null)
            return "Remeshing requires a valid editable skin binding.";
        if(donorMesh.GetBlendShapeCount()>0)
            return "Remeshing cannot preserve this skin's imported blend shapes. Remove the shape targets or use a topology-preserving edit.";
        var rig=session.document.component(item.skeleton_id);
        if(rig is not { is_skeleton: true })return "The original armature is missing; remeshing was canceled.";
        var source=output.render_mesh(item.surface_materials);
        long vertices=Enumerable.Range(0,source.GetSurfaceCount()).Sum(index=>(long)source.SurfaceGetArrayLen(index));
        if(vertices>RigWeighting.MaxVertices){source.Dispose();return "The remesh exceeds the 100,000 render-vertex skin transfer limit.";}
        int[] oldMaterials=RenderedMaterialOrder(item.mesh);
        int[] newMaterials=RenderedMaterialOrder(output);
        if(oldMaterials.Length!=donorMesh.GetSurfaceCount()||newMaterials.Length!=source.GetSurfaceCount())
        {source.Dispose();return "Could not match remeshed material surfaces to the original skin.";}
        int[] surfaces=newMaterials.Select(material=>Array.IndexOf(oldMaterials,material)).ToArray();
        if(surfaces.Any(index=>index<0))
        {source.Dispose();return "A remeshed material surface has no matching surface in the original skin.";}
        var transfer=RigWeightTransfer.Create(donor,static()=>false);
        var mapped=transfer?.Transfer(source,donor.mesh_to_rig,static()=>false,preserveCorners:true,sourceSurfaces:surfaces);
        if(mapped==null)
        {
            source.Dispose();
            if(!string.IsNullOrEmpty(transfer?.LastError))return transfer.LastError;
            return donor.vertex_influence_locks.Count>0
                ? "Remeshing could not preserve the locked vertex weights. Adjust the locks or remesh another region."
                : "Could not transfer skin weights to the remeshed surface. The original mesh and rig are unchanged.";
        }
        var errors=mapped.validate(rig);
        if(errors.Length>0){mapped.Dispose();source.Dispose();return errors[0];}
        mapped.revision=donor.revision+1;
        Skin? preparedSkin=null;ArrayMesh? preparedMesh=null;
        try
        {
            preparedSkin=mapped.make_skin(rig);preparedMesh=mapped.render_mesh();
            if(preparedMesh==null||preparedMesh.GetSurfaceCount()!=source.GetSurfaceCount())
                throw new InvalidOperationException("The generated skin mesh has missing material surfaces.");
            binding=mapped;skin=preparedSkin;skinMesh=preparedMesh;
            return "";
        }
        catch(Exception error)
        {
            preparedMesh?.Dispose();preparedSkin?.Dispose();mapped.Dispose();
            if(GodotObject.IsInstanceValid(source))source.Dispose();
            return "Could not prepare the remeshed skin; the original mesh and rig are unchanged. "+error.Message;
        }
    }
    public string complete_weighted_vertex_transform(RefCounted owner, Resource sourceDocument)
    {
        if (owner is not KiwiModelSession session || Primary(session) is not KiwiModelComponent item || item.binding is not { rigid_bone_id.Length: 0, source_mesh: ArrayMesh donorMesh } donor)
            return "The selected component is not a soft-bound mesh.";
        var sourceItems = ModelDocumentOperations.Lookup(sourceDocument);
        if (!sourceItems.TryGetValue(item.id, out var rawOriginal) || rawOriginal is not KiwiModelComponent original || original.mesh == null || item.mesh == null ||
            HasActiveModifiers(item) || original.mesh.vertices.Length != item.mesh.vertices.Length || !SameFaceTopology(original.mesh,item.mesh))
            return "This bound mesh cannot transfer a direct vertex transform. Detach the mesh or use supported weighted topology tools.";
        bool importedEdit=item.geometry_source==donorMesh&&original.geometry_source==donorMesh;
        if((item.geometry_source!=null||donorMesh.GetBlendShapeCount()>0)&&!importedEdit)
            return "The imported skin's shape source cannot be matched safely.";
        if(importedEdit)
        {
            long hash=GD.Hash(new Godot.Collections.Array {original.mesh.vertices,original.mesh.faces,original.mesh.uv,original.mesh.materials,original.mesh.corner_colors});
            if(original.geometry_source_hash!=hash||item.geometry_source_hash!=hash)
                return "The imported skin source is stale; the transform was canceled.";
        }
        if (original.mesh.vertices.SequenceEqual(item.mesh.vertices)) return "";
        var rig = session.document.component(item.skeleton_id);
        if (rig is not { is_skeleton: true }) return "The original armature is missing; the transform was canceled.";

        var edited = item.mesh;
        ArrayMesh source;
        if(importedEdit)
        {
            var rebuilt=_importedShading.rebuild(donorMesh,edited,edited.smooth,sourceTopology:original.mesh,preserveCornerNormals:true)
                ?? RebuildCoincidentImportedVertexTransform(donorMesh,original.mesh,edited,item.surface_materials);
            if(rebuilt==null)return "Could not preserve the imported skin's shape data during this transform.";
            source=rebuilt;
            if(!RigBindingGeometry.PreservesRelativeDirections(source,donor.mesh_to_rig))
            {source.Dispose();return "The skin transform cannot safely preserve relative blend-shape shading.";}
            for(int surface=0;surface<Math.Min(item.surface_materials.Count,source.GetSurfaceCount());surface++)
                source.SurfaceSetMaterial(surface,item.surface_materials[surface]);
        }
        else source=edited.render_mesh(item.surface_materials);
        long renderVertices = Enumerable.Range(0, source.GetSurfaceCount()).Sum(index => (long)source.SurfaceGetArrayLen(index));
        if (renderVertices > RigWeighting.MaxVertices) { source.Dispose(); return "Weighted vertex transforms support up to 100,000 resulting render vertices."; }
        int[] donorMaterials = importedEdit?Enumerable.Range(0,donorMesh.GetSurfaceCount()).ToArray():RenderedMaterialOrder(original.mesh);
        int[] targetMaterials = importedEdit?Enumerable.Range(0,source.GetSurfaceCount()).ToArray():RenderedMaterialOrder(edited);
        if (donorMaterials.Length != donorMesh.GetSurfaceCount() || targetMaterials.Length != source.GetSurfaceCount())
        { source.Dispose(); return "Could not match the transformed material surfaces to the original skin."; }
        int[] sourceSurfaces = targetMaterials.Select(material => Array.IndexOf(donorMaterials, material)).ToArray();
        var origins = PositionOrigins(edited.vertices, original.mesh.vertices);
        if(origins==null||origins.Count!=edited.vertices.Distinct().Count())
        { source.Dispose(); return "The transform places vertices with different origins at the same position. Move them apart to preserve their skin weights."; }
        var exactSourceCorners=importedEdit?OrderedImportedSourceCorners(donorMesh,original.mesh,item.surface_materials):null;
        var transfer = RigWeightTransfer.Create(donor, static () => false);
        var binding = transfer?.Transfer(source, donor.mesh_to_rig, static () => false, preserveCorners: true,
            requireExactCorners:importedEdit,sourcePositions: origins, sourceSurfaces: sourceSurfaces,
            sourceCornerIndices:exactSourceCorners);
        if (binding == null && !string.IsNullOrEmpty(transfer?.LastError)) { source.Dispose(); return transfer.LastError; }
        if (binding == null) { source.Dispose(); return donor.vertex_influence_locks.Count > 0
            ? "The transform would move a vertex whose locked weights could not be retained. The edit was canceled."
            : "Could not transfer skin weights to the transformed vertices. The edit was canceled."; }
        var errors = binding.validate(rig);
        if (errors.Length > 0) { binding.Dispose(); source.Dispose(); return errors[0]; }
        binding.revision=donor.revision+1;
        Skin? preparedSkin = null;
        ArrayMesh? preparedMesh = null;
        try
        {
            preparedSkin = binding.make_skin(rig);
            preparedMesh = binding.render_mesh();
            if (preparedMesh == null || preparedMesh.GetSurfaceCount() != source.GetSurfaceCount())
                throw new InvalidOperationException("The generated skin mesh has missing material surfaces.");
            item.binding = binding;
            item.skin = preparedSkin;
            item.skin_mesh = preparedMesh;
            if(importedEdit)
            {
                item.geometry_source=source;
                item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {edited.vertices,edited.faces,edited.uv,edited.materials,edited.corner_colors});
            }
            return "";
        }
        catch (Exception error)
        {
            preparedMesh?.Dispose();
            preparedSkin?.Dispose();
            binding.Dispose();
            source.Dispose();
            return "Could not prepare the transformed skin; the original binding is unchanged. " + error.Message;
        }
    }

    public string complete_imported_morph_vertex_transform(RefCounted owner, Resource sourceDocument)
    {
        if (owner is not KiwiModelSession session || Primary(session) is not KiwiModelComponent item || item.mesh == null)
            return "The selected component is no longer available.";
        var originals = ModelDocumentOperations.Lookup(sourceDocument);
        if (!originals.TryGetValue(item.id, out var original) || original is not KiwiModelComponent sourceItem ||
            sourceItem.mesh == null || sourceItem.geometry_source is not ArrayMesh source ||
            item.binding != null || item.skin_mesh != null || item.is_skeleton || HasActiveModifiers(item) ||
            sourceItem.mesh.vertices.Length != item.mesh.vertices.Length || sourceItem.mesh.faces.Count != item.mesh.faces.Count ||
            !SameFaceTopology(sourceItem.mesh, item.mesh))
            return "Imported vertex transforms require unchanged topology, no live modifiers, and an unbound imported mesh.";

        long originalHash = GD.Hash(new Godot.Collections.Array { sourceItem.mesh.vertices, sourceItem.mesh.faces, sourceItem.mesh.uv,
            sourceItem.mesh.materials, sourceItem.mesh.corner_colors });
        if (sourceItem.geometry_source_hash != originalHash)
            return "The imported mesh source is stale; the transform was canceled to protect its surface data and shape targets.";

        var rebuilt = _importedShading.rebuild(source, item.mesh, item.mesh.smooth,
            sourceTopology: sourceItem.mesh, preserveCornerNormals: true)
            ?? RebuildCoincidentImportedVertexTransform(source,sourceItem.mesh,item.mesh,item.surface_materials);
        if (rebuilt == null || rebuilt.GetBlendShapeCount() != source.GetBlendShapeCount())
            return "Could not preserve the imported surfaces and shape targets through this vertex transform.";

        item.geometry_source = rebuilt;
        item.geometry_source_hash = GD.Hash(new Godot.Collections.Array { item.mesh.vertices, item.mesh.faces, item.mesh.uv,
            item.mesh.materials, item.mesh.corner_colors });
        return "";
    }

    public string complete_rigid_vertex_transform(RefCounted owner, Resource sourceDocument)
    {
        if(owner is not KiwiModelSession session||Primary(session) is not KiwiModelComponent item||
           item.binding is not { rigid_bone_id.Length: > 0 } binding||item.mesh==null||HasActiveModifiers(item))
            return "The rigidly attached mesh is unavailable or has live modifiers.";
        var originals=ModelDocumentOperations.Lookup(sourceDocument);
        if(!originals.TryGetValue(item.id,out var rawOriginal)||rawOriginal is not KiwiModelComponent original||original.mesh==null||
           original.mesh.vertices.Length!=item.mesh.vertices.Length||!SameFaceTopology(original.mesh,item.mesh))
            return "The rigid mesh topology changed during the transform.";
        if(original.geometry_source!=null&&original.geometry_source is not ArrayMesh)
            return "The rigid mesh source cannot be preserved during this transform.";
        ArrayMesh? rebuilt=null;
        if(original.geometry_source is ArrayMesh source)
        {
            if (binding.source_mesh != source || item.geometry_source != source)
                return "The rigid binding does not match the imported mesh source; the transform was canceled.";
            long hash=GD.Hash(new Godot.Collections.Array {original.mesh.vertices,original.mesh.faces,original.mesh.uv,original.mesh.materials,original.mesh.corner_colors});
            if(original.geometry_source_hash==hash)
                rebuilt=_importedShading.rebuild(source,item.mesh,item.mesh.smooth,sourceTopology:original.mesh,preserveCornerNormals:true)
                    ?? RebuildCoincidentImportedVertexTransform(source,original.mesh,item.mesh,item.surface_materials);
            if(rebuilt==null)
                return "The transform could not preserve the imported surface attributes and shape targets.";
        }
        if(rebuilt!=null)
        {
            for(int surface=0;surface<Math.Min(item.surface_materials.Count,rebuilt.GetSurfaceCount());surface++)rebuilt.SurfaceSetMaterial(surface,item.surface_materials[surface]);
            item.geometry_source=rebuilt;
            item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors});
        }
        else item.geometry_source_hash=-1;
        var updated=binding.copy_binding();updated.source_mesh=rebuilt??item.mesh.render_mesh(item.surface_materials);
        updated._topology=new Godot.Collections.Dictionary();updated.revision++;
        item.binding=updated;item.skin=null;item.skin_mesh=null;
        return "";
    }
    private static int[][]? OrderedImportedSourceCorners(ArrayMesh source,KiwiModelMesh original,Godot.Collections.Array<Material> materials)
    {
        if(!source.HasMeta("kiwi_ordered_render_corners")||!source.GetMeta("kiwi_ordered_render_corners").AsBool()||
           !RenderedMaterialOrder(original).SequenceEqual(Enumerable.Range(0,source.GetSurfaceCount())))return null;
        using var rendered=original.render_mesh(materials);
        if(rendered.GetSurfaceCount()!=source.GetSurfaceCount())return null;
        var result=new int[source.GetSurfaceCount()][];
        for(int surface=0;surface<result.Length;surface++)
        {
            using var saved=source.SurfaceGetArrays(surface);
            using var current=rendered.SurfaceGetArrays(surface);
            if(saved[(int)Mesh.ArrayType.Index].VariantType!=Variant.Type.Nil&&saved[(int)Mesh.ArrayType.Index].AsInt32Array().Length>0||
               current[(int)Mesh.ArrayType.Index].VariantType!=Variant.Type.Nil&&current[(int)Mesh.ArrayType.Index].AsInt32Array().Length>0)return null;
            var points=saved[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if(!points.SequenceEqual(current[(int)Mesh.ArrayType.Vertex].AsVector3Array())||
               !saved[(int)Mesh.ArrayType.TexUV].AsVector2Array().SequenceEqual(current[(int)Mesh.ArrayType.TexUV].AsVector2Array()))return null;
            result[surface]=Enumerable.Range(0,points.Length).ToArray();
        }
        return result;
    }

    private static ArrayMesh? RebuildCoincidentImportedVertexTransform(ArrayMesh source, KiwiModelMesh original,
        KiwiModelMesh edited, Godot.Collections.Array<Material> materials)
    {
        // Duplicated faces deliberately have distinct topology vertices at the
        // same position. The ordinary position-to-vertex lookup cannot tell
        // them apart, so reconstruct each render corner from its original face
        // and UV. Ambiguous shape or surface data is still rejected by the
        // reconstruction rather than silently merged.
        if (original.vertices.Distinct().Count() == original.vertices.Length ||
            original.vertices.Length != edited.vertices.Length || !SameFaceTopology(original, edited) ||
            !original.materials.SequenceEqual(edited.materials)) return null;
        var origins = PositionOrigins(edited.vertices, original.vertices);
        if (origins == null || origins.Count != edited.vertices.Distinct().Count()) return null;
        int[] surfaceOrder = RenderedMaterialOrder(edited);
        if (!surfaceOrder.SequenceEqual(Enumerable.Range(0, source.GetSurfaceCount()))) return null;
        using var rendered = edited.render_mesh(materials);
        var sourceUvs = ModelExtrudedShapeOrigins.SourceCornerUvs(original, edited, rendered,
            Enumerable.Range(0, original.faces.Count).ToArray(), surfaceOrder, origins);
        if (sourceUvs == null) return null;
        using var originalRendered = original.render_mesh(materials);
        if (originalRendered.GetSurfaceCount() != rendered.GetSurfaceCount()) return null;
        var sourceNormals = new Vector3[surfaceOrder.Length][];
        int[][]? sourceIndices = source.HasMeta("kiwi_ordered_render_corners") &&
            source.GetMeta("kiwi_ordered_render_corners").AsBool() ? new int[surfaceOrder.Length][] : null;
        for (int surface = 0; surface < surfaceOrder.Length; surface++)
        {
            using var oldArrays = originalRendered.SurfaceGetArrays(surface);
            using var newArrays = rendered.SurfaceGetArrays(surface);
            var normals = oldArrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            if (normals.Length != newArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length) return null;
            sourceNormals[surface] = normals;
            if (sourceIndices != null) sourceIndices[surface] = Enumerable.Range(0, normals.Length).ToArray();
        }
        return ModelExtrudedShapeOrigins.RebuildPositionShapes(source, rendered, origins, surfaceOrder, sourceUvs, sourceNormals, sourceIndices);
    }

    public string complete_rigid_topology_edit(RefCounted owner)
    {
        if(owner is not KiwiModelSession session||Primary(session) is not KiwiModelComponent item||
           item.binding is not { rigid_bone_id.Length: > 0 } binding||item.mesh==null||HasActiveModifiers(item))
            return "The rigidly attached mesh is unavailable or has live modifiers.";
        if(item.geometry_source is ArrayMesh source&&source.GetBlendShapeCount()>0)
            return "This topology edit cannot yet preserve the imported blend shapes.";
        var errors=item.mesh.validate();if(errors.Length>0)return errors[0];
        var updated=binding.copy_binding();updated.source_mesh=item.mesh.render_mesh(item.surface_materials);
        updated._topology=new Godot.Collections.Dictionary();updated.revision++;
        item.binding=updated;item.skin=null;item.skin_mesh=null;item.geometry_source_hash=-1;
        return "";
    }

    public string complete_rigid_face_extrusion(RefCounted owner,Resource sourceDocument,int[] faces,double amount,bool individual)
        => CompleteRigidGeneratedEdit(owner,sourceDocument,faces,amount,"Face",individual?"Extrude individual":"Extrude");

    private string CompleteRigidGeneratedEdit(RefCounted owner,Resource sourceDocument,int[] selection,double amount,string mode,string kind)
    {
        if(owner is not KiwiModelSession session||Primary(session) is not KiwiModelComponent item||
           item.binding is not {rigid_bone_id.Length:>0,source_mesh:ArrayMesh source} binding||HasActiveModifiers(item))
            return "The rigid attachment is unavailable or has live modifiers.";
        if(item.geometry_source==null)return complete_rigid_topology_edit(owner);
        var originals=ModelDocumentOperations.Lookup(sourceDocument);
        if(item.geometry_source!=source||!originals.TryGetValue(item.id,out var raw)||raw is not KiwiModelComponent original||original.mesh==null||
           !double.IsFinite(amount)||(kind!="Duplicate faces"&&amount==0)||selection.Length==0||
           mode=="Face"&&selection.Any(face=>face<0||face>=original.mesh.faces.Count))
            return "The imported source or selected faces are unavailable; the extrusion was canceled.";
        long hash=GD.Hash(new Godot.Collections.Array {original.mesh.vertices,original.mesh.faces,original.mesh.uv,original.mesh.materials,original.mesh.corner_colors});
        if(original.geometry_source_hash!=hash)return "The imported source is stale; the extrusion was canceled.";
        Dictionary<Vector3,Vector3>? positions=null;int[] faceOrigins=Array.Empty<int>();int[]? nextSelection=null;
        KiwiModelMesh? edited=kind=="Duplicate faces"&&mode=="Face"
            ?WeightedDuplicateFaces(original.mesh,selection,out nextSelection,out faceOrigins)
            :kind=="Inset"&&mode=="Face"
            ?WeightedInset(original.mesh,selection,amount,out positions,out faceOrigins)
            :mode=="Edge"&&kind=="Extrude"
                ?WeightedExtrudeEdges(original.mesh,selection,amount,out positions,out nextSelection,out faceOrigins)
                :mode=="Face"&&kind is ("Extrude" or "Extrude individual")
                    ?WeightedExtrude(original.mesh,selection,amount,kind=="Extrude individual",out positions,out faceOrigins)
                    :null;
        if(kind=="Duplicate faces")positions=new Dictionary<Vector3,Vector3>();
        if(edited==null)return "The selected geometry could not be edited.";
        if(positions==null)return "The edit has conflicting source vertices.";
        var errors=edited.validate();if(errors.Length>0)return "The extrusion would create invalid geometry: "+errors[0];
        if(!OriginsDistinctFromRetainedVertices(original.mesh,edited,positions))return "The extrusion has conflicting source vertices.";
        using var generated=edited.render_mesh(item.surface_materials);
        int[] materials=RenderedMaterialOrder(edited);
        if(materials.Length!=generated.GetSurfaceCount()||materials.Any(index=>index<0||index>=source.GetSurfaceCount()))
            return "Could not match the imported material surfaces.";
        var cornerUvs=ModelExtrudedShapeOrigins.SourceCornerUvs(original.mesh,edited,generated,faceOrigins,materials,positions);
        var cornerIndices=kind=="Duplicate faces"&&cornerUvs!=null
            ?ModelExtrudedShapeOrigins.DuplicateCornerIndices(original.mesh,edited,source,generated,faceOrigins,materials,cornerUvs,item.surface_materials):null;
        var rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(source,generated,positions,materials,cornerUvs,sourceCornerIndices:cornerIndices);
        if(rebuilt==null)return "The extrusion could not preserve this imported mesh's blend shapes or surface channels.";
        var slots=new Godot.Collections.Array<Material>();
        foreach(int material in materials)slots.Add(material<item.surface_materials.Count?item.surface_materials[material]:source.SurfaceGetMaterial(material));
        var remap=materials.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
        edited.materials=edited.materials.Select(index=>remap[index]).ToArray();
        var updated=binding.copy_binding();updated.source_mesh=rebuilt;updated._topology=new Godot.Collections.Dictionary();updated.revision++;
        item.mesh=edited;item.geometry_source=rebuilt;item.surface_materials=slots;
        item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {edited.vertices,edited.faces,edited.uv,edited.materials,edited.corner_colors});
        item.binding=updated;item.skin=null;item.skin_mesh=null;item.generator="";
        if(nextSelection!=null)session.elements=nextSelection;
        return "";
    }

    public string complete_imported_face_extrusion(RefCounted owner,Resource sourceDocument,int[] faces,double amount,bool individual)
        => CompleteUnboundImportedEdit(owner,sourceDocument,faces,amount,"Face",individual?"Extrude individual":"Extrude");

    private string CompleteUnboundImportedEdit(RefCounted owner,Resource sourceDocument,int[] selection,double amount,string mode,string kind)
    {
        if(owner is not KiwiModelSession session||Primary(session) is not KiwiModelComponent item||
           item.binding!=null||item.skin_mesh!=null||item.geometry_source is not ArrayMesh source||HasActiveModifiers(item))
            return "Select an editable imported mesh without active modifiers.";
        var originals=ModelDocumentOperations.Lookup(sourceDocument);
        if(!originals.TryGetValue(item.id,out var raw)||raw is not KiwiModelComponent original||original.mesh==null||
           original.geometry_source!=source||!double.IsFinite(amount)||(kind!="Duplicate faces"&&amount==0)||selection.Length==0||
           mode=="Face"&&selection.Any(face=>face<0||face>=original.mesh.faces.Count))
            return "The imported source or selected geometry is unavailable.";
        long hash=GD.Hash(new Godot.Collections.Array {original.mesh.vertices,original.mesh.faces,original.mesh.uv,original.mesh.materials,original.mesh.corner_colors});
        if(original.geometry_source_hash!=hash)return "The imported source is stale; the edit was canceled.";
        Dictionary<Vector3,Vector3>? positions=null;int[] faceOrigins=Array.Empty<int>();int[]? nextSelection=null;
        KiwiModelMesh? edited=kind=="Duplicate faces"&&mode=="Face"
            ?WeightedDuplicateFaces(original.mesh,selection,out nextSelection,out faceOrigins)
            :kind=="Inset"&&mode=="Face"
            ?WeightedInset(original.mesh,selection,amount,out positions,out faceOrigins)
            :mode=="Edge"&&kind=="Extrude"
                ?WeightedExtrudeEdges(original.mesh,selection,amount,out positions,out nextSelection,out faceOrigins)
                :mode=="Face"&&kind is ("Extrude" or "Extrude individual")
                    ?WeightedExtrude(original.mesh,selection,amount,kind=="Extrude individual",out positions,out faceOrigins):null;
        if(kind=="Duplicate faces")positions=new Dictionary<Vector3,Vector3>();
        if(edited==null||positions==null)return "The selected geometry could not be edited safely.";
        var errors=edited.validate();if(errors.Length>0)return "The edit would create invalid geometry: "+errors[0];
        if(!OriginsDistinctFromRetainedVertices(original.mesh,edited,positions))return "The edit has conflicting source vertices.";
        using var generated=edited.render_mesh(item.surface_materials);int[] materials=RenderedMaterialOrder(edited);
        if(materials.Length!=generated.GetSurfaceCount()||materials.Any(index=>index<0||index>=source.GetSurfaceCount()))
            return "Could not match the imported material surfaces.";
        var cornerUvs=ModelExtrudedShapeOrigins.SourceCornerUvs(original.mesh,edited,generated,faceOrigins,materials,positions);
        var cornerIndices=kind=="Duplicate faces"&&cornerUvs!=null
            ?ModelExtrudedShapeOrigins.DuplicateCornerIndices(original.mesh,edited,source,generated,faceOrigins,materials,cornerUvs,item.surface_materials):null;
        var rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(source,generated,positions,materials,cornerUvs,sourceCornerIndices:cornerIndices);
        if(rebuilt==null)return "The edit could not preserve this imported mesh's blend shapes or surface channels.";
        var slots=new Godot.Collections.Array<Material>();
        foreach(int material in materials)slots.Add(material<item.surface_materials.Count?item.surface_materials[material]:source.SurfaceGetMaterial(material));
        var remap=materials.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
        edited.materials=edited.materials.Select(index=>remap[index]).ToArray();
        item.mesh=edited;item.geometry_source=rebuilt;item.surface_materials=slots;
        item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {edited.vertices,edited.faces,edited.uv,edited.materials,edited.corner_colors});
        item.generator="";if(nextSelection!=null)session.elements=nextSelection;
        return "";
    }

    private static bool SameFaceTopology(KiwiModelMesh source, KiwiModelMesh target)
    {
        if (source.faces.Count != target.faces.Count) return false;
        for (int face = 0; face < source.faces.Count; face++)
            if (!source.faces[face].AsSpan().SequenceEqual(target.faces[face])) return false;
        return true;
    }

    public string complete_weighted_face_extrusion(RefCounted owner, Resource sourceDocument, int[] faces, double amount, bool individual)
    {
        if (owner is not KiwiModelSession session || Primary(session) is not KiwiModelComponent item || item.binding is not { rigid_bone_id.Length: 0, source_mesh: ArrayMesh donorMesh } donor)
            return "The selected component is not a soft-bound mesh.";
        var sourceItems = ModelDocumentOperations.Lookup(sourceDocument);
        if (!sourceItems.TryGetValue(item.id, out var rawOriginal) || rawOriginal is not KiwiModelComponent original || original.mesh == null ||
            HasActiveModifiers(item) || !double.IsFinite(amount) || faces.Length == 0)
            return "This bound mesh cannot transfer a live face extrusion. Detach the mesh or use supported weighted topology tools.";
        bool imported=item.geometry_source!=null;
        if(imported)
        {
            long hash=GD.Hash(new Godot.Collections.Array {original.mesh.vertices,original.mesh.faces,original.mesh.uv,original.mesh.materials,original.mesh.corner_colors});
            if(item.geometry_source!=donorMesh||original.geometry_source_hash!=hash)
                return "The imported skin source is stale; the extrusion was canceled.";
        }
        else if(donorMesh.GetBlendShapeCount()>0)
            return "The original imported blend-shape source is unavailable.";
        if(amount==0||faces.Any(face=>face<0||face>=original.mesh.faces.Count))
            return "Select valid faces and a nonzero extrusion distance.";
        if (session.document.component(item.skeleton_id) is not { is_skeleton: true } rig)
            return "The original armature is missing; the extrusion was canceled.";

        var edited = WeightedExtrude(original.mesh, faces, amount, individual, out var sourcePositions,out var faceOrigins);
        if (edited == null || sourcePositions == null) return "The selected face region could not be extruded.";
        var topologyErrors=edited.validate();
        if(topologyErrors.Length>0)return "The extrusion would create invalid geometry: "+topologyErrors[0];
        if(!OriginsDistinctFromRetainedVertices(original.mesh,edited,sourcePositions))
            return "The extrusion places a generated vertex on a retained vertex with different skin-weight origins.";
        var source = edited.render_mesh(item.surface_materials);
        long renderVertices = Enumerable.Range(0, source.GetSurfaceCount()).Sum(index => (long)source.SurfaceGetArrayLen(index));
        if (renderVertices > RigWeighting.MaxVertices) { source.Dispose(); return "Weighted face extrusion supports up to 100,000 resulting render vertices."; }
        int[] donorMaterials = imported?Enumerable.Range(0,donorMesh.GetSurfaceCount()).ToArray():RenderedMaterialOrder(original.mesh);
        int[] targetMaterials = RenderedMaterialOrder(edited);
        if (donorMaterials.Length != donorMesh.GetSurfaceCount() || targetMaterials.Length != source.GetSurfaceCount())
        { source.Dispose(); return "Could not match the extruded material surfaces to the original skin."; }
        int[] sourceSurfaces = targetMaterials.Select(material => Array.IndexOf(donorMaterials, material)).ToArray();
        var sourceCornerUvs=ModelExtrudedShapeOrigins.SourceCornerUvs(original.mesh,edited,source,faceOrigins,targetMaterials,sourcePositions);
        Godot.Collections.Array<Material>? importedMaterials=null;
        int[][]? exactCorners=null;
        if(imported)
        {
            if(sourceSurfaces.Any(index=>index<0)){source.Dispose();return "Could not remap the imported material surfaces.";}
            exactCorners=sourceCornerUvs!=null
                ?ModelExtrudedShapeOrigins.DuplicateCornerIndices(original.mesh,edited,donorMesh,source,faceOrigins,sourceSurfaces,sourceCornerUvs,item.surface_materials,sourcePositions,donor):null;
            var rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(donorMesh,source,sourcePositions,sourceSurfaces,sourceCornerUvs,sourceCornerIndices:exactCorners);
            if(rebuilt==null){source.Dispose();return "The extrusion could not preserve this imported mesh's blend shapes or surface channels.";}
            source.Dispose();source=rebuilt;
            if(!RigBindingGeometry.PreservesRelativeDirections(source,donor.mesh_to_rig))
            {source.Dispose();return "The skin transform cannot safely preserve relative blend-shape shading.";}
            importedMaterials=new Godot.Collections.Array<Material>();
            foreach(int material in targetMaterials)
                importedMaterials.Add(material<item.surface_materials.Count?item.surface_materials[material]:donorMesh.SurfaceGetMaterial(material));
        }
        var transfer = RigWeightTransfer.Create(donor, static () => false);
        var binding = transfer?.Transfer(source, donor.mesh_to_rig, static () => false, preserveCorners: true,
            sourcePositions: sourcePositions, sourceSurfaces: sourceSurfaces,sourceCornerUvs:sourceCornerUvs,sourceCornerIndices:exactCorners);
        if (binding == null && !string.IsNullOrEmpty(transfer?.LastError)) { source.Dispose(); return transfer.LastError; }
        if (binding == null) { source.Dispose(); return donor.vertex_influence_locks.Count > 0
            ? "The extrusion could not retain locked influences. The edit was canceled."
            : "Could not transfer skin weights to the extruded faces. The edit was canceled."; }
        var errors = binding.validate(rig);
        if (errors.Length > 0) { binding.Dispose(); source.Dispose(); return errors[0]; }
        Skin? preparedSkin = null;
        ArrayMesh? preparedMesh = null;
        try
        {
            preparedSkin = binding.make_skin(rig);
            preparedMesh = binding.render_mesh();
            if (preparedMesh == null || preparedMesh.GetSurfaceCount() != source.GetSurfaceCount())
                throw new InvalidOperationException("The generated skin mesh has missing material surfaces.");
            if(imported)
            {
                var remap=targetMaterials.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
                edited.materials=edited.materials.Select(index=>remap[index]).ToArray();
            }
            item.mesh = edited;
            item.generator = "";
            item.binding = binding;
            item.skin = preparedSkin;
            item.skin_mesh = preparedMesh;
            if(imported)
            {
                item.surface_materials=importedMaterials!;
                item.geometry_source=source;
                item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {edited.vertices,edited.faces,edited.uv,edited.materials,edited.corner_colors});
            }
            return "";
        }
        catch (Exception error)
        {
            preparedMesh?.Dispose();
            preparedSkin?.Dispose();
            binding.Dispose();
            source.Dispose();
            return "Could not prepare the extruded skin; the original binding is unchanged. " + error.Message;
        }
    }

    public string edit_mesh(RefCounted owner,string kind,double amount,bool preview,int bevelSegments=1,double bevelProfile=.5)
    {
        // Cancel pending asynchronous source work before resolving any mesh or
        // computing an edit. Cancellation can restore a document snapshot, so
        // retaining the old component would silently edit a detached resource.
        if(!preview)owner.Call("_invoke_pending_source_cancel");
        var item=Primary(owner);if(item==null||item.Get("mesh").As<Resource>() is not Resource mesh||item.Get("locked").AsBool())return "Select an unlocked mesh first.";
        var document=owner.Get("document").As<Resource>();
        if(document==null||!document.Call("editable_component",item).AsBool())return "Make the mesh and its parents visible and unlocked before editing.";
        var rigidBinding=(item as KiwiModelComponent)?.binding;
        if(rigidBinding?.rigid_bone_id.Length==0)rigidBinding=null;
        if(rigidBinding!=null&&item is KiwiModelComponent rigidItem&&HasActiveModifiers(rigidItem))
            return "Apply the component's modifiers before editing its rigidly attached mesh.";
        int[]? vertexSubdivision=null;
        if (kind == "Subdivide")
        {
            string subdivisionMode=owner.Get("mode").AsString();
            int[] subdivisionSelection=owner.Get("elements").AsInt32Array();
            if(subdivisionMode=="Vertex")
            {
                if(subdivisionSelection.Length==0)return "Select vertices to subdivide their incident edges.";
                vertexSubdivision=VertexSubdivisionEdges(mesh,subdivisionSelection);
                if(vertexSubdivision.Length==0)return "No incident edges can be subdivided within the interactive topology budget.";
                subdivisionMode="Edge";subdivisionSelection=vertexSubdivision;
            }
            if(subdivisionMode!="Object" && (subdivisionMode is not ("Edge" or "Face") || subdivisionSelection.Length==0))
                return "Select vertices, edges or faces to subdivide, or use Object mode for the entire mesh.";
            string budgetError = SubdivideBudgetError(mesh, subdivisionMode, subdivisionSelection);
            if (budgetError.Length > 0) return budgetError;
        }
        if(kind=="Delete")
        {
            string selectionMode=owner.Get("mode").AsString();
            if(selectionMode is not ("Vertex" or "Edge" or "Face")||owner.Get("elements").AsInt32Array().Length==0)
                return "Select vertices, edges, or faces to delete; use Object mode to delete a component.";
        }
        if (kind == "Quad Remesh")
        {
            if (preview) return "Quad Remesh is applied once, not as a live preview.";
            if (owner is not KiwiModelSession quadSession || quadSession.mode != "Object")
                return "Switch to Object mode to quad-remesh the complete mesh.";
            if (item is not KiwiModelComponent nativeItem || nativeItem.mesh is not KiwiModelMesh nativeMesh)
                return "Quad Remesh requires an editable native mesh. Convert or make the source editable first.";
            if (nativeItem.geometry_source != null || HasActiveModifiers(nativeItem))
                return "Apply or remove imported geometry and live modifiers before quad remeshing.";
            if (nativeItem.is_skeleton || (nativeItem.skin_mesh != null && (nativeItem.binding == null || rigidBinding != null)))
                return "Quad remeshing requires an editable mesh with a valid native rig binding.";
            string[] sourceErrors = _meshes.validate(nativeMesh, true);
            if (sourceErrors.Length > 0) return "Source mesh is invalid: " + sourceErrors[0];
            var remeshed = _voxelRemesh.Build(nativeMesh, Math.Clamp((int)Math.Round(amount), 16, 96));
            if (remeshed.Mesh is not KiwiModelMesh output) return remeshed.Error;
            // Voxel extraction places vertices on the cell grid. A single mild
            // relaxation reduces stair-stepping before pairing triangles into
            // quads, while keeping the smoothing small enough to avoid the
            // obvious shrinkage of repeated Laplacian passes.
            if (_geometry.smooth_mesh(output, .18, 1) is not KiwiModelMesh relaxed)
                return "Quad remesh could not smooth the voxel surface.";
            string[] relaxedErrors = _meshes.validate(relaxed, true);
            if (relaxedErrors.Length > 0) return "Quad remesh smoothing rejected: " + relaxedErrors[0];
            var joined = _geometry.JoinTrianglePairs(relaxed, null, bevelProfile);
            if (joined?.Mesh is not KiwiModelMesh quadOutput) return "The remesh produced no valid quad pairs. Increase the quad angle or remesh resolution.";
            string[] outputErrors = _meshes.validate(quadOutput, true);
            if (outputErrors.Length > 0) return "Quad remesh rejected: " + outputErrors[0];
            KiwiRigBinding? remeshBinding=null; Skin? remeshSkin=null; ArrayMesh? remeshSkinMesh=null;
            if(rigidBinding!=null){remeshBinding=rigidBinding.copy_binding();remeshBinding.source_mesh=quadOutput.render_mesh(nativeItem.surface_materials);remeshBinding._topology=new Godot.Collections.Dictionary();remeshBinding.revision++;}
            else if(nativeItem.binding!=null)
            {
                string error=PrepareWeightedRemesh(quadSession,nativeItem,quadOutput,out remeshBinding,out remeshSkin,out remeshSkinMesh);
                if(error.Length>0)return error;
            }
            Action(owner, "Quad Remesh", () =>
            {
                item.Set("mesh", quadOutput);
                if(remeshBinding!=null)item.Set("binding",remeshBinding);
                if(remeshSkinMesh!=null){item.Set("skin",remeshSkin);item.Set("skin_mesh",remeshSkinMesh);}
                item.Set("generator", "");
                item.Set("geometry_source_hash", -1L);
                owner.Set("elements", Array.Empty<int>());
            });
            return "";
        }
        if (kind == "Voxel Remesh")
        {
            if (preview) return "Voxel Remesh is applied once, not as a live preview.";
            if (owner is not KiwiModelSession remeshSession || remeshSession.mode != "Object")
                return "Switch to Object mode to voxel-remesh the complete mesh.";
            if (item is not KiwiModelComponent nativeItem || nativeItem.mesh is not KiwiModelMesh nativeMesh)
                return "Voxel Remesh requires an editable native mesh. Convert or make the source editable first.";
            if (nativeItem.geometry_source != null || HasActiveModifiers(nativeItem))
                return "Apply or remove imported geometry and live modifiers before voxel remeshing.";
            if (nativeItem.is_skeleton || (nativeItem.skin_mesh != null && (nativeItem.binding == null || rigidBinding != null)))
                return "Voxel remeshing requires an editable mesh with a valid native rig binding.";
            string[] sourceErrors = _meshes.validate(nativeMesh, true);
            if (sourceErrors.Length > 0) return "Source mesh is invalid: " + sourceErrors[0];
            int resolution = Math.Clamp((int)Math.Round(amount), 16, 96);
            var remeshed = _voxelRemesh.Build(nativeMesh, resolution);
            if (remeshed.Mesh is not KiwiModelMesh output) return remeshed.Error;
            string[] outputErrors = _meshes.validate(output, true);
            if (outputErrors.Length > 0) return "Remesh rejected: " + outputErrors[0];
            KiwiRigBinding? remeshBinding=null; Skin? remeshSkin=null; ArrayMesh? remeshSkinMesh=null;
            if(rigidBinding!=null){remeshBinding=rigidBinding.copy_binding();remeshBinding.source_mesh=output.render_mesh(nativeItem.surface_materials);remeshBinding._topology=new Godot.Collections.Dictionary();remeshBinding.revision++;}
            else if(nativeItem.binding!=null)
            {
                string error=PrepareWeightedRemesh(remeshSession,nativeItem,output,out remeshBinding,out remeshSkin,out remeshSkinMesh);
                if(error.Length>0)return error;
            }
            Action(owner, "Voxel Remesh", () =>
            {
                item.Set("mesh", output);
                if(remeshBinding!=null)item.Set("binding",remeshBinding);
                if(remeshSkinMesh!=null){item.Set("skin",remeshSkin);item.Set("skin_mesh",remeshSkinMesh);}
                item.Set("generator", "");
                item.Set("geometry_source_hash", -1L);
                owner.Set("elements", Array.Empty<int>());
            });
            return "";
        }
        if (rigidBinding==null && item is KiwiModelComponent model && (model.skin_mesh != null || model.binding != null))
        {
            if (owner is KiwiModelSession session && session.mode == "Object" &&
                kind is "Subdivide" or "Weld" or "Smooth" or "Bevel" or "Triangles to Quads" or "Quadrangulate" or "Flip normals" or "Make winding consistent" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)")
                return EditWeightedMesh(session, model, kind, amount, bevelSegments, bevelProfile, preview);
            if (owner is KiwiModelSession vertexSession && vertexSubdivision!=null)
                return EditWeightedMesh(vertexSession,model,kind,amount,preview:preview,subdivisionEdges:vertexSubdivision);
            if (owner is KiwiModelSession edgeSession && edgeSession.mode == "Edge" &&
                kind is "Mark hard edges" or "Mark smooth edges" or "Subdivide" or "Collapse edges" or "Bridge edges" or "Slide edge" or "Extrude" or "Bevel")
                return EditWeightedMesh(edgeSession, model, kind, amount, bevelSegments, bevelProfile, preview);
            if (owner is KiwiModelSession faceSession && faceSession.mode == "Face" && (kind is "Inset" or "Extrude" or "Extrude individual" or "Subdivide" or "Triangles to Quads" or "Quadrangulate" or "Flip normals" or "Bevel" or "Duplicate faces"))
                return EditWeightedMesh(faceSession, model, kind, amount, bevelSegments, bevelProfile, preview);
            if (owner is KiwiModelSession selectionSession && (selectionSession.mode is "Vertex" or "Edge" or "Face") && kind == "Weld")
                return EditWeightedMesh(selectionSession, model, kind, amount, preview: preview);
            if (owner is KiwiModelSession smoothSession && (smoothSession.mode is "Vertex" or "Edge" or "Face") && kind == "Smooth")
                return EditWeightedMesh(smoothSession, model, kind, amount, preview: preview);
            if (owner is KiwiModelSession deleteSession && (deleteSession.mode is "Vertex" or "Edge" or "Face") && kind == "Delete")
                return EditWeightedMesh(deleteSession, model, kind, amount, preview: preview);
            if (owner is KiwiModelSession connectSession &&
                ((connectSession.mode == "Vertex" && kind == "Connect vertices") ||
                 (connectSession.mode == "Edge" && kind == "Connect edges")))
                return EditWeightedMesh(connectSession, model, kind, amount, preview: preview);
            if (owner is KiwiModelSession shadingSession && kind is "Shade smooth" or "Shade flat")
                return EditWeightedMesh(shadingSession, model, kind, amount, preview: preview);
            return "Use supported weighted edits in Object mode, or select faces for Inset or Extrude, to keep skin weights.";
        }
        if(rigidBinding!=null&&item is KiwiModelComponent {geometry_source:ArrayMesh}&&owner is KiwiModelSession rigidSession&&
           ((rigidSession.mode=="Face"&&kind is ("Inset" or "Extrude" or "Extrude individual"))||
            (rigidSession.mode=="Edge"&&kind=="Extrude")))
        {
            using var before=rigidSession.document.snapshot();
            if(!preview)rigidSession.begin();
            try
            {
                string error=CompleteRigidGeneratedEdit(rigidSession,before,rigidSession.elements,amount,rigidSession.mode,kind);
                if(error.Length>0){if(!preview)rigidSession.cancel();return error;}
                if(preview)Changed(owner);else rigidSession.commit(kind+" rigid mesh");
                return "";
            }
            catch{if(!preview)rigidSession.cancel();throw;}
        }
        if(rigidBinding==null&&item is KiwiModelComponent {binding:null,skin_mesh:null,geometry_source:ArrayMesh}&&owner is KiwiModelSession importedSession&&
           ((importedSession.mode=="Face"&&kind is ("Inset" or "Extrude" or "Extrude individual"))||
            (importedSession.mode=="Edge"&&kind=="Extrude")))
        {
            using var before=importedSession.document.snapshot();
            if(!preview)importedSession.begin();
            try
            {
                string error=CompleteUnboundImportedEdit(importedSession,before,importedSession.elements,amount,importedSession.mode,kind);
                if(error.Length>0){if(!preview)importedSession.cancel();return error;}
                if(preview)Changed(owner);else importedSession.commit(kind+" imported mesh");
                return "";
            }
            catch{if(!preview)importedSession.cancel();throw;}
        }
        if (item is KiwiModelComponent { geometry_source: ArrayMesh importedMorphMesh } &&
            importedMorphMesh.GetBlendShapeCount() > 0 &&
            kind is not ("Mark hard edges" or "Mark smooth edges" or "Shade smooth" or "Shade flat" or "Flip normals" or "Make winding consistent" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)" or "Triangles to Quads" or "Quadrangulate" or "Connect vertices" or "Connect edges" or "Bridge edges" or "Weld" or "Delete" or "Smooth" or "Slide edge" or "Subdivide"))
            return "This edit changes imported blend-shape topology in a way that cannot be transferred safely yet. Smooth, slide, shading, winding, and UV edits remain available.";
        string mode=vertexSubdivision!=null?"Edge":owner.Get("mode").AsString();int[] elements=vertexSubdivision??owner.Get("elements").AsInt32Array(),chosen=(int[])elements.Clone();var selectedSet=new HashSet<int>(elements);Resource? result=null;
        switch(kind)
        {
            case "Unwrap UV (seams)":
                if (mode != "Object") return "Switch to Object mode to unwrap the complete mesh.";
                result = UnwrapSeamCharts(mesh);
                break;
            case "Unwrap UV (face atlas)":
                if (mode != "Object") return "Switch to Object mode to unwrap the complete mesh.";
                result = UnwrapFaceAtlas(mesh);
                break;
            case "Mark hard edges": case "Mark smooth edges":
            {
                if (mode != "Edge" || elements.Length == 0) return "Select edges first.";
                result = SetHardEdges(mesh, elements, kind == "Mark hard edges");
                if (result == null) return "The edge selection is no longer valid.";
                break;
            }
            case "Shade smooth": case "Shade flat":
                if(mesh is not KiwiModelMesh shadingSource)return "Shading requires an editable model mesh.";
                result = SetGlobalShading(shadingSource, kind == "Shade smooth");
                break;
            case "Extrude" when mode == "Edge":
            {
                var edgeOutput = _geometry.ExtrudeBoundaryEdges(mesh, elements, amount);
                if (edgeOutput.Count == 0)
                    return "Select compatible boundary edges to extrude.";
                result = edgeOutput["mesh"].As<Resource>();
                chosen = edgeOutput["selection"].AsInt32Array();
                break;
            }
            case "Extrude":case "Extrude individual":case "Inset":
                if(mode!="Face"||elements.Length==0)return "Select faces first (4).";var output=kind=="Inset"?_geometry.inset(mesh,elements,amount):_geometry.extrude(mesh,elements,amount,kind=="Extrude individual");if(output.Count==0)return "The selected region cannot be inset with this amount or boundary.";result=output["mesh"].As<Resource>();chosen=output["selection"].AsInt32Array();break;
            case "Bridge edges":
                if (mode != "Edge" || _geometry.BridgeBoundaryEdges(mesh, elements) is not Resource bridge)
                    return "Select two boundary edges or two closed boundary loops.";
                result = bridge;
                break;
            case "Collapse edges":
                if (mode != "Edge" || elements.Length == 0)
                    return "Select edges to collapse.";
                result = _geometry.CollapseEdges(mesh, elements);
                if (result == null)
                    return "These edges cannot collapse without damaging the mesh.";
                break;
            case "Slide edge":
                if (mode != "Edge" || elements.Length != 1)
                    return "Select one edge to slide along a neighboring quad.";
                result = _geometry.SlideEdge(mesh, elements[0], amount);
                if (result == null)
                    return "Slide needs a quad on that side and room to move without folding faces.";
                break;
            case "Subdivide":result=mode=="Edge"&&elements.Length>0?_geometry.subdivide_edges(mesh,elements):_geometry.subdivide(mesh,mode=="Face"?elements:Array.Empty<int>());break;
            case "Connect vertices":
                if (mode != "Vertex" || elements.Length != 2)
                    return "Select two vertices on the same face.";
                result = _geometry.ConnectVertices(mesh, elements[0], elements[1]);
                if (result == null)
                    return "Choose a diagonal that lies inside one flat face.";
                break;
            case "Connect edges":
                if (mode != "Edge" || elements.Length != 2 || _geometry.ConnectEdges(mesh, elements[0], elements[1]) is not { } cut)
                    return "Select two edges whose midpoints can be joined inside one flat face.";
                result = cut.Mesh;
                chosen = new[] { cut.Edge };
                break;
            case "Triangles to Quads":
                if (mode != "Object" && (mode != "Face" || elements.Length == 0))
                    return "Select a mesh or neighboring triangle faces.";
                if (_geometry.JoinTrianglePairs(mesh, mode == "Face" ? elements : null) is not { } conversion)
                    return "No adjacent, coplanar triangle pairs share a continuous material and UV mapping.";
                result = conversion.Mesh;
                chosen = mode == "Face" ? conversion.Selection : Array.Empty<int>();
                break;
            case "Quadrangulate":
                if (mode != "Object" && (mode != "Face" || elements.Length == 0))
                    return "Select a mesh or triangle faces to quadrangulate.";
                if (_geometry.JoinTrianglePairs(mesh, mode == "Face" ? elements : null, amount) is not { } quads)
                    return "No compatible triangle pairs fit the chosen angle, material, UV, and edge constraints.";
                result = quads.Mesh;
                chosen = mode == "Face" ? quads.Selection : Array.Empty<int>();
                break;
            case "Bevel":
            {
                if(mode!="Object"&&(mode is not ("Edge" or "Face")||elements.Length==0))
                    return "Select edges or faces to bevel, or switch to Object mode to bevel the whole mesh.";
                var edges=mode=="Edge"?elements.ToList():new List<int>();if(mode=="Face"&&elements.Length>0){var topology=_meshes.edges(mesh);for(int i=0;i<topology.Count;i++)if(topology[i]["faces"].AsInt32Array().Any(selectedSet.Contains))edges.Add(i);}
                if(mode!="Object"&&edges.Count==0)return "The selected faces do not contain any bevelable edges.";
                result=_geometry.bevel(mesh,edges.ToArray(),amount,bevelSegments,bevelProfile);if(result==null)return "Bevel could not be built. Try a larger width or fewer segments for tiny details. Convex bevels have a 64-plane budget; whole-object concave bevels support up to 256 edges. Some complex corners and non-manifold edges are not supported.";break;
            }
            case "Weld":
            {
                int[] selected = mode == "Object" ? Array.Empty<int>() : SelectedVerticesForEdit(owner);
                if (mode != "Object" && selected.Length < 2) return "Select at least two vertices to weld.";
                result = item is KiwiModelComponent { geometry_source: ArrayMesh }
                    ? _geometry.WeldWithOrigins(mesh, amount, mode=="Object"?null:selected)
                    : mode == "Object" ? _geometry.weld(mesh, amount) : _geometry.WeldSelected(mesh, amount, selected);
                break;
            }
            case "Smooth":
            {
                int[] selected = mode == "Object" ? Array.Empty<int>() : SelectedVerticesForEdit(owner);
                if (mode != "Object" && selected.Length == 0) return "Select vertices, edges, or faces to smooth.";
                result = mode == "Object" ? _geometry.smooth_mesh(mesh, amount, 1) :
                    _geometry.SmoothSelectedMesh(mesh, amount, selected);
                break;
            }
            case "Flip normals":
            {
                if(mode!="Object"&&(mode!="Face"||elements.Length==0))
                    return "Select faces to flip, or use Object mode to flip the entire mesh.";
                result=_meshes.copy_mesh(mesh);
                ModelFaceWindingOperations.Flip(result, mode == "Face" && elements.Length > 0 ? selectedSet : null);
                break;
            }
            case "Make winding consistent":
                result = _geometry.ConsistentWinding(mesh);
                if (result == null) return "Winding cannot be made consistent on a non-manifold or non-orientable mesh.";
                break;
            case "Delete":
            {
                var removed=new List<int>();var vertices=new HashSet<int>(SelectedVerticesForEdit(owner));var faces=mesh.Get("faces").AsGodotArray();for(int f=0;f<faces.Count;f++){if(mode=="Face"&&selectedSet.Contains(f))removed.Add(f);else if(mode!="Face"&&faces[f].AsInt32Array().Any(vertices.Contains))removed.Add(f);}
                if(removed.Count==0)return "The selected elements no longer reference any faces.";
                result=_geometry.remove_faces(mesh,removed.ToArray());chosen=Array.Empty<int>();break;
            }
        }
        if(result==null)return "Unsupported operation.";
        if(result.Get("faces").AsGodotArray().Count==0&&mesh.Get("faces").AsGodotArray().Count>0&&kind!="Delete")return "Operation would remove the mesh. Use a smaller amount.";
        string[] errors=_meshes.validate(result,true);if(errors.Length>0)return "Operation cancelled: "+errors[0];
        ArrayMesh? importedShading=null;
        Godot.Collections.Array<Material>? importedMaterials=null;
        if((kind is "Subdivide" or "Connect edges")&&item is KiwiModelComponent {geometry_source:ArrayMesh subdivisionSource} subdivisionItem&&
           mesh is KiwiModelMesh subdivisionOriginal&&result is KiwiModelMesh subdivisionResult)
        {
            long hash=GD.Hash(new Godot.Collections.Array {subdivisionOriginal.vertices,subdivisionOriginal.faces,subdivisionOriginal.uv,subdivisionOriginal.materials,subdivisionOriginal.corner_colors});
            if(subdivisionItem.geometry_source_hash!=hash)return "The imported geometry source is stale; the edit was canceled to protect its surface data.";
            int[] subdivisionSelection=mode=="Face"||mode=="Edge"&&elements.Length>0?elements:Array.Empty<int>();
            using var provenance=kind=="Connect edges"&&elements.Length==2
                ?_geometry.ConnectEdgesProvenance(subdivisionOriginal,subdivisionResult,elements[0],elements[1])
                :_geometry.SubdivisionProvenance(subdivisionOriginal,subdivisionResult,subdivisionSelection,mode=="Edge"&&elements.Length>0);
            if(provenance.Count==0)return "The edit could not identify the original face corners.";
            using var generated=subdivisionResult.render_mesh(subdivisionItem.surface_materials);
            int[] surfaces=RenderedMaterialOrder(subdivisionResult);
            var corners=ModelExtrudedShapeOrigins.SubdivisionCorners(subdivisionOriginal,subdivisionResult,subdivisionSource,generated,
                provenance["face_origins"].AsInt32Array(),provenance["vertex_origins"].AsGodotArray<int[]>(),surfaces,subdivisionItem.surface_materials);
            if(corners==null)return "The edit could not match the imported surface corners safely.";
            importedShading=ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(subdivisionSource,generated,surfaces,corners);
            if(importedShading==null)return "The edit could not preserve the imported blend shapes or surface attributes.";
            importedMaterials=new Godot.Collections.Array<Material>();
            foreach(int surface in surfaces)
                importedMaterials.Add(surface<subdivisionItem.surface_materials.Count?subdivisionItem.surface_materials[surface]:subdivisionSource.SurfaceGetMaterial(surface));
            var surfaceMap=surfaces.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
            subdivisionResult.materials=subdivisionResult.materials.Select(index=>surfaceMap[index]).ToArray();
        }
        if(kind=="Weld"&&item is KiwiModelComponent {geometry_source:ArrayMesh weldSource} weldItem &&
           mesh is KiwiModelMesh weldOriginal&&result is KiwiModelMesh weldResult)
        {
            long hash=GD.Hash(new Godot.Collections.Array {weldOriginal.vertices,weldOriginal.faces,weldOriginal.uv,weldOriginal.materials,weldOriginal.corner_colors});
            if(weldItem.geometry_source_hash!=hash||!weldResult.HasMeta("weld_source_vertices")||!weldResult.HasMeta("weld_source_faces"))
                return "The imported source or weld correspondence changed; the edit was canceled.";
            var groups=weldResult.GetMeta("weld_source_vertices").AsGodotArray<int[]>();
            var weldDeltas=ModelExtrudedShapeOrigins.WeldShapeDeltas(weldSource,weldOriginal,weldResult,groups);
            if(weldDeltas==null&&ModelExtrudedShapeOrigins.WeldShapesCompatible(weldSource,weldOriginal,groups))
                weldDeltas=new Dictionary<Vector3,Vector3[]>();
            if(weldDeltas==null)
                return "The welded vertices have ambiguous imported shape targets.";
            using var generated=weldResult.render_mesh(weldItem.surface_materials);
            int[] surfaces=RenderedMaterialOrder(weldResult);
            var corners=ModelExtrudedShapeOrigins.SubdivisionCorners(weldOriginal,weldResult,weldSource,generated,
                weldResult.GetMeta("weld_source_faces").AsInt32Array(),groups,surfaces,weldItem.surface_materials,
                filterOriginsToFace:true,verifyTargetUvs:false);
            if(corners==null)return "The welded imported corners cannot be matched safely.";
            importedShading=ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(weldSource,generated,surfaces,corners,weldDeltas:weldDeltas);
            if(importedShading==null)return "The weld could not preserve imported shapes or surface attributes.";
            importedMaterials=new Godot.Collections.Array<Material>();
            foreach(int surface in surfaces)
                importedMaterials.Add(surface<weldItem.surface_materials.Count?weldItem.surface_materials[surface]:weldSource.SurfaceGetMaterial(surface));
            var remap=surfaces.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
            weldResult.materials=weldResult.materials.Select(index=>remap[index]).ToArray();
            weldResult.RemoveMeta("weld_source_vertices");weldResult.RemoveMeta("weld_source_faces");
        }
        if(kind=="Bridge edges"&&item is KiwiModelComponent {geometry_source:ArrayMesh bridgeSource} bridgeItem &&
           mesh is KiwiModelMesh bridgeOriginal&&result is KiwiModelMesh bridgeResult)
        {
            long hash=GD.Hash(new Godot.Collections.Array {bridgeOriginal.vertices,bridgeOriginal.faces,bridgeOriginal.uv,bridgeOriginal.materials,bridgeOriginal.corner_colors});
            if(bridgeItem.geometry_source_hash!=hash)return "The imported source changed; bridge was canceled.";
            using var generated=bridgeResult.render_mesh(bridgeItem.surface_materials);
            int[] surfaces=RenderedMaterialOrder(bridgeResult);
            var sourceCorners=ModelExtrudedShapeOrigins.BridgeSourceCorners(bridgeOriginal,bridgeResult,bridgeSource,generated,surfaces);
            importedShading=sourceCorners==null?null:ModelExtrudedShapeOrigins.RebuildPositionShapes(bridgeSource,generated,
                new Dictionary<Vector3,Vector3>(),surfaces,sourceCorners.Uvs,sourceCornerIndices:sourceCorners.Indices);
            if(importedShading==null)return "Bridge corners cannot be matched uniquely to the imported shape and surface data.";
            importedMaterials=new Godot.Collections.Array<Material>();
            foreach(int surface in surfaces)
                importedMaterials.Add(surface<bridgeItem.surface_materials.Count?bridgeItem.surface_materials[surface]:bridgeSource.SurfaceGetMaterial(surface));
            var remap=surfaces.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
            bridgeResult.materials=bridgeResult.materials.Select(index=>remap[index]).ToArray();
        }
        if(item is KiwiModelComponent { geometry_source: ArrayMesh morphSource } && morphSource.GetBlendShapeCount()>0 &&
            result is KiwiModelMesh shadingMesh && (kind is "Mark hard edges" or "Mark smooth edges" or "Shade smooth" or "Shade flat" or "Flip normals" or "Make winding consistent" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)" or "Triangles to Quads" or "Quadrangulate" or "Connect vertices" or "Delete" or "Smooth" or "Slide edge"))
        {
            long sourceHash=GD.Hash(new Godot.Collections.Array {mesh.Get("vertices"),mesh.Get("faces"),mesh.Get("uv"),mesh.Get("materials"),mesh.Get("corner_colors")});
            if(item.Get("geometry_source_hash").AsInt64()!=sourceHash)
                return "The imported blend-shape source is stale; the edit was canceled to protect its shape targets.";
            importedShading=_importedShading.rebuild(morphSource,shadingMesh,shadingMesh.smooth,
                kind.StartsWith("Unwrap UV",StringComparison.Ordinal)||kind=="Slide edge",
                sourceTopology:kind is "Delete" or "Smooth" or "Slide edge" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)"?mesh as KiwiModelMesh:null,allowRemovedFaces:kind=="Delete");
            if(importedShading==null)return "This edit could not preserve the imported blend-shape triangles and vertex attributes; it was canceled.";
            if(kind=="Delete")
            {
                int[] retained=shadingMesh.materials.Distinct().OrderBy(index=>index).ToArray();
                if(retained.Length!=importedShading.GetSurfaceCount()||retained.Any(index=>index<0||index>=morphSource.GetSurfaceCount()))
                    return "Could not remap the surviving blend-shape material surfaces.";
                var originalMaterials=item.Get("surface_materials").AsGodotArray<Material>();
                importedMaterials=new Godot.Collections.Array<Material>();
                foreach(int index in retained)
                    importedMaterials.Add(index<originalMaterials.Count?originalMaterials[index]:morphSource.SurfaceGetMaterial(index));
                var surfaceMap=retained.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
                shadingMesh.materials=shadingMesh.materials.Select(index=>surfaceMap[index]).ToArray();
            }
        }
        if(importedShading==null && item is KiwiModelComponent { geometry_source: ArrayMesh plainSource } &&
           plainSource.GetBlendShapeCount()==0 && result is KiwiModelMesh plainMesh &&
           kind is "Mark hard edges" or "Mark smooth edges" or "Shade smooth" or "Shade flat" or "Flip normals" or
               "Make winding consistent" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)" or "Triangles to Quads" or
               "Quadrangulate" or "Connect vertices" or "Delete" or "Smooth" or "Slide edge")
        {
            long originalHash=GD.Hash(new Godot.Collections.Array {mesh.Get("vertices"),mesh.Get("faces"),mesh.Get("uv"),mesh.Get("materials"),mesh.Get("corner_colors")});
            bool importedSourceCurrent=item.Get("geometry_source_hash").AsInt64()==originalHash;
            if(importedSourceCurrent)
            {
                // Preserve imported UV sets, colors, and other surface data
                // when the topology can be matched unambiguously.
                importedShading=_importedShading.rebuild(plainSource,plainMesh,plainMesh.smooth,
                    kind.StartsWith("Unwrap UV",StringComparison.Ordinal)||kind=="Slide edge",
                    sourceTopology:kind is "Delete" or "Smooth" or "Slide edge" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)"?mesh as KiwiModelMesh:null,
                    allowRemovedFaces:kind=="Delete");
                if(importedShading==null)
                {
                    // Falling back to the native mesh would silently discard
                    // imported channels such as UV2, tangents and custom data.
                    if(!ReferenceEquals(result,mesh))result.Dispose();
                    return "The edit could not preserve the imported surface attributes; the original mesh was retained.";
                }
            }
            if(kind=="Connect vertices"&&importedShading==null)
                return "This diagonal cannot preserve the imported surface attributes. Choose an existing rendered diagonal or convert the mesh first.";
            if(kind=="Delete")
            {
                if(importedShading==null)return "The deleted faces cannot be matched safely to the imported surface attributes.";
                int[] retained=plainMesh.materials.Distinct().OrderBy(index=>index).ToArray();
                if(retained.Length!=importedShading.GetSurfaceCount()||retained.Any(index=>index<0||index>=plainSource.GetSurfaceCount()))
                    return "Could not remap the surviving imported material surfaces.";
                var originalMaterials=item.Get("surface_materials").AsGodotArray<Material>();
                importedMaterials=new Godot.Collections.Array<Material>();
                foreach(int index in retained)
                    importedMaterials.Add(index<originalMaterials.Count?originalMaterials[index]:plainSource.SurfaceGetMaterial(index));
                var surfaceMap=retained.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
                plainMesh.materials=plainMesh.materials.Select(index=>surfaceMap[index]).ToArray();
            }
        }
        KiwiRigBinding? updatedRigid=null;
        if(rigidBinding!=null)
        {
            var native=item as KiwiModelComponent;
            var materials=importedMaterials??native!.surface_materials;
            ArrayMesh updatedMesh=importedShading??_meshes.render_mesh(result,materials);
            if(importedShading!=null)
                for(int surface=0;surface<Math.Min(materials.Count,updatedMesh.GetSurfaceCount());surface++)
                    updatedMesh.SurfaceSetMaterial(surface,materials[surface]);
            updatedRigid=rigidBinding.copy_binding();updatedRigid.source_mesh=updatedMesh;
            updatedRigid._topology=new Godot.Collections.Dictionary();updatedRigid.revision++;
        }
        void Apply()
        {
            item.Set("mesh",result);item.Set("generator","");
            if(updatedRigid!=null){item.Set("binding",updatedRigid);item.Set("skin",default(Variant));item.Set("skin_mesh",default(Variant));}
            if(importedShading!=null)
            {
                item.Set("geometry_source",importedShading);
                if(importedMaterials!=null)item.Set("surface_materials",importedMaterials);
                item.Set("geometry_source_hash",GD.Hash(new Godot.Collections.Array {result.Get("vertices"),result.Get("faces"),result.Get("uv"),result.Get("materials"),result.Get("corner_colors")}));
            }
            else if(kind is "Mark hard edges" or "Mark smooth edges" or "Shade smooth" or "Shade flat" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)")
                // Shading flags are not part of the geometry-source hash.
                // Force a rebuild so an imported original does not mask the
                // user's new smooth/flat setting in the viewport and scene.
                item.Set("geometry_source_hash",-1L);
            owner.Set("elements",kind is "Extrude" or "Extrude individual" or "Inset" or "Slide edge" or "Triangles to Quads" or "Quadrangulate" or "Connect vertices" or "Connect edges" or "Smooth" or "Flip normals" or "Shade smooth" or "Shade flat" or "Mark hard edges" or "Mark smooth edges"?chosen:Array.Empty<int>());
        }
        if(preview){Apply();Changed(owner);}else Action(owner,kind,Apply);return "";
    }

    private string EditWeightedMesh(KiwiModelSession session, KiwiModelComponent item, string edit, double amount, int bevelSegments=1,double bevelProfile=.5,bool preview=false,int[]? subdivisionEdges=null)
    {
        if (item.binding is not { rigid_bone_id.Length: 0, source_mesh: ArrayMesh donorMesh } donor ||
            item.mesh == null || HasActiveModifiers(item))
            return "Weighted topology edits require a native soft-bound mesh without imported geometry, morphs or live modifiers.";
        bool importedExtrusion=item.geometry_source==donorMesh&&
            ((session.mode=="Face"&&edit is ("Inset" or "Extrude" or "Extrude individual"))||
             (session.mode=="Edge"&&edit=="Extrude"));
        bool importedDuplicate=item.geometry_source==donorMesh&&session.mode=="Face"&&edit=="Duplicate faces";
        bool importedSubdivision=item.geometry_source==donorMesh&&edit=="Subdivide";
        bool importedBridge=item.geometry_source==donorMesh&&edit=="Bridge edges"&&session.mode=="Edge";
        bool importedWeld=item.geometry_source==donorMesh&&edit=="Weld";
        bool importedEdgeConnect=item.geometry_source==donorMesh&&edit=="Connect edges"&&session.mode=="Edge"&&session.elements.Length==2;
        bool importedEdit=item.geometry_source==donorMesh && (importedExtrusion||importedDuplicate||importedSubdivision||importedEdgeConnect||importedBridge||importedWeld||edit is "Delete" or "Smooth" or "Slide edge" or
            "Flip normals" or "Make winding consistent" or "Mark hard edges" or "Mark smooth edges" or
            "Shade smooth" or "Shade flat" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)" or "Triangles to Quads" or "Quadrangulate" or "Connect vertices");
        if((item.geometry_source!=null||donorMesh.GetBlendShapeCount()>0)&&!importedEdit)
            return "This edit cannot yet preserve the imported soft skin's shape data.";
        if(importedEdit)
        {
            long hash=GD.Hash(new Godot.Collections.Array {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors});
            if(item.geometry_source_hash!=hash)return "The imported skin source is stale; the edit was canceled.";
        }
        // Reversing winding leaves every position and UV corner unchanged;
        // the transfer below can preserve its locked weights exactly.
        if (session.document.component(item.skeleton_id) is not { is_skeleton: true } rig)
            return "The mesh needs its original armature before editing the topology.";

        var mesh = item.mesh;
        int[] selectedVertices = (edit is "Weld" or "Smooth") && session.mode != "Object" ? SelectedVertices(session, true) : Array.Empty<int>();
        if (edit == "Weld" && session.mode != "Object" && selectedVertices.Length < 2)
            return "Select at least two vertices to weld.";
        if (edit == "Smooth" && session.mode != "Object" && selectedVertices.Length == 0)
            return "Select vertices, edges, or faces to smooth.";
        Dictionary<Vector3, Vector3>? sourcePositions = null;
        int[] faceOrigins=Array.Empty<int>();
        int[]? resultSelection = null;
        KiwiModelMesh? edited = edit switch
        {
            "Unwrap UV (face atlas)" => UnwrapFaceAtlas(mesh),
            "Unwrap UV (seams)" => UnwrapSeamCharts(mesh),
            "Subdivide" when subdivisionEdges!=null => (KiwiModelMesh)_geometry.subdivide_edges(mesh,subdivisionEdges),
            "Subdivide" when session.mode == "Object" => (KiwiModelMesh)_geometry.subdivide(mesh, Array.Empty<int>()),
            "Subdivide" when session.mode == "Face" && session.elements.Length > 0 => (KiwiModelMesh)_geometry.subdivide(mesh, session.elements),
            "Subdivide" when session.mode == "Face" => (KiwiModelMesh)_geometry.subdivide(mesh, Array.Empty<int>()),
            "Subdivide" when session.mode == "Edge" && session.elements.Length > 0 => (KiwiModelMesh)_geometry.subdivide_edges(mesh, session.elements),
            "Subdivide" when session.mode == "Edge" => (KiwiModelMesh)_geometry.subdivide(mesh, Array.Empty<int>()),
            "Weld" when double.IsFinite(amount) => (KiwiModelMesh)(importedWeld
                ? _geometry.WeldWithOrigins(mesh,amount,session.mode=="Object"?null:selectedVertices)
                : session.mode == "Object" ? _geometry.weld(mesh, amount) : _geometry.WeldSelected(mesh, amount, selectedVertices)),
            "Smooth" when double.IsFinite(amount) => (KiwiModelMesh)(session.mode == "Object"
                ? _geometry.smooth_mesh(mesh, amount, 1) : _geometry.SmoothSelectedMesh(mesh, amount, selectedVertices)),
            "Triangles to Quads" when session.mode == "Object" => _geometry.JoinTrianglePairs(mesh, null)?.Mesh as KiwiModelMesh,
            "Triangles to Quads" when session.mode == "Face" && session.elements.Length > 0 =>
                WeightedJoinTriangles(mesh, session.elements, 0, out resultSelection),
            "Quadrangulate" when session.mode == "Object" => _geometry.JoinTrianglePairs(mesh, null, amount)?.Mesh as KiwiModelMesh,
            "Quadrangulate" when session.mode == "Face" && session.elements.Length > 0 =>
                WeightedJoinTriangles(mesh, session.elements, amount, out resultSelection),
            "Flip normals" when session.mode == "Object" => FlipWeightedNormals(mesh, null),
            "Flip normals" when session.mode == "Face" && session.elements.Length > 0 => FlipWeightedNormals(mesh, session.elements),
            "Make winding consistent" => _geometry.ConsistentWinding(mesh),
            "Mark hard edges" or "Mark smooth edges" => SetHardEdges(mesh, session.elements, edit == "Mark hard edges") as KiwiModelMesh,
            "Shade smooth" or "Shade flat" => SetGlobalShading(mesh, edit == "Shade smooth"),
            "Inset" when session.elements.Length > 0 && double.IsFinite(amount) => WeightedInset(mesh, session.elements, amount, out sourcePositions,out faceOrigins),
            "Extrude" when session.mode == "Edge" && session.elements.Length > 0 && double.IsFinite(amount) =>
                WeightedExtrudeEdges(mesh, session.elements, amount, out sourcePositions, out resultSelection,out faceOrigins),
            "Extrude" or "Extrude individual" when session.mode == "Face" && session.elements.Length > 0 && double.IsFinite(amount) =>
                WeightedExtrude(mesh, session.elements, amount, edit == "Extrude individual", out sourcePositions,out faceOrigins),
            "Connect vertices" when session.elements.Length == 2 =>
                _geometry.ConnectVertices(mesh, session.elements[0], session.elements[1]) as KiwiModelMesh,
            "Connect edges" when session.elements.Length == 2 =>
                WeightedConnectEdges(mesh, session.elements, out resultSelection),
            "Collapse edges" when session.elements.Length > 0 =>
                _geometry.CollapseEdges(mesh, session.elements) as KiwiModelMesh,
            "Bridge edges" when session.elements.Length >= 2 =>
                _geometry.BridgeBoundaryEdges(mesh, session.elements) as KiwiModelMesh,
            "Slide edge" when session.elements.Length == 1 && double.IsFinite(amount) =>
                _geometry.SlideEdge(mesh, session.elements[0], amount) as KiwiModelMesh,
            "Bevel" when double.IsFinite(amount) => WeightedBevel(mesh, session.mode, session.elements, amount, bevelSegments, bevelProfile),
            "Duplicate faces" when session.elements.Length > 0 => WeightedDuplicateFaces(mesh, session.elements, out resultSelection, out faceOrigins),
            "Delete" when session.elements.Length > 0 => WeightedDelete(mesh, session),
            _ => null
        };
        if (edited == null) return "No compatible topology change could be made.";
        if (edit is "Inset" or "Extrude" or "Extrude individual" && sourcePositions == null)
            return "The edit produces vertices with conflicting source positions and cannot preserve their skin weights.";
        if (edit is "Inset" or "Extrude" or "Extrude individual" &&
            !OriginsDistinctFromRetainedVertices(mesh,edited,sourcePositions!))
            return "The edit places a generated vertex on a retained vertex with different skin-weight origins.";
        if (edit is "Smooth" or "Slide edge")
        {
            sourcePositions = PositionOrigins(edited.vertices, mesh.vertices);
            if(sourcePositions==null||sourcePositions.Count!=edited.vertices.Distinct().Count())
                return "The edit places vertices with different origins at the same position and cannot preserve their skin weights.";
        }
        var errors = edited.validate();
        if (errors.Length > 0) return errors[0];
        if (edited.faces.Count == 0 && mesh.faces.Count > 0)
            return "The edit would remove the entire bound mesh. Delete the component instead.";
        if (edit == "Subdivide" && edited.vertices.Length <= mesh.vertices.Length)
            return "No selected geometry could be subdivided.";
        if (edit == "Weld" && edited.vertices.Length == mesh.vertices.Length)
            return "No vertices were within the weld distance.";
        // A small input can still produce a very large bevel or extrusion.
        // Bound the generated topology before constructing render buffers or
        // transferring weights on the interactive preview path.
        if (preview && (edited.vertices.Length > 6000 || edited.faces.Count > 5000 ||
            edited.faces.Sum(face => (long)face.Length) > 18000))
            return "Preview is too large; use Apply to perform this weighted edit.";
        ArrayMesh source;
        Godot.Collections.Array<Material>? importedMaterials=null;
        int[]? importedSurfaces=null;
        Vector2[][]? sourceCornerUvs=null;
        int[][]? sourceCornerIndices=null;
        bool exactImportedSurfaceEdit=false;
        int[][][]? subdivisionCorners=null;
        Godot.Collections.Array<int[]>? weldGroups=null;
        if(importedEdit)
        {
            ArrayMesh? rebuilt;
            if(importedSubdivision||importedEdgeConnect)
            {
                using var provenance=importedEdgeConnect?_geometry.ConnectEdgesProvenance(mesh,edited,session.elements[0],session.elements[1]):
                    _geometry.SubdivisionProvenance(mesh,edited,subdivisionEdges??(session.mode=="Object"?Array.Empty<int>():session.elements),subdivisionEdges!=null||session.mode=="Edge"&&session.elements.Length>0);
                if(provenance.Count==0)return "The edit could not identify the original skin corners.";
                using var generated=edited.render_mesh(item.surface_materials);
                importedSurfaces=RenderedMaterialOrder(edited);
                subdivisionCorners=ModelExtrudedShapeOrigins.SubdivisionCorners(mesh,edited,donorMesh,generated,
                    provenance["face_origins"].AsInt32Array(),provenance["vertex_origins"].AsGodotArray<int[]>(),importedSurfaces,item.surface_materials,donor);
                rebuilt=subdivisionCorners==null?null:ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(donorMesh,generated,importedSurfaces,subdivisionCorners);
            }
            else if(importedWeld)
            {
                if(!edited.HasMeta("weld_source_vertices")||!edited.HasMeta("weld_source_faces"))
                    return "The weld source correspondence is unavailable.";
                weldGroups=edited.GetMeta("weld_source_vertices").AsGodotArray<int[]>();
                var weldDeltas=ModelExtrudedShapeOrigins.WeldShapeDeltas(donorMesh,mesh,edited,weldGroups);
                if(weldDeltas==null&&ModelExtrudedShapeOrigins.WeldShapesCompatible(donorMesh,mesh,weldGroups))
                    weldDeltas=new Dictionary<Vector3,Vector3[]>();
                if(weldDeltas==null)
                    return "The welded vertices have ambiguous imported shape targets.";
                using var generated=edited.render_mesh(item.surface_materials);
                importedSurfaces=RenderedMaterialOrder(edited);
                subdivisionCorners=ModelExtrudedShapeOrigins.SubdivisionCorners(mesh,edited,donorMesh,generated,
                    edited.GetMeta("weld_source_faces").AsInt32Array(),weldGroups,importedSurfaces,item.surface_materials,donor,
                    filterOriginsToFace:true,verifyTargetUvs:false);
                rebuilt=subdivisionCorners==null?null:ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(donorMesh,generated,importedSurfaces,subdivisionCorners,weldDeltas:weldDeltas);
            }
            else if(importedBridge)
            {
                using var generated=edited.render_mesh(item.surface_materials);
                importedSurfaces=RenderedMaterialOrder(edited);
                var sourceCorners=ModelExtrudedShapeOrigins.BridgeSourceCorners(mesh,edited,donorMesh,generated,importedSurfaces,donor);
                sourceCornerUvs=sourceCorners?.Uvs;sourceCornerIndices=sourceCorners?.Indices;
                rebuilt=sourceCorners==null?null:ModelExtrudedShapeOrigins.RebuildPositionShapes(donorMesh,generated,
                    new Dictionary<Vector3,Vector3>(),importedSurfaces,sourceCornerUvs,sourceCornerIndices:sourceCornerIndices);
            }
            else if(importedExtrusion||importedDuplicate)
            {
                using var generated=edited.render_mesh(item.surface_materials);
                importedSurfaces=RenderedMaterialOrder(edited);
                var origins=sourcePositions??new Dictionary<Vector3,Vector3>();
                sourceCornerUvs=ModelExtrudedShapeOrigins.SourceCornerUvs(mesh,edited,generated,faceOrigins,importedSurfaces,origins);
                if(sourceCornerUvs!=null)
                    sourceCornerIndices=ModelExtrudedShapeOrigins.DuplicateCornerIndices(mesh,edited,donorMesh,generated,faceOrigins,importedSurfaces,sourceCornerUvs,item.surface_materials,importedExtrusion?origins:null,donor);
                rebuilt=ModelExtrudedShapeOrigins.RebuildPositionShapes(donorMesh,generated,origins,importedSurfaces,sourceCornerUvs,
                    sourceCornerIndices:sourceCornerIndices);
            }
            else if(edit.StartsWith("Unwrap UV",StringComparison.Ordinal) || edit is
                "Mark hard edges" or "Mark smooth edges" or "Shade smooth" or "Shade flat" or "Flip normals" or
                "Make winding consistent" or "Triangles to Quads" or "Quadrangulate" or "Connect vertices")
            {
                bool unwrap=edit.StartsWith("Unwrap UV",StringComparison.Ordinal);
                exactImportedSurfaceEdit=true;
                var cornerMap=new List<int[]>();
                rebuilt=_importedShading.RebuildWithCornerMap(donorMesh,edited,edited.smooth,
                    useTopologyUv:unwrap,sourceTopology:unwrap?mesh:null,preserveCornerNormals:false,cornerMap:cornerMap);
                if(rebuilt!=null)
                {
                    sourceCornerIndices=cornerMap.ToArray();
                    sourceCornerUvs=ModelUvImportedEdit.SourceUvs(donorMesh,rebuilt,sourceCornerIndices);
                    if(sourceCornerUvs==null){rebuilt.Dispose();rebuilt=null;}
                }
            }
            else rebuilt=_importedShading.rebuild(donorMesh,edited,edited.smooth,
                useTopologyUv:edit.StartsWith("Unwrap UV",StringComparison.Ordinal)||edit=="Slide edge",
                sourceTopology:edit is "Delete" or "Smooth" or "Slide edge" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)"?mesh:null,allowRemovedFaces:edit=="Delete");
            if(rebuilt==null)return "Could not preserve the imported skin's shape data and surface attributes.";
            source=rebuilt;
            if(!RigBindingGeometry.PreservesRelativeDirections(source,donor.mesh_to_rig))
            {source.Dispose();return "The skin transform cannot safely preserve relative blend-shape shading.";}
            if(exactImportedSurfaceEdit)
            {
                // Rebuilding preserves source surface order, including
                // repeated or sparse logical material slots. Keep the slot
                // list and face assignments rather than compacting them.
                if(!ModelUvImportedEdit.PreserveSurfaceMaterials(item,edited,source,donorMesh))
                {source.Dispose();return "Could not preserve the imported skin's material slots.";}
                importedSurfaces=Enumerable.Range(0,source.GetSurfaceCount()).ToArray();
            }
            else
            {
                importedSurfaces??=edited.materials.Distinct().OrderBy(index=>index).ToArray();
                if(importedSurfaces.Length!=source.GetSurfaceCount()||importedSurfaces.Any(index=>index<0||index>=donorMesh.GetSurfaceCount()))
                {source.Dispose();return "Could not remap the surviving imported skin surfaces.";}
                importedMaterials=new Godot.Collections.Array<Material>();
                foreach(int index in importedSurfaces)
                    importedMaterials.Add(index<item.surface_materials.Count?item.surface_materials[index]:donorMesh.SurfaceGetMaterial(index));
                for(int surface=0;surface<importedMaterials.Count;surface++)source.SurfaceSetMaterial(surface,importedMaterials[surface]);
                var remap=importedSurfaces.Select((oldIndex,newIndex)=>(oldIndex,newIndex)).ToDictionary(pair=>pair.oldIndex,pair=>pair.newIndex);
                edited.materials=edited.materials.Select(index=>remap[index]).ToArray();
            }
        }
        else source=edited.render_mesh(item.surface_materials);
        long vertices = Enumerable.Range(0, source.GetSurfaceCount()).Sum(index => (long)source.SurfaceGetArrayLen(index));
        if (vertices > RigWeighting.MaxVertices)
        { source.Dispose(); return "Weighted topology edits support up to 100,000 resulting render vertices."; }
        // Render surfaces are emitted in first-material-use order. Removing
        // faces can shift their numeric indices, so map each surviving material
        // back to its original donor surface before copying exact weights.
        int[] donorMaterials = importedEdit?Enumerable.Range(0,donorMesh.GetSurfaceCount()).ToArray():RenderedMaterialOrder(mesh);
        int[] targetMaterials = importedSurfaces??RenderedMaterialOrder(edited);
        if (donorMaterials.Length != donorMesh.GetSurfaceCount() || targetMaterials.Length != source.GetSurfaceCount())
        { source.Dispose(); return "Could not match the edited material surfaces to the original skin."; }
        int[] sourceSurfaces = targetMaterials.Select(material => Array.IndexOf(donorMaterials, material)).ToArray();
        if(importedEdit && exactImportedSurfaceEdit &&
           !sourceSurfaces.SequenceEqual(Enumerable.Range(0,source.GetSurfaceCount())))
        { source.Dispose(); return "The edit could not safely match the original skin surfaces."; }
        var transfer = RigWeightTransfer.Create(donor, static () => false);
        Dictionary<Vector3,RigWeightTransfer.WeldWeightRow>? weldWeights=null;
        if(importedWeld&&transfer!=null&&weldGroups!=null)
        {
            weldWeights=transfer.WeldWeights(mesh,edited,weldGroups);
            if(weldWeights==null&&transfer.WeldWeightsCompatible(mesh,weldGroups))
                weldWeights=new Dictionary<Vector3,RigWeightTransfer.WeldWeightRow>();
        }
        if(importedWeld&&weldWeights==null)
        {
            string reason=transfer?.LastError??"";source.Dispose();
            return reason.Length>0?reason:"The welded vertices cannot preserve their skin influences.";
        }
        var binding = subdivisionCorners!=null?transfer?.TransferSubdivision(source,donor.mesh_to_rig,static()=>false,sourceSurfaces,subdivisionCorners,welded:importedWeld,weldWeights:weldWeights):
            transfer?.Transfer(source, donor.mesh_to_rig, static () => false, preserveCorners: true,
            requireExactCorners: importedEdit || edit is "Unwrap UV (face atlas)" or "Unwrap UV (seams)" or "Flip normals" or "Make winding consistent" or "Mark hard edges" or "Mark smooth edges" or "Shade smooth" or "Shade flat" or "Connect vertices" or "Triangles to Quads" or "Quadrangulate" or "Duplicate faces" or "Delete",
            sourcePositions: sourcePositions, sourceSurfaces: sourceSurfaces,
            allowUvMismatchExact: edit is "Unwrap UV (face atlas)" or "Unwrap UV (seams)",sourceCornerUvs:sourceCornerUvs,
            sourceCornerIndices:sourceCornerIndices);
        if (binding == null && !string.IsNullOrEmpty(transfer?.LastError)) { source.Dispose(); return transfer.LastError; }
        if (binding == null) { source.Dispose(); return donor.vertex_influence_locks.Count > 0
            ? "The edited surface could not preserve all locked vertices and their weights."
            : "The source weights could not be mapped to the edited surface."; }
        errors = binding.validate(rig);
        if (errors.Length > 0) { binding.Dispose(); source.Dispose(); return errors[0]; }
        Skin? skin = null;
        ArrayMesh? rendered = null;
        try
        {
            skin = binding.make_skin(rig);
            rendered = binding.render_mesh();
            if (rendered == null || rendered.GetSurfaceCount() != source.GetSurfaceCount())
                throw new InvalidOperationException("The generated skin mesh has missing material surfaces.");
        }
        catch (Exception error)
        {
            rendered?.Dispose();
            skin?.Dispose();
            binding.Dispose();
            source.Dispose();
            return "Could not prepare the edited skin; the original binding is unchanged. " + error.Message;
        }
        void ApplyWeightedEdit()
        {
            if(importedWeld){edited.RemoveMeta("weld_source_vertices");edited.RemoveMeta("weld_source_faces");}
            item.mesh = edited;
            item.generator = "";
            item.binding = binding;
            item.skin = skin;
            item.skin_mesh = rendered;
            if(importedEdit)
            {
                item.geometry_source=source;
                item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {edited.vertices,edited.faces,edited.uv,edited.materials,edited.corner_colors});
                if(importedMaterials!=null)item.surface_materials=importedMaterials;
            }
            if (resultSelection != null) session.elements = resultSelection;
            else if (edit is not ("Mark hard edges" or "Mark smooth edges" or "Shade smooth" or "Shade flat" or "Inset" or "Extrude" or "Extrude individual" or "Flip normals" or "Smooth" or "Connect vertices" or "Slide edge")) session.elements = Array.Empty<int>();
        }
        if(preview){ApplyWeightedEdit();Changed(session);}else Action(session,edit+" weighted mesh",ApplyWeightedEdit);
        return "";
    }

    private KiwiModelMesh? WeightedInset(KiwiModelMesh mesh, int[] faces, double amount, out Dictionary<Vector3, Vector3>? sourcePositions,out int[] faceOrigins)
    {
        var output = _geometry.inset(mesh, faces, amount);
        sourcePositions = output.ContainsKey("weight_positions")
            ? PositionOrigins(output["weight_positions"].AsVector3Array(), output["weight_origins"].AsVector3Array())
            : null;
        faceOrigins=output.TryGetValue("face_origins",out var provenance)?provenance.AsInt32Array():Array.Empty<int>();
        return output.TryGetValue("mesh", out var value) ? value.As<KiwiModelMesh>() : null;
    }

    private KiwiModelMesh? WeightedBevel(KiwiModelMesh mesh, string mode, int[] selected, double amount,int bevelSegments=1,double bevelProfile=.5)
    {
        if (mode != "Object" && selected.Length == 0) return null;
        int[] edges;
        if (mode == "Object") edges = Array.Empty<int>();
        else if (mode == "Edge") edges = selected;
        else if (mode == "Face")
        {
            var chosen = selected.ToHashSet();
            var topology = ModelGeometryOperations.Edges(new ModelMeshOperations.Snapshot(mesh).Faces);
            edges = Enumerable.Range(0, topology.Count).Where(index => topology[index].Faces.Any(chosen.Contains)).ToArray();
            if (edges.Length == 0) return null;
        }
        else return null;
        return _geometry.bevel(mesh, edges, amount,bevelSegments,bevelProfile) as KiwiModelMesh;
    }

    private KiwiModelMesh? WeightedJoinTriangles(KiwiModelMesh mesh, int[] faces, double maximumAngle, out int[]? selection)
    {
        var joined = _geometry.JoinTrianglePairs(mesh, faces, maximumAngle);
        selection = joined?.Selection;
        return joined?.Mesh as KiwiModelMesh;
    }

    private KiwiModelMesh? WeightedDuplicateFaces(KiwiModelMesh mesh, int[] faces, out int[]? selection, out int[] faceOrigins)
    {
        var output = _geometry.DuplicateFaces(mesh, faces);
        selection = null;
        faceOrigins = Array.Empty<int>();
        if (output.Count == 0) return null;
        selection = output["selection"].AsInt32Array();
        faceOrigins = output["face_origins"].AsInt32Array();
        return output["mesh"].As<KiwiModelMesh>();
    }

    private KiwiModelMesh? WeightedDelete(KiwiModelMesh mesh, KiwiModelSession session)
    {
        var data = new ModelMeshOperations.Snapshot(mesh);
        var selectedFaces = session.elements.ToHashSet();
        var selectedVertices = session.mode == "Face" ? new HashSet<int>() : SelectedVertices(session, true).ToHashSet();
        int[] removed = Enumerable.Range(0, data.Faces.Length)
            .Where(face => session.mode == "Face" ? selectedFaces.Contains(face) : data.Faces[face].Any(selectedVertices.Contains))
            .ToArray();
        return removed.Length == 0 ? null : _geometry.remove_faces(mesh, removed) as KiwiModelMesh;
    }

    private KiwiModelMesh? WeightedConnectEdges(KiwiModelMesh mesh, int[] edges, out int[]? selection)
    {
        var connected = _geometry.ConnectEdges(mesh, edges[0], edges[1]);
        selection = connected is { Edge: >= 0 } value ? new[] { value.Edge } : null;
        return connected?.Mesh as KiwiModelMesh;
    }

    private KiwiModelMesh? WeightedExtrude(KiwiModelMesh mesh, int[] faces, double amount, bool individual,
        out Dictionary<Vector3, Vector3>? sourcePositions)
        => WeightedExtrude(mesh,faces,amount,individual,out sourcePositions,out _);

    private KiwiModelMesh? WeightedExtrude(KiwiModelMesh mesh, int[] faces, double amount, bool individual,
        out Dictionary<Vector3, Vector3>? sourcePositions,out int[] faceOrigins)
    {
        var output = _geometry.extrude(mesh, faces, amount, individual);
        Vector3[] points = output["weight_positions"].AsVector3Array(), origins = output["weight_origins"].AsVector3Array();
        sourcePositions = PositionOrigins(points, origins);
        faceOrigins=output.TryGetValue("face_origins",out var provenance)?provenance.AsInt32Array():Array.Empty<int>();
        return output.TryGetValue("mesh", out var value) ? value.As<KiwiModelMesh>() : null;
    }

    private KiwiModelMesh? WeightedExtrudeEdges(KiwiModelMesh mesh, int[] edges, double amount,
        out Dictionary<Vector3, Vector3>? sourcePositions, out int[]? selection,out int[] faceOrigins)
    {
        var output = _geometry.ExtrudeBoundaryEdges(mesh, edges, amount);
        sourcePositions = null; selection = null;faceOrigins=Array.Empty<int>();
        if (output.Count == 0) return null;
        sourcePositions = PositionOrigins(output["weight_positions"].AsVector3Array(), output["weight_origins"].AsVector3Array());
        selection = output["selection"].AsInt32Array();
        faceOrigins=output.TryGetValue("face_origins",out var provenance)?provenance.AsInt32Array():Array.Empty<int>();
        return output["mesh"].As<KiwiModelMesh>();
    }

    internal static Dictionary<Vector3, Vector3>? PositionOrigins(Vector3[] points, Vector3[] origins)
    {
        if(points.Length!=origins.Length)return null;
        var sourcePositions = new Dictionary<Vector3, Vector3>();
        for (int i = 0; i < points.Length; i++)
        {
            if(!points[i].IsFinite()||!origins[i].IsFinite())return null;
            if (sourcePositions.TryGetValue(points[i], out var prior) && prior != origins[i])
                return null;
            else sourcePositions[points[i]] = origins[i];
        }
        return sourcePositions;
    }

    internal static bool OriginsDistinctFromRetainedVertices(KiwiModelMesh source,KiwiModelMesh edited,
        IReadOnlyDictionary<Vector3,Vector3> origins)
    {
        // An origin map is keyed by position, so a generated point that lands
        // on a retained source vertex would otherwise redirect both vertices
        // to the generated point's donor weights. Only inspect vertices still
        // referenced by faces: topology operations may leave unused points.
        foreach(var face in edited.faces)
            foreach(int index in face)
                if((uint)index<(uint)source.vertices.Length&&(uint)index<(uint)edited.vertices.Length)
                {
                    Vector3 point=edited.vertices[index];
                    if(point==source.vertices[index]&&origins.TryGetValue(point,out var origin)&&origin!=point)
                        return false;
                }
        return true;
    }

    private static KiwiModelMesh SetGlobalShading(KiwiModelMesh source, bool smooth)
    {
        var result = source.copy_mesh();
        result.smooth = smooth;
        // Authored corner normals take precedence during rendering. An
        // explicit shading command must replace them, or it appears to do
        // nothing on imported meshes and previously customized geometry.
        result.corner_normals.Clear();
        return result;
    }

    private Resource? SetHardEdges(Resource mesh, int[] elements, bool hard)
    {
        if (elements.Length == 0) return null;
        var data = new ModelMeshOperations.Snapshot(mesh);
        var edges = ModelGeometryOperations.Edges(data.Faces);
        if (elements.Any(index => index < 0 || index >= edges.Count)) return null;
        var marked = new HashSet<(int A, int B)>();
        for (int i = 0; i + 1 < data.HardEdges.Length; i += 2)
            marked.Add((Math.Min(data.HardEdges[i], data.HardEdges[i + 1]), Math.Max(data.HardEdges[i], data.HardEdges[i + 1])));
        foreach (int index in elements)
        {
            var edge = edges[index];
            if (hard) marked.Add((edge.A, edge.B)); else marked.Remove((edge.A, edge.B));
        }
        var result = _meshes.copy_mesh(mesh);
        result.Set("hard_edges", marked.OrderBy(edge => edge.A).ThenBy(edge => edge.B).SelectMany(edge => new[] { edge.A, edge.B }).ToArray());
        result.Set("smooth", true);
        result.Set("corner_normals",new Godot.Collections.Array<Vector3[]>());
        return result;
    }

    private KiwiModelMesh? UnwrapFaceAtlas(Resource mesh)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        if (source.Faces.Length == 0 || source.Faces.Any(face => face.Length < 3 ||
            face.Any(vertex => vertex < 0 || vertex >= source.Vertices.Length))) return null;

        var result = _meshes.copy_mesh(mesh) as KiwiModelMesh;
        if (result == null) return null;
        int faceCount = source.Faces.Length;
        var projected = new Vector2[faceCount][];
        var origins = new Vector2[faceCount];
        var extents = new Vector2[faceCount];
        var pinnedCorners = new List<(int Corner, Vector2 Target)>[faceCount];
        int pinOffset = 0;
        double maximumExtent=0,totalArea=0;
        for (int faceIndex = 0; faceIndex < source.Faces.Length; faceIndex++)
        {
            var face = source.Faces[faceIndex];
            Vector3 normal = source.Normal(faceIndex);
            int dominant = Mathf.Abs(normal.X) >= Mathf.Abs(normal.Y) && Mathf.Abs(normal.X) >= Mathf.Abs(normal.Z)
                ? 0 : Mathf.Abs(normal.Y) >= Mathf.Abs(normal.Z) ? 1 : 2;
            Vector2 Project(Vector3 point) => dominant switch
            {
                0 => new Vector2(point.Z, point.Y),
                1 => new Vector2(point.X, point.Z),
                _ => new Vector2(point.X, point.Y)
            };

            projected[faceIndex] = face.Select(index => Project(source.Vertices[index])).ToArray();
            if (projected[faceIndex].Any(point => !point.IsFinite())) return null;
            var bounds = new Rect2(projected[faceIndex][0], Vector2.Zero);
            foreach (var point in projected[faceIndex]) bounds = bounds.Expand(point);
            origins[faceIndex] = bounds.Position;
            extents[faceIndex] = bounds.Size;
            if (!origins[faceIndex].IsFinite() || !extents[faceIndex].IsFinite()) return null;
            maximumExtent = Math.Max(maximumExtent, Math.Max(extents[faceIndex].X, extents[faceIndex].Y));
            totalArea += (double)extents[faceIndex].X * extents[faceIndex].Y;
            pinnedCorners[faceIndex] = new List<(int Corner, Vector2 Target)>();
            for (int corner = 0; corner < face.Length; corner++)
            {
                int pinIndex = pinOffset + corner;
                if (pinIndex < source.UvPins.Length && source.UvPins[pinIndex] != 0)
                {
                    if (faceIndex >= source.Uv.Length || corner >= source.Uv[faceIndex].Length) return null;
                    Vector2 target = source.Uv[faceIndex][corner];
                    if (!target.IsFinite()) return null;
                    pinnedCorners[faceIndex].Add((corner, target));
                }
            }
            pinOffset += face.Length;
        }
        if (!double.IsFinite(maximumExtent) || maximumExtent <= 1e-10 || !double.IsFinite(totalArea) || totalArea <= 1e-20) return null;

        // Place the largest projected face rectangles first. Fixed UV pins
        // reserve their chart bounds; movable faces share a single atlas scale.
        var order = Enumerable.Range(0, faceCount)
            .Where(index => pinnedCorners[index].Count == 0)
            .OrderByDescending(index => (double)extents[index].X * extents[index].Y)
            .ThenByDescending(index => Math.Max(extents[index].X, extents[index].Y))
            .ToArray();
        float padding = (float)Math.Clamp(.02 / Math.Sqrt(faceCount), .00035, .008);
        var placements = new Vector2[faceCount];
        var scales = new float[faceCount];
        var rotations = new float[faceCount];
        var rotated = new bool[faceCount];
        for (int face = 0; face < faceCount; face++)
        {
            var pins = pinnedCorners[face];
            if (pins.Count == 0) continue;
            Vector2 rawCenter = Vector2.Zero, targetCenter = Vector2.Zero;
            foreach (var pin in pins)
            {
                rawCenter += projected[face][pin.Corner] - origins[face];
                targetCenter += pin.Target;
            }
            rawCenter /= pins.Count;
            targetCenter /= pins.Count;
            double dot = 0, cross = 0, denominator = 0;
            foreach (var pin in pins)
            {
                Vector2 from = projected[face][pin.Corner] - origins[face] - rawCenter;
                Vector2 to = pin.Target - targetCenter;
                dot += from.Dot(to);
                cross += from.Cross(to);
                denominator += from.LengthSquared();
            }
            scales[face] = 1f / (float)maximumExtent;
            if (pins.Count > 1 && denominator > 1e-12 && dot * dot + cross * cross > 1e-12)
            {
                scales[face] = (float)(Math.Sqrt(dot * dot + cross * cross) / denominator);
                rotations[face] = (float)Math.Atan2(cross, dot);
            }
            placements[face] = targetCenter - RotateUv(rawCenter * scales[face], rotations[face]);
            if (!float.IsFinite(scales[face]) || scales[face] <= 0 || !float.IsFinite(rotations[face]) || !placements[face].IsFinite()) return null;
        }

        var atlas = new Rect2(Vector2.One * padding, Vector2.One * (1 - padding * 2));
        bool Intersects(Rect2 first, Rect2 second) => first.Position.X < second.End.X && first.End.X > second.Position.X &&
            first.Position.Y < second.End.Y && first.End.Y > second.Position.Y;
        bool Contains(Rect2 outer, Rect2 inner) => outer.Position.X <= inner.Position.X && outer.Position.Y <= inner.Position.Y &&
            outer.End.X >= inner.End.X && outer.End.Y >= inner.End.Y;
        Rect2 Intersection(Rect2 first, Rect2 second)
        {
            Vector2 position = new(Math.Max(first.Position.X, second.Position.X), Math.Max(first.Position.Y, second.Position.Y));
            Vector2 end = new(Math.Min(first.End.X, second.End.X), Math.Min(first.End.Y, second.End.Y));
            return new Rect2(position, new Vector2(Math.Max(0, end.X - position.X), Math.Max(0, end.Y - position.Y)));
        }
        List<Rect2> Subtract(List<Rect2> free, Rect2 occupied)
        {
            var split = new List<Rect2>();
            foreach (var rect in free)
            {
                if (!Intersects(rect, occupied)) { split.Add(rect); continue; }
                if (occupied.Position.X > rect.Position.X) split.Add(new Rect2(rect.Position,
                    new Vector2(occupied.Position.X - rect.Position.X, rect.Size.Y)));
                if (occupied.End.X < rect.End.X) split.Add(new Rect2(new Vector2(occupied.End.X, rect.Position.Y),
                    new Vector2(rect.End.X - occupied.End.X, rect.Size.Y)));
                if (occupied.Position.Y > rect.Position.Y) split.Add(new Rect2(rect.Position,
                    new Vector2(rect.Size.X, occupied.Position.Y - rect.Position.Y)));
                if (occupied.End.Y < rect.End.Y) split.Add(new Rect2(new Vector2(rect.Position.X, occupied.End.Y),
                    new Vector2(rect.Size.X, rect.End.Y - occupied.End.Y)));
            }
            var keep = new bool[split.Count]; Array.Fill(keep, true);
            for (int first = 0; first < split.Count; first++)
            for (int second = 0; second < split.Count; second++)
                if (first != second && Contains(split[second], split[first]) &&
                    (split[second].Size != split[first].Size || second < first)) { keep[first] = false; break; }
            return split.Where((_, index) => keep[index] && split[index].Size.X > 1e-7f && split[index].Size.Y > 1e-7f).ToList();
        }
        var freeBase = new List<Rect2> { atlas };
        for (int face = 0; face < faceCount; face++)
        {
            var pins = pinnedCorners[face];
            if (pins.Count == 0) continue;
            var fixedUvs = new Vector2[projected[face].Length];
            for (int corner = 0; corner < fixedUvs.Length; corner++)
            {
                Vector2 local = projected[face][corner] - origins[face];
                fixedUvs[corner] = placements[face] + RotateUv(local * scales[face], rotations[face]);
            }
            foreach (var pin in pins) fixedUvs[pin.Corner] = pin.Target;
            var fixedBounds = new Rect2(fixedUvs[0], Vector2.Zero);
            foreach (var point in fixedUvs) fixedBounds = fixedBounds.Expand(point);
            fixedBounds = new Rect2(fixedBounds.Position - Vector2.One * padding, fixedBounds.Size + Vector2.One * (padding * 2));
            fixedBounds = Intersection(fixedBounds, atlas);
            if (fixedBounds.Size.X > 1e-7f && fixedBounds.Size.Y > 1e-7f) freeBase = Subtract(freeBase, fixedBounds);
        }

        bool TryPack(float scale, out Vector2[] packedCenters, out bool[] packedRotations)
        {
            packedCenters = new Vector2[faceCount];
            packedRotations = new bool[faceCount];
            var free = new List<Rect2>(freeBase);
            foreach (int face in order)
            {
                Vector2 size = extents[face] * scale;
                size = new Vector2(Math.Max(size.X, 1e-7f), Math.Max(size.Y, 1e-7f));
                Vector2 normalSize = size + Vector2.One * (padding * 2);
                Vector2 turnedSize = new Vector2(size.Y, size.X) + Vector2.One * (padding * 2);
                int bestIndex = -1; Vector2 bestSize = Vector2.Zero; bool turn = false; float bestScore = float.PositiveInfinity;
                for (int index = 0; index < free.Count; index++)
                for (int orientation = 0; orientation < 2; orientation++)
                {
                    Vector2 candidate = orientation == 0 ? normalSize : turnedSize;
                    Rect2 rect = free[index];
                    if (candidate.X > rect.Size.X || candidate.Y > rect.Size.Y) continue;
                    float shortSide = Math.Min(rect.Size.X - candidate.X, rect.Size.Y - candidate.Y);
                    float waste = rect.Size.X * rect.Size.Y - candidate.X * candidate.Y;
                    float score = shortSide * 1000 + waste + orientation * .00001f;
                    if (score >= bestScore) continue;
                    bestScore = score; bestIndex = index; bestSize = candidate; turn = orientation != 0;
                }
                if (bestIndex < 0) return false;
                var placement = new Rect2(free[bestIndex].Position, bestSize);
                Vector2 orientedSize = turn ? new Vector2(size.Y, size.X) : size;
                packedCenters[face] = placement.Position + Vector2.One * padding + orientedSize * .5f;
                packedRotations[face] = turn;
                free = Subtract(free, placement);
            }
            return true;
        }

        double low = order.Length == 0 ? 1 / maximumExtent : 0;
        Vector2[] bestPlacements = new Vector2[faceCount];
        bool[] bestRotated = new bool[faceCount];
        if (order.Length > 0)
        {
            float largest = order.Max(face => Math.Max(extents[face].X, extents[face].Y));
            double high = Math.Min(atlas.Size.X, atlas.Size.Y) / Math.Max(largest, 1e-8f);
            if (!TryPack(0, out bestPlacements, out bestRotated)) return null;
            for (int attempt = 0; attempt < 32; attempt++)
            {
                double middle = (low + high) * .5;
                if (TryPack((float)middle, out var candidateCenters, out var candidateRotated))
                {
                    low = middle; bestPlacements = candidateCenters; bestRotated = candidateRotated;
                }
                else high = middle;
            }
        }
        if (low <= 0) return null;
        for (int face = 0; face < faceCount; face++)
        {
            var uv = new Vector2[projected[face].Length];
            if (pinnedCorners[face].Count == 0)
            {
                scales[face] = (float)low;
                placements[face] = bestPlacements[face];
                rotated[face] = bestRotated[face];
            }
            for (int corner = 0; corner < uv.Length; corner++)
            {
                Vector2 local = projected[face][corner] - origins[face];
                if (pinnedCorners[face].Count == 0 && rotated[face]) local = new Vector2(extents[face].Y - local.Y, local.X);
                uv[corner] = pinnedCorners[face].Count == 0
                    ? placements[face] + local * scales[face]
                    : placements[face] + RotateUv(local * scales[face], rotations[face]);
            }
            foreach (var pin in pinnedCorners[face]) uv[pin.Corner] = pin.Target;
            result.uv[face] = uv;
        }
        return result;

        static Vector2 RotateUv(Vector2 value, float angle)
        {
            float cosine = Mathf.Cos(angle), sine = Mathf.Sin(angle);
            return new Vector2(value.X * cosine - value.Y * sine, value.X * sine + value.Y * cosine);
        }
    }

    private KiwiModelMesh? UnwrapSeamCharts(Resource mesh)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        int faceCount = source.Faces.Length;
        if (faceCount == 0 || source.Faces.Any(face => face.Length < 3 || face.Any(vertex => vertex < 0 || vertex >= source.Vertices.Length))) return null;

        var seamEdges = new HashSet<(int, int)>();
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
            seamEdges.Add((Math.Min(source.UvSeams[index], source.UvSeams[index + 1]), Math.Max(source.UvSeams[index], source.UvSeams[index + 1])));
        var parent = Enumerable.Range(0, faceCount).ToArray();
        var faceNormals = new Vector3[faceCount];
        for (int face = 0; face < faceCount; face++)
        {
            Vector3 normal = Vector3.Zero; var indices = source.Faces[face];
            for (int corner = 0; corner < indices.Length; corner++)
                normal += source.Vertices[indices[corner]].Cross(source.Vertices[indices[(corner + 1) % indices.Length]]);
            if (normal.LengthSquared() < 1e-10f) return null;
            faceNormals[face] = normal.Normalized();
        }
        int Root(int value) { while (parent[value] != value) { parent[value] = parent[parent[value]]; value = parent[value]; } return value; }
        void Join(int first, int second) { first = Root(first); second = Root(second); if (first != second) parent[second] = first; }
        var edgeFaces = new Dictionary<(int, int), List<int>>();
        for (int face = 0; face < faceCount; face++)
        {
            var indices = source.Faces[face];
            for (int corner = 0; corner < indices.Length; corner++)
            {
                int a = indices[corner], b = indices[(corner + 1) % indices.Length];
                var key = (Math.Min(a, b), Math.Max(a, b));
                if (!edgeFaces.TryGetValue(key, out var adjacent)) edgeFaces[key] = adjacent = new List<int>(2);
                adjacent.Add(face);
            }
        }
        foreach (var pair in edgeFaces)
        {
            if (seamEdges.Contains(pair.Key)) continue;
            for (int first = 0; first < pair.Value.Count; first++)
                for (int second = first + 1; second < pair.Value.Count; second++)
                {
                    int a = pair.Value[first], b = pair.Value[second];
                    // Preserve high-curvature folds as automatic chart cuts;
                    // explicit seam edges always take precedence.
                    if (faceNormals[a].Dot(faceNormals[b]) >= .5f) Join(a, b);
                }
        }
        var rootToChart = new Dictionary<int, int>(); var chartOfFace = new int[faceCount];
        for (int face = 0; face < faceCount; face++)
        {
            int root = Root(face);
            if (!rootToChart.TryGetValue(root, out int chart)) rootToChart[root] = chart = rootToChart.Count;
            chartOfFace[face] = chart;
        }
        int chartCount = rootToChart.Count;
        var members = Enumerable.Range(0, chartCount).Select(_ => new List<int>()).ToArray();
        for (int face = 0; face < faceCount; face++) members[chartOfFace[face]].Add(face);

        var rawUv = new Vector2[faceCount][];
        var bounds = new Rect2[chartCount]; var hasBounds = new bool[chartCount];
        var pinnedCorners = Enumerable.Range(0, chartCount).Select(_ => new List<(Vector2 Raw, Vector2 Target)>()).ToArray();
        var chartCenter = new Vector3[chartCount]; var chartNormal = new Vector3[chartCount];
        var longestEdges = new Vector3[chartCount];
        for (int face = 0; face < faceCount; face++)
        {
            int chart = chartOfFace[face]; var indices = source.Faces[face];
            var polygonNormal = Vector3.Zero; var center = Vector3.Zero;
            for (int corner = 0; corner < indices.Length; corner++)
            {
                Vector3 point = source.Vertices[indices[corner]], next = source.Vertices[indices[(corner + 1) % indices.Length]];
                center += point; polygonNormal += point.Cross(next);
                Vector3 edge = next - point;
                if (edge.LengthSquared() > longestEdges[chart].LengthSquared()) longestEdges[chart] = edge;
            }
            chartCenter[chart] += center / indices.Length;
            chartNormal[chart] += polygonNormal;
        }
        var chartTangent = new Vector3[chartCount]; var chartBitangent = new Vector3[chartCount];
        for (int chart = 0; chart < chartCount; chart++)
        {
            chartCenter[chart] /= Math.Max(1, members[chart].Count);
            Vector3 normal = chartNormal[chart].LengthSquared() > 1e-10f ? chartNormal[chart].Normalized() : Vector3.Up;
            Vector3 tangent = longestEdges[chart] - normal * longestEdges[chart].Dot(normal);
            if (tangent.LengthSquared() < 1e-10f)
            {
                Vector3 absolute = normal.Abs();
                Vector3 reference = absolute.X <= absolute.Y && absolute.X <= absolute.Z ? Vector3.Right : absolute.Y <= absolute.Z ? Vector3.Up : Vector3.Back;
                tangent = reference - normal * reference.Dot(normal);
            }
            chartTangent[chart] = tangent.Normalized();
            chartBitangent[chart] = normal.Cross(chartTangent[chart]).Normalized();
        }
        int pinOffset = 0;
        for (int face = 0; face < faceCount; face++)
        {
            var indices = source.Faces[face]; int chart = chartOfFace[face];
            rawUv[face] = new Vector2[indices.Length];
            for (int corner = 0; corner < indices.Length; corner++)
            {
                Vector3 relative = source.Vertices[indices[corner]] - chartCenter[chart];
                rawUv[face][corner] = new Vector2(relative.Dot(chartTangent[chart]), relative.Dot(chartBitangent[chart]));
                Vector2 point = rawUv[face][corner];
                if (!hasBounds[chart]) { bounds[chart] = new Rect2(point, Vector2.Zero); hasBounds[chart] = true; }
                else bounds[chart] = bounds[chart].Expand(point);
                int pin = pinOffset + corner;
                if (pin < source.UvPins.Length && source.UvPins[pin] != 0)
                {
                    if (face >= source.Uv.Length || corner >= source.Uv[face].Length) return null;
                    Vector2 target = source.Uv[face][corner];
                    if (!target.IsFinite()) return null;
                    pinnedCorners[chart].Add((point, target));
                }
            }
            pinOffset += indices.Length;
        }

        // Keep pinned charts at their anchors, then pack the remaining charts
        // into the free atlas rectangles using one shared texel scale.
        var placements = new Vector2[chartCount];
        var scales = new float[chartCount];
        var rotations = new float[chartCount];
        int[] movable = Enumerable.Range(0, chartCount).Where(chart => pinnedCorners[chart].Count == 0).ToArray();
        for (int chart = 0; chart < chartCount; chart++)
        {
            var pins = pinnedCorners[chart];
            if (pins.Count == 0) continue;
            Vector2 rawCenter = Vector2.Zero, targetCenter = Vector2.Zero;
            foreach (var pin in pins) { rawCenter += pin.Raw; targetCenter += pin.Target; }
            rawCenter /= pins.Count; targetCenter /= pins.Count;
            double dot = 0, cross = 0, denominator = 0;
            foreach (var pin in pins)
            {
                Vector2 from = pin.Raw - rawCenter, to = pin.Target - targetCenter;
                dot += from.Dot(to); cross += from.Cross(to); denominator += from.LengthSquared();
            }
            if (denominator < 1e-12 || dot * dot + cross * cross < 1e-12)
            {
                Vector2 size = bounds[chart].Size;
                scales[chart] = Math.Min(.85f / Math.Max(size.X, 1e-8f), .85f / Math.Max(size.Y, 1e-8f));
                rotations[chart] = 0f;
            }
            else
            {
                scales[chart] = (float)(Math.Sqrt(dot * dot + cross * cross) / denominator);
                rotations[chart] = (float)Math.Atan2(cross, dot);
            }
            placements[chart] = targetCenter - Rotate((rawCenter - bounds[chart].GetCenter()) * scales[chart], rotations[chart]);
        }

        float padding = (float)Math.Clamp(.02 / Math.Sqrt(Math.Max(1, chartCount)), .00035, .008);
        var atlas = new Rect2(Vector2.One * padding, Vector2.One - Vector2.One * (padding * 2));
        bool Intersects(Rect2 first, Rect2 second) => first.Position.X < second.End.X && first.End.X > second.Position.X &&
            first.Position.Y < second.End.Y && first.End.Y > second.Position.Y;
        bool Contains(Rect2 outer, Rect2 inner) => outer.Position.X <= inner.Position.X && outer.Position.Y <= inner.Position.Y &&
            outer.End.X >= inner.End.X && outer.End.Y >= inner.End.Y;
        Rect2 Intersection(Rect2 first, Rect2 second)
        {
            Vector2 position = new(Math.Max(first.Position.X, second.Position.X), Math.Max(first.Position.Y, second.Position.Y));
            Vector2 end = new(Math.Min(first.End.X, second.End.X), Math.Min(first.End.Y, second.End.Y));
            return new Rect2(position, new Vector2(Math.Max(0, end.X - position.X), Math.Max(0, end.Y - position.Y)));
        }
        List<Rect2> Subtract(List<Rect2> free, Rect2 occupied)
        {
            var split = new List<Rect2>();
            foreach (var rect in free)
            {
                if (!Intersects(rect, occupied)) { split.Add(rect); continue; }
                if (occupied.Position.X > rect.Position.X) split.Add(new Rect2(rect.Position,
                    new Vector2(occupied.Position.X - rect.Position.X, rect.Size.Y)));
                if (occupied.End.X < rect.End.X) split.Add(new Rect2(new Vector2(occupied.End.X, rect.Position.Y),
                    new Vector2(rect.End.X - occupied.End.X, rect.Size.Y)));
                if (occupied.Position.Y > rect.Position.Y) split.Add(new Rect2(rect.Position,
                    new Vector2(rect.Size.X, occupied.Position.Y - rect.Position.Y)));
                if (occupied.End.Y < rect.End.Y) split.Add(new Rect2(new Vector2(rect.Position.X, occupied.End.Y),
                    new Vector2(rect.Size.X, rect.End.Y - occupied.End.Y)));
            }
            var keep = new bool[split.Count]; Array.Fill(keep, true);
            for (int first = 0; first < split.Count; first++)
            for (int second = 0; second < split.Count; second++)
                if (first != second && Contains(split[second], split[first]) &&
                    (split[second].Size != split[first].Size || second < first)) { keep[first] = false; break; }
            return split.Where((_, index) => keep[index] && split[index].Size.X > 1e-7f && split[index].Size.Y > 1e-7f).ToList();
        }
        var freeBase = new List<Rect2> { atlas };
        for (int chart = 0; chart < chartCount; chart++)
        {
            if (pinnedCorners[chart].Count == 0) continue;
            bool hasFixedBounds = false;
            Rect2 fixedBounds = default;
            foreach (int face in members[chart])
            for (int corner = 0; corner < rawUv[face].Length; corner++)
            {
                Vector2 centered = rawUv[face][corner] - bounds[chart].GetCenter();
                Vector2 point = placements[chart] + Rotate(centered * scales[chart], rotations[chart]);
                if (!hasFixedBounds) { fixedBounds = new Rect2(point, Vector2.Zero); hasFixedBounds = true; }
                else fixedBounds = fixedBounds.Expand(point);
            }
            if (!hasFixedBounds) continue;
            fixedBounds = new Rect2(fixedBounds.Position - Vector2.One * padding, fixedBounds.Size + Vector2.One * (padding * 2));
            fixedBounds = Intersection(fixedBounds, atlas);
            if (fixedBounds.Size.X > 1e-7f && fixedBounds.Size.Y > 1e-7f) freeBase = Subtract(freeBase, fixedBounds);
        }
        var order = movable.OrderByDescending(chart => (double)bounds[chart].Size.X * bounds[chart].Size.Y)
            .ThenByDescending(chart => Math.Max(bounds[chart].Size.X, bounds[chart].Size.Y)).ToArray();
        bool TryPack(float scale, out Vector2[] packedCenters, out float[] packedRotations)
        {
            packedCenters = new Vector2[chartCount];
            packedRotations = new float[chartCount];
            var free = new List<Rect2>(freeBase);
            foreach (int chart in order)
            {
                Vector2 size = bounds[chart].Size * scale;
                size = new Vector2(Math.Max(size.X, 1e-7f), Math.Max(size.Y, 1e-7f));
                Vector2 normalSize = size + Vector2.One * (padding * 2);
                Vector2 turnedSize = new Vector2(size.Y, size.X) + Vector2.One * (padding * 2);
                int bestIndex = -1;
                Vector2 bestSize = Vector2.Zero;
                float bestRotation = 0;
                float bestScore = float.PositiveInfinity;
                for (int index = 0; index < free.Count; index++)
                {
                    for (int orientation = 0; orientation < 2; orientation++)
                    {
                        Vector2 candidateSize = orientation == 0 ? normalSize : turnedSize;
                        float candidateRotation = orientation == 0 ? 0f : Mathf.Pi * .5f;
                        Rect2 rect = free[index];
                        if (candidateSize.X > rect.Size.X || candidateSize.Y > rect.Size.Y) continue;
                        float shortSide = Math.Min(rect.Size.X - candidateSize.X, rect.Size.Y - candidateSize.Y);
                        float waste = rect.Size.X * rect.Size.Y - candidateSize.X * candidateSize.Y;
                        float score = shortSide * 1000 + waste + candidateRotation * .00001f;
                        if (score >= bestScore) continue;
                        bestScore = score; bestIndex = index; bestSize = candidateSize; bestRotation = candidateRotation;
                    }
                }
                if (bestIndex < 0) return false;
                var placement = new Rect2(free[bestIndex].Position, bestSize);
                packedCenters[chart] = placement.Position + Vector2.One * padding +
                    (bestRotation == 0 ? size : new Vector2(size.Y, size.X)) * .5f;
                packedRotations[chart] = bestRotation;
                free = Subtract(free, placement);
            }
            return true;
        }
        if (order.Length > 0)
        {
            float maximum = order.Max(chart => Math.Max(bounds[chart].Size.X, bounds[chart].Size.Y));
            float low = 0, high = Math.Min(atlas.Size.X, atlas.Size.Y) / Math.Max(maximum, 1e-8f);
            if (!TryPack(low, out var packedCenters, out var packedRotations)) return null;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                float middle = (low + high) * .5f;
                if (TryPack(middle, out var candidateCenters, out var candidateRotations))
                {
                    low = middle; packedCenters = candidateCenters; packedRotations = candidateRotations;
                }
                else high = middle;
            }
            for (int index = 0; index < order.Length; index++)
            {
                int chart = order[index];
                scales[chart] = low;
                placements[chart] = packedCenters[chart];
                rotations[chart] = packedRotations[chart];
            }
        }

        var result = _meshes.copy_mesh(mesh) as KiwiModelMesh;
        if (result == null) return null;
        for (int face = 0; face < faceCount; face++)
        {
            int chart = chartOfFace[face]; var output = new Vector2[rawUv[face].Length];
            for (int corner = 0; corner < output.Length; corner++)
            {
                Vector2 centered = rawUv[face][corner] - bounds[chart].GetCenter();
                output[corner] = placements[chart] + Rotate(centered * scales[chart], rotations[chart]);
            }
            result.uv[face] = output;
        }
        // Restore pinned coordinates exactly after the best-fit chart transform.
        pinOffset = 0;
        for (int face = 0; face < faceCount; face++)
        {
            var output = result.uv[face];
            for (int corner = 0; corner < output.Length; corner++)
            {
                int pin = pinOffset + corner;
                if (pin < source.UvPins.Length && source.UvPins[pin] != 0 && face < source.Uv.Length && corner < source.Uv[face].Length)
                    output[corner] = source.Uv[face][corner];
            }
            result.uv[face] = output; pinOffset += output.Length;
        }
        return result;

        static Vector2 Rotate(Vector2 value, float angle)
        {
            float cosine = Mathf.Cos(angle), sine = Mathf.Sin(angle);
            return new Vector2(value.X * cosine - value.Y * sine, value.X * sine + value.Y * cosine);
        }
    }

    private static KiwiModelMesh FlipWeightedNormals(KiwiModelMesh source, int[]? selected)
    {
        var result = source.copy_mesh();
        ModelFaceWindingOperations.Flip(result, selected?.ToHashSet());
        return result;
    }
}
