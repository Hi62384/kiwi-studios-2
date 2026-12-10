using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

internal sealed class RigWeightTransfer
{
    private const int MaximumTriangles = 100_000;
    // Weight transfer builds a spatial index and one correspondence row for
    // every destination vertex. Bound vertices as well as triangles so meshes
    // with large unused/indexed vertex buffers cannot cause huge temporary
    // allocations during an interactive rig edit.
    private const int MaximumVertices = MaximumTriangles * 3;
    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, int Surface, Vector3I Vertices,
        Aabb Bounds, int Order);
    internal readonly record struct Corner(int Surface, Vector3 Position, Vector2 Uv);
    private readonly record struct PositionCorner(int Surface, Vector3 Position);
    private sealed record Branch(Aabb Bounds, int First, int Count, int Surface, Branch? Left, Branch? Right);
    private readonly Triangle[] _triangles;
    private readonly Branch _tree;
    private readonly KiwiRigBinding _donor;
    private readonly int[][] _indices;
    private readonly float[][] _weights;
    private readonly HashSet<int> _lockedBoneIndices;
    internal string LastError { get; private set; } = "";
    internal HashSet<Corner> LastUnmappedLocks { get; } = new();
    internal HashSet<Vector2I> LastUnmappedExactLocks { get; } = new();

    private RigWeightTransfer(KiwiRigBinding donor, Triangle[] triangles)
    {
        _donor = donor;
        _triangles = triangles;
        _indices = donor.indices.ToArray();
        _weights = donor.weights.ToArray();
        var lockedIds = donor.locked_bones.ToHashSet(StringComparer.Ordinal);
        _lockedBoneIndices = Enumerable.Range(0, donor.bone_ids.Length)
            .Where(index => lockedIds.Contains(donor.bone_ids[index])).ToHashSet();
        _tree = Build(0, triangles.Length);
    }

    internal static RigWeightTransfer? Create(KiwiRigBinding donor, Func<bool> cancelled)
    {
        if (donor.source_mesh is not { } mesh || donor.influence_count is not (4 or 8) ||
            donor.rigid_bone_id.Length > 0 || donor.bone_ids.Length == 0 ||
            donor.bone_ids.Any(string.IsNullOrWhiteSpace) ||
            donor.bone_ids.Distinct(StringComparer.Ordinal).Count() != donor.bone_ids.Length ||
            !RigBindingGeometry.ValidTransform(donor.mesh_to_rig) ||
            donor.indices.Count != mesh.GetSurfaceCount() || donor.weights.Count != mesh.GetSurfaceCount()) return null;
        var knownBoneIds = donor.bone_ids.ToHashSet(StringComparer.Ordinal);
        var sourceVertexCounts = new int[mesh.GetSurfaceCount()];
        var triangles = new List<Triangle>();
        int visited = 0, totalVertices = 0;
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            if (RigBindingGeometry.SurfacePrimitive(mesh,surface) != Mesh.PrimitiveType.Triangles)
                return null;
            using var arrays = mesh.SurfaceGetArrays(surface);
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (points.Length > MaximumVertices - totalVertices) return null;
            totalVertices += points.Length;
            sourceVertexCounts[surface] = points.Length;
            var ids = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            var sourceBones = donor.indices[surface];
            var sourceWeights = donor.weights[surface];
            if (sourceBones.Length != (long)points.Length * donor.influence_count || sourceWeights.Length != sourceBones.Length)
                return null;
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                if ((vertex & 1023) == 0 && cancelled()) return null;
                if (RigBindingGeometry.VertexWeightError(sourceBones, sourceWeights, donor.influence_count,
                    donor.bone_ids.Length, vertex) != null) return null;
            }
            for (int i = 0; i < points.Length; i++) points[i] = donor.mesh_to_rig * points[i];
            int length = ids.Length == 0 ? points.Length : ids.Length;
            for (int i = 0; i + 2 < length; i += 3)
            {
                if ((visited & 1023) == 0 && cancelled()) return null;
                if (++visited > MaximumTriangles) return null;
                int a = ids.Length == 0 ? i : ids[i], b = ids.Length == 0 ? i + 1 : ids[i + 1], c = ids.Length == 0 ? i + 2 : ids[i + 2];
                if ((uint)a >= points.Length || (uint)b >= points.Length || (uint)c >= points.Length) return null;
                if (!points[a].IsFinite() || !points[b].IsFinite() || !points[c].IsFinite()) continue;
                var edgeA = points[b] - points[a]; var edgeB = points[c] - points[a];
                double aa = Dot(edgeA, edgeA), bb = Dot(edgeB, edgeB), ab = Dot(edgeA, edgeB);
                double area = aa * bb - ab * ab;
                if (!double.IsFinite(area) || aa <= 0 || bb <= 0 || area <= aa * bb * 1e-12) continue;
                var bounds = new Aabb(points[a], Vector3.Zero).Expand(points[b]).Expand(points[c]);
                triangles.Add(new Triangle(points[a], points[b], points[c], surface, new Vector3I(a, b, c), bounds, visited));
            }
        }
        foreach (var entry in donor.vertex_influence_locks)
        {
            if (entry.Key.VariantType != Variant.Type.Vector2I || entry.Value.VariantType != Variant.Type.PackedStringArray)
                return null;
            if (entry.Value.AsStringArray().Any(id => !knownBoneIds.Contains(id))) return null;
            Vector2I key = entry.Key.AsVector2I();
            if ((uint)key.X >= (uint)sourceVertexCounts.Length ||
                (uint)key.Y >= (uint)sourceVertexCounts[key.X]) return null;
        }
        return triangles.Count == 0 || cancelled() ? null : new RigWeightTransfer(donor, triangles.ToArray());
    }

    // Welded topology can only remain joined under animation when every
    // contributing source corner has the same influences and local locks.
    internal bool WeldWeightsCompatible(KiwiModelMesh original,Godot.Collections.Array<int[]> groups)
    {
        LastError="";
        var positions=new Dictionary<Vector3,int>();
        for(int group=0;group<groups.Count;group++)foreach(int vertex in groups[group])
        {
            if((uint)vertex>=(uint)original.vertices.Length||!original.vertices[vertex].IsFinite())return false;
            var point=original.vertices[vertex];
            if(positions.TryGetValue(point,out int old)&&old!=group)return false;
            positions[point]=group;
        }
        var recorded=new Dictionary<int,(Dictionary<int,double> Values,string[] Locks)>();
        int influences=_donor.influence_count;
        for(int surface=0;surface<_donor.source_mesh!.GetSurfaceCount();surface++)
        {
            using var arrays=_donor.source_mesh.SurfaceGetArrays(surface);
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if((uint)surface>=(uint)_indices.Length||(uint)surface>=(uint)_weights.Length||
               _indices[surface].Length!=(long)points.Length*influences||_weights[surface].Length!=_indices[surface].Length)return false;
            var used=new bool[points.Length];var raw=arrays[(int)Mesh.ArrayType.Index];
            if(raw.VariantType==Variant.Type.Nil)Array.Fill(used,true);
            else if(raw.VariantType==Variant.Type.PackedInt32Array)
            {
                var indices=raw.AsInt32Array();if(indices.Length==0)Array.Fill(used,true);
                foreach(int index in indices){if((uint)index>=(uint)points.Length)return false;used[index]=true;}
            }
            else return false;
            for(int vertex=0;vertex<points.Length;vertex++)if(used[vertex])
            {
                if(!positions.TryGetValue(points[vertex],out int group))return false;
                if(groups[group].Length<2)continue;
                if(RigBindingGeometry.VertexWeightError(_indices[surface],_weights[surface],influences,_donor.bone_ids.Length,vertex)!=null)return false;
                var values=new Dictionary<int,double>();
                for(int slot=0;slot<influences;slot++)
                {
                    int index=vertex*influences+slot,bone=_indices[surface][index];double amount=_weights[surface][index];
                    if(amount>0)values[bone]=values.GetValueOrDefault(bone)+amount;
                }
                var locks=Locks(surface,vertex).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
                if(recorded.TryGetValue(group,out var previous))
                {
                    if(!locks.SequenceEqual(previous.Locks)||values.Count!=previous.Values.Count||
                       values.Any(pair=>!previous.Values.TryGetValue(pair.Key,out double amount)||Math.Abs(amount-pair.Value)>1e-6))
                    {LastError="Welded vertices have different skin weights or influence locks.";return false;}
                }
                else recorded[group]=(values,locks);
            }
        }
        return true;
    }

    internal sealed record WeldWeightRow(int[] Indices,float[] Weights,string[] Locks,Vector2I[] Sources);

    // Build one influence row per welded topology vertex. Render vertices at
    // material/UV seams do not get extra votes in the average.
    internal Dictionary<Vector3,WeldWeightRow>? WeldWeights(KiwiModelMesh original,KiwiModelMesh edited,
        Godot.Collections.Array<int[]> groups)
    {
        LastError="";
        if(groups.Count!=edited.vertices.Length)return null;
        var positions=new Dictionary<Vector3,int>();
        for(int vertex=0;vertex<original.vertices.Length;vertex++)
            if(!original.vertices[vertex].IsFinite()||!positions.TryAdd(original.vertices[vertex],vertex))return null;
        var merged=new HashSet<int>();
        foreach(var group in groups)if(group.Length>1)foreach(int vertex in group)
        {if((uint)vertex>=(uint)original.vertices.Length)return null;merged.Add(vertex);}
        var values=new Dictionary<int,Dictionary<int,float>>();
        var locks=new Dictionary<int,string[]>();
        var sources=new Dictionary<int,List<Vector2I>>();
        int count=_donor.influence_count;
        for(int surface=0;surface<_donor.source_mesh!.GetSurfaceCount();surface++)
        {
            using var arrays=_donor.source_mesh.SurfaceGetArrays(surface);
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var used=new bool[points.Length];var raw=arrays[(int)Mesh.ArrayType.Index];
            if(raw.VariantType==Variant.Type.Nil)Array.Fill(used,true);
            else if(raw.VariantType==Variant.Type.PackedInt32Array)
            {
                var rawIndices=raw.AsInt32Array();if(rawIndices.Length==0)Array.Fill(used,true);
                foreach(int index in rawIndices){if((uint)index>=(uint)points.Length)return null;used[index]=true;}
            }
            else return null;
            for(int corner=0;corner<points.Length;corner++)if(used[corner])
            {
                if(!positions.TryGetValue(points[corner],out int vertex))return null;
                if(!merged.Contains(vertex))continue;
                if(RigBindingGeometry.VertexWeightError(_indices[surface],_weights[surface],count,_donor.bone_ids.Length,corner)!=null)return null;
                var row=new Dictionary<int,float>();
                for(int slot=0;slot<count;slot++)
                {int offset=corner*count+slot;float weight=_weights[surface][offset];if(weight>0)row[_indices[surface][offset]]=row.GetValueOrDefault(_indices[surface][offset])+weight;}
                var local=Locks(surface,corner).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
                if(values.TryGetValue(vertex,out var existing))
                {
                    if(existing.Count!=row.Count||
                       row.Any(pair=>!existing.TryGetValue(pair.Key,out float prior)||Math.Abs(prior-pair.Value)>1e-6f))
                    {LastError="A source vertex has conflicting weights across its seams.";return null;}
                    // Merging render corners can preserve every local lock by
                    // carrying the union onto the resulting topology vertex.
                    locks[vertex]=locks[vertex].Union(local,StringComparer.Ordinal).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
                }
                else {values[vertex]=row;locks[vertex]=local;sources[vertex]=new List<Vector2I>();}
                sources[vertex].Add(new Vector2I(surface,corner));
            }
        }
        var output=new Dictionary<Vector3,WeldWeightRow>();
        for(int groupIndex=0;groupIndex<groups.Count;groupIndex++)
        {
            var group=groups[groupIndex];if(group.Length<2)continue;
            if(group.Any(vertex=>!values.ContainsKey(vertex)))return null;
            var local=group.SelectMany(vertex=>locks[vertex]).Distinct(StringComparer.Ordinal).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
            var fixedBones=new HashSet<int>(_lockedBoneIndices.Where(bone=>group.Any(vertex=>values[vertex].ContainsKey(bone))));
            foreach(string id in local){int bone=Array.IndexOf(_donor.bone_ids,id);if(bone<0)return null;fixedBones.Add(bone);}
            foreach(int bone in fixedBones)
            {
                float first=values[group[0]].GetValueOrDefault(bone);
                if(group.Any(vertex=>Math.Abs(values[vertex].GetValueOrDefault(bone)-first)>1e-6f))
                {LastError="Welded vertices have different locked influence values.";return null;}
            }
            var average=new Dictionary<int,float>();
            foreach(int vertex in group)foreach(var pair in values[vertex])
                average[pair.Key]=average.GetValueOrDefault(pair.Key)+pair.Value/group.Length;
            foreach(int bone in fixedBones)average.TryAdd(bone,0);
            var fixedRows=average.Where(pair=>fixedBones.Contains(pair.Key)).OrderByDescending(pair=>pair.Value).ThenBy(pair=>pair.Key).ToArray();
            if(fixedRows.Length>count){LastError="Weld cannot fit all locked influences.";return null;}
            var freeRows=average.Where(pair=>!fixedBones.Contains(pair.Key)).OrderByDescending(pair=>pair.Value).ThenBy(pair=>pair.Key).Take(count-fixedRows.Length).ToArray();
            float fixedTotal=fixedRows.Sum(pair=>pair.Value),freeTotal=freeRows.Sum(pair=>pair.Value),remaining=Math.Max(0,1-fixedTotal);
            if(!float.IsFinite(fixedTotal)||fixedTotal>1.000001f||remaining>1e-6f&&!(freeTotal>0))
            {LastError="Weld could not normalize the unlocked influences.";return null;}
            var ids=new int[count];var weights=new float[count];int slotIndex=0;
            foreach(var pair in fixedRows){ids[slotIndex]=pair.Key;weights[slotIndex++]=pair.Value;}
            foreach(var pair in freeRows){ids[slotIndex]=pair.Key;weights[slotIndex++]=pair.Value/freeTotal*remaining;}
            var rowSources=group.SelectMany(vertex=>sources[vertex]).ToArray();
            if(!output.TryAdd(edited.vertices[groupIndex],new WeldWeightRow(ids,weights,local,rowSources)))return null;
        }
        for(int i=0;i<groups.Count;i++)if(groups[i].Length<2&&output.ContainsKey(edited.vertices[i]))return null;
        return output;
    }

    internal KiwiRigBinding? TransferSubdivision(Mesh target,Transform3D transform,Func<bool> cancelled,
        IReadOnlyList<int> sourceSurfaces,int[][][] sourceCorners,bool welded=false,
        Dictionary<Vector3,WeldWeightRow>? weldWeights=null)
    {
        LastError="";LastUnmappedLocks.Clear();
        if(target==null||!transform.IsFinite()||cancelled()||sourceSurfaces.Count!=target.GetSurfaceCount()||
           sourceCorners.Length!=target.GetSurfaceCount())return null;
        var binding=new KiwiRigBinding {source_mesh=target,mesh_to_rig=transform,bone_ids=(string[])_donor.bone_ids.Clone(),
            influence_count=_donor.influence_count,locked_bones=(string[])_donor.locked_bones.Clone(),
            transfer_source_signature=_donor.signature()};
        var unrepresentedLocks=new HashSet<Vector2I>();
        foreach(var entry in _donor.vertex_influence_locks)
            if(entry.Key.VariantType==Variant.Type.Vector2I&&entry.Value.AsStringArray().Length>0)
                unrepresentedLocks.Add(entry.Key.AsVector2I());
        var representedCorners=new HashSet<Vector2I>();
        int count=binding.influence_count,total=0;
        for(int surface=0;surface<target.GetSurfaceCount();surface++)
        {
            int donorSurface=sourceSurfaces[surface];
            if((uint)donorSurface>=(uint)_indices.Length){binding.Dispose();return null;}
            using var oldArrays=_donor.source_mesh!.SurfaceGetArrays(donorSurface);
            using var newArrays=target.SurfaceGetArrays(surface);
            var oldPoints=oldArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var newPoints=newArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var oldUvs=Uvs(oldArrays);var newUvs=Uvs(newArrays);
            var groups=sourceCorners[surface];
            if(groups.Length!=newPoints.Length||newPoints.Length>MaximumVertices-total||newPoints.Length>int.MaxValue/count||
               oldUvs.Length!=0&&oldUvs.Length!=oldPoints.Length||newUvs.Length!=0&&newUvs.Length!=newPoints.Length)
            {binding.Dispose();return null;}
            total+=newPoints.Length;
            var indices=new int[newPoints.Length*count];var amounts=new float[indices.Length];
            var values=new Dictionary<int,float>();var coverage=new Dictionary<int,int>();var localLocks=new HashSet<int>();
            for(int vertex=0;vertex<newPoints.Length;vertex++)
            {
                if((vertex&255)==0&&cancelled()){binding.Dispose();return null;}
                var group=groups[vertex];
                if(group.Length==0||group.Any(index=>(uint)index>=(uint)oldPoints.Length))
                {LastError="Invalid subdivision weight provenance.";binding.Dispose();return null;}
                Vector3 point=Vector3.Zero;Vector2 uv=Vector2.Zero;
                foreach(int index in group){point+=oldPoints[index];if(oldUvs.Length>0)uv+=oldUvs[index]/group.Length;}
                point/=group.Length;
                if(!welded&&(point!=newPoints[vertex]||!(_donor.mesh_to_rig*point).IsEqualApprox(transform*newPoints[vertex])||
                   oldUvs.Length>0&&(newUvs.Length==0||!uv.IsEqualApprox(newUvs[vertex]))))
                {LastError="Subdivision weight provenance no longer matches the source mesh.";binding.Dispose();return null;}
                if(weldWeights!=null&&weldWeights.TryGetValue(newPoints[vertex],out var weldRow))
                {
                    Array.Copy(weldRow.Indices,0,indices,vertex*count,count);
                    Array.Copy(weldRow.Weights,0,amounts,vertex*count,count);
                    if(weldRow.Locks.Length>0)binding.vertex_influence_locks[new Vector2I(surface,vertex)]=weldRow.Locks;
                    foreach(var represented in weldRow.Sources)
                    {unrepresentedLocks.Remove(represented);if(_donor.vertex_influence_locks.Count>0)representedCorners.Add(represented);}
                    continue;
                }
                if(group.Length==1)
                {
                    int original=group[0];
                    Array.Copy(_indices[donorSurface],original*count,indices,vertex*count,count);
                    Array.Copy(_weights[donorSurface],original*count,amounts,vertex*count,count);
                    var local=Locks(donorSurface,original);
                    if(local.Length>0)binding.vertex_influence_locks[new Vector2I(surface,vertex)]=local;
                    unrepresentedLocks.Remove(new Vector2I(donorSurface,original));
                    if(_donor.vertex_influence_locks.Count>0)representedCorners.Add(new Vector2I(donorSurface,original));
                    continue;
                }
                values.Clear();coverage.Clear();localLocks.Clear();
                foreach(int original in group)
                {
                    if(welded)
                    {
                        unrepresentedLocks.Remove(new Vector2I(donorSurface,original));
                        if(_donor.vertex_influence_locks.Count>0)representedCorners.Add(new Vector2I(donorSurface,original));
                    }
                    foreach(string id in Locks(donorSurface,original))
                    {int bone=Array.IndexOf(_donor.bone_ids,id);if(bone>=0)coverage[bone]=coverage.GetValueOrDefault(bone)+1;}
                    for(int slot=0;slot<count;slot++)
                    {
                        int offset=original*count+slot,bone=_indices[donorSurface][offset];
                        float weight=_weights[donorSurface][offset]/group.Length;
                        if(weight>0)values[bone]=values.GetValueOrDefault(bone)+weight;
                    }
                }
                foreach(var pair in coverage)if(pair.Value*2>=group.Length)localLocks.Add(pair.Key);
                foreach(int bone in localLocks)values.TryAdd(bone,0);
                var fixedValues=values.Where(pair=>_lockedBoneIndices.Contains(pair.Key)||localLocks.Contains(pair.Key))
                    .OrderByDescending(pair=>pair.Value).ThenBy(pair=>pair.Key).ToArray();
                if(fixedValues.Length>count){LastError="Subdivision cannot fit all locked influences.";binding.Dispose();return null;}
                float fixedTotal=fixedValues.Sum(pair=>pair.Value);
                var freeValues=values.Where(pair=>!_lockedBoneIndices.Contains(pair.Key)&&!localLocks.Contains(pair.Key))
                    .OrderByDescending(pair=>pair.Value).ThenBy(pair=>pair.Key).Take(count-fixedValues.Length).ToArray();
                float freeTotal=freeValues.Sum(pair=>pair.Value),remaining=Math.Max(0,1-fixedTotal);
                if(!float.IsFinite(fixedTotal)||fixedTotal>1.000001f||remaining>1e-6f&&!(freeTotal>0))
                {LastError="Subdivision could not normalize locked weights.";binding.Dispose();return null;}
                int output=vertex*count,written=0;
                foreach(var pair in fixedValues){indices[output+written]=pair.Key;amounts[output+written++]=pair.Value;}
                foreach(var pair in freeValues){indices[output+written]=pair.Key;amounts[output+written++]=pair.Value/freeTotal*remaining;}
                if(localLocks.Count>0)binding.vertex_influence_locks[new Vector2I(surface,vertex)]=localLocks
                    .Select(index=>_donor.bone_ids[index]).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
            }
            binding.indices.Add(indices);binding.weights.Add(amounts);
        }
        if(unrepresentedLocks.Count>0)
            RemoveEquivalentRepresentedLocks(unrepresentedLocks,representedCorners);
        if(unrepresentedLocks.Count>0)
        {LastError="Subdivision could not preserve every locked source vertex.";binding.Dispose();return null;}
        binding.transfer_preserves_locked_channels=true;
        return binding;
    }

    private void RemoveEquivalentRepresentedLocks(HashSet<Vector2I> missing,HashSet<Vector2I> represented)
    {
        foreach(int surface in missing.Select(value=>value.X).Distinct().ToArray())
        {
            using var arrays=_donor.source_mesh!.SurfaceGetArrays(surface);
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();var uvs=Uvs(arrays);
            var needed=missing.Where(value=>value.X==surface).ToArray();
            var wanted=new HashSet<(Vector3,Vector2)>();
            foreach(var corner in needed)
                wanted.Add((points[corner.Y],corner.Y<uvs.Length?uvs[corner.Y]:Vector2.Zero));
            var candidates=new Dictionary<(Vector3,Vector2),List<int>>();
            foreach(var corner in represented)
            {
                if(corner.X!=surface)continue;
                var key=(points[corner.Y],corner.Y<uvs.Length?uvs[corner.Y]:Vector2.Zero);
                if(!wanted.Contains(key))continue;
                if(!candidates.TryGetValue(key,out var list))candidates[key]=list=new List<int>();
                list.Add(corner.Y);
            }
            var shapes=_donor.source_mesh.SurfaceGetBlendShapeArrays(surface);
            var comparison=new ModelExtrudedShapeOrigins.CornerComparison(arrays,shapes,points.Length,_donor,surface);
            foreach(var corner in needed)
            {
                var key=(points[corner.Y],corner.Y<uvs.Length?uvs[corner.Y]:Vector2.Zero);
                if(!candidates.TryGetValue(key,out var options))continue;
                foreach(int candidate in options)
                {
                    if(!comparison.Same(corner.Y,candidate))continue;
                    missing.Remove(corner);break;
                }
            }
        }
    }

    internal KiwiRigBinding? Transfer(Mesh target, Transform3D transform, Func<bool> cancelled, bool preserveCorners = false,
        bool requireExactCorners = false, IReadOnlyDictionary<Vector3, Vector3>? sourcePositions = null,
        IReadOnlyList<int>? sourceSurfaces = null, bool allowUvMismatchExact = false, bool allowUnmappedLocks = false,
        IReadOnlyList<Vector2[]>? sourceCornerUvs = null, IReadOnlyList<int[]>? sourceCornerIndices = null)
    {
        LastError = "";
        LastUnmappedLocks.Clear();LastUnmappedExactLocks.Clear();
        // Callers that know the material/surface correspondence must supply a
        // complete, valid map. Falling back to a nearest triangle on another
        // surface can silently transfer unrelated skin weights (and can lose
        // locked influences) when a topology edit changes surface ordering.
        if (target == null || !transform.IsFinite() || cancelled()) return null;
        if (sourceSurfaces != null &&
            (sourceSurfaces.Count != target.GetSurfaceCount() ||
             sourceSurfaces.Any(surface => surface < 0 || surface >= _indices.Length)))
            return null;
        if(sourceCornerUvs!=null&&sourceCornerUvs.Count!=target.GetSurfaceCount()||
           sourceCornerIndices!=null&&(!preserveCorners||sourceCornerIndices.Count!=target.GetSurfaceCount()))return null;
        var binding = new KiwiRigBinding
        {
            source_mesh = target, mesh_to_rig = transform,
            bone_ids = (string[])_donor.bone_ids.Clone(), influence_count = _donor.influence_count,
            transfer_source_signature = _donor.signature()
        };
        int count = binding.influence_count;
        var weights = new Dictionary<int, float>(24);
        var localLockCoverage = new Dictionary<int, float>(8);
        var localLocks = new HashSet<int>();
        var unmappedLocks = new HashSet<Corner>();
        var exactUnmappedLocks = new HashSet<Vector2I>();
        if(sourceCornerIndices!=null)
            foreach(var entry in _donor.vertex_influence_locks)
                if(entry.Key.VariantType==Variant.Type.Vector2I&&entry.Value.AsStringArray().Length>0)
                    exactUnmappedLocks.Add(entry.Key.AsVector2I());
        int totalTargetVertices = 0;
        var corners = sourceCornerIndices==null&&(preserveCorners || _donor.vertex_influence_locks.Count > 0)
            ? ReadCorners(cancelled, unmappedLocks) : null;
        // Operations that supply explicit source-position anchors know which
        // donor vertex generated a moved point. Resolve that anchor by position
        // even when the operation also changed its UV; only unanimous duplicate
        // seam weights/locks are accepted by ReadPositionCorners.
        bool needsPositionCorners = sourceCornerIndices==null&&preserveCorners && (allowUvMismatchExact || sourcePositions != null);
        var positionCorners = needsPositionCorners ? ReadPositionCorners(cancelled) : null;
        if (needsPositionCorners && positionCorners == null) { binding.Dispose(); return null; }
        var sourceUvs = corners == null ? null : ReadUvs(_donor.source_mesh!);
        if (preserveCorners)
        {
            if (corners == null && sourceCornerIndices==null) { binding.Dispose(); return null; }
            binding.locked_bones = (string[])_donor.locked_bones.Clone();
        }
        for (int surface = 0; surface < target.GetSurfaceCount(); surface++)
        {
            using var arrays = target.SurfaceGetArrays(surface);
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (points.Length > MaximumVertices - totalTargetVertices || points.Length > int.MaxValue / count)
            { binding.Dispose(); return null; }
            totalTargetVertices += points.Length;
            var uv = corners == null && sourceCornerIndices==null ? Array.Empty<Vector2>() : sourceCornerUvs!=null?sourceCornerUvs[surface]:Uvs(arrays);
            if(sourceCornerUvs!=null&&(uv.Length!=points.Length||uv.Any(value=>!value.IsFinite())))
            {binding.Dispose();return null;}
            int sourceSurface = sourceSurfaces != null ? sourceSurfaces[surface] : surface;
            Vector3[] exactPoints=Array.Empty<Vector3>();Vector2[] exactUvs=Array.Empty<Vector2>();
            if(sourceCornerIndices!=null)
            {
                if((uint)sourceSurface>=(uint)_indices.Length||sourceCornerIndices[surface].Length!=points.Length)
                {binding.Dispose();return null;}
                using var donorArrays=_donor.source_mesh!.SurfaceGetArrays(sourceSurface);
                exactPoints=donorArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();exactUvs=Uvs(donorArrays);
                if(exactUvs.Length!=0&&exactUvs.Length!=exactPoints.Length){binding.Dispose();return null;}
            }
            var indices = new int[points.Length * count];
            var amounts = new float[indices.Length];
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                if ((vertex & 255) == 0 && cancelled()) { binding.Dispose(); return null; }
                // A moved vertex can land exactly on a different donor
                // vertex. Resolve an explicit origin before trying an exact
                // destination-position match, otherwise that coincidence can
                // silently copy the other vertex's skin weights.
                Vector3 lookupPosition=sourcePositions!=null&&sourcePositions.TryGetValue(points[vertex],out var origin)
                    ?origin:points[vertex];
                Vector3 point = transform * lookupPosition;
                if (!point.IsFinite()) { binding.Dispose(); return null; }
                var cornerKey = new Corner(sourceSurface, point, vertex < uv.Length ? uv[vertex] : Vector2.Zero);
                if(sourceCornerIndices!=null)
                {
                    int exact=sourceCornerIndices[surface][vertex];
                    if((uint)exact>=(uint)exactPoints.Length||
                       exactPoints[exact]!=lookupPosition||
                       !(_donor.mesh_to_rig*exactPoints[exact]).IsEqualApprox(point)||
                       exactUvs.Length>0&&(vertex>=uv.Length||exactUvs[exact]!=uv[vertex]))
                    {LastError="The saved source-corner mapping no longer matches the mesh.";binding.Dispose();return null;}
                    Array.Copy(_indices[sourceSurface],exact*count,indices,vertex*count,count);
                    Array.Copy(_weights[sourceSurface],exact*count,amounts,vertex*count,count);
                    var exactLocks=Locks(sourceSurface,exact);
                    if(exactLocks.Length>0)binding.vertex_influence_locks[new Vector2I(surface,vertex)]=exactLocks;
                    exactUnmappedLocks.Remove(new Vector2I(sourceSurface,exact));
                    continue;
                }
                if (corners != null && corners.TryGetValue(cornerKey,
                    out int original) && original >= 0)
                {
                    Array.Copy(_indices[sourceSurface], original * count, indices, vertex * count, count);
                    Array.Copy(_weights[sourceSurface], original * count, amounts, vertex * count, count);
                    if (_donor.vertex_influence_locks.TryGetValue(new Vector2I(sourceSurface, original), out var locked))
                    {
                        binding.vertex_influence_locks[new Vector2I(surface, vertex)] = locked;
                        unmappedLocks.Remove(cornerKey);
                    }
                    continue;
                }
                // UV unwrap changes corner UVs without moving the surface.
                // Preserve exact weights by position only when every
                // coincident source corner has identical influences and locks.
                if(positionCorners!=null&&positionCorners.TryGetValue(new PositionCorner(sourceSurface,point),out int positionMatch)&&positionMatch>=0)
                {
                    Array.Copy(_indices[sourceSurface],positionMatch*count,indices,vertex*count,count);
                    Array.Copy(_weights[sourceSurface],positionMatch*count,amounts,vertex*count,count);
                    var matchedLocks=Locks(sourceSurface,positionMatch);
                    if(matchedLocks.Length>0)binding.vertex_influence_locks[new Vector2I(surface,vertex)]=matchedLocks;
                    unmappedLocks.RemoveWhere(locked=>locked.Surface==sourceSurface&&locked.Position==point);
                    continue;
                }
                if(preserveCorners&&
                   ((corners!=null&&corners.TryGetValue(cornerKey,out int ambiguousCorner)&&ambiguousCorner<0)||
                    (positionCorners!=null&&positionCorners.TryGetValue(new PositionCorner(sourceSurface,point),out int ambiguousPosition)&&ambiguousPosition<0)))
                {
                    // Coincident corners with conflicting weights have no
                    // unique correspondence. A nearest-triangle guess would
                    // silently choose one side even without explicit anchors.
                    LastError = $"Cannot preserve weights at vertex {vertex} on surface {surface}: coincident corners have different weights or locks.";
                    binding.Dispose();return null;
                }
                if (requireExactCorners) { binding.Dispose(); return null; }
                double distance = double.PositiveInfinity;
                int closest = -1;
                Vector3 barycentric = default;
                // Topology edits preserve material identities. Prefer that
                // source surface so nearby geometry in a different material
                // does not capture the new vertex's weights.
                if (sourceSurfaces != null)
                    Search(_tree, point, ref distance, ref closest, ref barycentric, sourceSurface);
                else
                    Search(_tree, point, ref distance, ref closest, ref barycentric);
                if (closest < 0) { binding.Dispose(); return null; }
                var face = _triangles[closest];
                weights.Clear();
                localLockCoverage.Clear();
                localLocks.Clear();
                var sourceLockCorners = 0;
                Corner sourceLock0 = default, sourceLock1 = default, sourceLock2 = default;
                string[] sourceLockIds0 = Array.Empty<string>(), sourceLockIds1 = Array.Empty<string>(), sourceLockIds2 = Array.Empty<string>();
                for (int corner = 0; corner < 3; corner++)
                {
                    int sourceVertex = face.Vertices[corner];
                    if (barycentric[corner] > 1e-6f &&
                        _donor.vertex_influence_locks.TryGetValue(new Vector2I(face.Surface, sourceVertex), out var lockedIds))
                    {
                        foreach (string id in lockedIds.AsStringArray())
                        {
                            int bone = Array.IndexOf(_donor.bone_ids, id);
                            if (bone >= 0)
                                localLockCoverage[bone] = localLockCoverage.GetValueOrDefault(bone) + barycentric[corner];
                        }
                        if (corners != null)
                        {
                            Vector2 sourceUv = (uint)sourceVertex < (uint)sourceUvs![face.Surface].Length
                                ? sourceUvs[face.Surface][sourceVertex] : Vector2.Zero;
                            var sourceCorner = new Corner(face.Surface, facePoint(face, corner), sourceUv);
                            if (corners.TryGetValue(sourceCorner, out int mappedCorner) && mappedCorner >= 0)
                            {
                                if (sourceLockCorners == 0) { sourceLock0 = sourceCorner; sourceLockIds0 = lockedIds.AsStringArray(); }
                                else if (sourceLockCorners == 1) { sourceLock1 = sourceCorner; sourceLockIds1 = lockedIds.AsStringArray(); }
                                else { sourceLock2 = sourceCorner; sourceLockIds2 = lockedIds.AsStringArray(); }
                                sourceLockCorners++;
                            }
                        }
                    }
                    for (int k = 0; k < count; k++)
                    {
                        int offset = sourceVertex * count + k;
                        int bone = _indices[face.Surface][offset];
                        float amount = barycentric[corner] * _weights[face.Surface][offset];
                        if (amount > 0 && float.IsFinite(amount)) weights[bone] = weights.GetValueOrDefault(bone) + amount;
                    }
                }
                foreach (var coverage in localLockCoverage)
                    if (coverage.Value >= 0.5f) localLocks.Add(coverage.Key);
                bool FullyTransferred(string[] ids) => ids.All(id => localLocks.Contains(Array.IndexOf(_donor.bone_ids, id)));
                if (sourceLockCorners > 0 && FullyTransferred(sourceLockIds0)) unmappedLocks.Remove(sourceLock0);
                if (sourceLockCorners > 1 && FullyTransferred(sourceLockIds1)) unmappedLocks.Remove(sourceLock1);
                if (sourceLockCorners > 2 && FullyTransferred(sourceLockIds2)) unmappedLocks.Remove(sourceLock2);
                // Preserve global and per-vertex locked bone weights at newly
                // generated vertices as interpolated fixed values. Only
                // unlocked influences are normalized into the remaining
                // budget. If locked channels do not fit, fail closed instead
                // of discarding one.
                foreach (int bone in localLocks) weights.TryAdd(bone, 0);
                var fixedWeights = weights.Where(entry => _lockedBoneIndices.Contains(entry.Key) || localLocks.Contains(entry.Key))
                    .OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key).ToArray();
                if (fixedWeights.Length > count) { binding.Dispose(); return null; }
                float fixedTotal = fixedWeights.Sum(entry => entry.Value);
                if (!float.IsFinite(fixedTotal) || fixedTotal > 1.000001f) { binding.Dispose(); return null; }
                var freeWeights = weights.Where(entry =>
                        !_lockedBoneIndices.Contains(entry.Key) && !localLocks.Contains(entry.Key))
                    .OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key)
                    .Take(count - fixedWeights.Length).ToArray();
                float freeTotal = freeWeights.Sum(entry => entry.Value);
                float remaining = Math.Max(0, 1 - fixedTotal);
                if (remaining > 1e-6f && !(freeTotal > 0)) { binding.Dispose(); return null; }
                int output = vertex * count;
                int written = 0;
                foreach (var entry in fixedWeights)
                {
                    indices[output + written] = entry.Key;
                    amounts[output + written] = entry.Value;
                    written++;
                }
                foreach (var entry in freeWeights)
                {
                    indices[output + written] = entry.Key;
                    amounts[output + written] = entry.Value / freeTotal * remaining;
                    written++;
                }
                if (localLocks.Count > 0)
                    binding.vertex_influence_locks[new Vector2I(surface, vertex)] = localLocks
                        .Select(index => _donor.bone_ids[index]).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            }
            binding.indices.Add(indices);
            binding.weights.Add(amounts);
        }
        if(sourceCornerIndices!=null&&exactUnmappedLocks.Count>0)
        {
            // A split is a transaction over two meshes. The caller must
            // prove their combined exact corner maps cover every lock.
            if(allowUnmappedLocks){LastUnmappedExactLocks.UnionWith(exactUnmappedLocks);return binding;}
            LastError="Some locked source vertices could not be mapped.";binding.Dispose();return null;
        }
        if (sourceCornerIndices!=null||unmappedLocks.Count == 0)
        {
            binding.transfer_preserves_locked_channels = true;
            return binding;
        }
        if(allowUnmappedLocks)
        {
            LastUnmappedLocks.UnionWith(unmappedLocks);
            return binding;
        }
        binding.Dispose();
        return null;
    }

    private static Vector2[] Uvs(Godot.Collections.Array arrays)
    {
        var uv = arrays[(int)Mesh.ArrayType.TexUV];
        return uv.VariantType == Variant.Type.PackedVector2Array ? uv.AsVector2Array() : Array.Empty<Vector2>();
    }

    private static Vector2[][] ReadUvs(Mesh mesh)
    {
        var result = new Vector2[mesh.GetSurfaceCount()][];
        for (int surface = 0; surface < result.Length; surface++)
        {
            using var arrays = mesh.SurfaceGetArrays(surface);
            result[surface] = Uvs(arrays);
        }
        return result;
    }

    private Vector3 facePoint(Triangle face, int corner) => corner switch
    {
        0 => face.A,
        1 => face.B,
        _ => face.C
    };

    private Dictionary<Corner, int>? ReadCorners(Func<bool> cancelled, HashSet<Corner> lockedCorners)
    {
        var mesh = _donor.source_mesh!;
        var result = new Dictionary<Corner, int>();
        int count = _donor.influence_count;
        for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
        {
            using var arrays = mesh.SurfaceGetArrays(surface);
            var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var uv = Uvs(arrays);
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                if ((vertex & 1023) == 0 && cancelled()) return null;
                var point = _donor.mesh_to_rig * points[vertex];
                if (!point.IsFinite()) continue;
                var key = new Corner(surface, point, vertex < uv.Length ? uv[vertex] : Vector2.Zero);
                var locks = Locks(surface, vertex);
                if (locks.Length > 0) lockedCorners.Add(key);
                if (result.TryAdd(key, vertex)) continue;
                int other = result[key];
                if (other < 0) continue;
                var otherLocks = Locks(surface, other);
                if (!_indices[surface].AsSpan(vertex * count, count).SequenceEqual(_indices[surface].AsSpan(other * count, count)) ||
                    !_weights[surface].AsSpan(vertex * count, count).SequenceEqual(_weights[surface].AsSpan(other * count, count)) ||
                    locks.Length != otherLocks.Length || !locks.All(id => Array.IndexOf(otherLocks, id) >= 0))
                    result[key] = -1;
            }
        }
        return result;
    }

    private Dictionary<PositionCorner,int>? ReadPositionCorners(Func<bool> cancelled)
    {
        var mesh=_donor.source_mesh!;var result=new Dictionary<PositionCorner,int>();int count=_donor.influence_count;
        for(int surface=0;surface<mesh.GetSurfaceCount();surface++)
        {
            using var arrays=mesh.SurfaceGetArrays(surface);var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            for(int vertex=0;vertex<points.Length;vertex++)
            {
                if((vertex&1023)==0&&cancelled())return null;
                Vector3 point=_donor.mesh_to_rig*points[vertex];if(!point.IsFinite())continue;
                var key=new PositionCorner(surface,point);if(result.TryAdd(key,vertex))continue;
                int other=result[key];if(other<0)continue;
                var firstLocks=Locks(surface,vertex);var otherLocks=Locks(surface,other);
                if(!_indices[surface].AsSpan(vertex*count,count).SequenceEqual(_indices[surface].AsSpan(other*count,count))||
                    !_weights[surface].AsSpan(vertex*count,count).SequenceEqual(_weights[surface].AsSpan(other*count,count))||
                    firstLocks.Length!=otherLocks.Length||!firstLocks.All(id=>Array.IndexOf(otherLocks,id)>=0))
                    result[key]=-1;
            }
        }
        return result;
    }

    private string[] Locks(int surface, int vertex) =>
        _donor.vertex_influence_locks.GetValueOrDefault(new Vector2I(surface, vertex), Array.Empty<string>()).AsStringArray();

    private Branch Build(int first, int count)
    {
        var bounds = _triangles[first].Bounds;
        int surface = _triangles[first].Surface;
        for (int i = first + 1; i < first + count; i++)
        {
            bounds = bounds.Merge(_triangles[i].Bounds);
            if (_triangles[i].Surface != surface) surface = -1;
        }
        if (count <= 8) return new Branch(bounds, first, count, surface, null, null);
        int axis = (int)bounds.Size.MaxAxisIndex();
        Array.Sort(_triangles, first, count, Comparer<Triangle>.Create((a, b) =>
        {
            int order = a.Bounds.GetCenter()[axis].CompareTo(b.Bounds.GetCenter()[axis]);
            return order == 0 ? a.Order.CompareTo(b.Order) : order;
        }));
        int half = count / 2;
        return new Branch(bounds, first, count, surface, Build(first, half), Build(first + half, count - half));
    }

    private static double DistanceSquared(Vector3 first, Vector3 second)
    {
        double x=(double)first.X-second.X, y=(double)first.Y-second.Y, z=(double)first.Z-second.Z;
        return x*x+y*y+z*z;
    }

    private static double BoxDistance(Vector3 point, Aabb bounds)
    {
        double sum=0;
        for(int axis=0;axis<3;axis++)
        {
            double lower=bounds.Position[axis], upper=lower+bounds.Size[axis], value=point[axis];
            double delta=Math.Max(0,Math.Max(lower-value,value-upper));
            sum+=delta*delta;
        }
        return sum;
    }

    private void Search(Branch node, Vector3 point, ref double distance, ref int closest, ref Vector3 barycentric,
        int surface = -1)
    {
        if (surface >= 0 && node.Surface >= 0 && node.Surface != surface) return;
        if (BoxDistance(point, node.Bounds) > distance) return;
        if (node.Left is { } left && node.Right is { } right)
        {
            if (BoxDistance(point, right.Bounds) < BoxDistance(point, left.Bounds)) (left, right) = (right, left);
            Search(left, point, ref distance, ref closest, ref barycentric, surface);
            Search(right, point, ref distance, ref closest, ref barycentric, surface);
            return;
        }
        for (int i = node.First; i < node.First + node.Count; i++)
        {
            var face = _triangles[i];
            if (surface >= 0 && face.Surface != surface) continue;
            var weights = ClosestWeights(point, face);
            double next = DistanceSquared(point, face.A * weights.X + face.B * weights.Y + face.C * weights.Z);
            if (!double.IsFinite(next) || next > distance ||
                next == distance && closest >= 0 && face.Order >= _triangles[closest].Order) continue;
            distance = next;
            closest = i;
            barycentric = weights;
        }
    }

    private static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;

    private static Vector3 ClosestWeights(Vector3 point, Triangle face)
    {
        var u = face.B - face.A;
        var v = face.C - face.A;
        var offset = point - face.A;
        double uu = Dot(u, u), uv = Dot(u, v), vv = Dot(v, v), up = Dot(u, offset), vp = Dot(v, offset);
        double determinant = uu * vv - uv * uv;
        float b = (float)((vv * up - uv * vp) / determinant);
        float c = (float)((uu * vp - uv * up) / determinant);
        if (b >= 0 && c >= 0 && b + c <= 1) return new Vector3(1 - b - c, b, c);

        static float Along(Vector3 point, Vector3 a, Vector3 b)
        {
            var line = b - a;
            double lengthSquared = Dot(line, line);
            return lengthSquared > 0 ? (float)Math.Clamp(Dot(point - a, line) / lengthSquared, 0, 1) : 0;
        }
        float ab = Along(point, face.A, face.B), ac = Along(point, face.A, face.C), bc = Along(point, face.B, face.C);
        double dab = DistanceSquared(point,face.A.Lerp(face.B, ab));
        double dac = DistanceSquared(point,face.A.Lerp(face.C, ac));
        double dbc = DistanceSquared(point,face.B.Lerp(face.C, bc));
        if (dab <= dac && dab <= dbc) return new Vector3(1 - ab, ab, 0);
        return dac <= dbc ? new Vector3(1 - ac, 0, ac) : new Vector3(0, 1 - bc, bc);
    }
}
