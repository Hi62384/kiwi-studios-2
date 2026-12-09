using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray=Godot.Collections.Array;

/// <summary>Repartitions untouched imported triangles without rebuilding their vertex channels.</summary>
internal static class ModelImportedMaterialRemap
{
    internal static bool StampNativeMaterialSlots(KiwiModelMesh mesh,ArrayMesh rendered)
    {
        var order=new List<int>();var valid=new HashSet<int>();var seen=new HashSet<int>();
        for(int face=0;face<mesh.faces.Count;face++)
        {
            int slot=face<mesh.materials.Length?mesh.materials[face]:0;if(seen.Add(slot))order.Add(slot);
            if(mesh.triangles(face).Length>0)valid.Add(slot);
        }
        order.RemoveAll(slot=>!valid.Contains(slot));
        if(rendered.GetSurfaceCount()!=order.Count)return false;
        rendered.SetMeta("kiwi_modifier_source_surfaces",order.ToArray());return true;
    }
    private static long NativeGeometrySignature(KiwiModelMesh mesh)
    {
        using var values=new GArray {mesh.vertices,mesh.faces,mesh.uv,mesh.corner_normals,mesh.corner_colors,mesh.smooth,mesh.hard_edges};
        return GD.Hash(values);
    }

    internal static bool RebuildNativeWeighted(KiwiModelComponent item,int[] assignments,
        Godot.Collections.Array<Material> materials,out KiwiRigBinding? binding,out ArrayMesh? skin,out string error)
    {
        binding=null;skin=null;error="";
        if(item.geometry_source!=null||item.mesh is not { } mesh||item.binding is not { rigid_bone_id.Length: 0, source_mesh: ArrayMesh source } old||
           item.modifiers.Any(modifier=>modifier.GetValueOrDefault("enabled",true).AsBool()))
        {error="The weighted mesh needs an unchanged native source before changing materials.";return false;}
        if(mesh.materials.Length!=mesh.faces.Count||assignments.Length!=mesh.faces.Count||
           assignments.Any(slot=>slot< -1||slot>=materials.Count)||source.GetBlendShapeCount()!=0)
        {error="The native mesh or material assignments are incompatible.";return false;}
        long signature=NativeGeometrySignature(mesh);
        if(source.HasMeta("kiwi_native_material_geometry"))
        {
            if(source.GetMeta("kiwi_native_material_geometry").AsInt64()!=signature)
            {error="The weighted source no longer matches its editable geometry.";return false;}
        }
        else
        {
            using var baseline=mesh.render_mesh(item.surface_materials);
            if(!RigBindingImport.MatchingShapeSources(source,baseline))
            {error="The weighted source contains geometry or attributes that cannot be mapped safely.";return false;}
        }
        var vertexIds=new Dictionary<Vector3,int>();var canonical=new int[mesh.vertices.Length];
        for(int i=0;i<mesh.vertices.Length;i++)
        {
            if(!vertexIds.TryGetValue(mesh.vertices[i],out int first))vertexIds.Add(mesh.vertices[i],first=i);
            canonical[i]=first;
        }
        var targets=new Dictionary<(int,int,int,int),FacePool>();
        var nativeTriangles=new List<(int Face,int A,int B,int C)>();
        var orderedSlots=new List<int>();var seenSlots=new HashSet<int>();var validSlots=new HashSet<int>();
        for(int face=0;face<mesh.faces.Count;face++)
        {
            int oldSlot=mesh.materials[face];if(seenSlots.Add(oldSlot))orderedSlots.Add(oldSlot);
            int[] corners=mesh.faces[face];int[] triangles=mesh.triangles(face);
            if(triangles.Length>0)validSlots.Add(oldSlot);
            for(int i=0;i<triangles.Length;i+=3)
            {
                var key=Key(canonical[corners[triangles[i]]],canonical[corners[triangles[i+1]]],canonical[corners[triangles[i+2]]]);
                var lookup=(oldSlot,key.Item1,key.Item2,key.Item3);
                int triangleIndex=nativeTriangles.Count;nativeTriangles.Add((face,triangles[i],triangles[i+1],triangles[i+2]));
                if(targets.TryGetValue(lookup,out var prior))
                {
                    prior.Multiple??=new List<int> {prior.First};prior.Multiple.Add(triangleIndex);
                    if(prior.UniformSlot!=assignments[face])prior.UniformSlot=int.MinValue;
                    targets[lookup]=prior;
                }
                else targets.Add(lookup,new FacePool {First=triangleIndex,UniformSlot=assignments[face]});
            }
        }
        orderedSlots.RemoveAll(slot=>!validSlots.Contains(slot));
        int[] sourceSlots=source.HasMeta("kiwi_modifier_source_surfaces")?source.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array():orderedSlots.ToArray();
        if(sourceSlots.Length!=source.GetSurfaceCount())
        {error="The weighted material surface mapping is invalid.";return false;}
        using var trianglesMesh=KiwiModelMesh.from_mesh(source);
        int[] triangleSlots=trianglesMesh.materials;var triangleAssignments=new int[triangleSlots.Length];
        for(int face=0;face<trianglesMesh.faces.Count;face++)
        {
            int surface=triangleSlots[face];if((uint)surface>=(uint)sourceSlots.Length)
            {error="A weighted source surface cannot be identified.";return false;}
            int[] corners=trianglesMesh.faces[face];var mapped=new int[3];
            for(int corner=0;corner<3;corner++)if(!vertexIds.TryGetValue(trianglesMesh.vertices[corners[corner]],out mapped[corner]))
            {error="A weighted source vertex cannot be matched to the native mesh.";return false;}
            var key=Key(mapped[0],mapped[1],mapped[2]);int oldSlot=sourceSlots[surface];
            var lookup=(oldSlot,key.Item1,key.Item2,key.Item3);
            if(!targets.TryGetValue(lookup,out var target))
            {error="A weighted source face cannot be matched uniquely.";return false;}
            int selected;
            if(target.Multiple==null){selected=target.First;targets.Remove(lookup);}
            else
            {
                int chosen=target.Multiple.Count-1;
                if(target.UniformSlot==int.MinValue)
                {
                    chosen=-1;
                    if(trianglesMesh.uv.Count==trianglesMesh.faces.Count&&mesh.uv.Count==mesh.faces.Count)
                    {
                        var sourceUv=trianglesMesh.uv[face];
                        bool useNormals=trianglesMesh.corner_normals.Count==trianglesMesh.faces.Count&&
                            mesh.corner_normals.Count==mesh.faces.Count&&trianglesMesh.corner_normals[face].Length==3;
                        bool useColors=trianglesMesh.corner_colors.Count==trianglesMesh.faces.Count&&
                            mesh.corner_colors.Count==mesh.faces.Count&&trianglesMesh.corner_colors[face].Length==3;
                        foreach(int index in target.Multiple)
                        {
                            var candidate=nativeTriangles[index];int length=mesh.faces[candidate.Face].Length;
                            if(useNormals)
                            {
                                var normals=mesh.corner_normals[candidate.Face];
                                useNormals=normals.Length==length&&new[] {candidate.A,candidate.B,candidate.C}
                                    .All(corner=>normals[corner].IsFinite()&&!normals[corner].IsZeroApprox());
                            }
                            if(useColors)
                            {
                                var colors=mesh.corner_colors[candidate.Face];
                                useColors=colors.Length==length&&new[] {candidate.A,candidate.B,candidate.C}
                                    .All(corner=>float.IsFinite(colors[corner].R)&&float.IsFinite(colors[corner].G)&&
                                        float.IsFinite(colors[corner].B)&&float.IsFinite(colors[corner].A));
                            }
                        }
                        if(sourceUv.Length==3)for(int candidate=0;candidate<target.Multiple.Count;candidate++)
                        {
                            var entry=nativeTriangles[target.Multiple[candidate]];var nativeCorners=mesh.faces[entry.Face];var nativeUv=mesh.uv[entry.Face];
                            int[] triangleCorners={entry.A,entry.B,entry.C};if(nativeUv.Length!=nativeCorners.Length)continue;
                            bool matches=true;
                            for(int corner=0;corner<3&&matches;corner++)
                            {
                                int found=-1;
                                foreach(int nativeCorner in triangleCorners)if(canonical[nativeCorners[nativeCorner]]==mapped[corner])
                                {if(found>=0){found=-1;break;}found=nativeCorner;}
                                matches=found>=0&&nativeUv[found].IsEqualApprox(sourceUv[corner]);
                                if(matches&&useNormals)
                                {
                                    var expected=mesh.corner_normals[entry.Face][found].Normalized();
                                    var actual=trianglesMesh.corner_normals[face][corner];
                                    matches=actual.IsFinite()&&!actual.IsZeroApprox()&&expected.Dot(actual.Normalized())>=.99999f;
                                }
                                if(matches&&useColors)
                                {
                                    var expected=mesh.corner_colors[entry.Face][found];var actual=trianglesMesh.corner_colors[face][corner];
                                    const float tolerance=1.1f/255f;
                                    matches=Math.Abs(expected.R-actual.R)<=tolerance&&Math.Abs(expected.G-actual.G)<=tolerance&&
                                        Math.Abs(expected.B-actual.B)<=tolerance&&Math.Abs(expected.A-actual.A)<=tolerance;
                                }
                            }
                            if(!matches)continue;
                            if(chosen>=0){chosen=-1;break;}
                            chosen=candidate;
                        }
                    }
                    if(chosen<0){error="Coincident native faces make the material mapping ambiguous.";return false;}
                }
                selected=target.Multiple[chosen];int last=target.Multiple.Count-1;
                target.Multiple[chosen]=target.Multiple[last];target.Multiple.RemoveAt(last);
                if(target.Multiple.Count==1){target.First=target.Multiple[0];target.Multiple=null;}
                targets[lookup]=target;
            }
            triangleAssignments[face]=assignments[nativeTriangles[selected].Face];
            triangleSlots[face]=oldSlot;
        }
        if(targets.Count!=0){error="Some native faces are missing from the weighted source.";return false;}
        trianglesMesh.materials=triangleSlots;
        using var staged=new KiwiModelComponent {mesh=trianglesMesh,geometry_source=source,binding=old};
        using(var hash=new GArray {trianglesMesh.vertices,trianglesMesh.faces,trianglesMesh.uv,trianglesMesh.materials,trianglesMesh.corner_colors})staged.geometry_source_hash=GD.Hash(hash);
        var rebuilt=RebuildForComponent(staged,triangleAssignments,out binding,out skin,out error,materials,sourceSlots);
        if(rebuilt==null)return false;
        rebuilt.SetMeta("kiwi_native_material_geometry",signature);
        return true;
    }
    // Rigid attachments do not have vertex weights. Their native source can
    // therefore be regenerated for material changes when it still exactly
    // matches the unmodified editable mesh.
    internal static bool RebuildNativeRigid(KiwiModelComponent item,int[] assignments,
        Godot.Collections.Array<Material> materials,out KiwiRigBinding? binding,out string error)
    {
        binding=null;error="";
        if(item.geometry_source!=null||item.mesh==null||item.binding is not { rigid_bone_id.Length: > 0, source_mesh: ArrayMesh original } old||
           item.skin_mesh!=null||item.modifiers.Any(modifier=>modifier.GetValueOrDefault("enabled",true).AsBool()))
        {error="This rigid mesh needs an unchanged native source before changing face materials.";return false;}
        if(assignments.Length!=item.mesh.faces.Count||assignments.Any(slot=>slot< -1||slot>=materials.Count)||original.GetBlendShapeCount()!=0)
        {error="The material assignments or rigid source are incompatible.";return false;}
        using var baseline=item.mesh.render_mesh(item.surface_materials);
        if(!RigBindingImport.MatchingShapeSources(original,baseline))
        {error="The rigid source contains geometry or attributes that cannot be rebuilt safely.";return false;}
        for(int surface=0;surface<original.GetSurfaceCount();surface++)
        {
            var flags=original.SurfaceGetFormat(surface);
            if((flags&(Mesh.ArrayFormat.FormatBones|Mesh.ArrayFormat.FormatWeights))!=0)
            {error="The rigid source contains skin channels that cannot be rebuilt safely.";return false;}
        }
        using var changed=item.mesh.copy_mesh();changed.materials=(int[])assignments.Clone();
        var rebuilt=changed.render_mesh(materials);
        if(!StampNativeMaterialSlots(changed,rebuilt)){rebuilt.Dispose();error="The rigid material surfaces could not be rebuilt.";return false;}
        var result=old.copy_binding();result.source_mesh=rebuilt;result._topology=new Godot.Collections.Dictionary();result.revision++;
        binding=result;return true;
    }
    private static (int,int,int) Key(int a,int b,int c)
    {
        if(a>b)(a,b)=(b,a);if(b>c)(b,c)=(c,b);if(a>b)(a,b)=(b,a);return (a,b,c);
    }
    private struct FacePool
    {
        public int First;
        public int UniformSlot;
        public List<int>? Multiple;
    }
    internal static ArrayMesh? Rebuild(KiwiModelComponent item,int[] assignments,out string error,
        Godot.Collections.Array<Material>? targetMaterials=null)
        =>RebuildCore(item,assignments,out error,out _,targetMaterials,false,null);

    private static ArrayMesh? RebuildCore(KiwiModelComponent item,int[] assignments,out string error,out int[] sourceSurfaces,
        Godot.Collections.Array<Material>? targetMaterials,bool allowCompatibleBinding,int[]? sourceSlotOverride)
    {
        sourceSurfaces=Array.Empty<int>();error="";var materials=targetMaterials??item.surface_materials;
        if(item.geometry_source is not ArrayMesh source||item.mesh is not { } topology)
        {error="The editable imported ArrayMesh source is unavailable.";return null;}
        if(item.binding!=null&&(!allowCompatibleBinding||item.binding.source_mesh!=source) || item.skin_mesh!=null&&item.binding==null)
        {error="This rigged mesh needs a compatible editable source before its materials can be remapped.";return null;}
        using var hashInput=new GArray {topology.vertices,topology.faces,topology.uv,topology.materials,topology.corner_colors};
        if(item.geometry_source_hash!=GD.Hash(hashInput)||assignments.Length!=topology.faces.Count||topology.materials.Length!=assignments.Length)
        {error="The imported source no longer matches its editable topology.";return null;}
        var vertexIds=new Dictionary<Vector3,int>();var canonical=new int[topology.vertices.Length];
        for(int index=0;index<topology.vertices.Length;index++)
        {
            if(!vertexIds.TryGetValue(topology.vertices[index],out int first))vertexIds.Add(topology.vertices[index],first=index);
            canonical[index]=first;
        }
        var pending=new Dictionary<(int,int,int,int),FacePool>();
        for(int face=0;face<topology.faces.Count;face++)
        {
            int[] corners=topology.faces[face];
            if(corners.Length!=3||corners.Any(index=>(uint)index>=(uint)topology.vertices.Length))
            {error="Material remapping requires the original imported triangles.";return null;}
            var triangle=Key(canonical[corners[0]],canonical[corners[1]],canonical[corners[2]]);var key=(topology.materials[face],triangle.Item1,triangle.Item2,triangle.Item3);
            if(assignments[face]< -1||assignments[face]>=materials.Count)
            {error="The selected material slot no longer exists.";return null;}
            if(pending.TryGetValue(key,out var prior))
            {
                prior.Multiple??=new List<int> {prior.First};prior.Multiple.Add(face);
                if(prior.UniformSlot!=assignments[face])prior.UniformSlot=int.MinValue;
                pending[key]=prior;
            }
            else pending.Add(key,new FacePool {First=face,UniformSlot=assignments[face]});
        }
        int[] oldSlots=sourceSlotOverride??(source.HasMeta("kiwi_modifier_source_surfaces")?source.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array():Array.Empty<int>());
        if(oldSlots.Length!=0&&oldSlots.Length!=source.GetSurfaceCount())
        {error="The source surface mapping is invalid.";return null;}
        var raw=source.Get("_surfaces");var serialized=raw.VariantType==Variant.Type.Array?raw.AsGodotArray():null;
        var groups=new List<(int Surface,int Slot,int[] Indices,Dictionary<double,int[]> Lods)>();long verticesBudget=0;
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            if(source.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles)
            {error="Line and point surfaces cannot be remapped as faces.";return null;}
            using var arrays=source.SurfaceGetArrays(surface);
            if(arrays.Count!=(int)Mesh.ArrayType.Max||arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)
            {error="An imported surface has invalid vertex data.";return null;}
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var sourceUv=arrays[(int)Mesh.ArrayType.TexUV].VariantType==Variant.Type.PackedVector2Array
                ?arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array():Array.Empty<Vector2>();
            var sourceNormals=arrays[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array
                ?arrays[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
            var sourceColors=arrays[(int)Mesh.ArrayType.Color].VariantType==Variant.Type.PackedColorArray
                ?arrays[(int)Mesh.ArrayType.Color].AsColorArray():Array.Empty<Color>();
            var indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil?Enumerable.Range(0,points.Length).ToArray():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            if(indices.Length%3!=0){error="An imported surface has incomplete triangles.";return null;}
            var bySlot=new Dictionary<int,List<int>>();var triangleSlots=new Dictionary<(int,int,int),int>();
            var vertexSlots=new Dictionary<int,HashSet<int>>();
            int oldSlot=oldSlots.Length==0?surface:oldSlots[surface];
            for(int offset=0;offset<indices.Length;offset+=3)
            {
                int[] triangle={indices[offset],indices[offset+1],indices[offset+2]};var mapped=new int[3];
                // Padding triangles can be present on a previously split
                // surface; they have no editable face or visible geometry.
                if(triangle[0]==triangle[1]||triangle[1]==triangle[2]||triangle[0]==triangle[2])continue;
                for(int corner=0;corner<3;corner++)
                    if((uint)triangle[corner]>=(uint)points.Length||!vertexIds.TryGetValue(points[triangle[corner]],out mapped[corner]))
                    {error="A source vertex cannot be matched to the editable mesh.";return null;}
                var key=Key(mapped[0],mapped[1],mapped[2]);
                var lookup=(oldSlot,key.Item1,key.Item2,key.Item3);
                if(!pending.TryGetValue(lookup,out var target))
                {error="A source triangle cannot be matched uniquely.";return null;}
                int face;
                if(target.Multiple==null){face=target.First;pending.Remove(lookup);}
                else
                {
                    int chosen=target.Multiple.Count-1;
                    if(target.UniformSlot==int.MinValue)
                    {
                        chosen=-1;
                        bool useUv=sourceUv.Length==points.Length&&topology.uv.Count==topology.faces.Count;
                        bool useNormals=sourceNormals.Length==points.Length&&topology.corner_normals.Count==topology.faces.Count;
                        bool useColors=sourceColors.Length==points.Length&&topology.corner_colors.Count==topology.faces.Count;
                        if(useUv||useNormals||useColors)
                        {
                            for(int candidate=0;candidate<target.Multiple.Count;candidate++)
                            {
                                int candidateFace=target.Multiple[candidate];int[] candidateCorners=topology.faces[candidateFace];
                                Vector2[] candidateUv=useUv?topology.uv[candidateFace]:Array.Empty<Vector2>();
                                Vector3[] candidateNormals=useNormals?topology.corner_normals[candidateFace]:Array.Empty<Vector3>();
                                Color[] candidateColors=useColors?topology.corner_colors[candidateFace]:Array.Empty<Color>();
                                if(useUv&&candidateUv.Length!=3||useNormals&&candidateNormals.Length!=3||useColors&&candidateColors.Length!=3)continue;
                                bool matches=true;
                                for(int corner=0;corner<3&&matches;corner++)
                                {
                                    int match=-1;
                                    for(int j=0;j<3;j++)if(canonical[candidateCorners[j]]==mapped[corner])
                                    {if(match>=0){match=-1;break;}match=j;}
                                    matches=match>=0&&(!useUv||candidateUv[match]==sourceUv[triangle[corner]])&&
                                        (!useNormals||candidateNormals[match]==sourceNormals[triangle[corner]])&&
                                        (!useColors||candidateColors[match]==sourceColors[triangle[corner]]);
                                }
                                if(!matches)continue;
                                if(chosen>=0){chosen=-1;break;}
                                chosen=candidate;
                            }
                        }
                        if(chosen<0){error="Coincident source triangles make the material mapping ambiguous.";return null;}
                    }
                    face=target.Multiple[chosen];int last=target.Multiple.Count-1;
                    target.Multiple[chosen]=target.Multiple[last];target.Multiple.RemoveAt(last);
                    if(target.Multiple.Count==1){target.First=target.Multiple[0];target.Multiple=null;}
                    pending[lookup]=target;
                }
                int slot=assignments[face];
                if(!bySlot.TryGetValue(slot,out var list))bySlot[slot]=list=new List<int>();
                list.AddRange(triangle);
                triangleSlots[Key(triangle[0],triangle[1],triangle[2])]=slot;
                foreach(int vertex in triangle)
                {
                    if(!vertexSlots.TryGetValue(vertex,out var adjacent))vertexSlots[vertex]=adjacent=new HashSet<int>();
                    adjacent.Add(slot);
                }
            }
            using var lods=RigBindingGeometry.SurfaceLods(source,serialized,surface,points.Length);
            var splitLods=bySlot.Keys.ToDictionary(slot=>slot,_=>new Dictionary<double,int[]>());
            foreach(var lod in lods)
            {
                var partitions=bySlot.Keys.ToDictionary(slot=>slot,_=>new List<int>());
                var lodIndices=lod.Value.AsInt32Array();
                for(int offset=0;offset<lodIndices.Length;offset+=3)
                {
                    var triangle=Key(lodIndices[offset],lodIndices[offset+1],lodIndices[offset+2]);
                    // A zero-area index triple represents a material surface
                    // that disappears at this LOD. Ignore it while repartitioning.
                    if(triangle.Item1==triangle.Item2||triangle.Item2==triangle.Item3)continue;
                    if(!triangleSlots.TryGetValue(triangle,out int slot))
                    {
                        if(bySlot.Count==1)slot=bySlot.Keys.First();
                        else
                        {
                            // Simplification can replace triangles. An unambiguous common
                            // material at all three vertices is still safe to preserve.
                            if(!vertexSlots.TryGetValue(triangle.Item1,out var first)||
                               !vertexSlots.TryGetValue(triangle.Item2,out var second)||
                               !vertexSlots.TryGetValue(triangle.Item3,out var third))
                            {error="A simplified LOD triangle has no source material mapping.";return null;}
                            var candidates=first.Where(candidate=>second.Contains(candidate)&&third.Contains(candidate)).Take(2).ToArray();
                            if(candidates.Length!=1)
                            {error="A simplified LOD triangle crosses material regions and cannot be assigned safely.";return null;}
                            slot=candidates[0];
                        }
                    }
                    partitions[slot].Add(lodIndices[offset]);partitions[slot].Add(lodIndices[offset+1]);partitions[slot].Add(lodIndices[offset+2]);
                }
                foreach(var partition in partitions)
                {
                    // ArrayMesh requires a nonempty LOD index buffer. A
                    // degenerate triangle produces no pixels but lets this
                    // material disappear at the original distance.
                    if(partition.Value.Count==0)
                    {
                        int vertex=bySlot[partition.Key][0];
                        partition.Value.Add(vertex);partition.Value.Add(vertex);partition.Value.Add(vertex);
                    }
                    splitLods[partition.Key][lod.Key.AsDouble()]=partition.Value.ToArray();
                }
            }
            verticesBudget+=(long)points.Length*bySlot.Count*(source.GetBlendShapeCount()+1L);
            if(verticesBudget>1_000_000){error="The material split exceeds the interactive vertex budget.";return null;}
            foreach(var pair in bySlot.OrderBy(pair=>pair.Key))
            {
                // Godot rejects LOD buffers as long as the base buffer. Pad
                // with non-rendering triangles where a split has too few base
                // faces; the editable topology ignores these on reimport.
                int maxLod=splitLods[pair.Key].Values.Select(value=>value.Length).DefaultIfEmpty(0).Max();
                int vertex=pair.Value[0];
                while(pair.Value.Count<=maxLod)
                {pair.Value.Add(vertex);pair.Value.Add(vertex);pair.Value.Add(vertex);}
                groups.Add((surface,pair.Key,pair.Value.ToArray(),splitLods[pair.Key]));
            }
        }
        if(pending.Count!=0||groups.Count==0){error="Not every editable face matches the original source.";return null;}
        var result=new ArrayMesh {BlendShapeMode=source.BlendShapeMode};bool success=false;
        try
        {
            for(int shape=0;shape<source.GetBlendShapeCount();shape++)result.AddBlendShape(source.GetBlendShapeName(shape));
            foreach(var group in groups)
            {
                using var original=source.SurfaceGetArrays(group.Surface);using var arrays=original.Duplicate(false);
                arrays[(int)Mesh.ArrayType.Index]=group.Indices;
                var shapes=source.SurfaceGetBlendShapeArrays(group.Surface);
                if(shapes.Count!=source.GetBlendShapeCount()){error="A source shape target is incomplete.";return null;}
                using var lods=new Godot.Collections.Dictionary();
                foreach(var lod in group.Lods)lods[lod.Key]=lod.Value;
                int before=result.GetSurfaceCount();
                result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,shapes,lods,source.SurfaceGetFormat(group.Surface));
                int output=result.GetSurfaceCount()-1;
                if(output!=before){error="The rebuilt surface could not be created.";return null;}
                result.SurfaceSetName(output,source.SurfaceGetName(group.Surface));
                result.SurfaceSetMaterial(output,group.Slot>=0?materials[group.Slot]:null);
            }
            result.SetMeta("kiwi_modifier_source_surfaces",groups.Select(group=>group.Slot).ToArray());
            result.SetMeta("kiwi_material_repartitioned",true);
            // Every split output keeps the full vertex domain of its source
            // surface. Preserve that identity across subsequent splits so
            // selecting one copy also selects the other copies, without
            // joining originally independent surfaces or UV seams.
            int[] lineage=source.HasMeta("kiwi_material_surface_lineage")&&
                source.GetMeta("kiwi_material_surface_lineage").VariantType==Variant.Type.PackedInt32Array
                ?source.GetMeta("kiwi_material_surface_lineage").AsInt32Array():Array.Empty<int>();
            if(lineage.Length!=source.GetSurfaceCount())lineage=Enumerable.Range(0,source.GetSurfaceCount()).ToArray();
            result.SetMeta("kiwi_material_surface_lineage",groups.Select(group=>lineage[group.Surface]).ToArray());
            // Retain the immediate source mapping for live weight-selection
            // remapping across this edit and its undo/redo snapshots.
            result.SetMeta("_kiwi_material_parent_id",unchecked((long)source.GetInstanceId()));
            result.SetMeta("_kiwi_material_parent_surfaces",groups.Select(group=>group.Surface).ToArray());
            sourceSurfaces=groups.Select(group=>group.Surface).ToArray();
            success=true;return result;
        }
        finally {if(!success)result.Dispose();}
    }
    internal static ArrayMesh? RebuildForComponent(KiwiModelComponent item,int[] assignments,out KiwiRigBinding? binding,
        out ArrayMesh? skinMesh,out string error,Godot.Collections.Array<Material>? targetMaterials=null,int[]? sourceSlotOverride=null)
    {
        binding=null;skinMesh=null;
        var rebuilt=RebuildCore(item,assignments,out error,out var origins,targetMaterials,true,sourceSlotOverride);
        if(rebuilt==null||item.binding==null)return rebuilt;
        var old=item.binding;KiwiRigBinding? copy=null;ArrayMesh? skin=null;bool success=false;
        try
        {
            copy=old.copy_binding();copy.source_mesh=rebuilt;
            copy._topology=new Godot.Collections.Dictionary();copy.revision++;
            if(old.rigid_bone_id.Length==0)
            {
                if(old.influence_count is not (4 or 8)||old.source_mesh==null||
                    old.indices.Count!=old.source_mesh.GetSurfaceCount()||old.weights.Count!=old.indices.Count)
                {error="The existing skin weights do not match their source surfaces.";return null;}
                var newIndices=new Godot.Collections.Array<int[]>();var newWeights=new Godot.Collections.Array<float[]>();
                for(int output=0;output<origins.Length;output++)
                {
                    int sourceSurface=origins[output];
                    if((uint)sourceSurface>=(uint)old.indices.Count){error="A skin surface mapping is invalid.";return null;}
                    int expected=rebuilt.SurfaceGetArrayLen(output)*old.influence_count;
                    if(old.indices[sourceSurface].Length!=expected||old.weights[sourceSurface].Length!=expected)
                    {error="The skin's vertex weights cannot be mapped safely.";return null;}
                    newIndices.Add((int[])old.indices[sourceSurface].Clone());newWeights.Add((float[])old.weights[sourceSurface].Clone());
                }
                var locks=new Godot.Collections.Dictionary();
                var outputBySource=new Dictionary<int,List<int>>();
                for(int output=0;output<origins.Length;output++)
                {
                    if(!outputBySource.TryGetValue(origins[output],out var outputs))outputBySource[origins[output]]=outputs=new List<int>();
                    outputs.Add(output);
                }
                foreach(var entry in old.vertex_influence_locks)
                {
                    if(entry.Key.VariantType!=Variant.Type.Vector2I||entry.Value.VariantType!=Variant.Type.PackedStringArray)
                    {error="A vertex influence lock is malformed.";return null;}
                    Vector2I key=entry.Key.AsVector2I();
                    if((uint)key.X>=(uint)old.indices.Count||key.Y<0||key.Y>=old.indices[key.X].Length/old.influence_count)
                    {error="A vertex influence lock is outside its source surface.";return null;}
                    if(outputBySource.TryGetValue(key.X,out var outputs))
                        foreach(int output in outputs)locks[new Vector2I(output,key.Y)]=entry.Value.AsStringArray();
                }
                copy.indices=newIndices;copy.weights=newWeights;copy.vertex_influence_locks=locks;
                skin=copy.render_mesh();
                if(skin.GetSurfaceCount()!=rebuilt.GetSurfaceCount()||skin.GetBlendShapeCount()!=rebuilt.GetBlendShapeCount())
                {error="The remapped skin could not be rebuilt.";return null;}
            }
            binding=copy;skinMesh=skin;success=true;return rebuilt;
        }
        finally
        {
            if(!success){skin?.Dispose();copy?.Dispose();rebuilt.Dispose();}
        }
    }

}
