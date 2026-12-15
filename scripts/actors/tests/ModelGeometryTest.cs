using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ModelGeometryTest : Node
{
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private static bool Closed(KiwiModelMesh mesh) => mesh.edges().All(edge => edge["faces"].AsInt32Array().Length == 2);
    private static bool Valid(KiwiModelMesh mesh) => mesh.faces.Count > 0 && mesh.validate().Length == 0;

    private void TestEdgeConnectMaterials()
    {
        using var source=new ArrayMesh{BlendShapeMode=Mesh.BlendShapeMode.Normalized};source.AddBlendShape("Expression");
        for(int surface=0;surface<2;surface++)
        {
            using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
            var vertices=surface==0?new[]{Vector3.Zero,Vector3.Right,Vector3.Up}:new[]{Vector3.Zero,Vector3.Up,Vector3.Left};
            arrays[(int)Mesh.ArrayType.Vertex]=vertices;
            arrays[(int)Mesh.ArrayType.TexUV]=surface==0?new[]{Vector2.Zero,Vector2.Right,Vector2.Down}:new[]{Vector2.One,Vector2.Down,Vector2.Left};
            using var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex]=vertices.Select(point=>point+Vector3.Back*(surface==0?.2f:.4f)).ToArray();
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray>{shape});
        }
        using var original=KiwiModelMesh.from_mesh(source);using var geometry=new ModelGeometryOperations();
        var face=original.faces[0];var edges=ModelGeometryOperations.Edges(original.faces.ToArray());
        int Edge(int a,int b)=>edges.FindIndex(edge=>edge.A==Math.Min(a,b)&&edge.B==Math.Max(a,b));
        int first=Edge(face[0],face[1]),second=Edge(face[1],face[2]);var operation=geometry.ConnectEdges(original,first,second);
        using var cut=operation?.Mesh as KiwiModelMesh;
        using var provenance=cut==null?new Settings():geometry.ConnectEdgesProvenance(original,cut,first,second);
        var materials=new Godot.Collections.Array<Material>{new StandardMaterial3D(),new StandardMaterial3D()};
        using var rendered=cut?.render_mesh(materials);
        var corners=cut==null||rendered==null||provenance.Count==0?null:ModelExtrudedShapeOrigins.SubdivisionCorners(original,cut,source,rendered,
            provenance["face_origins"].AsInt32Array(),provenance["vertex_origins"].AsGodotArray<int[]>(),new[]{0,1},materials);
        using var rebuilt=corners==null||rendered==null?null:ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(source,rendered,new[]{0,1},corners);
        bool preserved=rebuilt!=null&&rebuilt.GetSurfaceCount()==2;
        if(rebuilt!=null)for(int surface=0;surface<rebuilt.GetSurfaceCount();surface++)
        {
            var vertices=rebuilt.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var shape=rebuilt.SurfaceGetBlendShapeArrays(surface)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
            preserved&=vertices.Length==shape.Length;
            for(int i=0;i<Math.Min(vertices.Length,shape.Length);i++)preserved&=Math.Abs((shape[i]-vertices[i]).Z-(surface==0?.2f:.4f))<.001f;
        }
        Check(preserved,"Connecting edges preserves blend-shape motion on separate material surfaces");
        foreach(var material in materials)material.Dispose();
    }

    private void TestImportedVertexNormals()
    {
        using var source = new ArrayMesh();
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        arrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Right, Vector3.Right, Vector3.Right };
        arrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        using var original = KiwiModelMesh.from_mesh(source);
        using var edited = original.copy_mesh();
        edited.vertices = edited.vertices.Select(vertex => vertex + Vector3.Back * .25f).ToArray();
        using var shading = new ModelImportedShading();
        using var rebuilt = shading.rebuild(source, edited, edited.smooth,
            sourceTopology: original, preserveCornerNormals: true);
        var normals = rebuilt?.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Normal].AsVector3Array();
        Check(normals != null && normals.Length == 3 && normals.All(normal => normal.DistanceTo(Vector3.Right) < .001f),
            "Imported vertex edits preserve authored corner normals instead of replacing them with geometric normals");
        arrays[(int)Mesh.ArrayType.Tangent] = new[] { 0f, 0f, 1f, 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f, 1f };
        foreach (var mode in new[] { Mesh.BlendShapeMode.Normalized, Mesh.BlendShapeMode.Relative })
        {
            using var shaped = new ArrayMesh { BlendShapeMode = mode };
            shaped.AddBlendShape("Expression");
            using var shape = new Godot.Collections.Array();
            shape.Resize((int)Mesh.ArrayType.Max);
            var positions = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            shape[(int)Mesh.ArrayType.Vertex] = positions.Select(position =>
                mode == Mesh.BlendShapeMode.Relative ? Vector3.Back * .2f : position + Vector3.Back * .2f).ToArray();
            shape[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Up, Vector3.Up, Vector3.Up };
            shape[(int)Mesh.ArrayType.Tangent] = new[] { 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f };
            shaped.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape });
            using var originalShape = KiwiModelMesh.from_mesh(shaped);
            using var editedShape = originalShape.copy_mesh();
            editedShape.vertices = editedShape.vertices.Select(position => position + Vector3.Back * .25f).ToArray();
            using var result = shading.rebuild(shaped, editedShape, editedShape.smooth,
                sourceTopology: originalShape, preserveCornerNormals: true);
            var shapeNormals = result?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
            Check(shapeNormals != null && shapeNormals.Length == 3 && shapeNormals.All(normal => normal.DistanceTo(Vector3.Up) < .01f),
                "Imported vertex edits retain authored " + mode + " shape normals");
            var tangents = result?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Tangent].AsFloat32Array();
            Check(tangents != null && tangents.Length == 12 && Math.Abs(tangents[0] - 1) < .01 &&
                Math.Abs(tangents[1]) < .01 && Math.Abs(tangents[2]) < .01,
                "Imported vertex edits retain authored " + mode + " shape tangents");
            using var subdivisionGeometry = new ModelGeometryOperations();
            using var divided = (KiwiModelMesh)subdivisionGeometry.subdivide(originalShape, Array.Empty<int>());
            using var provenance = subdivisionGeometry.SubdivisionProvenance(originalShape, divided, Array.Empty<int>(), false);
            var materials = new Godot.Collections.Array<Material> { new StandardMaterial3D() };
            using var dividedRender = divided.render_mesh(materials);
            var corners = provenance.Count == 0 ? null : ModelExtrudedShapeOrigins.SubdivisionCorners(originalShape, divided, shaped, dividedRender,
                provenance["face_origins"].AsInt32Array(), provenance["vertex_origins"].AsGodotArray<int[]>(), new[] { 0 }, materials);
            using var dividedShape = corners == null ? null : ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(shaped, dividedRender, new[] { 0 }, corners);
            var dividedNormals = dividedShape?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
            Check(dividedNormals != null && dividedNormals.Length > 3 && dividedNormals.All(normal => normal.DistanceTo(Vector3.Up) < .02f),
                "Subdivision retains authored " + mode + " shape normals");
            var connected=subdivisionGeometry.ConnectEdges(originalShape,0,1);
            if(connected is { } edgeCut)
            {
                using var cut=(KiwiModelMesh)edgeCut.Mesh;
                using var cutProvenance=subdivisionGeometry.ConnectEdgesProvenance(originalShape,cut,0,1);
                using var cutRender=cut.render_mesh(materials);
                var cutCorners=cutProvenance.Count==0?null:ModelExtrudedShapeOrigins.SubdivisionCorners(originalShape,cut,shaped,cutRender,
                    cutProvenance["face_origins"].AsInt32Array(),cutProvenance["vertex_origins"].AsGodotArray<int[]>(),new[]{0},materials);
                using var cutShape=cutCorners==null?null:ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(shaped,cutRender,new[]{0},cutCorners);
                var cutNormals=cutShape?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
                Check(cutNormals!=null&&cutNormals.Length>3&&cutNormals.All(normal=>normal.DistanceTo(Vector3.Up)<.02f),
                    "Connecting imported edges preserves " + mode + " blend-shape normals");
            }
            else Check(false,"Imported edges can be connected for blend-shape preservation");
            foreach (var material in materials) material.Dispose();
        }
        using var rotatedSource = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized };
        rotatedSource.AddBlendShape("Rotated");
        arrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Back, Vector3.Back, Vector3.Back };
        arrays[(int)Mesh.ArrayType.Tangent] = new[] { 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f };
        using var rotatedShape = new Godot.Collections.Array();
        rotatedShape.Resize((int)Mesh.ArrayType.Max);
        rotatedShape[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Back * .2f, Vector3.Right + Vector3.Back * .2f, Vector3.Up + Vector3.Back * .2f };
        rotatedShape[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Up, Vector3.Up, Vector3.Up };
        rotatedShape[(int)Mesh.ArrayType.Tangent] = new[] { 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f, 1f, 0f, 0f, 1f };
        rotatedSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
            new Godot.Collections.Array<Godot.Collections.Array> { rotatedShape });
        using var unrotated = KiwiModelMesh.from_mesh(rotatedSource);
        using var rotated = unrotated.copy_mesh();
        var turn = new Basis(Vector3.Back, Mathf.Pi / 2);
        rotated.vertices = rotated.vertices.Select(vertex => turn * vertex).ToArray();
        using var rotatedResult = shading.rebuild(rotatedSource, rotated, rotated.smooth,
            sourceTopology: unrotated, preserveCornerNormals: true);
        var rotatedNormals = rotatedResult?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Normal].AsVector3Array();
        var rotatedTangents = rotatedResult?.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Tangent].AsFloat32Array();
        Check(rotatedNormals != null && rotatedNormals.All(normal => normal.DistanceTo(Vector3.Left) < .01f) &&
            rotatedTangents != null && rotatedTangents.Length == 12 && Math.Abs(rotatedTangents[0]) < .01 && Math.Abs(rotatedTangents[1] - 1) < .01,
            "Imported shape normals and tangents follow in-plane vertex rotation");
    }

    private void TestExtrudedCornerColors()
    {
        foreach(float scale in new[]{1e-8f,1f,1e8f})
        {
            using var colored=new KiwiModelMesh {vertices=new[]{Vector3.Zero,Vector3.Right*scale,Vector3.Up*scale},materials=new[]{0}};
            colored.faces.Add(new[]{0,1,2});colored.uv.Add(new[]{Vector2.Zero,Vector2.Right,Vector2.Down});
            colored.corner_colors.Add(new[]{Colors.Red,Colors.Green,Colors.Blue});
            var topology=new ModelGeometryOperations.Topology(new ModelMeshOperations.Snapshot(colored));
            Color value=topology.SampleSourceColor(0,new Vector3(.25f*scale,.25f*scale,0));
            Color expected=Colors.Red*.5f+Colors.Green*.25f+Colors.Blue*.25f;
            Check(Math.Abs(value.R-expected.R)<.001f&&Math.Abs(value.G-expected.G)<.001f&&Math.Abs(value.B-expected.B)<.001f,
                "Source colors interpolate accurately at scale "+scale);
        }
        foreach(float scale in new[]{1e-25f,1f,1e25f})
        {
            using var mesh=new KiwiModelMesh {vertices=new[]{Vector3.Zero,Vector3.Right*scale,Vector3.Up*scale},materials=new[]{0}};
            mesh.faces.Add(new[]{0,1,2});mesh.uv.Add(new[]{Vector2.Zero,Vector2.Right,Vector2.Down});
            mesh.corner_normals.Add(new[]{Vector3.Back,Vector3.Up,Vector3.Right});
            var topology=new ModelGeometryOperations.Topology(new ModelMeshOperations.Snapshot(mesh));
            topology.Points.Add(new Vector3(.25f*scale,.25f*scale,0));
            topology.AddFace(new[]{0,1,3},new[]{Vector2.Zero,Vector2.Right,Vector2.One},normalSourceFace:0);
            using var rebuilt=(KiwiModelMesh)topology.Build();
            Vector3 expected=(Vector3.Back*.5f+Vector3.Up*.25f+Vector3.Right*.25f).Normalized();
            Check(rebuilt.corner_normals[1][2].Dot(expected)>.999f,"Source normals interpolate accurately at scale "+scale);
            var edgeTopology=new ModelGeometryOperations.Topology(new ModelMeshOperations.Snapshot(mesh));
            edgeTopology.Points.Add(new Vector3(.5f*scale,0,0));
            edgeTopology.AddFace(new[]{0,3,2},new[]{Vector2.Zero,Vector2.Right,Vector2.Down},normalSourceFace:0);
            using var normalEdgeMesh=(KiwiModelMesh)edgeTopology.Build();
            Check(normalEdgeMesh.corner_normals[1][1].Dot((Vector3.Back+Vector3.Up).Normalized())>.999f,
                "Source edge normals interpolate accurately at scale "+scale);
        }
        using var original=new KiwiModelMesh {vertices=new[]{Vector3.Zero,Vector3.Right,Vector3.Up},materials=new[]{0}};
        original.faces.Add(new[]{0,1,2});original.uv.Add(new[]{new Vector2(.2f,.3f),new Vector2(.7f,.25f),new Vector2(.4f,.9f)});
        original.corner_colors.Add(new[]{Colors.Red,Colors.Green,Colors.Blue});
        using var data=KiwiModelGeometry.extrude(original,new[]{0},.3,false);
        using var result=data["mesh"].As<KiwiModelMesh>();
        var positions=data["weight_positions"].AsVector3Array();var old=data["weight_origins"].AsVector3Array();
        var origins=new System.Collections.Generic.Dictionary<Vector3,Vector3>();
        for(int i=0;i<positions.Length;i++)origins[positions[i]]=old[i];
        bool preserved=result.corner_colors.Count==result.faces.Count;
        for(int face=0;preserved&&face<result.faces.Count;face++)
        {
            preserved=result.corner_colors[face].Length==result.faces[face].Length;
            for(int corner=0;preserved&&corner<result.faces[face].Length;corner++)
            {
                Vector3 position=result.vertices[result.faces[face][corner]];
                Vector3 origin=origins.TryGetValue(position,out var found)?found:position;
                int source=Array.IndexOf(original.vertices,origin);
                preserved=source>=0&&result.corner_colors[face][corner]==original.corner_colors[0][source];
            }
        }
        Check(preserved,"Extruded cap and wall corners retain their source vertex colors");
        Check(result.uv[0].SequenceEqual(original.uv[0]),"Extruded cap retains its original UV mapping");
        using var geometry=new ModelGeometryOperations();
        using var edgeData=geometry.ExtrudeBoundaryEdges(original,new[]{0},.2);
        using var edgeMesh=edgeData["mesh"].As<KiwiModelMesh>();
        var edgeOrigins=edgeData["face_origins"].AsInt32Array();
        var edgePoints=edgeData["weight_positions"].AsVector3Array();var edgeSources=edgeData["weight_origins"].AsVector3Array();
        var sourceByPoint=new System.Collections.Generic.Dictionary<Vector3,Vector3>();
        for(int i=0;i<edgePoints.Length;i++)sourceByPoint[edgePoints[i]]=edgeSources[i];
        bool edgeColors=edgeOrigins.Length==edgeMesh.faces.Count&&edgeOrigins.All(face=>face==0);
        for(int face=0;edgeColors&&face<edgeMesh.faces.Count;face++)
            for(int corner=0;edgeColors&&corner<edgeMesh.faces[face].Length;corner++)
            {
                Vector3 point=edgeMesh.vertices[edgeMesh.faces[face][corner]];
                Vector3 origin=sourceByPoint.TryGetValue(point,out var found)?found:point;
                int source=Array.IndexOf(original.vertices,origin);
                edgeColors=source>=0&&edgeMesh.corner_colors[face][corner]==original.corner_colors[0][source];
            }
        Check(edgeColors,"Boundary extrusion preserves source face and corner colors");
    }

    private void TestExtrudedShapeSeam()
    {
        using var source=new ArrayMesh {BlendShapeMode=Mesh.BlendShapeMode.Normalized};source.AddBlendShape("Seam");
        using var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        var points=new[]{Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero,Vector3.Up,Vector3.Left};
        arrays[(int)Mesh.ArrayType.Vertex]=points;
        arrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,Vector2.One,Vector2.Down,Vector2.Left};
        arrays[(int)Mesh.ArrayType.TexUV2]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,Vector2.One,Vector2.Down,Vector2.Left};
        using var shape=new Godot.Collections.Array();shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex]=points.Select((point,index)=>point+Vector3.Back*(index==3?.4f:.2f)).ToArray();
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<Godot.Collections.Array>{shape});
        using var original=KiwiModelMesh.from_mesh(source);
        using (var subdivisionGeometry=new ModelGeometryOperations())
        using (var subdivided=(KiwiModelMesh)subdivisionGeometry.subdivide(original,Array.Empty<int>()))
        using (var provenance=subdivisionGeometry.SubdivisionProvenance(original,subdivided,Array.Empty<int>(),false))
        {
            var subdivisionMaterials=new Godot.Collections.Array<Material>{new StandardMaterial3D()};
            using var subdivisionRender=subdivided.render_mesh(subdivisionMaterials);
            var cornerSources=provenance.Count==0?null:ModelExtrudedShapeOrigins.SubdivisionCorners(original,subdivided,source,subdivisionRender,
                provenance["face_origins"].AsInt32Array(),provenance["vertex_origins"].AsGodotArray<int[]>(),new[]{0},subdivisionMaterials);
            Check(cornerSources!=null&&cornerSources[0].Any(indices=>indices.Length==1&&indices[0]==0)&&
                cornerSources[0].Any(indices=>indices.Length==1&&indices[0]==3)&&
                cornerSources[0].Any(indices=>indices.Length==2)&&cornerSources[0].Any(indices=>indices.Length==3),
                "Subdivision maps seam corners, edge midpoints, and face centers to their own source faces");
            using var subdivisionShape=cornerSources==null?null:ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(source,subdivisionRender,new[]{0},cornerSources);
            bool interpolated=subdivisionShape!=null&&subdivisionShape.GetBlendShapeCount()==1;
            if(interpolated)
            {
                using var outputArrays=subdivisionShape!.SurfaceGetArrays(0);
                var outputPoints=outputArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var outputUv2=outputArrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
                var outputShapes=subdivisionShape.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var originalUv2=arrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
                interpolated=outputPoints.Length==cornerSources![0].Length&&outputUv2.Length==outputPoints.Length;
                for(int i=0;interpolated&&i<outputPoints.Length;i++)
                {
                    float expected=cornerSources[0][i].Select(index=>index==3?.4f:.2f).Average();
                    Vector2 expectedUv=Vector2.Zero;foreach(int index in cornerSources[0][i])expectedUv+=originalUv2[index];
                    expectedUv/=cornerSources[0][i].Length;
                    interpolated=Math.Abs((outputShapes[i]-outputPoints[i]).Z-expected)<.001f&&outputUv2[i].DistanceTo(expectedUv)<.001f;
                }
            }
            Check(interpolated,"Subdivision interpolates shape offsets and secondary UVs separately on each seam side");
            if(subdivisionShape!=null&&cornerSources!=null)
            {
                var sourceBoneIndices=new int[points.Length*4];var sourceBoneWeights=new float[points.Length*4];
                for(int index=0;index<points.Length;index++)
                {sourceBoneIndices[index*4]=index==3?1:0;sourceBoneWeights[index*4]=1;}
                using var skin=new KiwiRigBinding {source_mesh=source,bone_ids=new[]{"a","b"},
                    indices=new(){sourceBoneIndices},weights=new(){sourceBoneWeights}};
                skin.vertex_influence_locks[new Vector2I(0,0)]=new[]{"a"};
                var transfer=RigWeightTransfer.Create(skin,static()=>false);
                using var outputSkin=transfer?.TransferSubdivision(subdivisionShape,Transform3D.Identity,static()=>false,new[]{0},cornerSources);
                bool correctWeights=outputSkin!=null&&outputSkin.vertex_influence_locks.Count>0;
                if(outputSkin!=null)
                {
                    var indices=outputSkin.indices[0];var weights=outputSkin.weights[0];
                    for(int vertex=0;correctWeights&&vertex<cornerSources[0].Length;vertex++)
                    {
                        float actual=0;for(int slot=0;slot<4;slot++)if(indices[vertex*4+slot]==1)actual+=weights[vertex*4+slot];
                        float expected=(float)cornerSources[0][vertex].Count(index=>index==3)/cornerSources[0][vertex].Length;
                        correctWeights=Math.Abs(actual-expected)<.001f;
                    }
                }
                Check(correctWeights,"Subdivision interpolates skin weights without crossing the seam and retains locks");
            }
            foreach(var material in subdivisionMaterials)material.Dispose();
        }
        using var data=KiwiModelGeometry.extrude(original,new[]{0},.3,false);
        using var edited=data["mesh"].As<KiwiModelMesh>();
        var positions=data["weight_positions"].AsVector3Array();var oldPositions=data["weight_origins"].AsVector3Array();
        var origins=new System.Collections.Generic.Dictionary<Vector3,Vector3>();
        for(int i=0;i<positions.Length;i++)origins[positions[i]]=oldPositions[i];
        var materials=new Godot.Collections.Array<Material>{new StandardMaterial3D()};
        using(var connector=new ModelGeometryOperations())
        {
            var face=original.faces[0];var sourceEdges=ModelGeometryOperations.Edges(original.faces.ToArray());
            int Edge(int a,int b)=>sourceEdges.FindIndex(edge=>edge.A==Math.Min(a,b)&&edge.B==Math.Max(a,b));
            int edgeA=Edge(face[0],face[1]),edgeB=Edge(face[1],face[2]);
            var cutResult=connector.ConnectEdges(original,edgeA,edgeB);
            using var cut=cutResult?.Mesh as KiwiModelMesh;
            using var provenance=cut==null?new Godot.Collections.Dictionary():connector.ConnectEdgesProvenance(original,cut,edgeA,edgeB);
            using var cutRender=cut?.render_mesh(materials);
            var corners=cut==null||cutRender==null||provenance.Count==0?null:ModelExtrudedShapeOrigins.SubdivisionCorners(original,cut,source,cutRender,
                provenance["face_origins"].AsInt32Array(),provenance["vertex_origins"].AsGodotArray<int[]>(),new[]{0},materials);
            using var cutShape=corners==null||cutRender==null?null:ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(source,cutRender,new[]{0},corners);
            bool retained=cutShape!=null&&corners!=null;
            if(retained)
            {
                var output=cutShape!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var shapeOutput=cutShape.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                for(int i=0;i<output.Length;i++)
                {
                    float expected=corners![0][i].Select(index=>index==3?.4f:.2f).Average();
                    retained&=Math.Abs((shapeOutput[i]-output[i]).Z-expected)<.001f;
                }
            }
            Check(retained,"Connecting imported edges preserves distinct blend-shape motion on both sides of a UV seam");
            if(cutShape!=null&&corners!=null)
            {
                var ids=new int[points.Length*4];var weights=new float[points.Length*4];
                for(int i=0;i<points.Length;i++){ids[i*4]=i==3?1:0;weights[i*4]=1;}
                using var skin=new KiwiRigBinding{source_mesh=source,bone_ids=new[]{"a","b"},indices=new(){ids},weights=new(){weights}};
                var skinCorners=ModelExtrudedShapeOrigins.SubdivisionCorners(original,cut!,source,cutRender!,
                    provenance["face_origins"].AsInt32Array(),provenance["vertex_origins"].AsGodotArray<int[]>(),new[]{0},materials,skin);
                var transfer=RigWeightTransfer.Create(skin,static()=>false);
                using var target=skinCorners==null?null:transfer?.TransferSubdivision(cutShape,Transform3D.Identity,static()=>false,new[]{0},skinCorners);
                bool skinRetained=target!=null;
                if(target!=null)for(int i=0;i<skinCorners![0].Length;i++)
                {
                    float expected=skinCorners![0][i].Count(index=>index==3)/(float)skinCorners[0][i].Length,actual=0;
                    for(int slot=0;slot<4;slot++)if(target.indices[0][i*4+slot]==1)actual+=target.weights[0][i*4+slot];
                    skinRetained&=Math.Abs(actual-expected)<.001f;
                }
                Check(skinRetained,"Connecting imported edges preserves and interpolates skin weights across a UV seam");
            }
        }
        using var rendered=edited.render_mesh(materials);
        var cornerUvs=ModelExtrudedShapeOrigins.SourceCornerUvs(original,edited,rendered,data["face_origins"].AsInt32Array(),new[]{0},origins);
        using var rebuilt=cornerUvs==null?null:ModelExtrudedShapeOrigins.RebuildPositionShapes(source,rendered,origins,new[]{0},cornerUvs);
        Check(rebuilt!=null&&rebuilt.GetBlendShapeCount()==1&&rebuilt.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length>0,
            "Real extrusion preserves shape motion and secondary UVs across a seam");
        if(rebuilt!=null&&cornerUvs!=null)
        {
            var resultPoints=rebuilt.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var resultUv=rebuilt.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
            var resultShape=rebuilt.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
            bool first=false,second=false,correct=true;
            for(int i=0;i<resultPoints.Length;i++)
            {
                Vector3 origin=origins.TryGetValue(resultPoints[i],out var old)?old:resultPoints[i];
                if(origin!=Vector3.Zero)continue;
                bool seamSide=cornerUvs[0][i]==Vector2.One;first|=!seamSide;second|=seamSide;
                float expected=seamSide?.4f:.2f;
                correct&=Math.Abs((resultShape[i]-resultPoints[i]).Z-expected)<.001f&&resultUv[i].DistanceTo(cornerUvs[0][i])<.001f;
            }
            Check(first&&second&&correct,"Each side of an extruded seam retains its own shape offset and secondary UV");
            using var geometry=new ModelGeometryOperations();
            using var duplicated=geometry.DuplicateFaces(edited,new[]{1});
            using var duplicatedMesh=duplicated["mesh"].As<KiwiModelMesh>();
            using var duplicatedRender=duplicatedMesh.render_mesh(materials);
            var noOrigins=new System.Collections.Generic.Dictionary<Vector3,Vector3>();
            var duplicateUvs=ModelExtrudedShapeOrigins.SourceCornerUvs(edited,duplicatedMesh,duplicatedRender,
                duplicated["face_origins"].AsInt32Array(),new[]{0},noOrigins);
            var duplicateIndices=duplicateUvs==null?null:ModelExtrudedShapeOrigins.DuplicateCornerIndices(edited,duplicatedMesh,rebuilt,duplicatedRender,
                duplicated["face_origins"].AsInt32Array(),new[]{0},duplicateUvs,materials);
            using var duplicateShape=duplicateIndices==null?null:ModelExtrudedShapeOrigins.RebuildPositionShapes(rebuilt,duplicatedRender,
                noOrigins,new[]{0},duplicateUvs,sourceCornerIndices:duplicateIndices);
            Check(duplicateShape!=null&&duplicateShape.GetBlendShapeCount()==1,
                "Duplicated polygon faces retain repeated triangle-corner shape data");
        }
        using(var inset=KiwiModelGeometry.inset(original,new[]{0,1},.1))
        {
            if(inset.Count==0)Check(false,"Multi-face inset creates a valid region across the seam");
            else
            {
                using var insetMesh=inset["mesh"].As<KiwiModelMesh>();
                var insetPoints=inset["weight_positions"].AsVector3Array();var insetOld=inset["weight_origins"].AsVector3Array();
                var insetOrigins=new System.Collections.Generic.Dictionary<Vector3,Vector3>();
                for(int i=0;i<insetPoints.Length;i++)insetOrigins[insetPoints[i]]=insetOld[i];
                using var insetRender=insetMesh.render_mesh(materials);
                var insetUvs=ModelExtrudedShapeOrigins.SourceCornerUvs(original,insetMesh,insetRender,inset["face_origins"].AsInt32Array(),new[]{0},insetOrigins);
                using var insetRebuilt=insetUvs==null?null:ModelExtrudedShapeOrigins.RebuildPositionShapes(source,insetRender,insetOrigins,new[]{0},insetUvs);
                Check(insetRebuilt!=null&&insetRebuilt.GetBlendShapeCount()==1,"Multi-face inset preserves shape correspondence across a UV seam");
            }
        }
        using(var seamSession=new KiwiModelSession())
        {
            var seamTopology=KiwiModelMesh.from_mesh(source);
            var seamItem=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),mesh=seamTopology,geometry_source=source,surface_materials=materials};
            seamItem.geometry_source_hash=GD.Hash(new Godot.Collections.Array {seamTopology.vertices,seamTopology.faces,seamTopology.uv,seamTopology.materials,seamTopology.corner_colors});
            seamSession.document.components.Add(seamItem);seamSession.selected.Add(seamItem.id);seamSession.mode="Face";seamSession.elements=new[]{0};
            bool copied=seamSession.duplicate_faces(false);
            Check(copied,"Duplicate a face adjacent to a UV seam: "+seamSession.last_edit_error);
            if(copied)
            {
                using var baseline=seamSession.document.snapshot();
                var movedItem=seamSession.document.component(seamItem.id)!;
                var movedPoints=(Vector3[])movedItem.mesh!.vertices.Clone();
                foreach(int vertex in movedItem.mesh.faces[seamSession.elements[0]])movedPoints[vertex]+=Vector3.Back*.3f;
                seamSession.begin();movedItem.mesh.vertices=movedPoints;
                string moveError=seamSession.complete_imported_morph_vertex_transform(baseline);
                bool preservedSeam=false;
                if(moveError.Length==0&&movedItem.geometry_source is ArrayMesh seamResult)
                {
                    var resultVertices=seamResult.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var resultUvs=seamResult.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
                    var resultShapes=seamResult.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    preservedSeam=Enumerable.Range(0,resultVertices.Length).Any(index=>resultVertices[index]==Vector3.Zero&&
                        resultUvs[index]==Vector2.One&&Math.Abs((resultShapes[index]-resultVertices[index]).Z-.4f)<.001f);
                }
                Check(preservedSeam,"Moving a duplicated face retains the distinct seam shape and secondary UV: "+moveError);
                seamSession.cancel();
            }
        }
        foreach(string mode in new[]{"Object","Face","Edge"})
        using(var subdivisionSession=new KiwiModelSession())
        {
            var topology=KiwiModelMesh.from_mesh(source);
            var component=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),mesh=topology,geometry_source=source,surface_materials=materials};
            component.geometry_source_hash=GD.Hash(new Godot.Collections.Array {topology.vertices,topology.faces,topology.uv,topology.materials,topology.corner_colors});
            subdivisionSession.document.components.Add(component);subdivisionSession.selected.Add(component.id);
            subdivisionSession.mode=mode;subdivisionSession.elements=mode=="Object"?Array.Empty<int>():new[]{0};
            string error=subdivisionSession.edit_mesh("Subdivide",0);
            var changed=subdivisionSession.document.component(component.id);
            Check(error.Length==0&&changed?.geometry_source is ArrayMesh { } shapeMesh&&shapeMesh.GetBlendShapeCount()==1&&
                changed.mesh!.vertices.Length>topology.vertices.Length,
                mode+" subdivision retains imported blend shapes: "+error);
            if(error.Length==0)
            {
                subdivisionSession.undo();
                Check(subdivisionSession.document.component(component.id)?.mesh?.vertices.Length==topology.vertices.Length,
                    mode+" subdivision undo restores the imported mesh");
            }
        }
        using(var ambiguous=new ArrayMesh {BlendShapeMode=Mesh.BlendShapeMode.Normalized})
        using(var session=new KiwiModelSession())
        {
            ambiguous.AddBlendShape("Seam");
            using var ambiguousArrays=arrays.Duplicate(true);
            ambiguousArrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down,Vector2.Zero,Vector2.Down,Vector2.Left};
            ambiguous.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,ambiguousArrays,new Godot.Collections.Array<Godot.Collections.Array>{shape});
            var mesh=KiwiModelMesh.from_mesh(ambiguous);var item=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),mesh=mesh,geometry_source=ambiguous,surface_materials=materials};
            item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {mesh.vertices,mesh.faces,mesh.uv,mesh.materials,mesh.corner_colors});
            session.document.components.Add(item);session.selected.Add(item.id);session.mode="Face";session.elements=new[]{0};
            string error=session.edit_mesh("Extrude",.1);var current=session.document.component(item.id);
            Check(error.Length>0&&current?.geometry_source==ambiguous&&current.mesh?.faces.Count==mesh.faces.Count,
                "Ambiguous imported seam extrusion leaves the original geometry and source intact");
            bool copied=session.duplicate_faces(false);
            var copiedItem=session.document.component(item.id);
            bool distinctShapes=false;
            if(copied&&copiedItem?.geometry_source is ArrayMesh copiedSource)
            {
                var basePoints=copiedSource.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var shapePoints=copiedSource.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var offsets=Enumerable.Range(0,basePoints.Length).Where(index=>basePoints[index]==Vector3.Zero)
                    .Select(index=>(shapePoints[index]-basePoints[index]).Z).ToArray();
                distinctShapes=offsets.Count(value=>Math.Abs(value-.2f)<.001f)>=2&&offsets.Any(value=>Math.Abs(value-.4f)<.001f);
            }
            Check(distinctShapes,"Face provenance retains different shape offsets at coincident same-UV corners");
            using(var weightedSession=new KiwiModelSession())
            {
                var rig=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),is_skeleton=true};
                KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"First");
                KiwiRigMath.add_bone(rig,Vector3.Right,Vector3.Right+Vector3.Up,-1,"Second");
                string firstBone=rig.bones[0]["id"].AsString(),secondBone=rig.bones[1]["id"].AsString();
                var boneIndices=new int[24];boneIndices[4*4]=1;
                var boneWeights=new float[24];for(int vertex=0;vertex<6;vertex++)boneWeights[vertex*4]=1;
                var binding=new KiwiRigBinding {source_mesh=ambiguous,bone_ids=new[]{firstBone,secondBone},
                    indices=new(){boneIndices},weights=new(){boneWeights}};
                binding.vertex_influence_locks[new Vector2I(0,4)]=new[]{secondBone};
                var weightedTopology=KiwiModelMesh.from_mesh(ambiguous);
                var weightedItem=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),mesh=weightedTopology,
                    geometry_source=ambiguous,surface_materials=materials,binding=binding,skeleton_id=rig.id,
                    skin=binding.make_skin(rig),skin_mesh=binding.render_mesh()};
                weightedItem.geometry_source_hash=GD.Hash(new Godot.Collections.Array {weightedTopology.vertices,weightedTopology.faces,weightedTopology.uv,weightedTopology.materials,weightedTopology.corner_colors});
                weightedSession.document.components.Add(rig);weightedSession.document.components.Add(weightedItem);
                weightedSession.selected.Add(weightedItem.id);weightedSession.mode="Face";weightedSession.elements=new[]{0};
                bool weightedCopied=weightedSession.duplicate_faces(false);
                var output=weightedSession.document.component(weightedItem.id)!;
                Check(weightedCopied&&output.binding!=null&&output.binding.indices[0][4*4]==1&&
                    output.binding.vertex_influence_locks.ContainsKey(new Vector2I(0,4)),
                    "Duplicating a same-UV seam preserves distinct bone weights and locked influences: "+weightedSession.last_edit_error);
            }
        }
        foreach(var material in materials)material.Dispose();
    }

    private void Run()
    {
        string path = $"user://model_geometry_{ActorData.new_id()}.tres";
        try
        {
            foreach (string kind in KiwiModelPrimitives.shapes())
            {
                using var mesh = KiwiModelPrimitives.create(kind);
                Check(Valid(mesh), "Valid editable primitive " + kind);
                using var baked = mesh.render_mesh();
                Check(baked.GetSurfaceCount() > 0, "Primitive renders " + kind);
            }
            foreach(var (kind,key,value) in new[] {
                ("Arch","inner_ratio",.00001), ("Arch","inner_ratio",.99), ("Torus","torus_inner_ratio",0.0),
                ("Pipe","hole",0.0), ("Pipe","hole",10000.0), ("Gear","hole",10000.0),
                ("Gear","tooth_depth",0.0), ("Gear","hub_height",1.0),
                ("Rounded box","radius",0.0), ("Rounded box","radius",10000.0), ("Stairs","steps",64.0) })
            {
                var settings=KiwiModelPrimitives.defaults(kind);settings[key]=value;
                using var shape=KiwiModelPrimitives.create(kind,settings);
                var directed=new System.Collections.Generic.Dictionary<(int,int),int>();
                foreach(var face in shape.faces)for(int corner=0;corner<face.Length;corner++)
                {
                    int from=face[corner],to=face[(corner+1)%face.Length];
                    var edge=(Math.Min(from,to),Math.Max(from,to));
                    directed[edge]=directed.GetValueOrDefault(edge)+(from<to?1:-1);
                }
                Check(Valid(shape)&&Closed(shape)&&directed.Values.All(winding=>winding==0),
                    $"{kind} remains closed and consistently wound at {key}={value}");
            }
            var solidArchSettings=KiwiModelPrimitives.defaults("Arch");solidArchSettings["inner_ratio"]=0.0;
            using(var solidArch=KiwiModelPrimitives.create("Arch",solidArchSettings))
                Check(Valid(solidArch)&&Closed(solidArch),"Zero-inner-radius arch is a closed solid without degenerate faces");
            using var box = KiwiModelPrimitives.box(Vector3.One * 2);
            TestTopology(box);
            TestImportedMaterialRemap();
            TestImportedMaterialLods();
            TestNativeRigidMaterials();
            TestNativeWeightedMaterials();
            TestCoincidentMaterialAssignments();
            TestCoincidentMaterialAttributes();
            TestSplitWeightSelection();
            TestSavedNativeMaterialRecovery();
            TestNativeSeamMaterialWeights();
            TestNativeCoincidentAttributes();
            TestExtrudedCornerColors();
            TestImportedVertexNormals();
            TestImportedCornerNormals();
            TestModifierBlendShapes();
            TestSmoothModifierBlendShapes();
            TestModifierArrayLods();
            TestShapePicking();
            TestModifierDeformationBasis();
            TestEdgeSelection();
            TestEdgeExtrusion();
            TestEdgeBridge();
        TestImportedBridgeSeams();
        TestImportedWeldShapes();
            TestEdgeCollapseAndSlide();
            TestTrianglePairs();
            TestSolidifyBoundaryMaterials();
            TestSubdivisionLimitAtomicity();
            TestModifierFailures();
            TestScaledOrientationMatching();
            TestWorldDimensionMatching();
            TestAlignmentPendingGesture();
            TestHierarchyAlignmentBounds();
            TestSurfacePlacementSupport();
            TestRigidGestureConversion();
            TestNearestRetopologySurface();
            TestPosedRetopologyReference();
            TestRetopologyBoundaryChain();
            TestRetopologyExistingVertexSplit();
            TestImportedSurfaceProtection();
            TestVoxelRemeshScale();
            TestSurfaceSketch();
            TestMultipleHoleCap();
            TestNestedHoleCap();
            TestCatmullClark();
            TestConnectVertices();
            TestComponentAlignment();
            TestSmallParentGrouping();
            TestJoinSafety();
            TestSeparateSafety();
            TestSeparateBlendShapes();
            TestExtrudedShapeSeam();
            TestEdgeConnectMaterials();
            TestTangentialRelax();
            TestImmediateBoolean();
            using var tube = KiwiModelPrimitives.create("Tube");
            Check(Closed(tube) && Valid(tube) && tube.faces.Count == 146,
                "Tube has closed polygon caps and twelve smoothly swept rings");
            Check(tube.normal(tube.faces.Count - 2).Dot(Vector3.Down) > .99f,
                "The start cap points away from the path");
            using var torus = KiwiModelPrimitives.create("Torus");
            using var openSurface = new KiwiModelMesh
            {
                vertices = new[]
                {
                    new Vector3(-1, -1, 0), new Vector3(1, -1, 0),
                    new Vector3(1, 1, 0), new Vector3(-1, 1, 0)
                }
            };
            openSurface.add_face(new[] { 0, 1, 2, 3 });
            using var openCut = KiwiModelGeometry.clip_plane(openSurface, Vector3.Right, 0);
            Check(!openCut.GetMeta("clip_plane_cap_complete").AsBool() &&
                openCut.GetMeta("clip_plane_cap_error").AsString().Contains("open endpoint"),
                "Open cut boundaries report why they cannot be capped instead of appearing complete");
            using var cutTorus = KiwiModelGeometry.clip_plane(torus, Vector3.Up, 0);
            var capFaces = cutTorus.GetMeta("clip_plane_faces").AsInt32Array();
            Vector3 capU = Vector3.Up.Cross(Vector3.Right).Normalized();
            Vector3 capV = Vector3.Up.Cross(capU).Normalized();
            bool holeFilled = capFaces.Any(index =>
            {
                int[] face = cutTorus.faces[index];
                return face.Length == 3 && Geometry2D.IsPointInPolygon(Vector2.Zero,
                    face.Select(vertex => new Vector2(cutTorus.vertices[vertex].Dot(capU),
                        cutTorus.vertices[vertex].Dot(capV))).ToArray());
            });
            Check(Closed(cutTorus) && Valid(cutTorus) && cutTorus.GetMeta("clip_plane_cap_complete").AsBool() &&
                capFaces.Length > 0 && !holeFilled,
                "Plane cutting validates a complete torus annulus cap and preserves its central hole");
            TestModifiers(box);
            TestDocument(path, box);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
            GD.Print($"MODEL_GEOMETRY checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private void TestSurfaceSketch()
    {
        foreach (float size in new[] { 1f, 1e-9f })
        {
            var outline = ModelSketchSolid.Outline(new[] { Vector2.Zero, Vector2.Right * size,
                Vector2.One * size, Vector2.Down * size, Vector2.Zero });
            if (outline == null) { Check(false, $"A {size:g} surface sketch produces an outline"); continue; }
            using var solid = ModelSketchSolid.Prism(outline, size);
            Check(outline.Length == 4 && solid.vertices.Length == 8 && solid.faces.Count == 6 && solid.validate().Length == 0,
                $"A {size:g} surface sketch produces an editable closed prism");
        }
        Check(ModelSketchSolid.Outline(new[] { Vector2.Zero, Vector2.One, Vector2.Right, Vector2.Down }) == null,
            "A self-crossing surface sketch is rejected");
    }

    private void TestVoxelRemeshScale()
    {
        using(var sheet=new KiwiModelMesh { vertices=new[]{Vector3.Zero,Vector3.Right,Vector3.Up} })
        {
            sheet.add_face(new[]{0,1,2});
            var result=new ModelVoxelRemesh().Build(sheet,16);
            using var shell=result.Mesh as KiwiModelMesh;
            Check(shell!=null&&Valid(shell)&&Closed(shell),"Voxel Remesh thickens a single open triangle into a closed shell: "+result.Error);
        }
        foreach (float size in new[] { 1f, 1e-9f })
        {
            using var mesh=KiwiModelPrimitives.box(Vector3.One*size);
            var result=new ModelVoxelRemesh().Build(mesh,16);
            if (result.Mesh is not KiwiModelMesh remeshed)
            {
                Check(false,$"Voxel remeshing accepts a {size:g} sized mesh: {result.Error}");
                continue;
            }
            using (remeshed)
                Check(result.Error.Length==0&&Valid(remeshed)&&remeshed.vertices.All(vertex=>vertex.IsFinite()),
                    $"Voxel remeshing produces valid finite geometry at size {size:g}: {result.Error}");
        }
    }

    private void TestShapePicking()
    {
        var mirrored = ModelViewportTransforms.MirrorShapeEdit(new Vector3(1, 0, 0), new Vector3(1.3f, .2f, 0), new Vector3(-1, 0, 0), 0);
        Check(mirrored.IsEqualApprox(new Vector3(-1.3f, .2f, 0)) &&
            ModelViewportTransforms.MirrorShapeEdit(Vector3.Right, Vector3.Right, Vector3.Left, 0) == Vector3.Left,
            "Symmetry mirrors a shape edit without changing an existing asymmetric shape");
        foreach (var mode in new[] { Mesh.BlendShapeMode.Relative, Mesh.BlendShapeMode.Normalized })
        {
            using var mesh = new ArrayMesh { BlendShapeMode = mode }; mesh.AddBlendShape("Move");
            using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            Vector3[] points = { Vector3.Zero, Vector3.Right, Vector3.Up };
            arrays[(int)Mesh.ArrayType.Vertex] = points;
            arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
            using var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = points.Select(point => mode == Mesh.BlendShapeMode.Relative
                ? Vector3.Right * 10 : point + Vector3.Right * 10).ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape });
            using var triangles = ModelViewportPicking.BuildShapeTriangles(mesh, new[] { .5f });
            bool correct = triangles != null;
            if (correct)
            {
                using var hit = triangles!.IntersectRay(new Vector3(5.25f, .25f, 1), Vector3.Forward);
                using var miss = triangles.IntersectRay(new Vector3(.25f, .25f, 1), Vector3.Forward);
                correct = hit.Count > 0 && miss.Count == 0;
            }
            Check(correct, "Viewport picking follows a " + mode + " blend shape instead of its undeformed base");
            var visual = new MeshInstance3D { Mesh = mesh };
            try
            {
                visual.SetBlendShapeValue(0, .5f);
                using var reference = ModelViewportPicking.ReferenceTriangles(visual);
                bool referenceCorrect = reference != null;
                if (referenceCorrect)
                {
                    using var hit = reference!.IntersectRay(new Vector3(5.25f, .25f, 1), Vector3.Forward);
                    using var miss = reference.IntersectRay(new Vector3(.25f, .25f, 1), Vector3.Forward);
                    referenceCorrect = hit.Count > 0 && miss.Count == 0;
                }
                Check(referenceCorrect, "Projection references use the displayed " + mode + " shape");
            }
            finally { visual.Free(); }
        }
    }

    private void TestSmoothModifierBlendShapes()
    {
        foreach (var mode in new[] { Mesh.BlendShapeMode.Normalized, Mesh.BlendShapeMode.Relative })
        {
            Vector3[] points = { Vector3.Zero, Vector3.Right, Vector3.Up, Vector3.Back, Vector3.Zero };
            Vector3[] offsets = { Vector3.Right, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Right };
            using var source = new ArrayMesh { BlendShapeMode = mode }; source.AddBlendShape("Expression");
            using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = points;
            arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 0, 2, 3, 0, 3, 1, 1, 3, 2 };
            using var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = points.Select((point, index) =>
                mode == Mesh.BlendShapeMode.Relative ? offsets[index] : point + offsets[index]).ToArray();
            using var sourceLods = new Settings { [10.0] = new[] { 4, 1, 2 } };
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape }, sourceLods);
            using var meshes = new ModelMeshOperations();
            using var topology = (KiwiModelMesh)meshes.from_mesh(source);
            using var item = new KiwiModelComponent { mesh = topology, geometry_source = source };
            item.geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces,
                topology.uv, topology.materials, topology.corner_colors });
            item.modifiers.Add(new Settings { ["type"] = "Smooth", ["amount"] = .5, ["count"] = 1 });
            using var geometry = new ModelGeometryOperations();
            using var expectedBase = (KiwiModelMesh)geometry.smooth_mesh(topology, .5, 1);
            using var deltaTopology = (KiwiModelMesh)meshes.copy_mesh(topology);
            deltaTopology.vertices = topology.vertices.Select(point => point == Vector3.Zero ? Vector3.Right : Vector3.Zero).ToArray();
            var expectedDeltas = ModelGeometryOperations.SmoothPositions(new ModelMeshOperations.Snapshot(deltaTopology), .5f, 1, false);
            using var result = ModelBlendShapeDeformation.Evaluate(item);
            bool preserved = result != null && result.GetBlendShapeCount() == 1;
            if (preserved)
            {
                var positions = result!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var target = result.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                preserved = positions.Length > 0 && positions.Length == target.Length;
                using var resultLods = RigBindingGeometry.SurfaceLods(result, result.Get("_surfaces").AsGodotArray(), 0, positions.Length);
                preserved &= resultLods.TryGetValue(10.0, out var lod) && lod.AsInt32Array().Length == 3;
                if (preserved)
                {
                    var indices = lod.AsInt32Array();
                    for (int corner = 0; corner < indices.Length; corner++)
                    {
                        int originalIndex = Array.FindIndex(topology.vertices, point => point == points[corner]);
                        preserved &= originalIndex >= 0 && indices[corner] >= 0 && indices[corner] < positions.Length &&
                            positions[indices[corner]].IsEqualApprox(expectedBase.vertices[originalIndex]);
                    }
                }
                for (int vertex = 0; preserved && vertex < positions.Length; vertex++)
                {
                    int index = Array.FindIndex(expectedBase.vertices, point => point.IsEqualApprox(positions[vertex]));
                    Vector3 delta = mode == Mesh.BlendShapeMode.Relative ? target[vertex] : target[vertex] - positions[vertex];
                    preserved = index >= 0 && delta.IsEqualApprox(expectedDeltas[index]);
                }
            }
            Check(preserved, "Smooth modifier applies the same neighbor weights to " + mode + " shape targets");
            using var reversedTopology = (KiwiModelMesh)meshes.copy_mesh(topology);
            ModelFaceWindingOperations.Flip(reversedTopology);
            using var shading = new ModelImportedShading();
            using var reversed = shading.rebuild(source, reversedTopology, true);
            bool reversedLod = reversed != null;
            if (reversedLod)
            {
                var vertices = reversed!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                using var lods = RigBindingGeometry.SurfaceLods(reversed, reversed.Get("_surfaces").AsGodotArray(), 0, vertices.Length);
                reversedLod = lods.TryGetValue(10.0, out var lodValue) && lodValue.AsInt32Array().Length == 3;
                if (reversedLod)
                {
                    var indices = lodValue.AsInt32Array();
                    reversedLod = vertices[indices[0]].IsEqualApprox(points[0]) &&
                        vertices[indices[1]].IsEqualApprox(points[2]) && vertices[indices[2]].IsEqualApprox(points[1]);
                }
            }
            Check(reversedLod, "Reversing an imported mesh also reverses its LOD triangle winding");
            using var mixedTopology = (KiwiModelMesh)meshes.copy_mesh(topology);
            ModelFaceWindingOperations.Flip(mixedTopology, new System.Collections.Generic.HashSet<int> { 0 });
            using var mixed = shading.rebuild(source, mixedTopology, true);
            bool mixedLod = mixed != null;
            if (mixedLod)
            {
                var vertices = mixed!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                using var lods = RigBindingGeometry.SurfaceLods(mixed, mixed.Get("_surfaces").AsGodotArray(), 0, vertices.Length);
                mixedLod = lods.TryGetValue(10.0, out var lodValue) && lodValue.AsInt32Array().Length == 3;
                if (mixedLod)
                {
                    var indices = lodValue.AsInt32Array();
                    mixedLod = vertices[indices[0]].IsEqualApprox(points[0]) &&
                        vertices[indices[1]].IsEqualApprox(points[2]) && vertices[indices[2]].IsEqualApprox(points[1]);
                }
            }
            Check(mixedLod, "A LOD triangle matching a flipped face follows that face's winding");
            using var openSource = new ArrayMesh { BlendShapeMode = mode }; openSource.AddBlendShape("Expression");
            using var openArrays = arrays.Duplicate(true);
            openArrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 0, 2, 3, 0, 3, 1 };
            using var openLods = new Settings { [10.0] = new[] { 1, 2, 3 } };
            openSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, openArrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape }, openLods);
            using var openTopology = (KiwiModelMesh)meshes.from_mesh(openSource);
            ModelFaceWindingOperations.Flip(openTopology, new System.Collections.Generic.HashSet<int> { 0 });
            using var ambiguousLod = shading.rebuild(openSource, openTopology, true);
            Check(ambiguousLod == null, "A mixed-winding LOD without a matching source face is rejected safely");
            using var seamSource = new ArrayMesh { BlendShapeMode = mode }; seamSource.AddBlendShape("Expression");
            arrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.One };
            seamSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape }, sourceLods);
            using var settings = new Settings { ["count"] = 1 };
            using var rejected = ModelBlendShapeDeformation.Smooth(seamSource, topology, expectedBase, settings, .5f);
            Check(rejected == null, "A LOD-only UV seam is not incorrectly remapped to a different corner");
        }
    }

    private void TestModifierArrayLods()
    {
        using var source = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Relative };
        source.AddBlendShape("Expression");
        using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        arrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Back, Vector3.Back, Vector3.Back };
        arrays[(int)Mesh.ArrayType.Tangent] = new float[] { 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1 };
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 0, 2, 1 };
        using var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Forward, Vector3.Forward, Vector3.Forward };
        shape[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Back, Vector3.Back, Vector3.Back };
        shape[(int)Mesh.ArrayType.Tangent] = new float[] { 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1 };
        using var sourceLods = new Settings { [10.0] = new[] { 0, 1, 2 } };
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
            new Godot.Collections.Array<Godot.Collections.Array> { shape }, sourceLods);
        using var settings = new Settings { ["count"] = 4 };
        using var result = ModelBlendShapeDeformation.RadialArray(source, settings, 1, 2);
        bool preserved = result != null;
        if (preserved)
        {
            using var lods = RigBindingGeometry.SurfaceLods(result!, result!.Get("_surfaces").AsGodotArray(), 0, 12);
            var vertices = result.SurfaceGetArrays(0);
            var tangent = vertices[(int)Mesh.ArrayType.Tangent].AsFloat32Array();
            var normal = vertices[(int)Mesh.ArrayType.Normal].AsVector3Array();
            var basis = new Basis(Vector3.Up, Mathf.Pi / 2);
            preserved = lods.TryGetValue(10.0, out var lod) && lod.AsInt32Array().Length == 12 &&
                lod.AsInt32Array()[3] == 3 && normal[3].DistanceTo(basis * Vector3.Back) < .001f &&
                new Vector3(tangent[12], tangent[13], tangent[14]).DistanceTo(basis * Vector3.Right) < .002f;
        }
        Check(preserved, "Radial shape arrays retain and rotate shading frames and every LOD");
    }

    private void TestModifierBlendShapes()
    {
        using (var plain = new ArrayMesh())
        {
            var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
            arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
            var uv2 = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
            arrays[(int)Mesh.ArrayType.TexUV2] = uv2;
            plain.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            using var meshes = new ModelMeshOperations();
            using var topology = (KiwiModelMesh)meshes.from_mesh(plain);
            using var item = new KiwiModelComponent { mesh = topology, geometry_source = plain };
            item.geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces,
                topology.uv, topology.materials, topology.corner_colors });
            item.modifiers.Add(new Settings { ["type"] = "Twist", ["axis"] = 1, ["amount"] = 45.0, ["enabled"] = true });
            using var result = ModelBlendShapeDeformation.Evaluate(item);
            Check(result != null && result.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array().SequenceEqual(uv2),
                "Twisting an imported mesh without blend shapes preserves its secondary UVs");
            using var importer = new RigBindingImport();
            using var bindingSource = importer.source(item);
            Check(bindingSource != null && bindingSource.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array().SequenceEqual(uv2),
                "Rig binding retains secondary UVs from an imported twisted mesh");
        }
        foreach (var mode in new[] { Mesh.BlendShapeMode.Normalized, Mesh.BlendShapeMode.Relative })
        {
            using var source = new ArrayMesh { BlendShapeMode = mode };
            source.AddBlendShape("Expression");
            Vector3[] points = { Vector3.Zero, Vector3.Right, Vector3.Up };
            Vector3[] offsets = { new(.2f, .1f, 0), new(.1f, .2f, 0), new(.05f, .1f, 0) };
            var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = points; arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
            var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = points.Select((point, index) => mode == Mesh.BlendShapeMode.Relative
                ? offsets[index] : point + offsets[index]).ToArray();
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, new Godot.Collections.Array<Godot.Collections.Array> { shape });
            using var meshes = new ModelMeshOperations();
            using var topology = (KiwiModelMesh)meshes.from_mesh(source);
            using var item = new KiwiModelComponent { mesh = topology, geometry_source = source };
            item.geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces, topology.uv,
                topology.materials, topology.corner_colors });
            item.modifiers.Add(new Settings { ["type"] = "Twist", ["axis"] = 1, ["amount"] = 45.0, ["enabled"] = true });
            using var evaluated = ModelBlendShapeDeformation.Evaluate(item);
            bool matches = evaluated != null && evaluated.GetBlendShapeCount() == 1;
            if (matches)
            {
                var baseVertices = evaluated!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var shapeVertices = evaluated.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                Aabb bounds = meshes.bounds(topology);
                for (int i = 0; i < points.Length; i++)
                {
                    var expected = ModelModifiers.DeformPosition("Twist", points[i] + offsets[i], 1, 45, bounds);
                    var actual = mode == Mesh.BlendShapeMode.Relative ? baseVertices[i] + shapeVertices[i] : shapeVertices[i];
                    matches &= actual.IsEqualApprox(expected);
                }
            }
            Check(matches, "Twist preserves imported " + mode + " blend-shape positions");
            using var importer = new RigBindingImport();
            using var bindingSource = importer.source(item);
            Check(bindingSource is ArrayMesh rigSource && rigSource.GetBlendShapeCount() == 1,
                "Rigging consumes the shape-preserving " + mode + " modifier result");
            item.modifiers.Clear();
            Vector3 step = new(2, 3, -1);
            item.modifiers.Add(new Settings { ["type"] = "Linear array", ["count"] = 3, ["custom_step_enabled"] = true,
                ["custom_step"] = step, ["enabled"] = true });
            using var arraySource = importer.source(item) as ArrayMesh;
            bool arrayPreserved = arraySource != null && arraySource.GetBlendShapeCount() == 1;
            if (arrayPreserved)
            {
                var baseVertices = arraySource!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var indices = arraySource.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array();
                var target = arraySource.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                arrayPreserved = baseVertices.Length == 9 && target.Length == 9 && indices.Length == 9;
                for (int copy = 0; arrayPreserved && copy < 3; copy++)
                    for (int vertex = 0; vertex < 3; vertex++)
                    {
                        int at = copy * 3 + vertex;
                        Vector3 expected = points[vertex] + offsets[vertex] + step * copy;
                        Vector3 actual = mode == Mesh.BlendShapeMode.Relative ? baseVertices[at] + target[at] : target[at];
                        arrayPreserved &= baseVertices[at].IsEqualApprox(points[vertex] + step * copy) &&
                            actual.IsEqualApprox(expected) && indices[at] == at;
                    }
            }
            Check(arrayPreserved, "Linear arrays retain " + mode + " blend-shape targets for rig binding");
            foreach (bool rotateCopies in new[] { false, true })
            {
                item.modifiers.Clear();
                Vector3 center = new(.5f, .3f, 0);
                item.modifiers.Add(new Settings { ["type"] = "Radial array", ["axis"] = 1, ["amount"] = 2.0,
                    ["count"] = 4, ["center"] = center, ["rotate_copies"] = rotateCopies, ["enabled"] = true });
                using var radial = importer.source(item) as ArrayMesh;
                bool radialPreserved = radial != null && radial.GetBlendShapeCount() == 1;
                if (radialPreserved)
                {
                    var baseVertices = radial!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var target = radial.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var basis = new Basis(Vector3.Up, Mathf.Pi / 2);
                    var transform = new Transform3D(rotateCopies ? basis : Basis.Identity, center + basis * (Vector3.Right * 2 - center));
                    radialPreserved = baseVertices.Length == 12 && target.Length == 12;
                    for (int vertex = 0; radialPreserved && vertex < 3; vertex++)
                    {
                        int at = 3 + vertex;
                        Vector3 actual = mode == Mesh.BlendShapeMode.Relative ? baseVertices[at] + target[at] : target[at];
                        radialPreserved &= baseVertices[at].IsEqualApprox(transform * points[vertex]) &&
                            actual.IsEqualApprox(transform * (points[vertex] + offsets[vertex]));
                    }
                }
                Check(radialPreserved, "Radial arrays retain " + mode + " blend shapes with rotate copies " + rotateCopies);
            }
            item.modifiers.Add(new Settings { ["type"] = "Subdivision", ["enabled"] = true });
            Check(importer.source(item) == null, "Rigging refuses unsupported modifier stacks instead of losing blend shapes");
            item.modifiers.Clear();
            item.modifiers.Add(new Settings { ["type"] = "Mirror", ["axis"] = 0, ["plane_offset"] = -1.0,
                ["bisect"] = false, ["enabled"] = true });
            using var mirrorResult = importer.source(item) as ArrayMesh;
            bool mirrorPreserved = mirrorResult != null && mirrorResult.GetBlendShapeCount() == 1;
            if (mirrorPreserved)
            {
                using var mirrorArrays = mirrorResult!.SurfaceGetArrays(0);
                var baseVertices = mirrorArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var indices = mirrorArrays[(int)Mesh.ArrayType.Index].AsInt32Array();
                var target = mirrorResult.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                mirrorPreserved = baseVertices.Length == 6 && target.Length == 6 && indices.SequenceEqual(new[] { 0, 1, 2, 3, 5, 4 });
                for (int vertex = 0; mirrorPreserved && vertex < 3; vertex++)
                {
                    var point = points[vertex] + offsets[vertex];
                    var expected = new Vector3(-2 - point.X, point.Y, point.Z);
                    var actual = mode == Mesh.BlendShapeMode.Relative ? baseVertices[vertex + 3] + target[vertex + 3] : target[vertex + 3];
                    mirrorPreserved &= actual.IsEqualApprox(expected);
                }
            }
            Check(mirrorPreserved, "Non-bisecting mirror preserves " + mode + " shape targets and winding for rig binding");
            item.modifiers[0]["bisect"] = true;
            using var uncutMirror = importer.source(item) as ArrayMesh;
            Check(uncutMirror != null && uncutMirror.GetBlendShapeCount() == 1,
                "Default bisect mirror preserves " + mode + " shapes when no geometry is cut");
            item.modifiers[0]["bisect"] = false;
            item.modifiers[0]["plane_offset"] = 0.0;
            Check(importer.source(item) == null, "A mirror requiring a welded seam does not discard shape targets");
        }
        {
            using var source = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized }; source.AddBlendShape("Expression");
            Vector3[] points = { new(1, 0, 0), new(2, 0, 0), new(1, 1, 0),
                new(-1, 0, 0), new(-2, 0, 0), new(-1, 1, 0) };
            var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = points; arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 3, 4, 5 };
            var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = points.Select(point => point + Vector3.Up * .2f).ToArray();
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape });
            using var meshes = new ModelMeshOperations();
            using var topology = (KiwiModelMesh)meshes.from_mesh(source);
            using var component = new KiwiModelComponent { mesh = topology, geometry_source = source,
                geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces,
                    topology.uv, topology.materials, topology.corner_colors }) };
            component.modifiers.Add(new Settings { ["type"] = "Mirror", ["axis"] = 0, ["bisect"] = true });
            using var mirrored = ModelBlendShapeDeformation.Evaluate(component);
            bool preserved = mirrored != null && mirrored.GetBlendShapeCount() == 1;
            if (preserved)
            {
                using var surface = mirrored!.SurfaceGetArrays(0);
                var vertices = surface[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var target = mirrored.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                preserved = vertices.Length == 6 && target.Length == 6 &&
                    vertices.All(point => Math.Abs(point.X) >= 1) &&
                    vertices.Select((point, index) => target[index].IsEqualApprox(point + Vector3.Up * .2f)).All(value => value);
            }
            Check(preserved, "Bisect mirror retains imported shapes when removing disconnected geometry");
        }
        foreach (var mode in new[] { Mesh.BlendShapeMode.Normalized, Mesh.BlendShapeMode.Relative })
        {
            using var box = new BoxMesh(); using var arrays = box.SurfaceGetArrays(0);
            arrays[(int)Mesh.ArrayType.TexUV2] = arrays[(int)Mesh.ArrayType.TexUV];
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            using var source = new ArrayMesh { BlendShapeMode = mode }; source.AddBlendShape("Expression");
            var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = vertices.Select(point => mode == Mesh.BlendShapeMode.Relative
                ? new Vector3(point.X * .4f,.2f,0) : new Vector3(point.X * 1.4f,point.Y + .2f,point.Z)).ToArray();
            foreach (var channel in new[] { Mesh.ArrayType.Normal, Mesh.ArrayType.Tangent })
                if (arrays[(int)channel].VariantType != Variant.Type.Nil) shape[(int)channel] = arrays[(int)channel];
            var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            for (int surface = 0; surface < 2; surface++)
            {
                var splitArrays = arrays.Duplicate();
                splitArrays[(int)Mesh.ArrayType.Index] = indices.Where((_, index) => index / 3 % 2 == surface).ToArray();
                source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, splitArrays,
                    new Godot.Collections.Array<Godot.Collections.Array> { shape });
            }
            using var meshes = new ModelMeshOperations();
            using var topology = (KiwiModelMesh)meshes.from_mesh(source);
            using var component = new KiwiModelComponent { mesh = topology, geometry_source = source,
                geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces,
                    topology.uv, topology.materials, topology.corner_colors }) };
            component.modifiers.Add(new Settings { ["type"] = "Mirror", ["axis"] = 0, ["bisect"] = true, ["plane_offset"] = .17 });
            using var mirrored = ModelBlendShapeDeformation.Evaluate(component);
            bool preserved = mirrored != null && mirrored.GetBlendShapeCount() == 1 && mirrored.GetSurfaceCount() == 2;
            bool movingCut = false;
            for (int index = 0; preserved && index < 2; index++)
            {
                using var surface = mirrored!.SurfaceGetArrays(index);
                var points = surface[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var uv = surface[(int)Mesh.ArrayType.TexUV].AsVector2Array();
                var uv2 = surface[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
                var target = mirrored.SurfaceGetBlendShapeArrays(index)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                preserved = points.Length > 0 && target.Length == points.Length && uv.Length == uv2.Length &&
                    uv.Select((point, vertex) => point.IsEqualApprox(uv2[vertex])).All(value => value);
                for(int vertex=0;preserved && vertex<points.Length;vertex++)
                {
                    Vector3 point=points[vertex];Vector3 actual=mode==Mesh.BlendShapeMode.Relative?point+target[vertex]:target[vertex];
                    bool seam=Math.Abs(point.X-.17f)<.0001f;
                    float expectedX=seam?.17f:point.X<.17f?point.X*1.4f:.34f-(.34f-point.X)*1.4f;
                    preserved=actual.IsFinite()&&Math.Abs(actual.X-expectedX)<.001f &&
                        (seam||actual.DistanceTo(new Vector3(expectedX,point.Y+.2f,point.Z))<.001f);
                    if(seam&&point.DistanceTo(new Vector3(.17f,.17f,.5f))<.001f)
                        movingCut |= Math.Abs(actual.Y-(.17f/1.4f+.2f))<.001f;
                }
            }
            Check(preserved && movingCut, "Off-center mirror cuts follow moving " + mode + " shape edges");
        }
        {
            using var donor = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized };
            donor.AddBlendShape("Weighted edge");
            Vector3[] positions = { Vector3.Zero, Vector3.Right * 4, Vector3.Up };
            var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = positions;
            arrays[(int)Mesh.ArrayType.TexUV2] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down };
            var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right * 4 + Vector3.Up * 4, Vector3.Up };
            donor.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape });
            using var target = new ArrayMesh();
            var targetArrays = new Godot.Collections.Array(); targetArrays.Resize((int)Mesh.ArrayType.Max);
            targetArrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Right, Vector3.Right * 4, Vector3.Up };
            target.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, targetArrays);
            using var rebuilt = ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(donor, target, new[] { 0 },
                new[] { new[] { new[] { 0, 1 }, new[] { 1 }, new[] { 2 } } }, true);
            bool weighted = rebuilt != null;
            if (weighted)
            {
                var points = rebuilt!.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                using var surface = rebuilt.SurfaceGetArrays(0);
                var uv = surface[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
                weighted = points.Length == 3 && uv.Length == 3 && points[0].IsEqualApprox(new Vector3(1, 1, 0)) &&
                    Math.Abs(uv[0].X - .25f) < .001f;
            }
            Check(weighted, "Off-center generated edge vertices interpolate imported shape data and secondary UVs");
            using var nonCrossing = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized };
            nonCrossing.AddBlendShape("No intersection");
            var closedShape = new Godot.Collections.Array(); closedShape.Resize((int)Mesh.ArrayType.Max);
            closedShape[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right * .5f, Vector3.Up };
            nonCrossing.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { closedShape });
            using var rejected = ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(nonCrossing, target, new[] { 0 },
                new[] { new[] { new[] { 0, 1 }, new[] { 1 }, new[] { 2 } } }, true,
                new Plane(Vector3.Right, 1), new HashSet<Vector3> { Vector3.Right });
            Check(rejected == null, "Mirror cut refuses a shape whose edge no longer crosses the plane");
        }
        {
            using var source = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized };
            source.AddBlendShape("Material mapping");
            for (int slot = 0; slot < 2; slot++)
            {
                float sign = slot == 0 ? -1 : 1;
                Vector3[] points = { new(sign, 0, 0), new(sign * 2, 0, 0), new(sign, 1, 0) };
                var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
                arrays[(int)Mesh.ArrayType.Vertex] = points; arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
                var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
                shape[(int)Mesh.ArrayType.Vertex] = points.Select(point => point + Vector3.Up * .2f).ToArray();
                source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                    new Godot.Collections.Array<Godot.Collections.Array> { shape });
            }
            using var meshes = new ModelMeshOperations();
            using var topology = (KiwiModelMesh)meshes.from_mesh(source);
            using var component = new KiwiModelComponent { mesh = topology, geometry_source = source,
                geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces,
                    topology.uv, topology.materials, topology.corner_colors }) };
            component.modifiers.Add(new Settings { ["type"] = "Mirror", ["axis"] = 0, ["bisect"] = true });
            component.modifiers.Add(new Settings { ["type"] = "Linear array", ["axis"] = 1, ["amount"] = 2.0, ["count"] = 2 });
            using var result = ModelBlendShapeDeformation.Evaluate(component);
            Check(result != null && result.GetSurfaceCount() == 1 && result.GetBlendShapeCount() == 1 &&
                result.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().SequenceEqual(new[] { 1 }),
                "Mirror and subsequent modifiers retain the original material slot after the first surface is removed");
            if(result != null)
            {
                using var red = new StandardMaterial3D { AlbedoColor = Colors.Red };
                using var blue = new StandardMaterial3D { AlbedoColor = Colors.Blue };
                component.surface_materials.Add(red); component.surface_materials.Add(blue);
                using var fallbackA = new KiwiModelComponent(); using var fallbackB = new KiwiModelComponent();
                string key = ModelBoundMaterialOverrides.ModelCacheKey("res://model.tres", "part", fallbackA);
                Check(key == ModelBoundMaterialOverrides.ModelCacheKey("res://model.tres", "part", fallbackA) &&
                    key != ModelBoundMaterialOverrides.ModelCacheKey("res://model.tres", "part", fallbackB),
                    "Scene model cache notices when the embedded fallback resource changes");
                var visual = new MeshInstance3D { Mesh = result };
                ModelBoundMaterialOverrides.Apply(visual, result, true, component.surface_materials, material => material);
                bool displayed = visual.GetSurfaceOverrideMaterial(0) == blue && result.SurfaceGetMaterial(0) != blue;
                ModelBoundMaterialOverrides.Apply(visual, result, false, component.surface_materials, material => material);
                Check(displayed && visual.GetSurfaceOverrideMaterial(0) == null,
                    "Bound material edits follow source slots without changing shared meshes and clear on unbind");
                visual.Free();
                var sceneContainer = new Node3D();
                var sceneVisual = new MeshInstance3D { Mesh = result };
                sceneContainer.AddChild(sceneVisual);
                component.binding = new KiwiRigBinding { source_mesh = result };
                ModelBoundMaterialOverrides.RefreshBoundChildren(sceneContainer, component);
                bool initialSceneMaterial = sceneVisual.GetSurfaceOverrideMaterial(0) == blue;
                component.surface_materials[1] = red;
                ModelBoundMaterialOverrides.RefreshBoundChildren(sceneContainer, component);
                Check(initialSceneMaterial && sceneVisual.GetSurfaceOverrideMaterial(0) == red,
                    "Instantiated bound models refresh changed materials using their original slots");
                component.surface_materials[1] = blue;
                component.binding = null;
                sceneContainer.Free();
                using var modifiers = new ModelModifiers();
                using var first = modifiers.apply(topology, component.modifiers[0]);
                using var applied = modifiers.apply(first, component.modifiers[1]);
                bool appliedMapping = ModelBlendShapeDeformation.RemapAppliedMaterials(component, applied, result);
                Check(appliedMapping && component.surface_materials.Count == 1 && component.surface_materials[0] == blue &&
                    applied.Get("materials").AsInt32Array().All(slot => slot == 0) &&
                    !result.HasMeta("kiwi_modifier_source_surfaces"),
                    "Applying a modifier stack compacts face and material slots together");
            }
        }
        foreach (bool movesSeam in new[] { false, true })
        {
            using var seamSource = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized }; seamSource.AddBlendShape("Seam");
            Vector3[] points = { Vector3.Zero, Vector3.Right, Vector3.Up };
            var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = points; arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
            var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = new[] { movesSeam ? Vector3.Right * .1f : Vector3.Zero,
                Vector3.Right * 1.2f, Vector3.Up };
            seamSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape });
            using var meshes = new ModelMeshOperations();
            using var topology = (KiwiModelMesh)meshes.from_mesh(seamSource);
            using var component = new KiwiModelComponent { mesh = topology, geometry_source = seamSource,
                geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces,
                    topology.uv, topology.materials, topology.corner_colors }) };
            component.modifiers.Add(new Settings { ["type"] = "Mirror", ["axis"] = 0, ["bisect"] = false });
            using var mirrored = ModelBlendShapeDeformation.Evaluate(component);
            Check((mirrored == null) == movesSeam,
                movesSeam ? "Mirror rejects shape targets that split a welded seam" :
                    "Mirror preserves shape targets fixed on a welded seam");
        }
        using var relative = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Relative };
        relative.AddBlendShape("Relative normal");
        var baseArrays = new Godot.Collections.Array(); baseArrays.Resize((int)Mesh.ArrayType.Max);
        baseArrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        baseArrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Back, Vector3.Back, Vector3.Back };
        baseArrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
        var shapeArrays = new Godot.Collections.Array(); shapeArrays.Resize((int)Mesh.ArrayType.Max);
        shapeArrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Zero, Vector3.Zero };
        shapeArrays[(int)Mesh.ArrayType.Normal] = new[] { Vector3.Right, Vector3.Right, Vector3.Right };
        relative.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, baseArrays,
            new Godot.Collections.Array<Godot.Collections.Array> { shapeArrays });
        Check(ModelBlendShapeDeformation.HasRelativeDirections(relative),
            "Relative blend-shape direction data is detected before modifier baking");
        Check(RigBindingGeometry.PreservesRelativeDirections(relative, Transform3D.Identity) &&
            RigBindingGeometry.PreservesRelativeDirections(relative, new Transform3D(Basis.FromEuler(new Vector3(.2f, .4f, .1f)) * Basis.FromScale(Vector3.One * 2), Vector3.Zero)) &&
            !RigBindingGeometry.PreservesRelativeDirections(relative, new Transform3D(Basis.FromScale(new Vector3(1, 2, 1)), Vector3.Zero)) &&
            RigBindingGeometry.PreservesRelativeDirections(relative, new Transform3D(Basis.FromScale(new Vector3(-1, 1, 1)), Vector3.Zero)),
            "Soft binding recognizes transforms that preserve relative shape directions");
        var tangentBase = baseArrays.Duplicate(true);
        tangentBase[(int)Mesh.ArrayType.Tangent] = new float[] { 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1 };
        var tangentShape = shapeArrays.Duplicate(true);
        tangentShape[(int)Mesh.ArrayType.Tangent] = new float[] { 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1 };
        relative.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, tangentBase,
            new Godot.Collections.Array<Godot.Collections.Array> { tangentShape });
        var mirror = new Transform3D(Basis.FromScale(new Vector3(-1, 1, 1)), Vector3.Zero);
        using var binding = new KiwiRigBinding { mesh_to_rig = mirror };
        binding._transform_arrays(tangentShape, true);
        Check(RigBindingGeometry.PreservesRelativeDirections(relative, mirror) &&
            tangentShape[(int)Mesh.ArrayType.Tangent].AsFloat32Array()[3] == -1,
            "Mirroring a relative shape flips tangent handedness");
    }

    private void TestModifierDeformationBasis()
    {
        var bounds = new Aabb(Vector3.Zero, Vector3.One);
        var position = new Vector3(.23f, .47f, .64f);
        var tangent = new Vector3(.4f, .6f, -.3f).Normalized();
        var normal = tangent.Cross(Vector3.Up).Normalized();
        foreach (string kind in new[] { "Twist", "Taper" }) for (int axis = 0; axis < 3; axis++)
        {
            float amount = kind == "Twist" ? 75 : .7f;
            var deformedTangent = ModelModifiers.DeformTangent(kind, position, tangent, axis, amount, bounds);
            var deformedNormal = ModelModifiers.DeformNormal(kind, position, normal, axis, amount, bounds);
            var derivative = (ModelModifiers.DeformPosition(kind, position + tangent * .0005f, axis, amount, bounds) -
                ModelModifiers.DeformPosition(kind, position, axis, amount, bounds)) / .0005f;
            Check(deformedTangent.DistanceTo(derivative) < .003f &&
                Math.Abs(deformedTangent.Normalized().Dot(deformedNormal)) < .002f,
                kind + " transforms tangents and normals consistently on axis " + axis);
        }
    }

    private void TestImportedCornerNormals()
    {
        Vector3[] expected={Vector3.Up,Vector3.Right,new Vector3(1,1,1).Normalized()};
        using var source=new ArrayMesh();
        var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[]{Vector3.Zero,Vector3.Right,Vector3.Up};
        arrays[(int)Mesh.ArrayType.Normal]=expected;
        arrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2};
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        // Godot stores normals in an octahedral encoding. Compare native
        // editable data to the decoded source, not pre-quantization floats.
        using var storedArrays=source.SurfaceGetArrays(0);
        expected=storedArrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        using var imported=KiwiModelMesh.from_mesh(source);
        using var copy=imported.copy_mesh();
        using var geometry=new ModelGeometryOperations();
        using var topologyCopy=geometry.weld(copy,.001) as KiwiModelMesh;
        string path=$"user://corner_normals_{ActorData.new_id()}.tres";
        try
        {
            bool saved=topologyCopy!=null&&ResourceSaver.Save(topologyCopy,path)==Error.Ok;
            using var reopened=saved?ResourceLoader.Load<KiwiModelMesh>(path,cacheMode:ResourceLoader.CacheMode.Ignore):null;
            using var rendered=reopened?.render_mesh();
            var actual=rendered!=null&&rendered.GetSurfaceCount()>0
                ?rendered.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Normal].AsVector3Array():Array.Empty<Vector3>();
            bool preserved=saved&&reopened!=null&&reopened.validate().Length==0&&reopened.corner_normals.Count==1&&
                reopened.corner_normals[0].SequenceEqual(expected)&&actual.Length==expected.Length&&
                expected.All(normal=>actual.Any(value=>value.Dot(normal)>.999999f));
            Check(preserved&&topologyCopy!.corner_normals[0].SequenceEqual(expected),
                "Imported custom corner normals survive a topology pass, copy, save/reopen and preview rendering");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void TestConnectVertices()
    {
        Check(ModelViewportPicking.IntersectsRay(new Aabb(new Vector3(.99f,-1,-1.01e13f),new Vector3(.02f,2,2e11f)),
            Vector3.Zero,new Vector3(1e-13f,0,-1))&&
            !ModelViewportPicking.IntersectsRay(new Aabb(new Vector3(1,-1,-2),new Vector3(1,2,1)),Vector3.Zero,Vector3.Forward),
            "Viewport bounds picking handles shallow rays without accepting parallel misses");
        var clippedRay=Vector3.Zero;var behindRay=Vector3.Zero;
        Check(ModelViewportPicking.ClipRayToNearPlane(ref clippedRay,Vector3.Forward,Transform3D.Identity,.1f)&&
              Math.Abs(clippedRay.Z+.1f)<.00001f&&
              !ModelViewportPicking.ClipRayToNearPlane(ref behindRay,Vector3.Back,Transform3D.Identity,.1f),
            "Picking starts at the near plane and rejects rays traveling away from the view");
        var selectionBox=new Rect2(0,0,10,10);
        var edgeSamples=ModelViewportPicking.SegmentBoxSamples(selectionBox,new Vector2(-5,5),new Vector2(15,5));
        Check(edgeSamples.Any(t=>Math.Abs(t-.25f)<.001f)&&edgeSamples.Any(t=>Math.Abs(t-.75f)<.001f),
            "Rectangle selection detects an edge crossing even when both ends lie outside");
        Check(ModelViewportPicking.TriangleBoxSamples(selectionBox,new Vector2(-100,-100),new Vector2(100,-100),new Vector2(0,100)).Count>0&&
            ModelViewportPicking.TriangleBoxSamples(selectionBox,new Vector2(20,20),new Vector2(30,20),new Vector2(20,30)).Count==0,
            "Rectangle selection detects a face surrounding the rectangle and rejects a separate face");
        Span<Vector3> clipped=stackalloc Vector3[4];
        int crossingCount=ModelViewportPicking.ClipTriangleToNearPlane(new Vector3(-1,0,-1),new Vector3(1,0,-1),new Vector3(0,1,1),Transform3D.Identity,.1f,clipped);
        bool clippedInFront=true;for(int i=0;i<crossingCount;i++)clippedInFront&=clipped[i].IsFinite()&&clipped[i].Z<=-.09999f;
        Check(crossingCount==4&&clippedInFront&&
              ModelViewportPicking.ClipTriangleToNearPlane(Vector3.Back,Vector3.Back+Vector3.Right,Vector3.Back+Vector3.Up,Transform3D.Identity,.1f,clipped)==0&&
              ModelViewportPicking.ClipTriangleToNearPlane(Vector3.Forward,Vector3.Forward+Vector3.Right,Vector3.Forward+Vector3.Up,Transform3D.Identity,.1f,clipped)==3,
            "Box selection clips partially visible triangles at the camera near plane");
        var segmentStart=Vector3.Forward;var segmentEnd=Vector3.Back;
        Check(ModelViewportPicking.ClipSegmentToNearPlane(ref segmentStart,ref segmentEnd,Transform3D.Identity,.1f)&&
              Math.Abs(segmentEnd.Z+.1f)<.00001f,
            "Mesh edge selection clips a segment that crosses the camera near plane");
        Span<Vector3> depthClipped=stackalloc Vector3[5];
        int depthCount=ModelViewportPicking.ClipTriangleToDepthRange(new Vector3(0,1,-.01f),new Vector3(-1,0,-11),new Vector3(1,0,-11),Transform3D.Identity,.1f,10,depthClipped);
        bool insideDepth=true;for(int i=0;i<depthCount;i++)insideDepth&=depthClipped[i].Z<=-.09999f&&depthClipped[i].Z>=-10.00001f;
        var depthStart=new Vector3(0,0,-.01f);var depthEnd=new Vector3(0,0,-11);
        Check(depthCount>=3&&insideDepth&&ModelViewportPicking.ClipSegmentToDepthRange(ref depthStart,ref depthEnd,Transform3D.Identity,.1f,10)&&
              Math.Abs(depthStart.Z+.1f)<.00001f&&Math.Abs(depthEnd.Z+10)<.00001f,
            "Mesh selection retains geometry crossing both camera clipping planes");
        using(var placementMesh=new BoxMesh {Size=Vector3.One*2})
        using(var placementTriangles=placementMesh.GenerateTriangleMesh())
        {
            var placementTransform=new Transform3D(Basis.FromScale(new Vector3(2,3,4)),new Vector3(10,0,0));
            var placement=RigViewportGeometry.InsideMeshPoint(placementTriangles,placementTransform,
                placementTransform*Vector3.Back,Vector3.Forward);
            Check(placement.DistanceTo(placementTransform.Origin)<.001f,
                "Inside-mesh bone placement follows the displayed surface through nonuniform transforms");
        }
        var oblique=RigViewportGeometry.IntersectConstructionPlane(Vector3.Zero,new Vector3(1e-8f,0,-1),Vector3.Right,Vector3.Right);
        Check(oblique.VariantType==Variant.Type.Vector3&&oblique.AsVector3().DistanceTo(new Vector3(1,0,-1e8f))<2&&
            RigViewportGeometry.IntersectConstructionPlane(Vector3.Zero,Vector3.Forward,Vector3.Right,Vector3.Right).VariantType==Variant.Type.Nil&&
            RigViewportGeometry.IntersectConstructionPlane(Vector3.Zero,Vector3.Left,Vector3.Right,Vector3.Right).VariantType==Variant.Type.Nil,
            "Bone construction planes accept shallow forward rays and reject parallel or backward rays");
        var near=new Vector3(0,0,-1);var far=new Vector3(9,0,-9);
        Check(RigViewportGeometry.SegmentPoint(near,far,.5f,1,9,true).DistanceTo(new Vector3(.9f,0,-1.8f))<.00001f&&
              RigViewportGeometry.SegmentPoint(near,far,.5f,1,9,false).DistanceTo(near.Lerp(far,.5f))<.00001f,
            "Bone hit depth follows perspective projection and preserves orthographic interpolation");
        Check(ModelViewportPicking.ScreenWeightedPoint(near,far,near,new Vector3(.5f,.5f,0),Transform3D.Identity,true)
                .DistanceTo(new Vector3(.9f,0,-1.8f))<.00001f&&
              ModelViewportPicking.ScreenWeightedPoint(near,far,near,new Vector3(.5f,.5f,0),Transform3D.Identity,false)
                .DistanceTo(near.Lerp(far,.5f))<.00001f,
            "Mesh edge visibility samples the clicked perspective-correct position");
        using var geometry = new ModelGeometryOperations();
        using var quad = new KiwiModelMesh
        {
            vertices = new[] { Vector3.Zero, Vector3.Right, Vector3.Right + Vector3.Up, Vector3.Up }
        };
        var uv = new[] { new Vector2(.2f, .4f), new Vector2(.9f, .4f), new Vector2(.8f, .7f), new Vector2(.3f, .8f) };
        var cornerNormals=new[]{Vector3.Up,Vector3.Right,Vector3.Down,Vector3.Left};
        quad.add_face(new[] { 0, 1, 2, 3 }, uv, 2);
        quad.corner_normals.Add(cornerNormals);
        using var split = geometry.ConnectVertices(quad, 0, 2) as KiwiModelMesh;
        Check(split != null && Valid(split) && split.faces.Count == 2 && split.vertices.SequenceEqual(quad.vertices) &&
            split.materials.SequenceEqual(new[] { 2, 2 }) && split.uv[0].SequenceEqual(uv[..3]) &&
            split.uv[1].SequenceEqual(new[] { uv[2], uv[3], uv[0] }) &&
            split.corner_normals.Count==2&&split.corner_normals[0].SequenceEqual(cornerNormals[..3])&&
            split.corner_normals[1].SequenceEqual(new[]{cornerNormals[2],cornerNormals[3],cornerNormals[0]})&&
            split.normal(0).Dot(split.normal(1)) > .999f,
            "A face diagonal preserves corner UVs, custom normals, material slots, winding and vertex positions");
        // Imported shape data can be retained if the new diagonal agrees
        // with the mesh's existing rendered triangulation.
        using(var shapeQuad=new KiwiModelMesh { vertices=quad.vertices })
        {
            shapeQuad.add_face(new[]{0,1,2,3},uv,0);
            using var rendered=shapeQuad.render_mesh(new Godot.Collections.Array<Material>{new StandardMaterial3D()});
            using var arrays=rendered.SurfaceGetArrays(0);
            var positions=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            using var source=new ArrayMesh {BlendShapeMode=Mesh.BlendShapeMode.Normalized};
            source.AddBlendShape("Expression");
            using var shape=new Godot.Collections.Array();shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex]=positions.Select(position=>position+Vector3.Back*.2f).ToArray();
            shape[(int)Mesh.ArrayType.Normal]=arrays[(int)Mesh.ArrayType.Normal];
            shape[(int)Mesh.ArrayType.Tangent]=arrays[(int)Mesh.ArrayType.Tangent];
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<Godot.Collections.Array>{shape});
            using var shading=new ModelImportedShading();bool preserved=false;int[]? retainedDiagonal=null;
            foreach(var diagonal in new[]{new[]{0,2},new[]{1,3}})
            {
                using var shapedCut=geometry.ConnectVertices(shapeQuad,diagonal[0],diagonal[1]) as KiwiModelMesh;
                if(shapedCut==null)continue;
                using var rebuilt=shading.rebuild(source,shapedCut,shapedCut.smooth);
                if(rebuilt==null)continue;
                var baseVertices=rebuilt.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var shapeVertices=rebuilt.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                preserved=baseVertices.Length==shapeVertices.Length&&
                    !shapeVertices.Where((vertex,index)=>vertex.DistanceTo(baseVertices[index]+Vector3.Back*.2f)>.001f).Any();
                if(preserved){retainedDiagonal=diagonal;break;}
            }
            Check(preserved,"Connecting an existing rendered diagonal preserves imported blend-shape positions");
            if(retainedDiagonal!=null)
            foreach(bool weighted in new[]{false,true})
            using(var connectSession=new KiwiModelSession())
            {
                var topology=shapeQuad.copy_mesh();
                var component=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),mesh=topology,geometry_source=source,
                    surface_materials=new Godot.Collections.Array<Material>{new StandardMaterial3D()}};
                component.geometry_source_hash=GD.Hash(new Godot.Collections.Array{topology.vertices,topology.faces,topology.uv,topology.materials,topology.corner_colors});
                if(weighted)
                {
                    var rig=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),is_skeleton=true};
                    KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Bone");
                    string bone=rig.bones[0]["id"].AsString();
                    var weights=new float[positions.Length*4];for(int i=0;i<positions.Length;i++)weights[i*4]=1;
                    var binding=new KiwiRigBinding{source_mesh=source,bone_ids=new[]{bone},indices=new(){new int[weights.Length]},weights=new(){weights}};
                    component.binding=binding;component.skeleton_id=rig.id;component.skin=binding.make_skin(rig);component.skin_mesh=binding.render_mesh();
                    connectSession.document.components.Add(rig);
                }
                connectSession.document.components.Add(component);connectSession.selected.Add(component.id);
                connectSession.mode="Vertex";connectSession.elements=retainedDiagonal;
                string error=connectSession.edit_mesh("Connect vertices");
                var connectedItem=connectSession.document.component(component.id);
                Check(error.Length==0&&connectedItem?.geometry_source is ArrayMesh connected&&connected.GetBlendShapeCount()==1&&
                    (!weighted||connectedItem.binding!=null&&connectedItem.skin_mesh!=null),
                    $"The {(weighted?"skinned":"unbound")} imported mesh connects vertices without losing shape data: "+error);
            }
        }
        using(var plainSource=new ArrayMesh())
        using(var deleteSession=new KiwiModelSession())
        {
            for(int surface=0;surface<2;surface++)
            {
                using var surfaceArrays=new GArray();surfaceArrays.Resize((int)Mesh.ArrayType.Max);
                surfaceArrays[(int)Mesh.ArrayType.Vertex]=new[]{new Vector3(surface*3,0,0),new Vector3(surface*3+1,0,0),new Vector3(surface*3,1,0)};
                surfaceArrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down};
                surfaceArrays[(int)Mesh.ArrayType.TexUV2]=new[]{new Vector2(.2f*surface,.1f),new Vector2(.2f*surface+.1f,.2f),new Vector2(.2f*surface,.3f)};
                surfaceArrays[(int)Mesh.ArrayType.Color]=new[]{Colors.Red,Colors.Green,Colors.Blue};
                plainSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,surfaceArrays);
            }
            var topology=KiwiModelMesh.from_mesh(plainSource);
            var plainItem=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),mesh=topology,geometry_source=plainSource,
                surface_materials=new Godot.Collections.Array<Material>{new StandardMaterial3D(),new StandardMaterial3D()}};
            plainItem.geometry_source_hash=GD.Hash(new GArray{topology.vertices,topology.faces,topology.uv,topology.materials,topology.corner_colors});
            deleteSession.document.components.Add(plainItem);deleteSession.selected.Add(plainItem.id);deleteSession.mode="Face";deleteSession.elements=new[]{0};
            string deleteError=deleteSession.edit_mesh("Delete");var editedItem=deleteSession.document.component(plainItem.id);
            bool attributesRetained=false;
            if(deleteError.Length==0&&editedItem?.geometry_source is ArrayMesh kept&&kept.GetSurfaceCount()==1)
            {
                using var keptArrays=kept.SurfaceGetArrays(0);
                attributesRetained=keptArrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length==3&&
                    keptArrays[(int)Mesh.ArrayType.Color].AsColorArray().Length==3&&editedItem.surface_materials.Count==1;
            }
            Check(attributesRetained,"Deleting a plain imported face preserves surviving UV2, colors, and material slots: "+deleteError);
            if(attributesRetained)
            {
                deleteSession.undo();bool restored=deleteSession.document.component(plainItem.id)?.geometry_source is ArrayMesh undoSource&&undoSource.GetSurfaceCount()==2;
                deleteSession.redo();
                Check(restored&&deleteSession.document.component(plainItem.id)?.geometry_source is ArrayMesh redoSource&&redoSource.GetSurfaceCount()==1,
                    "Undo and redo restore imported surface attributes after deleting faces");
            }
            foreach(string subdivisionMode in new[]{"Object","Vertex","Face","Edge"})
            using(var plainSubdivision=new KiwiModelSession())
            {
                var sourceTopology=KiwiModelMesh.from_mesh(plainSource);
                var subdivisionItem=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),mesh=sourceTopology,geometry_source=plainSource,
                    surface_materials=new Godot.Collections.Array<Material>{new StandardMaterial3D(),new StandardMaterial3D()}};
                subdivisionItem.geometry_source_hash=GD.Hash(new GArray{sourceTopology.vertices,sourceTopology.faces,sourceTopology.uv,sourceTopology.materials,sourceTopology.corner_colors});
                plainSubdivision.document.components.Add(subdivisionItem);plainSubdivision.selected.Add(subdivisionItem.id);
                plainSubdivision.mode=subdivisionMode;plainSubdivision.elements=subdivisionMode=="Object"?Array.Empty<int>():new[]{0};
                string subdivisionError=plainSubdivision.edit_mesh("Subdivide",0);
                var subdividedItem=plainSubdivision.document.component(subdivisionItem.id);
                bool surfaceData=subdivisionError.Length==0&&subdividedItem?.geometry_source is ArrayMesh;
                if(surfaceData&&subdividedItem!.geometry_source is ArrayMesh subdividedSource)
                    for(int surface=0;surface<subdividedSource.GetSurfaceCount();surface++)
                    {
                        using var surfaceArrays=subdividedSource.SurfaceGetArrays(surface);
                        int vertexCount=surfaceArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                        surfaceData&=surfaceArrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length==vertexCount&&
                            surfaceArrays[(int)Mesh.ArrayType.Color].AsColorArray().Length==vertexCount;
                    }
                Check(surfaceData,$"{subdivisionMode} subdivision retains plain imported secondary UVs and colors: "+subdivisionError);
                if(subdivisionMode=="Vertex"&&surfaceData)
                {
                    bool preserved=plainSubdivision.mode=="Vertex"&&subdividedItem!.mesh!.vertices.Length>sourceTopology.vertices.Length;
                    plainSubdivision.undo();
                    preserved&=plainSubdivision.mode=="Vertex"&&plainSubdivision.elements.SequenceEqual(new[]{0})&&plainSubdivision.document.component(subdivisionItem.id)!.mesh!.vertices.Length==sourceTopology.vertices.Length;
                    plainSubdivision.redo();
                    preserved&=plainSubdivision.document.component(subdivisionItem.id)!.mesh!.vertices.Length>sourceTopology.vertices.Length;
                    Check(preserved,"Vertex subdivision preserves mode and round-trips topology and selection");
                }
            }
        }
        using var concave = new KiwiModelMesh
        {
            vertices = new[] { Vector3.Zero, new Vector3(3, 0, 0), new Vector3(3, 1, 0),
                new Vector3(1, 1, 0), new Vector3(1, 3, 0), new Vector3(0, 3, 0) }
        };
        concave.add_face(new[] { 0, 1, 2, 3, 4, 5 });
        using var inside = geometry.ConnectVertices(concave, 0, 3);
        using var outside = geometry.ConnectVertices(concave, 2, 4);
        using var adjacent = geometry.ConnectVertices(concave, 0, 1);
        Check(inside != null && outside == null && adjacent == null,
            "Connect vertices accepts an internal diagonal and rejects an exterior or existing edge");

        using var box = KiwiModelPrimitives.box(Vector3.One);
        int[] side = box.faces[0];
        var edges = ModelGeometryOperations.Edges(box.faces.ToArray());
        int Edge(int a, int b) => edges.FindIndex(edge => edge.A == Math.Min(a, b) && edge.B == Math.Max(a, b));
        var result = geometry.ConnectEdges(box, Edge(side[0], side[1]), Edge(side[2], side[3]));
        using var cut = result?.Mesh as KiwiModelMesh;
        Check(cut != null && cut.vertices.Length == 10 && cut.faces.Count == 7 && Valid(cut) && Closed(cut) &&
            result!.Value.Edge >= 0 && cut.edges()[result.Value.Edge]["faces"].AsInt32Array().Length == 2,
            "Connecting two edge midpoints splits adjacent boundaries and keeps a closed mesh watertight");
        if(cut!=null)
        {
            using var provenance=geometry.ConnectEdgesProvenance(box,cut,Edge(side[0],side[1]),Edge(side[2],side[3]));
            Check(provenance.Count>0&&provenance["face_origins"].AsInt32Array().Length==cut.faces.Count&&
                provenance["vertex_origins"].AsGodotArray<int[]>().Count==cut.vertices.Length,
                "Connecting edges retains source-corner provenance across adjacent faces");
        }
    }

    private void TestTopology(KiwiModelMesh box)
    {
        using var native = new BoxMesh();
        var arrays = native.SurfaceGetArrays(0);
        var nativeVertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        var normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        float nativeWinding = (nativeVertices[indices[1]] - nativeVertices[indices[0]])
            .Cross(nativeVertices[indices[2]] - nativeVertices[indices[0]]).Dot(normals[indices[0]]);
        var triangles = box.triangles(0);
        var face = box.faces[0];
        Vector3 ModelVertex(int index) => box.vertices[face[triangles[index]]];
        float modelWinding = (ModelVertex(1) - ModelVertex(0)).Cross(ModelVertex(2) - ModelVertex(0)).Dot(box.normal(0));
        Check(Math.Sign(nativeWinding) == Math.Sign(modelWinding), "Triangle winding matches Godot BoxMesh");
        Check(box.vertices.Length == 8 && box.faces.Count == 6 && Closed(box), "Box has shared vertices and six connected faces");
        using var tinyBox=KiwiModelPrimitives.box(Vector3.One*1e-25f);
        var tinyTriangles=tinyBox.triangles(0);var tinyFace=tinyBox.faces[0];
        double tinyWinding=0;
        if(tinyTriangles.Length>=3)
        {
            Vector3 tinyA=tinyBox.vertices[tinyFace[tinyTriangles[0]]],tinyB=tinyBox.vertices[tinyFace[tinyTriangles[1]]],tinyC=tinyBox.vertices[tinyFace[tinyTriangles[2]]];
            tinyWinding=((double)tinyC.X-tinyA.X)*((double)tinyB.Y-tinyA.Y)-((double)tinyC.Y-tinyA.Y)*((double)tinyB.X-tinyA.X);
        }
        Check(Valid(tinyBox)&&tinyTriangles.Length==6&&tinyWinding*tinyBox.normal(0).Z>0,
            "Small polygon faces triangulate with correct winding without a fixed size cutoff");
        for (int index = 0; index < box.faces.Count; index++)
            Check(box.normal(index).Dot(box.center(index)) > 0, "Box face normal points outwards");
        using var inset = KiwiModelGeometry.inset(box, new[] { 0 }, .2)["mesh"].As<KiwiModelMesh>();
        Check(Valid(inset) && Closed(inset) && inset.faces.Count == 10, "Inset creates four connected rim faces");
        using var extrusionData=KiwiModelGeometry.extrude(inset, new[] { 0 }, -.5);
        using var recess = extrusionData["mesh"].As<KiwiModelMesh>();
        Check(Valid(recess) && Closed(recess) && recess.faces.Count == 14, "Negative extrusion creates a closed recess");
        int[] faceOrigins=extrusionData["face_origins"].AsInt32Array();
        Check(faceOrigins.Length==recess.faces.Count&&faceOrigins.Take(inset.faces.Count).SequenceEqual(Enumerable.Range(0,inset.faces.Count))&&
            faceOrigins.Skip(inset.faces.Count).All(face=>face==0),
            "Extrusion records the source face for every retained cap and new wall");
        int[] vertexOrigins=extrusionData["vertex_origins"].AsInt32Array();
        Check(vertexOrigins.Length==recess.vertices.Length &&
              vertexOrigins.Take(inset.vertices.Length).SequenceEqual(Enumerable.Range(0,inset.vertices.Length)) &&
              recess.faces[0].Select((vertex,index)=>vertexOrigins[vertex]==inset.faces[0][index]).All(valid=>valid),
            "Extrusion records the original vertex for every retained and generated vertex");
        using var individualData=KiwiModelGeometry.extrude(box,new[]{0,1},.2,true);
        using var individualMesh=individualData["mesh"].As<KiwiModelMesh>();
        int[] individualOrigins=individualData["face_origins"].AsInt32Array();
        Check(individualOrigins.Length==individualMesh.faces.Count&&
            individualOrigins.Take(box.faces.Count).SequenceEqual(Enumerable.Range(0,box.faces.Count))&&
            individualOrigins.Skip(box.faces.Count).Contains(0)&&individualOrigins.Skip(box.faces.Count).Contains(1)&&
            individualOrigins.Skip(box.faces.Count).All(face=>face is 0 or 1),
            "Individual face extrusion records the contributing face for every wall");
        using var smallBox=KiwiModelPrimitives.box(Vector3.One*.001f);
        using var shallow=KiwiModelGeometry.extrude(smallBox,new[]{0},.0000001)["mesh"].As<KiwiModelMesh>();
        Check(Valid(shallow)&&Closed(shallow)&&shallow.faces.Count>smallBox.faces.Count,
            "A small nonzero extrusion produces valid geometry without a fixed distance cutoff");
        using var bevel = KiwiModelGeometry.bevel(box, Array.Empty<int>(), .1);
        Check(bevel != null && Valid(bevel) && Closed(bevel) && bevel.faces.Count > 6, "Convex bevel cuts chamfer faces");
        using var oneEdgeBevel = KiwiModelGeometry.bevel(box, new[] { 0 }, .1);
        using var precisionBox=KiwiModelPrimitives.box(Vector3.One);
        using var narrowBevel=KiwiModelGeometry.bevel(precisionBox,new[] { 0 },.00001);
        float narrowDistance=narrowBevel==null?0:narrowBevel.vertices.Min(point=>point.DistanceTo(new Vector3(-.5f,-.5f,-.5f)));
        Check(narrowBevel!=null&&Valid(narrowBevel)&&Math.Abs(narrowDistance-.000014142f)<.0000003f,
            "Narrow bevels honor the requested width instead of a fixed minimum");
        using var roundedBevel=KiwiModelGeometry.bevel(precisionBox,new[] { 0 },.1,3);
        using var narrowRounded=KiwiModelGeometry.bevel(precisionBox,new[] { 0 },.00001,3);
        Check(roundedBevel!=null&&narrowRounded!=null&&roundedBevel.faces.Count==9&&narrowRounded.faces.Count==9&&
            Closed(roundedBevel)&&Closed(narrowRounded),
            "Three bevel segments produce three strips at ordinary and narrow widths");
        using var fineRounded=KiwiModelGeometry.bevel(precisionBox,new[] { 0 },.00001,8);
        Check(fineRounded!=null&&fineRounded.faces.Count==14&&Closed(fineRounded),
            "A narrow eight-segment bevel retains every strip and remains manifold");
        using var rotatedBox=KiwiModelPrimitives.box(Vector3.One);
        var bevelRotation=new Basis(new Vector3(.2f,.7f,.4f).Normalized(),.7f);
        rotatedBox.vertices=rotatedBox.vertices.Select(point=>bevelRotation*point+new Vector3(3,-2,1)).ToArray();
        using var rotatedBevel=KiwiModelGeometry.bevel(rotatedBox,new[] { 0 },.1,3);
        Check(rotatedBevel!=null&&Closed(rotatedBevel),"Rounded bevel preserves manifold geometry on a rotated box");
        using var lowProfile=KiwiModelGeometry.bevel(precisionBox,new[] { 0 },.1,5,0);
        using var highProfile=KiwiModelGeometry.bevel(precisionBox,new[] { 0 },.1,5,1);
        Check(lowProfile!=null&&highProfile!=null&&Closed(lowProfile)&&Closed(highProfile)&&
            lowProfile.faces.Count==11&&highProfile.faces.Count==11&&!lowProfile.vertices.SequenceEqual(highProfile.vertices),
            "Bevel profile extremes retain a closed mesh");
        double CrossSectionArea(KiwiModelMesh mesh)
        {
            var points=mesh.vertices.Where(point=>Mathf.Abs(point.X+.5f)<1e-6f)
                .Select(point=>new Vector2(point.Y,point.Z)).Distinct().ToArray();
            if(points.Length<3)return 0;
            var center=points.Aggregate(Vector2.Zero,(sum,point)=>sum+point)/points.Length;
            var sorted=points.OrderBy(point=>Math.Atan2(point.Y-center.Y,point.X-center.X)).ToArray();
            double area=0;
            for(int i=0;i<sorted.Length;i++)
            {var first=sorted[i];var second=sorted[(i+1)%sorted.Length];area+=(double)first.X*second.Y-(double)first.Y*second.X;}
            return Math.Abs(area)*.5;
        }
        using var middleProfile=KiwiModelGeometry.bevel(precisionBox,new[] { 0 },.1,5,.5);
        Check(lowProfile!=null&&middleProfile!=null&&highProfile!=null&&
            Math.Abs(CrossSectionArea(lowProfile)-CrossSectionArea(middleProfile))>1e-5&&
            Math.Abs(CrossSectionArea(middleProfile)-CrossSectionArea(highProfile))>1e-5,
            "Bevel shape changes the actual cross-section, not only segment positions");
        using var concavePrism=KiwiModelPrimitives.prism(new[] { new Vector2(0,0),new Vector2(2,0),
            new Vector2(2,1),new Vector2(1,1),new Vector2(1,2),new Vector2(0,2) },1);
        bool allConcaveEdges=Closed(concavePrism);
        for(int edge=0;edge<concavePrism.edges().Count;edge++)
        {
            using var cut=KiwiModelGeometry.bevel(concavePrism,new[] { edge },.1,5,.5);
            allConcaveEdges &= cut!=null&&Closed(cut);
        }
        Check(allConcaveEdges,"Every edge of a concave prism supports a closed multi-segment bevel");
        var concaveEdges=ModelGeometryOperations.Edges(concavePrism.faces.ToArray());
        int firstEdge=-1,secondEdge=-1;
        for(int i=0;i<concaveEdges.Count&&firstEdge<0;i++)for(int j=i+1;j<concaveEdges.Count;j++)
        {
            var edgeFirst=concaveEdges[i];var edgeSecond=concaveEdges[j];
            if(edgeFirst.A==edgeSecond.A||edgeFirst.A==edgeSecond.B||edgeFirst.B==edgeSecond.A||edgeFirst.B==edgeSecond.B)continue;
            firstEdge=i;secondEdge=j;break;
        }
        using var disjointBevel=firstEdge<0?null:KiwiModelGeometry.bevel(concavePrism,new[] { firstEdge,secondEdge },.1,3);
        Check(disjointBevel!=null&&Closed(disjointBevel),"Disjoint concave edges can be beveled together without open boundaries");
        var cornerEdges=Enumerable.Range(0,concaveEdges.Count)
            .Where(index=>concaveEdges[index].A==0||concaveEdges[index].B==0).Take(3).ToArray();
        using var cornerPair=cornerEdges.Length<2?null:KiwiModelGeometry.bevel(concavePrism,cornerEdges.Take(2).ToArray(),.1,3);
        using var cornerTriple=cornerEdges.Length<3?null:KiwiModelGeometry.bevel(concavePrism,cornerEdges,.1,3);
        Check(cornerPair!=null&&cornerTriple!=null&&Closed(cornerPair)&&Closed(cornerTriple),
            "Two or three concave-prism edges meeting at a corner remain closed after beveling");
        using var wholeConcaveBevel=KiwiModelGeometry.bevel(concavePrism,Array.Empty<int>(),.05,3);
        Check(wholeConcaveBevel!=null&&Closed(wholeConcaveBevel),
            "Object-level bevel applies to every edge of a concave mesh");
        var triangulatedTopology=new ModelGeometryOperations.Topology();
        triangulatedTopology.Points.AddRange(concavePrism.vertices);
        for(int faceIndex=0;faceIndex<concavePrism.faces.Count;faceIndex++)
        {
            var triangleFace=concavePrism.faces[faceIndex];var triangleIndices=concavePrism.triangles(faceIndex);
            for(int index=0;index<triangleIndices.Length;index+=3)
                triangulatedTopology.AddFace(new[] { triangleFace[triangleIndices[index]],triangleFace[triangleIndices[index+1]],triangleFace[triangleIndices[index+2]] });
        }
        using var triangulatedConcave=(KiwiModelMesh)triangulatedTopology.Build();
        using var triangulatedBevel=KiwiModelGeometry.bevel(triangulatedConcave,Array.Empty<int>(),.05,3);
        Check(triangulatedBevel!=null&&Closed(triangulatedBevel),
            "Object-level bevel skips flat triangulation edges on a concave mesh");
        int[] triangulatedEdges=Enumerable.Range(0,ModelGeometryOperations.Edges(triangulatedConcave.faces.ToArray()).Count).ToArray();
        using var selectedTriangulated=KiwiModelGeometry.bevel(triangulatedConcave,triangulatedEdges,.05,3);
        Check(selectedTriangulated!=null&&Closed(selectedTriangulated),
            "Selected-face bevel skips flat triangulation edges while preserving angled edges");
        var markedEdge=concaveEdges[0];
        concavePrism.hard_edges=new[] { markedEdge.A,markedEdge.B };
        concavePrism.uv_seams=new[] { markedEdge.A,markedEdge.B };
        using var markedConcaveBevel=KiwiModelGeometry.bevel(concavePrism,new[] { 0 },.1,3);
        bool marksValid=markedConcaveBevel!=null&&markedConcaveBevel.hard_edges.Length>=4&&markedConcaveBevel.uv_seams.Length>=4;
        if(markedConcaveBevel!=null)
        {
            var actualEdges=ModelGeometryOperations.Edges(markedConcaveBevel.faces.ToArray());
            foreach(var marks in new[] { markedConcaveBevel.hard_edges,markedConcaveBevel.uv_seams })
                for(int i=0;i+1<marks.Length;i+=2)
                    marksValid &= actualEdges.Any(edge=>edge.A==Math.Min(marks[i],marks[i+1])&&edge.B==Math.Max(marks[i],marks[i+1]));
        }
        Check(marksValid,"Concave bevel preserves hard-edge and UV-seam marks on real output edges");
        concavePrism.hard_edges=Array.Empty<int>();concavePrism.uv_seams=Array.Empty<int>();
        var savedMaterials=(int[])concavePrism.materials.Clone();
        var savedColors=concavePrism.corner_colors;
        concavePrism.materials=Enumerable.Range(0,concavePrism.faces.Count).Select(index=>index%2).ToArray();
        concavePrism.corner_colors=new Godot.Collections.Array<Color[]>();
        for(int index=0;index<concavePrism.faces.Count;index++)
            concavePrism.corner_colors.Add(Enumerable.Repeat(index%2==0?Colors.Red:Colors.Blue,concavePrism.faces[index].Length).ToArray());
        using var coloredConcave=KiwiModelGeometry.bevel(concavePrism,new[] { 0 },.1,3);
        Check(coloredConcave!=null&&coloredConcave.materials.Contains(0)&&coloredConcave.materials.Contains(1)&&
            coloredConcave.corner_colors.Count==coloredConcave.faces.Count&&
            coloredConcave.corner_colors.Any(row=>row.Any(color=>color.R>.9f))&&
            coloredConcave.corner_colors.Any(row=>row.Any(color=>color.B>.9f)),
            "Concave bevel retains multiple face materials and corner colors");
        concavePrism.materials=savedMaterials;concavePrism.corner_colors=savedColors;
        var savedUv=concavePrism.uv;
        concavePrism.uv=new Godot.Collections.Array<Vector2[]>();
        concavePrism.corner_colors=new Godot.Collections.Array<Color[]>();
        for(int index=0;index<concavePrism.faces.Count;index++)
        {
            concavePrism.uv.Add(Enumerable.Repeat(Vector2.Zero,concavePrism.faces[index].Length).ToArray());
            concavePrism.corner_colors.Add(Enumerable.Repeat(Colors.White,concavePrism.faces[index].Length).ToArray());
        }
        int bevelFaceA=markedEdge.Faces[0],bevelFaceB=markedEdge.Faces[1];
        concavePrism.uv[bevelFaceB]=Enumerable.Repeat(Vector2.One,concavePrism.faces[bevelFaceB].Length).ToArray();
        concavePrism.corner_colors[bevelFaceA]=Enumerable.Repeat(Colors.Red,concavePrism.faces[bevelFaceA].Length).ToArray();
        concavePrism.corner_colors[bevelFaceB]=Enumerable.Repeat(Colors.Blue,concavePrism.faces[bevelFaceB].Length).ToArray();
        using var mappedBevel=KiwiModelGeometry.bevel(concavePrism,new[] { 0 },.1,5,0);
        double early=Math.Pow(.2,2.5)/(Math.Pow(.2,2.5)+Math.Pow(.8,2.5));
        bool mapped=mappedBevel!=null&&mappedBevel.uv.Skip(concavePrism.faces.Count).Take(5)
            .SelectMany(row=>row).Any(uv=>Math.Abs(uv.X-early)<1e-4);
        if(mappedBevel!=null)
        {
            var stripColors=mappedBevel.corner_colors.Skip(concavePrism.faces.Count).Take(5).SelectMany(row=>row).ToArray();
            mapped &= stripColors.Any(color=>color.R>.99f&&color.B<.01f)&&
                stripColors.Any(color=>color.B>.99f&&color.R<.01f)&&stripColors.Any(color=>color.R>.1f&&color.B>.1f);
            for(int faceIndex=concavePrism.faces.Count+5;faceIndex<mappedBevel.faces.Count;faceIndex++)
                for(int corner=0;corner<mappedBevel.faces[faceIndex].Length;corner++)
                    for(int strip=concavePrism.faces.Count;strip<concavePrism.faces.Count+5;strip++)
                    {
                        int match=Array.IndexOf(mappedBevel.faces[strip],mappedBevel.faces[faceIndex][corner]);
                        if(match>=0)mapped &= mappedBevel.uv[faceIndex][corner].IsEqualApprox(mappedBevel.uv[strip][match])&&
                            mappedBevel.corner_colors[faceIndex][corner].IsEqualApprox(mappedBevel.corner_colors[strip][match]);
                    }
        }
        Check(mapped,"Bevel strip and caps interpolate UVs and colors continuously along the profile");
        concavePrism.uv=savedUv;concavePrism.corner_colors=savedColors;
        using var concaveLow=KiwiModelGeometry.bevel(concavePrism,new[] { 0 },.1,5,0);
        using var concaveHigh=KiwiModelGeometry.bevel(concavePrism,new[] { 0 },.1,5,1);
        double CapArea(KiwiModelMesh mesh)
        {
            var cap=mesh.faces.FirstOrDefault(face=>face.Length==7);
            if(cap==null)return 0;
            Vector3 sum=Vector3.Zero;
            for(int i=0;i<cap.Length;i++)sum+=mesh.vertices[cap[i]].Cross(mesh.vertices[cap[(i+1)%cap.Length]]);
            return sum.Length()*.5;
        }
        Check(concaveLow!=null&&concaveHigh!=null&&Math.Abs(CapArea(concaveLow)-CapArea(concaveHigh))>1e-5,
            "Concave bevel shape changes the cross-section as well as segment spacing");
        using var tinyConcave=KiwiModelPrimitives.prism(new[] { new Vector2(0,0),new Vector2(.002f,0),
            new Vector2(.002f,.001f),new Vector2(.001f,.001f),new Vector2(.001f,.002f),new Vector2(0,.002f) },.001);
        using var tinyConcaveBevel=KiwiModelGeometry.bevel(tinyConcave,new[] { 0 },1e-8,3);
        Check(tinyConcaveBevel!=null&&Closed(tinyConcaveBevel)&&tinyConcaveBevel.vertices.Length>tinyConcave.vertices.Length,
            "Small concave bevels are not rejected by a fixed world-unit cutoff");
        using var markedConvexBox=KiwiModelPrimitives.box(Vector3.One);
        var convexMarkedEdge=ModelGeometryOperations.Edges(markedConvexBox.faces.ToArray())[0];
        markedConvexBox.hard_edges=new[] { convexMarkedEdge.A,convexMarkedEdge.B };
        markedConvexBox.uv_seams=new[] { convexMarkedEdge.A,convexMarkedEdge.B };
        int bevelSideA=convexMarkedEdge.Faces[0],bevelSideB=convexMarkedEdge.Faces[1];
        markedConvexBox.uv=new Godot.Collections.Array<Vector2[]>(markedConvexBox.faces.Select((face,index)=>
            Enumerable.Repeat(index==bevelSideB?Vector2.One:Vector2.Zero,face.Length).ToArray()));
        markedConvexBox.corner_colors=new Godot.Collections.Array<Color[]>(markedConvexBox.faces.Select((face,index)=>
            Enumerable.Repeat(index==bevelSideB?Colors.Blue:Colors.Red,face.Length).ToArray()));
        markedConvexBox.uv_pins=Enumerable.Range(0,markedConvexBox.faces.Sum(face=>face.Length))
            .Select(index=>(byte)(index%3==0?1:0)).ToArray();
        markedConvexBox.corner_normals=new Godot.Collections.Array<Vector3[]>(markedConvexBox.faces.Select(face=>
            face.Select(vertex=>(markedConvexBox.vertices[vertex]+new Vector3(2,3,4)).Normalized()).ToArray()));
        using var markedConvexBevel=KiwiModelGeometry.bevel(markedConvexBox,new[] { 0 },.1,5,.5);
        Check(markedConvexBevel!=null&&markedConvexBevel.hard_edges.Length==4&&markedConvexBevel.uv_seams.Length==4&&
            ModelGeometryOperations.Edges(markedConvexBevel.faces.ToArray()).Count(edge=>
                Enumerable.Range(0,markedConvexBevel.uv_seams.Length/2).Any(index=>
                    markedConvexBevel.uv_seams[index*2]==edge.A&&markedConvexBevel.uv_seams[index*2+1]==edge.B))==2,
            "Convex bevel retains hard and UV seam marks on the two strip boundaries without marking unrelated edges");
        int blendedCorners=0;bool consistentBlend=markedConvexBevel!=null;
        if(markedConvexBevel!=null)
            for(int faceIndex=0;faceIndex<markedConvexBevel.faces.Count;faceIndex++)
                for(int corner=0;corner<markedConvexBevel.faces[faceIndex].Length;corner++)
                {
                    Vector2 surfaceUv=markedConvexBevel.uv[faceIndex][corner];
                    if(surfaceUv.X<=.01f||surfaceUv.X>=.99f)continue;
                    Color surfaceColor=markedConvexBevel.corner_colors[faceIndex][corner];
                    consistentBlend &= Math.Abs(surfaceColor.B-surfaceUv.X)<1e-4f&&
                        Math.Abs(surfaceColor.R-(1-surfaceUv.X))<1e-4f;
                    blendedCorners++;
                }
        Check(consistentBlend&&blendedCorners>=4,"Convex rounded bevel interpolates UVs and colors across its profile");
        bool rebuiltAttributes=markedConvexBevel!=null;int matchedCorners=0,outputPinOffset=0;
        if(markedConvexBevel!=null)
        {
            for(int faceIndex=0;faceIndex<markedConvexBevel.faces.Count;faceIndex++)
            {
                int[] outputFace=markedConvexBevel.faces[faceIndex];
                Vector3 outputNormal=ModelGeometryOperations.Normal(markedConvexBevel.vertices,outputFace);
                for(int corner=0;corner<outputFace.Length;corner++)
                {
                    Vector3 point=markedConvexBevel.vertices[outputFace[corner]];
                    int originalVertex=Array.FindIndex(markedConvexBox.vertices,vertex=>vertex==point);
                    if(originalVertex<0)continue;
                    int sourceFace=-1;
                    for(int index=0;index<markedConvexBox.faces.Count;index++)
                        if(markedConvexBox.faces[index].Contains(originalVertex)&&markedConvexBox.faces[index].All(vertex=>
                            Math.Abs((markedConvexBox.vertices[vertex]-point).Dot(outputNormal))<1e-5))
                        {sourceFace=index;break;}
                    if(sourceFace<0)continue;
                    int sourceOffset=markedConvexBox.faces.Take(sourceFace).Sum(face=>face.Length);
                    int sourceCorner=Array.IndexOf(markedConvexBox.faces[sourceFace],originalVertex);
                    rebuiltAttributes &= markedConvexBevel.uv_pins[outputPinOffset+corner]==markedConvexBox.uv_pins[sourceOffset+sourceCorner] &&
                        markedConvexBevel.corner_normals[faceIndex][corner].DistanceTo((point+new Vector3(2,3,4)).Normalized())<1e-4f;
                    matchedCorners++;
                }
                outputPinOffset+=outputFace.Length;
            }
        }
        Check(rebuiltAttributes&&matchedCorners>=4,"Convex bevel preserves UV pins and normals at reconstructed source corners");
        using var highSegmentBevel=KiwiModelGeometry.bevel(box,Array.Empty<int>(),.05,8,.5);
        Check(highSegmentBevel!=null&&Closed(highSegmentBevel),
            "Whole-object convex bevel falls back when the rounded profile exceeds the plane budget");
        using var repeatedEdgeBevel = KiwiModelGeometry.bevel(box, new[] { 0, 0 }, .1);
        Check(oneEdgeBevel != null && repeatedEdgeBevel != null && Valid(oneEdgeBevel) && Valid(repeatedEdgeBevel) &&
            oneEdgeBevel.vertices.SequenceEqual(repeatedEdgeBevel.vertices) && oneEdgeBevel.faces.Count == repeatedEdgeBevel.faces.Count,
            "Repeated bevel edge selections are deduplicated deterministically");
        Check(KiwiModelGeometry.bevel(box, new[] { box.edges().Count }, .1) == null,
            "Bevel rejects edge indices outside the source topology");
        using var subdivided = KiwiModelGeometry.subdivide(box);
        Check(subdivided.faces.Count == 24 && Closed(subdivided) && Valid(subdivided), "Subdivision produces connected quads");
        using var partial = KiwiModelGeometry.subdivide(box, new[] { 0 });
        Check(partial.faces.Count == 9 && Closed(partial) && Valid(partial), "Selected-face subdivision avoids T-junctions");
        using var edgeSplit = KiwiModelGeometry.subdivide_edges(box, new[] { 0 });
        Check(edgeSplit.vertices.Length == 9 && Closed(edgeSplit) && Valid(edgeSplit), "Edge subdivision inserts a shared editable midpoint");
        using var provenance = new ModelGeometryOperations();
        foreach (var (output, selection, edgesOnly) in new[]
        {
            (subdivided, Array.Empty<int>(), false), (partial, new[] { 0 }, false), (edgeSplit, new[] { 0 }, true)
        })
        {
            using var origins = provenance.SubdivisionProvenance(box, output, selection, edgesOnly);
            Check(origins.Count > 0 && origins["face_origins"].AsInt32Array().Length == output.faces.Count &&
                origins["vertex_origins"].AsGodotArray().Count == output.vertices.Length,
                "Subdivision retains per-face and per-vertex source provenance");
        }
        using var altered = (KiwiModelMesh)partial.copy_mesh();
        altered.vertices[0] += Vector3.Right;
        using var invalidOrigins = provenance.SubdivisionProvenance(box, altered, new[] { 0 }, false);
        Check(invalidOrigins.Count == 0, "Stale subdivision provenance is rejected");
        var polygonMaterials=new Godot.Collections.Array<Material>{new StandardMaterial3D()};
        using var polygonSource=box.render_mesh(polygonMaterials);
        using var polygonTarget=subdivided.render_mesh(polygonMaterials);
        using var polygonOrigins=provenance.SubdivisionProvenance(box,subdivided,Array.Empty<int>(),false);
        var polygonCorners=ModelExtrudedShapeOrigins.SubdivisionCorners(box,subdivided,polygonSource,polygonTarget,
            polygonOrigins["face_origins"].AsInt32Array(),polygonOrigins["vertex_origins"].AsGodotArray<int[]>(),new[]{0},polygonMaterials);
        int vertexCount=polygonSource.SurfaceGetArrayLen(0);
        var polygonWeights=new float[vertexCount*4];for(int vertex=0;vertex<vertexCount;vertex++)polygonWeights[vertex*4]=1;
        using var polygonBinding=new KiwiRigBinding {source_mesh=polygonSource,bone_ids=new[]{"a","b"},
            indices=new(){new int[vertexCount*4]},weights=new(){polygonWeights}};
        for(int vertex=0;vertex<vertexCount;vertex++)polygonBinding.vertex_influence_locks[new Vector2I(0,vertex)]=new[]{"a"};
        var polygonTransfer=RigWeightTransfer.Create(polygonBinding,static()=>false);
        using var polygonSkin=polygonCorners==null?null:polygonTransfer?.TransferSubdivision(polygonTarget,Transform3D.Identity,static()=>false,new[]{0},polygonCorners);
        Check(polygonSkin!=null&&polygonSkin.vertex_influence_locks.Count>0,
            "Subdivision preserves locks on equivalent duplicate polygon corners");
        if(polygonCorners!=null)
        {
            var represented=polygonCorners[0].Where(group=>group.Length==1).Select(group=>group[0]).ToHashSet();
            int duplicate=Enumerable.Range(0,vertexCount).FirstOrDefault(index=>!represented.Contains(index),-1);
            if(duplicate>=0)
            {
                var polygonIndices=polygonBinding.indices[0];var changedWeights=polygonBinding.weights[0];
                polygonIndices[duplicate*4+1]=1;changedWeights[duplicate*4]=.5f;changedWeights[duplicate*4+1]=.5f;
                polygonBinding.indices[0]=polygonIndices;polygonBinding.weights[0]=changedWeights;
                var conflict=RigWeightTransfer.Create(polygonBinding,static()=>false);
                using var rejected=conflict?.TransferSubdivision(polygonTarget,Transform3D.Identity,static()=>false,new[]{0},polygonCorners);
                Check(rejected==null,"Subdivision rejects duplicate corners with conflicting locked weights");
            }
            else Check(false,"Subdivision fixture contains duplicate polygon corners");
        }
        foreach(var material in polygonMaterials)material.Dispose();
    }

    private void TestEdgeSelection()
    {
        int[][] faces = Enumerable.Range(0, 9).Select(index =>
        {
            int start = index / 3 * 4 + index % 3;
            return new[] { start, start + 1, start + 5, start + 4 };
        }).ToArray();
        var edges = ModelGeometryOperations.Edges(faces);
        int Edge(int a, int b) => edges.FindIndex(edge => edge.A == a && edge.B == b);

        int[] loop = ModelSelection.TraceEdges(faces, edges, new[] { Edge(5, 6) }, false);
        Check(loop.Order().SequenceEqual(new[] { Edge(4, 5), Edge(5, 6), Edge(6, 7) }.Order()),
            "Edge loop follows the quad row and stops on the boundary");
        int[] ring = ModelSelection.TraceEdges(faces, edges, new[] { Edge(5, 6) }, true);
        Check(ring.Order().SequenceEqual(new[] { Edge(1, 2), Edge(5, 6), Edge(9, 10), Edge(13, 14) }.Order()),
            "Edge ring follows opposite quad edges in both directions");
        int[] boundary = ModelSelection.TraceEdges(faces, edges, new[] { Edge(0, 1) }, false);
        Check(boundary.Length == 12 && boundary.All(index => edges[index].Faces.Count == 1),
            "Boundary loop closes exactly once");
    }

    private void TestRigidGestureConversion()
    {
        var rig=new Transform3D(new Basis(Vector3.Up,.4f),new Vector3(2,3,4));
        var rest=new Transform3D(new Basis(Vector3.Right,.3f),new Vector3(0,1,0));
        var pose=new Transform3D(new Basis(Vector3.Forward,.7f),new Vector3(1,2,0));
        var offset=new Transform3D(Basis.FromScale(new Vector3(1,2,1)),new Vector3(0,.5f,0));
        var original=rig*rest*offset;var shown=rig*pose*offset;
        var movement=new Transform3D(new Basis(Vector3.Up,-.5f),new Vector3(2,-1,3));
        bool valid=RigidObjectGesture.Preview(original,movement*original,shown,out var preview)&&
            RigidObjectGesture.RestWorld(rig,rest,pose,preview,out var converted)&&
            preview.IsEqualApprox(movement*shown)&&
            (rig*pose*rest.AffineInverse()*rig.AffineInverse()*converted).IsEqualApprox(preview);
        Check(valid,"Rigid object gesture preserves its posed world transform through rest-space conversion");
    }

    private void TestSurfacePlacementSupport()
    {
        var box = new Aabb(Vector3.One * -.5f, Vector3.One);
        var geometry = new[] {
            (new Transform3D(Basis.Identity, new Vector3(0,2,0)), box),
            (new Transform3D(Basis.Identity, new Vector3(1,-2,0)), box) };
        float support = ModelViewportTransforms.SurfaceSupport(geometry, Vector3.Zero, Basis.Identity, Vector3.Up);
        var rotation = new Basis(Vector3.Forward, Mathf.Pi / 2);
        float rotated = ModelViewportTransforms.SurfaceSupport(geometry, Vector3.Zero, rotation, Vector3.Right);
        Check(Math.Abs(support + 2.5f) < .0001f && Math.Abs(rotated + 2.5f) < .0001f,
            "Surface placement uses the lowest bound of all moved geometry before and after alignment");
        using var mesh = KiwiModelPrimitives.box(Vector3.One);
        using var component = new KiwiModelComponent { id = "surface-array", mesh = mesh };
        component.modifiers.Add(new Settings { ["type"] = "Linear array", ["axis"] = 1,
            ["amount"] = -2.0, ["count"] = 3, ["enabled"] = true });
        var lookup = new Dictionary<string,Resource> { [component.id] = component };
        var evaluated = ModelViewportTransforms.SurfaceGeometryBounds(component, lookup);
        Check(evaluated is { } bounds && Math.Abs(bounds.Position.Y + 4.5f) < .0001f &&
            Math.Abs(bounds.Size.Y - 5f) < .0001f,
            "Surface placement bounds include evaluated modifier geometry");
        using var source = new ArrayMesh { BlendShapeMode = Godot.Mesh.BlendShapeMode.Relative };
        source.AddBlendShape("Lower");
        using var surface = new GArray(); surface.Resize((int)Godot.Mesh.ArrayType.Max);
        surface[(int)Godot.Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        using var shape = new GArray(); shape.Resize((int)Godot.Mesh.ArrayType.Max);
        shape[(int)Godot.Mesh.ArrayType.Vertex] = new[] { Vector3.Down * 2, Vector3.Down * 2, Vector3.Down * 2 };
        source.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, surface, new Godot.Collections.Array<GArray> { shape });
        using var shapedMesh = KiwiModelMesh.from_mesh(source);
        using var shaped = new KiwiModelComponent { id = "surface-shape", mesh = shapedMesh, geometry_source = source };
        using (var signature = new GArray { shapedMesh.vertices, shapedMesh.faces, shapedMesh.uv, shapedMesh.materials, shapedMesh.corner_colors })
            shaped.geometry_source_hash = GD.Hash(signature);
        ModelBlendShapeValues.Write(shaped, "Lower", .5);
        var shapeBounds = ModelViewportTransforms.SurfaceGeometryBounds(shaped, new Dictionary<string,Resource> { [shaped.id] = shaped });
        Check(shapeBounds is { } deformed && Math.Abs(deformed.Position.Y + 1) < .0001f,
            "Surface placement bounds follow the active imported blend shape");
        shaped.modifiers.Add(new Settings { ["type"] = "Linear array", ["axis"] = 1,
            ["amount"] = -2.0, ["count"] = 3, ["enabled"] = true });
        var combined = ModelViewportTransforms.SurfaceGeometryBounds(shaped, new Dictionary<string,Resource> { [shaped.id] = shaped });
        Check(combined is { } combinedBounds && Math.Abs(combinedBounds.Position.Y + 5) < .0001f,
            "Surface placement bounds combine active shape targets with an array modifier");
        using var rigidBinding = new KiwiRigBinding { rigid_bone_id = "bone", source_mesh = source };
        using var savedRigid = new KiwiModelComponent { id = "saved-rigid", skeleton_id = "rig", binding = rigidBinding };
        using var currentRigid = new KiwiModelComponent { id = "saved-rigid", skeleton_id = "rig", binding = rigidBinding };
        ModelBlendShapeValues.Write(savedRigid,"Lower",.5); ModelBlendShapeValues.Write(currentRigid,"Lower",.5);
        var displayed = new Transform3D(new Basis(Vector3.Up,.4f),new Vector3(1,2,3));
        currentRigid.SetMeta(RigidObjectGesture.StateKey,new Settings { ["displayed"] = displayed });
        bool rigidBounds=ModelViewportTransforms.TryRigidSurfaceBounds(savedRigid,currentRigid,out var rigidWorld,out var rigidBox);
        Check(rigidBounds && rigidWorld.IsEqualApprox(displayed) && Math.Abs(rigidBox.Position.Y + 1) < .0001f,
            "Surface placement uses a rigid attachment's captured pose and active blend shape");
        currentRigid.RemoveMeta(RigidObjectGesture.StateKey);
        using var selectedRig = new KiwiModelComponent { id = "rig", is_skeleton = true };
        var hierarchy = new Dictionary<string,Resource> { [selectedRig.id] = selectedRig, [savedRigid.id] = savedRigid };
        Check(ModelViewportTransforms.MovesWithSelection(hierarchy,savedRigid,new[] { selectedRig.id }) &&
            !ModelViewportTransforms.MovesWithSelection(hierarchy,savedRigid,new[] { "unrelated" }),
            "Surface placement includes an attachment driven by a selected armature outside its hierarchy");
        using var group=new KiwiModelComponent { id="snap-group",is_group=true };
        using var nested=new KiwiModelComponent { id="snap-nested",parent_id=selectedRig.id };
        using var independentChild=new KiwiModelComponent { id="snap-unbound-child",parent_id=savedRigid.id };
        selectedRig.parent_id=group.id;
        hierarchy[group.id]=group;hierarchy[nested.id]=nested;hierarchy[independentChild.id]=independentChild;
        string[] roots={group.id};var excluded=ModelViewportTransforms.MovingSnapExclusions(hierarchy,roots).ToHashSet();
        Check(hierarchy.All(pair=>excluded.Contains(pair.Key)==ModelViewportTransforms.MovesWithSelection(hierarchy,pair.Value,roots))&&
            excluded.Contains(savedRigid.id)&&!excluded.Contains(independentChild.id),
            "Snap exclusions include hierarchy and rig-driven geometry without unrelated attachment children");
        independentChild.locked=true;
        var movable=ModelViewportTransforms.MovableSelection(hierarchy,new[] { group.id,independentChild.id });
        var mixedExcluded=ModelViewportTransforms.MovingSnapExclusions(hierarchy,movable);
        Check(movable.SequenceEqual(new[] { group.id })&&!mixedExcluded.Contains(independentChild.id),
            "Locked selected components remain available as snap targets when they do not move");
        using var importedSkin=new Skin();using var importedSkinMesh=new ArrayMesh();
        using var importedPart=new KiwiModelComponent { id="snap-imported-skin",skeleton_id=selectedRig.id,
            skin=importedSkin,skin_mesh=importedSkinMesh };
        hierarchy[importedPart.id]=importedPart;
        Check(!ModelViewportTransforms.MovesWithSelection(hierarchy,importedPart,roots)&&
            !ModelViewportTransforms.MovingSnapExclusions(hierarchy,roots).Contains(importedPart.id),
            "An unparented imported skin remains a snap target when its separate rig moves");
        importedPart.skin=null;
        Check(!ModelViewportTransforms.MovesWithSelection(hierarchy,importedPart,roots)&&
            !ModelViewportTransforms.MovingSnapExclusions(hierarchy,roots).Contains(importedPart.id),
            "A mesh without an active skin remains a snap target when its former rig moves");
    }

    private void TestNearestRetopologySurface()
    {
        using var reference = new KiwiModelMesh
        {
            vertices = new[] { new Vector3(0,0,0), new Vector3(0,2,0), new Vector3(0,0,2) }
        };
        reference.add_face(new[] { 0, 1, 2 });
        var pose = new Transform3D(Basis.FromScale(new Vector3(2,3,4)), new Vector3(10000,-2000,4000));
        var tree = ModelNearestSurface.Create(reference,pose,pose.Origin,out _);
        Check(tree != null && tree.Find(new Vector3(.2f,1,1),Vector3.Up,.5f,0,out var hit) &&
            hit.Position.DistanceTo(new Vector3(0,1,1))<.0001f,
            "Nearest retopology projection finds a surface missed by an orthogonal normal ray in world units");
        Check(tree != null && !tree.Find(new Vector3(.2f,1,1),Vector3.Up,.5f,.7f,out _),
            "Nearest retopology honors the surface normal-angle filter");
        Check(tree != null && !tree.Find(new Vector3(.2f,1,1),Vector3.Right,.1f,0,out _),
            "Nearest retopology honors the world-space search distance");
        Check(tree != null && tree.Find(new Vector3(.2f,-.3f,1),Vector3.Right,1,0,out var edge) &&
            edge.Position.DistanceTo(new Vector3(0,0,1))<.0001f,
            "Nearest retopology projects to boundary edges, not an infinite face plane");
        Check(tree != null && tree.Find(new Vector3(.2f,-.3f,-.4f),Vector3.Right,1,0,out var corner) &&
            corner.Position.Length()<.0001f,
            "Nearest retopology can project to a reference corner");

        using var fitted = new KiwiModelMesh
        {
            vertices = new[] { new Vector3(.2f,1,1), new Vector3(.2f,2,1), new Vector3(.2f,1,2) }
        };
        fitted.add_face(new[] { 0, 1, 2 });
        using var owner = new KiwiModelComponent { id="nearest-fit", mesh=fitted,
            transform=new Transform3D(Basis.Identity,pose.Origin) };
        using var donor = new KiwiModelComponent { id="nearest-reference",mesh=reference,transform=pose };
        var lookup = new Dictionary<string,Resource> { [owner.id]=owner,[donor.id]=donor };
        owner.parameters[ModelRetopologyFit.Direction]=3;
        owner.parameters[ModelRetopologyFit.Distance]=.5f;
        owner.parameters[ModelRetopologyFit.Offset]=0f;
        owner.parameters[ModelRetopologyFit.Strength]=.5f;
        using var half = fitted.copy_mesh();
        string error = ModelRetopologyFit.Apply(owner,lookup,half,donor,reference);
        Check(error.Length==0 && half.vertices.All(v=>Math.Abs(v.X-.1f)<.0001f) &&
            fitted.vertices.All(v=>Math.Abs(v.X-.2f)<.0001f),
            "Live nearest-surface fitting blends without modifying the authored source mesh");
        owner.parameters[ModelRetopologyFit.Strength]=1f;
        using var full = fitted.copy_mesh();
        error = ModelRetopologyFit.Apply(owner,lookup,full,donor,reference);
        Check(error.Length==0 && full.vertices.All(v=>Math.Abs(v.X)<.0001f) &&
            full.faces[0].SequenceEqual(fitted.faces[0]) && full.uv[0].SequenceEqual(fitted.uv[0]),
            "Live nearest-surface fitting preserves topology and UV coordinates");
    }

    private void TestPosedRetopologyReference()
    {
        using var source = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Relative };
        source.AddBlendShape("Shift");
        using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Up*2, Vector3.Back*2 };
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2 };
        using var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Right*.4f,Vector3.Right*.4f,Vector3.Right*.4f };
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
            new Godot.Collections.Array<Godot.Collections.Array> { shape });
        using var rig = new KiwiModelComponent { id="fit-rig", is_skeleton=true,
            transform=new Transform3D(Basis.Identity,new Vector3(10,0,0)) };
        KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Bone");
        string bone = rig.bones[0]["id"].AsString();
        rig.bones[0]["position"] = new Vector3(.2f,0,0);
        using var topology = KiwiModelMesh.from_mesh(source);
        using var binding = new KiwiRigBinding { source_mesh=source,bone_ids=new[]{bone},
            indices=new(){new int[12]},weights=new(){new float[]{1,0,0,0,1,0,0,0,1,0,0,0}} };
        using var donor = new KiwiModelComponent { id="fit-donor",mesh=topology,binding=binding,skeleton_id=rig.id,
            transform=new Transform3D(Basis.Identity,new Vector3(-50,0,0)) };
        using var authored = new KiwiModelMesh { vertices=new[] {
            new Vector3(.5f,.2f,.2f),new Vector3(.5f,.8f,.2f),new Vector3(.5f,.2f,.8f) } };
        authored.add_face(new[]{0,1,2});
        using var owner = new KiwiModelComponent { id="fit-owner",mesh=authored,transform=rig.transform };
        owner.parameters[ModelRetopologyFit.Enabled]=true;
        owner.parameters[ModelRetopologyFit.Reference]=donor.id;
        owner.parameters[ModelRetopologyFit.Direction]=3;
        owner.parameters[ModelRetopologyFit.Distance]=1f;
        var lookup = new Dictionary<string,Resource> { [owner.id]=owner,[donor.id]=donor,[rig.id]=rig };
        using var modifiers = new ModelModifiers();
        ModelBlendShapeValues.Write(donor,"Shift",.5);
        long signature = ModelModifiers.BooleanSignature(owner,lookup);
        using var first = modifiers.EvaluateInDocument(owner,lookup) as KiwiModelMesh;
        Check(first != null && !first.HasMeta("boolean_error") &&
            first.vertices.All(v=>Math.Abs(v.X-.4f)<.0001f) && authored.vertices.All(v=>v.X==.5f),
            "Live retopology follows the authored native skin and shape in armature world space");
        rig.bones[0]["position"]=new Vector3(.6f,0,0);
        long posedSignature = ModelModifiers.BooleanSignature(owner,lookup);
        using var second = modifiers.EvaluateInDocument(owner,lookup) as KiwiModelMesh;
        Check(signature!=posedSignature && second!=null && !second.HasMeta("boolean_error") &&
            second.vertices.All(v=>Math.Abs(v.X-.8f)<.0001f),
            "Changing bone pose invalidates live-fit dependencies and moves the fitted surface");
        ModelBlendShapeValues.Write(donor,"Shift",0);
        using var third = modifiers.EvaluateInDocument(owner,lookup) as KiwiModelMesh;
        Check(posedSignature!=ModelModifiers.BooleanSignature(owner,lookup) && third!=null &&
            !third.HasMeta("boolean_error") && third.vertices.All(v=>Math.Abs(v.X-.6f)<.0001f),
            "Changing authored blend weights independently invalidates live-fit geometry");
        rig.bones[0]["scale"]=Vector3.Zero;
        using var invalid = modifiers.EvaluateInDocument(owner,lookup) as KiwiModelMesh;
        Check(invalid!=null && invalid.HasMeta("boolean_error") && invalid.vertices.SequenceEqual(authored.vertices),
            "An invalid native pose leaves authored fitted geometry unchanged with an error");

        rig.bones[0]["scale"] = Vector3.One;
        binding.rigid_bone_id = bone;
        binding.attachment_offset = new Transform3D(Basis.Identity, new Vector3(.1f,0,0));
        ModelBlendShapeValues.Write(donor,"Shift",.5);
        using var rigid = modifiers.EvaluateInDocument(owner,lookup) as KiwiModelMesh;
        Check(rigid != null && !rigid.HasMeta("boolean_error") &&
            rigid.vertices.All(v => Math.Abs(v.X-.9f)<.0001f),
            "Rigid native reference fitting combines bone pose, attachment offset and local morph");

        donor.binding = null;
        donor.geometry_source = source;
        donor.transform = rig.transform;
        using var hash = new Godot.Collections.Array
        {
            topology.vertices, topology.faces, topology.uv, topology.materials, topology.corner_colors
        };
        donor.geometry_source_hash = GD.Hash(hash);
        long shapeSignature = ModelModifiers.BooleanSignature(owner,lookup);
        using var unbound = modifiers.EvaluateInDocument(owner,lookup) as KiwiModelMesh;
        Check(unbound != null && !unbound.HasMeta("boolean_error") &&
            unbound.vertices.All(v => Math.Abs(v.X-.2f)<.0001f),
            "Unbound imported references follow the visible authored blend shape");
        ModelBlendShapeValues.Write(donor,"Shift",1);
        using var changed = modifiers.EvaluateInDocument(owner,lookup) as KiwiModelMesh;
        Check(shapeSignature != ModelModifiers.BooleanSignature(owner,lookup) && changed != null &&
            !changed.HasMeta("boolean_error") && changed.vertices.All(v => Math.Abs(v.X-.4f)<.0001f),
            "Unbound shape weights invalidate dependent fitting without rewriting source topology");
    }

    private void TestRetopologyExistingVertexSplit()
    {
        using var mesh = new KiwiModelMesh { vertices = new[] {
            new Vector3(0,0,0), new Vector3(2,0,0), new Vector3(2,-1,0), new Vector3(0,-1,0),
            new Vector3(1,0,0), new Vector3(1,1,0), new Vector3(1.5f,1,0) } };
        mesh.add_face(new[] { 0, 1, 2, 3 }, new[] { Vector2.Zero, Vector2.Right * 2, Vector2.One, Vector2.Down });
        mesh.add_face(new[] { 4, 5, 6 });
        mesh.hard_edges = new[] { 0, 1 }; mesh.uv_seams = new[] { 0, 1 };
        mesh.uv_pins = new byte[] { 1, 1, 0, 0, 0, 0, 0 };
        mesh.corner_colors.Add(new[] { Colors.Red, Colors.Blue, Colors.White, Colors.White });
        mesh.corner_colors.Add(new[] { Colors.White, Colors.White, Colors.White });
        mesh.corner_normals.Add(new[] { Vector3.Up, Vector3.Right, Vector3.Up, Vector3.Up });
        mesh.corner_normals.Add(new[] { Vector3.Up, Vector3.Up, Vector3.Up });
        var vertices = mesh.vertices.ToList(); vertices.Add(new Vector3(0, 1, 0));
        bool accepted = ModelViewportInput.SplitRetopologyBoundary(mesh, vertices, new[] { 0, 4, 7 });
        bool split = accepted && mesh.faces[0].SequenceEqual(new[] { 0, 4, 1, 2, 3 }) &&
            mesh.uv[0][1].IsEqualApprox(Vector2.Right) && mesh.uv_pins[1] == 1 &&
            mesh.hard_edges.SequenceEqual(new[] { 0, 4, 1, 4 }) &&
            mesh.uv_seams.SequenceEqual(new[] { 0, 4, 1, 4 }) &&
            mesh.corner_normals[0][1].IsEqualApprox((Vector3.Up + Vector3.Right).Normalized()) &&
            mesh.corner_colors[0][1].IsEqualApprox(Colors.Red.Lerp(Colors.Blue, .5f));
        Check(split, "Retopology splits an edge at a reused vertex and preserves its corner data and edge marks");

        using var overlap = new KiwiModelMesh { vertices = new[] {
            new Vector3(0,0,0), new Vector3(2,0,0), new Vector3(0,-1,0),
            new Vector3(0,0,0), new Vector3(2,0,0), new Vector3(0,1,0) } };
        overlap.add_face(new[] { 0, 1, 2 }); overlap.add_face(new[] { 3, 4, 5 });
        var overlapVertices = overlap.vertices.ToList(); overlapVertices.Add(new Vector3(1,0,0));
        bool rejected = !ModelViewportInput.SplitRetopologyBoundary(overlap, overlapVertices, new[] { 6 });
        Check(rejected && overlap.faces[0].SequenceEqual(new[] { 0,1,2 }) && overlap.faces[1].SequenceEqual(new[] { 3,4,5 }),
            "Retopology rejects an ambiguous overlapping-edge split without modifying either face");
        overlapVertices.Add(new Vector3(1,2,0));
        bool resolved = ModelViewportInput.SplitRetopologyBoundary(overlap, overlapVertices, new[] { 0,6,7 });
        Check(resolved && overlap.faces[0].SequenceEqual(new[] { 0,6,1,2 }) &&
            overlap.faces[1].SequenceEqual(new[] { 3,4,5 }),
            "Retopology resolves overlapping edges using the adjoining drafted endpoint");
    }

    private void TestRetopologyBoundaryChain()
    {
        using var mesh = new KiwiModelMesh { vertices = new[] {
            new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(2,0,0), new Vector3(0,-1,0),
            new Vector3(1.5f,0,0), new Vector3(1.5f,-1,0), new Vector3(1.75f,-1,0) } };
        mesh.add_face(new[] { 0, 1, 2, 3 });
        mesh.add_face(new[] { 4, 5, 6 });
        var vertices = mesh.vertices.ToList(); vertices.Add(new Vector3(0, 1, 0));
        int[] forward = ModelViewportInput.IncludeRetopologyBoundaryVertices(mesh, vertices, new[] { 0, 2, 7 });
        int[] reverse = ModelViewportInput.IncludeRetopologyBoundaryVertices(mesh, vertices, new[] { 2, 0, 7 });
        Check(forward.SequenceEqual(new[] { 0, 1, 2, 7 }) && reverse.SequenceEqual(new[] { 2, 1, 0, 7 }),
            "Retopology stitches a connected boundary through collinear vertices despite a disconnected island");
    }

    private void TestHierarchyAlignmentBounds()
    {
        using var session = new KiwiModelSession();
        using var group = new KiwiModelComponent { id = "alignment-group", is_group = true,
            transform = new Transform3D(new Basis(Vector3.Up, .6f), new Vector3(-4, 0, 0)) };
        session.document.components.Add(group);
        var first = session.add("Box"); first.parent_id = group.id;
        var second = session.add("Box"); second.parent_id = group.id;
        second.transform = new Transform3D(new Basis(Vector3.Up, .4f), new Vector3(4, 0, 1));
        var hidden = session.add("Box"); hidden.parent_id = group.id; hidden.visible = false;
        hidden.transform = new Transform3D(Basis.Identity, new Vector3(100, 0, 0));
        var reference = session.add("Box"); reference.transform = new Transform3D(Basis.Identity, new Vector3(10, 0, 0));
        string groupId=group.id, firstId=first.id, secondId=second.id, referenceId=reference.id;
        var original=group.transform;
        float Extremum(string id, bool maximum)
        {
            var item=session.document.component(id)!;var world=session.document.world_transform(item);var bounds=item.mesh!.bounds();
            var coordinates=Enumerable.Range(0,8).Select(corner=>(world*bounds.GetEndpoint(corner)).X);
            return maximum?coordinates.Max():coordinates.Min();
        }
        session.select(groupId);session.select(referenceId,true);
        string error=session.AlignComponents(ModelSessionEdits.Alignment.PlaceBefore,0);
        bool placed=error.Length==0&&Math.Abs(Math.Max(Extremum(firstId,true),Extremum(secondId,true))-Extremum(referenceId,false))<.0001f;
        if(error.Length==0)session.undo();
        Check(placed&&session.document.component(groupId)!.transform.IsEqualApprox(original),
            "Alignment places a visible child hierarchy by its combined bounds and undoes together: "+error);
    }

    private void TestAlignmentPendingGesture()
    {
        using var session = new KiwiModelSession();
        var moving = session.add("Box"); var reference = session.add("Box");
        string movingId = moving.id, referenceId = reference.id;
        reference.transform = new Transform3D(Basis.Identity, new Vector3(5, 0, 0));
        session.select(movingId); session.select(referenceId, true);
        using var saved = session.snapshot();
        session.pending_source_cancel = Variant.From(Callable.From(() =>
        {
            session.pending_source_cancel = default;
            session.restore(saved);
        }));
        string result = session.AlignComponents(ModelSessionEdits.Alignment.Center, 0);
        Check(result.Length == 0 && Mathf.IsEqualApprox(session.document.component(movingId)!.transform.Origin.X, 5),
            "Alignment resolves components after canceling a pending source preview");
        session.begin();
        var before = session.document.component(movingId)!.transform;
        result = session.AlignComponents(ModelSessionEdits.Alignment.Center, 1);
        Check(result.Contains("Finish the current edit") && session._gesture.Count > 0 &&
            session.document.component(movingId)!.transform.IsEqualApprox(before),
            "Alignment does not join or cancel an unrelated active gesture");
        session.cancel();
    }

    private void TestWorldDimensionMatching()
    {
        var rotated = new Basis(Vector3.Up, Mathf.Pi / 2) * Basis.FromScale(new Vector3(-1, 2, 3));
        var localSize = new Vector3(2, 1, 4);
        var target = new Vector3(6, 4, 4);
        bool matched = ModelSessionEdits.TryMatchWorldDimensions(rotated, localSize, target, out var result);
        Vector3 actual = new(
            Math.Abs(result.X.X) * localSize.X + Math.Abs(result.Y.X) * localSize.Y + Math.Abs(result.Z.X) * localSize.Z,
            Math.Abs(result.X.Y) * localSize.X + Math.Abs(result.Y.Y) * localSize.Y + Math.Abs(result.Z.Y) * localSize.Z,
            Math.Abs(result.X.Z) * localSize.X + Math.Abs(result.Y.Z) * localSize.Y + Math.Abs(result.Z.Z) * localSize.Z);
        Check(matched && actual.IsEqualApprox(target) && result.Determinant() < 0,
            "World bounds matching accounts for rotation and preserves reflection");
        var diagonal = new Basis(Vector3.Up, Mathf.Pi / 4);
        Check(ModelSessionEdits.TryMatchWorldDimensions(diagonal, Vector3.One, new Vector3(3, 2, 3), out _) &&
            !ModelSessionEdits.TryMatchWorldDimensions(diagonal, Vector3.One, new Vector3(3, 2, 4), out _),
            "World bounds matching handles reachable singular projections and rejects impossible dimensions");
        Check(ModelSessionEdits.TryMatchWorldDimensions(diagonal, new Vector3(10, 1, 1), new Vector3(.1f, 1, .1f), out _),
            "World bounds matching finds a positive solution when an unconstrained solution would flip an axis");
        Check(ModelSessionEdits.TryMatchWorldDimensions(Basis.Identity, new Vector3(1, 0, 1), new Vector3(2, 0, 3), out _),
            "World bounds matching supports flat geometry when its target is also flat");
        Check(!ModelSessionEdits.TryMatchWorldDimensions(Basis.Identity, Vector3.One, new Vector3(1, 0, 1), out _),
            "World bounds matching does not collapse a non-flat component to zero thickness");
        Check(ModelSessionEdits.TryMatchWorldDimensions(Basis.Identity, Vector3.One, Vector3.One * 1000000, out var large) &&
            Math.Abs(large.X.Length() / 1000000 - 1) < 1e-5 &&
            ModelSessionEdits.TryMatchWorldDimensions(Basis.Identity, Vector3.One, Vector3.One * .000001f, out var small) &&
            Math.Abs(small.X.Length() / .000001f - 1) < 1e-4,
            "World bounds matching handles large and small scale ratios");
        using var session = new KiwiModelSession();
        var moving = session.add("Box"); var reference = session.add("Box");
        moving.transform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi / 2) * Basis.FromScale(new Vector3(1, 2, 3)), new Vector3(-2, 1, 0));
        reference.transform = new Transform3D(Basis.FromScale(new Vector3(2, 4, 6)), new Vector3(3, 2, 1));
        string movingId = moving.id, referenceId = reference.id;
        var before = moving.transform;
        session.select(movingId); session.select(referenceId, true);
        string error = session.AlignComponents(ModelSessionEdits.Alignment.WorldDimensions, -1);
        Vector3 BoundsSize(KiwiModelComponent item)
        {
            var size = item.mesh!.bounds().Size; var world = session.document.world_transform(item).Basis;
            return new Vector3(Math.Abs(world.X.X)*size.X+Math.Abs(world.Y.X)*size.Y+Math.Abs(world.Z.X)*size.Z,
                Math.Abs(world.X.Y)*size.X+Math.Abs(world.Y.Y)*size.Y+Math.Abs(world.Z.Y)*size.Z,
                Math.Abs(world.X.Z)*size.X+Math.Abs(world.Y.Z)*size.Y+Math.Abs(world.Z.Z)*size.Z);
        }
        bool changed = error.Length == 0 && BoundsSize(session.document.component(movingId)!).IsEqualApprox(BoundsSize(session.document.component(referenceId)!));
        if (error.Length == 0) session.undo();
        bool undone = session.document.component(movingId)!.transform.IsEqualApprox(before);
        if (error.Length == 0) session.redo();
        bool redone = BoundsSize(session.document.component(movingId)!).IsEqualApprox(BoundsSize(session.document.component(referenceId)!));
        Check(changed && undone && redone, "World bounds alignment applies and undoes as one session action: " + error);
    }

    private void TestScaledOrientationMatching()
    {
        var original = new Basis(Quaternion.FromEuler(new Vector3(.2f, -.4f, .7f))) * Basis.FromScale(new Vector3(-2, 3, 4));
        var reference = new Basis(Quaternion.FromEuler(new Vector3(-.5f, .8f, .1f))) * Basis.FromScale(new Vector3(5, 2, 1));
        var matched = ModelSessionEdits.MatchOrientation(original, reference);
        var subjectFrame = matched.Orthonormalized();
        if (subjectFrame.Determinant() < 0) subjectFrame = new Basis(-subjectFrame.X, subjectFrame.Y, subjectFrame.Z);
        var targetFrame = reference.Orthonormalized();
        if (targetFrame.Determinant() < 0) targetFrame = new Basis(-targetFrame.X, targetFrame.Y, targetFrame.Z);
        Check(matched.IsFinite() && matched.Determinant() < 0 && subjectFrame.IsEqualApprox(targetFrame) &&
            Mathf.IsEqualApprox(matched.X.Length(), original.X.Length()) && Mathf.IsEqualApprox(matched.Y.Length(), original.Y.Length()) &&
            Mathf.IsEqualApprox(matched.Z.Length(), original.Z.Length()),
            "Orientation matching preserves mirrored nonuniform scale while aligning rotation");
        var sheared = original * new Basis(new Vector3(1, .2f, 0), new Vector3(0, 1, .3f), Vector3.Back);
        var reflectedReference = reference * Basis.FromScale(new Vector3(-1, 1, 1));
        var shearedResult = ModelSessionEdits.MatchOrientation(sheared, reflectedReference);
        var shearedFrame = shearedResult.Orthonormalized();
        if (shearedFrame.Determinant() < 0) shearedFrame = new Basis(-shearedFrame.X, shearedFrame.Y, shearedFrame.Z);
        var reflectedFrame = reflectedReference.Orthonormalized();
        if (reflectedFrame.Determinant() < 0) reflectedFrame = new Basis(-reflectedFrame.X, reflectedFrame.Y, reflectedFrame.Z);
        Check(shearedResult.IsFinite() && shearedFrame.IsEqualApprox(reflectedFrame) && Mathf.IsEqualApprox(shearedResult.Determinant(), sheared.Determinant()) &&
            Mathf.IsEqualApprox(shearedResult.X.Dot(shearedResult.Y), sheared.X.Dot(sheared.Y)) &&
            Mathf.IsEqualApprox(shearedResult.Y.Dot(shearedResult.Z), sheared.Y.Dot(sheared.Z)) &&
            Mathf.IsEqualApprox(shearedResult.Z.Dot(shearedResult.X), sheared.Z.Dot(sheared.X)),
            "Orientation matching preserves shear and handedness with a mirrored reference");
    }

    private void TestImportedSurfaceProtection()
    {
        using var source = new ArrayMesh();
        using var arrays = new GArray(); arrays.Resize((int)Mesh.ArrayType.Max);
        var vertices = new[] { Vector3.Zero, Vector3.Right, Vector3.Back, Vector3.Zero, Vector3.Left, Vector3.Forward };
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down, Vector2.One, Vector2.Left, Vector2.Up };
        arrays[(int)Mesh.ArrayType.TexUV2] = new[] { Vector2.One, Vector2.Right, Vector2.Down, Vector2.Zero, Vector2.Left, Vector2.Up };
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        using var mesh = new KiwiModelMesh { vertices = vertices };
        mesh.add_face(new[] { 0, 1, 2 }, new[] { Vector2.Zero, Vector2.Right, Vector2.Down }, 0);
        mesh.add_face(new[] { 3, 4, 5 }, new[] { Vector2.One, Vector2.Left, Vector2.Up }, 0);
        using var item = new KiwiModelComponent { id = "surface-protection", mesh = mesh, geometry_source = source };
        item.geometry_source_hash = GD.Hash(new GArray { mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors });
        using var session = new KiwiModelSession(); session.document.components.Add(item); session.select(item.id);
        string error = session.edit_mesh("Shade flat", 0);
        Check(error.Length == 0 && item.geometry_source is ArrayMesh rebuilt &&
            rebuilt.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length == vertices.Length,
            "Distinct triangles with coincident vertices remain editable and retain their second UV channel");
        using var ambiguousSource = new ArrayMesh();
        using var ambiguousArrays = arrays.Duplicate(true);
        ambiguousArrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Back, Vector3.Zero, Vector3.Right, Vector3.Back };
        ambiguousSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, ambiguousArrays);
        using var ambiguousMesh = new KiwiModelMesh { vertices = ambiguousArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array() };
        ambiguousMesh.add_face(new[] { 0, 1, 2 }, new[] { Vector2.Zero, Vector2.Right, Vector2.Down }, 0);
        ambiguousMesh.add_face(new[] { 3, 4, 5 }, new[] { Vector2.One, Vector2.Left, Vector2.Up }, 0);
        using var ambiguousItem = new KiwiModelComponent { id = "ambiguous-surfaces", mesh = ambiguousMesh, geometry_source = ambiguousSource };
        ambiguousItem.geometry_source_hash = GD.Hash(new GArray { ambiguousMesh.vertices, ambiguousMesh.faces, ambiguousMesh.uv, ambiguousMesh.materials, ambiguousMesh.corner_colors });
        session.document.components.Add(ambiguousItem); session.select(ambiguousItem.id);
        error = session.edit_mesh("Shade flat", 0);
        Check(error.Length == 0 && ambiguousItem.geometry_source is ArrayMesh overlapResult &&
            overlapResult.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length == 6,
            "Overlapping imported triangles with distinct UVs remain editable and retain their other channels");
        session.begin();
        var editing = session.document.component(ambiguousItem.id)!;
        var oldUv = (Vector2[])editing.mesh!.uv[0].Clone();
        editing.mesh.uv[0] = oldUv.Select(value => value + new Vector2(2, 1)).ToArray();
        string manualError = ModelUvImportedEdit.Complete(session, ambiguousItem.id);
        if (manualError.Length == 0) session.commit("Edit UV coordinates"); else session.cancel();
        var manualItem = session.document.component(ambiguousItem.id)!;
        bool manualUpdated = manualError.Length == 0 && manualItem.geometry_source is ArrayMesh manualSource &&
            manualSource.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length == 6 &&
            manualItem.geometry_source_hash == GD.Hash(new GArray { manualItem.mesh!.vertices, manualItem.mesh.faces,
                manualItem.mesh.uv, manualItem.mesh.materials, manualItem.mesh.corner_colors });
        session.undo();
        bool manualUndone = session.document.component(ambiguousItem.id)!.mesh!.uv[0].SequenceEqual(oldUv);
        session.redo();
        bool manualRedone = session.document.component(ambiguousItem.id)!.mesh!.uv[0].SequenceEqual(oldUv.Select(value => value + new Vector2(2, 1)));
        Check(manualUpdated && manualUndone && manualRedone,
            "Manual imported UV edits preserve surface data and undo and redo together: " + manualError);
        using (var uvEdit = ambiguousMesh.copy_mesh())
        using (var shading = new ModelImportedShading())
        {
            uvEdit.uv[0] = ambiguousMesh.uv[0].Select(value => value + new Vector2(3, 2)).ToArray();
            uvEdit.uv[1] = ambiguousMesh.uv[1].Select(value => value + new Vector2(-4, 3)).ToArray();
            using var uvResult = shading.rebuild(ambiguousSource, uvEdit, false, useTopologyUv: true, sourceTopology: ambiguousMesh);
            using var uvData = uvResult?.SurfaceGetArrays(0);
            var actualUv = uvData?[(int)Mesh.ArrayType.TexUV].AsVector2Array() ?? Array.Empty<Vector2>();
            var actualUv2 = uvData?[(int)Mesh.ArrayType.TexUV2].AsVector2Array() ?? Array.Empty<Vector2>();
            var expectedUv = uvEdit.uv.SelectMany(values => values).ToArray();
            var expectedUv2 = ambiguousArrays[(int)Mesh.ArrayType.TexUV2].AsVector2Array();
            Check(actualUv.Length == 6 && actualUv2.Length == 6 && Enumerable.Range(0, 6).All(index =>
                Enumerable.Range(0, 6).Any(original => actualUv[index] == expectedUv[original] && actualUv2[index] == expectedUv2[original])),
                "Editing UVs on distinguishable overlapping triangles retains their other corner channels");
        }
        using var indistinctSource = new ArrayMesh();
        using var indistinctArrays = ambiguousArrays.Duplicate(true);
        indistinctArrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down, Vector2.Zero, Vector2.Right, Vector2.Down };
        indistinctSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, indistinctArrays);
        using var indistinctMesh = new KiwiModelMesh { vertices = ambiguousMesh.vertices };
        indistinctMesh.add_face(new[] { 0, 1, 2 }, new[] { Vector2.Zero, Vector2.Right, Vector2.Down }, 0);
        indistinctMesh.add_face(new[] { 3, 4, 5 }, new[] { Vector2.Zero, Vector2.Right, Vector2.Down }, 0);
        using var indistinctItem = new KiwiModelComponent { id = "indistinct-surfaces", mesh = indistinctMesh, geometry_source = indistinctSource };
        indistinctItem.geometry_source_hash = GD.Hash(new GArray { indistinctMesh.vertices, indistinctMesh.faces, indistinctMesh.uv, indistinctMesh.materials, indistinctMesh.corner_colors });
        session.document.components.Add(indistinctItem); session.select(indistinctItem.id);
        error = session.edit_mesh("Shade flat", 0);
        Check(error.Contains("could not preserve the imported surface attributes") && indistinctItem.mesh == indistinctMesh && indistinctItem.geometry_source == indistinctSource,
            "Indistinguishable overlapping imported triangles are retained without losing their additional UV channel");
    }

    private void TestModifierFailures()
    {
        using var primitives = new ModelPrimitives();
        using var box = (KiwiModelMesh)primitives.box(Vector3.One);
        using var modifiers = new ModelModifiers();
        using var zero = (KiwiModelMesh)modifiers.apply(box, new Settings { ["type"] = "Bevel", ["amount"] = 0.0 });
        using var invalid = (KiwiModelMesh)modifiers.apply(box, new Settings { ["type"] = "Bevel", ["amount"] = -1.0 });
        using var nonfinite = (KiwiModelMesh)modifiers.apply(box, new Settings { ["type"] = "Smooth", ["amount"] = double.NaN });
        Check(!zero.HasMeta("boolean_error") && zero.vertices.SequenceEqual(box.vertices), "Zero bevel width is an identity operation");
        Check(invalid.HasMeta("boolean_error") && invalid.vertices.SequenceEqual(box.vertices),
            "A failed bevel reports an error and retains its input");
        Check(nonfinite.HasMeta("boolean_error") && nonfinite.vertices.SequenceEqual(box.vertices),
            "A non-finite modifier value reports an error and retains its input");
        using var component = new KiwiModelComponent { mesh = box };
        component.modifiers.Add(new Settings { ["type"] = "Bevel", ["amount"] = -1.0 });
        component.modifiers.Add(new Settings { ["type"] = "Linear array", ["amount"] = 2.0, ["count"] = 2 });
        using var failedStack = (KiwiModelMesh)modifiers.evaluate(component);
        Check(failedStack.HasMeta("boolean_error") && failedStack.GetMeta("boolean_error").AsString().Contains("Modifier 1 (Bevel)") &&
            failedStack.GetMeta("boolean_error").AsString().Contains("Later modifiers were not evaluated") && failedStack.vertices.SequenceEqual(box.vertices),
            "A failed modifier stops the rest of the stack");
        component.modifiers[0] = new Settings { ["type"] = "Boolean" };
        using var missingCutter = (KiwiModelMesh)modifiers.evaluate(component);
        Check(missingCutter.HasMeta("boolean_error") && missingCutter.vertices.SequenceEqual(box.vertices),
            "A missing Boolean cutter stops later modifiers");
    }

    private void TestSubdivisionLimitAtomicity()
    {
        const int count = 400;
        using var mesh = new KiwiModelMesh();
        var vertices = new Vector3[count * 4];
        var faces = new Godot.Collections.Array<int[]>();
        var uvs = new Godot.Collections.Array<Vector2[]>();
        for (int face = 0; face < count; face++)
        {
            int index = face * 4; Vector3 origin = Vector3.Right * (face * 2);
            vertices[index] = origin; vertices[index + 1] = origin + Vector3.Right;
            vertices[index + 2] = origin + Vector3.Right + Vector3.Back; vertices[index + 3] = origin + Vector3.Back;
            faces.Add(new[] { index, index + 1, index + 2, index + 3 });
            uvs.Add(new[] { Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down });
        }
        mesh.vertices = vertices; mesh.faces = faces; mesh.uv = uvs; mesh.materials = new int[count];
        using var modifiers = new ModelModifiers();
        using var result = (KiwiModelMesh)modifiers.apply(mesh, new Settings { ["type"] = "Subdivision", ["count"] = 3 });
        Check(result.HasMeta("boolean_error") && result.faces.Count == count && result.vertices.SequenceEqual(vertices),
            "Subdivision retains its entire input when a later requested level exceeds the budget");
    }

    private void TestSolidifyBoundaryMaterials()
    {
        using var mesh = new KiwiModelMesh();
        mesh.vertices = new[] { Vector3.Zero, Vector3.Right, Vector3.Right + Vector3.Back, Vector3.Back,
            Vector3.Right * 3, Vector3.Right * 4, Vector3.Right * 4 + Vector3.Back, Vector3.Right * 3 + Vector3.Back };
        mesh.add_face(new[] { 0, 1, 2, 3 }, Array.Empty<Vector2>(), 2);
        mesh.add_face(new[] { 4, 5, 6, 7 }, Array.Empty<Vector2>(), 5);
        using var modifiers = new ModelModifiers();
        using var result = (KiwiModelMesh)modifiers.apply(mesh, new Settings { ["type"] = "Solidify", ["amount"] = .2 });
        Check(result.faces.Count == 12 && result.materials.Length == 12 &&
            Enumerable.Range(4, 8).All(face => result.materials[face] == (result.faces[face][0] < 4 ? 2 : 5)),
            "Solidify boundary walls inherit the material of their adjacent source faces");
        using var zero = (KiwiModelMesh)modifiers.apply(mesh, new Settings { ["type"] = "Solidify", ["amount"] = 0.0 });
        Check(zero.faces.Count == mesh.faces.Count && zero.vertices.SequenceEqual(mesh.vertices),
            "Zero solidify thickness leaves the source geometry unchanged");
        using var outward = (KiwiModelMesh)modifiers.apply(mesh, new Settings { ["type"] = "Solidify", ["amount"] = -.2 });
        Check(outward.faces.Count == result.faces.Count && result.normal(0).Dot(mesh.normal(0)) > .999f &&
            outward.normal(0).Dot(mesh.normal(0)) < -.999f && outward.normal(2).Dot(mesh.normal(0)) > .999f,
            "Negative solidify thickness keeps the displaced shell outward-facing");
    }

    private void TestTrianglePairs()
    {
        using var session = new KiwiModelSession();
        using var geometry = new ModelGeometryOperations();
        var component = session.add("Plane");
        string id = component.id;
        var topology = new ModelGeometryOperations.Topology();
        topology.Points.AddRange(new[] { Vector3.Zero, Vector3.Right, Vector3.Right + Vector3.Back, Vector3.Back });
        var a = Vector2.Zero;
        var b = Vector2.Right;
        var c = Vector2.One;
        var d = Vector2.Down;
        topology.AddFace(new[] { 0, 1, 2 }, new[] { a, b, c }, 2);
        topology.AddFace(new[] { 0, 2, 3 }, new[] { a, c, d }, 2);
        topology.CornerNormals[0] = new[] { Vector3.Up, Vector3.Up, Vector3.Up };
        topology.CornerNormals[1] = new[] { Vector3.Right, Vector3.Right, Vector3.Right };

        using var splitNormals = (KiwiModelMesh)topology.Build();
        Check(geometry.JoinTrianglePairs(splitNormals, null) == null,
            "Triangle pairing preserves discontinuous custom normals");
        topology.CornerNormals[1] = new[] { Vector3.Up, Vector3.Up, Vector3.Up };
        using var baseline = (KiwiModelMesh)topology.Build();
        var joinedWithNormals = geometry.JoinTrianglePairs(baseline, null);
        Check(joinedWithNormals.HasValue, "Coplanar triangles with custom corner normals join into a quad");
        if (joinedWithNormals is { } joinedNormalsResult)
        {
            using var joinedMesh = (KiwiModelMesh)joinedNormalsResult.Mesh;
            var outputFace = joinedMesh.faces[0];
            var outputNormals = joinedMesh.corner_normals[0];
            bool normalsFollowCorners = outputFace.Length == 4 && outputNormals.Length == 4;
            for (int corner = 0; normalsFollowCorners && corner < outputFace.Length; corner++)
                normalsFollowCorners = outputNormals[corner].IsEqualApprox(Vector3.Up);
            Check(normalsFollowCorners,
                "Triangle-to-quad conversion preserves compatible corner normals");
        }
        Check(geometry.JoinTrianglePairs(baseline, new[] { 0 }) == null,
            "Triangle pairing respects the selected faces");
        topology.Materials[1] = 1;
        using var splitMaterial = topology.Build();
        Check(geometry.JoinTrianglePairs(splitMaterial, null) == null, "Triangle pairing preserves material boundaries");
        topology.Materials[1] = 2;
        topology.Uv[1] = new[] { a, c + Vector2.Right, d };
        using var seam = topology.Build();
        Check(geometry.JoinTrianglePairs(seam, null) == null, "Triangle pairing preserves UV seams");
        topology.Uv[1] = new[] { a, c, d };
        topology.MarkUvSeam(0, 2);
        using var markedSeam = topology.Build();
        Check(geometry.JoinTrianglePairs(markedSeam, null) == null,
            "Triangle pairing preserves an explicitly marked seam even when UV coordinates match");
        topology = new ModelGeometryOperations.Topology();
        topology.Points.AddRange(new[] { Vector3.Zero, Vector3.Right, Vector3.Right + Vector3.Back, Vector3.Back });
        topology.AddFace(new[] { 0, 1, 2 }, new[] { a, b, c }, 2);
        topology.AddFace(new[] { 0, 2, 3 }, new[] { a, c, d }, 2);
        topology.CornerColors[0] = new[] { Colors.Red, Colors.Red, Colors.Red };
        topology.CornerColors[1] = new[] { Colors.Blue, Colors.Blue, Colors.Blue };
        using var splitColors = topology.Build();
        Check(geometry.JoinTrianglePairs(splitColors, null) == null,
            "Triangle pairing preserves discontinuous corner colors");
        topology.CornerColors[1] = new[] { Colors.Red, Colors.Red, Colors.Red };
        using var matchingColors = topology.Build();
        var joinedColors = geometry.JoinTrianglePairs(matchingColors, null);
        Check(joinedColors.HasValue, "Triangle pairing allows matching corner colors");
        if (joinedColors is { } colorResult) colorResult.Mesh.Dispose();
        topology.Points[3] += Vector3.Up;
        using var folded = topology.Build();
        Check(geometry.JoinTrianglePairs(folded, null) == null, "Triangle pairing preserves creased edges");

        // A perfect middle square is locally cheaper than either outer
        // trapezoid. Greedy pairing would join only the middle two triangles;
        // the alternating-path pass must recover two valid quads instead.
        using var strip = new KiwiModelMesh
        {
            vertices = new[] { new Vector3(0,0,0), new Vector3(1,0,0), new Vector3(1,0,1),
                new Vector3(0,0,1), new Vector3(.5f,0,-1), new Vector3(.5f,0,2) }
        };
        void StripFace(int[] face)
        {
            strip.add_face(face, face.Select(i => new Vector2(strip.vertices[i].X, strip.vertices[i].Z)).ToArray(), 2);
        }
        StripFace(new[] { 1,0,4 });
        StripFace(new[] { 0,1,2 });
        StripFace(new[] { 0,2,3 });
        StripFace(new[] { 3,2,5 });
        var improved = geometry.JoinTrianglePairs(strip, null);
        var repeated = geometry.JoinTrianglePairs(strip, null);
        using var improvedMesh = improved?.Mesh as KiwiModelMesh;
        using var repeatedMesh = repeated?.Mesh as KiwiModelMesh;
        Check(improvedMesh != null && repeatedMesh != null && Valid(improvedMesh) &&
            improvedMesh.faces.Count == 2 && improvedMesh.faces.All(face => face.Length == 4) &&
            improvedMesh.vertices.SequenceEqual(strip.vertices) &&
            improvedMesh.materials.All(material => material == 2) &&
            Enumerable.Range(0, improvedMesh.faces.Count).All(i => improvedMesh.faces[i].SequenceEqual(repeatedMesh.faces[i])),
            "Bounded alternating quad matching avoids a greedy trap, preserves topology and is deterministic");

        component.mesh = baseline;
        session.mode = "Face";
        session.elements = new[] { 0, 1 };
        Check(session.edit_mesh("Triangles to Quads", 0) == "", "The modeling session converts adjacent triangles into an editable quad");
        var quad = session.document.component(id)!.mesh!;
        Check(Valid(quad) && quad.vertices.SequenceEqual(baseline.vertices) && quad.faces.Count == 1
            && quad.faces[0].Length == 4 && quad.materials[0] == 2 && quad.normal(0).Dot(baseline.normal(0)) > .999f
            && session.elements.SequenceEqual(new[] { 0 }), "The quad preserves vertices, face winding, material and selection");
        session.undo();
        bool split = session.document.component(id)!.mesh!.faces.Count == 2 && session.elements.SequenceEqual(new[] { 0, 1 });
        session.redo();
        Check(split && session.document.component(id)!.mesh!.faces.Count == 1 && session.elements.SequenceEqual(new[] { 0 }),
            "Triangle pairing and selection undo and redo together");
    }

    private void TestMultipleHoleCap()
    {
        var topology = new ModelGeometryOperations.Topology();
        topology.Points.AddRange(new[]
        {
            new Vector3(-4, 0, -4), new Vector3(4, 0, -4), new Vector3(4, 0, 4), new Vector3(-4, 0, 4),
            new Vector3(-2, 0, -1), new Vector3(-1, 0, -1), new Vector3(-1, 0, 0), new Vector3(-2, 0, 0),
            new Vector3(1, 0, 1), new Vector3(2, 0, 1), new Vector3(2, 0, 2), new Vector3(1, 0, 2)
        });
        Vector3 normal = Vector3.Up;
        Vector3 axis = Vector3.Right;
        Vector3 u = normal.Cross(axis).Normalized(), v = normal.Cross(u).Normalized();
        Vector2 Project(int index) => new(topology.Points[index].Dot(u), topology.Points[index].Dot(v));
        double Area(int[] contour)
        {
            double area = 0;
            for (int i = 0; i < contour.Length; i++)
            {
                Vector2 a = Project(contour[i]), b = Project(contour[(i + 1) % contour.Length]);
                area += (double)a.X * b.Y - (double)b.X * a.Y;
            }
            return area * .5;
        }
        int[] outer = { 0, 1, 2, 3 };
        int[] firstHole = { 4, 5, 6, 7 };
        int[] secondHole = { 8, 9, 10, 11 };
        if (Area(outer) < 0) Array.Reverse(outer);
        if (Area(firstHole) > 0) Array.Reverse(firstHole);
        if (Area(secondHole) > 0) Array.Reverse(secondHole);

        bool capped = ModelGeometryOperations.BridgeCapWithHoles(topology, outer,
            new[] { firstHole, secondHole }, normal);
        // The expected cap is 8x8 with two 1x1 holes. Triangles are emitted
        // only after containment, contour-crossing and coverage checks pass.
        double triangleArea = topology.Faces.Sum(face =>
        {
            Vector3 a = topology.Points[face[0]], b = topology.Points[face[1]], c = topology.Points[face[2]];
            return (double)(b - a).Cross(c - a).Length() * .5;
        });
        Check(capped && topology.Faces.Count == 14 && Math.Abs(triangleArea - 62) < 1e-3 &&
            topology.Faces.All(face => face.Length == 3),
            "Plane cap triangulation fills a contour with two separate holes without covering either opening");

        var ambiguous = new ModelGeometryOperations.Topology();
        ambiguous.Points.AddRange(new[]
        {
            new Vector3(-10, 0, -10), new Vector3(10, 0, -10), new Vector3(10, 0, 10), new Vector3(-10, 0, 10),
            new Vector3(-3, 0, -3), new Vector3(3, 0, -3), new Vector3(3, 0, 3), new Vector3(-3, 0, 3),
            new Vector3(5, 0, 5), new Vector3(6, 0, 5), new Vector3(6, 0, 6), new Vector3(5, 0, 6),
            new Vector3(-1, 0, -1), new Vector3(1, 0, -1), new Vector3(1, 0, 1), new Vector3(-1, 0, 1)
        });
        int[] broadHole = { 4, 5, 6, 7 };
        int[] separateHole = { 8, 9, 10, 11 };
        int[] nestedHole = { 12, 13, 14, 15 };
        double SignedAreaOn(ModelGeometryOperations.Topology source, int[] contour)
        {
            double area = 0;
            for (int i = 0; i < contour.Length; i++)
            {
                var a = new Vector2(source.Points[contour[i]].Dot(u), source.Points[contour[i]].Dot(v));
                var b = new Vector2(source.Points[contour[(i + 1) % contour.Length]].Dot(u),
                    source.Points[contour[(i + 1) % contour.Length]].Dot(v));
                area += (double)a.X * b.Y - (double)b.X * a.Y;
            }
            return area * .5;
        }
        foreach (var hole in new[] { broadHole, separateHole, nestedHole })
            if (SignedAreaOn(ambiguous, hole) > 0) Array.Reverse(hole);
        int[] ambiguousOuter = { 0, 1, 2, 3 };
        if (SignedAreaOn(ambiguous, ambiguousOuter) < 0) Array.Reverse(ambiguousOuter);
        bool rejectedNestedSibling = !ModelGeometryOperations.BridgeCapWithHoles(ambiguous,
            ambiguousOuter, new[] { broadHole, separateHole, nestedHole }, normal);
        Check(rejectedNestedSibling,
            "Plane cap rejects nested contours incorrectly passed as sibling holes, regardless of list order");
    }

    private void TestNestedHoleCap()
    {
        var topology = new ModelGeometryOperations.Topology();
        var loops = new System.Collections.Generic.List<int[]>();
        void AddSquare(float half)
        {
            int start = topology.Points.Count;
            topology.Points.AddRange(new[]
            {
                new Vector3(-half, 0, -half), new Vector3(half, 0, -half),
                new Vector3(half, 0, half), new Vector3(-half, 0, half)
            });
            loops.Add(new[] { start, start + 1, start + 2, start + 3 });
        }
        AddSquare(5); // Filled outer island.
        AddSquare(3); // First opening.
        AddSquare(2); // Solid island inside that opening.
        AddSquare(1); // Opening inside the nested island.
        var boundaries = new System.Collections.Generic.List<int[]>();
        bool complete = ModelGeometryOperations.CapPlaneLoops(topology, loops, Vector3.Up, boundaries);
        double area = topology.Faces.Sum(face =>
        {
            Vector3 a = topology.Points[face[0]], b = topology.Points[face[1]], c = topology.Points[face[2]];
            return (double)(b - a).Cross(c - a).Length() * .5;
        });
        Check(complete && Math.Abs(area - 76) < 1e-3 && boundaries.Count == 4,
            "Plane cap parity preserves a solid island and a second opening nested inside a hole");
    }

    private void TestCatmullClark()
    {
        using var geometry = new ModelGeometryOperations();
        var topology = new ModelGeometryOperations.Topology();
        topology.Points.AddRange(new[]
        {
            new Vector3(-1, 0, -1), new Vector3(1, 0, -1),
            new Vector3(1, 0, 1), new Vector3(-1, 0, 1)
        });
        topology.AddFace(new[] { 0, 1, 2, 3 }, new[]
        {
            Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Up
        }, 0);
        topology.MarkHard(0, 1);
        using var source = (KiwiModelMesh)topology.Build();
        using var result = (KiwiModelMesh)geometry.catmull_clark(source);
        Check(Valid(result) && result.smooth && result.vertices.Length == 9 && result.faces.Count == 4 &&
            result.faces.All(face => face.Length == 4) &&
            result.vertices[0].IsEqualApprox(new Vector3(-.75f, 0, -.75f)) &&
            result.vertices[2].IsEqualApprox(new Vector3(.75f, 0, .75f)) && result.hard_edges.Length == 4,
            "Catmull-Clark creates quads, applies boundary vertex rules and splits marked creases");

        using var cube = KiwiModelPrimitives.box(Vector3.One * 2);
        using var smoothCube = (KiwiModelMesh)geometry.catmull_clark(cube);
        Check(smoothCube.vertices.Length == cube.vertices.Length + 18 && smoothCube.faces.Count == 24 &&
            Enumerable.Range(0, cube.vertices.Length).All(index =>
                smoothCube.vertices[index].IsEqualApprox(cube.vertices[index] * (5f / 9f))),
            "Catmull-Clark applies the valence-three interior vertex rule on a closed cube and creates four quads per face");

        var authored = new ModelGeometryOperations.Topology();
        authored.Points.AddRange(new[]
        {
            new Vector3(-1, 0, -1), new Vector3(1, 0, -1),
            new Vector3(1, 0, 1), new Vector3(-1, 0, 1)
        });
        Vector3[] customNormals =
        {
            (Vector3.Up + Vector3.Forward).Normalized(), (Vector3.Up + Vector3.Right).Normalized(),
            (Vector3.Up - Vector3.Forward).Normalized(), (Vector3.Up - Vector3.Right).Normalized()
        };
        authored.AddFace(new[] { 0, 1, 2, 3 }, new[]
        {
            Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Up
        }, normals: customNormals);
        using var authoredMesh = (KiwiModelMesh)authored.Build();
        using var smoothAuthored = (KiwiModelMesh)geometry.catmull_clark(authoredMesh);
        bool carriedNormals = smoothAuthored.corner_normals.Count == 4;
        for (int corner = 0; carriedNormals && corner < 4; corner++)
        {
            var normals = smoothAuthored.corner_normals[corner];
            Vector3 midpoint = (customNormals[corner] + customNormals[(corner + 1) % 4]).Normalized();
            carriedNormals = normals.Length == 4 && normals[0].IsEqualApprox(customNormals[corner]) &&
                normals[1].IsEqualApprox(midpoint) && normals.All(normal => normal.IsFinite() && !normal.IsZeroApprox());
        }
        Check(carriedNormals,
            "Catmull-Clark retains authored split normals at source corners and interpolates them at new edge corners");

        var partiallyAuthored = new ModelGeometryOperations.Topology();
        partiallyAuthored.Points.AddRange(authored.Points);
        Vector3[] sparseNormals = { customNormals[0], Vector3.Zero, customNormals[2], Vector3.Zero };
        partiallyAuthored.AddFace(new[] { 0, 1, 2, 3 }, new[]
        {
            Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Up
        }, normals: sparseNormals);
        using var sparseMesh = (KiwiModelMesh)partiallyAuthored.Build();
        // Build fills unauthored normals for serialization; explicitly
        // exercise the supported sparse imported representation here.
        sparseMesh.corner_normals[0]=sparseNormals;
        using var smoothSparse = (KiwiModelMesh)geometry.catmull_clark(sparseMesh);
        Check(smoothSparse.corner_normals.Count == 4 &&
            smoothSparse.corner_normals[0][0].IsEqualApprox(customNormals[0]) &&
            smoothSparse.corner_normals[0][1].IsEqualApprox(customNormals[0]) &&
            smoothSparse.corner_normals[2][0].IsEqualApprox(customNormals[2]) &&
            smoothSparse.corner_normals.All(face => face.All(normal => normal.IsFinite())),
            "Catmull-Clark retains valid authored normals on faces with some un-authored corners");
    }

    private void TestComponentAlignment()
    {
        using var session = new KiwiModelSession();
        var group = session.add("Box");
        group.transform = new Transform3D(new Basis(Vector3.Up, .7f) * Basis.FromScale(new Vector3(2, 1, .5f)), new Vector3(8, 0, -2));
        string groupId = group.id;
        string left = session.add("Box", new Settings(), new Vector3(-4, 1, 0)).id;
        string middle = session.add("Box", new Settings(), new Vector3(-3, 2, 0)).id;
        string right = session.add("Box", new Settings(), new Vector3(6, 4, 0)).id;
        session.document.component(right)!.transform = new Transform3D(new Basis(Vector3.Up, .4f) * Basis.FromScale(new Vector3(2, 3, 4)), new Vector3(6, 4, 0));
        session.reparent_components(new Godot.Collections.Array<string> { middle }, groupId);
        session.select(left);
        session.select(middle, true);
        session.select(right, true);
        Transform3D World(string id) => session.document.world_transform(session.document.component(id)!);
        var original = World(middle);
        Check(session.AlignComponents(ModelSessionEdits.Alignment.Center, 1) == "" &&
            Mathf.IsEqualApprox(World(middle).Origin.Y, 4) && Mathf.IsEqualApprox(World(middle).Origin.X, -3) &&
            session.document.component(middle)!.parent_id == groupId, "Center alignment respects the requested world axis and preserves parenting");
        session.undo();
        Check(World(middle).IsEqualApprox(original) && World(left).Origin == new Vector3(-4, 1, 0), "Alignment of multiple components undoes in one step");
        session.redo();
        Check(Mathf.IsEqualApprox(World(left).Origin.Y, 4) && Mathf.IsEqualApprox(World(middle).Origin.Y, 4),
            "Alignment of multiple components redoes in one step");
        session.undo();
        Check(session.AlignComponents(ModelSessionEdits.Alignment.Orientation, -1) == "" &&
            new Basis(World(middle).Basis.GetRotationQuaternion()).IsEqualApprox(new Basis(World(right).Basis.GetRotationQuaternion())) &&
            World(middle).Origin.IsEqualApprox(original.Origin), "Matching orientation preserves the component's world center");
        Check(session.AlignComponents(ModelSessionEdits.Alignment.Dimensions, -1) == "" &&
            World(middle).Basis.Scale.IsEqualApprox(World(right).Basis.Scale), "Matching dimensions respects modeled bounds and scale");
        Check(session.AlignComponents(ModelSessionEdits.Alignment.Distribute, 0) == "" &&
            Mathf.IsEqualApprox(World(middle).Origin.X, 1) && World(left).Origin.IsEqualApprox(new Vector3(-4, 1, 0)) &&
            World(right).Origin.IsEqualApprox(new Vector3(6, 4, 0)), "Distribution spaces world centers evenly and preserves both endpoints");
        session.select(left);
        session.select(right, true);
        session.select(middle, true);
        Check(session.AlignComponents(ModelSessionEdits.Alignment.Between, -1) == "" &&
            World(middle).Origin.IsEqualApprox(new Vector3(1, 2.5f, 0)),
            "Place between moves the last selected component to the midpoint of the two endpoints");
        session.document.component(left)!.locked = true;
        Check(session.AlignComponents(ModelSessionEdits.Alignment.Center, -1).Length > 0, "Alignment refuses to move a locked selection");

        using var small = new KiwiModelSession();
        var moving = small.add("Box");
        var target = small.add("Box");
        moving.transform = new Transform3D(Basis.FromScale(Vector3.One * 1e-7f), new Vector3(1e-6f, 0, 0));
        target.transform = new Transform3D(Basis.FromScale(Vector3.One * 2e-7f), new Vector3(2e-6f, 0, 0));
        small.select(moving.id);
        small.select(target.id, true);
        Check(small.AlignComponents(ModelSessionEdits.Alignment.Center, 0) == "" &&
            small.document.component(moving.id)!.transform.Origin.X == 2e-6f,
            "Center alignment preserves small but meaningful movements");
        Check(small.AlignComponents(ModelSessionEdits.Alignment.Dimensions, -1) == "" &&
            Math.Abs(small.document.component(moving.id)!.transform.Basis.X.X - 2e-7f) < 1e-12f,
            "Dimension matching supports small nonzero geometry");

        var tinyParent = small.add("Box");
        tinyParent.transform = new Transform3D(Basis.FromScale(Vector3.One * .001f), Vector3.Zero);
        moving.parent_id = tinyParent.id;
        moving.transform = new Transform3D(Basis.Identity, Vector3.Zero);
        small.select(moving.id);
        small.select(target.id, true);
        Check(small.AlignComponents(ModelSessionEdits.Alignment.Center, 0) == "" &&
            Math.Abs(small.document.world_transform(moving).Origin.X - 2e-6f) < 1e-10f,
            "Alignment supports a small invertible parent transform");

        using var flat = new KiwiModelSession();
        var firstPlane = flat.add("Plane");
        var secondPlane = flat.add("Plane");
        secondPlane.transform = new Transform3D(Basis.FromScale(new Vector3(2, 1, 3)), Vector3.Zero);
        flat.select(firstPlane.id);
        flat.select(secondPlane.id, true);
        Check(flat.AlignComponents(ModelSessionEdits.Alignment.Dimensions, -1) == "" &&
            Math.Abs(firstPlane.transform.Basis.X.Length() - 2) < 1e-5f &&
            Math.Abs(firstPlane.transform.Basis.Z.Length() - 3) < 1e-5f,
            "Dimension matching preserves a common flat axis");

        using var miniature=new KiwiModelDocument();
        var smallFrame=new Transform3D(Basis.FromEuler(new Vector3(.2f,-.3f,.1f))*
            Basis.FromScale(new Vector3(.001f,.002f,.003f)),new Vector3(.002f,.003f,.004f));
        var miniaturePart=new KiwiModelComponent { id=Guid.NewGuid().ToString("N"),transform=smallFrame };
        miniature.components.Add(miniaturePart);
        Check(miniature.validate().Length==0,"A model document accepts small invertible component transforms");
        using(var operations=new ModelDocumentOperations())
        using(var values=operations.transform_values(smallFrame))
        {
            var rotation=values["rotation"].AsVector3()*(Mathf.Pi/180);
            var restored=Basis.FromEuler(rotation)*Basis.FromScale(values["scale"].AsVector3())*values["model_basis_residual"].AsBasis();
            Check((restored.X-smallFrame.Basis.X).Length()<1e-7f&&
                (restored.Y-smallFrame.Basis.Y).Length()<1e-7f&&
                (restored.Z-smallFrame.Basis.Z).Length()<1e-7f,
                "Small model transforms survive scene property decomposition");
        }
        var reflected=Basis.FromEuler(new Vector3(0,.6f,0))*Basis.FromScale(new Vector3(-2,3,4));
        reflected.Y+=reflected.X*.2f;
        using(var operations=new ModelDocumentOperations())
        using(var values=operations.transform_values(new Transform3D(reflected,new Vector3(1,2,3))))
        {
            var rotation=values["rotation"].AsVector3()*(Mathf.Pi/180);
            var restored=Basis.FromEuler(rotation)*Basis.FromScale(values["scale"].AsVector3())*values["model_basis_residual"].AsBasis();
            Check(restored.IsEqualApprox(reflected),"Reflected, sheared model transforms survive scene property decomposition");
        }
        miniaturePart.transform=new Transform3D(Basis.FromScale(new Vector3(.001f,0,.003f)),Vector3.Zero);
        Check(miniature.validate().Length>0,"A model document still rejects singular component transforms");
    }

    private void TestSeparateSafety()
    {
        using var session=new KiwiModelSession();
        var item=session.add("Box");string id=item.id;int faces=item.mesh!.faces.Count;
        session.mode="Face";session.elements=new[]{0};
        item.modifiers.Add(new Settings { ["type"]="Twist",["enabled"]=true });
        Check(session.separate_faces().Contains("modifiers",StringComparison.Ordinal)&&
            session.document.components.Count==1&&item.mesh.faces.Count==faces,
            "Face separation refuses to discard live modifiers");
        item.modifiers.Clear();
        using var shaped=new ArrayMesh();shaped.AddBlendShape("Expression");item.geometry_source=shaped;
        Check(session.separate_faces().Contains("blend-shape",StringComparison.Ordinal)&&session.document.components.Count==1,
            "Face separation refuses a stale imported blend-shape source");
        using(var plainSource=new ArrayMesh())
        using(var otherSource=new ArrayMesh())
        using(var staleBinding=new KiwiRigBinding{source_mesh=otherSource,rigid_bone_id="bone"})
        {
            item.geometry_source=plainSource;item.binding=staleBinding;
            Check(session.separate_faces().Contains("surface source",StringComparison.Ordinal)&&
                session.document.components.Count==1&&item.geometry_source==plainSource&&item.binding==staleBinding,
                "Separating a mismatched rigid import preserves its original surface data");
            item.binding=null;
        }
        item.geometry_source=null;session.elements=Enumerable.Range(0,faces).ToArray();
        Check(session.separate_faces().Length>0&&session.document.components.Count==1,
            "Face separation cannot leave an empty original component");
        item.modifiers.Add(new Settings { ["type"]="Twist",["enabled"]=false,["amount"]=.25 });
        session.elements=new[]{0};string error=session.separate_faces();var piece=session.primary();
        Check(error.Length==0&&piece!=null&&piece.id!=id&&session.document.component(id)!.mesh!.faces.Count+piece.mesh!.faces.Count==faces,
            "Face separation creates two editable components without losing faces");
        Check(piece!=null&&piece.modifiers.Count==1&&session.document.component(id)!.modifiers.Count==1&&
            !piece.modifiers[0]["enabled"].AsBool()&&!session.document.component(id)!.modifiers[0]["enabled"].AsBool(),
            "Face separation retains disabled modifiers on both editable pieces");
        if(piece!=null&&piece.modifiers.Count>0)piece.modifiers[0]["amount"]=.5;
        Check(session.document.component(id)!.modifiers[0]["amount"].AsDouble()==.25,
            "Separated modifier settings are independent");
        session.undo();
        Check(session.document.components.Count==1&&session.document.component(id)!.mesh!.faces.Count==faces,
            "Undo restores the original component after face separation");
    }

    private void TestSeparateBlendShapes()
    {
        foreach(var mode in new[]{Mesh.BlendShapeMode.Relative,Mesh.BlendShapeMode.Normalized})
            TestSeparateBlendShapeMode(mode);
    }

    private void TestSeparateBlendShapeMode(Mesh.BlendShapeMode mode)
    {
        using var source = new ArrayMesh { BlendShapeMode = mode };
        source.AddBlendShape("Expression");
        var materials = new Godot.Collections.Array<Material> { new StandardMaterial3D(), new StandardMaterial3D() };
        for (int surface = 0; surface < 2; surface++)
        {
            Vector3 offset=Vector3.Right*surface*3;
            var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
            var points=new[]{offset,offset+Vector3.Right,offset+Vector3.Up};
            arrays[(int)Mesh.ArrayType.Vertex]=points;
            arrays[(int)Mesh.ArrayType.TexUV]=new[]{Vector2.Zero,Vector2.Right,Vector2.Down};
            arrays[(int)Mesh.ArrayType.Index]=new[]{0,1,2};
            var shape=new Godot.Collections.Array();shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex]=points.Select(point=>mode==Mesh.BlendShapeMode.Relative
                ?Vector3.Up*(surface+1)*.1f:point+Vector3.Up*(surface+1)*.1f).ToArray();
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<Godot.Collections.Array>{shape});
            source.SurfaceSetMaterial(surface,materials[surface]);source.SurfaceSetName(surface,"Surface "+surface);
        }
        using var session=new KiwiModelSession();
        var topology=KiwiModelMesh.from_mesh(source);
        bool offsetsReady=ModelViewportInput.ProjectionBlendOffsets(source,topology.vertices,new[]{0},new[]{.5f},out var projectedOffsets);
        Check(offsetsReady&&Math.Abs(projectedOffsets[0].Y-.05f)<.0001f,
            $"Projection maps the visible {mode} blend-shape offset back to editable vertices");
        using(var ambiguous=new ArrayMesh{BlendShapeMode=mode})
        {
            ambiguous.AddBlendShape("Expression");
            using var baseSurface=source.SurfaceGetArrays(0);
            using var originalShape=source.SurfaceGetBlendShapeArrays(0)[0];
            using var changedShape=originalShape.Duplicate(true);
            changedShape[(int)Mesh.ArrayType.Vertex]=originalShape[(int)Mesh.ArrayType.Vertex].AsVector3Array().Select(point=>point+Vector3.Up*.1f).ToArray();
            ambiguous.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,baseSurface,new Godot.Collections.Array<Godot.Collections.Array>{originalShape});
            ambiguous.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,baseSurface,new Godot.Collections.Array<Godot.Collections.Array>{changedShape});
            Check(!ModelViewportInput.ProjectionBlendOffsets(ambiguous,topology.vertices,new[]{0},new[]{.5f},out _),
                "Projection rejects coincident imported vertices with conflicting shape offsets");
        }
        var item=new KiwiModelComponent { id=Guid.NewGuid().ToString("N"),mesh=topology,geometry_source=source,surface_materials=materials };
        item.geometry_source_hash=GD.Hash(new Godot.Collections.Array {topology.vertices,topology.faces,topology.uv,topology.materials,topology.corner_colors});
        session.document.components.Add(item);session.selected.Add(item.id);session.mode="Face";session.elements=new[]{0};
        string duplicateImportedId=item.id;int initialFaces=topology.faces.Count;
        session.begin();
        Check(!session.duplicate_faces(false)&&session._gesture.Count>0&&
            session.document.component(duplicateImportedId)!.mesh!.faces.Count==initialFaces,
            "Face duplication leaves an existing modeling gesture untouched");
        session.cancel();item=session.document.component(duplicateImportedId)!;topology=item.mesh!;
        bool duplicateOk=session.duplicate_faces(false);
        var duplicatedUnbound=session.document.component(duplicateImportedId)!;
        Check(duplicateOk&&duplicatedUnbound.mesh!.faces.Count==initialFaces+1&&
            duplicatedUnbound.geometry_source is ArrayMesh duplicateSource&&duplicateSource.GetBlendShapeCount()==1&&
            duplicateSource.SurfaceGetName(0)=="Surface 0",
            $"Duplicating unbound {mode} imported faces preserves their shape and surface: "+session.last_edit_error);
        if(duplicateOk)
        {
            using(var duplicateBaseline=session.document.snapshot())
            {
                var duplicateMovingItem=session.document.component(duplicateImportedId)!;
                var duplicateMovedVertices=(Vector3[])duplicateMovingItem.mesh!.vertices.Clone();
                foreach(int vertex in duplicateMovingItem.mesh.faces[session.elements[0]])duplicateMovedVertices[vertex]+=Vector3.Back*.2f;
                session.begin();duplicateMovingItem.mesh.vertices=duplicateMovedVertices;
                string moveDuplicateError=session.complete_imported_morph_vertex_transform(duplicateBaseline);
                Check(moveDuplicateError.Length==0&&duplicateMovingItem.geometry_source is ArrayMesh movedDuplicate&&movedDuplicate.GetBlendShapeCount()==1,
                    "Moving duplicated imported faces preserves their shape target: "+moveDuplicateError);
                if(moveDuplicateError.Length==0){session.commit("Move duplicated faces");session.undo();}else session.cancel();
            }
            session.undo();
            bool unboundDuplicateRestored=session.document.component(duplicateImportedId)!.mesh!.faces.Count==initialFaces;
            session.redo();
            Check(unboundDuplicateRestored&&session.document.component(duplicateImportedId)!.mesh!.faces.Count==initialFaces+1,
                "Unbound imported face duplication undoes and redoes together");
            session.undo();item=session.document.component(duplicateImportedId)!;topology=item.mesh!;
            session.select(duplicateImportedId);session.mode="Face";session.elements=new[]{0};
        }
        using(var unboundOriginalDocument=session.document.snapshot())
        {
            session.begin();
            var positions=(Vector3[])topology.vertices.Clone();positions[0]+=Vector3.Left*.2f;topology.vertices=positions;
            string unboundMoveError=session.complete_imported_morph_vertex_transform(unboundOriginalDocument);
            bool preservedMove=unboundMoveError.Length==0&&item.geometry_source is ArrayMesh movedSource&&
                movedSource.GetBlendShapeCount()==1&&movedSource.SurfaceGetName(0)=="Surface 0";
            if (preservedMove && item.geometry_source is ArrayMesh checkedSource)
                for (int surface = 0; surface < checkedSource.GetSurfaceCount(); surface++)
                {
                    var basePoints = checkedSource.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var shapePoints = checkedSource.SurfaceGetBlendShapeArrays(surface)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var expected = Vector3.Up * (surface + 1) * .1f;
                    if (basePoints.Length != shapePoints.Length || Enumerable.Range(0, basePoints.Length).Any(index =>
                        (mode == Mesh.BlendShapeMode.Relative ? shapePoints[index] : shapePoints[index] - basePoints[index]).DistanceTo(expected) > .0001f))
                        preservedMove = false;
                }
            Check(preservedMove,$"Unbound {mode} imported vertex movement preserves shape targets and surface names: "+unboundMoveError);
            if(preservedMove)
            {
                session.commit("Move imported vertex");session.undo();
                bool undoMove=session.document.component(item.id)!.mesh!.vertices[0]!=positions[0];
                session.redo();
                Check(undoMove&&session.document.component(item.id)!.mesh!.vertices[0]==positions[0]&&
                    session.document.component(item.id)!.geometry_source is ArrayMesh redoneMove&&redoneMove.GetBlendShapeCount()==1,
                    "Unbound imported vertex movement preserves shapes through undo and redo");
                session.undo();
                item=session.document.component(item.id)!;topology=item.mesh!;
            }
            else {session.cancel();item=session.document.component(item.id)!;topology=item.mesh!;}
        }
        if(mode==Mesh.BlendShapeMode.Normalized)
        {
            string importedId=item.id;
            foreach(var edit in new[]{("Face","Extrude"),("Face","Inset"),("Edge","Extrude")})
            {
                session.select(importedId);session.mode=edit.Item1;session.elements=new[]{0};
                string editError=session.edit_mesh(edit.Item2,.1);
                bool kept=editError.Length==0&&session.document.component(importedId)?.geometry_source is ArrayMesh editedSource&&editedSource.GetBlendShapeCount()==1;
                Check(kept,"Unbound imported "+edit.Item1+" "+edit.Item2+" preserves shape targets: "+editError);
                if(kept)session.undo();
                item=session.document.component(importedId)!;topology=item.mesh!;
            }
            session.select(importedId);session.mode="Face";session.elements=new[]{0};
        }
        string originalId=item.id;string error=session.separate_faces();var piece=session.primary();
        var first=session.document.component(originalId);
        bool preserved=error.Length==0&&piece?.geometry_source is ArrayMesh extracted&&first?.geometry_source is ArrayMesh remaining&&
            extracted.GetBlendShapeCount()==1&&remaining.GetBlendShapeCount()==1&&
            extracted.SurfaceGetName(0)=="Surface 0"&&remaining.SurfaceGetName(0)=="Surface 1"&&
            piece.surface_materials.Count==1&&piece.surface_materials[0]==materials[0]&&
            first.surface_materials.Count==1&&first.surface_materials[0]==materials[1]&&
            Math.Abs(extracted.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array()[0].Y-.1f)<.0001&&
            Math.Abs(remaining.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array()[0].Y-.2f)<.0001;
        Check(preserved,$"Separating imported {mode} shapes retains positions, surface names and materials: "+error);
        if(!preserved)return;
        string pieceId=piece!.id;session.undo();bool undo=session.document.components.Count==1&&
            session.document.component(originalId)?.geometry_source is ArrayMesh restored&&restored.GetSurfaceCount()==2;
        session.redo();
        Check(undo&&session.document.component(pieceId)?.geometry_source is ArrayMesh redone&&redone.GetBlendShapeCount()==1,
            "Imported blend-shape separation restores both sources with undo and redo");

        using var rigidSession=new KiwiModelSession();
        var rig=new KiwiModelComponent { id=Guid.NewGuid().ToString("N"),is_skeleton=true };
        KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Bone");
        string boneId=rig.bones[0]["id"].AsString();
        var offsetTransform=new Transform3D(Basis.Identity,new Vector3(.3f,.2f,.1f));
        var rigidBinding=new KiwiRigBinding { source_mesh=source,bone_ids=new[]{boneId},rigid_bone_id=boneId,attachment_offset=offsetTransform };
        var rigidMesh=KiwiModelMesh.from_mesh(source);
        var rigidItem=new KiwiModelComponent { id=Guid.NewGuid().ToString("N"),mesh=rigidMesh,geometry_source=source,
            surface_materials=materials,binding=rigidBinding,skeleton_id=rig.id };
        rigidItem.geometry_source_hash=GD.Hash(new Godot.Collections.Array {rigidMesh.vertices,rigidMesh.faces,rigidMesh.uv,rigidMesh.materials,rigidMesh.corner_colors});
        rigidSession.document.components.Add(rig);rigidSession.document.components.Add(rigidItem);
        rigidSession.selected.Add(rigidItem.id);rigidSession.mode="Face";rigidSession.elements=new[]{0};
        using(var mismatch=(ArrayMesh)source.Duplicate())
        {
            rigidBinding.source_mesh=mismatch;
            Check(rigidSession.separate_faces().Length>0&&rigidSession.document.components.Count==2&&rigidItem.binding==rigidBinding,
                "An unmatched rigid shape source is rejected without modifying either component");
            rigidBinding.source_mesh=source;
        }
        string rigidId=rigidItem.id;string rigidError=rigidSession.separate_faces();var rigidPiece=rigidSession.primary();
        bool rigidPreserved=rigidError.Length==0&&rigidPiece?.binding is { } pieceBinding&&rigidItem.binding is { } remainingBinding&&
            pieceBinding.validate(rig).Length==0&&remainingBinding.validate(rig).Length==0&&
            pieceBinding.source_mesh==rigidPiece.geometry_source&&remainingBinding.source_mesh==rigidItem.geometry_source&&
            pieceBinding.source_mesh is ArrayMesh pieceMesh&&pieceMesh.GetBlendShapeCount()==1&&
            remainingBinding.source_mesh is ArrayMesh remainingMesh&&remainingMesh.GetBlendShapeCount()==1&&
            pieceBinding.rigid_bone_id==boneId&&remainingBinding.rigid_bone_id==boneId&&
            pieceBinding.attachment_offset==offsetTransform&&remainingBinding.attachment_offset==offsetTransform;
        Check(rigidPreserved,$"Separating rigid {mode} blend shapes retains both attachments: "+rigidError);
        if(!rigidPreserved)return;
        string rigidPieceId=rigidPiece!.id;rigidSession.undo();
        bool rigidUndo=rigidSession.document.component(rigidPieceId)==null&&
            rigidSession.document.component(rigidId)?.binding?.source_mesh is ArrayMesh original&&original.GetSurfaceCount()==2;
        rigidSession.redo();
        Check(rigidUndo&&rigidSession.document.component(rigidPieceId)?.binding?.source_mesh is ArrayMesh redoMesh&&redoMesh.GetBlendShapeCount()==1,
            "Rigid blend-shape separation undoes and redoes geometry and attachments together");
        rigidSession.undo();
        rigidSession.select(rigidId);rigidSession.mode="Face";rigidSession.elements=new[]{0};
        int rigidFaceCount=rigidSession.document.component(rigidId)!.mesh!.faces.Count;
        bool rigidDuplicate=rigidSession.duplicate_faces(false);
        var rigidCopy=rigidSession.document.component(rigidId)!;
        Check(rigidDuplicate&&rigidCopy.mesh!.faces.Count==rigidFaceCount+1&&
            rigidCopy.binding?.rigid_bone_id==boneId&&rigidCopy.binding.attachment_offset==offsetTransform&&
            rigidCopy.binding.source_mesh==rigidCopy.geometry_source&&rigidCopy.geometry_source is ArrayMesh rigidShape&&rigidShape.GetBlendShapeCount()==1,
            $"Duplicating rigid {mode} faces preserves the attachment and shape: "+rigidSession.last_edit_error);
        if(rigidDuplicate)
        {
            using(var rigidDuplicateBaseline=rigidSession.document.snapshot())
            {
                var rigidDuplicateItem=rigidSession.document.component(rigidId)!;
                var rigidDuplicateMoved=(Vector3[])rigidDuplicateItem.mesh!.vertices.Clone();
                foreach(int vertex in rigidDuplicateItem.mesh.faces[rigidSession.elements[0]])rigidDuplicateMoved[vertex]+=Vector3.Back*.2f;
                rigidSession.begin();rigidDuplicateItem.mesh.vertices=rigidDuplicateMoved;
                var expectedRigidSource=rigidDuplicateItem.geometry_source;
                rigidDuplicateItem.geometry_source=source;
                string staleRigidError=rigidSession.complete_rigid_vertex_transform(rigidDuplicateBaseline);
                Check(staleRigidError.Length>0&&rigidDuplicateItem.binding?.source_mesh==expectedRigidSource,
                    "A mismatched rigid shape source is rejected without replacing its attachment");
                rigidDuplicateItem.geometry_source=expectedRigidSource;
                string rigidDuplicateMoveError=rigidSession.complete_rigid_vertex_transform(rigidDuplicateBaseline);
                Check(rigidDuplicateMoveError.Length==0&&rigidDuplicateItem.binding?.rigid_bone_id==boneId&&
                    rigidDuplicateItem.binding.attachment_offset==offsetTransform&&rigidDuplicateItem.geometry_source is ArrayMesh rigidMovedShape&&rigidMovedShape.GetBlendShapeCount()==1,
                    "Moving duplicated rigid faces preserves attachment and shape: "+rigidDuplicateMoveError);
                if(rigidDuplicateMoveError.Length==0){rigidSession.commit("Move duplicated rigid faces");rigidSession.undo();}else rigidSession.cancel();
            }
            rigidSession.undo();bool rigidDuplicateRestored=rigidSession.document.component(rigidId)!.mesh!.faces.Count==rigidFaceCount;
            rigidSession.redo();
            Check(rigidDuplicateRestored&&rigidSession.document.component(rigidId)!.mesh!.faces.Count==rigidFaceCount+1,
                "Rigid face duplication restores geometry and attachment through undo and redo");
            rigidSession.undo();rigidSession.select(rigidId);rigidSession.mode="Face";rigidSession.elements=new[]{0};
        }
        using(var beforeRigidExtrusion=rigidSession.document.snapshot())
        {
            rigidSession.begin();
            string extrusionError=rigidSession.complete_rigid_face_extrusion(beforeRigidExtrusion,new[]{0},.3,false);
            var extruded=rigidSession.document.component(rigidId)!;
            bool extrusionOk=extrusionError.Length==0&&extruded.binding?.rigid_bone_id==boneId&&
                extruded.binding.attachment_offset==offsetTransform&&extruded.binding.source_mesh==extruded.geometry_source&&
                extruded.geometry_source is ArrayMesh shapeMesh&&shapeMesh.GetBlendShapeCount()==1;
            Check(extrusionOk,"Rigid extrusion preserves its bone attachment and imported shapes: "+extrusionError);
            if(extrusionOk)
            {
                rigidSession.commit("Extrude rigid shape");rigidSession.undo();
                bool restoredRigid=rigidSession.document.component(rigidId)?.mesh?.faces.Count==rigidMesh.faces.Count;
                rigidSession.redo();
                Check(restoredRigid&&rigidSession.document.component(rigidId)?.binding?.rigid_bone_id==boneId&&
                    rigidSession.document.component(rigidId)?.geometry_source is ArrayMesh redoneRigidShape&&redoneRigidShape.GetBlendShapeCount()==1,
                    "Rigid shape extrusion restores the attachment and shapes through undo and redo");
                rigidSession.undo();
                rigidSession.select(rigidId);rigidSession.mode="Face";rigidSession.elements=new[]{0};
                string commandError=rigidSession.edit_mesh("Extrude",.3);
                Check(commandError.Length==0&&rigidSession.document.component(rigidId)?.binding?.rigid_bone_id==boneId&&
                    rigidSession.document.component(rigidId)?.geometry_source is ArrayMesh commandShape&&commandShape.GetBlendShapeCount()==1,
                    "The Extrude command preserves rigid attachment and shapes: "+commandError);
                if(commandError.Length==0)rigidSession.undo();
                rigidSession.select(rigidId);rigidSession.mode="Face";rigidSession.elements=new[]{0};
                string insetError=rigidSession.edit_mesh("Inset",.1);
                Check(insetError.Length==0&&rigidSession.document.component(rigidId)?.binding?.rigid_bone_id==boneId&&
                    rigidSession.document.component(rigidId)?.geometry_source is ArrayMesh insetShape&&insetShape.GetBlendShapeCount()==1,
                    "Inset preserves rigid attachment and imported shapes: "+insetError);
                if(insetError.Length==0)rigidSession.undo();
                rigidSession.select(rigidId);rigidSession.mode="Edge";rigidSession.elements=new[]{0};
                string edgeError=rigidSession.edit_mesh("Extrude",.1);
                Check(edgeError.Length==0&&rigidSession.document.component(rigidId)?.binding?.rigid_bone_id==boneId&&
                    rigidSession.document.component(rigidId)?.geometry_source is ArrayMesh edgeShape&&edgeShape.GetBlendShapeCount()==1,
                    "Boundary extrusion preserves rigid attachment and imported shapes: "+edgeError);
                if(edgeError.Length==0)rigidSession.undo();
            }
            else rigidSession.cancel();
        }
        rigidSession.select(rigidId);rigidSession.mode="Vertex";rigidSession.elements=new[]{0};
        var rigidMoving=rigidSession.document.component(rigidId)!;
        using(var rigidOriginal=rigidSession.document.snapshot())
        {
            rigidSession.begin();
            var positions=(Vector3[])rigidMoving.mesh!.vertices.Clone();positions[0]+=Vector3.Left*.2f;
            rigidMoving.mesh.vertices=positions;
            string rigidMoveError=rigidSession.complete_rigid_vertex_transform(rigidOriginal);
            bool rigidMoved=rigidMoveError.Length==0&&rigidMoving.geometry_source is ArrayMesh rigidMovedSource&&
                rigidMoving.binding?.source_mesh==rigidMovedSource&&rigidMovedSource.GetBlendShapeCount()==1;
            Check(rigidMoved,$"Direct rigid vertex movement preserves imported {mode} shapes: "+rigidMoveError);
            if(rigidMoved)
            {
                rigidSession.commit("Move rigid vertex");rigidSession.undo();
                bool rigidRestored=rigidSession.document.component(rigidId)!.mesh!.vertices[0]!=positions[0];
                rigidSession.redo();
                Check(rigidRestored&&rigidSession.document.component(rigidId)!.mesh!.vertices[0]==positions[0]&&
                    rigidSession.document.component(rigidId)!.binding?.source_mesh is ArrayMesh movedSource&&movedSource.GetBlendShapeCount()==1,
                    "Rigid imported vertex movement restores geometry and shapes through undo and redo");
            }
            else rigidSession.cancel();
        }

        using var softSession=new KiwiModelSession();
        var softRig=new KiwiModelComponent { id=Guid.NewGuid().ToString("N"),is_skeleton=true };
        KiwiRigMath.add_bone(softRig,Vector3.Zero,Vector3.Up,-1,"Bone");
        string softBone=softRig.bones[0]["id"].AsString();
        foreach(string subdivisionMode in new[]{"Object","Face","Edge"})
        using(var subdivisionSession=new KiwiModelSession())
        {
            var subdivisionRig=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),is_skeleton=true};
            KiwiRigMath.add_bone(subdivisionRig,Vector3.Zero,Vector3.Up,-1,"Bone");
            string subdivisionBone=subdivisionRig.bones[0]["id"].AsString();
            var subdivisionBinding=new KiwiRigBinding {source_mesh=source,bone_ids=new[]{subdivisionBone},
                indices=new(){new int[12],new int[12]},
                weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0},new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}}};
            subdivisionBinding.vertex_influence_locks[new Vector2I(0,0)]=new[]{subdivisionBone};
            var subdivisionMesh=KiwiModelMesh.from_mesh(source);
            var subdivisionItem=new KiwiModelComponent{id=Guid.NewGuid().ToString("N"),mesh=subdivisionMesh,geometry_source=source,
                surface_materials=materials,binding=subdivisionBinding,skeleton_id=subdivisionRig.id,
                skin=subdivisionBinding.make_skin(subdivisionRig),skin_mesh=subdivisionBinding.render_mesh()};
            subdivisionItem.geometry_source_hash=GD.Hash(new Godot.Collections.Array {subdivisionMesh.vertices,subdivisionMesh.faces,subdivisionMesh.uv,subdivisionMesh.materials,subdivisionMesh.corner_colors});
            subdivisionSession.document.components.Add(subdivisionRig);subdivisionSession.document.components.Add(subdivisionItem);
            subdivisionSession.selected.Add(subdivisionItem.id);subdivisionSession.mode=subdivisionMode;
            subdivisionSession.elements=subdivisionMode=="Object"?Array.Empty<int>():new[]{0};
            string subdivisionError=subdivisionSession.edit_mesh("Subdivide",0);
            var result=subdivisionSession.document.component(subdivisionItem.id);
            bool ok=subdivisionError.Length==0&&result?.binding?.validate(subdivisionRig).Length==0&&
                result.skin_mesh is ArrayMesh resultMesh&&resultMesh.GetBlendShapeCount()==1&&
                result.binding.vertex_influence_locks.Count>0;
            Check(ok,$"{subdivisionMode} subdivision preserves soft skin, locks and {mode} shapes: "+subdivisionError);
            if(ok)
            {
                subdivisionSession.undo();
                bool subdivisionRestored=subdivisionSession.document.component(subdivisionItem.id)?.mesh?.vertices.Length==subdivisionMesh.vertices.Length;
                subdivisionSession.redo();
                Check(subdivisionRestored&&subdivisionSession.document.component(subdivisionItem.id)?.skin_mesh is ArrayMesh subdivisionRedoMesh&&subdivisionRedoMesh.GetBlendShapeCount()==1,
                    "Soft-bound subdivision restores the source and result through undo and redo");
            }
        }
        var softBinding=new KiwiRigBinding { source_mesh=source,bone_ids=new[]{softBone},
            indices=new() {new int[12],new int[12]},
            weights=new() {new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0},new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}} };
        if(mode==Mesh.BlendShapeMode.Normalized)
        {
            using var extrusionSession=new KiwiModelSession();
            var extrusionRig=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),is_skeleton=true};
            KiwiRigMath.add_bone(extrusionRig,Vector3.Zero,Vector3.Up,-1,"Bone");
            string extrusionBone=extrusionRig.bones[0]["id"].AsString();
            var extrusionBinding=new KiwiRigBinding {source_mesh=source,bone_ids=new[]{extrusionBone},
                indices=new(){new int[12],new int[12]},
                weights=new(){new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0},new[]{1f,0,0,0,1f,0,0,0,1f,0,0,0}}};
            var extrusionMesh=KiwiModelMesh.from_mesh(source);
            var extrusionItem=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),mesh=extrusionMesh,geometry_source=source,
                surface_materials=materials,binding=extrusionBinding,skeleton_id=extrusionRig.id,
                skin=extrusionBinding.make_skin(extrusionRig),skin_mesh=extrusionBinding.render_mesh()};
            extrusionItem.geometry_source_hash=GD.Hash(new Godot.Collections.Array {extrusionMesh.vertices,extrusionMesh.faces,extrusionMesh.uv,extrusionMesh.materials,extrusionMesh.corner_colors});
            extrusionSession.document.components.Add(extrusionRig);extrusionSession.document.components.Add(extrusionItem);
            extrusionSession.selected.Add(extrusionItem.id);extrusionSession.mode="Face";extrusionSession.elements=new[]{0};
            using var beforeExtrusion=extrusionSession.document.snapshot();extrusionSession.begin();
            string extrusionError=extrusionSession.complete_weighted_face_extrusion(beforeExtrusion,new[]{0},.3,false);
            bool extrusionOk=extrusionError.Length==0&&extrusionItem.mesh!.faces.Count>extrusionMesh.faces.Count&&
                extrusionItem.binding?.source_mesh==extrusionItem.geometry_source&&extrusionItem.skin_mesh is ArrayMesh extrusionSkin&&extrusionSkin.GetBlendShapeCount()==1;
            Check(extrusionOk,"Imported soft skin extrusion retains normalized shapes and binding: "+extrusionError);
            if(extrusionOk)
            {
                string extrusionId=extrusionItem.id;extrusionSession.commit("Extrude imported skin");extrusionSession.undo();
                bool extrusionRestored=extrusionSession.document.component(extrusionId)?.mesh?.faces.Count==extrusionMesh.faces.Count;
                extrusionSession.redo();
                Check(extrusionRestored&&extrusionSession.document.component(extrusionId)?.skin_mesh is ArrayMesh redoExtrusion&&redoExtrusion.GetBlendShapeCount()==1,
                    "Imported soft skin extrusion restores original and result through undo and redo");
                extrusionSession.undo();extrusionSession.select(extrusionId);extrusionSession.mode="Face";extrusionSession.elements=new[]{0};
                string commandError=extrusionSession.edit_mesh("Extrude",.3);
                Check(commandError.Length==0&&extrusionSession.document.component(extrusionId)?.skin_mesh is ArrayMesh commandSkin&&commandSkin.GetBlendShapeCount()==1,
                    "The Extrude command preserves imported soft skin and normalized shapes: "+commandError);
                if(commandError.Length==0)
                {
                    extrusionSession.undo();
                    extrusionSession.select(extrusionId);extrusionSession.mode="Face";extrusionSession.elements=new[]{0};
                    string insetError=extrusionSession.edit_mesh("Inset",.1);
                    Check(insetError.Length==0&&extrusionSession.document.component(extrusionId)?.skin_mesh is ArrayMesh insetSkin&&insetSkin.GetBlendShapeCount()==1,
                        "The Inset command preserves imported soft skin and normalized shapes: "+insetError);
                    if(insetError.Length==0)extrusionSession.undo();
                    extrusionSession.select(extrusionId);extrusionSession.mode="Face";extrusionSession.elements=new[]{0};
                    int originalFaces=extrusionSession.document.component(extrusionId)!.mesh!.faces.Count;
                    bool duplicateSuccess=extrusionSession.duplicate_faces(false);
                    string duplicateError=extrusionSession.last_edit_error;
                    var duplicated=extrusionSession.document.component(extrusionId)!;
                    Check(duplicateSuccess&&duplicated.mesh!.faces.Count==originalFaces+1&&
                        duplicated.binding?.source_mesh==duplicated.geometry_source&&
                        duplicated.skin_mesh is ArrayMesh duplicateSkin&&duplicateSkin.GetBlendShapeCount()==1,
                        "Duplicating imported soft-bound faces preserves the skin and shape target: "+duplicateError);
                    if(duplicateSuccess)
                    {
                        using(var duplicateBaseline=extrusionSession.document.snapshot())
                        {
                            var movingDuplicate=extrusionSession.document.component(extrusionId)!;
                            var movedDuplicateVertices=(Vector3[])movingDuplicate.mesh!.vertices.Clone();
                            foreach(int vertex in movingDuplicate.mesh.faces[extrusionSession.elements[0]])
                                movedDuplicateVertices[vertex]+=Vector3.Back*.2f;
                            extrusionSession.begin();movingDuplicate.mesh.vertices=movedDuplicateVertices;
                            string duplicateSkinMoveError=extrusionSession.complete_weighted_vertex_transform(duplicateBaseline);
                            Check(duplicateSkinMoveError.Length==0&&movingDuplicate.skin_mesh is ArrayMesh duplicateMovedSkin&&duplicateMovedSkin.GetBlendShapeCount()==1&&movingDuplicate.binding!=null,
                                "Moving duplicated soft-bound faces preserves the skin and shape: "+duplicateSkinMoveError);
                            if(duplicateSkinMoveError.Length==0){extrusionSession.commit("Move duplicated skin faces");extrusionSession.undo();}else extrusionSession.cancel();
                        }
                        extrusionSession.undo();
                        bool softDuplicateRestored=extrusionSession.document.component(extrusionId)!.mesh!.faces.Count==originalFaces;
                        extrusionSession.redo();
                        Check(softDuplicateRestored&&extrusionSession.document.component(extrusionId)!.mesh!.faces.Count==originalFaces+1,
                            "Duplicating imported soft-bound faces undoes and redoes together");
                        extrusionSession.undo();
                    }
                    var reordered=extrusionSession.document.component(extrusionId)!;var reorderedMesh=reordered.mesh!;
                    (reorderedMesh.faces[0],reorderedMesh.faces[1])=(reorderedMesh.faces[1],reorderedMesh.faces[0]);
                    (reorderedMesh.uv[0],reorderedMesh.uv[1])=(reorderedMesh.uv[1],reorderedMesh.uv[0]);
                    reorderedMesh.materials=new[]{1,0};
                    reordered.geometry_source_hash=GD.Hash(new Godot.Collections.Array {reorderedMesh.vertices,reorderedMesh.faces,reorderedMesh.uv,reorderedMesh.materials,reorderedMesh.corner_colors});
                    extrusionSession.select(extrusionId);extrusionSession.mode="Face";extrusionSession.elements=new[]{0};
                    bool reorderedDuplicate=extrusionSession.duplicate_faces(false);
                    var reorderedCopy=extrusionSession.document.component(extrusionId)!;
                    Check(reorderedDuplicate&&reorderedCopy.geometry_source is ArrayMesh reorderedDuplicateSource&&
                        reorderedDuplicateSource.SurfaceGetName(0)=="Surface 1"&&reorderedDuplicateSource.SurfaceGetName(1)=="Surface 0"&&
                        reorderedCopy.binding?.source_mesh==reorderedDuplicateSource,
                        "Imported face duplication remaps reordered surfaces and weights: "+extrusionSession.last_edit_error);
                    if(reorderedDuplicate){extrusionSession.undo();extrusionSession.select(extrusionId);extrusionSession.mode="Face";extrusionSession.elements=new[]{0};}
                    string reorderedError=extrusionSession.edit_mesh("Extrude",.3);
                    var result=extrusionSession.document.component(extrusionId)!;
                    Check(reorderedError.Length==0&&result.geometry_source is ArrayMesh reorderedSource&&
                        reorderedSource.SurfaceGetName(0)=="Surface 1"&&reorderedSource.SurfaceGetName(1)=="Surface 0"&&
                        result.surface_materials[0]==materials[1]&&result.surface_materials[1]==materials[0]&&
                        result.binding?.source_mesh==reorderedSource,
                        "Imported extrusion remaps reordered surfaces, material slots and skin together: "+reorderedError);
                }
            }
            else extrusionSession.cancel();
        }
        softBinding.vertex_influence_locks[new Vector2I(0,0)]=new[]{softBone};
        var softMesh=KiwiModelMesh.from_mesh(source);
        var softItem=new KiwiModelComponent {id=Guid.NewGuid().ToString("N"),mesh=softMesh,geometry_source=source,
            surface_materials=materials,binding=softBinding,skeleton_id=softRig.id,
            skin=softBinding.make_skin(softRig),skin_mesh=softBinding.render_mesh()};
        softItem.geometry_source_hash=GD.Hash(new Godot.Collections.Array {softMesh.vertices,softMesh.faces,softMesh.uv,softMesh.materials,softMesh.corner_colors});
        softSession.document.components.Add(softRig);softSession.document.components.Add(softItem);
        softSession.selected.Add(softItem.id);softSession.mode="Face";softSession.elements=new[]{0};
        if(mode==Mesh.BlendShapeMode.Relative)
        {
            softBinding.mesh_to_rig=new Transform3D(Basis.FromScale(new Vector3(1,2,1)),Vector3.Zero);
            Check(softSession.separate_faces().Contains("shading",StringComparison.Ordinal)&&
                softSession.document.components.Count==2&&softItem.binding==softBinding,
                "Unsafe relative-shape shading is rejected before modifying a soft skin");
            softBinding.mesh_to_rig=Transform3D.Identity;
        }
        string softId=softItem.id;string softError=softSession.separate_faces();var softPiece=softSession.primary();
        bool softPreserved=softError.Length==0&&softPiece?.binding is { } extractedBinding&&softItem.binding is { } retainedBinding&&
            extractedBinding.validate(softRig).Length==0&&retainedBinding.validate(softRig).Length==0&&
            extractedBinding.source_mesh==softPiece.geometry_source&&retainedBinding.source_mesh==softItem.geometry_source&&
            softPiece.skin_mesh is ArrayMesh extractedSkin&&extractedSkin.GetBlendShapeCount()==1&&
            softItem.skin_mesh is ArrayMesh retainedSkin&&retainedSkin.GetBlendShapeCount()==1&&
            extractedBinding.vertex_influence_locks.Count+retainedBinding.vertex_influence_locks.Count>0;
        Check(softPreserved,$"Separating soft-skinned {mode} blend shapes retains both skins and vertex locks: "+softError);
        if(!softPreserved)return;
        string softPieceId=softPiece!.id;softSession.undo();
        bool softUndo=softSession.document.component(softPieceId)==null&&
            softSession.document.component(softId)?.binding?.source_mesh is ArrayMesh originalSkin&&originalSkin.GetSurfaceCount()==2;
        softSession.redo();
        Check(softUndo&&softSession.document.component(softPieceId)?.skin_mesh is ArrayMesh redoneSkin&&redoneSkin.GetBlendShapeCount()==1,
            "Soft-skinned blend-shape separation undoes and redoes both skins together");
        softSession.undo();
        var deleteItem=softSession.document.component(softId)!;
        softSession.select(softId);softSession.mode="Face";softSession.elements=new[]{0};
        string lockedDelete=softSession.delete_selected();
        Check(lockedDelete.Length>0&&deleteItem.mesh!.faces.Count==2&&deleteItem.binding!.vertex_influence_locks.Count>0,
            "Deleting an imported soft-skin face refuses to discard locked vertices");
        deleteItem.binding!.vertex_influence_locks.Clear();
        string deleteError=softSession.delete_selected();
        bool deleted=deleteError.Length==0&&deleteItem.mesh!.faces.Count==1&&
            deleteItem.binding?.source_mesh==deleteItem.geometry_source&&deleteItem.binding?.validate(softRig).Length==0&&
            deleteItem.geometry_source is ArrayMesh deletedSource&&deletedSource.GetBlendShapeCount()==1&&
            deletedSource.GetSurfaceCount()==1&&deletedSource.SurfaceGetName(0)=="Surface 1"&&
            deleteItem.surface_materials.Count==1&&deleteItem.surface_materials[0]==materials[1]&&
            deleteItem.skin_mesh is ArrayMesh deletedSkin&&deletedSkin.GetBlendShapeCount()==1;
        Check(deleted,$"Deleting a {mode} imported soft-skin face retains shapes and weights: "+deleteError);
        if(!deleted)return;
        softSession.undo();
        bool deleteUndo=softSession.document.component(softId)?.mesh?.faces.Count==2;
        softSession.redo();
        Check(deleteUndo&&softSession.document.component(softId)?.skin_mesh is ArrayMesh redoneDeleted&&redoneDeleted.GetBlendShapeCount()==1,
            "Imported soft-skin face deletion undoes and redoes the matching shape data");
        softSession.undo();
        softSession.select(softId);softSession.mode="Object";
        var editItem=softSession.document.component(softId)!;
        editItem.binding!.vertex_influence_locks[new Vector2I(0,0)]=new[]{softBone};
        foreach(string operation in new[]{"Flip normals","Unwrap UV (face atlas)"})
        {
            string editError=softSession.edit_mesh(operation,.3);
            var changed=softSession.document.component(softId)!;
            bool valid=editError.Length==0&&changed.binding?.validate(softRig).Length==0&&
                changed.binding.source_mesh==changed.geometry_source&&changed.geometry_source is ArrayMesh changedSource&&
                changedSource.GetBlendShapeCount()==1&&changed.skin_mesh is ArrayMesh changedSkin&&changedSkin.GetBlendShapeCount()==1&&
                changed.binding.vertex_influence_locks.Count>0;
            Check(valid,$"{operation} preserves imported {mode} shape data and locked soft weights: "+editError);
            if(!valid)continue;
            softSession.undo();
            bool editUndo=softSession.document.component(softId)?.binding?.vertex_influence_locks.Count>0;
            softSession.redo();
            Check(editUndo&&softSession.document.component(softId)?.skin_mesh is ArrayMesh editRedo&&editRedo.GetBlendShapeCount()==1,
                $"{operation} restores imported shape and skin data through undo and redo");
            softSession.undo();
        }
        var moving=softSession.document.component(softId)!;
        using var originalDocument=softSession.document.snapshot();
        softSession.begin();softSession.mode="Vertex";softSession.elements=new[]{0};
        var movedVertices=(Vector3[])moving.mesh!.vertices.Clone();
        movedVertices[0]+=Vector3.Left*.2f;moving.mesh.vertices=movedVertices;
        string moveError=softSession.complete_weighted_vertex_transform(originalDocument);
        bool moved=moveError.Length==0&&moving.binding?.source_mesh==moving.geometry_source&&
            moving.binding?.validate(softRig).Length==0&&moving.binding.vertex_influence_locks.Count>0&&
            moving.skin_mesh is ArrayMesh movedSkin&&movedSkin.GetBlendShapeCount()==1;
        Check(moved,$"Direct vertex movement preserves imported {mode} shapes and soft weights: "+moveError);
        if(!moved){softSession.cancel();return;}
        softSession.commit("Move imported skinned vertex");
        softSession.undo();bool moveUndo=softSession.document.component(softId)!.mesh!.vertices[0]!=movedVertices[0];
        softSession.redo();
        Check(moveUndo&&softSession.document.component(softId)!.mesh!.vertices[0]==movedVertices[0]&&
            softSession.document.component(softId)!.skin_mesh is ArrayMesh movedRedo&&movedRedo.GetBlendShapeCount()==1,
            "Imported soft-skin vertex movement restores shape and weights on undo and redo");
    }

    private void TestJoinSafety()
    {
        using var session=new KiwiModelSession();
        var source=session.add("Box");var target=session.add("Box");
        string sourceId=source.id,targetId=target.id;
        source.modifiers.Add(new Settings { ["type"]="Boolean",["enabled"]=true,["cutter_id"]="missing" });
        session.select(sourceId);session.select(targetId,true);
        int history=session._undo.Count;
        session.join_selected();
        Check(session.document.components.Count==2&&source.modifiers.Count==1&&session._undo.Count==history&&
            session.last_edit_error.Contains("Cannot join",StringComparison.Ordinal),
            "Join rejects a failed live modifier without removing its source or history");
        source.modifiers.Clear();
        using var shaped=new ArrayMesh();shaped.AddBlendShape("Expression");source.geometry_source=shaped;
        session.join_selected();
        Check(session.document.components.Count==2&&session.last_edit_error.Contains("blend shapes",StringComparison.Ordinal),
            "Join refuses to discard imported blend shapes");
        source.geometry_source=null;
        target.transform=new Transform3D(Basis.FromScale(new Vector3(1,0,1)),Vector3.Zero);
        session.join_selected();
        Check(session.document.components.Count==2&&session.last_edit_error.Contains("transform",StringComparison.Ordinal),
            "Join rejects singular transforms before changing either component");
        target.transform=Transform3D.Identity;
        using var previousSource=new ArrayMesh();target.geometry_source=previousSource;
        session.join_selected();
        Check(session.document.components.Count==1&&session.document.component(targetId)!.geometry_source==null,
            "Successful join clears the target's obsolete imported source");
        session.undo();
        Check(session.document.components.Count==2&&session.document.component(sourceId)!=null&&
            session.document.component(targetId)!.geometry_source!=null,
            "Undo restores both components and the original source after joining");
    }

    private void TestSmallParentGrouping()
    {
        using var session=new KiwiModelSession();
        var parent=new KiwiModelComponent { id=Guid.NewGuid().ToString("N"),title="Small parent",
            transform=new Transform3D(Basis.FromScale(Vector3.One*.001f),new Vector3(.01f,0,0)) };
        session.document.components.Add(parent);
        var first=session.add("Box");var second=session.add("Box");
        first.parent_id=parent.id;second.parent_id=parent.id;
        first.transform=new Transform3D(Basis.Identity,new Vector3(1,0,0));
        second.transform=new Transform3D(Basis.Identity,new Vector3(3,0,0));
        string firstId=first.id,secondId=second.id,parentId=parent.id;
        var firstWorld=session.document.world_transform(first);var secondWorld=session.document.world_transform(second);
        session.select(firstId);session.select(secondId,true);session.group_selected();
        var group=session.primary();
        Check(group!=null&&group.is_group&&group.parent_id==parentId&&
            session.document.world_transform(session.document.component(firstId)!).IsEqualApprox(firstWorld)&&
            session.document.world_transform(session.document.component(secondId)!).IsEqualApprox(secondWorld),
            "Grouping beneath a small invertible parent preserves its hierarchy and world transforms");
        session.ungroup_selected();
        Check(session.document.component(firstId)!.parent_id==parentId&&session.document.component(secondId)!.parent_id==parentId&&
            session.document.world_transform(session.document.component(firstId)!).IsEqualApprox(firstWorld)&&
            session.document.world_transform(session.document.component(secondId)!).IsEqualApprox(secondWorld),
            "Ungroup restores children to the small parent without moving them");
        session.undo();
        Check(session.document.components.Any(item=>item.is_group&&item.parent_id==parentId),
            "Ungrouping a small hierarchy can be undone");
        session.redo();
        Check(session.document.component(firstId)!.parent_id==parentId&&session.document.component(secondId)!.parent_id==parentId,
            "Ungrouping a small hierarchy can be redone");
    }

    private void TestEdgeExtrusion()
    {
        using var session = new KiwiModelSession();
        var plane = session.add("Plane");
        string id = plane.id;
        var original = plane.mesh!;
        int faceCount = original.faces.Count;
        var edges = original.edges();
        int seed = Enumerable.Range(0, edges.Count).First(index => edges[index]["faces"].AsInt32Array().Length == 1);
        var oldEdge = edges[seed];
        int faceId = oldEdge["faces"].AsInt32Array()[0];
        Vector3 a = original.vertices[oldEdge["a"].AsInt32()];
        Vector3 b = original.vertices[oldEdge["b"].AsInt32()];
        session.mode = "Edge";
        session.elements = new[] { seed };

        Check(session.edit_mesh("Extrude", .25).Length == 0, "Extrude extends a selected boundary edge");
        var result = session.document.component(id)!.mesh!;
        Check(Valid(result) && result.faces.Count == original.faces.Count + 1, "Boundary extrusion creates one valid face");
        Check(result.normal(result.faces.Count - 1).Dot(original.normal(faceId)) > .999f,
            "Boundary extrusion follows the surface winding");
        var selected = result.edges()[session.elements.Single()];
        Vector3 c = result.vertices[selected["a"].AsInt32()];
        Vector3 d = result.vertices[selected["b"].AsInt32()];
        Vector3 displacement = (c + d - a - b) * .5f;
        Check(Mathf.Abs(displacement.Length() - .25f) < .0001f
            && displacement.Dot(original.center(faceId) - (a + b) * .5f) < 0,
            "The new boundary is selected and extends outward by the entered distance");
        session.undo();
        Check(session.document.component(id)!.mesh!.faces.Count == faceCount, "Boundary extrusion undoes in one step");
        session.redo();
        Check(session.document.component(id)!.mesh!.faces.Count == faceCount + 1, "Boundary extrusion redoes in one step");
    }

    private void TestEdgeBridge()
    {
        using var session = new KiwiModelSession();
        var component = session.add("Plane");
        string id = component.id;
        var source = new ModelGeometryOperations.Topology();
        foreach (float x in new[] { -2f, 1f })
        {
            int start = source.Points.Count;
            source.Points.AddRange(new[] { new Vector3(x, 0, 0), new Vector3(x + 1, 0, 0),
                new Vector3(x + 1, 0, 1), new Vector3(x, 0, 1) });
            Vector3[] authoredNormals=x<0
                ?new[]{Vector3.Up,Vector3.Right,Vector3.Forward,Vector3.Left}
                :new[]{Vector3.Down,Vector3.Back,Vector3.Right,Vector3.Forward};
            source.AddFace(new[] { start, start + 1, start + 2, start + 3 },normals:authoredNormals);
        }
        component.mesh = (KiwiModelMesh)source.Build();
        var edges = ModelGeometryOperations.Edges(source.Faces.ToArray());
        int Edge(int a, int b) => edges.FindIndex(edge => edge.A == a && edge.B == b);
        session.mode = "Edge";
        session.elements = new[] { Edge(1, 2), Edge(4, 7) };
        Check(session.edit_mesh("Bridge edges").Length == 0, "Bridge connects two boundary edges");
        var bridge = session.document.component(id)!.mesh!;
        Check(Valid(bridge) && bridge.faces.Count == 3 && bridge.faces[2].Order().SequenceEqual(new[] { 1, 2, 4, 7 }),
            "Bridge uses the original vertices without opening a seam");
        Check(bridge.corner_normals.Count==3&&bridge.corner_normals[2].SequenceEqual(new[]
            {source.CornerNormals[0][2],source.CornerNormals[0][1],source.CornerNormals[1][0],source.CornerNormals[1][3]}),
            "Bridge carries each boundary's authored corner normals onto the matching bridge corners");
        Check(bridge.normal(0).Dot(bridge.normal(2)) > .999f, "Bridge winding matches adjacent surfaces");
        session.undo();
        Check(session.document.component(id)!.mesh!.faces.Count == 2, "Bridge undo restores both source surfaces");
        session.redo();
        Check(session.document.component(id)!.mesh!.faces.Count == 3, "Bridge redo restores the connecting face");
        using var importedSession = new KiwiModelSession();
        var imported = importedSession.add("Plane"); string importedId = imported.id;
        var topology = new ModelGeometryOperations.Topology();
        foreach(float x in new[] { -2f, 1f })
        {
            int start = topology.Points.Count;
            topology.Points.AddRange(new[] { new Vector3(x, 0, 0), new Vector3(x + 1, 0, 0),
                new Vector3(x + 1, 0, 1), new Vector3(x, 0, 1) });
            topology.AddFace(new[] { start, start + 1, start + 2, start + 3 });
        }
        imported.mesh = (KiwiModelMesh)topology.Build();
        using var shapedSource = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized };
        shapedSource.AddBlendShape("Expression");
        var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = topology.Points.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
        arrays[(int)Mesh.ArrayType.TexUV2] = topology.Points.Select(point => new Vector2(point.X, point.Z)).ToArray();
        var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex] = topology.Points.Select(point => point + Vector3.Up * .2f).ToArray();
        shapedSource.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
            new Godot.Collections.Array<Godot.Collections.Array> { shape });
        imported.geometry_source = shapedSource;
        imported.geometry_source_hash = GD.Hash(new Godot.Collections.Array { imported.mesh.vertices, imported.mesh.faces,
            imported.mesh.uv, imported.mesh.materials, imported.mesh.corner_colors });
        var importedEdges = ModelGeometryOperations.Edges(topology.Faces.ToArray());
        int ImportedEdge(int a, int b) => importedEdges.FindIndex(edge => edge.A == a && edge.B == b);
        importedSession.mode = "Edge";
        importedSession.elements = new[] { ImportedEdge(1, 2), ImportedEdge(4, 7) };
        string importedError = importedSession.edit_mesh("Bridge edges");
        var bridged = importedSession.document.component(importedId);
        Check(importedError.Length == 0 && bridged?.mesh?.faces.Count == 3 &&
            bridged.geometry_source is ArrayMesh bridgedSource && bridgedSource.GetBlendShapeCount() == 1 &&
            bridgedSource.SurfaceGetArrays(0)[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length > 0,
            "Bridge preserves unambiguous imported shape targets and secondary UVs: " + importedError);
        if(importedError.Length == 0 && bridged?.geometry_source is ArrayMesh bridgeTarget)
        {
            using var binding = new KiwiRigBinding { source_mesh = shapedSource, bone_ids = new[] { "a", "b" } };
            var indices = new int[32]; var weights = new float[32];
            for (int vertex = 0; vertex < 8; vertex++) { indices[vertex * 4] = vertex < 4 ? 0 : 1; weights[vertex * 4] = 1; }
            binding.indices.Add(indices); binding.weights.Add(weights);
            var transfer = RigWeightTransfer.Create(binding, () => false);
            using var transferred = transfer?.Transfer(bridgeTarget, Transform3D.Identity, () => false,
                preserveCorners: true, requireExactCorners: true, sourceSurfaces: new[] { 0 },
                allowUvMismatchExact: true);
            Check(transferred != null, "Imported bridge transfers exact original skin influences");
        }
        using (var conflict = new ArrayMesh())
        {
            var conflictArrays = new Godot.Collections.Array(); conflictArrays.Resize((int)Mesh.ArrayType.Max);
            conflictArrays[(int)Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up,
                Vector3.Zero, Vector3.Left, Vector3.Down };
            conflictArrays[(int)Mesh.ArrayType.TexUV] = new[] { Vector2.Zero, Vector2.Right, Vector2.Down,
                Vector2.Zero, Vector2.Right, Vector2.Down };
            conflict.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, conflictArrays);
            using var binding = new KiwiRigBinding { source_mesh = conflict, bone_ids = new[] { "a", "b" } };
            var indices = new int[24]; var weights = new float[24];
            for (int vertex = 0; vertex < 6; vertex++) { indices[vertex * 4] = vertex < 3 ? 0 : 1; weights[vertex * 4] = 1; }
            binding.indices.Add(indices); binding.weights.Add(weights);
            var transfer = RigWeightTransfer.Create(binding, () => false);
            using var rejected = transfer?.Transfer(conflict, Transform3D.Identity, () => false,
                preserveCorners: true, requireExactCorners: true, sourceSurfaces: new[] { 0 },
                allowUvMismatchExact: true);
            Check(rejected == null && !string.IsNullOrEmpty(transfer?.LastError),
                "Bridge weight transfer rejects coincident corners with conflicting influences");
        }
        if(importedError.Length == 0)
        {
            importedSession.undo();
            Check(importedSession.document.component(importedId)?.mesh?.faces.Count == 2,
                "Undo restores imported geometry after bridging");
            importedSession.redo();
            Check(importedSession.document.component(importedId)?.geometry_source is ArrayMesh restored && restored.GetBlendShapeCount() == 1,
                "Redo restores the imported bridge and its shape target");
        }

    }

    private void TestImportedBridgeSeams()
    {
        using var geometry = new ModelGeometryOperations();
        var topology = new ModelGeometryOperations.Topology();
        foreach (float x in new[] { -2f, 1f })
        {
            int start = topology.Points.Count;
            topology.Points.AddRange(new[] { new Vector3(x,0,0), new Vector3(x+1,0,0),
                new Vector3(x+1,0,1), new Vector3(x,0,1) });
            topology.AddFace(new[] { start,start+1,start+2,start+3 },
                new[] { Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down });
        }
        topology.Points.Add(new Vector3(-1.5f,0,-1)); topology.Points.Add(new Vector3(-.5f,0,-1));
        topology.AddFace(new[] { 1,8,9 }, new[] { Vector2.Right,new Vector2(.4f,.4f),new Vector2(.3f,.5f) });
        using var original = (KiwiModelMesh)topology.Build();
        var edges = ModelGeometryOperations.Edges(topology.Faces.ToArray());
        int Edge(int a,int b) => edges.FindIndex(edge => edge.A == a && edge.B == b);
        using var bridged = geometry.BridgeBoundaryEdges(original,new[] { Edge(1,2),Edge(4,7) }) as KiwiModelMesh;
        if(bridged == null) { Check(false,"Bridge UV seam topology can be built"); return; }
        var materials = new Godot.Collections.Array<Material>();
        using var originalRender = original.render_mesh(materials);
        using var source = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Normalized };
        source.AddBlendShape("Expression");
        using var arrays = originalRender.SurfaceGetArrays(0);
        var sourcePoints = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex] = sourcePoints.Select((point,index) => point + Vector3.Up * (index >= 12 ? .4f : .2f)).ToArray();
        foreach (var channel in new[] { Mesh.ArrayType.Normal, Mesh.ArrayType.Tangent })
            if(arrays[(int)channel].VariantType != Variant.Type.Nil)shape[(int)channel] = arrays[(int)channel];
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<Godot.Collections.Array> { shape });
        using var rendered = bridged.render_mesh(materials);
        var sourceData = ModelExtrudedShapeOrigins.BridgeSourceCorners(original,bridged,source,rendered,new[] { 0 });
        using var rebuilt = sourceData == null ? null : ModelExtrudedShapeOrigins.RebuildPositionShapes(source,rendered,
            new Dictionary<Vector3,Vector3>(),new[] { 0 },sourceData.Uvs,sourceCornerIndices:sourceData.Indices);
        bool shapes = rebuilt != null;
        if(shapes)
        {
            var points = rebuilt!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var targets = rebuilt.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
            shapes = points.Length == targets.Length && points.Select((point,index) =>
                Math.Abs((targets[index]-point).Y-(index>=12&&index<15?.4f:.2f))<.001f).All(value=>value);
        }
        Check(shapes,"Bridge preserves distinct shape targets at coincident corners with the same UV");
        if(rebuilt == null || sourceData == null)return;
        using var binding = new KiwiRigBinding { source_mesh=source,bone_ids=new[] { "a","b" } };
        var ids = new int[sourcePoints.Length*4]; var weights = new float[ids.Length];
        for(int i=0;i<sourcePoints.Length;i++){ids[i*4]=i>=12?1:0;weights[i*4]=1;}
        binding.indices.Add(ids);binding.weights.Add(weights);
        var boundData=ModelExtrudedShapeOrigins.BridgeSourceCorners(original,bridged,source,rendered,new[] { 0 },binding);
        var transfer=RigWeightTransfer.Create(binding,()=>false);
        using var mapped=boundData==null?null:transfer?.Transfer(rebuilt,Transform3D.Identity,()=>false,preserveCorners:true,
            requireExactCorners:true,sourceSurfaces:new[] { 0 },sourceCornerUvs:boundData.Uvs,sourceCornerIndices:boundData.Indices);
        bool correct=mapped!=null;
        if(correct)
            for(int i=0;i<mapped!.indices[0].Length/4;i++)
                correct &= mapped.indices[0][i*4] == (i>=12&&i<15?1:0);
        Check(correct,"Bridge preserves distinct bone weights at coincident corners with the same UV");
    }

    private void TestImportedWeldShapes()
    {
        using var session=new KiwiModelSession();var item=session.add("Plane");string id=item.id;
        var topology=new ModelGeometryOperations.Topology();
        topology.Points.AddRange(new[] { Vector3.Zero,Vector3.Right,Vector3.Up,new Vector3(.01f,0,0),Vector3.Left,Vector3.Down });
        topology.AddFace(new[] { 0,1,2 });topology.AddFace(new[] { 3,4,5 });
        item.mesh=(KiwiModelMesh)topology.Build();
        using var rendered=item.mesh.render_mesh(new Godot.Collections.Array<Material>());
        using var arrays=rendered.SurfaceGetArrays(0);var points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        ArrayMesh Source(bool conflict)
        {
            var source=new ArrayMesh { BlendShapeMode=Mesh.BlendShapeMode.Normalized };source.AddBlendShape("Expression");
            var shape=new Godot.Collections.Array();shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex]=points.Select((point,index)=>point+Vector3.Back*(conflict&&index>=3?.3f:.2f)).ToArray();
            foreach(var channel in new[] { Mesh.ArrayType.Normal,Mesh.ArrayType.Tangent })
                if(arrays[(int)channel].VariantType!=Variant.Type.Nil)shape[(int)channel]=arrays[(int)channel];
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<Godot.Collections.Array> { shape });
            return source;
        }
        using var source=Source(false);using var conflicting=Source(true);
        using var geometry=new ModelGeometryOperations();
        using var preview=geometry.WeldWithOrigins(item.mesh,.02,null) as KiwiModelMesh;
        var groups=preview!.GetMeta("weld_source_vertices").AsGodotArray<int[]>();
        var averaged=ModelExtrudedShapeOrigins.WeldShapeDeltas(conflicting,item.mesh,preview,groups);
        Check(averaged!=null&&averaged.TryGetValue(Vector3.Zero,out var deltas)&&
            deltas.Length==1&&Mathf.IsEqualApprox(deltas[0].Z,.25f),
            "Weld averages different shape movements once per source vertex");
        using var binding=new KiwiRigBinding { source_mesh=source,bone_ids=new[] { "a","b" } };
        var ids=new int[points.Length*4];var amounts=new float[ids.Length];
        for(int vertex=0;vertex<points.Length;vertex++)amounts[vertex*4]=1;
        binding.indices.Add(ids);binding.weights.Add(amounts);
        binding.vertex_influence_locks[new Vector2I(0,0)]=new[] { "a" };
        binding.vertex_influence_locks[new Vector2I(0,3)]=new[] { "a" };
        var transfer=RigWeightTransfer.Create(binding,()=>false);
        using var weldedRender=preview.render_mesh(new Godot.Collections.Array<Material>());
        var corners=ModelExtrudedShapeOrigins.SubdivisionCorners(item.mesh,preview,source,weldedRender,
            preview.GetMeta("weld_source_faces").AsInt32Array(),groups,new[] { 0 },
            new Godot.Collections.Array<Material>(),binding,filterOriginsToFace:true,verifyTargetUvs:false);
        using var shaped=corners==null?null:ModelExtrudedShapeOrigins.RebuildSubdivisionShapes(source,weldedRender,new[] { 0 },corners);
        using var weldedBinding=shaped==null||corners==null||transfer==null||!transfer.WeldWeightsCompatible(item.mesh,groups)?null:
            transfer.TransferSubdivision(shaped,Transform3D.Identity,()=>false,new[] { 0 },corners,welded:true);
        Check(weldedBinding!=null&&weldedBinding.vertex_influence_locks.Count>=2,
            "Weld transfers compatible skin weights and locked influences");
        binding.vertex_influence_locks.Remove(new Vector2I(0,3));
        var partialLockTransfer=RigWeightTransfer.Create(binding,()=>false);
        var partialLocks=partialLockTransfer?.WeldWeights(item.mesh,preview,groups);
        Check(partialLocks!=null&&partialLocks.TryGetValue(Vector3.Zero,out var lockRow)&&lockRow.Locks.Contains("a"),
            "Weld keeps a local lock present on only one source vertex");
        var conflictingIds=(int[])ids.Clone();conflictingIds[3*4]=1;
        using var conflictingBinding=new KiwiRigBinding { source_mesh=source,bone_ids=new[] { "a","b" } };
        conflictingBinding.indices.Add(conflictingIds);conflictingBinding.weights.Add((float[])amounts.Clone());
        var conflictTransfer=RigWeightTransfer.Create(conflictingBinding,()=>false);
        Check(conflictTransfer!=null&&!conflictTransfer.WeldWeightsCompatible(item.mesh,groups),
            "Weld rejects differing skin influences at merged vertices");
        var averagedWeights=conflictTransfer?.WeldWeights(item.mesh,preview,groups);
        bool mixed=false;
        if(averagedWeights!=null&&averagedWeights.TryGetValue(Vector3.Zero,out var mixedRow))
        {
            float a=0,b=0;
            for(int i=0;i<mixedRow.Indices.Length;i++)
            {if(mixedRow.Indices[i]==0)a+=mixedRow.Weights[i];if(mixedRow.Indices[i]==1)b+=mixedRow.Weights[i];}
            mixed=Mathf.IsEqualApprox(a,.5f)&&Mathf.IsEqualApprox(b,.5f);
        }
        Check(mixed,"Weld averages differing unlocked bone weights");
        using var averagedBinding=shaped==null||corners==null||averagedWeights==null?null:
            conflictTransfer?.TransferSubdivision(shaped,Transform3D.Identity,()=>false,new[] { 0 },corners,welded:true,weldWeights:averagedWeights);
        bool consistent=averagedBinding!=null;
        int weldedCorners=0;
        if(averagedBinding!=null)
        {
            using var outputArrays=shaped!.SurfaceGetArrays(0);
            var outputPoints=outputArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            for(int vertex=0;vertex<outputPoints.Length;vertex++)if(outputPoints[vertex].IsEqualApprox(Vector3.Zero))
            {
                weldedCorners++;float a=0,b=0;
                for(int slot=0;slot<4;slot++)
                {int offset=vertex*4+slot;if(averagedBinding.indices[0][offset]==0)a+=averagedBinding.weights[0][offset];if(averagedBinding.indices[0][offset]==1)b+=averagedBinding.weights[0][offset];}
                consistent &= Mathf.IsEqualApprox(a,.5f)&&Mathf.IsEqualApprox(b,.5f);
            }
        }
        Check(consistent&&weldedCorners>=2,"Averaged weld weights transfer to every render corner");
        conflictingBinding.locked_bones=new[] { "a" };
        var lockedTransfer=RigWeightTransfer.Create(conflictingBinding,()=>false);
        Check(lockedTransfer!=null&&lockedTransfer.WeldWeights(item.mesh,preview,groups)==null,
            "Weld rejects incompatible locked weight values");
        item.geometry_source=conflicting;item.geometry_source_hash=GD.Hash(new Godot.Collections.Array { item.mesh.vertices,item.mesh.faces,
            item.mesh.uv,item.mesh.materials,item.mesh.corner_colors });
        session.mode="Object";string error=session.edit_mesh("Weld",.02);
        var welded=session.document.component(id);
        Check(error.Length==0&&welded?.geometry_source is ArrayMesh result&&result.GetBlendShapeCount()==1&&
            welded.mesh!.vertices.Length<topology.Points.Count,"Weld preserves compatible imported shape targets: "+error);
        if(error.Length==0&&welded?.geometry_source is ArrayMesh averagedMesh)
        {
            using var output=averagedMesh.SurfaceGetArrays(0);
            var outputPoints=output[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var outputShape=averagedMesh.SurfaceGetBlendShapeArrays(0)[0][(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int count=0;bool correct=true;
            for(int vertex=0;vertex<outputPoints.Length;vertex++)if(outputPoints[vertex].IsEqualApprox(Vector3.Zero))
            {count++;correct &= Mathf.IsEqualApprox((outputShape[vertex]-outputPoints[vertex]).Z,.25f);}
            Check(count>=2&&correct,"Every welded render corner shares the averaged shape movement");
        }
        if(error.Length==0)
        {
            session.undo();Check(session.document.component(id)?.mesh?.vertices.Length==topology.Points.Count,
                "Undo restores imported vertices before welding");
            session.redo();Check(session.document.component(id)?.geometry_source is ArrayMesh redone&&redone.GetBlendShapeCount()==1,
                "Redo restores the welded shape target");
        }
    }

    private void TestEdgeCollapseAndSlide()
    {
        using var session = new KiwiModelSession();
        var component = session.add("Box");
        string id = component.id;
        session.mode = "Edge";
        session.elements = new[] { 0 };
        Check(session.edit_mesh("Collapse edges").Length == 0, "Collapse merges adjacent vertices");
        var result = session.document.component(id)!.mesh!;
        Check(Valid(result) && Closed(result) && result.vertices.Length == 7 && result.faces.Count == 6,
            "Collapse keeps the box closed and reduces adjacent quads to triangles");
        session.undo();
        Check(session.document.component(id)!.mesh!.vertices.Length == 8, "Collapse undo restores both endpoints");
        session.elements = Enumerable.Range(0, 12).ToArray();
        Check(session.edit_mesh("Collapse edges").Length != 0
            && session.document.component(id)!.mesh!.vertices.Length == 8,
            "Collapse rejects removing every face");

        var strip = new ModelGeometryOperations.Topology();
        for (int i = 0; i < 6; i++)
            strip.Points.Add(new Vector3(i % 3, 0, i / 3));
        strip.AddFace(new[] { 0, 1, 4, 3 });
        strip.AddFace(new[] { 1, 2, 5, 4 });
        session.document.component(id)!.mesh = (KiwiModelMesh)strip.Build();
        int edgeIndex = ModelGeometryOperations.Edges(strip.Faces.ToArray()).FindIndex(edge => edge.A == 1 && edge.B == 4);
        session.elements = new[] { edgeIndex };
        Check(session.edit_mesh("Slide edge", .25).Length == 0, "Slide moves toward the first adjacent quad");
        result = session.document.component(id)!.mesh!;
        Check(Valid(result) && result.vertices[1].X == .75f && result.vertices[4].X == .75f
            && session.elements.Single() == edgeIndex, "Edge slide preserves topology and edge selection");
        session.undo();
        Check(session.edit_mesh("Slide edge", -.5).Length == 0
            && session.document.component(id)!.mesh!.vertices[4].X == 1.5f,
            "Negative slide moves toward the other adjacent quad");
    }

    private void TestTangentialRelax()
    {
        var patch = new ModelGeometryOperations.Topology();
        patch.Points.AddRange(new[] { new Vector3(-1, 0, -1), new Vector3(1, 0, -1),
            new Vector3(1, 0, 1), new Vector3(-1, 0, 1), new Vector3(.4f, 0, -.15f) });
        for (int i = 0; i < 4; i++)
            patch.AddFace(new[] { i, (i + 1) % 4, 4 });
        using var mesh = patch.Build();
        var relaxed = ModelGeometryOperations.SmoothPositions(new ModelMeshOperations.Snapshot(mesh), 1, 1, true);
        Check(relaxed[4].IsZeroApprox() && relaxed.Take(4).SequenceEqual(patch.Points.Take(4)),
            "Relax evenly spaces a patch along its surface and retains the boundary");
    }

    private void TestImmediateBoolean()
    {
        using var engine = new ModelMeshOperations();
        using var target = KiwiModelPrimitives.box(Vector3.One * 2);
        using var cutter = KiwiModelPrimitives.create("Cylinder", new Settings
        {
            ["radius"] = .3, ["height"] = 3.0, ["segments"] = 12
        });
        using(var sheet=new KiwiModelMesh { vertices=new[]{Vector3.Zero,Vector3.Right,Vector3.Up} })
        {
            sheet.add_face(new[]{0,1,2});
            Check(ModelBooleanOperation.InputError(target,sheet,Transform3D.Identity,engine).Length>0,
                "Boolean rejects an open operand before invoking CSG");
            using var rejected=ModelBooleanOperation.BakeImmediately(target,sheet,Transform3D.Identity,
                CsgShape3D.OperationEnum.Subtraction,new(),new(),engine);
            Check(rejected==null&&target.faces.Count==6&&sheet.faces.Count==1,
                "A rejected Boolean preserves both editable operands");
        }
        using var targetMaterial = new StandardMaterial3D { AlbedoColor = Colors.Blue };
        using var cutterMaterial = new StandardMaterial3D { AlbedoColor = Colors.Red };
        using var result = ModelBooleanOperation.BakeImmediately(target, cutter, Transform3D.Identity,
            CsgShape3D.OperationEnum.Subtraction, new() { targetMaterial }, new() { cutterMaterial }, engine) as KiwiModelMesh;
        Check(result != null && Valid(result) && Closed(result) && result.faces.Count > 12,
            "Off-tree CSG creates real closed geometry with a through-hole");
        Check(result != null && result.GetMeta("boolean_materials").AsGodotArray().Any(material => material.As<Material>() == cutterMaterial),
            "Off-tree CSG preserves the cutter material on exposed surfaces");
        var smallCutter = new Transform3D(Basis.FromScale(new Vector3(.002f, 1.2f, .002f)), Vector3.Zero);
        using var smallCut = ModelBooleanOperation.BakeImmediately(target, target, smallCutter,
            CsgShape3D.OperationEnum.Subtraction, new(), new(), engine) as KiwiModelMesh;
        if (smallCut != null)
        {
            using var render = smallCut.render_mesh();
            using var triangles = render.GenerateTriangleMesh();
            using var throughHole = triangles.IntersectRay(new Vector3(0, 2, 0), Vector3.Down);
            using var solidSide = triangles.IntersectRay(new Vector3(.5f, 2, 0), Vector3.Down);
            Check(throughHole.Count == 0 && solidSide.Count > 0,
                "A small scaled cutter produces a real hole without rejecting its valid transform");
        }
        else Check(false, "A small scaled cutter produces a real hole without rejecting its valid transform");
        var shift = new Transform3D(Basis.Identity, Vector3.Right);
        using var union = ModelBooleanOperation.BakeImmediately(target, target, shift,
            CsgShape3D.OperationEnum.Union, new(), new(), engine) as KiwiModelMesh;
        using var overlap = ModelBooleanOperation.BakeImmediately(target, target, shift,
            CsgShape3D.OperationEnum.Intersection, new(), new(), engine) as KiwiModelMesh;
        Check(union != null && Closed(union) && Mathf.IsEqualApprox(union.bounds().Size.X, 3),
            "Live Union includes both operands");
        Check(overlap != null && Closed(overlap) && Mathf.IsEqualApprox(overlap.bounds().Size.X, 1),
            "Live Intersection retains only the overlapping volume");

        using var document = new KiwiModelDocument();
        var targetItem = new KiwiModelComponent { id = "target", mesh = target.copy_mesh() };
        var cutterItem = new KiwiModelComponent { id = "cutter", mesh = target.copy_mesh(), transform = shift };
        targetItem.modifiers.Add(new Settings { ["type"] = "Boolean", ["enabled"] = true,
            ["cutter_id"] = "cutter", ["operation"] = (int)CsgShape3D.OperationEnum.Intersection });
        document.components.Add(targetItem); document.components.Add(cutterItem);
        using var bindingImport = new RigBindingImport();
        using var bindingMesh = bindingImport.SourceInDocument(document, targetItem);
        Check(bindingMesh != null && Mathf.IsEqualApprox(bindingMesh.GetAabb().Size.X, 1),
            "Rig binding evaluates document-dependent Boolean geometry");
        var miniature = Basis.FromScale(Vector3.One * .01f);
        targetItem.transform = new Transform3D(miniature, Vector3.Zero);
        cutterItem.transform = new Transform3D(miniature, new Vector3(.01f, 0, 0));
        using var modifiers = new ModelModifiers();
        using var smallResult = (KiwiModelMesh)modifiers.EvaluateInDocument(targetItem,
            ModelDocumentOperations.Lookup(document));
        Check(!smallResult.HasMeta("boolean_error") && Mathf.IsEqualApprox(smallResult.bounds().Size.X, 1),
            "A live Boolean works when both components have small, invertible world transforms");
    }

    private void TestModifiers(KiwiModelMesh box)
    {
        var unitBounds = new Aabb(Vector3.Zero, Vector3.One);
        const float miniatureScale = .00001f;
        var miniatureBounds = new Aabb(Vector3.Zero, Vector3.One * miniatureScale);
        var point = new Vector3(.35f, .75f, .2f);
        var tangent = new Vector3(.3f, .8f, .4f).Normalized();
        var normal = new Vector3(.7f, -.2f, .5f).Normalized();
        foreach (string deformation in new[] { "Twist", "Taper" })
        {
            float amount = deformation == "Twist" ? 65 : .7f;
            Vector3 ordinary = ModelModifiers.DeformPosition(deformation, point, 1, amount, unitBounds);
            Vector3 small = ModelModifiers.DeformPosition(deformation, point * miniatureScale, 1, amount, miniatureBounds) / miniatureScale;
            Vector3 ordinaryTangent = ModelModifiers.DeformTangent(deformation, point, tangent, 1, amount, unitBounds);
            Vector3 smallTangent = ModelModifiers.DeformTangent(deformation, point * miniatureScale, tangent, 1, amount, miniatureBounds);
            Vector3 ordinaryNormal = ModelModifiers.DeformNormal(deformation, point, normal, 1, amount, unitBounds);
            Vector3 smallNormal = ModelModifiers.DeformNormal(deformation, point * miniatureScale, normal, 1, amount, miniatureBounds);
            Check(ordinary.DistanceTo(small) < .0001f && ordinaryTangent.DistanceTo(smallTangent) < .0001f &&
                ordinaryNormal.DistanceTo(smallNormal) < .0001f,
                deformation + " preserves position and shading behavior at miniature scale");
            var flatBounds = new Aabb(Vector3.Zero, new Vector3(1, 0, 1));
            var flatPoint = new Vector3(.35f, 0, .2f);
            Check(ModelModifiers.DeformPosition(deformation, flatPoint, 1, amount, flatBounds) == flatPoint &&
                ModelModifiers.DeformTangent(deformation, flatPoint, tangent, 1, amount, flatBounds) == tangent &&
                ModelModifiers.DeformNormal(deformation, flatPoint, normal, 1, amount, flatBounds) == normal,
                deformation + " leaves a zero-extent axis and its shading unchanged");
        }
        var stack = new Godot.Collections.Array<Settings>
        {
            new Settings { ["type"] = "Twist", ["axis"] = 1, ["amount"] = 75.0 },
            new Settings { ["type"] = "Taper", ["axis"] = 0, ["amount"] = -.6 },
            new Settings { ["type"] = "Twist", ["axis"] = 2, ["amount"] = -35.0 }
        };
        bool prepared = ModelModifiers.TryDeformationStages(box.vertices, stack, out var displayed, out var stages);
        bool roundTrip = prepared && displayed.Length == box.vertices.Length;
        for (int index = 0; roundTrip && index < displayed.Length; index++)
            roundTrip &= ModelModifiers.TryInvertDeformation(displayed[index], stages, out var original) &&
                original.DistanceTo(box.vertices[index]) < .0001f;
        Check(roundTrip, "A mixed live deformation stack maps displayed points back to their authored positions");
        var lattice = (from x in new[] { -1f, 0f, 1f } from y in new[] { -1f, 0f, 1f }
                       from z in new[] { -1f, 0f, 1f } select new Vector3(x, y, z)).ToArray();
        bool latticeReady = ModelModifiers.TryDeformationStages(lattice, stack, out var latticeDisplay, out var latticeStages);
        var fixedBounds = latticeReady ? ModelModifiers.PrepareFixedBounds(lattice, latticeStages, new[] { 13 }) : null;
        Vector3 smallTarget = latticeReady ? latticeDisplay[13] + new Vector3(.01f, .01f, .01f) : Vector3.Zero;
        bool fast = fixedBounds != null && ModelModifiers.TrySolveFixedBounds(lattice, new[] { 13 }, new[] { smallTarget }, fixedBounds, out var fastResult) &&
            ModelModifiers.TryDeformationStages(fastResult, stack, out var fastDisplay, out _) && fastDisplay[13].DistanceTo(smallTarget) < .0001f;
        Check(fast, "Fixed-bounds editing accurately solves an interior vertex without a full iterative pass");
        Check(fixedBounds != null && !ModelModifiers.TrySolveFixedBounds(lattice, new[] { 13 }, new[] { new Vector3(10, 10, 10) }, fixedBounds, out _),
            "Fixed-bounds editing falls back when a gesture changes the deformation bounds");
        if (prepared)
        {
            Vector3 desired = displayed[0] + new Vector3(.03f, .02f, -.01f);
            bool solved = ModelModifiers.TrySolveDeformedTargets(box.vertices, stack, new[] { 0 }, new[] { desired }, out var updated) &&
                ModelModifiers.TryDeformationStages(updated, stack, out var actual, out _) && actual[0].DistanceTo(desired) < .0001f;
            Check(solved, "Deformed-point editing accounts for bounds that move with the edited vertex");
            var random = new Random(4); bool varied = true;
            for (int sample = 0; sample < 80; sample++)
            {
                int index = sample % displayed.Length;
                Vector3 target = displayed[index] + new Vector3((float)(random.NextDouble() - .5) * .12f,
                    (float)(random.NextDouble() - .5) * .12f, (float)(random.NextDouble() - .5) * .12f);
                varied &= ModelModifiers.TrySolveDeformedTargets(box.vertices, stack, new[] { index }, new[] { target }, out var candidate) &&
                    ModelModifiers.TryDeformationStages(candidate, stack, out var result, out _) && result[index].DistanceTo(target) < .0001f;
            }
            Check(varied, "Bounds-aware deformation editing converges for varied small gestures");
            bool multi = true;
            int[] faceVertices = { 0, 1, 2, 3 };
            for (int sample = 0; sample < 30; sample++)
            {
                var delta = new Vector3((float)(random.NextDouble() - .5) * .06f,
                    (float)(random.NextDouble() - .5) * .06f, (float)(random.NextDouble() - .5) * .06f);
                var targets = faceVertices.Select(index => displayed[index] + delta).ToArray();
                bool solvedFace = ModelModifiers.TrySolveDeformedTargets(box.vertices, stack, faceVertices, targets, out var candidate) &&
                    ModelModifiers.TryDeformationStages(candidate, stack, out var result, out _) &&
                    Enumerable.Range(0, faceVertices.Length).All(index => result[faceVertices[index]].DistanceTo(targets[index]) < .0001f);
                multi &= solvedFace;
            }
            Check(multi, "Bounds-aware deformation editing follows multi-vertex gestures");
        }
        foreach (string kind in KiwiModelModifiers.types())
        {
            using var result = KiwiModelModifiers.apply(box, new Settings { ["type"] = kind, ["amount"] = .1, ["axis"] = 0, ["count"] = 2 });
            Check(Valid(result), "Functional modifier " + kind);
        }
        using var mirrored = KiwiModelModifiers.apply(box, new Settings { ["type"] = "Mirror", ["axis"] = 0 });
        Check(Closed(mirrored), "Bisected mirror welds the seam");
        var incline = new Vector3(1, .6f, .25f).Normalized();
        const float distance = .16f;
        using var angled = KiwiModelModifiers.apply(box, new Settings
        {
            ["type"] = "Mirror", ["axis"] = 3, ["plane_normal"] = incline, ["plane_offset"] = distance
        });
        var contour = angled.vertices;
        Check(Valid(angled) && Closed(angled) && contour.All(point =>
        {
            var reflection = point - 2 * (point.Dot(incline) - distance) * incline;
            return contour.Any(candidate => candidate.DistanceSquaredTo(reflection) < 1e-8f);
        }), "A translated, tilted mirror plane creates an exact reflection with a welded seam");
        using var radial = KiwiModelModifiers.apply(box, new Settings { ["type"] = "Radial array", ["axis"] = 1, ["count"] = 4, ["amount"] = 3.0 });
        bool onRing = true;
        for (int index = 0; index < 4; index++)
        {
            var center = Vector3.Zero;
            for (int vertex = 0; vertex < box.vertices.Length; vertex++)
                center += radial.vertices[index * box.vertices.Length + vertex] / box.vertices.Length;
            onRing &= Math.Abs(center.Length() - 3) <= .0001;
        }
        Check(onRing, "Every radial array copy lies on the requested radius");
    }

    private void TestNativeCoincidentAttributes()
    {
        foreach(bool colors in new[] {false,true})
        {
            using var item=new KiwiModelComponent();using var mesh=new KiwiModelMesh();
            mesh.vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero,Vector3.Right,Vector3.Up};
            mesh.faces=new Godot.Collections.Array<int[]> {new[] {0,1,2},new[] {3,4,5}};
            mesh.uv=new Godot.Collections.Array<Vector2[]> {new[] {Vector2.Zero,Vector2.Right,Vector2.Up},new[] {Vector2.Zero,Vector2.Right,Vector2.Up}};
            mesh.materials=new[] {0,0};item.mesh=mesh;
            if(colors)mesh.corner_colors=new Godot.Collections.Array<Color[]> {
                Enumerable.Repeat(new Color(.1234f,.2f,.3f),3).ToArray(),Enumerable.Repeat(new Color(.8f,.2f,.3f),3).ToArray()};
            else mesh.corner_normals=new Godot.Collections.Array<Vector3[]> {
                Enumerable.Repeat(new Vector3(.1f,.2f,-1),3).ToArray(),Enumerable.Repeat(new Vector3(.8f,.2f,-1),3).ToArray()};
            item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
            using var source=mesh.render_mesh(item.surface_materials);int count=source.SurfaceGetArrayLen(0);
            var ids=new int[count*4];var weights=new float[count*4];
            for(int vertex=0;vertex<count;vertex++){ids[vertex*4]=vertex>=3?1:0;weights[vertex*4]=1;}
            using var binding=new KiwiRigBinding {source_mesh=source,bone_ids=new[] {"first","second"},indices=new() {ids},weights=new() {weights}};item.binding=binding;
            bool built=ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {0,1},item.surface_materials,out var result,out var skin,out _);
            using(result)using(skin)
            {
                bool matched=built&&result?.source_mesh is ArrayMesh split&&split.GetSurfaceCount()==2;
                if(matched)for(int surface=0;surface<2;surface++)
                {
                    using var data=result!.source_mesh!.SurfaceGetArrays(surface);
                    matched &= data[(int)Mesh.ArrayType.Index].AsInt32Array().All(index=>surface==0?index<3:index>=3)&&result.indices[surface].SequenceEqual(ids);
                }
                Check(matched,$"Native overlapping weighted faces can be distinguished by {(colors?"vertex colors":"authored normals")}");
            }
        }
    }

    private void TestNativeSeamMaterialWeights()
    {
        using var item=new KiwiModelComponent();using var mesh=new KiwiModelMesh();
        mesh.vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Zero,Vector3.One,Vector3.Up};
        mesh.faces=new Godot.Collections.Array<int[]> {new[] {0,1,2},new[] {3,4,5}};
        mesh.uv=new Godot.Collections.Array<Vector2[]> {new[] {Vector2.Zero,Vector2.Right,Vector2.One},new[] {Vector2.Up,Vector2.One,Vector2.Right}};
        mesh.materials=new[] {0,0};item.mesh=mesh;item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
        using var source=mesh.render_mesh(item.surface_materials);int count=source.SurfaceGetArrayLen(0);
        var ids=new int[count*4];var weights=new float[count*4];
        for(int vertex=0;vertex<count;vertex++){ids[vertex*4]=vertex>=3?1:0;weights[vertex*4]=1;}
        using var binding=new KiwiRigBinding {source_mesh=source,bone_ids=new[] {"first","second"},indices=new() {ids},weights=new() {weights}};
        item.binding=binding;
        bool built=ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {0,1},item.surface_materials,out var result,out var skin,out _);
        using(result)using(skin)
            Check(built&&result!=null&&result.indices.Count==2&&result.indices.All(values=>values.SequenceEqual(ids))&&
                result.weights.All(values=>values.SequenceEqual(weights)),
                "Native material splits preserve distinct weights at coincident seam vertices");
        mesh.vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero,Vector3.Right,Vector3.Up};
        mesh.uv=new Godot.Collections.Array<Vector2[]> {
            new[] {new Vector2(.123456f,.234567f),new Vector2(.712345f,.234567f),new Vector2(.123456f,.734567f)},
            new[] {new Vector2(2.123456f,2.234567f),new Vector2(2.712345f,2.234567f),new Vector2(2.123456f,2.734567f)} };
        using var overlapSource=mesh.render_mesh(item.surface_materials);
        using var overlapBinding=new KiwiRigBinding {source_mesh=overlapSource,bone_ids=new[] {"first","second"},indices=new() {ids},weights=new() {weights}};
        item.binding=overlapBinding;
        bool overlapBuilt=ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {0,1},item.surface_materials,out var overlapResult,out var overlapSkin,out _);
        using(overlapResult)using(overlapSkin)
        {
            bool preserved=overlapBuilt&&overlapResult?.source_mesh is ArrayMesh overlap&&overlap.GetSurfaceCount()==2;
            if(preserved)for(int surface=0;surface<2;surface++)
            {
                using var data=overlapResult!.source_mesh!.SurfaceGetArrays(surface);
                preserved &= data[(int)Mesh.ArrayType.Index].AsInt32Array().All(index=>surface==0?index<3:index>=3)&&
                    overlapResult.indices[surface].SequenceEqual(ids);
            }
            Check(preserved,"Native UV seams distinguish overlapping faces without exchanging skin weights");
        }
        mesh.uv[1]=(Vector2[])mesh.uv[0].Clone();using var ambiguousSource=mesh.render_mesh(item.surface_materials);
        using var ambiguousBinding=new KiwiRigBinding {source_mesh=ambiguousSource,bone_ids=new[] {"first","second"},indices=new() {ids},weights=new() {weights}};
        item.binding=ambiguousBinding;
        Check(!ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {0,1},item.surface_materials,out _,out _,out string error)&&error.Contains("ambiguous"),
            "Native overlapping faces with indistinguishable UVs remain protected");
    }

    private void TestSavedNativeMaterialRecovery()
    {
        using var first=new KiwiModelComponent();using var second=new KiwiModelComponent();using var mesh=new KiwiModelMesh();
        mesh.vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.Up};mesh.faces=new Godot.Collections.Array<int[]> {new[] {0,1,2}};
        mesh.uv=new Godot.Collections.Array<Vector2[]> {new[] {Vector2.Zero,Vector2.Right,Vector2.Up}};mesh.materials=new[] {1};first.mesh=mesh;
        using var other=mesh.copy_mesh();other.materials=new[] {0};second.mesh=other;
        using var red=new StandardMaterial3D {AlbedoColor=Colors.Red};using var blue=new StandardMaterial3D {AlbedoColor=Colors.Blue};
        first.surface_materials.Add(red);first.surface_materials.Add(blue);second.surface_materials.Add(red);second.surface_materials.Add(blue);
        using var source=mesh.render_mesh(first.surface_materials);using var binding=new KiwiRigBinding {source_mesh=source};first.binding=binding;second.binding=binding;
        var firstVisual=new MeshInstance3D {Mesh=source};var secondVisual=new MeshInstance3D {Mesh=source};
        ModelBoundMaterialOverrides.Apply(firstVisual,source,true,first.surface_materials,material=>material,first);
        ModelBoundMaterialOverrides.Apply(secondVisual,source,true,second.surface_materials,material=>material,second);
        bool correct=firstVisual.GetSurfaceOverrideMaterial(0)==blue&&secondVisual.GetSurfaceOverrideMaterial(0)==red&&
            !source.HasMeta("kiwi_modifier_source_surfaces");
        other.vertices=new[] {Vector3.Back,Vector3.Right,Vector3.Up};var mismatch=new MeshInstance3D {Mesh=source};
        ModelBoundMaterialOverrides.Apply(mismatch,source,true,second.surface_materials,material=>material,second);
        correct &= mismatch.GetSurfaceOverrideMaterial(0)==null;
        firstVisual.Free();secondVisual.Free();mismatch.Free();
        Check(correct,"Saved native bindings recover material slots per visual and retain source materials for mismatched geometry");
        using var twoFaces=new KiwiModelMesh {vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up},
            faces=new Godot.Collections.Array<int[]> {new[] {0,1,2},new[] {0,2,3}},
            uv=new Godot.Collections.Array<Vector2[]> {new[] {Vector2.Zero,Vector2.Right,Vector2.One},new[] {Vector2.Zero,Vector2.One,Vector2.Up}},
            materials=new[] {1,0}};
        first.mesh=twoFaces;using var oldSource=twoFaces.render_mesh(first.surface_materials);
        var cachedVisual=new MeshInstance3D {Mesh=oldSource};
        ModelBoundMaterialOverrides.Apply(cachedVisual,oldSource,true,first.surface_materials,material=>material,first);
        bool invalidated=cachedVisual.GetSurfaceOverrideMaterial(0)==blue;
        twoFaces.faces=new Godot.Collections.Array<int[]> {new[] {0,2,3},new[] {0,1,2}};
        ModelBoundMaterialOverrides.Apply(cachedVisual,oldSource,true,first.surface_materials,material=>material,first);
        invalidated &= cachedVisual.GetSurfaceOverrideMaterial(0)==null&&cachedVisual.GetSurfaceOverrideMaterial(1)==null;
        cachedVisual.Free();Check(invalidated,"Recovered material mappings invalidate when face order changes");
    }

    private void TestSplitWeightSelection()
    {
        using var document=new KiwiModelDocument();using var item=new KiwiModelComponent {id="selected"};
        using var source=new ArrayMesh();using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up};
        for(int surface=0;surface<3;surface++)source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        source.SetMeta("kiwi_material_surface_lineage",new[] {0,0,1});
        using var binding=new KiwiRigBinding {source_mesh=source};item.binding=binding;document.components.Add(item);
        using var selected=new Settings { ["selected:0:1"]=new Settings { ["id"]="selected",["surface"]=0,["vertex"]=1 } };
        RigPaintGeometry.ExpandSplitRegion(document,selected);
        Check(selected.Count==2&&selected.ContainsKey("selected:1:1")&&!selected.ContainsKey("selected:2:1"),
            "Selecting a split weight vertex includes its copies but not an independent coincident surface");
    }

    private void TestCoincidentMaterialAttributes()
    {
        foreach(bool colors in new[] {false,true})
        {
            using var item=new KiwiModelComponent();using var source=new ArrayMesh();using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero,Vector3.Right,Vector3.Up};
            arrays[(int)Mesh.ArrayType.Index]=new[] {0,1,2,3,4,5};
            arrays[(int)Mesh.ArrayType.TexUV]=new[] {Vector2.Zero,Vector2.Right,Vector2.Up,Vector2.Zero,Vector2.Right,Vector2.Up};
            if(colors)arrays[(int)Mesh.ArrayType.Color]=new[] {Colors.Red,Colors.Red,Colors.Red,Colors.Blue,Colors.Blue,Colors.Blue};
            else arrays[(int)Mesh.ArrayType.Normal]=new[] {Vector3.Forward,Vector3.Forward,Vector3.Forward,Vector3.Back,Vector3.Back,Vector3.Back};
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);item.mesh=KiwiModelMesh.from_mesh(source);item.geometry_source=source;
            item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
            using(var hash=new GArray {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hash);
            using var result=ModelImportedMaterialRemap.Rebuild(item,new[] {0,1},out _);
            bool matched=result!=null&&result.GetSurfaceCount()==2;
            if(result!=null)for(int surface=0;surface<2;surface++)
            {
                using var data=result.SurfaceGetArrays(surface);
                matched &= data[(int)Mesh.ArrayType.Index].AsInt32Array().SequenceEqual(surface==0?new[] {0,1,2}:new[] {3,4,5});
            }
            Check(matched,$"Imported overlapping faces can be distinguished by {(colors?"vertex colors":"authored normals")}");
        }
    }

    private void TestCoincidentMaterialAssignments()
    {
        using var source=new ArrayMesh();using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up};
        arrays[(int)Mesh.ArrayType.Index]=new[] {0,1,2,0,1,2};source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        using var item=new KiwiModelComponent {mesh=KiwiModelMesh.from_mesh(source),geometry_source=source};
        item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
        using(var hash=new GArray {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hash);
        using var equal=ModelImportedMaterialRemap.Rebuild(item,new[] {1,1},out _);
        bool preserved=equal!=null&&equal.GetSurfaceCount()==1;
        if(equal!=null){using var data=equal.SurfaceGetArrays(0);preserved &= data[(int)Mesh.ArrayType.Index].AsInt32Array().Length==6;}
        Check(preserved,"Coincident imported faces can share one new material without losing triangles");
        using var conflicting=ModelImportedMaterialRemap.Rebuild(item,new[] {0,1},out string error);
        Check(conflicting==null&&error.Contains("ambiguous"),"Conflicting material assignments on coincident faces remain guarded");
        using var seams=new ArrayMesh();using var seamArrays=new GArray();seamArrays.Resize((int)Mesh.ArrayType.Max);
        seamArrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.Zero,Vector3.Right,Vector3.Up};
        seamArrays[(int)Mesh.ArrayType.TexUV]=new[] {Vector2.Zero,Vector2.Right,Vector2.Up,new Vector2(2,2),new Vector2(3,2),new Vector2(2,3)};
        seamArrays[(int)Mesh.ArrayType.Index]=new[] {0,1,2,3,4,5};
        using var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Back,Vector3.Right+Vector3.Back,Vector3.Up+Vector3.Back,Vector3.Forward,Vector3.Right+Vector3.Forward,Vector3.Up+Vector3.Forward};
        seams.AddBlendShape("Distinct");seams.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,seamArrays,new Godot.Collections.Array<GArray> {shape});
        using var seamItem=new KiwiModelComponent {mesh=KiwiModelMesh.from_mesh(seams),geometry_source=seams};
        seamItem.surface_materials.Add(new StandardMaterial3D());seamItem.surface_materials.Add(new StandardMaterial3D());
        using(var hash=new GArray {seamItem.mesh.vertices,seamItem.mesh.faces,seamItem.mesh.uv,seamItem.mesh.materials,seamItem.mesh.corner_colors})seamItem.geometry_source_hash=GD.Hash(hash);
        var ids=new int[24];var weights=new float[24];for(int vertex=0;vertex<6;vertex++){ids[vertex*4]=vertex<3?0:1;weights[vertex*4]=1;}
        using var binding=new KiwiRigBinding {source_mesh=seams,bone_ids=new[] {"first","second"},indices=new() {ids},weights=new() {weights}};seamItem.binding=binding;
        using var split=ModelImportedMaterialRemap.RebuildForComponent(seamItem,new[] {0,1},out var rebuiltBinding,out var rebuiltSkin,out _);
        using(rebuiltBinding)using(rebuiltSkin)
        {
            bool identified=split!=null&&rebuiltBinding!=null&&rebuiltSkin!=null&&split.GetSurfaceCount()==2&&split.GetBlendShapeCount()==1;
            if(identified)for(int surface=0;surface<2;surface++)
            {
                using var data=split!.SurfaceGetArrays(surface);
                identified &= data[(int)Mesh.ArrayType.Index].AsInt32Array().SequenceEqual(surface==0?new[] {0,1,2}:new[] {3,4,5})&&
                    rebuiltBinding!.indices[surface].SequenceEqual(ids)&&rebuiltBinding.weights[surface].SequenceEqual(weights);
            }
            Check(identified,"Distinct UVs disambiguate coincident faces while preserving blend shapes and skin weights");
        }
    }

    private void TestNativeWeightedMaterials()
    {
        using var item=new KiwiModelComponent();using var mesh=new KiwiModelMesh();
        mesh.vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up};
        mesh.faces=new Godot.Collections.Array<int[]> {new[] {0,1,2},new[] {0,2,3}};
        mesh.uv=new Godot.Collections.Array<Vector2[]> {new[] {Vector2.Zero,Vector2.Right,Vector2.One},new[] {Vector2.Zero,Vector2.One,Vector2.Up}};
        mesh.materials=new[] {0,0};item.mesh=mesh;
        item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
        using var source=mesh.render_mesh(item.surface_materials);int count=source.SurfaceGetArrayLen(0);
        using var original=new KiwiRigBinding {source_mesh=source,bone_ids=new[] {"first","second"},
            indices=new() {Enumerable.Range(0,count*4).Select(i=>i%4==1?1:0).ToArray()},
            weights=new() {Enumerable.Range(0,count*4).Select(i=>i%4==0?.75f:i%4==1?.25f:0f).ToArray()}};
        item.binding=original;
        bool built=ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {0,1},item.surface_materials,out var replacement,out var skin,out _);
        using(replacement)using(skin)
        {
            Check(built&&replacement!=null&&skin?.GetSurfaceCount()==2&&replacement.weights.Count==2&&
                replacement.source_mesh!.GetMeta("kiwi_material_surface_lineage").AsInt32Array().SequenceEqual(new[] {0,0})&&
                replacement.weights.All(weights=>weights.SequenceEqual(original.weights[0]))&&item.binding==original&&mesh.materials.SequenceEqual(new[] {0,0}),
                "Native weighted material splits preserve painted influences and stage the edit");
            if(replacement==null||skin==null)return;
            using(var rig=new KiwiModelComponent {is_skeleton=true})
            using(var geometry=new RigBindingGeometry())
            {
                KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"First");
                KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Second");
                rig.bones[0]["id"]="first";rig.bones[1]["id"]="second";
                var skeleton=new Skeleton3D();AddChild(skeleton);
                skeleton.AddBone("First");skeleton.SetBoneRest(0,rig.bones[0]["rest"].AsTransform3D());
                skeleton.AddBone("Second");skeleton.SetBoneRest(1,rig.bones[1]["rest"].AsTransform3D());
                skeleton.SetBonePosePosition(0,new Vector3(.2f,.3f,0));skeleton.SetBonePoseRotation(1,new Quaternion(Vector3.Forward,.7f));
                var before=geometry.deformed_points(original,rig,0,skeleton);bool same=before.Length==count;
                for(int surface=0;surface<replacement.source_mesh!.GetSurfaceCount();surface++)
                {
                    var after=geometry.deformed_points(replacement,rig,surface,skeleton);
                    same &= after.Length==before.Length&&after.Zip(before,(a,b)=>a.DistanceTo(b)<.0001f).All(equal=>equal);
                }
                Check(same,"Native material splits retain the same posed weighted mesh");skeleton.QueueFree();
            }
            item.binding=replacement;item.skin_mesh=skin;mesh.materials=new[] {0,1};
            bool again=ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {1,1},item.surface_materials,out var repeated,out var repeatedSkin,out _);
            using(repeated)using(repeatedSkin)
                Check(again&&repeated?.source_mesh?.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().All(slot=>slot==1)==true,
                    "Native weighted materials can be reassigned repeatedly");
            mesh.vertices=new[] {Vector3.Back,Vector3.Right,Vector3.One,Vector3.Up};
            Check(!ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {1,1},item.surface_materials,out _,out _,out _),
                "Native weighted material changes reject stale geometry");
        }
        mesh.vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up};mesh.materials=new[] {1,1};
        item.binding=null;item.skin_mesh=null;
        using(var importer=new RigBindingImport())using(var tagged=importer.source(item) as ArrayMesh)
        {
            var visual=new MeshInstance3D {Mesh=tagged};
            ModelBoundMaterialOverrides.Apply(visual,tagged,true,item.surface_materials,material=>material);
            bool correct=tagged!=null&&tagged.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().SequenceEqual(new[] {1})&&
                visual.GetSurfaceOverrideMaterial(0)==item.surface_materials[1];
            visual.Free();Check(correct,"Native rig sources retain sparse material slots for bound viewport overrides");
        }
        using var noncontiguousSource=mesh.render_mesh(item.surface_materials);
        using var noncontiguousBinding=new KiwiRigBinding {source_mesh=noncontiguousSource,bone_ids=original.bone_ids,
            indices=original.indices,weights=original.weights};
        item.binding=noncontiguousBinding;item.skin_mesh=null;
        bool noncontiguous=ModelImportedMaterialRemap.RebuildNativeWeighted(item,new[] {1,0},item.surface_materials,out var noncontiguousResult,out var noncontiguousSkin,out _);
        using(noncontiguousResult)using(noncontiguousSkin)
            Check(noncontiguous&&noncontiguousResult?.source_mesh?.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().Order().SequenceEqual(new[] {0,1})==true,
                "Native weighted material mapping supports a source using a non-contiguous slot");
    }

    private void TestNativeRigidMaterials()
    {
        using var item=new KiwiModelComponent();using var mesh=new KiwiModelMesh();
        mesh.vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up};
        mesh.faces=new Godot.Collections.Array<int[]> {new[] {0,1,2,3}};
        mesh.uv=new Godot.Collections.Array<Vector2[]> {new[] {Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Up}};
        mesh.materials=new[] {0};item.mesh=mesh;
        item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
        using var source=mesh.render_mesh(item.surface_materials);
        using var original=new KiwiRigBinding {source_mesh=source,rigid_bone_id="bone",attachment_offset=new Transform3D(Basis.Identity,Vector3.Up)};
        item.binding=original;
        bool rebuilt=ModelImportedMaterialRemap.RebuildNativeRigid(item,new[] {1},item.surface_materials,out var replacement,out _);
        using(replacement)
            Check(rebuilt&&replacement?.source_mesh is ArrayMesh result&&result.GetSurfaceCount()==1&&
                result.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().SequenceEqual(new[] {1})&&
                replacement.rigid_bone_id=="bone"&&replacement.attachment_offset.Origin==Vector3.Up&&item.binding==original&&mesh.materials[0]==0,
                "Native rigid material rebuild preserves the attachment and stages the edit");
        using(var altered=new ArrayMesh())
        using(var changedArrays=source.SurfaceGetArrays(0).Duplicate(true))
        {
            var changedUv=changedArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();changedUv[0]+=Vector2.Right*.125f;
            changedArrays[(int)Mesh.ArrayType.TexUV]=changedUv;
            altered.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,changedArrays,flags:source.SurfaceGetFormat(0));
            original.source_mesh=altered;
            Check(!ModelImportedMaterialRemap.RebuildNativeRigid(item,new[] {1},item.surface_materials,out _,out _),
                "Native rigid material changes reject a source with different UV attributes");
        }
        using var different=new ArrayMesh();using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up};different.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
        original.source_mesh=different;
        Check(!ModelImportedMaterialRemap.RebuildNativeRigid(item,new[] {1},item.surface_materials,out _,out _)&&item.binding==original,
            "Native rigid material rebuild rejects a source that differs from editable geometry");
    }

    private void TestImportedMaterialLods()
    {
        using var source=new ArrayMesh();using var arrays=new GArray();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.One,new Vector3(2,0,0),new Vector3(2,1,0)};
        arrays[(int)Mesh.ArrayType.Index]=new[] {0,1,2,1,3,2,1,4,3,4,5,3};
        using var lods=new Godot.Collections.Dictionary {{10.0,new[] {0,1,2,1,4,3}}};
        using var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex]=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Select(point=>point+Vector3.Forward*.2f).ToArray();
        source.AddBlendShape("Expression");source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray> {shape},lods);
        using var item=new KiwiModelComponent {mesh=KiwiModelMesh.from_mesh(source),geometry_source=source};
        item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
        using(var hashInput=new GArray {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hashInput);
        using var result=ModelImportedMaterialRemap.Rebuild(item,new[] {0,0,1,1},out _);
        bool preserved=result!=null&&result.GetSurfaceCount()==2;
        if(result!=null)for(int surface=0;surface<result.GetSurfaceCount();surface++)
        {
            using var mapped=RigBindingGeometry.SurfaceLods(result,result.Get("_surfaces").AsGodotArray(),surface,6);
            preserved &= mapped.Count==1&&mapped[10.0].AsInt32Array().SequenceEqual(surface==0?new[] {0,1,2}:new[] {1,4,3});
        }
        Check(preserved,"Material splits preserve independently assigned LOD triangles");
        using var disappearing=ModelImportedMaterialRemap.Rebuild(item,new[] {0,1,0,1},out _);
        bool emptyLod=false;
        if(disappearing!=null&&disappearing.GetSurfaceCount()==2)
        {
            using var mapped=RigBindingGeometry.SurfaceLods(disappearing,disappearing.Get("_surfaces").AsGodotArray(),1,6);
            var indices=mapped.Count==1?mapped[10.0].AsInt32Array():Array.Empty<int>();
            emptyLod=indices.Length==3&&indices[0]==indices[1]&&indices[1]==indices[2];
            item.mesh.materials=new[] {0,1,0,1};item.geometry_source=disappearing;
            using(var hashInput=new GArray {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hashInput);
            using(var shading=new ModelImportedShading())
            using(var shaded=shading.rebuild(disappearing,item.mesh,true,preserveCornerNormals:true))
            {
                bool shadedLod=shaded!=null&&shaded.GetSurfaceCount()==2&&shaded.GetBlendShapeCount()==1;
                if(shaded!=null)
                {
                    using var lod=RigBindingGeometry.SurfaceLods(shaded,shaded.Get("_surfaces").AsGodotArray(),1,shaded.SurfaceGetArrayLen(1));
                    var hidden=lod.Count==1?lod[10.0].AsInt32Array():Array.Empty<int>();
                    shadedLod &= hidden.Length==3&&hidden[0]==hidden[1]&&hidden[1]==hidden[2];
                }
                Check(shadedLod,"Imported shading rebuild preserves disappearing material LODs");
            }
            using var repeated=ModelImportedMaterialRemap.Rebuild(item,new[] {1,1,1,1},out _);
            emptyLod &= repeated!=null;
        }
        Check(emptyLod,"Material LODs can disappear without blocking a later material reassignment");

        using var simplified=new ArrayMesh();using var otherArrays=new GArray();otherArrays.Resize((int)Mesh.ArrayType.Max);
        otherArrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up,
            new Vector3(3,0,0),new Vector3(4,0,0),new Vector3(4,1,0),new Vector3(3,1,0)};
        otherArrays[(int)Mesh.ArrayType.Index]=new[] {0,1,2,0,2,3,4,5,6,4,6,7};
        using var simplifiedLods=new Godot.Collections.Dictionary {{10.0,new[] {0,1,3,4,5,7}}};
        simplified.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,otherArrays,lods:simplifiedLods);
        using var other=new KiwiModelComponent {mesh=KiwiModelMesh.from_mesh(simplified),geometry_source=simplified};
        other.surface_materials.Add(new StandardMaterial3D());other.surface_materials.Add(new StandardMaterial3D());
        using(var hashInput=new GArray {other.mesh.vertices,other.mesh.faces,other.mesh.uv,other.mesh.materials,other.mesh.corner_colors})other.geometry_source_hash=GD.Hash(hashInput);
        using var simplifiedResult=ModelImportedMaterialRemap.Rebuild(other,new[] {0,0,1,1},out _);
        bool simplifiedPreserved=simplifiedResult!=null&&simplifiedResult.GetSurfaceCount()==2;
        if(simplifiedResult!=null)for(int surface=0;surface<simplifiedResult.GetSurfaceCount();surface++)
        {
            using var mapped=RigBindingGeometry.SurfaceLods(simplifiedResult,simplifiedResult.Get("_surfaces").AsGodotArray(),surface,8);
            simplifiedPreserved &= mapped.Count==1&&mapped[10.0].AsInt32Array().SequenceEqual(surface==0?new[] {0,1,3}:new[] {4,5,7});
        }
        Check(simplifiedPreserved,"Material splits retain simplified LOD triangles with unambiguous vertex materials");
    }

    private void TestImportedMaterialRemap()
    {
        using var source=new ArrayMesh();using var arrays=new GArray();using var item=new KiwiModelComponent();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up};
        arrays[(int)Mesh.ArrayType.Index]=new[] {0,1,2,0,2,3};
        arrays[(int)Mesh.ArrayType.TexUV2]=new[] {Vector2.Zero,Vector2.Right,Vector2.One,Vector2.Down};
        arrays[(int)Mesh.ArrayType.Color]=new[] {Colors.Red,Colors.Green,Colors.Blue,Colors.White};
        using var shape=new GArray();shape.Resize((int)Mesh.ArrayType.Max);
        shape[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Forward,Vector3.Right+Vector3.Forward,Vector3.One+Vector3.Forward,Vector3.Up+Vector3.Forward};
        source.AddBlendShape("Shape");source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,new Godot.Collections.Array<GArray> {shape});
        item.mesh=KiwiModelMesh.from_mesh(source);item.geometry_source=source;
        item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
        using(var hashInput=new GArray {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hashInput);
        using(var originalBinding=new KiwiRigBinding {source_mesh=source,mesh_to_rig=new Transform3D(Basis.Identity,new Vector3(2,3,4)),bone_ids=new[] {"bone","other"},influence_count=4,
            indices=new() {new[] {0,1,0,0,0,1,0,0,0,1,0,0,0,1,0,0}},weights=new() {new[] {.75f,.25f,0,0,.5f,.5f,0,0,.25f,.75f,0,0,1f,0,0,0}}})
        {
            originalBinding.vertex_influence_locks[new Vector2I(0,2)]=new[] {"bone"};item.binding=originalBinding;
            using var boundSource=ModelImportedMaterialRemap.RebuildForComponent(item,new[] {0,1},out var remappedBinding,out var remappedSkin,out _);
            using var ownedBinding=remappedBinding;using var ownedSkin=remappedSkin;
            Check(boundSource!=null&&remappedBinding!=null&&remappedSkin!=null&&remappedSkin.GetSurfaceCount()==2&&
                    remappedBinding.weights.Count==2&&remappedBinding.weights.All(weights=>weights.SequenceEqual(originalBinding.weights[0]))&&
                    remappedBinding.vertex_influence_locks.ContainsKey(new Vector2I(0,2))&&remappedBinding.vertex_influence_locks.ContainsKey(new Vector2I(1,2))&&
                    originalBinding.weights.Count==1&&originalBinding.vertex_influence_locks.Count==1,
                    "Rigged imported material splits preserve skin weights and vertex locks without changing the original");
            if(boundSource!=null)
            {
                using var selected=new Settings { ["fixture:0:2"]=new Settings { ["id"]="fixture",["surface"]=0,["vertex"]=2 } };
                RigPaintGeometry.RemapSplitRegion("fixture",source,boundSource,selected);
                bool selectionRemapped=selected.Count==2&&selected.ContainsKey("fixture:0:2")&&selected.ContainsKey("fixture:1:2");
                RigPaintGeometry.RemapSplitRegion("fixture",boundSource,source,selected);
                selectionRemapped &= selected.Count==1&&selected.ContainsKey("fixture:0:2");
                RigPaintGeometry.RemapSplitRegion("fixture",source,boundSource,selected);
                selectionRemapped &= selected.Count==2;
                using var unrelated=new ArrayMesh();RigPaintGeometry.RemapSplitRegion("fixture",boundSource,unrelated,selected);
                Check(selectionRemapped&&selected.Count==0,
                    "Weight selection follows material split undo and redo and clears for unrelated geometry");
            }
            if(remappedBinding!=null)
            {
                using var document=new KiwiModelDocument();using var weightedItem=new KiwiModelComponent {id="paint",binding=remappedBinding};
                document.components.Add(weightedItem);
                using var selected=new Settings { ["paint:0:0"]=new Settings { ["id"]="paint",["surface"]=0,["vertex"]=0 } };
                RigPaintGeometry.ExpandSplitRegion(document,selected);
                using var before=new Settings();using var after=new Settings();using var touched=new Settings();
                using var paintData=new Settings { ["points"]=new GArray {
                    boundSource!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array(),
                    boundSource.SurfaceGetArrays(1)[(int)Mesh.ArrayType.Vertex].AsVector3Array() } };
                using var weighting=new RigWeighting();
                using(var regionRig=new KiwiModelComponent {id="region-rig",is_skeleton=true})
                {
                    regionRig.bones.Add(new Settings { ["id"]="bone" });regionRig.bones.Add(new Settings { ["id"]="other" });
                    weightedItem.skeleton_id=regionRig.id;
                    using var prepared=weighting.prepare_region(document,regionRig,1,selected,1);
                    Check(prepared["before"].AsGodotDictionary().Count==2&&prepared["after"].AsGodotDictionary().Count==2,
                        "Selected region assignment includes both copies of a split vertex");
                }
                bool painted=weighting.paint_region(weightedItem,paintData,1,Transform3D.Identity,Vector3.Zero,Vector3.Back,
                    1,.1,1,1,"Replace",false,true,true,selected,before,after,touched);
                bool matching=painted&&before.Count==2&&after.Count==2&&
                    remappedBinding.vertex(0,0).GetValueOrDefault(1,0).AsDouble()>.999&&
                    remappedBinding.vertex(1,0).GetValueOrDefault(1,0).AsDouble()>.999;
                using var handler=new RigBindingWeights();handler.apply_weight_patch_to_document(document,before);
                matching &= Math.Abs(remappedBinding.vertex(0,0).GetValueOrDefault(1,0).AsDouble()-.25)<.0001&&
                    Math.Abs(remappedBinding.vertex(1,0).GetValueOrDefault(1,0).AsDouble()-.25)<.0001;
                handler.apply_weight_patch_to_document(document,after);
                matching &= remappedBinding.vertex(0,0).GetValueOrDefault(1,0).AsDouble()>.999&&
                    remappedBinding.vertex(1,0).GetValueOrDefault(1,0).AsDouble()>.999;
                Check(matching,"Selected weight painting updates split vertex copies and restores both through undo and redo patches");
                // The pose comparison below uses the same binding and must
                // start from its original weights, not this test's redo state.
                handler.apply_weight_patch_to_document(document,before);
            }
            if(remappedBinding!=null)
            {
                using var rig=new KiwiModelComponent {is_skeleton=true};
                KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"First");
                KiwiRigMath.add_bone(rig,Vector3.Zero,Vector3.Up,-1,"Second");
                rig.bones[0]["id"]="bone";rig.bones[1]["id"]="other";
                var skeleton=new Skeleton3D();AddChild(skeleton);
                skeleton.AddBone("First");skeleton.SetBoneRest(0,rig.bones[0]["rest"].AsTransform3D());
                skeleton.AddBone("Second");skeleton.SetBoneRest(1,rig.bones[1]["rest"].AsTransform3D());
                skeleton.SetBonePosePosition(0,new Vector3(.2f,.3f,-.1f));
                skeleton.SetBonePoseRotation(1,new Quaternion(Vector3.Forward,.7f));
                using var geometry=new RigBindingGeometry();
                var originalPose=geometry.deformed_points(originalBinding,rig,0,skeleton,new[] {.4f});
                bool samePose=originalPose.Length==4;
                for(int surface=0;surface<remappedBinding.source_mesh!.GetSurfaceCount();surface++)
                {
                    var splitPose=geometry.deformed_points(remappedBinding,rig,surface,skeleton,new[] {.4f});
                    samePose &= splitPose.Length==originalPose.Length&&
                        splitPose.Zip(originalPose,(a,b)=>a.DistanceTo(b)<.0001f).All(equal=>equal);
                }
                Check(samePose,"Material splitting preserves posed skin deformation and blend shapes on every output surface");
                skeleton.QueueFree();
            }
            if(remappedSkin!=null)
                for(int surface=0;surface<remappedSkin.GetSurfaceCount();surface++)
                {
                    using var skinArrays=remappedSkin.SurfaceGetArrays(surface);
                    float[] actualWeights=skinArrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                    Check(skinArrays[(int)Mesh.ArrayType.Bones].AsInt32Array().SequenceEqual(originalBinding.indices[0])&&
                        actualWeights.Length==originalBinding.weights[0].Length&&
                        actualWeights.Zip(originalBinding.weights[0],(a,b)=>Math.Abs(a-b)<.00002f).All(equal=>equal)&&
                        skinArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array()[0].IsEqualApprox(new Vector3(2,3,4))&&
                        remappedSkin.SurfaceGetBlendShapeArrays(surface).Count==1,
                        "Rendered split skin retains weights, rig transform and blend shapes");
                }
            item.binding=null;
        }
        using var rebuilt=ModelImportedMaterialRemap.Rebuild(item,new[] {0,1},out _);
        bool preserved=rebuilt!=null&&rebuilt.GetSurfaceCount()==2&&rebuilt.GetBlendShapeCount()==1;
        if(rebuilt!=null)for(int surface=0;surface<rebuilt.GetSurfaceCount();surface++)
        {
            using var current=rebuilt.SurfaceGetArrays(surface);
            preserved &= current[(int)Mesh.ArrayType.Index].AsInt32Array().Length==3&&
                current[(int)Mesh.ArrayType.TexUV2].AsVector2Array().Length==4&&
                current[(int)Mesh.ArrayType.Color].AsColorArray().Length==4&&rebuilt.SurfaceGetBlendShapeArrays(surface).Count==1;
        }
        Check(preserved,"Imported face-material split retains UV2, colors and blend shapes");
        if(rebuilt==null)return;
        string savedMaterialMesh=$"user://material_remap_{ActorData.new_id()}.tres";
        if(ResourceSaver.Save(rebuilt,savedMaterialMesh)==Error.Ok)
        {
            using var loadedMaterialMesh=ResourceLoader.Load<ArrayMesh>(savedMaterialMesh,cacheMode:ResourceLoader.CacheMode.Ignore);
            Check(loadedMaterialMesh!=null&&loadedMaterialMesh.GetBlendShapeCount()==1&&
                loadedMaterialMesh.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().SequenceEqual(new[] {0,1}),
                "Imported material surface mapping survives resource save and reload");
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(savedMaterialMesh));
        }
        else Check(false,"Imported material surface mapping saves");
        item.mesh.materials=new[] {0,1};item.geometry_source=rebuilt;
        using(var hashInput=new GArray {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hashInput);
        var remainingMaterials=new Godot.Collections.Array<Material> {item.surface_materials[1]};
        using(var removed=ModelImportedMaterialRemap.Rebuild(item,new[] {-1,0},out _,remainingMaterials))
            Check(removed!=null&&removed.GetBlendShapeCount()==1&&
                removed.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().SequenceEqual(new[] {-1,0}),
                "Removing an imported material remaps faces and preserves blend shapes");
        using var again=ModelImportedMaterialRemap.Rebuild(item,new[] {1,1},out _);
        Check(again!=null&&again.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().All(slot=>slot==1),
            "Imported material assignments can be changed repeatedly");
        if(again!=null)
        {
            item.mesh.materials=new[] {1,1};using var shading=new ModelImportedShading();
            using var shaded=shading.rebuild(again,item.mesh,true,preserveCornerNormals:true);
            Check(shaded!=null&&shaded.GetBlendShapeCount()==1&&
                shaded.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().SequenceEqual(new[] {1,1}),
                "Imported shading rebuild preserves repeated material-slot mapping");
            Check(ModelBlendShapeDeformation.RemapAppliedMaterials(item,item.mesh,again)&&
                item.mesh.materials.SequenceEqual(new[] {1,1})&&again.HasMeta("kiwi_material_repartitioned"),
                "Modifier application retains repeated logical material slots");
            item.geometry_source=again;
            using(var hashInput=new GArray {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hashInput);
            foreach(string kind in new[] {"Twist","Taper","Linear array","Radial array"})
            {
                item.modifiers.Clear();
                item.modifiers.Add(new Settings { ["type"]=kind,["axis"]=1,["amount"]=kind=="Twist"?25.0:.25,["count"]=2,["enabled"]=true });
                using var evaluated=ModelBlendShapeDeformation.Evaluate(item);
                Check(evaluated!=null&&evaluated.GetBlendShapeCount()==1&&evaluated.HasMeta("kiwi_material_repartitioned")&&
                    evaluated.GetMeta("kiwi_modifier_source_surfaces").AsInt32Array().All(slot=>slot==1),
                    $"Imported material splits retain blend shapes and logical slots through {kind} evaluation");
            }
            item.modifiers.Clear();
            item.mesh.materials=new[] {0,1};
            Check(!ModelBlendShapeDeformation.RemapAppliedMaterials(item,item.mesh,again),
                "Modifier application rejects unavailable repartitioned material slots");
        }
    }

    private void TestDocument(string path, KiwiModelMesh box)
    {
        using (var hierarchySession = new KiwiModelSession())
        {
            var tinyParent = new KiwiModelComponent { id = "tiny-parent", transform =
                new Transform3D(Basis.FromScale(Vector3.One * 1e-10f), Vector3.Zero) };
            var distantChild = new KiwiModelComponent { id = "distant-child", transform =
                new Transform3D(Basis.Identity, new Vector3(1e30f, 0, 0)) };
            hierarchySession.document.components.Add(tinyParent);
            hierarchySession.document.components.Add(distantChild);
            var ids = new Godot.Collections.Array<string> { distantChild.id };
            Check(!hierarchySession.can_reparent(ids, tinyParent.id),
                "Parenting rejects a local transform that would overflow");
            hierarchySession.reparent_components(ids, tinyParent.id);
            Check(distantChild.parent_id.Length == 0 && distantChild.transform.IsFinite(),
                "Rejected parenting leaves the hierarchy and transform unchanged");
        }
        using var session = new KiwiModelSession();
        string id = session.add("Box").id;
        session.mode = "Face";
        session.elements = new[] { 0 };
        Check(session.edit_mesh("Extrude", .4).Length == 0, "Session applies extrusion");
        session.undo();
        Check(session.primary()!.mesh!.faces.Count == 6 && session.elements.SequenceEqual(new[] { 0 }), "Undo restores geometry and selection");
        session.redo();
        Check(session.primary()!.mesh!.faces.Count == 10, "Redo restores extrusion");
        session.duplicate_selected();
        string newId = session.primary()!.id;
        Check(session.document.components.Count == 2 && newId != id, "Duplicate has independent geometry and a new stable identity");
        session.select(id, true);
        session.parent_selected();
        Check(session.document.component(newId)!.parent_id == session.primary()!.id, "Parenting links components");
        session.undo();
        Check(session.document.component(id)!.parent_id.Length == 0, "Hierarchy edit is undoable");
        Check(ResourceSaver.Save(session.document, path) == Error.Ok, "Native model saves");
        using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(loaded != null && loaded.components.Count == 2 && loaded.components[0].id == id && Valid(loaded.components[0].mesh!),
            "Native model preserves topology and component identity");
        if (loaded != null)
        {
            var instance = loaded.instantiate_model();
            Check(instance.GetChildCount() == 2, "Saved model instantiates as a conventional 3D hierarchy");
            instance.Free();
        }
        using(var surfaceItem=new KiwiModelComponent())using(var importedSurface=new ArrayMesh())using(var surfaceBinding=new KiwiRigBinding())
        {
            Check(!ModelWorkspaceOperations.FaceMaterialChangeNeedsRebuild(surfaceItem),"Native face material assignment remains editable");
            surfaceItem.geometry_source=importedSurface;
            Check(ModelWorkspaceOperations.FaceMaterialChangeNeedsRebuild(surfaceItem),"Imported source surfaces are protected from unsafe material remapping");
            surfaceItem.geometry_source=null;surfaceItem.binding=surfaceBinding;
            Check(ModelWorkspaceOperations.FaceMaterialChangeNeedsRebuild(surfaceItem),"Bound surfaces are protected from unsafe material remapping");
            surfaceItem.binding=null;surfaceItem.skin_mesh=importedSurface;
            Check(ModelWorkspaceOperations.FaceMaterialChangeNeedsRebuild(surfaceItem),"Imported skin surfaces are protected from unsafe material remapping");
        }
        using var sphere = new SphereMesh();
        Vector3[] original = sphere.GetFaces();
        using (var packedRig=new PackedScene())
        {
            var rigRoot=new Node3D { Name="Root" };
            var firstRig=new Skeleton3D { Name="FirstRig" };
            var secondRig=new Skeleton3D { Name="SecondRig" };
            rigRoot.AddChild(firstRig);rigRoot.AddChild(secondRig);
            firstRig.Owner=rigRoot;secondRig.Owner=rigRoot;
            firstRig.AddBone("Bone");secondRig.AddBone("Bone");
            var unweightedChild=new MeshInstance3D {Name="Unweighted",Mesh=new BoxMesh(),Skeleton=new NodePath(".."),Position=new Vector3(1,2,3)};
            firstRig.AddChild(unweightedChild);unweightedChild.Owner=rigRoot;
            using var fixtureBox=new BoxMesh();using var fixtureArrays=fixtureBox.SurfaceGetArrays(0);
            var staticMesh=new ArrayMesh();staticMesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,fixtureArrays);
            var staticChild=new MeshInstance3D {Name="UnweightedArray",Mesh=staticMesh,Skeleton=new NodePath("..")};
            firstRig.AddChild(staticChild);staticChild.Owner=rigRoot;


            Check(packedRig.Pack(rigRoot)==Error.Ok,"Rig import fixture packs");
            rigRoot.Free();
            using var importedRigs=KiwiModelImport.load_document(packedRig);
            using var reimportedRigs=KiwiModelImport.load_document(packedRig);
            var rigs=importedRigs.components.Where(item=>item.is_skeleton).ToArray();
            var reloaded=reimportedRigs.components.Where(item=>item.is_skeleton).ToArray();
            string sourceIdentity="anonymous-model:"+packedRig.GetInstanceId().ToString(System.Globalization.CultureInfo.InvariantCulture);
            string expectedRigId=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(sourceIdentity+"\n4:Root/8:FirstRig"))).ToLowerInvariant()[..32];
            Check(rigs.Length>0&&rigs[0].id==expectedRigId,"Model import retains the existing component identity format");
            Check(rigs.Length==2&&reloaded.Length==2&&
                rigs[0].bones[0]["id"].AsString()!=rigs[1].bones[0]["id"].AsString()&&
                rigs.Select(item=>item.bones[0]["id"].AsString()).SequenceEqual(
                    reloaded.Select(item=>item.bones[0]["id"].AsString())),
                "Imported rigs use distinct, reproducible bone identity scopes outside the scene tree");
            var looseChild=importedRigs.components.Single(item=>item.title=="Unweighted");
            Check(looseChild.parent_id==rigs[0].id&&looseChild.skeleton_id.Length==0&&looseChild.skin==null&&
                looseChild.transform.Origin.IsEqualApprox(new Vector3(1,2,3)),
                "Unweighted meshes under a skeleton retain their hierarchy without an accidental skin binding");
            var staticArrayChild=importedRigs.components.Single(item=>item.title=="UnweightedArray");
            Check(staticArrayChild.skeleton_id.Length==0&&staticArrayChild.skin==null,
                "Unweighted ArrayMesh children do not acquire a skin binding");
        }
        using var imported = KiwiModelImport.load_document(sphere);
        imported.components[0].mesh!.vertices[0] += Vector3.One;
        Check(sphere.GetFaces().SequenceEqual(original), "Mesh import leaves the original source intact");
        using var invalid = box.copy_mesh();
        var face = invalid.faces[0];
        face[0] = 999;
        invalid.faces[0] = face;
        Check(invalid.validate().Length > 0, "Invalid indices are handled without out-of-bounds access");
        var grown = KiwiModelSelection.expand(box, "Face", new[] { 0 }, "Grow selection");
        Check(grown.Length == 5, "Grow selection advances by one adjacent-face ring");
        Check(KiwiModelSelection.expand(box, "Face", grown, "Shrink selection").SequenceEqual(new[] { 0 }), "Shrink selection removes boundary faces");
        using (var sheet = new KiwiModelMesh { vertices = new Vector3[16] })
        {
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < 3; x++)
                {
                    int corner = y * 4 + x;
                    sheet.faces.Add(new[] { corner, corner + 1, corner + 5, corner + 4 });
                }
            Check(KiwiModelSelection.expand(sheet, "Face", Enumerable.Range(0, 9).ToArray(), "Shrink selection")
                .SequenceEqual(new[] { 4 }), "Shrinking a fully selected open sheet removes its outer face ring");
            Check(KiwiModelSelection.expand(sheet,"Vertex",Enumerable.Range(0,16).ToArray(),"Shrink selection")
                .SequenceEqual(new[] { 5,6,9,10 }),"Shrinking a fully selected open sheet removes boundary vertices");
            var sheetEdges=ModelGeometryOperations.Edges(sheet.faces.ToArray());
            int[] interiorEdges=Enumerable.Range(0,sheetEdges.Count).Where(index=>sheetEdges[index].Faces.Count==2).ToArray();
            Check(KiwiModelSelection.expand(sheet,"Edge",Enumerable.Range(0,sheetEdges.Count).ToArray(),"Shrink selection")
                .SequenceEqual(interiorEdges),"Shrinking a fully selected open sheet removes boundary edges");
        }
        Check(KiwiModelSelection.expand(box, "Vertex", new[] { 0 }, "Select connected").Length == 8, "Connected selection uses vertex adjacency");
        var normalIndex=new ModelNormalSelection();
        var referenceNormals=new System.Collections.Generic.List<Vector3>();
        for(int i=0;i<96;i++)
        {
            float angle=i*.6180339f,elevation=(i%31-15)/16f;
            var direction=new Vector3(Mathf.Cos(angle),elevation,Mathf.Sin(angle)).Normalized();
            referenceNormals.Add(direction);normalIndex.Add(direction);
        }
        bool normalMatches=true;
        for(int i=0;i<240;i++)
        {
            var candidate=new Vector3(Mathf.Cos(i*.71f),(i%41-20)/21f,Mathf.Sin(i*.71f)).Normalized();
            if(normalIndex.Matches(candidate)!=referenceNormals.Any(reference=>candidate.Dot(reference)>.98f)){normalMatches=false;break;}
        }
        Check(normalMatches,"Similar-normal indexing preserves exact angular selection across cell boundaries");
        using var groups = new KiwiModelSession();
        var first = groups.add("Box", new Settings(), Vector3.Right);
        using(var savedItems=new Godot.Collections.Array{first})
        {
            savedItems.Add(7);
            Check(ModelWorkspaceOperations.RestoredSelection(new Settings{["selected"]=Array.Empty<string>()},savedItems).Length==0,
                "Reopening a model preserves an empty selection");
            Check(ModelWorkspaceOperations.RestoredSelection(new Settings(),savedItems).SequenceEqual(new[]{first.id}),
                "A model with no saved selection chooses a default component");
            Check(ModelWorkspaceOperations.RestoredSelection(new Settings{["selected"]=new[]{"missing",first.id,first.id}},savedItems).SequenceEqual(new[]{first.id}),
                "Saved packed selections discard missing and duplicate components, including malformed entries");
        }
        groups.add("Box", new Settings(), Vector3.Left);
        groups.select(first.id, true);
        groups.group_selected();
        Check(groups.document.components.Count == 3 && groups.document.validate().Length == 0, "Grouping preserves a valid hierarchy");
        groups.duplicate_selected();
        Check(groups.document.components.Count == 6 && groups.document.validate().Length == 0, "Duplicating a group includes its descendants");
        groups.undo();
        groups.select(first.id, true);
        groups.join_selected();
        Check(groups.document.validate().Length == 0 && groups.primary()!.parent_id.Length == 0,
            "Joining parent and child preserves a valid hierarchy");
    }
}
