using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray = Godot.Collections.Array;

/// <summary>
/// Rebuilds imported triangle surfaces with explicit corner normals while
/// retaining the original vertex attributes and blend-shape targets.
/// </summary>
public partial class ModelImportedShading : RefCounted
{
    private sealed class Face
    {
        public int[] Source = Array.Empty<int>();
        public int[] Topology = Array.Empty<int>();
        public Vector3[] Points = Array.Empty<Vector3>();
        public Vector2[] Uv = Array.Empty<Vector2>();
        public Vector3[] AuthoredNormals = Array.Empty<Vector3>();
    }

    private static Variant Expand(Variant value, int[] sourceIndices, int sourceVertexCount)
    {
        if (value.VariantType == Variant.Type.Nil) return default;
        int length, stride;
        switch (value.VariantType)
        {
            case Variant.Type.PackedByteArray: length = value.AsByteArray().Length; break;
            case Variant.Type.PackedInt32Array: length = value.AsInt32Array().Length; break;
            case Variant.Type.PackedInt64Array: length = value.AsInt64Array().Length; break;
            case Variant.Type.PackedFloat32Array: length = value.AsFloat32Array().Length; break;
            case Variant.Type.PackedFloat64Array: length = value.AsFloat64Array().Length; break;
            case Variant.Type.PackedVector2Array: length = value.AsVector2Array().Length; break;
            case Variant.Type.PackedVector3Array: length = value.AsVector3Array().Length; break;
            case Variant.Type.PackedVector4Array: length = value.AsVector4Array().Length; break;
            case Variant.Type.PackedColorArray: length = value.AsColorArray().Length; break;
            default: return default;
        }
        if (sourceVertexCount <= 0 || length % sourceVertexCount != 0) return default;
        stride = length / sourceVertexCount;
        switch (value.VariantType)
        {
            case Variant.Type.PackedByteArray: { var a=value.AsByteArray();var o=new byte[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedInt32Array: { var a=value.AsInt32Array();var o=new int[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedInt64Array: { var a=value.AsInt64Array();var o=new long[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedFloat32Array: { var a=value.AsFloat32Array();var o=new float[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedFloat64Array: { var a=value.AsFloat64Array();var o=new double[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedVector2Array: { var a=value.AsVector2Array();var o=new Vector2[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedVector3Array: { var a=value.AsVector3Array();var o=new Vector3[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedVector4Array: { var a=value.AsVector4Array();var o=new Vector4[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            case Variant.Type.PackedColorArray: { var a=value.AsColorArray();var o=new Color[sourceIndices.Length*stride];for(int i=0;i<sourceIndices.Length;i++)Array.Copy(a,sourceIndices[i]*stride,o,i*stride,stride);return o; }
            default: return default;
        }
    }

    private static Vector3[] Normals(Face[] faces, bool smooth, HashSet<(int,int)> hardEdges)
    {
        var output = new Vector3[faces.Length * 3];
        var parent = Enumerable.Range(0, output.Length).ToArray();
        int Root(int index) { while(parent[index]!=index){parent[index]=parent[parent[index]];index=parent[index];}return index; }
        void Join(int a,int b){a=Root(a);b=Root(b);if(a!=b)parent[b]=a;}
        var edgeFaces = new Dictionary<(int,int),List<int>>();
        for(int face=0;face<faces.Length;face++)for(int corner=0;corner<3;corner++)
        {
            int a=faces[face].Topology[corner],b=faces[face].Topology[(corner+1)%3];var key=(Math.Min(a,b),Math.Max(a,b));
            if(!edgeFaces.TryGetValue(key,out var adjacent))edgeFaces[key]=adjacent=new List<int>();adjacent.Add(face);
        }
        if(smooth)foreach(var edge in edgeFaces)
        {
            if(hardEdges.Contains(edge.Key)||edge.Value.Count<2)continue;
            for(int i=1;i<edge.Value.Count;i++)foreach(int vertex in new[]{edge.Key.Item1,edge.Key.Item2})
            {
                int first=edge.Value[0],second=edge.Value[i];int a=Array.IndexOf(faces[first].Topology,vertex),b=Array.IndexOf(faces[second].Topology,vertex);
                if(a>=0&&b>=0)Join(first*3+a,second*3+b);
            }
        }
        var accum=new Vector3[output.Length];
        // Godot uses clockwise front faces. Reuse the editable geometry
        // normal routine so rebuilding an imported surface never reverses
        // its shading relative to the ordinary mesh renderer. Normalize
        // corner directions in double precision to avoid scale-dependent
        // smoothing on very small or very large imported meshes.
        static Vector3 Direction(Vector3 from,Vector3 to)
        {
            double x=(double)to.X-from.X,y=(double)to.Y-from.Y,z=(double)to.Z-from.Z;
            double length=Math.Sqrt(x*x+y*y+z*z);
            return length>0&&double.IsFinite(length)
                ?new Vector3((float)(x/length),(float)(y/length),(float)(z/length)):Vector3.Zero;
        }
        for(int face=0;face<faces.Length;face++)
        {
            var p=faces[face].Points;Vector3 normal=ModelMeshOperations.PolygonNormal(p);
            for(int corner=0;corner<3;corner++)
            {
                Vector3 center=p[corner],left=Direction(center,p[(corner+2)%3]),right=Direction(center,p[(corner+1)%3]);
                if(left.IsZeroApprox()||right.IsZeroApprox())continue;
                float angle=Mathf.Acos(Mathf.Clamp(left.Dot(right),-1,1));accum[Root(face*3+corner)]+=normal*angle;
            }
        }
        for(int i=0;i<output.Length;i++)output[i]=accum[Root(i)].Normalized();
        return output;
    }

    private static float[] Tangents(Face[] faces, Vector3[] normals)
    {
        var output=new float[faces.Length*12];
        for(int face=0;face<faces.Length;face++)
        {
            var current=faces[face];if(current.Points.Length!=3||current.Uv.Length!=3)return Array.Empty<float>();
            Vector3 edgeA=current.Points[1]-current.Points[0],edgeB=current.Points[2]-current.Points[0];
            Vector2 uvA=current.Uv[1]-current.Uv[0],uvB=current.Uv[2]-current.Uv[0];
            float determinant=uvA.X*uvB.Y-uvB.X*uvA.Y;
            Vector3 tangent=Vector3.Zero,bitangent=Vector3.Zero;
            if(float.IsFinite(determinant)&&Mathf.Abs(determinant)>1e-12f)
            {
                float inverse=1/determinant;
                tangent=(edgeA*uvB.Y-edgeB*uvA.Y)*inverse;
                bitangent=(edgeB*uvA.X-edgeA*uvB.X)*inverse;
            }
            for(int corner=0;corner<3;corner++)
            {
                int index=face*3+corner;if((uint)index>=(uint)normals.Length)return Array.Empty<float>();
                Vector3 normal=normals[index].Normalized();Vector3 projected=tangent-normal*tangent.Dot(normal);
                if(!projected.IsFinite()||projected.IsZeroApprox())
                    projected=normal.Cross(Mathf.Abs(normal.Y)<.9f?Vector3.Up:Vector3.Right);
                projected=projected.Normalized();
                float handedness=bitangent.IsFinite()&&!bitangent.IsZeroApprox()&&normal.Cross(projected).Dot(bitangent)<0?-1:1;
                int offset=index*4;output[offset]=projected.X;output[offset+1]=projected.Y;output[offset+2]=projected.Z;output[offset+3]=handedness;
            }
        }
        return output;
    }

    public ArrayMesh? rebuild(ArrayMesh source, KiwiModelMesh topology, bool smooth, bool useTopologyUv = false,
        KiwiModelMesh? sourceTopology = null, bool allowRemovedFaces = false, bool preserveCornerNormals = false)
        => Rebuild(source, topology, smooth, useTopologyUv, sourceTopology, allowRemovedFaces, preserveCornerNormals, null);

    internal ArrayMesh? RebuildWithCornerMap(ArrayMesh source, KiwiModelMesh topology, bool smooth,
        bool useTopologyUv, KiwiModelMesh? sourceTopology, bool preserveCornerNormals, List<int[]> cornerMap, bool allowRemovedFaces=false)
        => Rebuild(source, topology, smooth, useTopologyUv, sourceTopology, allowRemovedFaces, preserveCornerNormals, cornerMap);

    private ArrayMesh? Rebuild(ArrayMesh source, KiwiModelMesh topology, bool smooth, bool useTopologyUv,
        KiwiModelMesh? sourceTopology, bool allowRemovedFaces, bool preserveCornerNormals, List<int[]>? cornerMap)
    {
        if(source==null||topology==null)return null;
        int[]? sourceSlots=null;
        if(source.HasMeta("kiwi_modifier_source_surfaces"))
        {
            var mapping=source.GetMeta("kiwi_modifier_source_surfaces");
            if(mapping.VariantType!=Variant.Type.PackedInt32Array)return null;
            sourceSlots=mapping.AsInt32Array();
            if(sourceSlots.Length!=source.GetSurfaceCount())return null;
        }
        var hard=new HashSet<(int,int)>();for(int i=0;i+1<topology.hard_edges.Length;i+=2)hard.Add((Math.Min(topology.hard_edges[i],topology.hard_edges[i+1]),Math.Max(topology.hard_edges[i],topology.hard_edges[i+1])));
        // For vertex-only edits, sourceTopology supplies the unchanged source
        // positions while topology contains the edited positions. The face
        // indices must still match exactly; this keeps blend-shape transfer
        // limited to edits that cannot invent or remove correspondence.
        var sourcePositions=sourceTopology?.vertices??topology.vertices;
        var positionIds=new Dictionary<Vector3,int>();
        bool repeatedPositions=false;
        for(int i=0;i<sourcePositions.Length;i++)
        {
            if(!sourcePositions[i].IsFinite())return null;
            if(!positionIds.TryAdd(sourcePositions[i],i))repeatedPositions=true;
        }
        // A position-only mapping cannot distinguish edits that move or
        // delete coincident topology vertices independently. For shading and
        // UV edits the positions are unchanged, so distinct triangles can be
        // matched by their canonical position triplets instead.
        bool unchangedPositions=sourceTopology!=null&&!allowRemovedFaces&&
            sourcePositions.AsSpan().SequenceEqual(topology.vertices);
        if(repeatedPositions&&sourceTopology!=null&&!unchangedPositions)return null;
        var canonical=Enumerable.Range(0,sourcePositions.Length).Select(index=>positionIds[sourcePositions[index]]).ToArray();
        var targetToSource=Enumerable.Range(0,topology.vertices.Length).ToArray();
        var sourceToTarget=Enumerable.Range(0,sourcePositions.Length).ToArray();
        if(sourceTopology!=null&&allowRemovedFaces)
        {
            Array.Fill(sourceToTarget,-1);
            for(int index=0;index<topology.vertices.Length;index++)
            {
                if(!positionIds.TryGetValue(topology.vertices[index],out int old)||sourceToTarget[old]>=0)return null;
                targetToSource[index]=old;sourceToTarget[old]=index;
            }
        }
        else if(sourceTopology!=null)
        {
            if(sourceTopology.faces.Count!=topology.faces.Count||sourcePositions.Length!=topology.vertices.Length)return null;
            for(int face=0;face<sourceTopology.faces.Count;face++)
                if(!sourceTopology.faces[face].AsSpan().SequenceEqual(topology.faces[face]))return null;
        }
        // Imported shading rebuilds preserve the imported vertex attributes, so
        // they are only valid when each source triangle still has an exact
        // triangle in the edited topology. Keep the topology's corner order:
        // operations such as Flip normals intentionally reverse it.
        static (int A,int B,int C) TriangleKey(int a,int b,int c)
        {
            if(a>b)(a,b)=(b,a);
            if(b>c)(b,c)=(c,b);
            if(a>b)(a,b)=(b,a);
            return (a,b,c);
        }
        var topologyTriangles=new Dictionary<(int Surface,int A,int B,int C),List<(int[] Face,Vector2[] Uv,Vector2[] MatchUv,Vector3[] Normals)>>();
        var ambiguousTriangles=new HashSet<(int Surface,int A,int B,int C)>();
        var topologySnapshot=new ModelMeshOperations.Snapshot(topology);
        for(int faceIndex=0;faceIndex<topology.faces.Count;faceIndex++)
        {
            var face=topology.faces[faceIndex];
            if(face.Length<3||face.Any(index=>(uint)index>=(uint)topology.vertices.Length)||faceIndex>=topology.materials.Length)return null;
            var faceUv=(uint)faceIndex<(uint)topology.uv.Count?topology.uv[faceIndex]:Array.Empty<Vector2>();
            var matchUv=useTopologyUv&&unchangedPositions&&sourceTopology!=null&&faceIndex<sourceTopology.uv.Count
                ?sourceTopology.uv[faceIndex]:faceUv;
            var authored=(uint)faceIndex<(uint)topology.corner_normals.Count?topology.corner_normals[faceIndex]:Array.Empty<Vector3>();
            if(faceUv.Length!=face.Length||matchUv.Length!=face.Length||Array.Exists(faceUv,coordinate=>!coordinate.IsFinite())||
                Array.Exists(matchUv,coordinate=>!coordinate.IsFinite()))return null;
            var triangles=topologySnapshot.Triangles(faceIndex);
            if(triangles.Length!=(face.Length-2)*3)return null;
            for(int corner=0;corner<triangles.Length;corner+=3)
            {
                int a=triangles[corner],b=triangles[corner+1],c=triangles[corner+2];
                if((uint)a>=(uint)face.Length||(uint)b>=(uint)face.Length||(uint)c>=(uint)face.Length)return null;
                int[] triangle={face[a],face[b],face[c]};var tuple=TriangleKey(canonical[targetToSource[triangle[0]]],canonical[targetToSource[triangle[1]]],canonical[targetToSource[triangle[2]]]);
                var key=(topology.materials[faceIndex],tuple.A,tuple.B,tuple.C);
                if(!topologyTriangles.TryGetValue(key,out var matches))topologyTriangles[key]=matches=new List<(int[] Face,Vector2[] Uv,Vector2[] MatchUv,Vector3[] Normals)>();
                // Matching many identical triangles is quadratic; bound it so
                // malformed or adversarial imports cannot stall the editor.
                if(matches.Count>=256)return null;
                if(matches.Count>0)ambiguousTriangles.Add(key);
                matches.Add((triangle,new[]{faceUv[a],faceUv[b],faceUv[c]},new[]{matchUv[a],matchUv[b],matchUv[c]},
                    authored.Length==face.Length?new[]{authored[a],authored[b],authored[c]}:Array.Empty<Vector3>()));
            }
        }
        var result=new ArrayMesh{BlendShapeMode=source.BlendShapeMode};for(int shape=0;shape<source.GetBlendShapeCount();shape++)result.AddBlendShape(source.GetBlendShapeName(shape));
        var rawSurfaces=source.Get("_surfaces");
        var serializedSurfaces=rawSurfaces.VariantType==Variant.Type.Array?rawSurfaces.AsGodotArray():null;
        var retainedSurfaces=allowRemovedFaces?topology.materials.ToHashSet():null;
        var outputSlots=new List<int>();
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            int materialSlot=sourceSlots==null?surface:sourceSlots[surface];
            if(allowRemovedFaces&&source.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles)return null;
            if(retainedSurfaces!=null&&!retainedSurfaces.Contains(materialSlot))continue;
            var surfaceShapes=source.SurfaceGetBlendShapeArrays(surface);
            if(surfaceShapes.Count!=source.GetBlendShapeCount())return null;
            if(source.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles)
            {
                if(allowRemovedFaces)return null;
                var preserved=source.SurfaceGetArrays(surface).Duplicate(true);
                var originalShapes=new Godot.Collections.Array<GArray>();
                if(sourceTopology!=null)
                {
                    // Point and line surfaces do not need triangle rebuilding,
                    // but they must follow the same edited vertices and shape
                    // offsets as the rest of the imported mesh.
                    var oldPoints=preserved[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var newPoints=new Vector3[oldPoints.Length];
                    for(int index=0;index<oldPoints.Length;index++)
                    {
                        if(!positionIds.TryGetValue(oldPoints[index],out int old)||
                           (uint)old>=(uint)sourceToTarget.Length||(uint)sourceToTarget[old]>=(uint)topology.vertices.Length)return null;
                        newPoints[index]=topology.vertices[sourceToTarget[old]];
                    }
                    preserved[(int)Mesh.ArrayType.Vertex]=newPoints;
                    foreach(var original in surfaceShapes)
                    {
                        var shape=original.Duplicate(true);var raw=shape[(int)Mesh.ArrayType.Vertex];
                        if(raw.VariantType==Variant.Type.PackedVector3Array)
                        {
                            var points=raw.AsVector3Array();if(points.Length!=oldPoints.Length)return null;
                            if(source.BlendShapeMode!=Mesh.BlendShapeMode.Relative)
                                for(int index=0;index<points.Length;index++)points[index]+=newPoints[index]-oldPoints[index];
                            shape[(int)Mesh.ArrayType.Vertex]=points;
                        }
                        originalShapes.Add(shape);
                    }
                }
                else foreach(var shape in surfaceShapes)originalShapes.Add(shape);
                using var preservedLods=RigBindingGeometry.SurfaceLods(source,serializedSurfaces,surface,preserved[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length);
                result.AddSurfaceFromArrays(source.SurfaceGetPrimitiveType(surface),preserved,originalShapes,preservedLods,source.SurfaceGetFormat(surface));result.SurfaceSetMaterial(result.GetSurfaceCount()-1,source.SurfaceGetMaterial(surface));result.SurfaceSetName(result.GetSurfaceCount()-1,source.SurfaceGetName(surface));outputSlots.Add(materialSlot);
                cornerMap?.Add(Enumerable.Range(0,preserved[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length).ToArray());continue;
            }
            var arrays=source.SurfaceGetArrays(surface).Duplicate(true);var vertices=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var sourceBaseNormals=arrays[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array
                ?arrays[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
            var sourceBaseTangents=arrays[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array
                ?arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
            var sourceUv=arrays[(int)Mesh.ArrayType.TexUV].VariantType==Variant.Type.PackedVector2Array
                ?arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array():Array.Empty<Vector2>();
            if(vertices.Length==0)
            {
                var preservedShapes=new Godot.Collections.Array<GArray>();foreach(var shape in surfaceShapes)preservedShapes.Add(shape);
                result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,preservedShapes,flags:source.SurfaceGetFormat(surface));
                result.SurfaceSetMaterial(result.GetSurfaceCount()-1,source.SurfaceGetMaterial(surface));result.SurfaceSetName(result.GetSurfaceCount()-1,source.SurfaceGetName(surface));outputSlots.Add(materialSlot);cornerMap?.Add(Array.Empty<int>());continue;
            }
            int[] indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil?Enumerable.Range(0,vertices.Length).ToArray():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();int triangleCount=indices.Length/3;
            if(indices.Length%3!=0)return null;
            var sourceVertexTopology=new int[vertices.Length];Array.Fill(sourceVertexTopology,-1);
            for(int index=0;index<vertices.Length;index++)if(positionIds.TryGetValue(vertices[index],out int sourceVertexTopologyIndex))sourceVertexTopology[index]=sourceVertexTopologyIndex;
            if(triangleCount==0)
            {
                var preservedShapes=new Godot.Collections.Array<GArray>();foreach(var shape in source.SurfaceGetBlendShapeArrays(surface))preservedShapes.Add(shape);
                result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,preservedShapes,flags:source.SurfaceGetFormat(surface));
                result.SurfaceSetMaterial(result.GetSurfaceCount()-1,source.SurfaceGetMaterial(surface));result.SurfaceSetName(result.GetSurfaceCount()-1,source.SurfaceGetName(surface));outputSlots.Add(materialSlot);cornerMap?.Add(Enumerable.Range(0,vertices.Length).ToArray());continue;
            }
            var faceList=new List<Face>();var expandedList=new List<int>();
            int winding=0;bool mixedWinding=false;
            var windingByTriangle=new Dictionary<(int A,int B,int C),int>();
            var sourceTriangleKeys=allowRemovedFaces?new HashSet<(int A,int B,int C)>():null;
            for(int face=0;face<triangleCount;face++)
            {
                int firstIndex=indices[face*3],secondIndex=indices[face*3+1],thirdIndex=indices[face*3+2];
                // Material-split LODs can contain non-rendering base index
                // padding; it has no corresponding editable topology face.
                if(firstIndex==secondIndex||secondIndex==thirdIndex||firstIndex==thirdIndex)continue;
                var src=new int[3];var topo=new int[3];var points=new Vector3[3];var uv=new Vector2[3];var sourceTopo=new int[3];
                for(int corner=0;corner<3;corner++){int index=indices[face*3+corner];if((uint)index>=(uint)vertices.Length)return null;var point=vertices[index];if(!positionIds.TryGetValue(point,out sourceTopo[corner]))return null;}
                var triangleKey=TriangleKey(sourceTopo[0],sourceTopo[1],sourceTopo[2]);
                // Coincident triangles in one surface can carry different
                // UVs or shape deltas. Once one is deleted, position alone
                // cannot identify which source attributes belong to the
                // survivor, so reject rather than guess.
                if(sourceTriangleKeys!=null&&!sourceTriangleKeys.Add(triangleKey))return null;
                var key=(materialSlot,triangleKey.A,triangleKey.B,triangleKey.C);
                if(!topologyTriangles.TryGetValue(key,out var matches)||matches.Count==0)
                {if(allowRemovedFaces)continue;return null;}
                int selected=0;
                if(ambiguousTriangles.Contains(key))
                {
                    // A matching UV at every geometric corner can identify
                    // overlapping source triangles even if the editable
                    // faces have been reordered. When UVs are being changed,
                    // match against the retained source topology's old UVs.
                    if((useTopologyUv&&!unchangedPositions)||sourceUv.Length!=vertices.Length)return null;
                    selected=-1;
                    for(int candidate=0;candidate<matches.Count;candidate++)
                    {
                        var possibility=matches[candidate];bool compatible=true;
                        for(int corner=0;corner<3&&compatible;corner++)
                        {
                            int sourceCorner=Array.IndexOf(sourceTopo,canonical[targetToSource[possibility.Face[corner]]]);
                            if(sourceCorner<0||!sourceUv[indices[face*3+sourceCorner]].IsEqualApprox(possibility.MatchUv[corner]))compatible=false;
                        }
                        if(!compatible)continue;
                        if(selected>=0)return null;
                        selected=candidate;
                    }
                    if(selected<0)return null;
                }
                var mapped=matches[selected];matches.RemoveAt(selected);int[] editedFace=mapped.Face;Vector2[] editedUv=mapped.Uv;var used=new bool[3];var sourceCorners=new int[3];
                for(int corner=0;corner<3;corner++)
                {
                    int editedVertex=editedFace[corner],sourceCorner=-1;
                    for(int candidate=0;candidate<3;candidate++)
                        if(!used[candidate]&&sourceTopo[candidate]==canonical[targetToSource[editedVertex]]){sourceCorner=candidate;break;}
                    if(sourceCorner<0)return null;
                    used[sourceCorner]=true;sourceCorners[corner]=sourceCorner;topo[corner]=editedVertex;src[corner]=indices[face*3+sourceCorner];
                    points[corner]=topology.vertices[editedVertex];expandedList.Add(src[corner]);
                    uv[corner]=!useTopologyUv&&sourceUv.Length==vertices.Length?sourceUv[src[corner]]:editedUv[corner];
                }
                int inversions=0;for(int a=0;a<3;a++)for(int b=a+1;b<3;b++)if(sourceCorners[a]>sourceCorners[b])inversions++;
                int faceWinding=(inversions&1)==0?1:-1;
                if(winding==0)winding=faceWinding;else if(winding!=faceWinding)mixedWinding=true;
                if(windingByTriangle.TryGetValue(triangleKey,out int previousWinding)&&previousWinding!=faceWinding)
                    windingByTriangle[triangleKey]=0;
                else if(!windingByTriangle.ContainsKey(triangleKey))windingByTriangle[triangleKey]=faceWinding;
                faceList.Add(new Face{Source=src,Topology=topo,Points=points,Uv=uv,AuthoredNormals=mapped.Normals});
            }
            // Every retained surface must still contain a matching triangle.
            if(faceList.Count==0)return null;
            var faces=faceList.ToArray();var expanded=expandedList.ToArray();
            int[] outputSource=expanded;
            using var lods=RigBindingGeometry.SurfaceLods(source,serializedSurfaces,surface,vertices.Length);
            int longestLod=0;
            if(lods.Count>0)
            {
                // A rebuilt surface has one render vertex per triangle
                // corner. Keep each LOD's topology by mapping every original
                // vertex to a surviving corner carrying its attributes.
                var representatives=new int[vertices.Length];Array.Fill(representatives,-1);
                for(int index=0;index<outputSource.Length;index++)
                    if(representatives[outputSource[index]]<0)representatives[outputSource[index]]=index;
                Dictionary<Vector3,List<int>>? byPosition=null;
                ModelExtrudedShapeOrigins.CornerComparison? comparison=null;
                int Representative(int vertex)
                {
                    if(representatives[vertex]>=0)return representatives[vertex];
                    // Some importers duplicate a vertex exclusively for an
                    // LOD. Reuse a surviving corner only when every vertex
                    // channel and every shape target agrees exactly; position
                    // alone would cross UV, normal, color, or shape seams.
                    if(byPosition==null)
                    {
                        byPosition=new Dictionary<Vector3,List<int>>();
                        for(int candidate=0;candidate<vertices.Length;candidate++)
                        {
                            if(representatives[candidate]<0)continue;
                            if(!byPosition.TryGetValue(vertices[candidate],out var candidates))
                                byPosition[vertices[candidate]]=candidates=new List<int>();
                            candidates.Add(candidate);
                        }
                    }
                    if(!byPosition.TryGetValue(vertices[vertex],out var matching))return -1;
                    comparison??=new ModelExtrudedShapeOrigins.CornerComparison(arrays,surfaceShapes,vertices.Length,null,surface);
                    foreach(int candidate in matching)
                        if(comparison.Same(vertex,candidate))return representatives[vertex]=representatives[candidate];
                    return -1;
                }
                foreach(Variant distance in lods.Keys)
                {
                    var indicesForLod=lods[distance].AsInt32Array();
                    longestLod=Math.Max(longestLod,indicesForLod.Length);
                    for(int triangle=0;triangle<indicesForLod.Length;triangle+=3)
                    {
                        int triangleWinding=winding;
                        bool degenerate=indicesForLod[triangle]==indicesForLod[triangle+1]||
                            indicesForLod[triangle+1]==indicesForLod[triangle+2]||indicesForLod[triangle]==indicesForLod[triangle+2];
                        if(mixedWinding&&!degenerate)
                        {
                            int a=indicesForLod[triangle],b=indicesForLod[triangle+1],c=indicesForLod[triangle+2];
                            if((uint)a>=(uint)sourceVertexTopology.Length||(uint)b>=(uint)sourceVertexTopology.Length||
                               (uint)c>=(uint)sourceVertexTopology.Length||sourceVertexTopology[a]<0||
                               sourceVertexTopology[b]<0||sourceVertexTopology[c]<0||
                               !windingByTriangle.TryGetValue(TriangleKey(sourceVertexTopology[a],sourceVertexTopology[b],sourceVertexTopology[c]),out triangleWinding)||
                               triangleWinding==0)return null;
                        }
                        for(int corner=0;corner<3;corner++)
                        {
                            int at=triangle+corner,originalIndex=indicesForLod[at];
                            if((uint)originalIndex>=(uint)representatives.Length)return null;
                            int representative=Representative(originalIndex);
                            if(representative<0)return null;
                            indicesForLod[at]=representative;
                        }
                        // A simplified triangle absent from the source mesh
                        // has no safe facing when only some faces were flipped.
                        if(triangleWinding<0)
                            (indicesForLod[triangle+1],indicesForLod[triangle+2])=(indicesForLod[triangle+2],indicesForLod[triangle+1]);
                    }
                    lods[distance]=indicesForLod;
                }
            }
            for(int channel=0;channel<(int)Mesh.ArrayType.Max;channel++)
            {
                if(channel==(int)Mesh.ArrayType.Index)arrays[channel]=default;
                else if(channel==(int)Mesh.ArrayType.Normal)continue;
                else if(channel==(int)Mesh.ArrayType.TexUV&&useTopologyUv)arrays[channel]=faces.SelectMany(face=>face.Uv).ToArray();
                else if(arrays[channel].VariantType!=Variant.Type.Nil){var output=Expand(arrays[channel],outputSource,vertices.Length);if(output.VariantType==Variant.Type.Nil)return null;arrays[channel]=output;}
            }
            arrays[(int)Mesh.ArrayType.Vertex]=faces.SelectMany(face=>face.Topology.Select(vertex=>topology.vertices[vertex])).ToArray();
            bool authoredNormals = preserveCornerNormals && faces.All(face => face.AuthoredNormals.Length == 3 &&
                face.AuthoredNormals.All(normal => normal.IsFinite() && !normal.IsZeroApprox()));
            var baseNormals=authoredNormals?faces.SelectMany(face=>face.AuthoredNormals.Select(normal=>normal.Normalized())).ToArray():Normals(faces,smooth,hard);
            var geometricBaseNormals=authoredNormals?Normals(faces,smooth,hard):baseNormals;
            arrays[(int)Mesh.ArrayType.Normal]=baseNormals;
            // A vertex move or a changed normal also changes the tangent
            // frame, even when the UV coordinates were not edited. Rebuild
            // both the base and shape frames whenever tangents are present.
            bool hasTangents=arrays[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array;
            var baseTangents=useTopologyUv||hasTangents?Tangents(faces,baseNormals):Array.Empty<float>();
            if(authoredNormals&&sourceTopology!=null&&sourceBaseTangents.Length==vertices.Length*4&&baseTangents.Length==outputSource.Length*4)
            {
                var oldFaces=faces.Select(face=>new Face{Topology=face.Topology,Uv=face.Uv,
                    Points=face.Topology.Select(vertex=>sourcePositions[targetToSource[vertex]]).ToArray()}).ToArray();
                var oldGeometryNormals=Normals(oldFaces,smooth,hard);
                var oldGeometryTangents=Tangents(oldFaces,oldGeometryNormals);
                var newGeometryTangents=Tangents(faces,geometricBaseNormals);
                if(oldGeometryTangents.Length==baseTangents.Length&&newGeometryTangents.Length==baseTangents.Length)
                    for(int i=0;i<outputSource.Length;i++)
                    {
                        int offset=i*4,sourceOffset=outputSource[i]*4;
                        Vector3 oldNormal=oldGeometryNormals[i],newNormal=geometricBaseNormals[i];
                        Vector3 oldTangent=new(oldGeometryTangents[offset],oldGeometryTangents[offset+1],oldGeometryTangents[offset+2]);
                        Vector3 newTangent=new(newGeometryTangents[offset],newGeometryTangents[offset+1],newGeometryTangents[offset+2]);
                        if(!oldNormal.IsFinite()||!newNormal.IsFinite()||oldNormal.IsZeroApprox()||newNormal.IsZeroApprox()||
                           !oldTangent.IsFinite()||!newTangent.IsFinite()||oldTangent.IsZeroApprox()||newTangent.IsZeroApprox())continue;
                        var oldFrame=new Basis(oldTangent,oldNormal.Cross(oldTangent),oldNormal);
                        var newFrame=new Basis(newTangent,newNormal.Cross(newTangent),newNormal);
                        Vector3 tangent=(newFrame*oldFrame.Transposed())*new Vector3(sourceBaseTangents[sourceOffset],sourceBaseTangents[sourceOffset+1],sourceBaseTangents[sourceOffset+2]);
                        tangent-=baseNormals[i]*tangent.Dot(baseNormals[i]);
                        if(!tangent.IsFinite()||tangent.IsZeroApprox())continue;
                        tangent=tangent.Normalized();baseTangents[offset]=tangent.X;baseTangents[offset+1]=tangent.Y;baseTangents[offset+2]=tangent.Z;
                        baseTangents[offset+3]=sourceBaseTangents[sourceOffset+3];
                    }
            }
            if(baseTangents.Length>0)arrays[(int)Mesh.ArrayType.Tangent]=baseTangents;
            var tangents=arrays[(int)Mesh.ArrayType.Tangent];if(tangents.VariantType==Variant.Type.PackedFloat32Array)
            {
                var values=tangents.AsFloat32Array();for(int vertex=0;vertex<baseNormals.Length&&vertex*4+3<values.Length;vertex++){var t=new Vector3(values[vertex*4],values[vertex*4+1],values[vertex*4+2]);t=(t-baseNormals[vertex]*t.Dot(baseNormals[vertex])).Normalized();values[vertex*4]=t.X;values[vertex*4+1]=t.Y;values[vertex*4+2]=t.Z;}arrays[(int)Mesh.ArrayType.Tangent]=values;
            }
            var shapes=new Godot.Collections.Array<GArray>();
            foreach(var rawShape in surfaceShapes)
            {
                var shape=rawShape.Duplicate(true);var rawShapeVertices=shape[(int)Mesh.ArrayType.Vertex];
                var sourceShapeNormals=shape[(int)Mesh.ArrayType.Normal].VariantType==Variant.Type.PackedVector3Array
                    ?shape[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
                var sourceShapeTangents=shape[(int)Mesh.ArrayType.Tangent].VariantType==Variant.Type.PackedFloat32Array
                    ?shape[(int)Mesh.ArrayType.Tangent].AsFloat32Array():Array.Empty<float>();
                bool hasShapeVertices=rawShapeVertices.VariantType==Variant.Type.PackedVector3Array;
                var shapeVertices=hasShapeVertices?rawShapeVertices.AsVector3Array():Array.Empty<Vector3>();
                if(hasShapeVertices&&shapeVertices.Length!=vertices.Length)return null;
                for(int channel=0;channel<(int)Mesh.ArrayType.Max;channel++)
                {
                    if(channel==(int)Mesh.ArrayType.Index)shape[channel]=default;
                    else if(channel==(int)Mesh.ArrayType.Normal)continue;
                    else if(shape[channel].VariantType!=Variant.Type.Nil){var output=Expand(shape[channel],outputSource,vertices.Length);if(output.VariantType==Variant.Type.Nil)return null;shape[channel]=output;}
                }
                bool relative=source.BlendShapeMode==Mesh.BlendShapeMode.Relative;var positions=new Vector3[vertices.Length];
                for(int i=0;i<positions.Length;i++)
                {
                    int oldVertex=sourceVertexTopology[i];
                    if((oldVertex<0||(uint)oldVertex>=(uint)sourceToTarget.Length)&&!allowRemovedFaces)return null;
                    int targetVertex=oldVertex<0||(uint)oldVertex>=(uint)sourceToTarget.Length?-1:sourceToTarget[oldVertex];
                    if(targetVertex<0&&!allowRemovedFaces)return null;
                    Vector3 editedBase=targetVertex<0?vertices[i]:topology.vertices[targetVertex],delta=editedBase-vertices[i];
                    if(hasShapeVertices&&!relative)shapeVertices[i]+=delta;
                    positions[i]=!hasShapeVertices?editedBase:relative?editedBase+shapeVertices[i]:shapeVertices[i];
                }
                var shapeFaces=faces.Select(face=>new Face{Topology=face.Topology,Uv=face.Uv,Points=face.Source.Select(index=>positions[index]).ToArray()}).ToArray();
                var absoluteShapeNormals=Normals(shapeFaces,smooth,hard);var shapeNormals=(Vector3[])absoluteShapeNormals.Clone();
                if(authoredNormals)
                {
                    for(int i=0;i<absoluteShapeNormals.Length;i++)
                    {
                        var from=geometricBaseNormals[i];var to=absoluteShapeNormals[i];
                        if(from.IsFinite()&&to.IsFinite()&&!from.IsZeroApprox()&&!to.IsZeroApprox())
                            shapeNormals[i]=(new Quaternion(from.Normalized(),to.Normalized())*baseNormals[i]).Normalized();
                    }
                    absoluteShapeNormals=(Vector3[])shapeNormals.Clone();
                }
                bool preserveShapeNormals=authoredNormals && sourceBaseNormals.Length==vertices.Length &&
                    sourceShapeNormals.Length==vertices.Length && outputSource.All(index=>
                        sourceBaseNormals[index].IsFinite()&&!sourceBaseNormals[index].IsZeroApprox()&&sourceShapeNormals[index].IsFinite()&&
                        (relative||!sourceShapeNormals[index].IsZeroApprox()));
                Basis DirectionRotation(int outputIndex)
                {
                    int sourceIndex=outputSource[outputIndex];
                    Vector3 oldNormal=sourceBaseNormals[sourceIndex].Normalized(),newNormal=baseNormals[outputIndex].Normalized();
                    if(sourceBaseTangents.Length==vertices.Length*4&&baseTangents.Length==outputSource.Length*4)
                    {
                        int oldOffset=sourceIndex*4,newOffset=outputIndex*4;
                        Vector3 oldTangent=new(sourceBaseTangents[oldOffset],sourceBaseTangents[oldOffset+1],sourceBaseTangents[oldOffset+2]);
                        Vector3 newTangent=new(baseTangents[newOffset],baseTangents[newOffset+1],baseTangents[newOffset+2]);
                        oldTangent-=oldNormal*oldTangent.Dot(oldNormal);newTangent-=newNormal*newTangent.Dot(newNormal);
                        if(oldTangent.IsFinite()&&newTangent.IsFinite()&&!oldTangent.IsZeroApprox()&&!newTangent.IsZeroApprox())
                        {
                            oldTangent=oldTangent.Normalized();newTangent=newTangent.Normalized();
                            var oldFrame=new Basis(oldTangent,oldNormal.Cross(oldTangent),oldNormal);
                            var newFrame=new Basis(newTangent,newNormal.Cross(newTangent),newNormal);
                            return newFrame*oldFrame.Transposed();
                        }
                    }
                    return new Basis(new Quaternion(oldNormal,newNormal));
                }
                if(preserveShapeNormals)
                {
                    // Shape normals can contain deliberate shading that is
                    // independent of the geometric face normals. Transport
                    // that authored direction along with the base frame.
                    for(int i=0;i<outputSource.Length;i++)
                    {
                        int sourceIndex=outputSource[i];
                        var rotation=DirectionRotation(i);
                        var direction=rotation*sourceShapeNormals[sourceIndex];
                        shapeNormals[i]=direction;
                        absoluteShapeNormals[i]=relative?(baseNormals[i]+direction).Normalized():direction.Normalized();
                    }
                }
                else if(relative){for(int i=0;i<shapeNormals.Length;i++)shapeNormals[i]-=baseNormals[i];}
                if(!hasShapeVertices)shape[(int)Mesh.ArrayType.Vertex]=relative?new Vector3[expanded.Length]:faces.SelectMany(face=>face.Topology.Select(vertex=>topology.vertices[vertex])).ToArray();
                else shape[(int)Mesh.ArrayType.Vertex]=outputSource.Select(index=>shapeVertices[index]).ToArray();
                shape[(int)Mesh.ArrayType.Normal]=shapeNormals;
                if(baseTangents.Length>0)
                {
                    var shapeTangents=Tangents(shapeFaces,absoluteShapeNormals);
                    bool preserveTangents=preserveShapeNormals&&sourceShapeTangents.Length==vertices.Length*4&&
                        sourceShapeTangents.All(float.IsFinite);
                    if(preserveTangents)
                    {
                        for(int i=0;i<outputSource.Length;i++)
                        {
                            int sourceIndex=outputSource[i],from=sourceIndex*4,to=i*4;
                            var rotation=DirectionRotation(i);
                            var direction=rotation*new Vector3(sourceShapeTangents[from],sourceShapeTangents[from+1],sourceShapeTangents[from+2]);
                            if(!relative)
                            {
                                direction-=absoluteShapeNormals[i]*direction.Dot(absoluteShapeNormals[i]);
                                if(!direction.IsZeroApprox())direction=direction.Normalized();
                            }
                            shapeTangents[to]=direction.X;shapeTangents[to+1]=direction.Y;shapeTangents[to+2]=direction.Z;
                            shapeTangents[to+3]=sourceShapeTangents[from+3];
                        }
                    }
                    else if(relative&&shapeTangents.Length==baseTangents.Length)
                        for(int i=0;i<shapeTangents.Length;i++)shapeTangents[i]-=baseTangents[i];
                    shape[(int)Mesh.ArrayType.Tangent]=shapeTangents;
                }
                shapes.Add(shape);
            }
            Mesh.ArrayFormat surfaceFlags=(source.SurfaceGetFormat(surface)&~Mesh.ArrayFormat.FormatIndex)|Mesh.ArrayFormat.FormatNormal;
            if(baseTangents.Length>0)surfaceFlags|=Mesh.ArrayFormat.FormatTangent;
            // Godot requires an indexed base surface for indexed LODs.
            if(lods.Count>0)
            {
                var baseIndices=Enumerable.Range(0,outputSource.Length).ToList();
                // Godot requires each LOD index buffer to be shorter than the
                // base buffer, even when an LOD is intentionally invisible.
                while(baseIndices.Count<=longestLod){baseIndices.Add(0);baseIndices.Add(0);baseIndices.Add(0);}
                arrays[(int)Mesh.ArrayType.Index]=baseIndices.ToArray();surfaceFlags|=Mesh.ArrayFormat.FormatIndex;
            }
            result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,shapes,lods,surfaceFlags);result.SurfaceSetMaterial(result.GetSurfaceCount()-1,source.SurfaceGetMaterial(surface));result.SurfaceSetName(result.GetSurfaceCount()-1,source.SurfaceGetName(surface));outputSlots.Add(materialSlot);cornerMap?.Add(outputSource);
        }
        if(result.GetSurfaceCount()==0||topologyTriangles.Values.Any(matches=>matches.Count>0))return null;
        if(sourceSlots!=null)result.SetMeta("kiwi_modifier_source_surfaces",outputSlots.ToArray());
        if(source.HasMeta("kiwi_material_repartitioned"))result.SetMeta("kiwi_material_repartitioned",source.GetMeta("kiwi_material_repartitioned"));
        return result;
    }
}
