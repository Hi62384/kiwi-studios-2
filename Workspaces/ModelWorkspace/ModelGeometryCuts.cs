using Godot;
using System;
using System.Linq;
using System.Collections.Generic;

public partial class ModelGeometryOperations
{
    internal Godot.Collections.Dictionary ConnectEdgesProvenance(KiwiModelMesh original,KiwiModelMesh edited,int first,int second)
    {
        var edges=Edges(new ModelMeshOperations.Snapshot(original).Faces);
        if(first<0||second<0||first==second||first>=edges.Count||second>=edges.Count||
           edited.vertices.Length!=original.vertices.Length+2||edited.faces.Count!=original.faces.Count+1)return new();
        var a=edges[first];var b=edges[second];var common=a.Faces.Intersect(b.Faces).ToArray();
        if(common.Length!=1)return new();
        int firstMid=original.vertices.Length,secondMid=firstMid+1;
        if(!edited.vertices[firstMid].IsEqualApprox(original.vertices[a.A].Lerp(original.vertices[a.B],.5f))||
           !edited.vertices[secondMid].IsEqualApprox(original.vertices[b.A].Lerp(original.vertices[b.B],.5f)))return new();
        var origins=new Godot.Collections.Array<int[]>();
        for(int index=0;index<original.vertices.Length;index++)origins.Add(new[]{index});
        origins.Add(new[]{a.A,a.B});origins.Add(new[]{b.A,b.B});
        var faceOrigins=Enumerable.Range(0,original.faces.Count).Append(common[0]).ToArray();
        for(int face=0;face<edited.faces.Count;face++)
        {
            var source=original.faces[faceOrigins[face]];
            foreach(int vertex in edited.faces[face])
            {
                if((uint)vertex>=(uint)origins.Count)return new();
                foreach(int ancestor in origins[vertex])if(Array.IndexOf(source,ancestor)<0)return new();
            }
        }
        return new Godot.Collections.Dictionary { ["face_origins"]=faceOrigins,["vertex_origins"]=origins };
    }
    internal (Resource Mesh, int Edge)? ConnectEdges(Resource mesh, int first, int second)
    {
        var source = new ModelMeshOperations.Snapshot(mesh);
        var edges = Edges(source.Faces);
        if (first < 0 || second < 0 || first == second || first >= edges.Count || second >= edges.Count) return null;
        var a = edges[first];
        var b = edges[second];
        if (a.Faces.Intersect(b.Faces).Take(2).Count() != 1) return null;
        var topology = new Topology(source);
        int firstMidpoint = topology.Points.Count, secondMidpoint = firstMidpoint + 1;
        topology.Points.Add(source.Vertices[a.A].Lerp(source.Vertices[a.B], .5f));
        topology.Points.Add(source.Vertices[b.A].Lerp(source.Vertices[b.B], .5f));
        var hard = MarkedEdges(source);
        var seams = new HashSet<(int, int)>();
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
            seams.Add(EdgeKey(source.UvSeams[index], source.UvSeams[index + 1]));
        var pinOffsets = new int[source.Faces.Length];
        for (int face = 1; face < pinOffsets.Length; face++)
            pinOffsets[face] = pinOffsets[face - 1] + source.Faces[face - 1].Length;
        if (hard.Contains((a.A, a.B))) { topology.MarkHard(a.A, firstMidpoint); topology.MarkHard(firstMidpoint, a.B); }
        if (hard.Contains((b.A, b.B))) { topology.MarkHard(b.A, secondMidpoint); topology.MarkHard(secondMidpoint, b.B); }
        foreach (int face in a.Faces.Concat(b.Faces).Distinct())
        {
            int[] original = source.Faces[face];
            var uv = source.Uv[face];
            var corners = new List<int>(original.Length + 2);
            var coordinates = new List<Vector2>(original.Length + 2);
            var pins = new List<byte>(original.Length + 2);
            var cornerNormals = new List<Vector3>(original.Length + 2);
            for (int i = 0; i < original.Length; i++)
            {
                int next = (i + 1) % original.Length;
                int lo = Math.Min(original[i], original[next]), hi = Math.Max(original[i], original[next]);
                corners.Add(original[i]);
                coordinates.Add(uv[i]);
                int sourcePin = pinOffsets[face] + i;
                byte pin = (uint)sourcePin < (uint)source.UvPins.Length ? source.UvPins[sourcePin] : (byte)0;
                pins.Add(pin);
                Vector3 normal = face < source.CornerNormals.Length && i < source.CornerNormals[face].Length
                    ? source.CornerNormals[face][i] : Vector3.Zero;
                cornerNormals.Add(normal);
                int insert = lo == a.A && hi == a.B ? firstMidpoint : lo == b.A && hi == b.B ? secondMidpoint : -1;
                if (insert < 0) continue;
                corners.Add(insert);
                coordinates.Add(uv[i].Lerp(uv[next], .5f));
                int nextPin = pinOffsets[face] + next;
                bool midpointPinned = pin != 0 && (uint)nextPin < (uint)source.UvPins.Length && source.UvPins[nextPin] != 0;
                pins.Add(midpointPinned ? (byte)1 : (byte)0);
                Vector3 nextNormal = face < source.CornerNormals.Length && next < source.CornerNormals[face].Length
                    ? source.CornerNormals[face][next] : Vector3.Zero;
                bool hasCurrentNormal = normal.IsFinite() && !normal.IsZeroApprox();
                bool hasNextNormal = nextNormal.IsFinite() && !nextNormal.IsZeroApprox();
                Vector3 midpointNormal = hasCurrentNormal && hasNextNormal
                    ? (normal.Normalized() + nextNormal.Normalized()).Normalized()
                    : Vector3.Zero;
                cornerNormals.Add(midpointNormal.IsFinite() ? midpointNormal : Vector3.Zero);
                if (seams.Contains((lo, hi)))
                {
                    topology.MarkUvSeam(original[i], insert);
                    topology.MarkUvSeam(insert, original[next]);
                }
            }
            topology.SetFace(face, corners.ToArray(), coordinates.ToArray(),
                normals: cornerNormals.ToArray(), normalSourceFace: face, pins: pins.ToArray(),
                colors:topology.SampleSourceColors(face,corners.ToArray()));
        }
        using var dividedBoundaries = topology.Build();
        var result = ConnectVertices(dividedBoundaries, firstMidpoint, secondMidpoint);
        if (result == null) return null;
        var cutEdges = Edges(new ModelMeshOperations.Snapshot(result).Faces);
        int selected = cutEdges.FindIndex(edge => edge.A == firstMidpoint && edge.B == secondMidpoint);
        return (result, selected);
    }

    internal Resource? ConnectVertices(Resource mesh, int first, int second)
    {
        if (first == second) return null;
        var source = new ModelMeshOperations.Snapshot(mesh);
        int splitFace = -1, start = -1, end = -1;
        for (int index = 0; index < source.Faces.Length; index++)
        {
            var face = source.Faces[index];
            int a = Array.IndexOf(face, first), b = Array.IndexOf(face, second);
            if (a < 0 || b < 0) continue;
            int difference = Math.Abs(b - a);
            if (difference == 1 || difference == face.Length - 1) return null;
            if (splitFace >= 0 || !ValidDiagonal(source, index, a, b)) return null;
            splitFace = index;
            start = Math.Min(a, b);
            end = Math.Max(a, b);
        }
        if (splitFace < 0) return null;

        var topology = new Topology(source);
        int[] original = source.Faces[splitFace];
        var uv = source.Uv[splitFace];
        Vector3[] sourceNormals = splitFace < source.CornerNormals.Length &&
            source.CornerNormals[splitFace].Length == original.Length
            ? source.CornerNormals[splitFace] : new Vector3[original.Length];
        topology.SetFace(splitFace, original[start..(end + 1)], uv[start..(end + 1)],
            sourceNormals[start..(end + 1)], normalSourceFace: splitFace,
            colors:splitFace<source.CornerColors.Length&&source.CornerColors[splitFace].Length==original.Length
                ?source.CornerColors[splitFace][start..(end+1)]:null);
        topology.AddFace(original[end..].Concat(original[..(start + 1)]).ToArray(),
            uv[end..].Concat(uv[..(start + 1)]).ToArray(), source.Materials[splitFace],
            sourceNormals[end..].Concat(sourceNormals[..(start + 1)]).ToArray(), normalSourceFace: splitFace,
            colors:splitFace<source.CornerColors.Length&&source.CornerColors[splitFace].Length==original.Length
                ?source.CornerColors[splitFace][end..].Concat(source.CornerColors[splitFace][..(start+1)]).ToArray():null);
        return topology.Build();
    }

    private static bool ValidDiagonal(ModelMeshOperations.Snapshot source, int face, int a, int b)
    {
        var normal = source.Normal(face);
        if (normal.IsZeroApprox()) return false;
        var vertices = source.Faces[face];
        var origin = source.Vertices[vertices[a]];
        var line = source.Vertices[vertices[b]] - origin;
        float scale = vertices.Max(index => (source.Vertices[index] - origin).Length());
        if (!float.IsFinite(scale) || scale <= 0 || line.Length() < scale * 1e-6f) return false;
        var x = line.Normalized();
        var y = normal.Cross(x).Normalized();
        var polygon = new Vector2[vertices.Length];
        for (int index = 0; index < vertices.Length; index++)
        {
            var offset = source.Vertices[vertices[index]] - origin;
            if (Math.Abs(normal.Dot(offset)) > scale * 1e-5f) return false;
            // Geometry2D uses floating-point predicates. Work in a local,
            // scale-independent frame so very small and very large faces do
            // not receive different diagonal intersection tolerances.
            polygon[index] = new Vector2(x.Dot(offset) / scale, y.Dot(offset) / scale);
        }
        var from = polygon[a];
        var to = polygon[b];
        if (!Geometry2D.IsPointInPolygon(from.Lerp(to, .5f), polygon)) return false;
        for (int index = 0; index < polygon.Length; index++)
        {
            if (index != a && index != b &&
                Geometry2D.GetClosestPointToSegment(polygon[index], from, to).DistanceSquaredTo(polygon[index]) < 1e-12f)
                return false;
            int next = (index + 1) % polygon.Length;
            if (index == a || index == b || next == a || next == b) continue;
            if (Geometry2D.SegmentIntersectsSegment(from, to, polygon[index], polygon[next]).VariantType != Variant.Type.Nil)
                return false;
        }
        return true;
    }

    private static int Vertex(Topology mesh,Dictionary<Vector3,int> lookup,Vector3 point)
    {var key=point.Snapped(Vector3.One*.00001f);if(!lookup.TryGetValue(key,out int index)){index=mesh.Points.Count;lookup[key]=index;mesh.Points.Add(point);}return index;}
    public Resource clip_plane(Resource mesh,Vector3 normal,double distance) => ClipPlane(mesh,normal,distance,false);
    internal Resource ClipPlaneWithOrigins(Resource mesh,Vector3 normal,double distance) => ClipPlane(mesh,normal,distance,true);
    private Resource ClipPlane(Resource mesh,Vector3 normal,double distance,bool includeOrigins)
    {
        var source=new ModelMeshOperations.Snapshot(mesh);
        double normalLength = Math.Sqrt((double)normal.X*normal.X + (double)normal.Y*normal.Y + (double)normal.Z*normal.Z);
        // Plane clipping is destructive when the plane is ill-defined: a NaN
        // signed distance silently drops every face, while a zero normal
        // classifies the entire mesh as one side of an arbitrary constant.
        // Treat invalid controls as a no-op and preserve the original mesh data.
        bool validSource = source.Vertices.All(point => point.IsFinite()) && source.Faces.Length == source.Uv.Length &&
            source.Materials.Length == source.Faces.Length;
        if (validSource)
            for (int face = 0; face < source.Faces.Length; face++)
                if (source.Faces[face] == null || source.Uv[face] == null || source.Faces[face].Length < 3 ||
                    source.Faces[face].Length != source.Uv[face].Length ||
                    source.Faces[face].Distinct().Count() != source.Faces[face].Length ||
                    source.Uv[face].Any(uv => !uv.IsFinite()) ||
                    source.Faces[face].Any(index => (uint)index >= (uint)source.Vertices.Length))
                { validSource = false; break; }
        if (!validSource || !normal.IsFinite() || !double.IsFinite(distance) || !double.IsFinite(normalLength) || normalLength <= 1e-12)
        {
            var unchanged=mesh.Duplicate(true);
            unchanged.SetMeta("clip_plane_cap_complete",false);
            unchanged.SetMeta("clip_plane_cap_error",validSource?"The cutting plane is invalid.":"The source mesh contains invalid face or UV data.");
            return unchanged;
        }
        var result=new Topology(source,true,false){Smooth=source.Smooth};
        // Preserve source topology and share intersections by their source
        // edge. Position snapping can collapse distinct nearby vertices and
        // gives different answers when the same edge is visited backwards.
        var originalVertices = new Dictionary<int, int>();
        var intersections = new Dictionary<(int, int), int>();
        var planeVertices = new HashSet<int>();
        double Signed(Vector3 p) => (double)normal.X*p.X + (double)normal.Y*p.Y + (double)normal.Z*p.Z - distance;
        double extent = 0;
        if (source.Vertices.Length > 0)
        {
            Vector3 minimum = source.Vertices[0], maximum = minimum;
            foreach (var point in source.Vertices)
            {
                minimum = new Vector3(Math.Min(minimum.X, point.X), Math.Min(minimum.Y, point.Y), Math.Min(minimum.Z, point.Z));
                maximum = new Vector3(Math.Max(maximum.X, point.X), Math.Max(maximum.Y, point.Y), Math.Max(maximum.Z, point.Z));
            }
            extent = Math.Max((double)maximum.X-minimum.X, Math.Max((double)maximum.Y-minimum.Y, (double)maximum.Z-minimum.Z));
        }
        double epsilon = extent * normalLength * 1e-7;
        int Original(int index)
        {
            if (!originalVertices.TryGetValue(index, out int mapped))
            {
                mapped = result.Points.Count; originalVertices[index] = mapped; result.Points.Add(source.Vertices[index]);
                if (Math.Abs(Signed(source.Vertices[index])) <= epsilon) planeVertices.Add(mapped);
            }
            return mapped;
        }
        int Intersection(int first, int second)
        {
            var edge = (Math.Min(first, second), Math.Max(first, second));
            if (intersections.TryGetValue(edge, out int mapped)) return mapped;
            Vector3 a = source.Vertices[edge.Item1], b = source.Vertices[edge.Item2];
            double da = Signed(a), db = Signed(b);
            mapped = result.Points.Count;
            result.Points.Add(a.Lerp(b, (float)(da / (da - db))));
            planeVertices.Add(mapped);
            intersections[edge] = mapped;
            return mapped;
        }
        bool hasInside = false, hasOutside = false;
        var outputPins = new List<byte>();
        var faceOrigins = includeOrigins ? new List<int>() : null;
        int sourcePinOffset = 0;
        for(int f=0;f<source.Faces.Length;f++)
        {
            int[] face=source.Faces[f];var points=new List<int>();var coords=new List<Vector2>();var pins=new List<byte>();
            for(int i=0;i<face.Length;i++)
            {
                int j=(i+1)%face.Length;double da=Signed(source.Vertices[face[i]]),db=Signed(source.Vertices[face[j]]);
                hasInside |= da < -epsilon; hasOutside |= da > epsilon;
                if(da<=epsilon){points.Add(Original(face[i]));coords.Add(source.Uv[f][i]);int pin=sourcePinOffset+i;pins.Add(pin<source.UvPins.Length?source.UvPins[pin]:(byte)0);}
                if((da < -epsilon && db > epsilon)||(da > epsilon && db < -epsilon))
                {
                    float t=(float)(da/(da-db));points.Add(Intersection(face[i],face[j]));coords.Add(source.Uv[f][i].Lerp(source.Uv[f][j],t));
                    int pinA=sourcePinOffset+i,pinB=sourcePinOffset+j;
                    bool bothPinned=(uint)pinA<(uint)source.UvPins.Length&&source.UvPins[pinA]!=0&&
                        (uint)pinB<(uint)source.UvPins.Length&&source.UvPins[pinB]!=0;
                    pins.Add(bothPinned?(byte)1:(byte)0);
                }
            }
            if(points.Count>=3)
            {
                int[] clippedFace=points.ToArray();
                result.AddFace(clippedFace,coords.ToArray(),source.Materials[f],normalSourceFace:f,pins:pins.ToArray(),
                    colors:result.SampleSourceColors(f,clippedFace));
                faceOrigins?.Add(f);
                outputPins.AddRange(pins);
            }
            sourcePinOffset += face.Length;
        }
        var capBoundaries = new List<int[]>();
        bool capComplete = true;
        string capError = "";
        // Separate components can lie on opposite sides without touching the
        // plane. There is no cut boundary to cap in that case.
        if (hasInside && hasOutside && planeVertices.Count > 0)
        {
            // Follow the actual boundary of the clipped surface. Sorting every
            // intersection around one center joins disconnected pieces and
            // changes the outline of concave cuts.
            var adjacent = new Dictionary<int, List<int>>();
            var cutEdgeUses = new Dictionary<(int A, int B), int>();
            foreach (int[] face in result.Faces)
            {
                for (int corner = 0; corner < face.Length; corner++)
                {
                    int a = face[corner], b = face[(corner + 1) % face.Length];
                    if (!planeVertices.Contains(a) || !planeVertices.Contains(b) || a == b) continue;
                    var edge = a < b ? (a, b) : (b, a);
                    cutEdgeUses[edge] = cutEdgeUses.GetValueOrDefault(edge) + 1;
                }
            }
            // Only one-use cut-plane edges can belong to a cap boundary. Avoid
            // constructing a full all-edge index with a per-edge face list.
            foreach (var pair in cutEdgeUses)
            {
                if (pair.Value != 1) continue;
                int a = pair.Key.A, b = pair.Key.B;
                if (!adjacent.TryGetValue(a, out var neighborsA)) adjacent[a] = neighborsA = new List<int>();
                if (!adjacent.TryGetValue(b, out var neighborsB)) adjacent[b] = neighborsB = new List<int>();
                neighborsA.Add(b);
                neighborsB.Add(a);
            }
            // A cut boundary is cap-safe only when it is a collection of
            // disjoint, closed 2-regular loops. Previously a branch or open
            // chain was silently omitted from `loops`, leaving the metadata
            // marked complete; Mirror could then accept a visibly uncapped
            // result. Keep the geometry editable, but surface the incomplete
            // cap state to modifiers and the inspector.
            int openVertices = adjacent.Values.Count(neighbors => neighbors.Count == 1);
            int branchedVertices = adjacent.Values.Count(neighbors => neighbors.Count > 2);
            if (openVertices > 0 || branchedVertices > 0)
            {
                capComplete = false;
                capError = $"Cut boundary has {openVertices} open endpoint(s) and {branchedVertices} branch vertex/vertices; cap requires closed, non-branching loops.";
            }
            var visited = new HashSet<int>();
            var loops = new List<int[]>();
            foreach (int start in adjacent.Keys.OrderBy(index => index))
            {
                if (visited.Contains(start)) continue;
                var loop = new List<int>();
                int previous = -1, current = start;
                while (!visited.Contains(current) && adjacent.TryGetValue(current, out var neighbors) && neighbors.Count == 2)
                {
                    visited.Add(current); loop.Add(current);
                    int next = neighbors[0] == previous ? neighbors[1] : neighbors[0];
                    previous = current; current = next;
                }
                if (current != start || loop.Count < 3)
                {
                    capComplete = false;
                    if (capError.Length == 0) capError = "Cut boundary contains an open or degenerate chain; cap requires closed loops.";
                    continue;
                }
                loops.Add(loop.ToArray());
            }
            if (visited.Count != adjacent.Count)
            {
                capComplete = false;
                if (capError.Length == 0) capError = "Not every cut-boundary vertex belongs to a closed loop.";
            }
            int firstCapFace = result.Faces.Count;
            bool preserveCustomNormals=source.CornerNormals.Any(normals=>normals.Any(value=>value.IsFinite()&&!value.IsZeroApprox()));
            bool contoursCapped = CapPlaneLoops(result, loops, normal, capBoundaries, preserveCustomNormals);
            capComplete &= contoursCapped;
            if (!contoursCapped && capError.Length == 0)
                capError = "A cut contour was self-intersecting, nested ambiguously, or exceeded the cap complexity limit.";
            for (int face = firstCapFace; face < result.Faces.Count; face++)
                outputPins.AddRange(Enumerable.Repeat((byte)0, result.Faces[face].Length));
        }
        var clipped = (KiwiModelMesh)result.Build();
        clipped.uv_pins = outputPins.ToArray();
        var availableUvEdges = EdgeKeys(clipped.faces);
        var clippedSeams = new HashSet<(int, int)>();
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
        {
            int a = source.UvSeams[index], b = source.UvSeams[index + 1];
            if ((uint)a >= (uint)source.Vertices.Length || (uint)b >= (uint)source.Vertices.Length || a == b) continue;
            double da = Signed(source.Vertices[a]), db = Signed(source.Vertices[b]);
            if (da > epsilon && db > epsilon) continue;
            int mappedA, mappedB;
            if (da <= epsilon) mappedA = originalVertices.GetValueOrDefault(a, -1);
            else mappedA = intersections.GetValueOrDefault((Math.Min(a, b), Math.Max(a, b)), -1);
            if (db <= epsilon) mappedB = originalVertices.GetValueOrDefault(b, -1);
            else mappedB = intersections.GetValueOrDefault((Math.Min(a, b), Math.Max(a, b)), -1);
            if (mappedA < 0 || mappedB < 0 || mappedA == mappedB) continue;
            var edge = (Math.Min(mappedA, mappedB), Math.Max(mappedA, mappedB));
            if (availableUvEdges.Contains(edge)) clippedSeams.Add(edge);
        }
        clipped.uv_seams = clippedSeams.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
            .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
        clipped.SetMeta("clip_plane_cap_complete", capComplete);
        clipped.SetMeta("clip_plane_cap_error", capError);
        // Consumers such as Mirror need to remove the seam faces. Store the
        // exact topology classification rather than re-testing rounded points.
        clipped.SetMeta("clip_plane_faces", Enumerable.Range(0, clipped.faces.Count)
            .Where(index => clipped.faces[index].All(planeVertices.Contains)).ToArray());
        clipped.SetMeta("clip_plane_vertices", planeVertices.OrderBy(index => index).ToArray());
        if(includeOrigins)
        {
            var origins=new Godot.Collections.Array<int[]>();
            for(int i=0;i<clipped.vertices.Length;i++)origins.Add(Array.Empty<int>());
            foreach(var entry in originalVertices)origins[entry.Value]=new[]{entry.Key};
            foreach(var entry in intersections)origins[entry.Value]=new[]{entry.Key.Item1,entry.Key.Item2};
            while(faceOrigins!.Count<clipped.faces.Count)faceOrigins.Add(-1);
            clipped.SetMeta("clip_source_vertices",origins);
            clipped.SetMeta("clip_source_faces",faceOrigins.ToArray());
        }
        // A cut exposes a new planar face. Keep its boundary sharp even when
        // the source is smooth, while retaining all surviving authored creases.
        if (source.HardEdges.Length > 0 || capBoundaries.Count > 0)
        {
            var available = EdgeKeys(clipped.faces);
            var hard = new HashSet<(int, int)>();
            foreach (var capBoundary in capBoundaries)
                for (int i = 0; i < capBoundary.Length; i++)
                {
                    int a = capBoundary[i], b = capBoundary[(i + 1) % capBoundary.Length];
                    var edge = (Math.Min(a, b), Math.Max(a, b));
                    if (a != b && available.Contains(edge)) hard.Add(edge);
                }
            for (int i = 0; i + 1 < source.HardEdges.Length; i += 2)
            {
                int first = source.HardEdges[i], second = source.HardEdges[i + 1];
                if ((uint)first >= (uint)source.Vertices.Length || (uint)second >= (uint)source.Vertices.Length) continue;
                double da = Signed(source.Vertices[first]), db = Signed(source.Vertices[second]);
                if (!double.IsFinite(da) || !double.IsFinite(db) || da > epsilon && db > epsilon) continue;
                var edgeKey = (Math.Min(first, second), Math.Max(first, second));
                int mappedA = da > epsilon ? intersections.GetValueOrDefault(edgeKey, -1) : originalVertices.GetValueOrDefault(first, -1);
                int mappedB = db > epsilon ? intersections.GetValueOrDefault(edgeKey, -1) : originalVertices.GetValueOrDefault(second, -1);
                if (mappedA < 0 || mappedB < 0 || mappedA == mappedB) continue;
                var edge = (Math.Min(mappedA, mappedB), Math.Max(mappedA, mappedB));
                if (available.Contains(edge)) hard.Add(edge);
            }
            clipped.hard_edges = hard.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
                .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
        }
        return clipped;
    }

    private static double SignedArea(Vector2[] polygon)
    {
        double area = 0;
        for (int i = 0; i < polygon.Length; i++)
        {
            Vector2 a = polygon[i], b = polygon[(i + 1) % polygon.Length];
            area += (double)a.X * b.Y - (double)b.X * a.Y;
        }
        return area * .5;
    }

    internal static bool CapPlaneLoops(Topology mesh, List<int[]> loops, Vector3 normal, List<int[]> hardBoundaries,
        bool preserveCustomNormals=false)
    {
        if (loops.Count == 0 || !normal.IsFinite() ||
            loops.Any(loop => loop == null || loop.Length < 3 || loop.Any(index =>
                (uint)index >= (uint)mesh.Points.Count || !mesh.Points[index].IsFinite()))) return false;
        bool complete = true;
        float largestNormalComponent = Mathf.Max(Mathf.Abs(normal.X), Mathf.Max(Mathf.Abs(normal.Y), Mathf.Abs(normal.Z)));
        if (!float.IsFinite(largestNormalComponent) || largestNormalComponent <= 1e-12f) return false;
        normal = (normal / largestNormalComponent).Normalized();
        Vector3 axis = Mathf.Abs(normal.Y) < .9f ? Vector3.Up : Vector3.Right;
        Vector3 u = normal.Cross(axis).Normalized(), v = normal.Cross(u).Normalized();
        // Project relative to a shared point on the cap plane. Dotting large
        // absolute world coordinates into float vectors loses small contour
        // details when a model is positioned far from the origin.
        Vector3 projectionOrigin = mesh.Points[loops[0][0]];
        Vector2 Project(int vertex)
        {
            Vector3 relative = mesh.Points[vertex] - projectionOrigin;
            return new Vector2(relative.Dot(u), relative.Dot(v));
        }
        var projected = loops.Select(loop => loop.Select(Project).ToArray()).ToArray();
        // A valid planar cut can have nested contours, but distinct contours
        // must not cross. Point-in-polygon nesting alone misses two crossing
        // loops whose first vertices happen to be outside one another; those
        // would otherwise be capped independently with overlapping faces.
        // Bound the pairwise check so pathological cuts fail closed instead
        // of monopolizing the editor thread.
        const long maximumCrossLoopChecks = 2_000_000;
        long crossLoopChecks = 0;
        for (int first = 0; first < projected.Length; first++)
        for (int second = first + 1; second < projected.Length; second++)
        for (int firstEdge = 0; firstEdge < projected[first].Length; firstEdge++)
        for (int secondEdge = 0; secondEdge < projected[second].Length; secondEdge++)
        {
            if (++crossLoopChecks > maximumCrossLoopChecks) return false;
            if (Geometry2D.SegmentIntersectsSegment(
                projected[first][firstEdge], projected[first][(firstEdge + 1) % projected[first].Length],
                projected[second][secondEdge], projected[second][(secondEdge + 1) % projected[second].Length])
                .VariantType != Variant.Type.Nil) return false;
        }
        bool SimpleCap(int[] loop, Vector2[] points)
        {
            if (loop.Length < 3 || points.Length != loop.Length || points.Any(point => !point.IsFinite())) return false;
            float width = points.Max(point => point.X) - points.Min(point => point.X);
            float height = points.Max(point => point.Y) - points.Min(point => point.Y);
            double scaleArea = Math.Max((double)width * width, (double)height * height);
            double area = Math.Abs(SignedArea(points));
            if (!double.IsFinite(scaleArea) || !double.IsFinite(area) || scaleArea <= 0 || area <= scaleArea * 1e-12) return false;
            for (int edge = 0; edge < points.Length; edge++)
                if (points[edge].DistanceSquaredTo(points[(edge + 1) % points.Length]) <= scaleArea * 1e-12) return false;
            for (int first = 0; first < points.Length; first++)
            for (int second = first + 1; second < points.Length; second++)
            {
                if (second == first + 1 || first == 0 && second == points.Length - 1) continue;
                if (Geometry2D.SegmentIntersectsSegment(points[first], points[(first + 1) % points.Length],
                    points[second], points[(second + 1) % points.Length]).VariantType != Variant.Type.Nil) return false;
            }
            return true;
        }
        var areas = projected.Select(SignedArea).ToArray();
        var parents = Enumerable.Repeat(-1, loops.Count).ToArray();
        for (int child = 0; child < loops.Count; child++)
        {
            double childArea = Math.Abs(areas[child]), parentArea = double.PositiveInfinity;
            for (int candidate = 0; candidate < loops.Count; candidate++)
            {
                double area = Math.Abs(areas[candidate]);
                if (candidate == child || !double.IsFinite(area) || area <= childArea || area >= parentArea) continue;
                if (Geometry2D.IsPointInPolygon(projected[child][0], projected[candidate]))
                { parents[child] = candidate; parentArea = area; }
            }
        }
        int Depth(int index)
        {
            int depth = 0, parent = parents[index];
            var seen = new HashSet<int> { index };
            while (parent >= 0 && seen.Add(parent) && depth <= loops.Count)
            { depth++; parent = parents[parent]; }
            return depth;
        }
        for (int outerIndex = 0; outerIndex < loops.Count; outerIndex++)
        {
            if (Depth(outerIndex) % 2 != 0) continue;
            var holes = Enumerable.Range(0, loops.Count)
                .Where(index => parents[index] == outerIndex && Depth(index) == Depth(outerIndex) + 1).ToArray();
            int[] outer = (int[])loops[outerIndex].Clone();
            if (SignedArea(outer.Select(Project).ToArray()) < 0) Array.Reverse(outer);
            if (holes.Length == 0)
            {
                var contour = outer.Select(Project).ToArray();
                if (!SimpleCap(outer, contour)) { complete = false; continue; }
                var colors=BoundaryColors(mesh,new[]{outer},out int capMaterial);
                float minX=contour.Min(point=>point.X),minY=contour.Min(point=>point.Y);
                float width=Math.Max(1e-8f,contour.Max(point=>point.X)-minX),height=Math.Max(1e-8f,contour.Max(point=>point.Y)-minY);
                Vector2[] capUv=contour.Select(point=>new Vector2((point.X-minX)/width,(point.Y-minY)/height)).ToArray();
                int face = mesh.AddFace(outer,capUv,capMaterial,colors:outer.Select(vertex=>colors.GetValueOrDefault(vertex,Colors.White)).ToArray());
                if (Normal(mesh.Points, mesh.Faces[face]).Dot(normal) < 0)
                { Array.Reverse(mesh.Faces[face]); Array.Reverse(mesh.Uv[face]); Array.Reverse(mesh.CornerColors[face]); }
                if(preserveCustomNormals)
                    mesh.CornerNormals[face]=Enumerable.Repeat(normal.Normalized(),outer.Length).ToArray();
                hardBoundaries.Add(outer);
                continue;
            }
            var holeContours = holes.Select(index => (int[])loops[index].Clone()).ToArray();
            foreach (var hole in holeContours)
                if (SignedArea(hole.Select(Project).ToArray()) > 0) Array.Reverse(hole);
            if (BridgeCapWithHoles(mesh, outer, holeContours, normal, preserveCustomNormals))
            { hardBoundaries.Add(outer); foreach (var hole in holeContours) hardBoundaries.Add(hole); }
            else complete = false;
        }
        return complete;
    }

    private static Dictionary<int,Color> BoundaryColors(Topology mesh,IEnumerable<int[]> contours,out int boundaryMaterial)
    {
        var contourArray=contours.ToArray();
        var contourEdges=new HashSet<(int,int)>();
        foreach(var contour in contourArray)for(int index=0;index<contour.Length;index++)
        {
            int a=contour[index],b=contour[(index+1)%contour.Length];
            if(a!=b)contourEdges.Add((Math.Min(a,b),Math.Max(a,b)));
        }
        var totals=new Dictionary<int,Color>();var counts=new Dictionary<int,int>();
        var materials=new Dictionary<int,int>();
        foreach(var edge in Edges(mesh.Faces.ToArray()))
        {
            if(edge.Faces.Count!=1||!contourEdges.Contains((edge.A,edge.B)))continue;
            int face=edge.Faces[0];
            if((uint)face<(uint)mesh.Materials.Count)
            {
                int material=mesh.Materials[face];materials[material]=materials.GetValueOrDefault(material)+1;
            }
            foreach(int vertex in new[]{edge.A,edge.B})
            {
                // The clipped face index is an output index and can differ
                // from its original face index after earlier faces disappear.
                // Read the colors already interpolated onto this output face.
                int corner=Array.IndexOf(mesh.Faces[face],vertex);
                Color[] colors=face<mesh.CornerColors.Count?mesh.CornerColors[face]:Array.Empty<Color>();
                Color color=corner>=0&&corner<colors.Length?colors[corner]:Colors.White;
                totals[vertex]=totals.TryGetValue(vertex,out Color total)?total+color:color;
                counts[vertex]=counts.GetValueOrDefault(vertex)+1;
            }
        }
        foreach(int vertex in totals.Keys.ToArray())totals[vertex]/=Math.Max(1,counts[vertex]);
        boundaryMaterial=materials.Count>0?materials.OrderByDescending(pair=>pair.Value).ThenBy(pair=>pair.Key).First().Key:0;
        return totals;
    }

    internal static bool BridgeCapWithHoles(Topology mesh, int[] outer, int[][] holes, Vector3 normal,
        bool preserveCustomNormals=false)
    {
        if (outer.Length < 3 || holes.Length == 0 || holes.Any(hole => hole.Length < 3)) return false;
        // Bound the quadratic contour checks separately from the ear clipper.
        // Dense cuts often contain many exactly collinear samples; those can
        // be removed from triangulation and restored on the cap boundary later.
        long sourceVertexCount = outer.Length + holes.Sum(hole => (long)hole.Length);
        if (sourceVertexCount > 1024 || !normal.IsFinite() || normal.IsZeroApprox()) return false;
        if (outer.Concat(holes.SelectMany(hole => hole)).Any(index => (uint)index >= (uint)mesh.Points.Count)) return false;
        Vector3 projectionOrigin=mesh.Points[outer[0]];
        Vector3 axis = Mathf.Abs(normal.Y) < .9f ? Vector3.Up : Vector3.Right;
        Vector3 u = normal.Cross(axis).Normalized(), v = normal.Cross(u).Normalized();
        Vector2 Project(int vertex)
        {
            Vector3 relative=mesh.Points[vertex]-projectionOrigin;
            return new Vector2(relative.Dot(u),relative.Dot(v));
        }
        var outerPoints = outer.Select(Project).ToArray();
        var holePoints = holes.Select(hole => hole.Select(Project).ToArray()).ToArray();
        var allContours = new List<Vector2[]> { outerPoints };
        allContours.AddRange(holePoints);
        foreach (var hole in holePoints)
        {
            if (hole.Any(point => !Geometry2D.IsPointInPolygon(point, outerPoints))) return false;
        }
        bool OnSegment(Vector2 point, Vector2 a, Vector2 b)
        {
            Vector2 segment = b - a;
            float lengthSquared = segment.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared <= 1e-20f) return point.DistanceSquaredTo(a) <= 1e-20f;
            float t = (point - a).Dot(segment) / lengthSquared;
            if (t < -1e-5f || t > 1.00001f) return false;
            return point.DistanceSquaredTo(a + segment * Mathf.Clamp(t, 0, 1)) <= Math.Max(1e-20f, lengthSquared * 1e-10f);
        }
        bool CrossesContour(Vector2 a, Vector2 b, Vector2[] contour)
        {
            for (int index = 0; index < contour.Length; index++)
            {
                Vector2 c = contour[index], d = contour[(index + 1) % contour.Length];
                if (OnSegment(a, c, d) || OnSegment(b, c, d)) continue;
                if (Geometry2D.SegmentIntersectsSegment(a, b, c, d).VariantType != Variant.Type.Nil) return true;
            }
            return false;
        }
        for (int contourIndex = 0; contourIndex < allContours.Count; contourIndex++)
        {
            var contour = allContours[contourIndex];
            for (int edge = 0; edge < contour.Length; edge++)
            for (int other = edge + 1; other < contour.Length; other++)
            {
                if (other == edge + 1 || edge == 0 && other == contour.Length - 1) continue;
                if (Geometry2D.SegmentIntersectsSegment(contour[edge], contour[(edge + 1) % contour.Length],
                    contour[other], contour[(other + 1) % contour.Length]).VariantType != Variant.Type.Nil) return false;
            }
            for (int otherContourIndex = contourIndex + 1; otherContourIndex < allContours.Count; otherContourIndex++)
            {
                var otherContour = allContours[otherContourIndex];
                for (int edge = 0; edge < contour.Length; edge++)
                for (int other = 0; other < otherContour.Length; other++)
                    if (Geometry2D.SegmentIntersectsSegment(contour[edge], contour[(edge + 1) % contour.Length],
                        otherContour[other], otherContour[(other + 1) % otherContour.Length]).VariantType != Variant.Type.Nil) return false;
            }
        }
        // These contours are sibling holes of one outer loop. Check every
        // pair: nested loops are handled by CapPlaneLoops as separate parity
        // islands, and must not be flattened into a single hole set here.
        for (int i = 0; i < holePoints.Length; i++)
        for (int j = i + 1; j < holePoints.Length; j++)
            if (holePoints[i].Any(point => Geometry2D.IsPointInPolygon(point, holePoints[j])) ||
                holePoints[j].Any(point => Geometry2D.IsPointInPolygon(point, holePoints[i]))) return false;

        // Preserve every source boundary vertex, but omit redundant collinear
        // samples while bridging/ear-clipping. The saved edge spans are used
        // below to split boundary triangles back at the original vertices, so
        // the cap remains conforming with the cut side walls (no T-junctions).
        var boundarySpans = new Dictionary<(int A, int B), int[]>();
        int[] SimplifyContour(int[] contour)
        {
            var kept = Enumerable.Range(0, contour.Length).ToList();
            float minX = contour.Select(index => Project(index).X).Min();
            float maxX = contour.Select(index => Project(index).X).Max();
            float minY = contour.Select(index => Project(index).Y).Min();
            float maxY = contour.Select(index => Project(index).Y).Max();
            double tolerance = Math.Max(1e-7, Math.Max(maxX - minX, maxY - minY) * 1e-7);
            bool changed = true;
            while (changed && kept.Count > 3)
            {
                changed = false;
                for (int i = 0; i < kept.Count; i++)
                {
                    Vector2 a = Project(contour[kept[(i + kept.Count - 1) % kept.Count]]);
                    Vector2 b = Project(contour[kept[i]]);
                    Vector2 c = Project(contour[kept[(i + 1) % kept.Count]]);
                    Vector2 chord = c - a;
                    double length = chord.Length();
                    if (length <= tolerance) continue;
                    double distance = Math.Abs((double)chord.X * (b.Y - a.Y) - (double)chord.Y * (b.X - a.X)) / length;
                    // Require the removed point to lie between its neighbors;
                    // this avoids deleting a genuine spike or reversal.
                    double along = (b - a).Dot(chord);
                    double chordSquared = chord.LengthSquared();
                    if (distance > tolerance || along < -tolerance * length || along > chordSquared + tolerance * length) continue;
                    kept.RemoveAt(i);
                    changed = true;
                    break;
                }
            }
            if (kept.Count < 3) return contour;
            var simplified = kept.Select(index => contour[index]).ToArray();
            for (int i = 0; i < kept.Count; i++)
            {
                int start = kept[i], end = kept[(i + 1) % kept.Count];
                var between = new List<int>();
                for (int cursor = (start + 1) % contour.Length; cursor != end; cursor = (cursor + 1) % contour.Length)
                    between.Add(contour[cursor]);
                boundarySpans[(contour[start], contour[end])] = between.ToArray();
                between.Reverse();
                boundarySpans[(contour[end], contour[start])] = between.ToArray();
            }
            return simplified;
        }
        outer = SimplifyContour(outer);
        holes = holes.Select(SimplifyContour).ToArray();
        outerPoints = outer.Select(Project).ToArray();
        holePoints = holes.Select(hole => hole.Select(Project).ToArray()).ToArray();
        allContours.Clear();
        allContours.Add(outerPoints);
        allContours.AddRange(holePoints);
        long mergedVertexCount = outer.Length + holes.Sum(hole => (long)hole.Length + 2);
        if (mergedVertexCount > 256) return false;

        var merged = outer.ToList();
        var bridgeContours = new List<Vector2[]>();
        // Bridge the rightmost holes first. Visible shortest bridges avoid
        // crossing any unmerged contour and keep the resulting weakly-simple
        // polygon suitable for ear clipping.
        var orderedHoles = Enumerable.Range(0, holes.Length)
            .OrderByDescending(index => holePoints[index].Max(point => point.X)).ToArray();
        foreach (int holeIndex in orderedHoles)
        {
            int[] hole = holes[holeIndex];
            var holeContour = holePoints[holeIndex];
            int bridgeOuter = -1, bridgeHole = -1;
            double nearest = double.PositiveInfinity;
            for (int oi = 0; oi < merged.Count; oi++)
            {
                Vector2 start = Project(merged[oi]);
                for (int hi = 0; hi < hole.Length; hi++)
                {
                    Vector2 end = holeContour[hi];
                    double distance = start.DistanceSquaredTo(end);
                    if (!double.IsFinite(distance) || distance <= 1e-16 || distance >= nearest) continue;
                    bool crosses = false;
                    foreach (var contour in allContours)
                        if (CrossesContour(start, end, contour)) { crosses = true; break; }
                    if (!crosses && bridgeContours.Any(bridge => CrossesContour(start, end, bridge))) crosses = true;
                    if (crosses) continue;
                    Vector2 midpoint = (start + end) * .5f;
                    if (!Geometry2D.IsPointInPolygon(midpoint, outerPoints) ||
                        holePoints.Any(points => Geometry2D.IsPointInPolygon(midpoint, points))) continue;
                    nearest = distance; bridgeOuter = oi; bridgeHole = hi;
                }
            }
            if (bridgeOuter < 0 || bridgeHole < 0) return false;
            bridgeContours.Add(new[] { Project(merged[bridgeOuter]), holeContour[bridgeHole] });
            var spliced = new List<int>(merged.Count + hole.Length + 2);
            spliced.AddRange(merged.Take(bridgeOuter + 1));
            for (int offset = 0; offset < hole.Length; offset++)
                spliced.Add(hole[(bridgeHole + offset) % hole.Length]);
            spliced.Add(hole[bridgeHole]);
            spliced.Add(merged[bridgeOuter]);
            spliced.AddRange(merged.Skip(bridgeOuter + 1));
            merged = spliced;
        }

        var polygon = new List<int>(merged);
        // Ear clipping is quadratic in the contour size. Refuse pathological
        // cuts before doing interactive work that could stall the viewport.
        if (polygon.Count > 256) return false;
        var triangles = new List<int[]>(Math.Max(1, polygon.Count - 2));
        float extentX = outerPoints.Max(point => point.X) - outerPoints.Min(point => point.X);
        float extentY = outerPoints.Max(point => point.Y) - outerPoints.Min(point => point.Y);
        double scaleArea = Math.Max((double)extentX * extentX, (double)extentY * extentY);
        double expectedArea = Math.Abs(SignedArea(outerPoints)) - holePoints.Sum(points => Math.Abs(SignedArea(points)));
        if (!double.IsFinite(expectedArea) || !double.IsFinite(scaleArea) || scaleArea <= 0 || expectedArea <= scaleArea * 1e-12) return false;
        double epsilon = scaleArea * 1e-12;
        double Cross(Vector2 a, Vector2 b, Vector2 c) => (double)(b.X - a.X) * (c.Y - a.Y) - (double)(b.Y - a.Y) * (c.X - a.X);
        bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            double ab = Cross(a, b, p), bc = Cross(b, c, p), ca = Cross(c, a, p);
            return ab >= -epsilon && bc >= -epsilon && ca >= -epsilon;
        }
        int remainingGuard = polygon.Count * polygon.Count;
        while (polygon.Count > 3 && remainingGuard-- > 0)
        {
            bool clipped = false;
            for (int index = 0; index < polygon.Count; index++)
            {
                int previousIndex = (index + polygon.Count - 1) % polygon.Count;
                int nextIndex = (index + 1) % polygon.Count;
                int aIndex = polygon[previousIndex], bIndex = polygon[index], cIndex = polygon[nextIndex];
                if (aIndex == bIndex || bIndex == cIndex || cIndex == aIndex) continue;
                Vector2 a = Project(aIndex), b = Project(bIndex), c = Project(cIndex);
                if (Cross(a, b, c) <= epsilon) continue;
                bool contains = false;
                for (int other = 0; other < polygon.Count; other++)
                {
                    if (other == previousIndex || other == index || other == nextIndex) continue;
                    Vector2 p = Project(polygon[other]);
                    if (p.DistanceSquaredTo(a) <= 1e-16f || p.DistanceSquaredTo(b) <= 1e-16f || p.DistanceSquaredTo(c) <= 1e-16f) continue;
                    if (PointInTriangle(p, a, b, c)) { contains = true; break; }
                }
                if (contains) continue;
                bool diagonalCrosses = false;
                for (int edge = 0; edge < polygon.Count; edge++)
                {
                    int edgeNext = (edge + 1) % polygon.Count;
                    if (edge == previousIndex || edgeNext == previousIndex || edge == nextIndex || edgeNext == nextIndex) continue;
                    Vector2 p = Project(polygon[edge]), q = Project(polygon[edgeNext]);
                    if (OnSegment(p, a, c) || OnSegment(q, a, c)) continue;
                    if (Geometry2D.SegmentIntersectsSegment(a, c, p, q).VariantType != Variant.Type.Nil)
                    { diagonalCrosses = true; break; }
                }
                if (diagonalCrosses) continue;
                triangles.Add(new[] { aIndex, bIndex, cIndex });
                polygon.RemoveAt(index);
                clipped = true;
                break;
            }
            if (!clipped) return false;
        }
        if (polygon.Count != 3 || Math.Abs(Cross(Project(polygon[0]), Project(polygon[1]), Project(polygon[2]))) <= epsilon) return false;
        triangles.Add(polygon.ToArray());

        double coveredArea = 0;
        foreach (int[] triangle in triangles)
        {
            var points = triangle.Select(Project).ToArray();
            double area = Math.Abs(SignedArea(points));
            if (!double.IsFinite(area) || area <= expectedArea * 1e-12) return false;
            var center = (points[0] + points[1] + points[2]) / 3f;
            if (!Geometry2D.IsPointInPolygon(center, outerPoints) || holePoints.Any(hole => Geometry2D.IsPointInPolygon(center, hole))) return false;
            for (int edge = 0; edge < 3; edge++)
            {
                Vector2 a = points[edge], b = points[(edge + 1) % 3];
                if (allContours.Any(contour => CrossesContour(a, b, contour))) return false;
            }
            coveredArea += area;
        }
        if (!double.IsFinite(coveredArea) || Math.Abs(coveredArea - expectedArea) > expectedArea * 1e-4 + scaleArea * 1e-7) return false;
        var restoredTriangles = new List<int[]>(triangles.Count);
        foreach (int[] triangle in triangles)
        {
            var boundary = new List<int>();
            for (int edge = 0; edge < 3; edge++)
            {
                int a = triangle[edge], b = triangle[(edge + 1) % 3];
                boundary.Add(a);
                if (boundarySpans.TryGetValue((a, b), out int[] span)) boundary.AddRange(span);
            }
            if (boundary.Count == 3)
            {
                restoredTriangles.Add(triangle);
                continue;
            }
            // Subdivide the triangle as a fan around an interior point. This
            // supports extra samples on two or even three boundary edges
            // without creating overlapping fans or leaving unmatched edges.
            int center = mesh.Points.Count;
            mesh.Points.Add((mesh.Points[triangle[0]] + mesh.Points[triangle[1]] + mesh.Points[triangle[2]]) / 3f);
            for (int i = 0; i < boundary.Count; i++)
                restoredTriangles.Add(new[] { boundary[i], boundary[(i + 1) % boundary.Count], center });
        }
        var boundaryColors=BoundaryColors(mesh,new[]{outer}.Concat(holes),out int capMaterial);
        Color averageColor=boundaryColors.Count>0
            ?boundaryColors.Values.Aggregate((first,second)=>first+second)/boundaryColors.Count:Colors.White;
        float capMinX=outerPoints.Min(point=>point.X),capMinY=outerPoints.Min(point=>point.Y);
        float capWidth=Math.Max(1e-8f,outerPoints.Max(point=>point.X)-capMinX);
        float capHeight=Math.Max(1e-8f,outerPoints.Max(point=>point.Y)-capMinY);
        Vector2 CapUv(int vertex)
        {
            Vector2 point=Project(vertex);
            return new Vector2((point.X-capMinX)/capWidth,(point.Y-capMinY)/capHeight);
        }
        foreach (int[] triangle in restoredTriangles)
        {
            if (Normal(mesh.Points, triangle).Dot(normal) < 0) Array.Reverse(triangle);
            Vector3[]? capNormals=preserveCustomNormals
                ?Enumerable.Repeat(Normal(mesh.Points,triangle),triangle.Length).ToArray():null;
            Vector2[] capUv=triangle.Select(CapUv).ToArray();
            mesh.AddFace(triangle,capUv,capMaterial,normals:capNormals,
                colors:triangle.Select(vertex=>boundaryColors.GetValueOrDefault(vertex,averageColor)).ToArray());
        }
        return true;
    }
    private static bool Convex(ModelMeshOperations.Snapshot mesh)
    {for(int f=0;f<mesh.Faces.Length;f++){Vector3 n=mesh.Normal(f);float d=n.Dot(mesh.Center(f));foreach(Vector3 point in mesh.Vertices)if(n.Dot(point)>d+.0001)return false;}return true;}
    public bool convex(Resource mesh)=>Convex(new ModelMeshOperations.Snapshot(mesh));
    private sealed record Plane(Vector3 Normal,double Distance,int Material,int Face,int SourceEdge=-1);

    private static float BevelProfile(float t, double profile)
    {
        float exponent = Mathf.Lerp(2.5f, .4f, Mathf.Clamp((float)profile, 0, 1));
        float a = Mathf.Pow(Mathf.Clamp(t, 0, 1), exponent);
        float b = Mathf.Pow(1 - Mathf.Clamp(t, 0, 1), exponent);
        return a + b > 1e-8f ? a / (a + b) : t;
    }

    private static Resource? PatchBevelCornerGaps(Resource beveled, ModelMeshOperations.Snapshot original,
        Vector3[] corners, float width)
    {
        if (corners.Length == 0) return beveled;
        var topology = new Topology(new ModelMeshOperations.Snapshot(beveled));
        bool preserveCustomNormals=original.CornerNormals.Any(values=>values.Any(value=>value.IsFinite()&&!value.IsZeroApprox()));
        var boundary = Edges(topology.Faces.ToArray()).Where(edge => edge.Faces.Count == 1).ToArray();
        var adjacency = new Dictionary<int, List<int>>();
        var adjacentFaces = new Dictionary<int, HashSet<int>>();
        foreach (var edge in boundary)
        {
            if (!adjacency.TryGetValue(edge.A, out var first)) adjacency[edge.A] = first = new List<int>();
            if (!adjacency.TryGetValue(edge.B, out var second)) adjacency[edge.B] = second = new List<int>();
            first.Add(edge.B); second.Add(edge.A);
            if (!adjacentFaces.TryGetValue(edge.A, out var firstFaces)) adjacentFaces[edge.A] = firstFaces = new HashSet<int>();
            if (!adjacentFaces.TryGetValue(edge.B, out var secondFaces)) adjacentFaces[edge.B] = secondFaces = new HashSet<int>();
            foreach (int face in edge.Faces) { firstFaces.Add(face); secondFaces.Add(face); }
        }
        if (adjacency.Count == 0) return beveled;
        Color BoundaryColor(int vertex)
        {
            if (!adjacentFaces.TryGetValue(vertex, out var faces) || faces.Count == 0) return Colors.White;
            var colors = faces.Select(face => topology.SampleSourceColors(face, new[] { vertex })[0]).ToArray();
            return colors.Aggregate((first, second) => first + second) / colors.Length;
        }

        var originalEdges = Edges(original.Faces).Where(edge => edge.Faces.Count == 1)
            .Select(edge => (original.Vertices[edge.A], original.Vertices[edge.B])).ToArray();
        Vector3 ClosestOnSegment(Vector3 point, Vector3 start, Vector3 end)
        {
            Vector3 segment = end - start;
            float lengthSquared = segment.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared <= 1e-20f) return start;
            return start + segment * Mathf.Clamp((point - start).Dot(segment) / lengthSquared, 0, 1);
        }
        var visited = new HashSet<int>();
        bool changed = false;
        foreach (int start in adjacency.Keys)
        {
            if (visited.Contains(start)) continue;
            var component = new HashSet<int>();
            var pending = new Queue<int>(); pending.Enqueue(start);
            while (pending.Count > 0)
            {
                int vertex = pending.Dequeue();
                if (!component.Add(vertex)) continue;
                foreach (int neighbor in adjacency[vertex]) pending.Enqueue(neighbor);
            }
            visited.UnionWith(component);
            if (component.Any(vertex => adjacency[vertex].Count != 2)) continue;
            var loop = new List<int> { start };
            int previous = -1, current = start;
            bool closed = false;
            for (int guard = 0; guard <= component.Count; guard++)
            {
                var neighbors = adjacency[current];
                int next = neighbors[0] == previous ? neighbors[1] : neighbors[0];
                if (next == start) { closed = true; break; }
                if (!component.Contains(next) || loop.Contains(next) || loop.Count >= 128) { loop.Clear(); break; }
                loop.Add(next); previous = current; current = next;
            }
            if (!closed || loop.Count < 3) continue;

            bool nearCorner = corners.Any(corner => loop.All(vertex => topology.Points[vertex].DistanceTo(corner) <= width * 3.25f + 1e-5f));
            if (!nearCorner) continue;
            // Beveling can split an original open edge, so checking for exact
            // endpoint equality is insufficient. Reject loops that still lie
            // within the bevel footprint of any original open boundary.
            bool sourceBoundary = originalEdges.Any(edge => loop.Any(vertex =>
                topology.Points[vertex].DistanceTo(ClosestOnSegment(topology.Points[vertex], edge.Item1, edge.Item2)) <= width * 1.25f + 1e-5f));
            if (sourceBoundary) continue;

            Vector3 normal = Vector3.Zero;
            int material = 0;
            var materialCounts = new Dictionary<int, int>();
            foreach (int vertex in loop)
            foreach (var edge in boundary.Where(edge => edge.A == vertex || edge.B == vertex))
            {
                int face = edge.Faces[0];
                normal += Normal(topology.Points, topology.Faces[face]);
                int faceMaterial = topology.Materials[face];
                materialCounts[faceMaterial] = materialCounts.GetValueOrDefault(faceMaterial) + 1;
            }
            if (normal.IsZeroApprox() || !normal.IsFinite()) continue;
            normal = normal.Normalized();
            material = materialCounts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).First().Key;
            Vector3 axis = Mathf.Abs(normal.Y) < .9f ? Vector3.Up : Vector3.Right;
            Vector3 u = normal.Cross(axis).Normalized(), v = normal.Cross(u).Normalized();
            Vector2 Project(int vertex) => new(topology.Points[vertex].Dot(u), topology.Points[vertex].Dot(v));
            var contour = loop.Select(Project).ToArray();
            Vector2 center2 = contour.Aggregate(Vector2.Zero, (sum, point) => sum + point) / contour.Length;
            if (!Geometry2D.IsPointInPolygon(center2, contour)) continue;
            float turnSign = 0; bool convex = true;
            for (int index = 0; index < contour.Length; index++)
            {
                Vector2 first = contour[(index + 1) % contour.Length] - contour[index];
                Vector2 second = contour[(index + 2) % contour.Length] - contour[(index + 1) % contour.Length];
                float turn = first.Cross(second);
                if (Mathf.Abs(turn) <= 1e-7f) continue;
                if (turnSign == 0) turnSign = Mathf.Sign(turn);
                else if (Mathf.Sign(turn) != turnSign) { convex = false; break; }
            }
            for (int edge = 0; convex && edge < contour.Length; edge++)
            for (int other = edge + 1; other < contour.Length; other++)
            {
                if (other == edge + 1 || edge == 0 && other == contour.Length - 1) continue;
                if (Geometry2D.SegmentIntersectsSegment(contour[edge], contour[(edge + 1) % contour.Length],
                    contour[other], contour[(other + 1) % contour.Length]).VariantType != Variant.Type.Nil)
                { convex = false; break; }
            }
            if (!convex || turnSign == 0) continue;
            Color centerColor = loop.Select(BoundaryColor).Aggregate((first, second) => first + second) / loop.Count;
            int center = topology.Points.Count;
            topology.Points.Add(loop.Aggregate(Vector3.Zero, (sum, vertex) => sum + topology.Points[vertex]) / loop.Count);
            bool valid = true;
            for (int index = 0; index < loop.Count; index++)
            {
                int a = loop[index], b = loop[(index + 1) % loop.Count];
                Vector2 triangleCenter = (Project(a) + Project(b) + center2) / 3f;
                var face = new[] { a, b, center };
                Vector3 triangleNormal = Normal(topology.Points, face);
                if (!Geometry2D.IsPointInPolygon(triangleCenter, contour) || triangleNormal.IsZeroApprox() || !triangleNormal.IsFinite())
                { valid = false; break; }
                if (triangleNormal.Dot(normal) < 0) Array.Reverse(face);
                Vector3[]? faceNormals=preserveCustomNormals
                    ?Enumerable.Repeat(Normal(topology.Points,face),face.Length).ToArray():null;
                topology.AddFace(face, material: material,normals:faceNormals,colors:face.Select(vertex=>adjacentFaces.ContainsKey(vertex)
                    ?BoundaryColor(vertex):centerColor).ToArray());
            }
            if (!valid)
            {
                // Discard the partially created patch; the caller will reject
                // the unpatched bevel if validation still finds the gap.
                return beveled;
            }
            changed = true;
        }
        if(!changed)return beveled;
        using var patched=topology.Build();
        return Compact(new ModelMeshOperations.Snapshot(patched),null);
    }

    private Resource? BevelSelectedEdge(ModelMeshOperations.Snapshot source, Edge edge, double width, int segments, double profile)
    {
        if (!double.IsFinite(width) || width <= 0 || edge.Faces.Count is < 1 or > 2) return null;
        bool preserveCustomNormals=source.CornerNormals.Any(values=>values.Any(value=>value.IsFinite()&&!value.IsZeroApprox()));
        var faces = edge.Faces.ToArray(); var inward = new Vector3[faces.Length]; float safeWidth = (float)width;
        bool sourceSeam = false;
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
            if (EdgeKey(source.UvSeams[index], source.UvSeams[index + 1]) == EdgeKey(edge.A, edge.B))
            { sourceSeam = true; break; }
        bool sourceHard=false;
        for(int index=0;index+1<source.HardEdges.Length;index+=2)
            if(EdgeKey(source.HardEdges[index],source.HardEdges[index+1])==EdgeKey(edge.A,edge.B))
            {sourceHard=true;break;}
        int[] Directed(int faceIndex)
        {
            var face = source.Faces[faceIndex]; int corner = Array.IndexOf(face, edge.A);
            if (corner < 0 || face[(corner + 1) % face.Length] != edge.B) corner = Array.IndexOf(face, edge.B);
            if (corner < 0) return Array.Empty<int>();
            return new[] { corner, (corner + 1) % face.Length };
        }
        for (int side = 0; side < faces.Length; side++)
        {
            int[] directed = Directed(faces[side]); if (directed.Length == 0) return null;
            var face = source.Faces[faces[side]]; int a = face[directed[0]], b = face[directed[1]];
            Vector3 tangent = (source.Vertices[b] - source.Vertices[a]).Normalized();
            inward[side] = source.Normal(faces[side]).Cross(tangent).Normalized();
            if (tangent.IsZeroApprox() || inward[side].IsZeroApprox() || !inward[side].IsFinite()) return null;
            int previous = (directed[0] + face.Length - 1) % face.Length, after = (directed[1] + 1) % face.Length;
            safeWidth = Math.Min(safeWidth, .45f * Math.Min(source.Vertices[a].DistanceTo(source.Vertices[b]), source.Vertices[a].DistanceTo(source.Vertices[face[previous]])));
            safeWidth = Math.Min(safeWidth, .45f * Math.Min(source.Vertices[a].DistanceTo(source.Vertices[b]), source.Vertices[b].DistanceTo(source.Vertices[face[after]])));
        }
        if (!float.IsFinite(safeWidth) || safeWidth <= 0) return null;

        var result = new Topology(source);
        var offsets = new Dictionary<(int Face, int Vertex), int>();
        var pinOffsets = new int[source.Faces.Length];
        for (int face = 1; face < pinOffsets.Length; face++)
            pinOffsets[face] = pinOffsets[face - 1] + source.Faces[face - 1].Length;
        byte PinAt(int face, int vertex)
        {
            int corner = Array.IndexOf(source.Faces[face], vertex);
            int pin = corner >= 0 ? pinOffsets[face] + corner : -1;
            return (uint)pin < (uint)source.UvPins.Length ? source.UvPins[pin] : (byte)0;
        }
        Color CornerColor(int face,int vertex)
        {
            int corner=Array.IndexOf(source.Faces[face],vertex);
            return (uint)face<(uint)source.CornerColors.Length&&
                source.CornerColors[face].Length==source.Faces[face].Length&&corner>=0
                ?source.CornerColors[face][corner]:Colors.White;
        }
        Color EndpointColor(int vertex)=>faces.Select(face=>CornerColor(face,vertex))
            .Aggregate((first,second)=>first.Lerp(second,.5f));
        for (int side = 0; side < faces.Length; side++)
        foreach (int vertex in new[] { edge.A, edge.B })
        {
            int point = result.Points.Count;
            result.Points.Add(source.Vertices[vertex] + inward[side] * safeWidth);
            offsets[(faces[side], vertex)] = point;
        }
        var edges = Edges(source.Faces);
        for (int side = 0; side < faces.Length; side++)
        {
            int faceIndex = faces[side]; int[] face = source.Faces[faceIndex];
            int selectedCorner = Array.IndexOf(face, edge.A);
            if (selectedCorner < 0 || face[(selectedCorner + 1) % face.Length] != edge.B) selectedCorner = Array.IndexOf(face, edge.B);
            int selectedNext = (selectedCorner + 1) % face.Length;
            var replacement = new List<int>(); var uv = new List<Vector2>(); var pins = new List<byte>();
            for (int corner = 0; corner < face.Length; corner++)
            {
                int vertex = face[corner]; byte pin = PinAt(faceIndex, vertex); bool isStart = corner == selectedCorner, isEnd = corner == selectedNext;
                if (isStart)
                {
                    replacement.Add(vertex); uv.Add(source.Uv[faceIndex][corner]); pins.Add(pin);
                    int offset = offsets[(faceIndex, vertex)]; replacement.Add(offset); uv.Add(source.UvAt(faceIndex, result.Points[offset])); pins.Add(pin);
                }
                else if (isEnd)
                {
                    int offset = offsets[(faceIndex, vertex)]; replacement.Add(offset); uv.Add(source.UvAt(faceIndex, result.Points[offset])); pins.Add(pin);
                    replacement.Add(vertex); uv.Add(source.Uv[faceIndex][corner]); pins.Add(pin);
                }
                else { replacement.Add(vertex); uv.Add(source.Uv[faceIndex][corner]); pins.Add(pin); }
            }
            int[] replacementFace=replacement.ToArray();
            result.SetFace(faceIndex, replacementFace, uv.ToArray(), normalSourceFace: faceIndex, pins: pins.ToArray(),
                colors:result.SampleSourceColors(faceIndex,replacementFace));
        }

        Vector3 edgeDirection = (source.Vertices[edge.B] - source.Vertices[edge.A]).Normalized();
        var ringA = new int[segments + 1]; var ringB = new int[segments + 1];
        for (int segment = 0; segment <= segments; segment++)
        {
                float t = segment / (float)segments, shaped = BevelProfile(t, profile);
            if (segment == 0) { ringA[segment] = offsets[(faces[0], edge.A)]; ringB[segment] = offsets[(faces[0], edge.B)]; }
            else if (segment == segments && faces.Length == 2) { ringA[segment] = offsets[(faces[1], edge.A)]; ringB[segment] = offsets[(faces[1], edge.B)]; }
            else if (segment == segments) { ringA[segment] = edge.A; ringB[segment] = edge.B; }
            else
            {
                Vector3 direction = faces.Length == 1 ? inward[0] * (1 - shaped) : inward[0].Slerp(inward[1], shaped).Normalized();
                if (direction.IsZeroApprox() || !direction.IsFinite()) direction = inward[0].Lerp(faces.Length == 2 ? inward[1] : Vector3.Zero, shaped).Normalized();
                if (direction.IsZeroApprox() || !direction.IsFinite()) return null;
                float radius=safeWidth;
                if(faces.Length==2)
                {
                    // Match the convex path's superellipse profile while
                    // keeping both endpoints exactly on their offset faces.
                    Vector3 middle=(inward[0]+inward[1]).Normalized();
                    Vector3 side=(inward[0]-inward[1]).Normalized();
                    double supportPower=profile<.5?1.1+profile*1.8:2+(profile-.5)*4;
                    double radialPower=supportPower/(supportPower-1);
                    double Norm(Vector3 vector)=>Math.Pow(
                        Math.Pow(Math.Abs(vector.Dot(middle)),radialPower)+
                        Math.Pow(Math.Abs(vector.Dot(side)),radialPower),1/radialPower);
                    double length=Norm(direction);
                    if(!middle.IsZeroApprox()&&!side.IsZeroApprox()&&length>1e-12)
                        radius=(float)(safeWidth*Norm(inward[0])/length);
                }
                Vector3 a = source.Vertices[edge.A] + direction * radius, b = source.Vertices[edge.B] + direction * radius;
                ringA[segment] = result.Points.Count; result.Points.Add(a);
                ringB[segment] = result.Points.Count; result.Points.Add(b);
            }
        }
        var normalA = source.Normal(faces[0]); var normalB = faces.Length == 2 ? source.Normal(faces[1]) : normalA;
        Vector3 desired = faces.Length == 2 ? (normalA + normalB).Normalized() : edgeDirection.Cross(normalA).Normalized();
        if (desired.IsZeroApprox()) desired = normalA;
        Vector2 BlendUv(Vector3 point, float t) => source.UvAt(faces[0], point).Lerp(source.UvAt(faces.Length == 2 ? faces[1] : faces[0], point), t);
        for (int segment = 0; segment < segments; segment++)
        {
            // The profile changes the angular position of each ring. Use the
            // same parameter for its UV blend so the texture follows that
            // ring instead of stretching as the profile is adjusted.
            float t0=BevelProfile(segment/(float)segments,profile);
            float t1=BevelProfile((segment+1)/(float)segments,profile);
            int[] quad = { ringA[segment], ringB[segment], ringB[segment + 1], ringA[segment + 1] };
            Vector2[] uv = { BlendUv(result.Points[quad[0]], t0), BlendUv(result.Points[quad[1]], t0), BlendUv(result.Points[quad[2]], t1), BlendUv(result.Points[quad[3]], t1) };
            int startFace = faces[0], endFace = faces.Length == 2 ? faces[1] : faces[0];
            byte[] pins =
            {
                segment == 0 ? PinAt(startFace, edge.A) : (byte)0,
                segment == 0 ? PinAt(startFace, edge.B) : (byte)0,
                segment == segments - 1 ? PinAt(endFace, edge.B) : (byte)0,
                segment == segments - 1 ? PinAt(endFace, edge.A) : (byte)0
            };
            Color firstA=CornerColor(startFace,edge.A),firstB=CornerColor(startFace,edge.B);
            Color lastA=CornerColor(endFace,edge.A),lastB=CornerColor(endFace,edge.B);
            Color[] colors={firstA.Lerp(lastA,t0),firstB.Lerp(lastB,t0),firstB.Lerp(lastB,t1),firstA.Lerp(lastA,t1)};
            if (Normal(result.Points, quad).Dot(desired) < 0)
            { Array.Reverse(quad); Array.Reverse(uv); Array.Reverse(pins); Array.Reverse(colors); }
            Vector3[]? wallNormals=preserveCustomNormals
                ?Enumerable.Repeat(Normal(result.Points,quad),quad.Length).ToArray():null;
            result.AddFace(quad, uv, source.Materials[faces[0]], normals:wallNormals,pins: pins,colors:colors);
        }
        if (sourceSeam)
        {
            // The authored seam ran along the edge being replaced. Carry it to
            // both sides of the generated bevel strip so the new chart does not
            // silently weld to either neighboring face in the UV editor.
            result.MarkUvSeam(ringA[0], ringB[0]);
            result.MarkUvSeam(ringA[segments], ringB[segments]);
        }
        if(sourceHard)
        {
            // Preserve the authored crease on both boundaries of the newly
            // generated strip, just as the UV seam is preserved above.
            result.MarkHard(ringA[0],ringB[0]);
            result.MarkHard(ringA[segments],ringB[segments]);
        }
        if (faces.Length == 2)
        {
            foreach ((int vertex, Vector3 outward) in new[] { (edge.A, -edgeDirection), (edge.B, edgeDirection) })
            {
                // The end cap must follow every generated strip endpoint.
                // A triangle joining only the first and last offsets leaves
                // every intermediate strip edge open on multi-segment bevels.
                var ring=vertex==edge.A?ringA:ringB;
                int[] cap=new[]{vertex}.Concat(ring).ToArray();
                var capUv=new Vector2[cap.Length];var capColors=new Color[cap.Length];var capPins=new byte[cap.Length];
                capUv[0]=source.UvAt(faces[0],result.Points[vertex]);
                capColors[0]=EndpointColor(vertex);
                capPins[0]=Math.Max(PinAt(faces[0],vertex),PinAt(faces[1],vertex));
                for(int segment=0;segment<=segments;segment++)
                {
                    float t=BevelProfile(segment/(float)segments,profile);
                    capUv[segment+1]=BlendUv(result.Points[ring[segment]],t);
                    capColors[segment+1]=CornerColor(faces[0],vertex).Lerp(CornerColor(faces[1],vertex),t);
                    capPins[segment+1]=segment==0?PinAt(faces[0],vertex):
                        segment==segments?PinAt(faces[1],vertex):(byte)0;
                }
                Vector3 normal=Normal(result.Points,cap);
                if(normal.Dot(outward)<0)
                {Array.Reverse(cap);Array.Reverse(capUv);Array.Reverse(capPins);Array.Reverse(capColors);}
                Vector3[]? capNormals=preserveCustomNormals
                    ?Enumerable.Repeat(Normal(result.Points,cap),cap.Length).ToArray():null;
                result.AddFace(cap, capUv, source.Materials[faces[0]], pins: capPins,
                    normals:capNormals,colors:capColors);
            }
        }
        using var built=result.Build();
        return compact(built);
    }

    public Resource? bevel(Resource mesh,int[] selectedEdges,double width,int segments=1,double profile=.5)
    {
        if (!double.IsFinite(width) || width <= 0 || !double.IsFinite(profile)) return null;
        if (selectedEdges == null) return null;
        selectedEdges = selectedEdges.Distinct().OrderBy(index => index).ToArray();
        profile = Math.Clamp(profile, 0, 1);
        segments=Math.Clamp(segments,1,16);
        // Reject malformed or excessive inputs before constructing edge
        // adjacency or evaluating normals. The source is never mutated.
        if(mesh is KiwiModelMesh native&&(native.vertices.Length>100000||native.faces.Count>100000||
            native.faces.Sum(face=>(long)face.Length)>300000))return null;
        using(var inputValidator=new ModelMeshOperations())
            if(inputValidator.validate(mesh,false).Length>0)return null;
        var source=new ModelMeshOperations.Snapshot(mesh);var edges=Edges(source.Faces);
        if(selectedEdges.Any(index=>index<0||index>=edges.Count))return null;
        Resource? Validated(Resource? candidate)
        {
            if (candidate == null) return null;
            using var validator = new ModelMeshOperations();
            bool closedSource=edges.All(edge=>edge.Faces.Count==2);
            bool valid=validator.validate(candidate,true).Length==0;
            if(valid&&closedSource)
            {
                var output=new ModelMeshOperations.Snapshot(candidate);
                valid=Edges(output.Faces).All(edge=>edge.Faces.Count==2);
            }
            if(valid)return candidate;
            candidate.Dispose();return null;
        }
        // The convex solver intersects all plane triples and has a strict
        // plane budget. Route larger profiles to the bounded sequential path
        // rather than rejecting them after constructing the full plane set.
        int estimatedPlanes=source.Faces.Length;
        foreach(int edgeIndex in selectedEdges.Length==0?Enumerable.Range(0,edges.Count):selectedEdges)
        {
            var edge=edges[edgeIndex];
            if(edge.Faces.Count==2&&source.Normal(edge.Faces[0]).Dot(source.Normal(edge.Faces[1]))<=.999f)
                estimatedPlanes+=segments;
            if(estimatedPlanes>64)break;
        }
        if(estimatedPlanes>64||!Convex(source))
        {
            // In object mode an empty selection means all edges, just as it
            // does for convex meshes. Bound the sequential path so a dense
            // mesh cannot trigger an unbounded interactive operation.
            if(selectedEdges.Length==0)
            {
                // Triangulated surfaces contain internal coplanar diagonals;
                // beveling those is meaningless and can invalidate the whole
                // operation. Keep boundaries and genuinely angled edges.
                selectedEdges=Enumerable.Range(0,edges.Count).Where(index=>
                    edges[index].Faces.Count!=2||source.Normal(edges[index].Faces[0]).Dot(
                        source.Normal(edges[index].Faces[1]))<.9999f).ToArray();
                if(selectedEdges.Length==0||selectedEdges.Length>256)return null;
            }
            else
            {
                // A face selection can include coplanar triangulation edges
                // alongside actual corners. Treat them the same way as the
                // whole-object path instead of failing the complete edit.
                selectedEdges=selectedEdges.Where(index=>edges[index].Faces.Count!=2||
                    source.Normal(edges[index].Faces[0]).Dot(source.Normal(edges[index].Faces[1]))<.9999f).ToArray();
                if(selectedEdges.Length==0||selectedEdges.Length>256)return null;
            }
            // Attempt shared-corner selections as well as disjoint edges. Each
            // edge resolves against the current compacted topology; ambiguous
            // endpoints still fail closed, and the complete candidate must
            // pass manifold/mesh validation before it can be returned.
            var cornerCounts = selectedEdges.SelectMany(index => new[] { edges[index].A, edges[index].B })
                .GroupBy(vertex => vertex).Where(group => group.Count() > 1).Select(group => group.Key).ToArray();
            Vector3[] cornerPoints = cornerCounts.Select(vertex => source.Vertices[vertex]).ToArray();
            Resource? current = mesh;
            try
            {
                foreach (int edgeIndex in selectedEdges)
                {
                    var currentSnapshot = new ModelMeshOperations.Snapshot(current!);
                    Edge originalEdge = edges[edgeIndex];
                    Vector3 start = source.Vertices[originalEdge.A], end = source.Vertices[originalEdge.B];
                    int[] FindVertex(Vector3 point) => Enumerable.Range(0, currentSnapshot.Vertices.Length)
                        .Where(index => currentSnapshot.Vertices[index] == point).ToArray();
                    int[] first = FindVertex(start), second = FindVertex(end);
                    if (first.Length != 1 || second.Length != 1 || first[0] == second[0]) return null;
                    var currentEdges = Edges(currentSnapshot.Faces);
                    var match = currentEdges.FirstOrDefault(candidate => candidate.A == Math.Min(first[0], second[0]) &&
                        candidate.B == Math.Max(first[0], second[0]));
                    if (match == null) return null;
                    var next=BevelSelectedEdge(currentSnapshot,match,width,segments,profile);
                    if(!ReferenceEquals(current,mesh))current!.Dispose();
                    current=next;
                    if(current==null)return null;
                }
                var patched=PatchBevelCornerGaps(current!,source,cornerPoints,(float)width);
                if(!ReferenceEquals(patched,current)&&!ReferenceEquals(current,mesh))current!.Dispose();
                current=patched;
                var output=current;current=null;
                return Validated(output);
            }
            finally { if(current!=null&&!ReferenceEquals(current,mesh))current.Dispose(); }
        }
        // Fixed world-unit tolerances make narrow bevels larger than the
        // requested width or merge their planes into the original faces.
        // Keep the existing cap for ordinary edits and tighten it for small
        // widths; floating-point validation still rejects unrepresentable cuts.
        double planeTolerance=Math.Min(.00001,width*.001/(segments*segments));
        double faceTolerance=Math.Min(.00005,width*.002/(segments*segments));
        if(!double.IsFinite(planeTolerance)||planeTolerance<=0||planeTolerance>float.MaxValue)return null;
        float vertexStep=(float)Math.Min(.00001,width*.01);
        if(vertexStep<=0)return null;
        var planes=new List<Plane>();var unique=new HashSet<(Vector3,double)>();
        for(int f=0;f<source.Faces.Length;f++)
        {Vector3 n=source.Normal(f);double d=n.Dot(source.Center(f));var key=(n.Snapped(Vector3.One*.00001f),Math.Floor(d/planeTolerance+.5)*planeTolerance);if(unique.Add(key))planes.Add(new Plane(n,d,source.Materials[f],f));}
        var selected=new HashSet<int>(selectedEdges);
        for(int i=0;i<edges.Count;i++)
        {
            if(selected.Count>0&&!selected.Contains(i))continue;var edge=edges[i];if(edge.Faces.Count!=2)continue;Vector3 a=source.Normal(edge.Faces[0]),b=source.Normal(edge.Faces[1]);if(a.Dot(b)>.999)continue;
            for(int segment=0;segment<segments;segment++)
            {
                float t=BevelProfile((segment+.5f)/segments,profile);Vector3 n=a.Slerp(b,t).Normalized();
                if(n.IsZeroApprox()||!n.IsFinite())return null;
                // Each plane is tangent to the same rounded cross-section.
                // Equal offsets made the middle planes redundant, so a
                // three-segment bevel produced only two chamfer strips.
                double cosine=Math.Clamp(a.Dot(b),-.999999,.999999);
                double half=Math.Sqrt((1+cosine)*.5);
                // Use a convex superellipse support function for the cross
                // section. At 0.5 its exponent is 2 (the original circular
                // profile); lower and higher settings change the actual
                // shape rather than only redistributing the same segments.
                double factor=1;
                if(segments>1)
                {
                    double power=profile<.5?1.1+profile*1.8:2+(profile-.5)*4;
                    Vector3 bisector=(a+b).Normalized(),lateral=(a-b).Normalized();
                    double Support(Vector3 direction)
                    {
                        double x=Math.Abs(direction.Dot(bisector)),y=Math.Abs(direction.Dot(lateral));
                        return Math.Pow(Math.Pow(x,power)+Math.Pow(y,power),1/power);
                    }
                    double supportA=Support(a);
                    double offset=n.Dot(a+b)*supportA/(1+cosine)-Support(n);
                    double midpointOffset=2*half*supportA/(1+cosine)-Support(bisector);
                    if(!double.IsFinite(midpointOffset)||midpointOffset<=0)return null;
                    factor=Math.Clamp(offset/midpointOffset,0,1);
                }
                var origin=source.Vertices[edge.A];double originalDistance=(double)n.X*origin.X+(double)n.Y*origin.Y+(double)n.Z*origin.Z;
                planes.Add(new Plane(n,originalDistance-width*factor,source.Materials[edge.Faces[0]],-1,i));
            }
        }
        // Classify intersections before rounding them to Godot's float
        // vertices. Adjacent strips can be much closer than float dot-product
        // error at their world position even though their vertices are distinct.
        if(planes.Count>64)return null;var result=new Topology(source,true,false){Smooth=source.Smooth,ReconstructedVertexIndices=true};var lookup=new Dictionary<Vector3,int>();var exact=new List<(double X,double Y,double Z)>();
        for(int i=0;i<planes.Count;i++)for(int j=i+1;j<planes.Count;j++)for(int k=j+1;k<planes.Count;k++)
        {
            Vector3 a=planes[i].Normal,b=planes[j].Normal,c=planes[k].Normal;
            double x1=(double)b.Y*c.Z-(double)b.Z*c.Y,y1=(double)b.Z*c.X-(double)b.X*c.Z,z1=(double)b.X*c.Y-(double)b.Y*c.X;
            double x2=(double)c.Y*a.Z-(double)c.Z*a.Y,y2=(double)c.Z*a.X-(double)c.X*a.Z,z2=(double)c.X*a.Y-(double)c.Y*a.X;
            double x3=(double)a.Y*b.Z-(double)a.Z*b.Y,y3=(double)a.Z*b.X-(double)a.X*b.Z,z3=(double)a.X*b.Y-(double)a.Y*b.X;
            double determinant=a.X*x1+a.Y*y1+a.Z*z1;if(Math.Abs(determinant)<.000001)continue;
            double x=(x1*planes[i].Distance+x2*planes[j].Distance+x3*planes[k].Distance)/determinant;
            double y=(y1*planes[i].Distance+y2*planes[j].Distance+y3*planes[k].Distance)/determinant;
            double z=(z1*planes[i].Distance+z2*planes[j].Distance+z3*planes[k].Distance)/determinant;
            if(!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z))continue;
            if(planes.All(plane=>(double)plane.Normal.X*x+(double)plane.Normal.Y*y+(double)plane.Normal.Z*z<=plane.Distance+planeTolerance))
            {
                var point=new Vector3((float)x,(float)y,(float)z);
                if(!point.IsFinite())continue;
                var key=point.Snapped(Vector3.One*vertexStep);
                if(!lookup.ContainsKey(key)){lookup[key]=result.Points.Count;result.Points.Add(point);exact.Add((x,y,z));}
            }
        }
        var inheritedHard = MarkedEdges(source);
        var inheritedSeams = new HashSet<(int, int)>();
        for (int index = 0; index + 1 < source.UvSeams.Length; index += 2)
            inheritedSeams.Add(EdgeKey(source.UvSeams[index], source.UvSeams[index + 1]));
        var facePlanes = new List<Plane>();
        var sourcePinOffsets = new int[source.Faces.Length];
        for (int faceIndex = 1; faceIndex < sourcePinOffsets.Length; faceIndex++)
            sourcePinOffsets[faceIndex] = sourcePinOffsets[faceIndex - 1] + source.Faces[faceIndex - 1].Length;
        byte RebuiltPin(int sourceFace, Vector3 point)
        {
            int[] corners = source.Faces[sourceFace];
            int offset = sourcePinOffsets[sourceFace];
            for (int corner = 0; corner < corners.Length; corner++)
            {
                int next = (corner + 1) % corners.Length;
                int firstPin = offset + corner, secondPin = offset + next;
                Vector3 a = source.Vertices[corners[corner]], b = source.Vertices[corners[next]];
                Vector3 edge = b - a; double lengthSquared = (double)edge.X * edge.X + (double)edge.Y * edge.Y + (double)edge.Z * edge.Z;
                if (lengthSquared == 0 || !double.IsFinite(lengthSquared)) continue;
                Vector3 delta = point - a;
                double t = ((double)delta.X * edge.X + (double)delta.Y * edge.Y + (double)delta.Z * edge.Z) / lengthSquared;
                if (t < -1e-6 || t > 1.000001) continue;
                double dx = delta.X - edge.X * t, dy = delta.Y - edge.Y * t, dz = delta.Z - edge.Z * t;
                if (dx * dx + dy * dy + dz * dz > lengthSquared * 1e-12) continue;
                byte first = (uint)firstPin < (uint)source.UvPins.Length ? source.UvPins[firstPin] : (byte)0;
                byte second = (uint)secondPin < (uint)source.UvPins.Length ? source.UvPins[secondPin] : (byte)0;
                if (t <= 1e-6) return first;
                if (t >= 1 - 1e-6) return second;
                return first != 0 && second != 0 ? (byte)1 : (byte)0;
            }
            return 0;
        }
        bool preserveCustomNormals=source.CornerNormals.Any(normals=>normals.Any(normal=>normal.IsFinite()&&!normal.IsZeroApprox()));
        foreach(var plane in planes)
        {
            var indices=new List<int>();Vector3 center=Vector3.Zero;
            for(int i=0;i<result.Points.Count;i++){var p=exact[i];double distance=(double)plane.Normal.X*p.X+(double)plane.Normal.Y*p.Y+(double)plane.Normal.Z*p.Z-plane.Distance;if(Math.Abs(distance)<faceTolerance){indices.Add(i);center+=result.Points[i];}}
            if(indices.Count<3)continue;center/=indices.Count;Vector3 n=plane.Normal,u=n.Cross(Mathf.Abs(n.Y)<.9f?Vector3.Up:Vector3.Right).Normalized(),v=n.Cross(u);
            int[] face=indices.OrderByDescending(index=>Math.Atan2((result.Points[index]-center).Dot(v),(result.Points[index]-center).Dot(u))).ToArray();
            if(Normal(result.Points,face).Dot(n)<0)Array.Reverse(face);
            Vector2[]? coordinates=plane.Face>=0?face.Select(index=>source.UvAt(plane.Face,result.Points[index])).ToArray():null;
            byte[]? pins=plane.Face>=0?face.Select(index=>RebuiltPin(plane.Face,result.Points[index])).ToArray():null;
            Color[]? colors=plane.Face>=0?result.SampleSourceColors(plane.Face,face):null;
            if(plane.Face<0&&plane.SourceEdge>=0&&plane.SourceEdge<edges.Count)
            {
                var sourceEdge=edges[plane.SourceEdge];
                int[] adjacent=sourceEdge.Faces.Take(2).ToArray();
                if(adjacent.Length==2)
                {
                    int first=adjacent[0], second=adjacent[1];
                    Vector3 normalFirst=source.Normal(first),normalSecond=source.Normal(second);
                    Vector3 edgeOrigin=source.Vertices[sourceEdge.A];
                    float BlendAt(Vector3 point)
                    {
                        Vector3 displacement=point-edgeOrigin;
                        double firstDistance=Math.Max(0,-((double)normalFirst.X*displacement.X+(double)normalFirst.Y*displacement.Y+(double)normalFirst.Z*displacement.Z));
                        double secondDistance=Math.Max(0,-((double)normalSecond.X*displacement.X+(double)normalSecond.Y*displacement.Y+(double)normalSecond.Z*displacement.Z));
                        double total=firstDistance+secondDistance;
                        return total>0?(float)Math.Clamp(firstDistance/total,0,1):.5f;
                    }
                    coordinates=new Vector2[face.Length];colors=new Color[face.Length];pins=new byte[face.Length];
                    for(int corner=0;corner<face.Length;corner++)
                    {
                        Vector3 point=result.Points[face[corner]];float blend=BlendAt(point);
                        coordinates[corner]=source.UvAt(first,point).Lerp(source.UvAt(second,point),blend);
                        colors[corner]=result.SampleSourceColor(first,point).Lerp(result.SampleSourceColor(second,point),blend);
                        // A pin belongs to a source chart; interior strip
                        // corners remain unpinned until explicitly edited.
                        if(blend<=1e-5f)pins[corner]=RebuiltPin(first,point);
                        else if(blend>=1-1e-5f)pins[corner]=RebuiltPin(second,point);
                    }
                }
            }
            Vector3[]? generatedNormals=preserveCustomNormals&&plane.Face<0
                ?Enumerable.Repeat(plane.Normal.Normalized(),face.Length).ToArray():null;
            int added=result.AddFace(face,coordinates,plane.Material,normals:generatedNormals,
                normalSourceFace:plane.Face,pins:pins,colors:colors);
            // Keep the provenance of each emitted face so authored edge
            // marks can be placed on the two strip boundaries, rather than
            // on every intermediate segment of a rounded bevel.
            facePlanes.Add(plane);
        }
        var boundaryHard = new HashSet<(int, int)>();
        var boundarySeams = new HashSet<(int, int)>();
        foreach (var outputEdge in Edges(result.Faces.ToArray()))
        {
            if (outputEdge.Faces.Count != 2) continue;
            var first = facePlanes[outputEdge.Faces[0]];
            var second = facePlanes[outputEdge.Faces[1]];
            var strip = first.SourceEdge >= 0 ? first : second;
            var originalFace = first.SourceEdge >= 0 ? second : first;
            if (strip.SourceEdge < 0 || originalFace.Face < 0 ||
                strip.SourceEdge >= edges.Count) continue;
            var original = edges[strip.SourceEdge];
            if (!original.Faces.Contains(originalFace.Face)) continue;
            var key = EdgeKey(original.A, original.B);
            if (inheritedHard.Contains(key)) boundaryHard.Add(EdgeKey(outputEdge.A, outputEdge.B));
            if (inheritedSeams.Contains(key)) boundarySeams.Add(EdgeKey(outputEdge.A, outputEdge.B));
        }
        var beveled = (KiwiModelMesh)result.Build();
        if (source.HardEdges.Length > 0 || source.UvSeams.Length > 0)
        {
            var outputEdges = Edges(beveled.faces.ToArray());
            // Build cannot infer old edge identities after all vertices are
            // reconstructed: equal numeric indices can refer to new points.
            var marked = boundaryHard;
            var seamMarks = boundarySeams;
            foreach (var originalMark in inheritedHard.Union(inheritedSeams))
            {
                int a = originalMark.Item1, b = originalMark.Item2;
                if ((uint)a >= (uint)source.Vertices.Length || (uint)b >= (uint)source.Vertices.Length) continue;
                Vector3 start = source.Vertices[a], segment = source.Vertices[b] - start;
                float lengthSquared = segment.LengthSquared();
                if (!float.IsFinite(lengthSquared) || lengthSquared < 1e-12f) continue;
                bool OnSegment(Vector3 point)
                {
                    float t = (point - start).Dot(segment) / lengthSquared;
                    return t >= -1e-4f && t <= 1.0001f &&
                        point.DistanceSquaredTo(start + segment * Mathf.Clamp(t, 0, 1)) <= Math.Max(1e-10f, lengthSquared * 1e-8f);
                }
                foreach (var edge in outputEdges)
                    if (OnSegment(beveled.vertices[edge.A]) && OnSegment(beveled.vertices[edge.B]))
                    {
                        if (inheritedHard.Contains(originalMark)) marked.Add((edge.A, edge.B));
                        if (inheritedSeams.Contains(originalMark)) seamMarks.Add((edge.A, edge.B));
                    }
            }
            beveled.hard_edges = marked.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
                .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
            beveled.uv_seams = seamMarks.OrderBy(edge => edge.Item1).ThenBy(edge => edge.Item2)
                .SelectMany(edge => new[] { edge.Item1, edge.Item2 }).ToArray();
        }
        return Validated(beveled);
    }
}
