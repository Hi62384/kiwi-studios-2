using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Build exact shape-delta correspondence before creating extruded surfaces.
// Position alone is insufficient at seams: two render vertices can occupy
// the same location but move differently in a blend shape.
internal static class ModelExtrudedShapeOrigins
{
    // Map each subdivided render corner to the source render corners on the
    // same original face. Every returned list has equal weights. Keeping the
    // face in this lookup is what prevents a UV seam from borrowing a shape
    // delta from the adjacent face.
    internal static int[][][]? SubdivisionCorners(KiwiModelMesh original,KiwiModelMesh edited,ArrayMesh donor,
        ArrayMesh rendered,int[] faceOrigins,Godot.Collections.Array<int[]> vertexOrigins,int[] materialOrder,
        Godot.Collections.Array<Material> materials,KiwiRigBinding? binding=null,bool interpolateEdges=false,
        bool filterOriginsToFace=false,bool verifyTargetUvs=true)
    {
        if(faceOrigins.Length!=edited.faces.Count||vertexOrigins.Count!=edited.vertices.Length||
           materialOrder.Length!=rendered.GetSurfaceCount()||original.materials.Length<original.faces.Count||
           edited.materials.Length<edited.faces.Count)return null;
        var originalOrder=Enumerable.Range(0,original.faces.Count).Select(face=>original.materials[face]).Distinct().ToArray();
        if(originalOrder.Length!=donor.GetSurfaceCount())return null;
        using var originalRender=original.render_mesh(materials);
        if(originalRender.GetSurfaceCount()!=donor.GetSurfaceCount())return null;
        var oldTopology=new ModelMeshOperations.Snapshot(original);
        var newTopology=new ModelMeshOperations.Snapshot(edited);
        var emptyOrigins=new Dictionary<Vector3,Vector3>();
        var result=new int[materialOrder.Length][][];
        for(int outputSurface=0;outputSurface<materialOrder.Length;outputSurface++)
        {
            int sourceSurface=materialOrder[outputSurface],oldSurface=Array.IndexOf(originalOrder,sourceSurface);
            if(sourceSurface<0||sourceSurface>=donor.GetSurfaceCount()||oldSurface<0)return null;
            using var oldArrays=originalRender.SurfaceGetArrays(oldSurface);
            using var newArrays=rendered.SurfaceGetArrays(outputSurface);
            using var donorArrays=donor.SurfaceGetArrays(sourceSurface);
            if(oldArrays[(int)Mesh.ArrayType.Index].VariantType!=Variant.Type.Nil&&oldArrays[(int)Mesh.ArrayType.Index].AsInt32Array().Length>0||
               newArrays[(int)Mesh.ArrayType.Index].VariantType!=Variant.Type.Nil&&newArrays[(int)Mesh.ArrayType.Index].AsInt32Array().Length>0)return null;
            var oldPoints=oldArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var oldUvs=oldArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var newPoints=newArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var newUvs=newArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var donorIndexValue=donorArrays[(int)Mesh.ArrayType.Index];
            var donorIndices=donorIndexValue.VariantType==Variant.Type.Nil?Array.Empty<int>():donorIndexValue.AsInt32Array();
            int donorVertexCount=donorArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
            var donorShapes=donor.SurfaceGetBlendShapeArrays(sourceSurface);
            if(oldUvs.Length!=oldPoints.Length||newUvs.Length!=newPoints.Length||
               donorIndices.Length>0&&donorIndices.Length!=oldPoints.Length)return null;
            // Preserve the authored triangle-corner identity. Two coincident
            // corners may share UVs and shapes but carry different skin
            // weights, so a position/UV lookup cannot choose between them.
            var ordered=donorIndices.Length>0?donorIndices:Enumerable.Range(0,oldPoints.Length).ToArray();
            if(!TryMap(donor,sourceSurface,oldPoints,emptyOrigins,out var mapped,oldUvs,targetSourceIndices:ordered))return null;
            var faceCorners=new Dictionary<int,int[]>();int at=0;
            CornerComparison? comparison=null;
            for(int face=0;face<original.faces.Count;face++)
            {
                if(original.materials[face]!=sourceSurface)continue;
                var cornerMap=Enumerable.Repeat(-1,original.faces[face].Length).ToArray();
                foreach(int corner in oldTopology.Triangles(face))
                {
                    if((uint)corner>=(uint)cornerMap.Length||at>=mapped.Length)return null;
                    int candidate=mapped[at++];
                    if(cornerMap[corner]>=0&&cornerMap[corner]!=candidate)
                    {
                        int existing=cornerMap[corner];
                        comparison??=new CornerComparison(donorArrays,donorShapes,donorVertexCount,binding,sourceSurface);
                        if(!comparison.Same(existing,candidate))return null;
                    }
                    else cornerMap[corner]=candidate;
                }
                if(cornerMap.Any(index=>index<0))return null;
                faceCorners[face]=cornerMap;
            }
            if(at!=oldPoints.Length)return null;
            var output=new List<int[]>(newPoints.Length);at=0;
            for(int face=0;face<edited.faces.Count;face++)
            {
                if(edited.materials[face]!=sourceSurface)continue;
                int originalFace=faceOrigins[face];
                if(!faceCorners.TryGetValue(originalFace,out var donorCorners)||
                   originalFace>=original.uv.Count||original.uv[originalFace].Length!=original.faces[originalFace].Length)return null;
                foreach(int corner in newTopology.Triangles(face))
                {
                    if(at>=newPoints.Length||(uint)corner>=(uint)edited.faces[face].Length)return null;
                    int vertex=edited.faces[face][corner];
                    if((uint)vertex>=(uint)vertexOrigins.Count||edited.vertices[vertex]!=newPoints[at])return null;
                    var sourceVertices=vertexOrigins[vertex];
                    if(filterOriginsToFace)sourceVertices=sourceVertices.Where(index=>original.faces[originalFace].Contains(index)).ToArray();
                    if(sourceVertices.Length==0||sourceVertices.Any(index=>(uint)index>=(uint)original.vertices.Length))return null;
                    var indices=new int[sourceVertices.Length];Vector2 uv=Vector2.Zero;
                    float[]? edgeWeights=interpolateEdges?EdgeWeights(edited.vertices[vertex],sourceVertices.Select(index=>original.vertices[index]).ToArray()):null;
                    if(interpolateEdges&&edgeWeights==null)return null;
                    for(int index=0;index<sourceVertices.Length;index++)
                    {
                        int oldCorner=Array.IndexOf(original.faces[originalFace],sourceVertices[index]);
                        if(oldCorner<0||Array.LastIndexOf(original.faces[originalFace],sourceVertices[index])!=oldCorner)return null;
                        indices[index]=donorCorners[oldCorner];
                        uv+=original.uv[originalFace][oldCorner]*(edgeWeights?[index]??(1f/sourceVertices.Length));
                    }
                    if(verifyTargetUvs&&!uv.IsEqualApprox(newUvs[at]))return null;
                    output.Add(indices);at++;
                }
            }
            if(at!=newPoints.Length)return null;
            result[outputSurface]=output.ToArray();
        }
        return result;
    }

    // A welded topology vertex must not split apart when any imported shape
    // is played. Check all contributing render corners, including UV seams,
    // before accepting the weld. Attribute seams remain per-corner.
    internal static bool WeldShapesCompatible(ArrayMesh source,KiwiModelMesh original,
        Godot.Collections.Array<int[]> groups)
    {
        int shapes=source.GetBlendShapeCount();if(shapes==0)return true;
        if((long)shapes*groups.Count>1_000_000)return false;
        var positions=new Dictionary<Vector3,int>();
        for(int group=0;group<groups.Count;group++)foreach(int vertex in groups[group])
        {
            if((uint)vertex>=(uint)original.vertices.Length||!original.vertices[vertex].IsFinite())return false;
            var point=original.vertices[vertex];
            if(positions.TryGetValue(point,out int existing)&&existing!=group)return false;
            positions[point]=group;
        }
        var seen=new bool[shapes*groups.Count];var deltas=new Vector3[seen.Length];
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            using var arrays=source.SurfaceGetArrays(surface);
            if(arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)return false;
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var used=new bool[points.Length];var rawIndices=arrays[(int)Mesh.ArrayType.Index];
            if(rawIndices.VariantType==Variant.Type.Nil)Array.Fill(used,true);
            else if(rawIndices.VariantType==Variant.Type.PackedInt32Array)
            {
                var indices=rawIndices.AsInt32Array();if(indices.Length==0)Array.Fill(used,true);
                foreach(int index in indices){if((uint)index>=(uint)points.Length)return false;used[index]=true;}
            }
            else return false;
            var targets=source.SurfaceGetBlendShapeArrays(surface);if(targets.Count!=shapes)return false;
            for(int shape=0;shape<shapes;shape++)
            {
                var value=targets[shape][(int)Mesh.ArrayType.Vertex];
                if(value.VariantType is not (Variant.Type.Nil or Variant.Type.PackedVector3Array))return false;
                var shapePoints=value.VariantType==Variant.Type.Nil?Array.Empty<Vector3>():value.AsVector3Array();
                if(shapePoints.Length!=0&&shapePoints.Length!=points.Length)return false;
                for(int i=0;i<points.Length;i++)if(used[i])
                {
                    if(!positions.TryGetValue(points[i],out int group))return false;
                    // Existing per-corner shape seams are unrelated to this
                    // weld when their topology vertex was not merged.
                    if(groups[group].Length<2)continue;
                    Vector3 delta=shapePoints.Length==0?Vector3.Zero:source.BlendShapeMode==Mesh.BlendShapeMode.Relative?
                        shapePoints[i]:shapePoints[i]-points[i];
                    if(!delta.IsFinite())return false;
                    int index=shape*groups.Count+group;
                    if(seen[index]&&!deltas[index].IsEqualApprox(delta))return false;
                    seen[index]=true;deltas[index]=delta;
                }
            }
        }
        return true;
    }

    // Average once per topology vertex, not once per render corner: UV and
    // material seams often duplicate corners and must not bias the weld.
    internal static Dictionary<Vector3,Vector3[]>? WeldShapeDeltas(ArrayMesh source,KiwiModelMesh original,
        KiwiModelMesh edited,Godot.Collections.Array<int[]> groups)
    {
        int shapeCount=source.GetBlendShapeCount();
        if(groups.Count!=edited.vertices.Length||(long)shapeCount*original.vertices.Length>1_000_000)return null;
        if(shapeCount==0)return new Dictionary<Vector3,Vector3[]>();
        var merged=new HashSet<int>();
        foreach(var group in groups)if(group.Length>1)foreach(int vertex in group)
        {if((uint)vertex>=(uint)original.vertices.Length)return null;merged.Add(vertex);}
        var vertices=new Dictionary<Vector3,int>();
        for(int i=0;i<original.vertices.Length;i++)
        {
            if(!original.vertices[i].IsFinite()||!vertices.TryAdd(original.vertices[i],i))return null;
        }
        var deltas=new Vector3[shapeCount*original.vertices.Length];
        var seen=new bool[deltas.Length];
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            using var arrays=source.SurfaceGetArrays(surface);
            if(arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)return null;
            var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var used=new bool[points.Length];var raw=arrays[(int)Mesh.ArrayType.Index];
            if(raw.VariantType==Variant.Type.Nil)Array.Fill(used,true);
            else if(raw.VariantType==Variant.Type.PackedInt32Array)
            {
                var indices=raw.AsInt32Array();if(indices.Length==0)Array.Fill(used,true);
                foreach(int index in indices){if((uint)index>=(uint)points.Length)return null;used[index]=true;}
            }
            else return null;
            var shapes=source.SurfaceGetBlendShapeArrays(surface);if(shapes.Count!=shapeCount)return null;
            for(int shape=0;shape<shapeCount;shape++)
            {
                var value=shapes[shape][(int)Mesh.ArrayType.Vertex];
                if(value.VariantType is not (Variant.Type.Nil or Variant.Type.PackedVector3Array))return null;
                var target=value.VariantType==Variant.Type.Nil?Array.Empty<Vector3>():value.AsVector3Array();
                if(target.Length!=0&&target.Length!=points.Length)return null;
                for(int i=0;i<points.Length;i++)if(used[i])
                {
                    if(!vertices.TryGetValue(points[i],out int vertex))return null;
                    if(!merged.Contains(vertex))continue;
                    Vector3 delta=target.Length==0?Vector3.Zero:source.BlendShapeMode==Mesh.BlendShapeMode.Relative?
                        target[i]:target[i]-points[i];
                    int index=shape*original.vertices.Length+vertex;
                    // A shape seam on a single topology vertex has no unique
                    // movement to average, so retain the existing safe guard.
                    if(!delta.IsFinite()||seen[index]&&!deltas[index].IsEqualApprox(delta))return null;
                    seen[index]=true;deltas[index]=delta;
                }
            }
        }
        var result=new Dictionary<Vector3,Vector3[]>();
        for(int group=0;group<groups.Count;group++)
        {
            if(groups[group].Length<2)continue;
            var average=new Vector3[shapeCount];
            foreach(int vertex in groups[group])
            {
                if((uint)vertex>=(uint)original.vertices.Length)return null;
                for(int shape=0;shape<shapeCount;shape++)
                {
                    int index=shape*original.vertices.Length+vertex;
                    if(!seen[index])return null;
                    average[shape]+=deltas[index]/groups[group].Length;
                }
            }
            if(!edited.vertices[group].IsFinite()||!result.TryAdd(edited.vertices[group],average))return null;
        }
        // An unrelated output vertex at the same location must not inherit a
        // welded shape movement merely because its coordinates coincide.
        for(int group=0;group<groups.Count;group++)
            if(groups[group].Length<2&&result.ContainsKey(edited.vertices[group]))return null;
        return result;
    }

    // Calculate stable interpolation weights from a generated point and its
    // source edge. Reject off-edge or extrapolated mappings rather than
    // borrowing unrelated corner data across a seam.
    private static float[]? EdgeWeights(Vector3 point,Vector3[] source)
    {
        if(!point.IsFinite()||source.Length is <1 or >2||source.Any(value=>!value.IsFinite()))return null;
        if(source.Length==1)return point==source[0]?new[]{1f}:null;
        double x=(double)source[1].X-source[0].X,y=(double)source[1].Y-source[0].Y,z=(double)source[1].Z-source[0].Z;
        double length=x*x+y*y+z*z;if(!double.IsFinite(length)||length<=0)return null;
        double px=(double)point.X-source[0].X,py=(double)point.Y-source[0].Y,pz=(double)point.Z-source[0].Z;
        double t=(px*x+py*y+pz*z)/length;
        if(!double.IsFinite(t)||t< -1e-6||t>1+1e-6)return null;
        double ex=px-t*x,ey=py-t*y,ez=pz-t*z;
        if(ex*ex+ey*ey+ez*ez>length*1e-10)return null;
        float weight=(float)Math.Clamp(t,0,1);return new[]{1-weight,weight};
    }

    // Bridge faces borrow each corner from the neighboring boundary face.
    // Keep that face's UV for source lookup even if the bridge generated a
    // fresh UV island; the generated UV itself remains on the output mesh.
    internal sealed class BridgeSources
    {
        internal readonly Vector2[][] Uvs;
        internal readonly int[][] Indices;
        internal BridgeSources(Vector2[][] uvs,int[][] indices){Uvs=uvs;Indices=indices;}
    }
    internal static Vector2[][]? BridgeSourceUvs(KiwiModelMesh original,KiwiModelMesh bridged,
        ArrayMesh donor,ArrayMesh rendered,int[] materialOrder)
        => BridgeSourceCorners(original,bridged,donor,rendered,materialOrder)?.Uvs;

    internal static BridgeSources? BridgeSourceCorners(KiwiModelMesh original,KiwiModelMesh bridged,
        ArrayMesh donor,ArrayMesh rendered,int[] materialOrder,KiwiRigBinding? binding=null)
    {
        if(!original.vertices.SequenceEqual(bridged.vertices)||bridged.faces.Count<=original.faces.Count||
           original.materials.Length<original.faces.Count||bridged.materials.Length<bridged.faces.Count||
           materialOrder.Length!=rendered.GetSurfaceCount())return null;
        for(int face=0;face<original.faces.Count;face++)
            if(!original.faces[face].SequenceEqual(bridged.faces[face])||original.materials[face]!=bridged.materials[face]||
               face>=original.uv.Count||original.uv[face].Length!=original.faces[face].Length)return null;
        var byVertex=new Dictionary<(int Material,int Vertex),List<(int Face,int Corner)>>();
        var byEdge=new Dictionary<(int Material,int A,int B),List<int>>();
        for(int face=0;face<original.faces.Count;face++)
        {
            int material=original.materials[face];var vertices=original.faces[face];
            for(int corner=0;corner<vertices.Length;corner++)
            {
                int vertex=vertices[corner],other=vertices[(corner+1)%vertices.Length];
                if((uint)vertex>=(uint)original.vertices.Length)return null;
                var vk=(material,vertex);if(!byVertex.TryGetValue(vk,out var choices))byVertex[vk]=choices=new();choices.Add((face,corner));
                var ek=(material,Math.Min(vertex,other),Math.Max(vertex,other));if(!byEdge.TryGetValue(ek,out var faces))byEdge[ek]=faces=new();faces.Add(face);
            }
        }
        using var originalRender=original.render_mesh(new Godot.Collections.Array<Material>());
        var originalOrder=original.materials.Take(original.faces.Count).Distinct().ToArray();
        if(originalRender.GetSurfaceCount()!=donor.GetSurfaceCount()||originalOrder.Length!=donor.GetSurfaceCount())return null;
        var oldTopology=new ModelMeshOperations.Snapshot(original);var snapshot=new ModelMeshOperations.Snapshot(bridged);
        var result=new Vector2[materialOrder.Length][];var resultIndices=new int[materialOrder.Length][];
        for(int surface=0;surface<materialOrder.Length;surface++)
        {
            int material=materialOrder[surface],oldSurface=Array.IndexOf(originalOrder,material);
            if((uint)material>=(uint)donor.GetSurfaceCount()||oldSurface<0)return null;
            using var donorArrays=donor.SurfaceGetArrays(material);using var oldArrays=originalRender.SurfaceGetArrays(oldSurface);
            bool hasSourceUv=donorArrays[(int)Mesh.ArrayType.TexUV].VariantType==Variant.Type.PackedVector2Array;
            var oldPoints=oldArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();var oldUvs=oldArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var donorIndex=donorArrays[(int)Mesh.ArrayType.Index];var ordered=donorIndex.VariantType==Variant.Type.Nil?Array.Empty<int>():donorIndex.AsInt32Array();
            if(ordered.Length==0)ordered=Enumerable.Range(0,oldPoints.Length).ToArray();
            if(ordered.Length!=oldPoints.Length||oldUvs.Length!=oldPoints.Length)return null;
            var emptyOrigins=new Dictionary<Vector3,Vector3>();
            if(!TryMap(donor,material,oldPoints,emptyOrigins,out var mapped,oldUvs,targetSourceIndices:ordered)&&
               !TryMap(donor,material,oldPoints,emptyOrigins,out mapped,oldUvs,binding:binding))return null;
            var donorPoints=donorArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var comparison=new CornerComparison(donorArrays,donor.SurfaceGetBlendShapeArrays(material),donorPoints.Length,binding,material);
            var faceCorners=new Dictionary<int,int[]>();int oldAt=0;
            for(int face=0;face<original.faces.Count;face++)
            {
                if(original.materials[face]!=material)continue;
                var cornerMap=Enumerable.Repeat(-1,original.faces[face].Length).ToArray();
                foreach(int corner in oldTopology.Triangles(face))
                {
                    if((uint)corner>=(uint)cornerMap.Length||oldAt>=mapped.Length)return null;
                    int candidate=mapped[oldAt++];
                    if(cornerMap[corner]>=0&&cornerMap[corner]!=candidate&&!comparison.Same(cornerMap[corner],candidate))return null;
                    cornerMap[corner]=candidate;
                }
                if(cornerMap.Any(index=>index<0))return null;faceCorners[face]=cornerMap;
            }
            if(oldAt!=oldPoints.Length)return null;
            using var arrays=rendered.SurfaceGetArrays(surface);
            var outputPoints=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();var output=new List<Vector2>(outputPoints.Length);
            var outputIndices=new List<int>(outputPoints.Length);int at=0;
            for(int face=0;face<bridged.faces.Count;face++)
            {
                if(bridged.materials[face]!=material)continue;
                var vertices=bridged.faces[face];
                foreach(int corner in snapshot.Triangles(face))
                {
                    if((uint)corner>=(uint)vertices.Length||at>=outputPoints.Length)return null;
                    int vertex=vertices[corner];if((uint)vertex>=(uint)bridged.vertices.Length||bridged.vertices[vertex]!=outputPoints[at])return null;
                    (int Face,int Corner) selected;
                    if(face<original.faces.Count)selected=(face,corner);
                    else
                    {
                        if(!byVertex.TryGetValue((material,vertex),out var all))return null;
                        var adjacent=new HashSet<int>();
                        foreach(int neighbor in new[]{vertices[(corner+vertices.Length-1)%vertices.Length],vertices[(corner+1)%vertices.Length]})
                            if(byEdge.TryGetValue((material,Math.Min(vertex,neighbor),Math.Max(vertex,neighbor)),out var faces)&&faces.Count==1)adjacent.Add(faces[0]);
                        var candidates=all.Where(choice=>adjacent.Count==0||adjacent.Contains(choice.Face)).ToArray();
                        if(candidates.Length==0)return null;selected=candidates[0];
                        int selectedIndex=faceCorners[selected.Face][selected.Corner];
                        foreach(var candidate in candidates.Skip(1))
                            if((hasSourceUv&&original.uv[candidate.Face][candidate.Corner]!=original.uv[selected.Face][selected.Corner])||
                               !comparison.Same(selectedIndex,faceCorners[candidate.Face][candidate.Corner]))return null;
                    }
                    Vector2 sourceUv=original.uv[selected.Face][selected.Corner];
                    if(!sourceUv.IsFinite()||!faceCorners.TryGetValue(selected.Face,out var indices))return null;
                    output.Add(hasSourceUv?sourceUv:Vector2.Zero);outputIndices.Add(indices[selected.Corner]);at++;
                }
            }
            if(at!=outputPoints.Length)return null;result[surface]=output.ToArray();resultIndices[surface]=outputIndices.ToArray();
        }
        return new BridgeSources(result,resultIndices);
    }

    internal sealed class CornerComparison
    {
        private readonly int _count;
        private readonly List<Func<int,int,bool>> _checks=new();
        private readonly Dictionary<int,string[]> _locks=new();
        private bool _valid=true;
        internal CornerComparison(Godot.Collections.Array arrays,Godot.Collections.Array<Godot.Collections.Array> shapes,
            int vertexCount,KiwiRigBinding? binding,int surface)
        {
            _count=vertexCount;
            if(vertexCount<=0){_valid=false;return;}
            AddChannels(arrays);
            foreach(var shape in shapes)AddChannels(shape);
            if(binding==null)return;
            if((uint)surface>=(uint)binding.indices.Count||(uint)surface>=(uint)binding.weights.Count)
            {_valid=false;return;}
            int count=binding.influence_count;var indices=binding.indices[surface];var weights=binding.weights[surface];
            if(count<=0||indices.Length!=(long)vertexCount*count||weights.Length!=indices.Length)
            {_valid=false;return;}
            Add(indices);Add(weights);
            foreach(var entry in binding.vertex_influence_locks)
                if(entry.Key.VariantType==Variant.Type.Vector2I&&entry.Key.AsVector2I().X==surface)
                    _locks[entry.Key.AsVector2I().Y]=entry.Value.AsStringArray().OrderBy(id=>id,StringComparer.Ordinal).ToArray();
        }
        private void Add<T>(T[] values) where T:IEquatable<T>
        {
            if(values.Length%_count!=0){_valid=false;return;}
            int stride=values.Length/_count;
            _checks.Add((first,second)=>
            {
                for(int index=0;index<stride;index++)
                    if(!values[first*stride+index].Equals(values[second*stride+index]))return false;
                return true;
            });
        }
        private void AddChannels(Godot.Collections.Array arrays)
        {
            for(int channel=0;channel<arrays.Count;channel++)
            {
                if(channel==(int)Mesh.ArrayType.Index)continue;
                var value=arrays[channel];
                switch(value.VariantType)
                {
                    case Variant.Type.Nil:break;
                    case Variant.Type.PackedByteArray:Add(value.AsByteArray());break;
                    case Variant.Type.PackedInt32Array:Add(value.AsInt32Array());break;
                    case Variant.Type.PackedInt64Array:Add(value.AsInt64Array());break;
                    case Variant.Type.PackedFloat32Array:Add(value.AsFloat32Array());break;
                    case Variant.Type.PackedFloat64Array:Add(value.AsFloat64Array());break;
                    case Variant.Type.PackedVector2Array:Add(value.AsVector2Array());break;
                    case Variant.Type.PackedVector3Array:Add(value.AsVector3Array());break;
                    case Variant.Type.PackedVector4Array:Add(value.AsVector4Array());break;
                    case Variant.Type.PackedColorArray:Add(value.AsColorArray());break;
                    default:_valid=false;break;
                }
            }
        }
        internal bool Same(int first,int second)
        {
            if(!_valid||(uint)first>=(uint)_count||(uint)second>=(uint)_count)return false;
            foreach(var check in _checks)if(!check(first,second))return false;
            return _locks.GetValueOrDefault(first,Array.Empty<string>()).SequenceEqual(_locks.GetValueOrDefault(second,Array.Empty<string>()));
        }
    }

    // Materialize interpolated donor corners, then use the existing shape
    // reconstruction path to retain the target mesh's shading frames. This
    // keeps normalized and relative shapes on the same code path as other
    // topology edits, including secondary UVs and authored directions.
    internal static ArrayMesh? RebuildSubdivisionShapes(ArrayMesh source,ArrayMesh target,int[] sourceSurfaces,int[][][] corners,bool interpolateEdges=false,Plane? cutPlane=null,IReadOnlySet<Vector3>? cutPositions=null,Dictionary<Vector3,Vector3[]>? weldDeltas=null)
    {
        if(sourceSurfaces.Length!=target.GetSurfaceCount()||corners.Length!=sourceSurfaces.Length)return null;
        if(cutPlane is { } plane && (!interpolateEdges||cutPositions==null||!plane.Normal.IsFinite()||!float.IsFinite(plane.D)||
            Math.Abs(plane.Normal.LengthSquared()-1)>1e-5f))return null;
        using var interpolated=new ArrayMesh {BlendShapeMode=source.BlendShapeMode};
        for(int shape=0;shape<source.GetBlendShapeCount();shape++)interpolated.AddBlendShape(source.GetBlendShapeName(shape));
        var exact=new int[sourceSurfaces.Length][];
        for(int surface=0;surface<sourceSurfaces.Length;surface++)
        {
            int donor=sourceSurfaces[surface];
            if((uint)donor>=(uint)source.GetSurfaceCount())return null;
            using var oldArrays=source.SurfaceGetArrays(donor);
            using var targetArrays=target.SurfaceGetArrays(surface);
            using var arrays=targetArrays.Duplicate();
            var oldPoints=oldArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var newPoints=targetArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var mapping=corners[surface];
            if(mapping.Length!=newPoints.Length||mapping.Any(group=>group.Length==0||group.Any(index=>(uint)index>=(uint)oldPoints.Length)))return null;
            float[][]? weights=null;
            if(interpolateEdges)
            {
                weights=new float[mapping.Length][];
                for(int i=0;i<mapping.Length;i++)
                {
                    var edge=Array.ConvertAll(mapping[i],index=>oldPoints[index]);
                    var calculated=EdgeWeights(newPoints[i],edge);if(calculated==null)return null;
                    weights[i]=calculated;
                }
            }
            float Weight(int row,int column)=>weights==null?1f/mapping[row].Length:weights[row][column];
            Vector2[] Average2(Vector2[] values)
            {
                var result=new Vector2[mapping.Length];
                for(int i=0;i<result.Length;i++)for(int j=0;j<mapping[i].Length;j++)result[i]+=values[mapping[i][j]]*Weight(i,j);
                return result;
            }
            Vector3[] Average3(Vector3[] values,bool direction=false)
            {
                var result=new Vector3[mapping.Length];
                for(int i=0;i<result.Length;i++)
                {
                    for(int j=0;j<mapping[i].Length;j++)result[i]+=values[mapping[i][j]]*Weight(i,j);
                    if(direction&&!result[i].IsZeroApprox())result[i]=result[i].Normalized();
                }
                return result;
            }
            float[] AverageTangents(float[] values)
            {
                var result=new float[mapping.Length*4];
                for(int i=0;i<mapping.Length;i++)
                {
                    Vector3 tangent=Vector3.Zero;float handedness=0;
                    for(int j=0;j<mapping[i].Length;j++){int index=mapping[i][j];float weight=Weight(i,j);tangent+=Direction(values,index)*weight;handedness+=values[index*4+3]*weight;}
                    if(!tangent.IsZeroApprox())tangent=tangent.Normalized();
                    result[i*4]=tangent.X;result[i*4+1]=tangent.Y;result[i*4+2]=tangent.Z;result[i*4+3]=handedness<0?-1:1;
                }
                return result;
            }
            var oldNormals=oldArrays[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array
                ?oldArrays[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
            var oldTangents=oldArrays[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array
                ?oldArrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
            bool hasNormals=targetArrays[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array;
            bool hasTangents=targetArrays[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array;
            if(oldNormals.Length!=0&&oldNormals.Length!=oldPoints.Length||oldTangents.Length!=0&&oldTangents.Length!=oldPoints.Length*4||
               oldNormals.Length>0&&!hasNormals||oldTangents.Length>0&&!hasTangents)return null;
            if(oldNormals.Length>0)arrays[(int)Mesh.ArrayType.Normal]=Average3(oldNormals,true);
            // Subdivision does not rotate the source surface. Use the
            // generated tangent frame as the temporary base so an arbitrary
            // tangent sign change cannot flip an authored shape normal.
            var targetTangents=hasTangents?targetArrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
            var donorTangents=oldTangents.Length>0?AverageTangents(oldTangents):Array.Empty<float>();
            if(hasTangents&&targetTangents.Length!=newPoints.Length*4)return null;
            var uv2=oldArrays[(int)Mesh.ArrayType.TexUV2];
            if(uv2.VariantType==Variant.Type.PackedVector2Array)
            {
                var values=uv2.AsVector2Array();if(values.Length!=oldPoints.Length)return null;
                arrays[(int)Mesh.ArrayType.TexUV2]=Average2(values);
            }
            else if(uv2.VariantType!=Variant.Type.Nil)return null;
            // Custom attributes use four documented packed formats or float
            // channels. Decode their actual representation before averaging;
            // averaging the bytes of half floats would corrupt the values.
            foreach(var channel in new[]{Mesh.ArrayType.Custom0,Mesh.ArrayType.Custom1,Mesh.ArrayType.Custom2,Mesh.ArrayType.Custom3})
            {
                var value=oldArrays[(int)channel];if(value.VariantType==Variant.Type.Nil)continue;
                if(value.VariantType==Variant.Type.PackedFloat32Array)
                {
                    var input=value.AsFloat32Array();if(oldPoints.Length==0||input.Length%oldPoints.Length!=0)return null;
                    int stride=input.Length/oldPoints.Length;if(stride<1||stride>4)return null;
                    var output=new float[mapping.Length*stride];
                    for(int i=0;i<mapping.Length;i++)for(int component=0;component<stride;component++)
                    {for(int j=0;j<mapping[i].Length;j++)output[i*stride+component]+=input[mapping[i][j]*stride+component]*Weight(i,j);}
                    arrays[(int)channel]=output;
                }
                else if(value.VariantType==Variant.Type.PackedByteArray)
                {
                    var input=value.AsByteArray();if(oldPoints.Length==0||input.Length%oldPoints.Length!=0)return null;
                    int stride=input.Length/oldPoints.Length;if(stride<1||stride>16)return null;
                    int channelIndex=(int)channel-(int)Mesh.ArrayType.Custom0;
                    var format=(Mesh.ArrayCustomFormat)(((ulong)source.SurfaceGetFormat(donor)>>
                        ((int)Mesh.ArrayFormat.FormatCustom0Shift+channelIndex*3))&7UL);
                    bool half=format is Mesh.ArrayCustomFormat.RgHalf or Mesh.ArrayCustomFormat.RgbaHalf;
                    bool signed=format==Mesh.ArrayCustomFormat.Rgba8Snorm;
                    if(format is not (Mesh.ArrayCustomFormat.Rgba8Unorm or Mesh.ArrayCustomFormat.Rgba8Snorm or
                        Mesh.ArrayCustomFormat.RgHalf or Mesh.ArrayCustomFormat.RgbaHalf)||
                       stride!=(format==Mesh.ArrayCustomFormat.RgbaHalf?8:4))return null;
                    var output=new byte[mapping.Length*stride];
                    for(int i=0;i<mapping.Length;i++)
                    {
                        if(mapping[i].Length==1){Array.Copy(input,mapping[i][0]*stride,output,i*stride,stride);continue;}
                        if(half)
                        {
                            for(int component=0;component<stride;component+=2)
                            {
                                double total=0;
                                for(int j=0;j<mapping[i].Length;j++)
                                {
                                    int index=mapping[i][j],offset=index*stride+component;
                                    ushort bits=(ushort)(input[offset]|input[offset+1]<<8);
                                    float number=(float)BitConverter.UInt16BitsToHalf(bits);
                                    if(!float.IsFinite(number))return null;
                                    total+=number*Weight(i,j);
                                }
                                float average=(float)total;
                                if(!float.IsFinite(average)||Math.Abs(average)>65504)return null;
                                ushort packed=BitConverter.HalfToUInt16Bits((Half)average);
                                output[i*stride+component]=(byte)packed;output[i*stride+component+1]=(byte)(packed>>8);
                            }
                        }
                        else for(int component=0;component<stride;component++)
                        {
                            double total=0;
                            for(int j=0;j<mapping[i].Length;j++)
                            {
                                int index=mapping[i][j];byte valueByte=input[index*stride+component];
                                total+=(signed?Math.Max(-127,(int)unchecked((sbyte)valueByte)):valueByte)*Weight(i,j);
                            }
                            int average=(int)Math.Round(total,MidpointRounding.AwayFromZero);
                            output[i*stride+component]=signed?unchecked((byte)(sbyte)Math.Clamp(average,-127,127)):(byte)Math.Clamp(average,0,255);
                        }
                    }
                    arrays[(int)channel]=output;
                }
                else return null;
            }
            var shapes=source.SurfaceGetBlendShapeArrays(donor);
            if(shapes.Count!=source.GetBlendShapeCount())return null;
            var generatedShapes=new Godot.Collections.Array<Godot.Collections.Array>();
            int shapeIndex=0;
            foreach(var shape in shapes)
            {
                if(shape.Count!=(int)Mesh.ArrayType.Max)return null;
                var shapePoints=shape[(int)Mesh.ArrayType.Vertex].VariantType==Variant.Type.Nil
                    ?Array.Empty<Vector3>():shape[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                if(shapePoints.Length!=0&&shapePoints.Length!=oldPoints.Length)return null;
                var delta=new Vector3[oldPoints.Length];
                for(int i=0;i<delta.Length;i++)delta[i]=shapePoints.Length==0?Vector3.Zero:
                    source.BlendShapeMode==Mesh.BlendShapeMode.Relative?shapePoints[i]:shapePoints[i]-oldPoints[i];
                var baseWeights=weights;
                Vector3[] interpolatedDelta;
                if(cutPlane is { } activePlane)
                {
                    var absolute=new Vector3[oldPoints.Length];
                    for(int i=0;i<absolute.Length;i++)
                    {
                        absolute[i]=oldPoints[i]+delta[i];
                        if(!absolute[i].IsFinite())return null;
                    }
                    weights=(float[][])weights!.Clone();
                    double Distance(Vector3 point)=>(double)activePlane.Normal.X*point.X+
                        (double)activePlane.Normal.Y*point.Y+(double)activePlane.Normal.Z*point.Z-activePlane.D;
                    for(int i=0;i<mapping.Length;i++)
                    {
                        var group=mapping[i];double scale=group.Length==2?oldPoints[group[0]].DistanceTo(oldPoints[group[1]]):1;
                        double tolerance=Math.Max(1e-7,scale*1e-6);
                        if(!cutPositions!.Contains(newPoints[i]))continue;
                        if(group.Length==1)
                        {
                            // A pre-existing seam corner that moves away from
                            // the plane changes topology; do not fabricate a
                            // correspondence for that case.
                            if(Math.Abs(Distance(absolute[group[0]]))>tolerance)return null;
                            continue;
                        }
                        if(group.Length!=2)return null;
                        double d0=Distance(absolute[group[0]]),d1=Distance(absolute[group[1]]),denominator=d0-d1;
                        if(!double.IsFinite(d0)||!double.IsFinite(d1))return null;
                        if(Math.Abs(denominator)<=1e-15)
                        {if(Math.Abs(d0)>tolerance||Math.Abs(d1)>tolerance)return null;continue;}
                        double t=d0/denominator;
                        if(!double.IsFinite(t)||t < -1e-6||t > 1+1e-6)return null;
                        float weight=(float)Math.Clamp(t,0,1);weights[i]=new[]{1-weight,weight};
                    }
                    interpolatedDelta=Average3(absolute);
                    for(int i=0;i<interpolatedDelta.Length;i++)
                    {
                        if(cutPositions!.Contains(newPoints[i]))
                            interpolatedDelta[i]-=activePlane.Normal*(float)Distance(interpolatedDelta[i]);
                        if(source.BlendShapeMode==Mesh.BlendShapeMode.Relative)interpolatedDelta[i]-=newPoints[i];
                    }
                }
                else
                {
                    interpolatedDelta=Average3(delta);
                    if(weldDeltas!=null)for(int i=0;i<interpolatedDelta.Length;i++)
                        if(weldDeltas.TryGetValue(newPoints[i],out var welded))
                        {
                            if(welded.Length!=shapes.Count)return null;
                            interpolatedDelta[i]=welded[shapeIndex];
                        }
                    if(source.BlendShapeMode!=Mesh.BlendShapeMode.Relative)
                        for(int i=0;i<interpolatedDelta.Length;i++)interpolatedDelta[i]+=newPoints[i];
                }
                if(interpolatedDelta.Any(point=>!point.IsFinite()))return null;
                var rebuilt=new Godot.Collections.Array();rebuilt.Resize((int)Mesh.ArrayType.Max);
                rebuilt[(int)Mesh.ArrayType.Vertex]=interpolatedDelta;
                if(shape[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array)
                {
                    var normals=shape[(int)Mesh.ArrayType.Normal].AsVector3Array();
                    if(normals.Length!=oldPoints.Length||oldNormals.Length!=oldPoints.Length||!hasNormals)return null;
                    rebuilt[(int)Mesh.ArrayType.Normal]=Average3(normals,true);
                }
                else if(shape[(int)Mesh.ArrayType.Normal].VariantType!=Variant.Type.Nil)return null;
                else if(hasNormals)
                {
                    var absolute=(Vector3[])interpolatedDelta.Clone();
                    if(source.BlendShapeMode==Mesh.BlendShapeMode.Relative)
                        for(int i=0;i<absolute.Length;i++)absolute[i]+=newPoints[i];
                    var normals=ShapeNormals(absolute,arrays);
                    if(normals==null)return null;
                    rebuilt[(int)Mesh.ArrayType.Normal]=normals;
                }
                if(shape[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array)
                {
                    var tangents=shape[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
                    if(tangents.Length!=oldPoints.Length*4||oldTangents.Length!=oldPoints.Length*4||!hasTangents)return null;
                    var blendedTangents=AverageTangents(tangents);
                    for(int i=0;i<mapping.Length;i++)
                        blendedTangents[i*4+3]=targetTangents[i*4+3]*(blendedTangents[i*4+3]*donorTangents[i*4+3]<0?-1:1);
                    rebuilt[(int)Mesh.ArrayType.Tangent]=blendedTangents;
                }
                else if(shape[(int)Mesh.ArrayType.Tangent].VariantType!=Variant.Type.Nil)return null;
                else if(hasTangents)rebuilt[(int)Mesh.ArrayType.Tangent]=arrays[(int)Mesh.ArrayType.Tangent];
                generatedShapes.Add(rebuilt);
                shapeIndex++;
                weights=baseWeights;
            }
            ulong customBits=0;for(int channel=0;channel<4;channel++)customBits|=7UL<<((int)Mesh.ArrayFormat.FormatCustom0Shift+channel*3);
            ulong flags=((ulong)target.SurfaceGetFormat(surface)&~customBits)|((ulong)source.SurfaceGetFormat(donor)&customBits);
            interpolated.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,generatedShapes,flags:(Mesh.ArrayFormat)flags);
            if(interpolated.GetSurfaceCount()!=surface+1)return null;
            interpolated.SurfaceSetName(surface,source.SurfaceGetName(donor));
            exact[surface]=Enumerable.Range(0,newPoints.Length).ToArray();
        }
        return RebuildPositionShapes(interpolated,target,new Dictionary<Vector3,Vector3>(),
            Enumerable.Range(0,sourceSurfaces.Length).ToArray(),sourceCornerIndices:exact);
    }
    internal static int[][]? DuplicateCornerIndices(KiwiModelMesh original,KiwiModelMesh edited,ArrayMesh donor,
        ArrayMesh rendered,int[] faceOrigins,int[] materialOrder,Vector2[][] sourceUvs,Godot.Collections.Array<Material> materials,
        IReadOnlyDictionary<Vector3,Vector3>? generatedOrigins=null,KiwiRigBinding? binding=null)
    {
        if(original.materials.Length<original.faces.Count||edited.materials.Length<edited.faces.Count||
           faceOrigins.Length!=edited.faces.Count||materialOrder.Length!=rendered.GetSurfaceCount()||
           sourceUvs.Length!=materialOrder.Length)return null;
        var originalOrder=Enumerable.Range(0,original.faces.Count).Select(face=>original.materials[face]).Distinct().ToArray();
        if(originalOrder.Length!=donor.GetSurfaceCount()||originalOrder.Any(surface=>surface<0||surface>=donor.GetSurfaceCount()))return null;
        using var originalRender=original.render_mesh(materials);
        if(originalRender.GetSurfaceCount()!=donor.GetSurfaceCount())return null;
        var originalSnapshot=new ModelMeshOperations.Snapshot(original);
        var editedSnapshot=new ModelMeshOperations.Snapshot(edited);
        var result=new int[materialOrder.Length][];
        for(int outputSurface=0;outputSurface<materialOrder.Length;outputSurface++)
        {
            int surface=materialOrder[outputSurface];
            if((uint)surface>=(uint)donor.GetSurfaceCount())return null;
            int originalSurface=Array.IndexOf(originalOrder,surface);
            if(originalSurface<0)return null;
            using var donorArrays=donor.SurfaceGetArrays(surface);
            using var originalArrays=originalRender.SurfaceGetArrays(originalSurface);
            using var targetArrays=rendered.SurfaceGetArrays(outputSurface);
            var donorPoints=donorArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var donorUvs=donorArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var donorIndices=donorArrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            var sourcePoints=originalArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var sourceUv=originalArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var targetPoints=targetArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var donorNormals=donorArrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            var originalNormals=originalArrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            if(generatedOrigins!=null&&donorNormals.Length>0&&
               (donorNormals.Length!=donorPoints.Length||originalNormals.Length!=sourcePoints.Length))return null;
            CornerComparison? comparison=generatedOrigins!=null
                ?new CornerComparison(donorArrays,donor.SurfaceGetBlendShapeArrays(surface),donorPoints.Length,binding,surface):null;
            if(originalArrays[(int)Mesh.ArrayType.Index].AsInt32Array().Length>0||
               targetArrays[(int)Mesh.ArrayType.Index].AsInt32Array().Length>0||sourceUv.Length!=sourcePoints.Length||
               sourceUvs[outputSurface].Length!=targetPoints.Length||donorUvs.Length!=0&&donorUvs.Length!=donorPoints.Length||
               (donorIndices.Length==0?donorPoints.Length:donorIndices.Length)!=sourcePoints.Length)return null;
            // Imported vertex edits may rebuild hard normals per triangle,
            // whereas the editable polygon renderer uses one normal for the
            // whole polygon. A normal mismatch is not a topology mismatch.
            // Match complete triangles by their positions and source UVs;
            // use normals only to distinguish coincident, otherwise ambiguous
            // triangles, then compare every retained channel and skin lock.
            int DonorIndex(int corner)=>donorIndices.Length==0?corner:donorIndices[corner];
            static int ComparePoint(Vector3 a,Vector3 b)
            {
                int x=a.X.CompareTo(b.X);if(x!=0)return x;
                int y=a.Y.CompareTo(b.Y);return y!=0?y:a.Z.CompareTo(b.Z);
            }
            static (Vector3,Vector3,Vector3) TriangleKey(Vector3 a,Vector3 b,Vector3 c)
            {
                if(ComparePoint(a,b)>0)(a,b)=(b,a);
                if(ComparePoint(b,c)>0)(b,c)=(c,b);
                if(ComparePoint(a,b)>0)(a,b)=(b,a);
                return (a,b,c);
            }
            Dictionary<(Vector3,Vector3,Vector3),List<int>>? donorTrianglesByGeometry=null;
            bool[]? consumed=null;
            if(generatedOrigins!=null)
            {
                if(sourcePoints.Length%3!=0)return null;
                donorTrianglesByGeometry=new();
                consumed=new bool[sourcePoints.Length/3];
                for(int start=0;start<sourcePoints.Length;start+=3)
                {
                    int a=DonorIndex(start),b=DonorIndex(start+1),c=DonorIndex(start+2);
                    if((uint)a>=(uint)donorPoints.Length||(uint)b>=(uint)donorPoints.Length||
                       (uint)c>=(uint)donorPoints.Length)return null;
                    var key=TriangleKey(donorPoints[a],donorPoints[b],donorPoints[c]);
                    if(!donorTrianglesByGeometry.TryGetValue(key,out var candidates))
                        donorTrianglesByGeometry[key]=candidates=new List<int>();
                    // Bound matching costs on malformed coincident imports.
                    if(candidates.Count>=256)return null;
                    candidates.Add(start);
                }
            }
            var corners=new Dictionary<int,List<(int Index,Vector3 Point,Vector2 Uv)>>();
            int at=0;
            for(int face=0;face<original.faces.Count;face++)
            {
                if(original.materials[face]!=surface)continue;
                var faceCorners=new List<(int Index,Vector3 Point,Vector2 Uv)>();
                var triangles=originalSnapshot.Triangles(face);
                if(triangles.Length%3!=0)return null;
                for(int triangle=0;triangle<triangles.Length;triangle+=3)
                {
                    if(at+3>sourcePoints.Length)return null;
                    if(donorTrianglesByGeometry==null)
                    {
                        for(int corner=0;corner<3;corner++)
                        {
                            int index=at+corner,donorIndex=DonorIndex(index);
                            if((uint)donorIndex>=(uint)donorPoints.Length||donorPoints[donorIndex]!=sourcePoints[index]||
                               donorUvs.Length>0&&donorUvs[donorIndex]!=sourceUv[index])return null;
                            faceCorners.Add((donorIndex,sourcePoints[index],sourceUv[index]));
                        }
                    }
                    else
                    {
                        var key=TriangleKey(sourcePoints[at],sourcePoints[at+1],sourcePoints[at+2]);
                        if(!donorTrianglesByGeometry.TryGetValue(key,out var candidates))return null;
                        var matches=new List<(int Start,int[] Indices,bool NormalsMatch)>();
                        foreach(int start in candidates)
                        {
                            if(consumed![start/3])continue;
                            var match=new int[3];int used=0;bool valid=true,normalsMatch=donorNormals.Length>0;
                            for(int corner=0;corner<3;corner++)
                            {
                                int index=at+corner,found=-1;
                                for(int candidate=0;candidate<3;candidate++)
                                {
                                    int donorIndex=DonorIndex(start+candidate);
                                    if((used&(1<<candidate))!=0||donorPoints[donorIndex]!=sourcePoints[index]||
                                       donorUvs.Length>0&&donorUvs[donorIndex]!=sourceUv[index])continue;
                                    if(found>=0){valid=false;break;}
                                    found=candidate;
                                }
                                if(!valid||found<0){valid=false;break;}
                                used|=1<<found;match[corner]=DonorIndex(start+found);
                                if(normalsMatch&&donorNormals[match[corner]].Dot(originalNormals[index])<.9999f)
                                    normalsMatch=false;
                            }
                            if(valid)matches.Add((start,match,normalsMatch));
                        }
                        if(matches.Count==0)return null;
                        bool preferNormals=matches.Any(match=>match.NormalsMatch);
                        var selected=matches.First(match=>!preferNormals||match.NormalsMatch);
                        foreach(var match in matches)
                        {
                            if(preferNormals&&!match.NormalsMatch||match.Start==selected.Start)continue;
                            for(int corner=0;corner<3;corner++)
                                if(selected.Indices[corner]!=match.Indices[corner]&&
                                   !comparison!.Same(selected.Indices[corner],match.Indices[corner]))return null;
                        }
                        consumed![selected.Start/3]=true;
                        for(int corner=0;corner<3;corner++)
                            faceCorners.Add((selected.Indices[corner],sourcePoints[at+corner],sourceUv[at+corner]));
                    }
                    at+=3;
                }
                corners[face]=faceCorners;
            }
            if(at!=sourcePoints.Length||consumed!=null&&consumed.Any(used=>!used))return null;
            var mapped=new List<int>(targetPoints.Length);at=0;
            for(int face=0;face<edited.faces.Count;face++)
            {
                if(edited.materials[face]!=surface)continue;
                int sourceFace=faceOrigins[face];
                if(!corners.TryGetValue(sourceFace,out var faceCorners))return null;
                if(generatedOrigins!=null)
                {
                    // Every generated side/cap retains its source polygon.
                    // Match a whole target triangle to the original triangle
                    // touching its boundary edge before resolving corners.
                    // Position/UV alone cannot distinguish hard-face normals.
                    int[] triangles=editedSnapshot.Triangles(face).ToArray();
                    if(triangles.Length%3!=0||faceCorners.Count%3!=0)return null;
                    for(int start=0;start<triangles.Length;start+=3)
                    {
                        if(at+3>targetPoints.Length)return null;
                        var origins=new (Vector3 Point,Vector2 Uv)[3];
                        for(int c=0;c<3;c++)
                        {
                            int corner=triangles[start+c];if((uint)corner>=(uint)edited.faces[face].Length)return null;
                            int vertex=edited.faces[face][corner];
                            if((uint)vertex>=(uint)edited.vertices.Length||edited.vertices[vertex]!=targetPoints[at+c])return null;
                            var point=targetPoints[at+c];
                            origins[c]=(generatedOrigins.TryGetValue(point,out var old)?old:point,sourceUvs[outputSurface][at+c]);
                        }
                        var donorTriangles=new List<int>();
                        for(int t=0;t<faceCorners.Count;t+=3)
                        {
                            bool all=true;
                            for(int c=0;c<3&&all;c++)
                            {
                                bool match=false;
                                for(int k=t;k<t+3;k++)
                                    if(faceCorners[k].Point==origins[c].Point&&faceCorners[k].Uv==origins[c].Uv){match=true;break;}
                                all=match;
                            }
                            if(all)donorTriangles.Add(t);
                        }
                        for(int c=0;c<3;c++)
                        {
                            int match=-1;
                            for(int k=0;k<faceCorners.Count;k++)
                            {
                                var candidate=faceCorners[k];
                                if(candidate.Point!=origins[c].Point||candidate.Uv!=origins[c].Uv||
                                   donorTriangles.Count>0&&!donorTriangles.Contains(k-k%3))continue;
                                if(match>=0&&match!=candidate.Index&&!comparison!.Same(match,candidate.Index))return null;
                                match=candidate.Index;
                            }
                            if(match<0)return null;
                            mapped.Add(match);
                        }
                        at+=3;
                    }
                    continue;
                }
                int occurrence=0;
                foreach(int corner in editedSnapshot.Triangles(face))
                {
                    if(at>=targetPoints.Length||occurrence>=faceCorners.Count||(uint)corner>=(uint)edited.faces[face].Length)return null;
                    int vertex=edited.faces[face][corner];
                    if((uint)vertex>=(uint)edited.vertices.Length||edited.vertices[vertex]!=targetPoints[at]||
                       faceCorners[occurrence].Point!=targetPoints[at]||faceCorners[occurrence].Uv!=sourceUvs[outputSurface][at])return null;
                    mapped.Add(faceCorners[occurrence].Index);occurrence++;at++;
                }
                if(occurrence!=faceCorners.Count)return null;
            }
            if(at!=targetPoints.Length)return null;
            result[outputSurface]=mapped.ToArray();
        }
        return result;
    }
    internal static Vector2[][]? SourceCornerUvs(KiwiModelMesh original,KiwiModelMesh edited,ArrayMesh rendered,
        int[] faceOrigins,int[] materialOrder,IReadOnlyDictionary<Vector3,Vector3> generatedOrigins)
    {
        if(faceOrigins.Length!=edited.faces.Count||materialOrder.Length!=rendered.GetSurfaceCount())return null;
        var snapshot=new ModelMeshOperations.Snapshot(edited);
        var result=new Vector2[materialOrder.Length][];
        for(int surface=0;surface<materialOrder.Length;surface++)
        {
            using var arrays=rendered.SurfaceGetArrays(surface);
            var positions=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil?Array.Empty<int>():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            // SurfaceTool currently emits unindexed corners. If that changes,
            // refuse provenance rather than assume a different vertex order.
            if(indices.Length>0)return null;
            var uv=new List<Vector2>(positions.Length);int renderedIndex=0;
            for(int face=0;face<edited.faces.Count;face++)
            {
                if(face>=edited.materials.Length||edited.materials[face]!=materialOrder[surface])continue;
                int sourceFace=faceOrigins[face];
                if((uint)sourceFace>=(uint)original.faces.Count||sourceFace>=original.uv.Count||
                   sourceFace>=original.materials.Length||original.materials[sourceFace]!=materialOrder[surface])return null;
                var sourceIndices=original.faces[sourceFace];var sourceUvs=original.uv[sourceFace];
                if(sourceIndices.Length!=sourceUvs.Length)return null;
                var targetFace=edited.faces[face];
                foreach(int corner in snapshot.Triangles(face))
                {
                    if((uint)corner>=(uint)targetFace.Length||renderedIndex>=positions.Length)return null;
                    int vertex=targetFace[corner];if((uint)vertex>=(uint)edited.vertices.Length)return null;
                    Vector3 point=edited.vertices[vertex];if(point!=positions[renderedIndex++])return null;
                    Vector3 origin=generatedOrigins.TryGetValue(point,out var old)?old:point;
                    int match=-1;
                    for(int i=0;i<sourceIndices.Length;i++)
                    {
                        int index=sourceIndices[i];if((uint)index>=(uint)original.vertices.Length)return null;
                        if(original.vertices[index]!=origin)continue;
                        if(match>=0&&sourceUvs[match]!=sourceUvs[i])return null;
                        match=i;
                    }
                    if(match<0||!sourceUvs[match].IsFinite())return null;
                    uv.Add(sourceUvs[match]);
                }
            }
            if(renderedIndex!=positions.Length)return null;
            result[surface]=uv.ToArray();
        }
        return result;
    }

    // Carry position-only shape targets over a generated mesh. Other imported
    // shape channels need their own surface-aware reconstruction and are
    // refused here instead of being discarded.
    internal static ArrayMesh? RebuildPositionShapes(ArrayMesh source,ArrayMesh target,
        IReadOnlyDictionary<Vector3,Vector3> generatedOrigins,int[] sourceSurfaces,Vector2[][]? sourceCornerUvs=null,
        Vector3[][]? sourceCornerNormals=null,int[][]? sourceCornerIndices=null)
    {
        if(sourceSurfaces.Length!=target.GetSurfaceCount()||sourceCornerUvs!=null&&sourceCornerUvs.Length!=sourceSurfaces.Length||
           sourceCornerNormals!=null&&sourceCornerNormals.Length!=sourceSurfaces.Length||
           sourceCornerIndices!=null&&sourceCornerIndices.Length!=sourceSurfaces.Length)return null;
        var result=new ArrayMesh { BlendShapeMode=source.BlendShapeMode };
        bool orderedCorners=true;
        for(int index=0;index<source.GetBlendShapeCount();index++)result.AddBlendShape(source.GetBlendShapeName(index));
        for(int surface=0;surface<target.GetSurfaceCount();surface++)
        {
            int donor=sourceSurfaces[surface];
            if(donor<0||donor>=source.GetSurfaceCount()||target.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles)
            {result.Dispose();return null;}
            using var original=source.SurfaceGetArrays(donor);
            using var generated=target.SurfaceGetArrays(surface);
            if(original.Count!=(int)Mesh.ArrayType.Max||generated.Count!=(int)Mesh.ArrayType.Max)
            {result.Dispose();return null;}
            if(generated[(int)Mesh.ArrayType.Index].VariantType!=Variant.Type.Nil&&
               generated[(int)Mesh.ArrayType.Index].AsInt32Array().Length>0)orderedCorners=false;
            // Godot requires every shape to contain the same direction
            // channels as the base surface. Until those channels have been
            // reconstructed for the new side faces, do not submit an invalid
            // blend-shape array or silently substitute incorrect normals.
            bool hasNormals=generated[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array;
            bool hasTangents=generated[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array;
            if(hasTangents&&!hasNormals)
            {result.Dispose();return null;}
            // Editable topology owns the first UV set and vertex colors.
            Vector3[] oldVertices=original[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Vector3[] newVertices=generated[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if(!TryMap(source,donor,newVertices,generatedOrigins,out var map,sourceCornerUvs?[surface],sourceCornerNormals?[surface],sourceCornerIndices?[surface])){result.Dispose();return null;}
            if(original[(int)Mesh.ArrayType.TexUV2].VariantType==Variant.Type.PackedVector2Array)
            {
                var sourceUv=original[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
                if(sourceUv.Length!=oldVertices.Length){result.Dispose();return null;}
                var outputUv=new Vector2[map.Length];
                for(int i=0;i<map.Length;i++)outputUv[i]=sourceUv[map[i]];
                generated[(int)Mesh.ArrayType.TexUV2]=outputUv;
            }
            else if(original[(int)Mesh.ArrayType.TexUV2].VariantType!=Variant.Type.Nil)
            {result.Dispose();return null;}
            foreach(var channel in new[]{Mesh.ArrayType.Custom0,Mesh.ArrayType.Custom1,Mesh.ArrayType.Custom2,Mesh.ArrayType.Custom3})
            {
                var value=original[(int)channel];
                if(value.VariantType==Variant.Type.Nil)continue;
                var expanded=ExpandCustom(value,oldVertices.Length,map);
                if(expanded.VariantType==Variant.Type.Nil){result.Dispose();return null;}
                generated[(int)channel]=expanded;
            }
            var shapes=source.SurfaceGetBlendShapeArrays(donor);
            var rebuilt=new Godot.Collections.Array<Godot.Collections.Array>();
            var oldNormals=original[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array
                ?original[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
            var oldTangents=original[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array
                ?original[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
            foreach(var shape in shapes)
            {
                var sourceNormals=shape[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array
                    ?shape[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
                var sourceTangents=shape[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array
                    ?shape[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
                bool relative=source.BlendShapeMode==Mesh.BlendShapeMode.Relative;
                if(sourceNormals.Length>0&&(!hasNormals||oldNormals.Length!=oldVertices.Length)||
                   sourceTangents.Length>0&&(!hasTangents||oldTangents.Length!=oldVertices.Length*4)||
                   relative&&hasNormals&&sourceNormals.Length==0&&oldNormals.Length>0||
                   relative&&hasTangents&&sourceTangents.Length==0&&oldTangents.Length>0)
                {result.Dispose();return null;}
                var values=shape[(int)Mesh.ArrayType.Vertex].VariantType==Variant.Type.Nil?Array.Empty<Vector3>():shape[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                // A malformed imported shape must not index past its vertex
                // data while rebuilding a topology edit. Leave the original
                // untouched and let the caller report the failed transfer.
                if(values.Length!=0&&values.Length!=oldVertices.Length)
                {result.Dispose();return null;}
                var vertices=new Vector3[newVertices.Length];
                for(int i=0;i<vertices.Length;i++)
                {
                    Vector3 delta=values.Length==0?Vector3.Zero:source.BlendShapeMode==Mesh.BlendShapeMode.Relative?values[map[i]]:values[map[i]]-oldVertices[map[i]];
                    vertices[i]=source.BlendShapeMode==Mesh.BlendShapeMode.Relative?delta:newVertices[i]+delta;
                    if(!vertices[i].IsFinite()){result.Dispose();return null;}
                }
                var rebuiltShape=new Godot.Collections.Array();rebuiltShape.Resize((int)Mesh.ArrayType.Max);
                rebuiltShape[(int)Mesh.ArrayType.Vertex]=vertices;
                if(hasNormals)
                {
                    // A uniform displacement changes no surface direction.
                    // Reusing authored base normals in this case avoids a
                    // visible shading change for an otherwise neutral shape.
                    Vector3 firstDelta=vertices.Length>0?(relative?vertices[0]:vertices[0]-newVertices[0]):Vector3.Zero;
                    bool translationOnly=true;
                    for(int i=1;i<vertices.Length;i++)if((relative?vertices[i]:vertices[i]-newVertices[i])!=firstDelta){translationOnly=false;break;}
                    // Position-only imports have no authored normal/tangent
                    // targets to preserve. The generated mesh has those
                    // channels, so construct its matching shape directions.
                    // Relative vertex targets are offsets, not positions.
                    Vector3[] shapePositions=vertices;
                    if(relative&&!translationOnly&&sourceNormals.Length==0)
                    {
                        shapePositions=new Vector3[vertices.Length];
                        for(int i=0;i<vertices.Length;i++)shapePositions[i]=newVertices[i]+vertices[i];
                    }
                    var normals=translationOnly||relative&&sourceNormals.Length>0
                        ?generated[(int)Mesh.ArrayType.Normal].AsVector3Array():ShapeNormals(shapePositions,generated);
                    if(normals==null){result.Dispose();return null;}
                    var targetBaseNormals=generated[(int)Mesh.ArrayType.Normal].AsVector3Array();
                    var baseTangents=hasTangents?generated[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
                    if(sourceNormals.Length>0)
                    {
                        if(sourceNormals.Length!=oldVertices.Length||targetBaseNormals.Length!=vertices.Length||
                           hasTangents&&baseTangents.Length!=vertices.Length*4){result.Dispose();return null;}
                        for(int i=0;i<normals.Length;i++)
                        {
                            Vector3 oldTangent=oldTangents.Length==oldVertices.Length*4?Direction(oldTangents,map[i]):Vector3.Zero;
                            Vector3 newTangent=hasTangents?Direction(baseTangents,i):Vector3.Zero;
                            if(!TryFrame(oldNormals[map[i]],oldTangent,out var oldFrame)||
                               !TryFrame(targetBaseNormals[i],newTangent,out var newFrame))
                            {result.Dispose();return null;}
                            Vector3 mapped=newFrame*(oldFrame.Transposed()*sourceNormals[map[i]]);
                            if(!mapped.IsFinite()||mapped.IsZeroApprox()){result.Dispose();return null;}
                            normals[i]=mapped.Normalized();
                        }
                    }
                    rebuiltShape[(int)Mesh.ArrayType.Normal]=normals;
                    if(hasTangents)
                    {
                        if(baseTangents.Length!=normals.Length*4){result.Dispose();return null;}
                        var tangents=(float[])baseTangents.Clone();
                        for(int i=0;i<normals.Length;i++)
                        {
                            Vector3 tangent=Direction(baseTangents,i);
                            if(sourceTangents.Length>0)
                            {
                                if(sourceTangents.Length!=oldVertices.Length*4||oldNormals.Length!=oldVertices.Length||
                                   !TryFrame(oldNormals[map[i]],Direction(oldTangents,map[i]),out var oldFrame)||
                                   !TryFrame(targetBaseNormals[i],tangent,out var newFrame))
                                {result.Dispose();return null;}
                                tangent=newFrame*(oldFrame.Transposed()*Direction(sourceTangents,map[i]));
                                if(sourceTangents[map[i]*4+3]*oldTangents[map[i]*4+3]<0)tangents[i*4+3]=-tangents[i*4+3];
                            }
                            if(!relative)tangent-=normals[i]*tangent.Dot(normals[i]);
                            if(!tangent.IsFinite()){result.Dispose();return null;}
                            if(tangent.IsZeroApprox())tangent=normals[i].Cross(Mathf.Abs(normals[i].Y)<.9f?Vector3.Up:Vector3.Right);
                            tangent=tangent.Normalized();tangents[i*4]=tangent.X;tangents[i*4+1]=tangent.Y;tangents[i*4+2]=tangent.Z;
                        }
                        rebuiltShape[(int)Mesh.ArrayType.Tangent]=tangents;
                    }
                }
                rebuilt.Add(rebuiltShape);
            }
            ulong customBits=0;
            for(int channel=0;channel<4;channel++)customBits|=7UL<<((int)Mesh.ArrayFormat.FormatCustom0Shift+channel*3);
            ulong flags=((ulong)target.SurfaceGetFormat(surface)&~customBits)|((ulong)source.SurfaceGetFormat(donor)&customBits);
            result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,generated,rebuilt,flags:(Mesh.ArrayFormat)flags);
            if(result.GetSurfaceCount()!=surface+1){result.Dispose();return null;}
            result.SurfaceSetMaterial(surface,target.SurfaceGetMaterial(surface));
            result.SurfaceSetName(surface,source.SurfaceGetName(donor));
        }
        if(orderedCorners)result.SetMeta("kiwi_ordered_render_corners",true);
        return result;
    }

    private static Vector3 Direction(float[] values,int index)=>new(values[index*4],values[index*4+1],values[index*4+2]);
    private static bool TryFrame(Vector3 normal,Vector3 tangent,out Basis frame)
    {
        frame=Basis.Identity;if(!normal.IsFinite()||!tangent.IsFinite()||normal.IsZeroApprox())return false;
        normal=normal.Normalized();tangent-=normal*tangent.Dot(normal);
        if(tangent.IsZeroApprox())tangent=normal.Cross(Mathf.Abs(normal.Y)<.9f?Vector3.Up:Vector3.Right);
        if(!tangent.IsFinite()||tangent.IsZeroApprox())return false;
        tangent=tangent.Normalized();frame=new Basis(tangent,normal.Cross(tangent),normal);return true;
    }

    private static Variant ExpandCustom(Variant value,int vertexCount,int[] mapping)
    {
        if(vertexCount<=0)return default;
        if(value.VariantType==Variant.Type.PackedByteArray)
        {
            var source=value.AsByteArray();if(source.Length%vertexCount!=0)return default;
            int stride=source.Length/vertexCount;if(stride<1||stride>16)return default;
            var output=new byte[mapping.Length*stride];
            for(int i=0;i<mapping.Length;i++)Array.Copy(source,mapping[i]*stride,output,i*stride,stride);
            return output;
        }
        if(value.VariantType==Variant.Type.PackedFloat32Array)
        {
            var source=value.AsFloat32Array();if(source.Length%vertexCount!=0)return default;
            int stride=source.Length/vertexCount;if(stride<1||stride>4)return default;
            var output=new float[mapping.Length*stride];
            for(int i=0;i<mapping.Length;i++)Array.Copy(source,mapping[i]*stride,output,i*stride,stride);
            return output;
        }
        return default;
    }

    internal static Vector3[]? ShapeNormals(Vector3[] positions,Godot.Collections.Array arrays)
    {
        int[] indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil
            ?Array.Empty<int>():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        int count=indices.Length==0?positions.Length:indices.Length;
        if(count%3!=0)return null;
        var sumX=new double[positions.Length];var sumY=new double[positions.Length];var sumZ=new double[positions.Length];
        for(int offset=0;offset<count;offset+=3)
        {
            int a=indices.Length==0?offset:indices[offset],b=indices.Length==0?offset+1:indices[offset+1],c=indices.Length==0?offset+2:indices[offset+2];
            if((uint)a>=(uint)positions.Length||(uint)b>=(uint)positions.Length||(uint)c>=(uint)positions.Length)return null;
            // Float cross products can underflow on very small models and
            // overflow on large ones. Accumulate area normals in double so
            // authored scale does not decide whether a face contributes.
            double ux=(double)positions[b].X-positions[a].X,uy=(double)positions[b].Y-positions[a].Y,uz=(double)positions[b].Z-positions[a].Z;
            double vx=(double)positions[c].X-positions[a].X,vy=(double)positions[c].Y-positions[a].Y,vz=(double)positions[c].Z-positions[a].Z;
            // Godot mesh triangles use clockwise front-face winding.
            double x=uz*vy-uy*vz,y=ux*vz-uz*vx,z=uy*vx-ux*vy;
            if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z))return null;
            sumX[a]+=x;sumY[a]+=y;sumZ[a]+=z;
            sumX[b]+=x;sumY[b]+=y;sumZ[b]+=z;
            sumX[c]+=x;sumY[c]+=y;sumZ[c]+=z;
        }
        var baseNormals=arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        if(baseNormals.Length!=positions.Length)return null;
        var normals=new Vector3[positions.Length];
        for(int i=0;i<normals.Length;i++)
        {
            // Degenerate or unused vertices keep the generated base normal.
            double scale=Math.Max(Math.Abs(sumX[i]),Math.Max(Math.Abs(sumY[i]),Math.Abs(sumZ[i])));
            if(!double.IsFinite(scale))return null;
            if(scale==0)normals[i]=baseNormals[i];
            else
            {
                double x=sumX[i]/scale,y=sumY[i]/scale,z=sumZ[i]/scale;
                double length=Math.Sqrt(x*x+y*y+z*z);
                normals[i]=new Vector3((float)(x/length),(float)(y/length),(float)(z/length));
            }
            if(!normals[i].IsFinite()||normals[i].IsZeroApprox())return null;
        }
        return normals;
    }

    internal static bool TryMap(ArrayMesh source,int surface,Vector3[] target,
        IReadOnlyDictionary<Vector3,Vector3> generatedOrigins,out int[] mapping,Vector2[]? targetUv=null,Vector3[]? targetNormals=null,
        int[]? targetSourceIndices=null,KiwiRigBinding? binding=null)
    {
        mapping=Array.Empty<int>();
        if(surface<0||surface>=source.GetSurfaceCount()||source.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles)return false;
        using var arrays=source.SurfaceGetArrays(surface);
        if(arrays.Count!=(int)Mesh.ArrayType.Max||arrays[(int)Mesh.ArrayType.Vertex].VariantType!=Variant.Type.PackedVector3Array)return false;
        Vector3[] vertices=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var baseNormals=arrays[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array
            ?arrays[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
        var baseTangents=arrays[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array
            ?arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
        if(baseNormals.Length!=0&&baseNormals.Length!=vertices.Length||baseTangents.Length!=0&&baseTangents.Length!=vertices.Length*4||
           targetNormals!=null&&targetNormals.Length!=target.Length||
           targetSourceIndices!=null&&targetSourceIndices.Length!=target.Length)return false;
        if(targetNormals!=null)foreach(var normal in targetNormals)if(!normal.IsFinite())return false;
        var uvValue=arrays[(int)Mesh.ArrayType.TexUV];
        if(uvValue.VariantType is not (Variant.Type.Nil or Variant.Type.PackedVector2Array))return false;
        Vector2[] uv=uvValue.VariantType==Variant.Type.Nil?Array.Empty<Vector2>():uvValue.AsVector2Array();
        if(uv.Length!=0&&uv.Length!=vertices.Length||targetUv!=null&&targetUv.Length!=target.Length)return false;
        foreach(var value in uv)if(!value.IsFinite())return false;
        if(targetUv!=null)foreach(var value in targetUv)if(!value.IsFinite())return false;
        var uv2Value=arrays[(int)Mesh.ArrayType.TexUV2];
        if(uv2Value.VariantType is not (Variant.Type.Nil or Variant.Type.PackedVector2Array))return false;
        Vector2[] uv2=uv2Value.VariantType==Variant.Type.Nil?Array.Empty<Vector2>():uv2Value.AsVector2Array();
        if(uv2.Length!=0&&uv2.Length!=vertices.Length)return false;
        foreach(var value in uv2)if(!value.IsFinite())return false;
        var customBytes=new byte[4][];var customFloats=new float[4][];var customStride=new int[4];
        for(int channel=0;channel<4;channel++)
        {
            var value=arrays[(int)Mesh.ArrayType.Custom0+channel];
            if(value.VariantType==Variant.Type.Nil)continue;
            if(vertices.Length==0)return false;
            int length;
            if(value.VariantType==Variant.Type.PackedByteArray){customBytes[channel]=value.AsByteArray();length=customBytes[channel].Length;}
            else if(value.VariantType==Variant.Type.PackedFloat32Array){customFloats[channel]=value.AsFloat32Array();length=customFloats[channel].Length;}
            else return false;
            if(length%vertices.Length!=0)return false;
            customStride[channel]=length/vertices.Length;
            if(customStride[channel]<1||customStride[channel]>(customBytes[channel]!=null?16:4))return false;
            if(customFloats[channel]!=null)foreach(float number in customFloats[channel])if(!float.IsFinite(number))return false;
        }
        int[] indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil?Array.Empty<int>():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        var used=new bool[vertices.Length];
        if(indices.Length==0)Array.Fill(used,true);
        else foreach(int index in indices){if((uint)index>=(uint)vertices.Length)return false;used[index]=true;}
        var shapes=source.SurfaceGetBlendShapeArrays(surface);
        if(shapes.Count!=source.GetBlendShapeCount())return false;
        var deltas=new Vector3[shapes.Count][];
        var shapeNormals=new Vector3[shapes.Count][];
        var shapeTangents=new float[shapes.Count][];
        for(int shape=0;shape<shapes.Count;shape++)
        {
            var data=shapes[shape];
            if(data.Count!=(int)Mesh.ArrayType.Max)return false;
            var normal=data[(int)Mesh.ArrayType.Normal];var tangent=data[(int)Mesh.ArrayType.Tangent];
            if(normal.VariantType is not (Variant.Type.Nil or Variant.Type.PackedVector3Array)||
               tangent.VariantType is not (Variant.Type.Nil or Variant.Type.PackedFloat32Array))return false;
            shapeNormals[shape]=normal.VariantType==Variant.Type.Nil?Array.Empty<Vector3>():normal.AsVector3Array();
            shapeTangents[shape]=tangent.VariantType==Variant.Type.Nil?Array.Empty<float>():tangent.AsFloat32Array();
            if(shapeNormals[shape].Length!=0&&shapeNormals[shape].Length!=vertices.Length||
               shapeTangents[shape].Length!=0&&shapeTangents[shape].Length!=vertices.Length*4)return false;
            foreach(var value in shapeNormals[shape])if(!value.IsFinite())return false;
            foreach(float value in shapeTangents[shape])if(!float.IsFinite(value))return false;
            var raw=data[(int)Mesh.ArrayType.Vertex];
            // An omitted vertex channel means zero displacement for every
            // vertex. Keep it sparse rather than allocating one full vector
            // array per missing shape on large multi-surface models.
            if(raw.VariantType==Variant.Type.Nil){deltas[shape]=Array.Empty<Vector3>();continue;}
            if(raw.VariantType!=Variant.Type.PackedVector3Array)return false;
            var values=raw.AsVector3Array();if(values.Length!=vertices.Length)return false;
            for(int i=0;i<values.Length;i++)
            {
                if(!values[i].IsFinite()||!vertices[i].IsFinite())return false;
                if(source.BlendShapeMode!=Mesh.BlendShapeMode.Relative)values[i]-=vertices[i];
                if(!values[i].IsFinite())return false;
            }
            deltas[shape]=values;
        }
        var weightComparison=binding==null?null:new CornerComparison(arrays,shapes,vertices.Length,binding,surface);
        bool Compatible(int prior,int current)
        {
            if(weightComparison!=null&&!weightComparison.Same(prior,current))return false;
            if(baseNormals.Length>0&&baseNormals[prior]!=baseNormals[current])return false;
            if(baseTangents.Length>0)for(int axis=0;axis<4;axis++)if(baseTangents[prior*4+axis]!=baseTangents[current*4+axis])return false;
            if(uv2.Length>0&&uv2[prior]!=uv2[current])return false;
            for(int channel=0;channel<4;channel++)
                for(int component=0;component<customStride[channel];component++)
                {
                    int a=prior*customStride[channel]+component,b=current*customStride[channel]+component;
                    if(customBytes[channel]!=null?customBytes[channel][a]!=customBytes[channel][b]:customFloats[channel][a]!=customFloats[channel][b])return false;
                }
            for(int shape=0;shape<deltas.Length;shape++)
            {
                if((deltas[shape].Length>0&&deltas[shape][prior]!=deltas[shape][current])||
                   (shapeNormals[shape].Length>0&&shapeNormals[shape][prior]!=shapeNormals[shape][current]))return false;
                if(shapeTangents[shape].Length>0)
                    for(int axis=0;axis<4;axis++)
                        if(shapeTangents[shape][prior*4+axis]!=shapeTangents[shape][current*4+axis])return false;
            }
            return true;
        }
        if(targetSourceIndices!=null)
        {
            var exact=new int[target.Length];
            for(int i=0;i<target.Length;i++)
            {
                if(!target[i].IsFinite())return false;
                Vector3 origin=generatedOrigins.TryGetValue(target[i],out var original)?original:target[i];
                int index=targetSourceIndices[i];
                if(!origin.IsFinite()||(uint)index>=(uint)vertices.Length||!used[index]||vertices[index]!=origin||
                   targetUv!=null&&uv.Length>0&&uv[index]!=targetUv[i]||
                   targetNormals!=null&&baseNormals.Length>0&&!baseNormals[index].IsEqualApprox(targetNormals[i]))return false;
                exact[i]=index;
            }
            mapping=exact;
            return true;
        }
        var byPosition=new Dictionary<Vector3,int>();
        var byCorner=new Dictionary<(Vector3,Vector2),int>();
        Dictionary<(Vector3,Vector2,Vector3),int>? byNormalCorner=targetNormals!=null?new():null;
        for(int i=0;i<vertices.Length;i++)
        {
            if(!used[i])continue;
            Vector3 point=vertices[i];if(!point.IsFinite())return false;
            if(!byPosition.TryGetValue(point,out int prior))byPosition[point]=i;
            else if(prior>=0&&!Compatible(prior,i))byPosition[point]=-1;
            if(uv.Length>0)
            {
                var key=(point,uv[i]);
                if(!byCorner.TryGetValue(key,out prior))byCorner[key]=i;
                else if(prior>=0&&!Compatible(prior,i))byCorner[key]=-1;
                if(baseNormals.Length>0&&byNormalCorner!=null)
                {
                    var normalKey=(point,uv[i],baseNormals[i]);
                    if(!byNormalCorner.TryGetValue(normalKey,out prior))byNormalCorner[normalKey]=i;
                    else if(prior>=0&&!Compatible(prior,i))byNormalCorner[normalKey]=-1;
                }
            }
        }
        var result=new int[target.Length];
        for(int i=0;i<target.Length;i++)
        {
            if(!target[i].IsFinite())return false;
            Vector3 origin=generatedOrigins.TryGetValue(target[i],out var original)?original:target[i];
            if(!origin.IsFinite())return false;
            int vertex=-1;
            if(targetUv!=null&&targetNormals!=null&&uv.Length>0&&baseNormals.Length>0&&byNormalCorner!=null&&
               byNormalCorner.TryGetValue((origin,targetUv[i],targetNormals[i]),out int normalCorner))vertex=normalCorner;
            else if(targetUv!=null&&uv.Length>0&&byCorner.TryGetValue((origin,targetUv[i]),out int corner))vertex=corner;
            else if(byPosition.TryGetValue(origin,out int position))vertex=position;
            if(vertex<0)return false;
            result[i]=vertex;
        }
        mapping=result;return true;
    }
}
