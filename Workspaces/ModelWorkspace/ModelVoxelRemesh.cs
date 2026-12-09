using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray = Godot.Collections.Array;

/// <summary>Bounded voxel surface extraction into editable native triangle topology.</summary>
internal sealed class ModelVoxelRemesh
{
    private const int MaximumCells = 1_000_000;
    private const long MaximumTriangleCellTests = 18_000_000;
    private const int MaximumSourceTriangles = 500_000;
    private const int MaximumOutputTriangles = 250_000;
    private static readonly int[][] Tetrahedra =
    {
        new[] { 0, 5, 1, 6 }, new[] { 0, 1, 2, 6 }, new[] { 0, 2, 3, 6 },
        new[] { 0, 3, 7, 6 }, new[] { 0, 7, 4, 6 }, new[] { 0, 4, 5, 6 }
    };
    private static readonly Vector3I[] Corners =
    {
        new(0,0,0), new(1,0,0), new(1,1,0), new(0,1,0),
        new(0,0,1), new(1,0,1), new(1,1,1), new(0,1,1)
    };

    internal sealed record Result(Resource Mesh, string Error);
    private readonly record struct Triangle(
        Vector3 A, Vector3 B, Vector3 C, int Face,
        int CornerA, int CornerB, int CornerC);
    private static double DotDouble(Vector3 a,Vector3 b)=>(double)a.X*b.X+(double)a.Y*b.Y+(double)a.Z*b.Z;
    private static double DistanceSquared(Vector3 a,Vector3 b)
    { double x=(double)a.X-b.X,y=(double)a.Y-b.Y,z=(double)a.Z-b.Z;return x*x+y*y+z*z; }

    public Result Build(Resource source, int resolution)
    {
        if (resolution is < 16 or > 96) return new(null!, "Voxel resolution must be between 16 and 96.");
        if (source is not KiwiModelMesh nativeSource)
            return new(null!, "Voxel Remesh requires an editable native mesh. Convert or make the source editable first.");
        long triangleEstimate=0;
        foreach(int[] face in nativeSource.faces)
        {
            triangleEstimate+=Math.Max(0,face.Length-2);
            if(triangleEstimate>MaximumSourceTriangles)
                return new(null!, $"The source exceeds the {MaximumSourceTriangles:N0}-triangle remesh input limit. Simplify it first.");
        }
        var data = new ModelMeshOperations.Snapshot(source);
        bool hasSourceColors=data.CornerColors.Any(colors=>colors.Length>0);
        var colorSampler=hasSourceColors?new ModelGeometryOperations.Topology(data):null;
        bool hasSourceCornerNormals=data.CornerNormals.Any(normals=>normals.Any(normal=>normal.IsFinite()&&!normal.IsZeroApprox()));
        if (data.Vertices.Length < 3 || data.Faces.Length == 0)
            return new(null!, "The source mesh has no usable surface to remesh.");
        // Triangulation and UV lookup index the source arrays directly.
        // Validate before either operation so malformed native resources fail
        // with an actionable error rather than throwing during remeshing.
        string[] sourceErrors=nativeSource.validate(false);
        if(sourceErrors.Length>0)return new(null!,"Voxel Remesh needs a valid source mesh: "+sourceErrors[0]);
        var edges = ModelGeometryOperations.Edges(data.Faces);
        if (edges.Count == 0 || edges.Any(edge => edge.Faces.Count > 2 || edge.Faces.Count == 0))
            return new(null!, "Voxel Remesh needs a manifold surface. Repair edges shared by more than two faces first.");
        var triangles = new List<Triangle>();
        for (int face = 0; face < data.Faces.Length; face++)
        {
            if (data.Faces[face].Length < 3) continue;
            int[] local = data.Triangles(face);
            for (int offset = 0; offset + 2 < local.Length; offset += 3)
            {
                int a = data.Faces[face][local[offset]], b = data.Faces[face][local[offset + 1]], c = data.Faces[face][local[offset + 2]];
                if ((uint)a >= (uint)data.Vertices.Length || (uint)b >= (uint)data.Vertices.Length || (uint)c >= (uint)data.Vertices.Length) continue;
                var triangle = new Triangle(data.Vertices[a], data.Vertices[b], data.Vertices[c], face,
                    local[offset], local[offset + 1], local[offset + 2]);
                if (HasUsableArea(triangle.A, triangle.B, triangle.C))
                {
                    if (triangles.Count >= MaximumSourceTriangles)
                        return new(null!, $"The source exceeds the {MaximumSourceTriangles:N0}-triangle remesh input limit. Simplify it first.");
                    triangles.Add(triangle);
                }
            }
        }
        if (triangles.Count == 0) return new(null!, "The source mesh has no usable triangles.");
        bool closedSource=edges.All(edge=>edge.Faces.Count==2);
        var bounds = nativeSource.bounds();
        float longest = Math.Max(bounds.Size.X, Math.Max(bounds.Size.Y, bounds.Size.Z));
        if (!float.IsFinite(longest) || longest <= 0) return new(null!, "The source mesh has invalid or zero-size bounds.");
        float cell = longest / resolution;
        // Keep a half-cell of additional clearance on both outer
        // boundaries. Surface triangles then lie away from exact grid
        // boundaries, reducing floating-point cracks in the flood fill.
        Vector3 origin = bounds.Position - Vector3.One * (cell * 1.5f);
        if(!bounds.Position.IsFinite()||!bounds.Size.IsFinite()||!origin.IsFinite()||!float.IsFinite(cell)||cell<=0)
            return new(null!,"The source mesh bounds cannot be represented by the voxel grid.");
        // At very large coordinate offsets a voxel step can round away
        // entirely in float space. Reject before allocating the grid.
        for(int axis=0;axis<3;axis++)
        {
            float start=origin[axis],end=bounds.End[axis];
            if(start+cell==start||end+cell==end)
                return new(null!,"Voxel resolution is smaller than the mesh coordinate precision. Center the mesh or lower the resolution.");
        }
        int nx = Mathf.CeilToInt(bounds.Size.X / cell) + 3;
        int ny = Mathf.CeilToInt(bounds.Size.Y / cell) + 3;
        int nz = Mathf.CeilToInt(bounds.Size.Z / cell) + 3;
        long cellCount = (long)nx * ny * nz;
        if (nx < 3 || ny < 3 || nz < 3 || cellCount > MaximumCells)
            return new(null!, $"This mesh needs {cellCount:N0} voxels; the interactive limit is {MaximumCells:N0}.");

        int count = (int)cellCount;
        var shellTriangle = Enumerable.Repeat(-1, count).ToArray();
        long triangleCellTests = 0;
        for (int triangleIndex = 0; triangleIndex < triangles.Count; triangleIndex++)
        {
            var triangle = triangles[triangleIndex];
            Vector3 minimum = triangle.A.Min(triangle.B).Min(triangle.C);
            Vector3 maximum = triangle.A.Max(triangle.B).Max(triangle.C);
            int x0 = Math.Clamp(Mathf.FloorToInt((minimum.X - origin.X) / cell), 0, nx - 1);
            int y0 = Math.Clamp(Mathf.FloorToInt((minimum.Y - origin.Y) / cell), 0, ny - 1);
            int z0 = Math.Clamp(Mathf.FloorToInt((minimum.Z - origin.Z) / cell), 0, nz - 1);
            int x1 = Math.Clamp(Mathf.FloorToInt((maximum.X - origin.X) / cell), 0, nx - 1);
            int y1 = Math.Clamp(Mathf.FloorToInt((maximum.Y - origin.Y) / cell), 0, ny - 1);
            int z1 = Math.Clamp(Mathf.FloorToInt((maximum.Z - origin.Z) / cell), 0, nz - 1);
            long candidates = (long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1);
            triangleCellTests += candidates;
            if (triangleCellTests > MaximumTriangleCellTests)
                return new(null!, "This mesh is too dense for interactive voxel remeshing at the chosen resolution. Reduce resolution or simplify the source first.");
            for (int z = z0; z <= z1; z++)
            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                Vector3 center = origin + new Vector3(x + .5f, y + .5f, z + .5f) * cell;
                if (!IntersectsBox(triangle, center, cell * .5f)) continue;
                int index = Index(x, y, z, nx, ny);
                int previous=shellTriangle[index];
                if(previous<0 || DistanceSquared(center,ClosestPoint(center,triangle.A,triangle.B,triangle.C)) <
                    DistanceSquared(center,ClosestPoint(center,triangles[previous].A,triangles[previous].B,triangles[previous].C)))
                {
                    shellTriangle[index] = triangleIndex;
                }
            }
        }

        var exterior = new byte[count];
        var queue = new Queue<int>(Math.Min(count, 65536));
        void Seed(int x, int y, int z)
        {
            int index = Index(x, y, z, nx, ny);
            if (shellTriangle[index] >= 0 || exterior[index] != 0) return;
            exterior[index] = 1;
            queue.Enqueue(index);
        }
        for (int z = 0; z < nz; z++) for (int y = 0; y < ny; y++) { Seed(0, y, z); Seed(nx - 1, y, z); }
        for (int z = 0; z < nz; z++) for (int x = 0; x < nx; x++) { Seed(x, 0, z); Seed(x, ny - 1, z); }
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++) { Seed(x, y, 0); Seed(x, y, nz - 1); }
        while (queue.Count > 0)
        {
            int index = queue.Dequeue();
            int x = index % nx, y = index / nx % ny, z = index / (nx * ny);
            if (x > 0) Seed(x - 1, y, z); if (x + 1 < nx) Seed(x + 1, y, z);
            if (y > 0) Seed(x, y - 1, z); if (y + 1 < ny) Seed(x, y + 1, z);
            if (z > 0) Seed(x, y, z - 1); if (z + 1 < nz) Seed(x, y, z + 1);
        }

        bool Occupied(int index) => shellTriangle[index] >= 0 || exterior[index] == 0;
        var vertices = new List<Vector3>();
        var vertexSourceTriangles=new List<int>();
        var faces = new GArray();
        var uvs = new GArray();
        var materials = new List<int>();
        var triangleSourceFaces=new List<int>();
        var edgeVertices = new Dictionary<(int A, int B), int>();
        bool outputLimitExceeded = false;
        int GridVertex(int a, int b)
        {
            var key = a < b ? (a, b) : (b, a);
            if (edgeVertices.TryGetValue(key, out int found)) return found;
            int ax = a % nx, ay = a / nx % ny, az = a / (nx * ny);
            int bx = b % nx, by = b / nx % ny, bz = b / (nx * ny);
            Vector3 p = origin + new Vector3((ax + bx + 1) * .5f, (ay + by + 1) * .5f, (az + bz + 1) * .5f) * cell;
            int sourceTriangle=shellTriangle[a]>=0?shellTriangle[a]:shellTriangle[b];
            if(shellTriangle[a]>=0&&shellTriangle[b]>=0&&shellTriangle[a]!=shellTriangle[b])
            {
                var first=triangles[shellTriangle[a]];var second=triangles[shellTriangle[b]];
                double firstDistance=DistanceSquared(p,ClosestPoint(p,first.A,first.B,first.C));
                double secondDistance=DistanceSquared(p,ClosestPoint(p,second.A,second.B,second.C));
                sourceTriangle=firstDistance<=secondDistance?shellTriangle[a]:shellTriangle[b];
            }
            if(sourceTriangle<0)
            {
                int cx=(ax+bx)/2,cy=(ay+by)/2,cz=(az+bz)/2;double nearest=double.PositiveInfinity;
                for(int z=-2;z<=2;z++)for(int y=-2;y<=2;y++)for(int x=-2;x<=2;x++)
                {
                    int sx=cx+x,sy=cy+y,sz=cz+z;
                    if((uint)sx>=(uint)nx||(uint)sy>=(uint)ny||(uint)sz>=(uint)nz)continue;
                    int candidate=shellTriangle[Index(sx,sy,sz,nx,ny)];if((uint)candidate>=(uint)triangles.Count)continue;
                    var nearby=triangles[candidate];double distance=DistanceSquared(p,ClosestPoint(p,nearby.A,nearby.B,nearby.C));
                    if(distance<nearest){nearest=distance;sourceTriangle=candidate;}
                }
            }
            int result = vertices.Count; vertices.Add(p);vertexSourceTriangles.Add(sourceTriangle);edgeVertices[key] = result; return result;
        }
        void Emit(int a, int b, int c, Vector3 outward)
        {
            if (a == b || b == c || c == a) return;
            Vector3 pa = vertices[a], pb = vertices[b], pc = vertices[c];
            Vector3 normal = (pb - pa).Cross(pc - pa);
            if (!normal.IsFinite() || !HasUsableArea(pa, pb, pc)) return;
            if (faces.Count >= MaximumOutputTriangles) { outputLimitExceeded = true; return; }
            if (DotDouble(normal,outward) < 0) (b, c) = (c, b);
            Vector3 center=(pa+pb+pc)/3;double closest=double.PositiveInfinity;int face=0;
            void Consider(int vertex)
            {
                int source=vertexSourceTriangles[vertex];if((uint)source>=(uint)triangles.Count)return;
                var candidate=triangles[source];double distance=DistanceSquared(center,ClosestPoint(center,candidate.A,candidate.B,candidate.C));
                if(distance<closest){closest=distance;face=candidate.Face;}
            }
            Consider(a);Consider(b);Consider(c);
            faces.Add(new[] { a, b, c });
            uvs.Add(new[] { data.UvAt(face, vertices[a]), data.UvAt(face, vertices[b]), data.UvAt(face, vertices[c]) });
            materials.Add(face < data.Materials.Length ? Math.Max(-1, data.Materials[face]) : -1);
            triangleSourceFaces.Add(face);
        }
        void EmitTetra(int n0, int n1, int n2, int n3)
        {
            int i0 = -1, i1 = -1, i2 = -1, i3 = -1, insideCount = 0;
            int o0 = -1, o1 = -1, o2 = -1, o3 = -1, outsideCount = 0;
            AddClassified(Occupied(n0), n0, ref insideCount, ref i0, ref i1, ref i2, ref i3, ref outsideCount, ref o0, ref o1, ref o2, ref o3);
            AddClassified(Occupied(n1), n1, ref insideCount, ref i0, ref i1, ref i2, ref i3, ref outsideCount, ref o0, ref o1, ref o2, ref o3);
            AddClassified(Occupied(n2), n2, ref insideCount, ref i0, ref i1, ref i2, ref i3, ref outsideCount, ref o0, ref o1, ref o2, ref o3);
            AddClassified(Occupied(n3), n3, ref insideCount, ref i0, ref i1, ref i2, ref i3, ref outsideCount, ref o0, ref o1, ref o2, ref o3);
            if (insideCount == 0 || outsideCount == 0) return;
            Vector3 insideCenter = Vector3.Zero, outsideCenter = Vector3.Zero;
            if (insideCount > 0) insideCenter += GridPosition(i0, nx, ny, origin, cell);
            if (insideCount > 1) insideCenter += GridPosition(i1, nx, ny, origin, cell);
            if (insideCount > 2) insideCenter += GridPosition(i2, nx, ny, origin, cell);
            if (insideCount > 3) insideCenter += GridPosition(i3, nx, ny, origin, cell);
            if (outsideCount > 0) outsideCenter += GridPosition(o0, nx, ny, origin, cell);
            if (outsideCount > 1) outsideCenter += GridPosition(o1, nx, ny, origin, cell);
            if (outsideCount > 2) outsideCenter += GridPosition(o2, nx, ny, origin, cell);
            if (outsideCount > 3) outsideCenter += GridPosition(o3, nx, ny, origin, cell);
            Vector3 outward = outsideCenter / outsideCount - insideCenter / insideCount;
            if (insideCount == 1)
                Emit(GridVertex(i0, o0), GridVertex(i0, o1), GridVertex(i0, o2), outward);
            else if (outsideCount == 1)
                Emit(GridVertex(i0, o0), GridVertex(i1, o0), GridVertex(i2, o0), outward);
            else
            {
                int a = GridVertex(i0, o0), b = GridVertex(i0, o1);
                int c = GridVertex(i1, o0), d = GridVertex(i1, o1);
                Emit(a, b, c, outward); Emit(b, d, c, outward);
            }
        }

        int[] cube = new int[8];
        for (int z = 0; z + 1 < nz; z++)
        for (int y = 0; y + 1 < ny; y++)
        for (int x = 0; x + 1 < nx; x++)
        {
            for (int corner = 0; corner < 8; corner++)
            {
                var offset = Corners[corner]; cube[corner] = Index(x + offset.X, y + offset.Y, z + offset.Z, nx, ny);
            }
            foreach (int[] tetra in Tetrahedra)
            {
                EmitTetra(cube[tetra[0]], cube[tetra[1]], cube[tetra[2]], cube[tetra[3]]);
                if (outputLimitExceeded) return new(null!, $"The remesh would exceed {MaximumOutputTriangles:N0} output triangles at this resolution. Choose a lower resolution.");
            }
        }
        if (faces.Count < 4 || vertices.Count < 4) return new(null!, "Voxel remesh produced no usable shell. Increase resolution or repair the source surface.");
        var outputFaces = faces.Select(value => value.AsInt32Array()).ToArray();
        var outputEdges = ModelGeometryOperations.Edges(outputFaces);
        bool UsesForward(int faceIndex, int a, int b)
        {
            int[] face = outputFaces[faceIndex];
            for (int corner = 0; corner < face.Length; corner++)
                if (face[corner] == a && face[(corner + 1) % face.Length] == b) return true;
            return false;
        }
        foreach (var edge in outputEdges)
        {
            if (edge.Faces.Count != 2)
                return new(null!, "Voxel remesh could not form a closed manifold shell. Increase resolution or repair the source surface.");
            int first = edge.Faces[0], second = edge.Faces[1];
            if (UsesForward(first, edge.A, edge.B) == UsesForward(second, edge.A, edge.B))
                return new(null!, "Voxel remesh produced inconsistent shell winding. Repair the source normals and try again.");
        }
        if(closedSource)
        {
            var projectedVertices=vertices.ToArray();
            for(int index=0;index<vertices.Count;index++)
            {
                int sourceTriangle=vertexSourceTriangles[index];if((uint)sourceTriangle>=(uint)triangles.Count)continue;
                var triangle=triangles[sourceTriangle];Vector3 point=projectedVertices[index];Vector3 closest=ClosestPoint(point,triangle.A,triangle.B,triangle.C);double best=DistanceSquared(point,closest);
                // Keep the reconstructed topology, but place its samples back
                // on the local source triangle instead of leaving voxel-cell drift.
                if(best<=(double)cell*cell*3)projectedVertices[index]=closest;
            }
            // Reduce only the vertices around unsafe triangles first. This
            // avoids one sharp corner suppressing projection everywhere else.
            var reduce=new bool[vertices.Count];
            for(int pass=0;pass<6;pass++)
            {
                Array.Clear(reduce,0,reduce.Length);bool unsafeFace=false;
                foreach(int[] face in outputFaces)
                {
                    Vector3 a=projectedVertices[face[0]],b=projectedVertices[face[1]],c=projectedVertices[face[2]];
                    Vector3 originalNormal=(vertices[face[1]]-vertices[face[0]]).Cross(vertices[face[2]]-vertices[face[0]]);
                    Vector3 normal=(b-a).Cross(c-a);
                    if(normal.IsFinite()&&HasUsableArea(a,b,c)&&DotDouble(normal,originalNormal)>0)continue;
                    unsafeFace=true;reduce[face[0]]=reduce[face[1]]=reduce[face[2]]=true;
                }
                if(!unsafeFace)break;
                for(int i=0;i<reduce.Length;i++)if(reduce[i])projectedVertices[i]=vertices[i].Lerp(projectedVertices[i],.5f);
            }
            bool ProjectionKeepsShell(float amount)
            {
                foreach(int[] face in outputFaces)
                {
                    Vector3 a=vertices[face[0]].Lerp(projectedVertices[face[0]],amount),b=vertices[face[1]].Lerp(projectedVertices[face[1]],amount),c=vertices[face[2]].Lerp(projectedVertices[face[2]],amount);
                    Vector3 originalNormal=(vertices[face[1]]-vertices[face[0]]).Cross(vertices[face[2]]-vertices[face[0]]);
                    Vector3 projectedNormal=(b-a).Cross(c-a);
                    if(!projectedNormal.IsFinite()||!HasUsableArea(a,b,c)||DotDouble(projectedNormal,originalNormal)<=0)return false;
                }
                return true;
            }
            float projectionAmount=1;
            if(!ProjectionKeepsShell(1))
            {
                float low=0,high=1;
                for(int attempt=0;attempt<8;attempt++)
                {
                    float middle=(low+high)*.5f;
                    if(ProjectionKeepsShell(middle))low=middle;else high=middle;
                }
                projectionAmount=low;
            }
            if(projectionAmount>0)
            {
                for(int index=0;index<vertices.Count;index++)vertices[index]=vertices[index].Lerp(projectedVertices[index],projectionAmount);
                for(int face=0;face<faces.Count;face++)
                {
                    int sourceFace=triangleSourceFaces[face];var corners=faces[face].AsInt32Array();
                    uvs[face]=new[]{ProjectedUv(corners[0],sourceFace),ProjectedUv(corners[1],sourceFace),ProjectedUv(corners[2],sourceFace)};
                }
            }

            Vector2 ProjectedUv(int vertex,int sourceFace)
            {
                // A polygon may have non-affine UVs across its triangulation.
                // Use its actual containing triangle for each corner instead
                // of extrapolating one arbitrary triangle across the polygon.
                return data.UvAt(sourceFace,vertices[vertex]);
            }
        }
        Vector3 SampleNormal(Triangle triangle, Vector3 point)
        {
            // The voxel vertex can be assigned to the closest source triangle
            // by its cell neighborhood while still projecting outside that
            // triangle. Interpolating with unconstrained barycentrics there
            // extrapolates authored corner normals and can produce a nearly
            // zero or inverted normal at remesh borders. Sample at the actual
            // closest point so the weights remain inside the source triangle.
            Vector3 samplePoint = ClosestPoint(point, triangle.A, triangle.B, triangle.C);
            Vector3 ab = triangle.B - triangle.A, ac = triangle.C - triangle.A, ap = samplePoint - triangle.A;
            static double Dot(Vector3 a, Vector3 b) => (double)a.X*b.X + (double)a.Y*b.Y + (double)a.Z*b.Z;
            double d00 = Dot(ab,ab), d01 = Dot(ab,ac), d11 = Dot(ac,ac);
            double d20 = Dot(ap,ab), d21 = Dot(ap,ac);
            double denominator = d00 * d11 - d01 * d01;
            double v = 1.0 / 3.0, w = 1.0 / 3.0;
            if (double.IsFinite(denominator) && denominator > d00*d11*1e-12)
            {
                v = (d11 * d20 - d01 * d21) / denominator;
                w = (d00 * d21 - d01 * d20) / denominator;
                if (!double.IsFinite(v) || !double.IsFinite(w)) { v = 1.0 / 3.0; w = 1.0 / 3.0; }
            }
            double u = 1 - v - w;
            Vector3 geometric = ab.Cross(ac).Normalized();
            Vector3 normalA=Vector3.Zero,normalB=Vector3.Zero,normalC=Vector3.Zero;
            if((uint)triangle.Face<(uint)data.CornerNormals.Length&&
                data.CornerNormals[triangle.Face].Length==data.Faces[triangle.Face].Length)
            {
                var source=data.CornerNormals[triangle.Face];
                if((uint)triangle.CornerA<(uint)source.Length)normalA=source[triangle.CornerA];
                if((uint)triangle.CornerB<(uint)source.Length)normalB=source[triangle.CornerB];
                if((uint)triangle.CornerC<(uint)source.Length)normalC=source[triangle.CornerC];
            }
            Vector3 normal = normalA * (float)u + normalB * (float)v + normalC * (float)w;
            if (!normal.IsFinite() || normal.IsZeroApprox()) normal = geometric;
            if (normal.IsFinite() && !normal.IsZeroApprox())
            {
                if (!geometric.IsZeroApprox() && normal.Dot(geometric) < 0) normal = -normal;
                return normal.Normalized();
            }
            return Vector3.Zero;
        }
        var remeshedNormals = new Godot.Collections.Array<Vector3[]>();
        if (hasSourceCornerNormals)
        {
            for (int faceIndex = 0; faceIndex < outputFaces.Length; faceIndex++)
            {
                int[] corners = outputFaces[faceIndex];
                Vector3 faceNormal = (vertices[corners[1]] - vertices[corners[0]])
                    .Cross(vertices[corners[2]] - vertices[corners[0]]).Normalized();
                var cornerNormals = new Vector3[corners.Length];
                for (int corner = 0; corner < corners.Length; corner++)
                {
                    int sourceTriangle = vertexSourceTriangles[corners[corner]];
                    if ((uint)sourceTriangle >= (uint)triangles.Count) { cornerNormals[corner] = faceNormal; continue; }
                    Vector3 normal = SampleNormal(triangles[sourceTriangle], vertices[corners[corner]]);
                    if (!normal.IsFinite() || normal.IsZeroApprox()) normal = faceNormal;
                    else if (!faceNormal.IsZeroApprox() && normal.Dot(faceNormal) < 0) normal = -normal;
                    cornerNormals[corner] = normal.IsFinite() && !normal.IsZeroApprox() ? normal.Normalized() : Vector3.Up;
                }
                remeshedNormals.Add(cornerNormals);
            }
        }
        var result = new KiwiModelMesh
        {
            vertices = vertices.ToArray(),
            faces = new Godot.Collections.Array<int[]>(outputFaces),
            uv = new Godot.Collections.Array<Vector2[]>(uvs.Select(value => value.AsVector2Array())),
            materials = materials.ToArray(),
            smooth = true,
            hard_edges = Array.Empty<int>(),
            uv_pins = Array.Empty<byte>(),
            uv_seams = Array.Empty<int>(),
            corner_normals = remeshedNormals
        };
        if(colorSampler!=null)
        {
            var remeshedColors=new Godot.Collections.Array<Color[]>();
            for(int face=0;face<outputFaces.Length;face++)
            {
                int sourceFace=triangleSourceFaces[face];
                remeshedColors.Add(outputFaces[face].Select(vertex=>colorSampler.SampleSourceColor(sourceFace,vertices[vertex])).ToArray());
            }
            result.corner_colors=remeshedColors;
        }
        var errors = result.validate(false);
        if (errors.Length > 0) return new(null!, "Voxel remesh result is invalid: " + errors[0]);
        return new(result, "");
    }

    private static int Index(int x, int y, int z, int width, int height) => (z * height + y) * width + x;
    private static void AddClassified(bool inside, int node,
        ref int insideCount, ref int i0, ref int i1, ref int i2, ref int i3,
        ref int outsideCount, ref int o0, ref int o1, ref int o2, ref int o3)
    {
        if (inside)
        {
            if (insideCount == 0) i0 = node; else if (insideCount == 1) i1 = node;
            else if (insideCount == 2) i2 = node; else i3 = node;
            insideCount++;
        }
        else
        {
            if (outsideCount == 0) o0 = node; else if (outsideCount == 1) o1 = node;
            else if (outsideCount == 2) o2 = node; else o3 = node;
            outsideCount++;
        }
    }
    private static Vector3 GridPosition(int index, int width, int height, Vector3 origin, float cell) =>
        origin + new Vector3(index % width + .5f, index / width % height + .5f, index / (width * height) + .5f) * cell;

    private static Vector3 ClosestPoint(Vector3 point,Vector3 a,Vector3 b,Vector3 c)
    {
        static double Dot(Vector3 x,Vector3 y)=>(double)x.X*y.X+(double)x.Y*y.Y+(double)x.Z*y.Z;
        Vector3 ab=b-a,ac=c-a,ap=point-a;double d1=Dot(ab,ap),d2=Dot(ac,ap);
        if(d1<=0&&d2<=0)return a;
        Vector3 bp=point-b;double d3=Dot(ab,bp),d4=Dot(ac,bp);
        if(d3>=0&&d4<=d3)return b;
        double vc=d1*d4-d3*d2;
        if(vc<=0&&d1>=0&&d3<=0)return a+ab*(float)(d1/(d1-d3));
        Vector3 cp=point-c;double d5=Dot(ab,cp),d6=Dot(ac,cp);
        if(d6>=0&&d5<=d6)return c;
        double vb=d5*d2-d1*d6;
        if(vb<=0&&d2>=0&&d6<=0)return a+ac*(float)(d2/(d2-d6));
        double va=d3*d6-d5*d4;
        if(va<=0&&(d4-d3)>=0&&(d5-d6)>=0)return b+(c-b)*(float)((d4-d3)/((d4-d3)+(d5-d6)));
        double sum=va+vb+vc;
        if(!double.IsFinite(sum)||sum==0)
        {
            Vector3 EdgePoint(Vector3 start,Vector3 end)
            {
                Vector3 edge=end-start;double length=Dot(edge,edge);
                float amount=length>0?(float)Math.Clamp(Dot(point-start,edge)/length,0,1):0;
                return start+edge*amount;
            }
            Vector3 onAb=EdgePoint(a,b),onBc=EdgePoint(b,c),onCa=EdgePoint(c,a);
            double distanceAb=Dot(point-onAb,point-onAb),distanceBc=Dot(point-onBc,point-onBc),distanceCa=Dot(point-onCa,point-onCa);
            return distanceAb<=distanceBc&&distanceAb<=distanceCa?onAb:distanceBc<=distanceCa?onBc:onCa;
        }
        float v=(float)(vb/sum),w=(float)(vc/sum);
        return a+ab*v+ac*w;
    }

    private static bool HasUsableArea(Vector3 a,Vector3 b,Vector3 c)
    {
        Vector3 ab=b-a,bc=c-b,ca=a-c;
        static double LengthSquared(Vector3 v)=>(double)v.X*v.X+(double)v.Y*v.Y+(double)v.Z*v.Z;
        double x=(double)ab.Y*ca.Z-(double)ab.Z*ca.Y;
        double y=(double)ab.Z*ca.X-(double)ab.X*ca.Z;
        double z=(double)ab.X*ca.Y-(double)ab.Y*ca.X;
        double edgeScale=Math.Max(LengthSquared(ab),Math.Max(LengthSquared(bc),LengthSquared(ca)));
        double areaSquared=x*x+y*y+z*z;
        return double.IsFinite(edgeScale)&&double.IsFinite(areaSquared)&&edgeScale>0&&areaSquared>edgeScale*edgeScale*1e-12;
    }

    private static bool IntersectsBox(Triangle triangle, Vector3 center, float half)
    {
        // Separating axes operate in voxel units: a micron-sized model
        // should classify exactly the same way as a meter-sized one.
        if(!float.IsFinite(half)||half<=0)return false;
        Vector3 a = (triangle.A-center)/half, b = (triangle.B-center)/half, c = (triangle.C-center)/half;
        half=1.00001f;
        if (Math.Min(a.X, Math.Min(b.X, c.X)) > half || Math.Max(a.X, Math.Max(b.X, c.X)) < -half ||
            Math.Min(a.Y, Math.Min(b.Y, c.Y)) > half || Math.Max(a.Y, Math.Max(b.Y, c.Y)) < -half ||
            Math.Min(a.Z, Math.Min(b.Z, c.Z)) > half || Math.Max(a.Z, Math.Max(b.Z, c.Z)) < -half) return false;
        Vector3 e0 = b - a, e1 = c - b, e2 = a - c;
        if (!AxisOverlap(e0.Cross(Vector3.Right), a, b, c, half) || !AxisOverlap(e0.Cross(Vector3.Up), a, b, c, half) || !AxisOverlap(e0.Cross(Vector3.Back), a, b, c, half) ||
            !AxisOverlap(e1.Cross(Vector3.Right), a, b, c, half) || !AxisOverlap(e1.Cross(Vector3.Up), a, b, c, half) || !AxisOverlap(e1.Cross(Vector3.Back), a, b, c, half) ||
            !AxisOverlap(e2.Cross(Vector3.Right), a, b, c, half) || !AxisOverlap(e2.Cross(Vector3.Up), a, b, c, half) || !AxisOverlap(e2.Cross(Vector3.Back), a, b, c, half)) return false;
        return AxisOverlap(e0.Cross(e1), a, b, c, half);
    }
    private static bool AxisOverlap(Vector3 axis, Vector3 a, Vector3 b, Vector3 c, float half)
    {
        // The separating-axis test is homogeneous: a small nonzero axis is
        // just as meaningful as a large one. A fixed threshold incorrectly
        // turns off triangle-plane tests for small models.
        if (axis == Vector3.Zero) return true;
        static double Dot(Vector3 x,Vector3 y)=>(double)x.X*y.X+(double)x.Y*y.Y+(double)x.Z*y.Z;
        double pa = Dot(a,axis), pb = Dot(b,axis), pc = Dot(c,axis);
        double radius = (double)half * (Math.Abs((double)axis.X) + Math.Abs((double)axis.Y) + Math.Abs((double)axis.Z));
        return Math.Min(pa, Math.Min(pb, pc)) <= radius && Math.Max(pa, Math.Max(pb, pc)) >= -radius;
    }
}
