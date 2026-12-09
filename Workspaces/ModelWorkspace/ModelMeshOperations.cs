using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;

public partial class ModelMeshOperations : RefCounted
{
    internal sealed class Snapshot
    {
        public readonly Vector3[] Vertices;
        public readonly int[][] Faces;
        public readonly Vector2[][] Uv;
        public readonly byte[] UvPins;
        public readonly int[] UvSeams;
        public readonly int[] Materials;
        public readonly bool Smooth;
        public readonly int[] HardEdges;
        public readonly Vector3[][] CornerNormals;
        public readonly Color[][] CornerColors;
        public Snapshot(Resource mesh)
        {
            if (mesh is KiwiModelMesh native)
            {
                Vertices = (Vector3[])native.vertices.Clone();
                Faces = native.faces.ToArray();
                Uv = native.uv.ToArray();
                UvPins = (byte[])native.uv_pins.Clone();
                UvSeams = (int[])native.uv_seams.Clone();
                Materials = (int[])native.materials.Clone();
                Smooth = native.smooth;
                HardEdges = (int[])native.hard_edges.Clone();
                CornerNormals = native.corner_normals.Select(normals => (Vector3[])normals.Clone()).ToArray();
                CornerColors = native.corner_colors.Select(colors => (Color[])colors.Clone()).ToArray();
                return;
            }
            Vertices = mesh.Get("vertices").AsVector3Array();
            Faces = mesh.Get("faces").AsGodotArray().Select(value => value.AsInt32Array()).ToArray();
            Uv = mesh.Get("uv").AsGodotArray().Select(value => value.AsVector2Array()).ToArray();
            var pins = mesh.Get("uv_pins");
            UvPins = pins.VariantType == Variant.Type.PackedByteArray ? pins.AsByteArray() : Array.Empty<byte>();
            var seams = mesh.Get("uv_seams");
            UvSeams = seams.VariantType == Variant.Type.PackedInt32Array ? seams.AsInt32Array() : Array.Empty<int>();
            Materials = mesh.Get("materials").AsInt32Array();
            Smooth = mesh.Get("smooth").AsBool();
            var hard = mesh.Get("hard_edges");
            HardEdges = hard.VariantType == Variant.Type.PackedInt32Array ? hard.AsInt32Array() : Array.Empty<int>();
            bool hasCornerNormals=mesh.GetPropertyList().Any(item=>item["name"].AsString()=="corner_normals");
            var importedNormals = hasCornerNormals?mesh.Get("corner_normals"):default;
            CornerNormals = importedNormals.VariantType == Variant.Type.Array
                ? importedNormals.AsGodotArray().Select(value => value.AsVector3Array()).ToArray()
                : Array.Empty<Vector3[]>();
            bool hasCornerColors=mesh.GetPropertyList().Any(item=>item["name"].AsString()=="corner_colors");
            var importedColors=hasCornerColors?mesh.Get("corner_colors"):default;
            CornerColors=importedColors.VariantType==Variant.Type.Array
                ?importedColors.AsGodotArray().Select(value=>value.AsColorArray()).ToArray()
                :Array.Empty<Color[]>();
        }
        public Vector3 Normal(int face)
        {
            return PolygonNormal(Vertices, Faces[face]);
        }
        private readonly Dictionary<int,int[]> _triangles=new();
        public Vector3 Center(int face)
        {Vector3 result=Vector3.Zero;foreach(int index in Faces[face])result+=Vertices[index];return result/Math.Max(1,Faces[face].Length);}
        public Vector2 UvAt(int face,Vector3 point)
        {
            int[] indices=Triangles(face);Vector2 fallback=Vector2.Zero;float nearest=float.PositiveInfinity;
            for(int i=0;i<indices.Length;i+=3)
            {
                Vector3 a=Vertices[Faces[face][indices[i]]],u=Vertices[Faces[face][indices[i+1]]]-a,v=Vertices[Faces[face][indices[i+2]]]-a,p=point-a;
                if (!TryBarycentric(u, v, p, out float y, out float z)) continue;
                Vector2 candidate=Uv[face][indices[i]]*(1-y-z)+Uv[face][indices[i+1]]*y+Uv[face][indices[i+2]]*z;
                if(y>=-.0001f&&z>=-.0001f&&y+z<=1.0001f)return candidate;
                // Outside the polygon, use the nearest triangle for stable UV
                // extrapolation instead of whichever triangle happened to be last.
                float distance=TriangleDistanceSquared(point,a,a+u,a+v);
                if(distance<nearest){nearest=distance;fallback=candidate;}
            }
            return fallback;
        }
        public int[] Triangles(int face)
        {
            if(_triangles.TryGetValue(face,out var cached))return cached;
            // Triangles need no 2D polygon tessellation. Passing tiny valid
            // triangles through that routine can reject them on its fixed
            // tolerance, which also breaks their use as growth surfaces.
            if (Faces[face].Length == 3)
            {
                var normal = Normal(face);
                var triangle = normal.IsFinite() && !normal.IsZeroApprox() ? new[] { 0, 1, 2 } : Array.Empty<int>();
                _triangles[face] = triangle;
                return triangle;
            }
            int[] result = Triangulate(Faces[face].Select(index => Vertices[index]).ToArray());
            _triangles[face] = result;
            return result;
        }
    }
    private static Resource Empty()=>new KiwiModelMesh();
    public string edge_key(int a,int b)=>Math.Min(a,b)+":"+Math.Max(a,b);
    public Vector3 center(Vector3[] points)
    {Vector3 result=Vector3.Zero;foreach(Vector3 point in points)result+=point;return result/Math.Max(1,points.Length);}
    public Vector3 normal(Vector3[] points)
    {
        return PolygonNormal(points);
    }
    internal static Vector3 PolygonNormal(IReadOnlyList<Vector3> points, IReadOnlyList<int>? indices = null)
    {
        int count = indices?.Count ?? points.Count;
        if (count < 3) return Vector3.Zero;
        Vector3 At(int index) => points[indices == null ? index : indices[index]];
        Vector3 origin = At(0);
        double x = 0, y = 0, z = 0;
        for (int i = 1; i + 1 < count; i++)
        {
            Vector3 b = At(i), c = At(i + 1);
            double bx = (double)b.X - origin.X, by = (double)b.Y - origin.Y, bz = (double)b.Z - origin.Z;
            double cx = (double)c.X - origin.X, cy = (double)c.Y - origin.Y, cz = (double)c.Z - origin.Z;
            x -= by * cz - bz * cy;
            y -= bz * cx - bx * cz;
            z -= bx * cy - by * cx;
        }
        double magnitude = Math.Sqrt(x * x + y * y + z * z);
        return magnitude > 0 && double.IsFinite(magnitude)
            ? new Vector3((float)(x / magnitude), (float)(y / magnitude), (float)(z / magnitude))
            : Vector3.Zero;
    }
    public int[] triangles(Vector3[] points) => Triangulate(points);
    private static int[] Triangulate(Vector3[] points)
    {
        if (points.Length < 3 || Array.Exists(points, point => !point.IsFinite())) return Array.Empty<int>();
        Vector3 n = PolygonNormal(points);
        if (!n.IsFinite() || n.IsZeroApprox()) return Array.Empty<int>();
        if (points.Length == 3)
            return new[] { 0, 1, 2 };
        Vector3 u=n.Cross(Mathf.Abs(n.Y)<.9f?Vector3.Up:Vector3.Right).Normalized(),v=n.Cross(u),origin=points[0];
        var projected=points.Select(p=>new Vector2((p-origin).Dot(u),(p-origin).Dot(v))).ToArray();
        Vector2 min=projected.Aggregate((a,b)=>a.Min(b)),max=projected.Aggregate((a,b)=>a.Max(b));
        float extent=Math.Max(max.X-min.X,max.Y-min.Y);
        // Tessellation uses normalized coordinates below, so an absolute
        // world-space cutoff incorrectly rejects otherwise valid small faces.
        if(!float.IsFinite(extent)||extent<=0)return Array.Empty<int>();
        int[] result=Geometry2D.TriangulatePolygon(projected.Select(point=>(point-min)/extent).ToArray());
        for(int i=0;i<result.Length;i+=3)
        {
            Vector3 a=points[result[i]],b=points[result[i+1]],c=points[result[i+2]];
            double bx=(double)b.X-a.X,by=(double)b.Y-a.Y,bz=(double)b.Z-a.Z;
            double cx=(double)c.X-a.X,cy=(double)c.Y-a.Y,cz=(double)c.Z-a.Z;
            double orientation=(cy*bz-cz*by)*n.X+(cz*bx-cx*bz)*n.Y+(cx*by-cy*bx)*n.Z;
            if(orientation<0)(result[i+1],result[i+2])=(result[i+2],result[i+1]);
        }
        return result;
    }
    public Vector2 uv_at(Vector3[] points,Vector2[] uv,Vector3 point)
    {
        int[] indices=triangles(points);Vector2 fallback=Vector2.Zero;float nearest=float.PositiveInfinity;
        for(int i=0;i<indices.Length;i+=3)
        {
            Vector3 a=points[indices[i]],u=points[indices[i+1]]-a,v=points[indices[i+2]]-a,p=point-a;
            if (!TryBarycentric(u, v, p, out float y, out float z)) continue;
            Vector2 candidate=uv[indices[i]]*(1-y-z)+uv[indices[i+1]]*y+uv[indices[i+2]]*z;if(y>=-.0001f&&z>=-.0001f&&y+z<=1.0001f)return candidate;
            float distance=TriangleDistanceSquared(point,a,a+u,a+v);
            if(distance<nearest){nearest=distance;fallback=candidate;}
        }
        return fallback;
    }
    private static bool TryBarycentric(Vector3 u, Vector3 v, Vector3 p, out float y, out float z)
    {
        static double Dot(Vector3 a, Vector3 b) => (double)a.X * b.X + (double)a.Y * b.Y + (double)a.Z * b.Z;
        double uu = Dot(u, u), vv = Dot(v, v), uv = Dot(u, v);
        double product = uu * vv, denominator = product - uv * uv;
        y = z = 0;
        // Compare against the triangle's own scale rather than rejecting all
        // small triangles using an absolute world-space threshold.
        if (!double.IsFinite(denominator) || product <= 0 || denominator <= product * 1e-12) return false;
        double pu = Dot(p, u), pv = Dot(p, v);
        double first = (vv * pu - uv * pv) / denominator;
        double second = (uu * pv - uv * pu) / denominator;
        if (!double.IsFinite(first) || !double.IsFinite(second) ||
            Math.Abs(first) > float.MaxValue || Math.Abs(second) > float.MaxValue) return false;
        y = (float)first; z = (float)second;
        return true;
    }
    private static float TriangleDistanceSquared(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        // This helper is used after the planar projection has been found to
        // lie outside the triangle, so the nearest point is on its boundary.
        float EdgeDistance(Vector3 start, Vector3 end)
        {
            Vector3 edge = end - start;
            float length = edge.LengthSquared();
            float t = length > 0 ? Mathf.Clamp((point - start).Dot(edge) / length, 0, 1) : 0;
            return point.DistanceSquaredTo(start + edge * t);
        }
        return Math.Min(EdgeDistance(a, b), Math.Min(EdgeDistance(b, c), EdgeDistance(c, a)));
    }
    public Vector2[] face_uv(Vector3[] points)
    {int axis=(int)normal(points).Abs().MaxAxisIndex();return points.Select(p=>axis==0?new Vector2(p.Z,p.Y):axis==1?new Vector2(p.X,p.Z):new Vector2(p.X,p.Y)).ToArray();}
    public Godot.Collections.Array<Godot.Collections.Dictionary> edges(Resource source)
    {
        var faces=source.Get("faces").AsGodotArray();long signature=FaceSignature(faces);
        if(source.Get("_edge_signature").AsInt64()==signature)return source.Get("_edge_cache").AsGodotArray<Godot.Collections.Dictionary>();
        var data=faces.Select(value=>value.AsInt32Array()).ToArray();var result=new Godot.Collections.Array<Godot.Collections.Dictionary>();
        foreach(var edge in ModelGeometryOperations.Edges(data))result.Add(new Godot.Collections.Dictionary{["a"]=edge.A,["b"]=edge.B,["faces"]=edge.Faces.ToArray()});
        source.Set("_edge_signature",signature);source.Set("_edge_cache",result);return result;
    }
    private static long FaceSignature(Godot.Collections.Array faces)
    {
        // Include each face length so the same flattened index sequence with
        // different polygon boundaries cannot share the edge-adjacency cache.
        // A 64-bit content signature makes mutable packed-face edits far less
        // prone to reusing stale topology than Godot's 32-bit Variant hash.
        ulong hash=14695981039346656037UL;
        void Add(uint value){hash^=value;hash*=1099511628211UL;}
        Add((uint)faces.Count);
        foreach(Variant raw in faces)
        {
            int[] indices=raw.AsInt32Array();Add((uint)indices.Length);
            foreach(int index in indices)Add(unchecked((uint)index));
        }
        return unchecked((long)hash);
    }
    public string[] validate(Resource source,bool thorough)
    {
        var data=new Snapshot(source);var errors=new List<string>();if(data.Vertices.Any(point=>!point.IsFinite()))errors.Add("Non-finite vertex");
        if(data.Uv.Length!=data.Faces.Length||data.Materials.Length!=data.Faces.Length)errors.Add("Missing face surface data");
        if(data.CornerNormals.Length!=0&&data.CornerNormals.Length!=data.Faces.Length)errors.Add("Missing custom normal faces");
        if(data.CornerColors.Length!=0&&data.CornerColors.Length!=data.Faces.Length)errors.Add("Missing custom color faces");
        long cornerCount=0;
        foreach(int[] face in data.Faces)cornerCount+=face.LongLength;
        if(data.UvPins.Length!=0&&data.UvPins.LongLength!=cornerCount)errors.Add("Invalid flattened UV pin flags");
        for(int f=0;f<data.Faces.Length;f++)
        {
            int[] face=data.Faces[f];if(face.Length<3||face.Any(index=>index<0||index>=data.Vertices.Length)||face.Distinct().Count()!=face.Length){errors.Add("Invalid face "+f);continue;}
            if(f<data.Materials.Length&&data.Materials[f]<0)errors.Add("Invalid material slot on face "+f);
            if(thorough&&(data.Normal(f).LengthSquared()<.5f||data.Triangles(f).Length==0))errors.Add("Degenerate face "+f);
            if(f<data.Uv.Length&&(data.Uv[f].Length!=face.Length||data.Uv[f].Any(uv=>!uv.IsFinite())))errors.Add("Invalid UV corners");
            if(f<data.CornerNormals.Length&&(data.CornerNormals[f].Length!=face.Length||data.CornerNormals[f].Any(normal=>!normal.IsFinite())))errors.Add("Invalid custom normal corners");
            if(f<data.CornerColors.Length&&(data.CornerColors[f].Length!=face.Length||data.CornerColors[f].Any(color=>!float.IsFinite(color.R)||!float.IsFinite(color.G)||!float.IsFinite(color.B)||!float.IsFinite(color.A))))errors.Add("Invalid custom color corners");
        }
        HashSet<(int,int)>? availableTopologyEdges=null;
        HashSet<(int,int)> AvailableTopologyEdges()=>availableTopologyEdges??=ModelGeometryOperations.EdgeKeys(data.Faces);
        if (data.HardEdges.Length % 2 != 0) errors.Add("Invalid hard-edge pairs");
        if (data.HardEdges.Length > 0)
        {
            var available = AvailableTopologyEdges();
            var seen = new HashSet<(int, int)>();
            for (int i = 0; i + 1 < data.HardEdges.Length; i += 2)
            {
                int a = data.HardEdges[i], b = data.HardEdges[i + 1];
                var edge = (Math.Min(a, b), Math.Max(a, b));
                if (a < 0 || b < 0 || a >= data.Vertices.Length || b >= data.Vertices.Length || a == b ||
                    !available.Contains(edge) || !seen.Add(edge))
                { errors.Add("Invalid hard edge"); break; }
            }
        }
        if(data.UvSeams.Length%2!=0)errors.Add("Invalid UV seam pairs");
        if(data.UvSeams.Length>0)
        {
            var available=AvailableTopologyEdges();
            var seen=new HashSet<(int,int)>();
            for(int i=0;i+1<data.UvSeams.Length;i+=2)
            {
                int a=data.UvSeams[i],b=data.UvSeams[i+1];
                var edge=(Math.Min(a,b),Math.Max(a,b));
                if(a<0||b<0||a>=data.Vertices.Length||b>=data.Vertices.Length||a==b||
                    !available.Contains(edge)||!seen.Add(edge))
                {errors.Add("Invalid UV seam");break;}
            }
        }
        return errors.ToArray();
    }
    public Resource copy_mesh(Resource source)
    {
        var data=new Snapshot(source);var result=Empty();result.Set("vertices",(Vector3[])data.Vertices.Clone());result.Set("faces",new Godot.Collections.Array<int[]>(data.Faces.Select(face=>(int[])face.Clone())));result.Set("uv",new Godot.Collections.Array<Vector2[]>(data.Uv.Select(corners=>(Vector2[])corners.Clone())));result.Set("uv_pins",(byte[])data.UvPins.Clone());result.Set("uv_seams",(int[])data.UvSeams.Clone());result.Set("materials",(int[])data.Materials.Clone());result.Set("smooth",data.Smooth);result.Set("hard_edges",(int[])data.HardEdges.Clone());result.Set("corner_normals",new Godot.Collections.Array<Vector3[]>(data.CornerNormals.Select(normals=>(Vector3[])normals.Clone())));result.Set("corner_colors",new Godot.Collections.Array<Color[]>(data.CornerColors.Select(colors=>(Color[])colors.Clone())));return result;
    }
    public Aabb bounds(Resource source)
    {var points=source.Get("vertices").AsVector3Array();Aabb result=points.Length>0?new Aabb(points[0],Vector3.Zero):new Aabb();foreach(Vector3 point in points) result=result.Expand(point);return result;}
    private static Vector3[] SplitCornerNormals(Snapshot data, Vector3[] faceNormals, int[] offsets)
    {
        int count = offsets[^1];
        var parent = Enumerable.Range(0, count).ToArray();
        int Root(int index) { while (parent[index] != index) { parent[index] = parent[parent[index]]; index = parent[index]; } return index; }
        void Join(int a, int b) { a = Root(a); b = Root(b); if (a != b) parent[b] = a; }
        var hard = new HashSet<(int, int)>();
        for (int i = 0; i + 1 < data.HardEdges.Length; i += 2)
            hard.Add((Math.Min(data.HardEdges[i], data.HardEdges[i + 1]), Math.Max(data.HardEdges[i], data.HardEdges[i + 1])));
        var edges = ModelGeometryOperations.Edges(data.Faces);
        foreach (var edge in edges)
        {
            if (edge.Faces.Count != 2 || hard.Contains((edge.A, edge.B))) continue;
            int first = edge.Faces[0], second = edge.Faces[1];
            for (int endpoint = 0; endpoint < 2; endpoint++)
            {
                int vertex = endpoint == 0 ? edge.A : edge.B;
                int a = Array.IndexOf(data.Faces[first], vertex), b = Array.IndexOf(data.Faces[second], vertex);
                if (a >= 0 && b >= 0) Join(offsets[first] + a, offsets[second] + b);
            }
        }
        var sums = new Vector3[count];
        for (int face = 0; face < data.Faces.Length; face++)
        {
            int[] vertices = data.Faces[face];
            for (int corner = 0; corner < vertices.Length; corner++)
            {
                Vector3 point = data.Vertices[vertices[corner]];
                Vector3 previous = data.Vertices[vertices[(corner + vertices.Length - 1) % vertices.Length]] - point;
                Vector3 next = data.Vertices[vertices[(corner + 1) % vertices.Length]] - point;
                Vector3 cross = previous.Cross(next);
                float angle = Mathf.Atan2(cross.Length(), previous.Dot(next));
                if (cross.Dot(faceNormals[face]) < 0) angle = Mathf.Tau - angle;
                if (float.IsFinite(angle)) sums[Root(offsets[face] + corner)] += faceNormals[face] * angle;
            }
        }
        var result = new Vector3[count];
        for (int index = 0; index < count; index++) result[index] = sums[Root(index)].Normalized();
        // A crease can end at an interior vertex. The remaining smooth edges
        // still connect both sides of that fan, so split the adjacent corners
        // explicitly to keep the marked edge visibly sharp at its endpoints.
        foreach (var edge in edges)
        {
            if (edge.Faces.Count != 2 || !hard.Contains((edge.A, edge.B))) continue;
            int first = edge.Faces[0], second = edge.Faces[1];
            for (int endpoint = 0; endpoint < 2; endpoint++)
            {
                int vertex = endpoint == 0 ? edge.A : edge.B;
                int a = Array.IndexOf(data.Faces[first], vertex), b = Array.IndexOf(data.Faces[second], vertex);
                if (a < 0 || b < 0) continue;
                int firstCorner = offsets[first] + a, secondCorner = offsets[second] + b;
                if (Root(firstCorner) != Root(secondCorner)) continue;
                result[firstCorner] = faceNormals[first];
                result[secondCorner] = faceNormals[second];
            }
        }
        return result;
    }
    public ArrayMesh render_mesh(Resource source,Godot.Collections.Array<Material> surfaceMaterials)
    {
        var data=new Snapshot(source);var result=new ArrayMesh();if(data.Faces.Length==0)return result;var normals=new Vector3[data.Vertices.Length];var faceNormals=new Vector3[data.Faces.Length];
        for(int f=0;f<data.Faces.Length;f++)
        {
            faceNormals[f]=data.Normal(f);
            if (!data.Smooth || data.HardEdges.Length > 0) continue;
            int[] face = data.Faces[f];
            for (int corner = 0; corner < face.Length; corner++)
            {
                Vector3 center = data.Vertices[face[corner]];
                Vector3 previous = data.Vertices[face[(corner + face.Length - 1) % face.Length]] - center;
                Vector3 next = data.Vertices[face[(corner + 1) % face.Length]] - center;
                Vector3 cross = previous.Cross(next);
                float angle = Mathf.Atan2(cross.Length(), previous.Dot(next));
                if (cross.Dot(faceNormals[f]) < 0) angle = Mathf.Tau - angle;
                if (float.IsFinite(angle)) normals[face[corner]] += faceNormals[f] * angle;
            }
        }
        if(data.Smooth)for(int i=0;i<normals.Length;i++)normals[i]=normals[i].Normalized();
        var offsets=new int[data.Faces.Length+1];for(int f=0;f<data.Faces.Length;f++)offsets[f+1]=offsets[f]+data.Faces[f].Length;
        Vector3[]? splitNormals=data.Smooth&&data.HardEdges.Length>0?SplitCornerNormals(data,faceNormals,offsets):null;
        bool hasCornerColors=data.CornerColors.Where((colors,face)=>face<data.Faces.Length&&colors.Length==data.Faces[face].Length).Any();
        var groups=new Dictionary<int,List<int>>();
        for(int f=0;f<data.Faces.Length;f++){int material=f<data.Materials.Length?data.Materials[f]:0;if(!groups.TryGetValue(material,out var group)){group=new();groups[material]=group;}group.Add(f);}
        foreach(var group in groups)
        {
            using var builder=new SurfaceTool();builder.Begin(Mesh.PrimitiveType.Triangles);int count=0;
            foreach(int f in group.Value)foreach(int corner in data.Triangles(f))
            {
                int index=data.Faces[f][corner];
                Vector3 imported=f<data.CornerNormals.Length&&corner<data.CornerNormals[f].Length?data.CornerNormals[f][corner]:Vector3.Zero;
                Vector3 normal=imported.IsFinite()&&!imported.IsZeroApprox()?imported.Normalized():
                    data.Smooth?(splitNormals?[offsets[f]+corner]??normals[index]):faceNormals[f];
                builder.SetNormal(normal);builder.SetUV(f<data.Uv.Length?data.Uv[f][corner]:Vector2.Zero);
                if(hasCornerColors)builder.SetColor(f<data.CornerColors.Length&&corner<data.CornerColors[f].Length?data.CornerColors[f][corner]:Colors.White);
                builder.AddVertex(data.Vertices[index]);count++;
            }
            if(count==0) continue;builder.GenerateTangents();builder.Commit(result);
            int renderedSurface=result.GetSurfaceCount()-1;
            Material? sourceMaterial=group.Key>=0&&group.Key<surfaceMaterials.Count?surfaceMaterials[group.Key]:null;
            if(hasCornerColors&&sourceMaterial is BaseMaterial3D baseMaterial)
            {
                var colorMaterial=baseMaterial.Duplicate() as BaseMaterial3D;
                if(colorMaterial!=null){colorMaterial.VertexColorUseAsAlbedo=true;result.SurfaceSetMaterial(renderedSurface,colorMaterial);}
                else result.SurfaceSetMaterial(renderedSurface,sourceMaterial);
            }
            else if(hasCornerColors&&sourceMaterial==null)
                result.SurfaceSetMaterial(renderedSurface,new StandardMaterial3D{VertexColorUseAsAlbedo=true});
            else if(sourceMaterial!=null)result.SurfaceSetMaterial(renderedSurface,sourceMaterial);
        }
        return result;
    }
    public Resource from_mesh(Mesh? source) => ImportMesh(source, false);
    internal Resource from_legacy_mesh(Mesh? source) => ImportMesh(source, true);
    private Resource ImportMesh(Mesh? source, bool legacyGrid)
    {
        var result=Empty();if(source==null)return result;var vertices=new List<Vector3>();var faces=new Godot.Collections.Array<int[]>();var uv=new Godot.Collections.Array<Vector2[]>();var materials=new List<int>();var lookup=new Dictionary<Vector3,int>();
        var legacyLookup = legacyGrid ? new Dictionary<Vector3I,int>() : null;
        var importedNormals = new List<Vector3[]>();var importedColors=new List<Color[]>();bool hasImportedColors=false;
        for(int surface=0;surface<source.GetSurfaceCount();surface++)
        {
            if(source is ArrayMesh array&&array.SurfaceGetPrimitiveType(surface)!=Mesh.PrimitiveType.Triangles)continue;var arrays=source.SurfaceGetArrays(surface);if(arrays.Count==0)continue;
            Vector3[] points=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();int[] ids=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil?Array.Empty<int>():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();Vector2[] coords=arrays[(int)Mesh.ArrayType.TexUV].VariantType==Variant.Type.Nil?Array.Empty<Vector2>():arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();int count=ids.Length>0?ids.Length:points.Length;
            Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.PackedVector3Array
                ? arrays[(int)Mesh.ArrayType.Normal].AsVector3Array() : Array.Empty<Vector3>();
            Color[] colors=arrays[(int)Mesh.ArrayType.Color].VariantType==Variant.Type.PackedColorArray
                ?arrays[(int)Mesh.ArrayType.Color].AsColorArray():Array.Empty<Color>();
            hasImportedColors|=colors.Length>0;
            for(int i=0;i<count-2;i+=3)
            {
                int ia=ids.Length>0?ids[i]:i,ib=ids.Length>0?ids[i+1]:i+1,ic=ids.Length>0?ids[i+2]:i+2;
                if((uint)ia>=(uint)points.Length||(uint)ib>=(uint)points.Length||(uint)ic>=(uint)points.Length||
                    !points[ia].IsFinite()||!points[ib].IsFinite()||!points[ic].IsFinite())continue;
                var face=new int[3];var corners=new Vector2[3];var faceNormals=new Vector3[3];var faceColors=new Color[3];
                for(int j=0;j<3;j++)
                {
                    int index=ids.Length>0?ids[i+j]:i+j;Vector3 p=points[index];
                    // Exact coincident positions remain shared, but nearby
                    // vertices are not collapsed by a fixed world-unit grid.
                    int vertex;
                    if (legacyLookup != null)
                    {
                        var key=new Vector3I((int)Math.Round((double)p.X*100000,MidpointRounding.AwayFromZero),(int)Math.Round((double)p.Y*100000,MidpointRounding.AwayFromZero),(int)Math.Round((double)p.Z*100000,MidpointRounding.AwayFromZero));
                        if(!legacyLookup.TryGetValue(key,out vertex)){vertex=vertices.Count;legacyLookup[key]=vertex;vertices.Add(p);}
                    }
                    else if(!lookup.TryGetValue(p,out vertex)){vertex=vertices.Count;lookup[p]=vertex;vertices.Add(p);}
                    face[j]=vertex;corners[j]=index<coords.Length?coords[index]:Vector2.Zero;
                    faceNormals[j]=index<normals.Length&&normals[index].IsFinite()?normals[index]:Vector3.Zero;
                    Color sourceColor=index<colors.Length?colors[index]:Colors.White;
                    faceColors[j]=float.IsFinite(sourceColor.R)&&float.IsFinite(sourceColor.G)&&float.IsFinite(sourceColor.B)&&float.IsFinite(sourceColor.A)?sourceColor:Colors.White;
                }
                if(face[0]!=face[1]&&face[1]!=face[2]&&face[0]!=face[2]){faces.Add(face);uv.Add(corners);materials.Add(surface);importedNormals.Add(faceNormals);importedColors.Add(faceColors);}
            }
        }
        result.Set("vertices",vertices.ToArray());result.Set("faces",faces);result.Set("uv",uv);result.Set("materials",materials.ToArray());
        if(importedNormals.Any(face=>face.Any(normal=>normal.IsFinite()&&!normal.IsZeroApprox())))
            result.Set("corner_normals",new Godot.Collections.Array<Vector3[]>(importedNormals));
        if(hasImportedColors)result.Set("corner_colors",new Godot.Collections.Array<Color[]>(importedColors));
        if (importedNormals.Any(face => face.Any(normal => normal.IsFinite() && !normal.IsZeroApprox())))
        {
            var data = faces.ToArray();
            var hard = new List<int>();
            foreach (var edge in ModelGeometryOperations.Edges(data))
            {
                if (edge.Faces.Count != 2) continue;
                int a = edge.Faces[0], b = edge.Faces[1];
                bool discontinuous = false;
                foreach (int vertex in new[] { edge.A, edge.B })
                {
                    var first = importedNormals[a][Array.IndexOf(data[a], vertex)];
                    var second = importedNormals[b][Array.IndexOf(data[b], vertex)];
                    if (first.IsFinite() && second.IsFinite() && !first.IsZeroApprox() && !second.IsZeroApprox() &&
                        first.Normalized().Dot(second.Normalized()) < .9999f) { discontinuous = true; break; }
                }
                if (discontinuous) { hard.Add(edge.A); hard.Add(edge.B); }
            }
            result.Set("smooth", true);
            result.Set("hard_edges", hard.ToArray());
        }
        return result;
    }
    public void append_mesh(Resource target,Resource other,Transform3D transform,int materialOffset)
    {
        var targetData=new Snapshot(target);var source=new Snapshot(other);int offset=targetData.Vertices.Length;
        var points=new Vector3[offset+source.Vertices.Length];Array.Copy(targetData.Vertices,points,offset);
        for(int i=0;i<source.Vertices.Length;i++)points[offset+i]=transform*source.Vertices[i];target.Set("vertices",points);
        var faces=target.Get("faces").AsGodotArray();var uv=target.Get("uv").AsGodotArray();var materials=target.Get("materials").AsInt32Array().ToList();bool reverse=transform.Basis.Determinant()<0;
        bool preserveNormals=targetData.CornerNormals.Length>0||source.CornerNormals.Length>0;
        var combinedNormals=new Godot.Collections.Array<Vector3[]>();
        if(preserveNormals)
            for(int f=0;f<targetData.Faces.Length;f++)
                combinedNormals.Add(f<targetData.CornerNormals.Length&&targetData.CornerNormals[f].Length==targetData.Faces[f].Length
                    ?(Vector3[])targetData.CornerNormals[f].Clone():new Vector3[targetData.Faces[f].Length]);
        bool preserveColors=targetData.CornerColors.Length>0||source.CornerColors.Length>0;
        var combinedColors=new Godot.Collections.Array<Color[]>();
        if(preserveColors)
            for(int f=0;f<targetData.Faces.Length;f++)
                combinedColors.Add(f<targetData.CornerColors.Length&&targetData.CornerColors[f].Length==targetData.Faces[f].Length
                    ?(Color[])targetData.CornerColors[f].Clone():Enumerable.Repeat(Colors.White,targetData.Faces[f].Length).ToArray());
        bool invertible=Math.Abs(transform.Basis.Determinant())>1e-10f;
        var normalBasis=invertible?transform.Basis.Inverse().Transposed():Basis.Identity;
        for(int f=0;f<source.Faces.Length;f++)
        {
            int[] face=source.Faces[f].Select(index=>index+offset).ToArray();
            Vector2[] corners=f<source.Uv.Length?(Vector2[])source.Uv[f].Clone():new Vector2[face.Length];
            Vector3[] cornerNormals=f<source.CornerNormals.Length&&source.CornerNormals[f].Length==face.Length
                ?(Vector3[])source.CornerNormals[f].Clone():new Vector3[face.Length];
            Color[] cornerColors=f<source.CornerColors.Length&&source.CornerColors[f].Length==face.Length
                ?(Color[])source.CornerColors[f].Clone():Enumerable.Repeat(Colors.White,face.Length).ToArray();
            if(reverse){Array.Reverse(face);Array.Reverse(corners);Array.Reverse(cornerNormals);Array.Reverse(cornerColors);}
            if(preserveNormals)
            {
                for(int corner=0;corner<cornerNormals.Length;corner++)
                {
                    Vector3 normal=invertible?normalBasis*cornerNormals[corner]:Vector3.Zero;
                    cornerNormals[corner]=normal.IsFinite()&&!normal.IsZeroApprox()?normal.Normalized():Vector3.Zero;
                }
                combinedNormals.Add(cornerNormals);
            }
            if(preserveColors)combinedColors.Add(cornerColors);
            faces.Add(face);uv.Add(corners);materials.Add((f<source.Materials.Length?source.Materials[f]:0)+materialOffset);
        }
        target.Set("materials",materials.ToArray());
        var pins = new List<byte>(targetData.Faces.Sum(face => face.Length) + source.Faces.Sum(face => face.Length));
        AppendPins(targetData.Faces, targetData.UvPins, pins, false);
        AppendPins(source.Faces, source.UvPins, pins, reverse);
        target.Set("uv_pins", pins.Any(value => value != 0) ? pins.ToArray() : Array.Empty<byte>());
        var seams = new HashSet<(int A, int B)>();
        AddSeams(targetData.UvSeams, 0);
        AddSeams(source.UvSeams, offset);
        target.Set("uv_seams", seams.OrderBy(edge => edge.A).ThenBy(edge => edge.B)
            .SelectMany(edge => new[] { edge.A, edge.B }).ToArray());
        if(preserveNormals)target.Set("corner_normals",combinedNormals);
        if(preserveColors)target.Set("corner_colors",combinedColors);
        if (target is KiwiModelMesh native && source.HardEdges.Length > 0)
            native.hard_edges = native.hard_edges.Concat(source.HardEdges.Select(index => index + offset)).ToArray();

        static void AppendPins(int[][] faces, byte[] sourcePins, List<byte> destination, bool reverseCorners)
        {
            int pinOffset = 0;
            foreach (int[] face in faces)
            {
                for (int corner = 0; corner < face.Length; corner++)
                {
                    int sourceCorner = pinOffset + (reverseCorners ? face.Length - 1 - corner : corner);
                    destination.Add((uint)sourceCorner < (uint)sourcePins.Length ? sourcePins[sourceCorner] : (byte)0);
                }
                pinOffset += face.Length;
            }
        }

        void AddSeams(int[] sourceSeams, int vertexOffset)
        {
            for (int index = 0; index + 1 < sourceSeams.Length; index += 2)
            {
                int a = sourceSeams[index] + vertexOffset, b = sourceSeams[index + 1] + vertexOffset;
                if (a != b && (uint)a < (uint)points.Length && (uint)b < (uint)points.Length)
                    seams.Add((Math.Min(a, b), Math.Max(a, b)));
            }
        }
    }
}
