using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ModelGeometryOperations
{
    internal KiwiModelMesh? ConsistentWinding(Resource mesh)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        // A repeated vertex makes an edge's direction ambiguous and can make
        // the adjacency graph join a face to itself. Reject malformed input
        // before attempting to infer or change the winding.
        if (source.Faces.Any(face => face.Length < 3 || face.Distinct().Count() != face.Length ||
                face.Any(index => index < 0 || index >= source.Vertices.Length)) ||
            source.Vertices.Any(vertex => !vertex.IsFinite()) ||
            source.Uv.Length != source.Faces.Length || source.Uv.Where((uv, index) => uv.Length != source.Faces[index].Length).Any()) return null;
        var edges = Edges(source.Faces);
        if (edges.Any(edge => edge.Faces.Count > 2)) return null;
        var adjacent = Enumerable.Range(0, source.Faces.Length).Select(_ => new List<(int Face, bool Flip)>()).ToArray();
        var boundary = new bool[source.Faces.Length];
        foreach (var edge in edges)
        {
            if (edge.Faces.Count != 2)
            {
                foreach (int face in edge.Faces) boundary[face] = true;
                continue;
            }
            bool Forward(int face)
            {
                int[] polygon = source.Faces[face];
                int at = Array.IndexOf(polygon, edge.A);
                return at >= 0 && polygon[(at + 1) % polygon.Length] == edge.B;
            }
            int first = edge.Faces[0], second = edge.Faces[1];
            bool flip = Forward(first) == Forward(second);
            adjacent[first].Add((second, flip)); adjacent[second].Add((first, flip));
        }
        var signs = Enumerable.Repeat(-1, source.Faces.Length).ToArray();
        for (int start = 0; start < signs.Length; start++)
        {
            if (signs[start] >= 0) continue;
            var pending = new Queue<int>(); signs[start] = 0; pending.Enqueue(start);
            var component = new List<int>();
            while (pending.Count > 0)
            {
                int face = pending.Dequeue();
                component.Add(face);
                foreach (var (other, flip) in adjacent[face])
                {
                    int expected = signs[face] ^ (flip ? 1 : 0);
                    if (signs[other] < 0) { signs[other] = expected; pending.Enqueue(other); }
                    else if (signs[other] != expected) return null;
                }
            }
            if (component.Any(face => boundary[face]) || source.Faces[start].Length == 0) continue;
            Vector3 origin = source.Vertices[source.Faces[start][0]];
            double volume = 0;
            double minX = 0, minY = 0, minZ = 0, maxX = 0, maxY = 0, maxZ = 0;
            void Include(double x, double y, double z)
            {
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
            }
            foreach (int face in component)
            {
                int[] polygon = source.Faces[face];
                if (polygon.Length < 3) continue;
                // A signed fan also handles concave planar polygons without
                // allocating a triangulation for every face.
                Vector3 a = source.Vertices[polygon[0]];
                double ax = (double)a.X - origin.X, ay = (double)a.Y - origin.Y, az = (double)a.Z - origin.Z;
                Include(ax, ay, az);
                for (int i = 1; i + 1 < polygon.Length; i++)
                {
                    Vector3 b = source.Vertices[polygon[i]];
                    Vector3 c = source.Vertices[polygon[i + 1]];
                    double bx = (double)b.X - origin.X, by = (double)b.Y - origin.Y, bz = (double)b.Z - origin.Z;
                    double cx = (double)c.X - origin.X, cy = (double)c.Y - origin.Y, cz = (double)c.Z - origin.Z;
                    Include(bx, by, bz);
                    Include(cx, cy, cz);
                    // Accumulate the triple product in double precision. Godot
                    // vectors use floats, and a float cross product can overflow
                    // on otherwise finite, large meshes before it reaches volume.
                    double contribution = ax * (by * cz - bz * cy)
                        + ay * (bz * cx - bx * cz)
                        + az * (bx * cy - by * cx);
                    volume += signs[face] == 0 ? contribution : -contribution;
                }
            }
            // Godot's front faces use clockwise winding, giving outward closed
            // surfaces a negative conventional signed volume.
            // A fixed world-space epsilon rejects valid small closed meshes.
            // Compare against the component's own scale instead.
            double tolerance = (maxX - minX) * (maxY - minY) * (maxZ - minZ) * 1e-12;
            if (double.IsFinite(volume) && double.IsFinite(tolerance) && volume > tolerance)
                foreach (int face in component) signs[face] ^= 1;
        }
        using var operations = new ModelMeshOperations();
        var result = (KiwiModelMesh)operations.copy_mesh(mesh);
        var pinOffsets = new int[result.faces.Count];
        for (int face = 1; face < pinOffsets.Length; face++)
            pinOffsets[face] = pinOffsets[face - 1] + result.faces[face - 1].Length;
        byte[] pins = (byte[])result.uv_pins.Clone();
        for (int face = 0; face < signs.Length; face++)
        {
            if (signs[face] == 0) continue;
            int[] indices = (int[])result.faces[face].Clone(); Vector2[] uv = (Vector2[])result.uv[face].Clone();
            Array.Reverse(indices); Array.Reverse(uv);
            result.faces[face] = indices; result.uv[face] = uv;
            if (pinOffsets[face] >= 0 && indices.Length <= pins.Length - pinOffsets[face])
                Array.Reverse(pins, pinOffsets[face], indices.Length);
            if(face<result.corner_normals.Count)
            {
                Vector3[] normals=(Vector3[])result.corner_normals[face].Clone();Array.Reverse(normals);
                for(int corner=0;corner<normals.Length;corner++)normals[corner]=-normals[corner];
                result.corner_normals[face]=normals;
            }
            if(face<result.corner_colors.Count)
            {Color[] colors=(Color[])result.corner_colors[face].Clone();Array.Reverse(colors);result.corner_colors[face]=colors;}
        }
        result.uv_pins = pins;
        return result;
    }

    private readonly record struct QuadCandidate(int First, int Second, int[] Corners, Vector2[] Coordinates, float Cost);

    // Greedy quality ordering alone can strand two triangles on opposite
    // sides of an attractive pair. Improve cardinality with short alternating
    // paths, retaining all original material, seam, normal and shape filters.
    // The graph has at most three incident candidates per triangular face.
    private static Dictionary<int, QuadCandidate> MatchQuadCandidates(int faceCount, List<QuadCandidate> candidates,
        out HashSet<int> used)
    {
        var ordered = candidates.OrderBy(c => c.Cost).ThenBy(c => c.First).ThenBy(c => c.Second).ToArray();
        var match = new int[faceCount];
        Array.Fill(match, -1);
        var offsets = new int[faceCount + 1];
        for (int i = 0; i < ordered.Length; i++)
        {
            var edge = ordered[i];
            offsets[edge.First + 1]++;
            offsets[edge.Second + 1]++;
            if (match[edge.First] < 0 && match[edge.Second] < 0)
                match[edge.First] = match[edge.Second] = i;
        }
        for (int i = 1; i < offsets.Length; i++) offsets[i] += offsets[i - 1];
        // Compact adjacency arrays avoid allocating one List for every face.
        var write = (int[])offsets.Clone();
        var incident = new int[ordered.Length * 2];
        for (int i = 0; i < ordered.Length; i++)
        {
            var edge = ordered[i];
            incident[write[edge.First]++] = i;
            incident[write[edge.Second]++] = i;
        }
        const int maxDepth = 5;
        var pathVertices = new int[maxDepth * 2 + 1];
        var pathEdges = new int[maxDepth];
        long budget = Math.Min(2_000_000L, Math.Max(512L, ordered.LongLength * 48));

        bool Search(int face, int depth, int limit, ref int remaining)
        {
            for (int slot = offsets[face]; slot < offsets[face + 1] && remaining > 0; slot++)
            {
                remaining--;
                int index = incident[slot];
                if (match[face] == index) continue;
                var edge = ordered[index];
                int other = edge.First == face ? edge.Second : edge.First;
                int pathLength = depth * 2 + 1;
                if (Array.IndexOf(pathVertices, other, 0, pathLength) >= 0) continue;
                pathEdges[depth] = index;
                if (match[other] < 0)
                {
                    // Every prior matched edge along this simple path is
                    // replaced by two adjacent unmatched edges. No face can
                    // occur twice and the number of pairs increases by one.
                    for (int p = 0; p <= depth; p++)
                    {
                        int chosenIndex = pathEdges[p];
                        var chosenEdge = ordered[chosenIndex];
                        match[chosenEdge.First] = match[chosenEdge.Second] = chosenIndex;
                    }
                    return true;
                }
                if (depth + 1 >= limit) continue;
                var paired = ordered[match[other]];
                int mate = paired.First == other ? paired.Second : paired.First;
                if (Array.IndexOf(pathVertices, mate, 0, pathLength) >= 0) continue;
                pathVertices[pathLength] = other;
                pathVertices[pathLength + 1] = mate;
                if (Search(mate, depth + 1, limit, ref remaining)) return true;
            }
            return false;
        }

        // Repair the common three-edge trap first, then allow longer paths
        // within a fixed per-root and global search budget. General odd-cycle
        // matching remains approximate; this never sacrifices a valid pair.
        foreach (int limit in new[] { 2, maxDepth })
            for (int face = 0; face < faceCount && budget > 0; face++)
            {
                if (match[face] >= 0 || offsets[face] == offsets[face + 1]) continue;
                pathVertices[0] = face;
                int allowance = (int)Math.Min(128, budget), remaining = allowance;
                Search(face, 0, limit, ref remaining);
                budget -= allowance - remaining;
            }

        var chosen = new Dictionary<int, QuadCandidate>();
        used = new HashSet<int>();
        for (int i = 0; i < ordered.Length; i++)
        {
            var edge = ordered[i];
            if (match[edge.First] != i || match[edge.Second] != i) continue;
            chosen.Add(edge.First, edge);
            used.Add(edge.First);
            used.Add(edge.Second);
        }
        return chosen;
    }

    internal (Resource Mesh, int[] Selection)? JoinTrianglePairs(Resource mesh, int[]? selected, double maximumNormalAngleDegrees = 0)
    {
        double maximumAngle = double.IsFinite(maximumNormalAngleDegrees)
            ? Math.Clamp(maximumNormalAngleDegrees, 0, 60) : 0;
        float minimumAlignment = Mathf.Cos((float)(maximumAngle * Mathf.Pi / 180));
        var source = new ModelMeshOperations.Snapshot(mesh);
        var eligible = selected == null ? null : selected.ToHashSet();
        var candidates = new List<QuadCandidate>();
        var hard = new HashSet<(int, int)>();
        for (int i = 0; i + 1 < source.HardEdges.Length; i += 2)
            hard.Add(EdgeKey(source.HardEdges[i], source.HardEdges[i + 1]));
        var uvSeams = new HashSet<(int, int)>();
        for (int i = 0; i + 1 < source.UvSeams.Length; i += 2)
            uvSeams.Add(EdgeKey(source.UvSeams[i], source.UvSeams[i + 1]));
        bool SameCorner(int first, int a, int second, int b)
        {
            Vector3 n1 = first < source.CornerNormals.Length && a < source.CornerNormals[first].Length ? source.CornerNormals[first][a] : Vector3.Zero;
            Vector3 n2 = second < source.CornerNormals.Length && b < source.CornerNormals[second].Length ? source.CornerNormals[second][b] : Vector3.Zero;
            bool normal1 = n1.IsFinite() && !n1.IsZeroApprox(), normal2 = n2.IsFinite() && !n2.IsZeroApprox();
            if (normal1 != normal2 || normal1 && n1.Normalized().DistanceSquaredTo(n2.Normalized()) > 1e-10f) return false;
            Color c1 = first < source.CornerColors.Length && a < source.CornerColors[first].Length ? source.CornerColors[first][a] : Colors.White;
            Color c2 = second < source.CornerColors.Length && b < source.CornerColors[second].Length ? source.CornerColors[second][b] : Colors.White;
            return Math.Abs(c1.R-c2.R) <= 1e-6f && Math.Abs(c1.G-c2.G) <= 1e-6f &&
                   Math.Abs(c1.B-c2.B) <= 1e-6f && Math.Abs(c1.A-c2.A) <= 1e-6f;
        }
        var normals = new Dictionary<int, Vector3>();
        Vector3 NormalAt(int face)
        {
            if (!normals.TryGetValue(face, out var normal)) normals[face] = normal = source.Normal(face);
            return normal;
        }

        foreach (var edge in Edges(source.Faces))
        {
            if (edge.Faces.Count != 2 || hard.Contains((edge.A, edge.B)) || uvSeams.Contains((edge.A, edge.B))) continue;
            int first = edge.Faces[0], second = edge.Faces[1];
            int[] triangle = source.Faces[first], neighbor = source.Faces[second];
            if (triangle.Length != 3 || neighbor.Length != 3 || source.Materials[first] != source.Materials[second]
                || eligible != null && (!eligible.Contains(first) || !eligible.Contains(second))) continue;
            Vector3 normal = NormalAt(first);
            float alignment = normal.Dot(NormalAt(second));
            if (alignment < minimumAlignment) continue;

            var (a, b, _, cornerA) = DirectedEdge(source.Faces, edge);
            int cornerB = (cornerA + 1) % 3, cornerC = (cornerA + 2) % 3;
            int neighborA = Array.IndexOf(neighbor, a), neighborB = Array.IndexOf(neighbor, b);
            if (neighborA != (neighborB + 1) % 3) continue;
            if (!SameCorner(first, cornerA, second, neighborA) || !SameCorner(first, cornerB, second, neighborB)) continue;
            int neighborD = (neighborA + 1) % 3;
            int c = triangle[cornerC], d = neighbor[neighborD];
            if (c == d || c == a || c == b || d == a || d == b) continue;

            var uv = source.Uv[first];
            var adjacentUv = source.Uv[second];
            if (uv[cornerA].DistanceSquaredTo(adjacentUv[neighborA]) > 1e-10f ||
                uv[cornerB].DistanceSquaredTo(adjacentUv[neighborB]) > 1e-10f ||
                source.UvAt(first, source.Vertices[d]).DistanceSquaredTo(adjacentUv[neighborD]) > 1e-8f)
                continue;

            int[] polygon = { a, d, b, c };
            float cost = (1 - alignment) * (maximumAngle > 0 ? 8 : 16);
            if (maximumAngle > 0)
            {
                float side0 = source.Vertices[a].DistanceTo(source.Vertices[d]);
                float side1 = source.Vertices[d].DistanceTo(source.Vertices[b]);
                float side2 = source.Vertices[b].DistanceTo(source.Vertices[c]);
                float side3 = source.Vertices[c].DistanceTo(source.Vertices[a]);
                float shortest = Math.Min(Math.Min(side0, side1), Math.Min(side2, side3));
                float longest = Math.Max(Math.Max(side0, side1), Math.Max(side2, side3));
                if (!float.IsFinite(shortest) || !float.IsFinite(longest) || shortest <= longest * 1e-6f) continue;
                // Prefer quads whose opposite sides have comparable lengths.
                // This is dimensionless, so model scale has no influence on
                // candidate ordering and needle-like pairs lose to cleaner
                // alternatives around the same triangle.
                double oppositeImbalance = Math.Abs(Math.Log(side0 / side2)) + Math.Abs(Math.Log(side1 / side3));
                cost += (float)(oppositeImbalance * .2);
            }
            bool convex = true;
            for (int index = 0; index < 4; index++)
            {
                Vector3 vertex = source.Vertices[polygon[index]];
                var incoming = (vertex - source.Vertices[polygon[(index + 3) % 4]]).Normalized();
                var outgoing = (source.Vertices[polygon[(index + 1) % 4]] - vertex).Normalized();
                if (incoming.Cross(outgoing).Dot(normal) >= -.001f)
                {
                    convex = false;
                    break;
                }
                cost += Mathf.Abs(incoming.Dot(outgoing));
            }
            if (convex) candidates.Add(new QuadCandidate(first, second, polygon,
                new[] { uv[cornerA], adjacentUv[neighborD], uv[cornerB], uv[cornerC] }, cost));
        }

        if (candidates.Count == 0) return null;
        var chosen = MatchQuadCandidates(source.Faces.Length, candidates, out var used);
        var result = new Topology(source, true) { Smooth = source.Smooth };
        var selection = new List<int>();
        var outputPins = new List<byte>();
        var pinOffsets = new int[source.Faces.Length];
        for (int face = 1; face < pinOffsets.Length; face++)
            pinOffsets[face] = pinOffsets[face - 1] + source.Faces[face - 1].Length;
        byte PinAt(int face, int vertex)
        {
            int corner = (uint)face < (uint)source.Faces.Length ? Array.IndexOf(source.Faces[face], vertex) : -1;
            int offset = corner >= 0 ? pinOffsets[face] + corner : -1;
            return (uint)offset < (uint)source.UvPins.Length ? source.UvPins[offset] : (byte)0;
        }
        Vector3[] SourceNormals(int face) => face>=0&&face<source.CornerNormals.Length&&
            source.CornerNormals[face].Length==source.Faces[face].Length?source.CornerNormals[face]:Array.Empty<Vector3>();
        Color[] SourceColors(int face) => face>=0&&face<source.CornerColors.Length&&
            source.CornerColors[face].Length==source.Faces[face].Length?source.CornerColors[face]:Array.Empty<Color>();
        Vector3[] JoinedNormals(QuadCandidate pair)
        {
            var output=new Vector3[pair.Corners.Length];var first=SourceNormals(pair.First);var second=SourceNormals(pair.Second);
            for(int corner=0;corner<pair.Corners.Length;corner++)
            {
                int vertex=pair.Corners[corner];int a=Array.IndexOf(source.Faces[pair.First],vertex),b=Array.IndexOf(source.Faces[pair.Second],vertex);
                Vector3 n1=a>=0&&a<first.Length?first[a]:Vector3.Zero,n2=b>=0&&b<second.Length?second[b]:Vector3.Zero;
                bool validA=n1.IsFinite()&&!n1.IsZeroApprox(),validB=n2.IsFinite()&&!n2.IsZeroApprox();
                Vector3 combined=validA&&validB?n1.Normalized().Lerp(n2.Normalized(),.5f):validA?n1:validB?n2:Vector3.Zero;
                output[corner]=combined.IsFinite()&&!combined.IsZeroApprox()?combined.Normalized():Vector3.Zero;
            }
            return output;
        }
        Color[] JoinedColors(QuadCandidate pair)
        {
            var output=new Color[pair.Corners.Length];var first=SourceColors(pair.First);var second=SourceColors(pair.Second);
            for(int corner=0;corner<pair.Corners.Length;corner++)
            {
                int vertex=pair.Corners[corner];int a=Array.IndexOf(source.Faces[pair.First],vertex),b=Array.IndexOf(source.Faces[pair.Second],vertex);
                bool validA=a>=0&&a<first.Length,validB=b>=0&&b<second.Length;
                output[corner]=validA&&validB?first[a].Lerp(second[b],.5f):validA?first[a]:validB?second[b]:Colors.White;
            }
            return output;
        }
        for (int face = 0; face < source.Faces.Length; face++)
        {
            if (chosen.TryGetValue(face, out var pair))
            {
                selection.Add(result.AddFace(pair.Corners,pair.Coordinates,source.Materials[face],JoinedNormals(pair),
                    colors:JoinedColors(pair)));
                foreach (int vertex in pair.Corners)
                    outputPins.Add((byte)(PinAt(pair.First, vertex) != 0 || PinAt(pair.Second, vertex) != 0 ? 1 : 0));
            }
            else if (!used.Contains(face))
            {
                int index=result.AddFace(source.Faces[face],source.Uv[face],source.Materials[face],SourceNormals(face),face,
                    colors:face<source.CornerColors.Length?source.CornerColors[face]:null);
                foreach (int vertex in source.Faces[face]) outputPins.Add(PinAt(face, vertex));
                if (eligible?.Contains(face) == true) selection.Add(index);
            }
        }
        var joined = (KiwiModelMesh)result.Build();
        TransferHardEdges(source, joined);
        TransferUvSeams(source, joined);
        if (outputPins.Any(value => value != 0)) joined.uv_pins = outputPins.ToArray();
        return (joined, selection.ToArray());
    }
}
