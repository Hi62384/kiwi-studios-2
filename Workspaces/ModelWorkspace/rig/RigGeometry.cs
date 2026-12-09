using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class RigGeometry : RefCounted
{
    public Godot.Collections.Dictionary geometry(Mesh source, Transform3D transform, RefCounted? cancellation = null)
    {
        bool Cancelled() => cancellation != null && cancellation.Call("is_cancelled").AsBool();
        Godot.Collections.Dictionary CancelledResult() => new() { ["valid"] = false, ["cancelled"] = true };
        Godot.Collections.Dictionary InvalidResult(string reason) => new() { ["valid"] = false, ["error"] = reason };
        int visited = 0;
        var points = new List<Vector3>(); var surfaces = new Godot.Collections.Array<int[]>();
        if (source.GetSurfaceCount() == 0) return InvalidResult("The mesh has no triangle surfaces.");
        bool finiteGeometry = RigBindingGeometry.ValidTransform(transform);
        if(!finiteGeometry)return InvalidResult("The mesh-to-rig transform is invalid or singular.");
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            using var arrays = source.SurfaceGetArrays(surface);
            if (arrays.Count != (int)Mesh.ArrayType.Max || arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array)
                return InvalidResult($"Surface {surface} has no valid vertex array.");
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            foreach (Vector3 local in vertices)
            {
                if ((++visited & 1023) == 0 && Cancelled()) return CancelledResult();
                Vector3 point = transform * local;
                if (!point.IsFinite()) { finiteGeometry = false; continue; }
                minX = Math.Min(minX, point.X); minY = Math.Min(minY, point.Y); minZ = Math.Min(minZ, point.Z);
                maxX = Math.Max(maxX, point.X); maxY = Math.Max(maxY, point.Y); maxZ = Math.Max(maxZ, point.Z);
            }
        }
        if(!finiteGeometry)return InvalidResult("The mesh contains non-finite vertex positions.");
        double extent = double.IsFinite(minX)
            ? Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ)) : 0;
        double tolerance = Math.Clamp(extent * 1e-5, 1e-30, 1e-3);
        double originX = double.IsFinite(minX) ? minX + (maxX - minX) * .5 : 0;
        double originY = double.IsFinite(minY) ? minY + (maxY - minY) * .5 : 0;
        double originZ = double.IsFinite(minZ) ? minZ + (maxZ - minZ) * .5 : 0;
        var lookup = new Dictionary<(long X, long Y, long Z), List<int>>();
        var exactLookup = new Dictionary<Vector3, int>();
        // Position clusters identify candidate seams, but do not themselves
        // establish connectivity: separate pieces may touch at one point.
        // Join duplicated vertices only when their triangles share an edge.
        var rawCoordinates=new List<int>();var parents=new List<int>();
        var edgeOwners=new Dictionary<(int A,int B),(int A,int B)>();
        int Root(int index)
        {
            while(parents[index]!=index){parents[index]=parents[parents[index]];index=parents[index];}
            return index;
        }
        void Join(int a,int b)
        {
            a=Root(a);b=Root(b);if(a!=b)parents[Math.Max(a,b)]=Math.Min(a,b);
        }
        double toleranceSquared = tolerance * tolerance;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            using var arrays = source.SurfaceGetArrays(surface);
            if (arrays.Count != (int)Mesh.ArrayType.Max || arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array)
                return InvalidResult($"Surface {surface} has no valid vertex array.");
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array(); var mapping = new int[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                if ((++visited & 1023) == 0 && Cancelled()) return CancelledResult();
                Vector3 point = transform * vertices[i];
                if (!point.IsFinite()) finiteGeometry = false;
                bool quantizable = point.IsFinite();
                double qx = quantizable ? Math.Floor(((double)point.X - originX) / tolerance) : 0;
                double qy = quantizable ? Math.Floor(((double)point.Y - originY) / tolerance) : 0;
                double qz = quantizable ? Math.Floor(((double)point.Z - originZ) / tolerance) : 0;
                quantizable &= double.IsFinite(qx) && double.IsFinite(qy) && double.IsFinite(qz) &&
                    Math.Abs(qx) <= 9e15 && Math.Abs(qy) <= 9e15 && Math.Abs(qz) <= 9e15;
                // Render meshes commonly repeat exactly the same corner in
                // several triangles. Reuse its spatial cluster immediately
                // instead of probing all 27 neighboring cells every time.
                int index=point.IsFinite()&&exactLookup.TryGetValue(point,out int known)?known:-1;
                if (index<0&&quantizable)
                {
                    long cx = (long)qx, cy = (long)qy, cz = (long)qz;
                    double nearestSquared = toleranceSquared;
                    for (int dz = -1; dz <= 1; dz++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var key = (cx + dx, cy + dy, cz + dz);
                        if (!lookup.TryGetValue(key, out var candidates)) continue;
                        foreach (int candidate in candidates)
                        {
                            double x = (double)point.X - points[candidate].X;
                            double y = (double)point.Y - points[candidate].Y;
                            double z = (double)point.Z - points[candidate].Z;
                            double squared = x * x + y * y + z * z;
                            if (squared <= nearestSquared && (index < 0 || squared < nearestSquared || candidate < index))
                            { nearestSquared = squared; index = candidate; }
                        }
                    }
                }
                if (index < 0)
                {
                    index = points.Count;
                    points.Add(point);
                    if (quantizable)
                    {
                        var key = ((long)qx, (long)qy, (long)qz);
                        if (!lookup.TryGetValue(key, out var candidates)) lookup[key] = candidates = new List<int>();
                        candidates.Add(index);
                    }
                }
                if(point.IsFinite())exactLookup[point]=index;
                mapping[i]=rawCoordinates.Count;rawCoordinates.Add(index);parents.Add(mapping[i]);
            }
            Variant indicesValue = arrays[(int)Mesh.ArrayType.Index]; int[] indices = indicesValue.VariantType == Variant.Type.Nil ? System.Array.Empty<int>() : indicesValue.AsInt32Array();
            int count = indices.Length > 0 ? indices.Length : vertices.Length;
            if (count % 3 != 0) return InvalidResult($"Surface {surface} has an incomplete triangle.");
            for (int offset = 0; offset < count - 2; offset += 3)
            {
                if ((++visited & 1023) == 0 && Cancelled()) return CancelledResult();
                for (int k = 0; k < 3; k++)
                {
                    int sourceA = indices.Length > 0 ? indices[offset + k] : offset + k;
                    int sourceB = indices.Length > 0 ? indices[offset + (k + 1) % 3] : offset + (k + 1) % 3;
                    if ((uint)sourceA >= (uint)mapping.Length || (uint)sourceB >= (uint)mapping.Length)
                        return InvalidResult($"Surface {surface} contains an out-of-range triangle index.");
                    int a=mapping[sourceA],b=mapping[sourceB];
                    int ca=rawCoordinates[a],cb=rawCoordinates[b];
                    if(ca==cb)continue;
                    bool ordered=ca<cb;var edge=ordered?(ca,cb):(cb,ca);
                    var aligned=ordered?(a,b):(b,a);
                    if(edgeOwners.TryGetValue(edge,out var prior)){Join(aligned.Item1,prior.A);Join(aligned.Item2,prior.B);}
                    else edgeOwners[edge]=(aligned.Item1,aligned.Item2);
                }
            }
            surfaces.Add(mapping);
        }
        var compactPoints=new List<Vector3>();var roots=new Dictionary<int,int>();var remap=new int[rawCoordinates.Count];
        for(int index=0;index<remap.Length;index++)
        {
            if((++visited&1023)==0&&Cancelled())return CancelledResult();
            int root=Root(index);
            if(!roots.TryGetValue(root,out int compact))
            {compact=compactPoints.Count;roots[root]=compact;compactPoints.Add(points[rawCoordinates[root]]);}
            remap[index]=compact;
        }
        for(int surface=0;surface<surfaces.Count;surface++)
        {
            var mapping=surfaces[surface];
            for(int index=0;index<mapping.Length;index++)
            {
                if((++visited&1023)==0&&Cancelled())return CancelledResult();
                mapping[index]=remap[mapping[index]];
            }
            surfaces[surface]=mapping;
        }
        points=compactPoints;
        var neighbors=new List<List<int>>(points.Count);
        for(int index=0;index<points.Count;index++)neighbors.Add(new List<int>());
        // Every repeated geometric edge has already joined its endpoints,
        // so its first owner is sufficient to build the graph. Retaining all
        // triangle-edge copies would add a large temporary buffer on dense meshes.
        foreach(var edge in edgeOwners.Values)
        {
            if((++visited&1023)==0&&Cancelled())return CancelledResult();
            int a=remap[edge.A],b=remap[edge.B];if(a==b)continue;
            neighbors[a].Add(b);neighbors[b].Add(a);
        }
        var graph = new Godot.Collections.Array<int[]>();
        foreach (var adjacent in neighbors)
        {
            if ((++visited & 1023) == 0 && Cancelled()) return CancelledResult();
            adjacent.Sort();
            int unique = 0;
            for (int index = 0; index < adjacent.Count; index++)
                if (unique == 0 || adjacent[index] != adjacent[unique - 1]) adjacent[unique++] = adjacent[index];
            if (unique < adjacent.Count) adjacent.RemoveRange(unique, adjacent.Count - unique);
            graph.Add(adjacent.ToArray());
        }
        int[] islands = new int[points.Count]; System.Array.Fill(islands, -1); var groups = new Godot.Collections.Array<int[]>();
        for (int vertex = 0; vertex < points.Count; vertex++)
        {
            if ((++visited & 1023) == 0 && Cancelled()) return CancelledResult();
            if (islands[vertex] >= 0) continue;
            var members = new List<int> { vertex }; islands[vertex] = groups.Count;
            for (int cursor = 0; cursor < members.Count; cursor++)
            {
                if ((++visited & 1023) == 0 && Cancelled()) return CancelledResult();
                foreach (int other in neighbors[members[cursor]]) if (islands[other] < 0) { islands[other] = groups.Count; members.Add(other); }
            }
            groups.Add(members.ToArray());
        }
        double average = 0; int edgeCount = 0;
        for (int vertex = 0; vertex < neighbors.Count; vertex++)
        {
            if ((++visited & 1023) == 0 && Cancelled()) return CancelledResult();
            foreach (int other in neighbors[vertex])
                if (vertex < other)
                {
                    var a=points[vertex];var b=points[other];
                    double dx=(double)a.X-b.X,dy=(double)a.Y-b.Y,dz=(double)a.Z-b.Z;
                    average += Math.Sqrt(dx*dx+dy*dy+dz*dz);edgeCount++;
                }
        }
        if (points.Count < 3 || edgeCount == 0) return InvalidResult("The mesh has no usable triangle edges.");
        return new Godot.Collections.Dictionary { ["valid"] = finiteGeometry, ["points"] = points.ToArray(), ["surfaces"] = surfaces, ["neighbors"] = graph, ["islands"] = islands, ["groups"] = groups, ["edge"] = average / Math.Max(1, edgeCount) };
    }
}
