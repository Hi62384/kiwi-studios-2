using Godot;
using System;
using System.Collections.Generic;

// A bounded world-metric triangle BVH for live retopology. Coordinates are
// translated relative to the fitted object's origin to retain precision.
internal sealed class ModelNearestSurface
{
    internal readonly record struct Hit(Vector3 Position, Vector3 Normal, double DistanceSquared, int Index);
    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal,
        Vector3 Low, Vector3 High, Vector3 Center, int Index);
    private readonly record struct Node(Vector3 Low, Vector3 High, int Left, int Right, int Start, int Count);
    private const int TriangleLimit = 100_000;
    private const int LeafSize = 8;
    private readonly Triangle[] _triangles;
    private readonly List<Node> _nodes = new();
    private readonly int _root;
    private static readonly IComparer<Triangle>[] AxisOrder = new[]
    {
        Comparer<Triangle>.Create((a,b) => Compare(a,b,0)),
        Comparer<Triangle>.Create((a,b) => Compare(a,b,1)),
        Comparer<Triangle>.Create((a,b) => Compare(a,b,2))
    };
    private static int Compare(Triangle a, Triangle b, int axis)
    {
        int order = a.Center[axis].CompareTo(b.Center[axis]);
        return order == 0 ? a.Index.CompareTo(b.Index) : order;
    }

    private ModelNearestSurface(Triangle[] triangles)
    {
        _triangles = triangles;
        _root = BuildNode(0, triangles.Length);
    }

    internal static ModelNearestSurface? Create(KiwiModelMesh source, Transform3D pose, Vector3 origin, out string error)
    {
        error = "";
        if (source.vertices.Length > 50_000 || source.faces.Count > 25_000 ||
            !pose.IsFinite() || !origin.IsFinite())
        { error = "Closest-surface fit exceeds the reference budget or has invalid transforms."; return null; }
        long estimate = 0;
        foreach (var face in source.faces)
        {
            estimate += Math.Max(0, face.Length - 2);
            if (estimate > TriangleLimit)
            { error = "Closest-surface fit requires at most 100,000 reference triangles."; return null; }
        }
        var data = new ModelMeshOperations.Snapshot(source);
        var vertices = new Vector3[data.Vertices.Length];
        var translation = pose.Origin - origin;
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i] = pose.Basis * data.Vertices[i] + translation;
            if (!vertices[i].IsFinite())
            { error = "Closest-surface fit has nonfinite reference vertices."; return null; }
        }
        var triangles = new List<Triangle>((int)estimate);
        for (int f = 0; f < data.Faces.Length; f++)
        {
            var face = data.Faces[f];
            foreach (int v in face)
                if ((uint)v >= (uint)vertices.Length)
                { error = "Closest-surface reference contains an invalid face."; return null; }
            if (face.Length < 3) continue;
            int[] corners = data.Triangles(f);
            for (int i = 0; i + 2 < corners.Length; i += 3)
            {
                var a = vertices[face[corners[i]]];
                var b = vertices[face[corners[i + 1]]];
                var c = vertices[face[corners[i + 2]]];
                var u = b-a; var v = c-a;
                double uu = Dot(u,u), vv = Dot(v,v);
                if (uu <= 0 || vv <= 0) continue;
                // Scale the edges before the float cross product. Avoid a
                // fixed world-unit area threshold on small or large meshes.
                var us = u * (float)(1 / Math.Sqrt(uu));
                var vs = v * (float)(1 / Math.Sqrt(vv));
                var cross = vs.Cross(us);
                if (!cross.IsFinite() || cross.LengthSquared() < 1e-12f) continue;
                var normal = cross.Normalized();
                var low = a.Min(b).Min(c); var high = a.Max(b).Max(c);
                var center = a / 3 + b / 3 + c / 3;
                triangles.Add(new Triangle(a,b,c,normal,low,high,center,triangles.Count));
            }
        }
        if (triangles.Count == 0)
        { error = "The closest-surface reference has no usable triangles."; return null; }
        return new ModelNearestSurface(triangles.ToArray());
    }

    // Geometry-only callers already have a triangle list and need stable
    // triangle identities even when a collapsed triangle is skipped.
    internal static ModelNearestSurface? CreateIndexedTriangles(Vector3[] vertices, int[] indices)
    {
        if (vertices.Length > 30_000 || indices.Length == 0 || indices.Length % 3 != 0 ||
            indices.Length / 3 > 10_000) return null;
        var triangles = new List<Triangle>(indices.Length / 3);
        for (int i = 0; i < indices.Length; i += 3)
        {
            int ia = indices[i], ib = indices[i+1], ic = indices[i+2];
            if ((uint)ia >= (uint)vertices.Length || (uint)ib >= (uint)vertices.Length ||
                (uint)ic >= (uint)vertices.Length) return null;
            var a = vertices[ia]; var b = vertices[ib]; var c = vertices[ic];
            if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite()) return null;
            var u = b-a; var v = c-a;
            double uu = Dot(u,u), vv = Dot(v,v);
            if (uu <= 0 || vv <= 0) continue;
            var cross = (v * (float)(1 / Math.Sqrt(vv))).Cross(u * (float)(1 / Math.Sqrt(uu)));
            if (!cross.IsFinite() || cross.LengthSquared() < 1e-12f) continue;
            triangles.Add(new Triangle(a,b,c,cross.Normalized(),a.Min(b).Min(c),a.Max(b).Max(c),
                a/3+b/3+c/3,i/3));
        }
        return triangles.Count == 0 ? null : new ModelNearestSurface(triangles.ToArray());
    }

    private int BuildNode(int start, int count)
    {
        var low = _triangles[start].Low; var high = _triangles[start].High;
        for (int i = start + 1; i < start + count; i++)
        { low = low.Min(_triangles[i].Low); high = high.Max(_triangles[i].High); }
        int index = _nodes.Count;
        _nodes.Add(default);
        if (count <= LeafSize)
        { _nodes[index] = new Node(low,high,-1,-1,start,count); return index; }
        var extent = high - low;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        Array.Sort(_triangles,start,count,AxisOrder[axis]);
        int half = count / 2;
        int left = BuildNode(start,half), right = BuildNode(start+half,count-half);
        _nodes[index] = new Node(low,high,left,right,0,0);
        return index;
    }

    private static double Dot(Vector3 a, Vector3 b) =>
        (double)a.X*b.X + (double)a.Y*b.Y + (double)a.Z*b.Z;
    private static double DistanceSquared(Vector3 a, Vector3 b)
    {
        double x=(double)a.X-b.X,y=(double)a.Y-b.Y,z=(double)a.Z-b.Z;
        return x*x+y*y+z*z;
    }
    private static double BoundsDistance(Vector3 p, Node node) =>
        DistanceSquared(p,new Vector3(Math.Clamp(p.X,node.Low.X,node.High.X),
            Math.Clamp(p.Y,node.Low.Y,node.High.Y),Math.Clamp(p.Z,node.Low.Z,node.High.Z)));

    internal bool Find(Vector3 point, Vector3 normal, float range, float minimumAlignment, out Hit hit,
        int maximumTriangleTests = int.MaxValue)
    {
        hit = default;
        if (!point.IsFinite() || !float.IsFinite(range) || range <= 0 ||
            !float.IsFinite(minimumAlignment) || minimumAlignment < 0 || minimumAlignment > 1 ||
            minimumAlignment > 0 && (!normal.IsFinite() || normal.IsZeroApprox())) return false;
        Hit best = new(Vector3.Zero,Vector3.Zero,(double)range*range,int.MaxValue);
        bool found = false, exhausted = false;
        int remaining = Math.Max(0, maximumTriangleTests);
        Visit(_root);
        hit = best;
        return found && !exhausted;

        void Visit(int index)
        {
            var node = _nodes[index];
            if (exhausted || BoundsDistance(point,node) > best.DistanceSquared) return;
            if (node.Count == 0)
            {
                double l=BoundsDistance(point,_nodes[node.Left]),r=BoundsDistance(point,_nodes[node.Right]);
                if (l <= r) { Visit(node.Left); Visit(node.Right); }
                else { Visit(node.Right); Visit(node.Left); }
                return;
            }
            for (int i=node.Start;i<node.Start+node.Count;i++)
            {
                if (remaining-- <= 0) { exhausted = true; return; }
                var t=_triangles[i];
                if (minimumAlignment > 0 && Math.Abs(normal.Dot(t.Normal)) + 1e-6f < minimumAlignment) continue;
                var p=Closest(point,t);
                double d=DistanceSquared(point,p);
                if (!double.IsFinite(d) || d>best.DistanceSquared ||
                    d==best.DistanceSquared && t.Index>=best.Index) continue;
                best=new Hit(p,t.Normal,d,t.Index);
                found=true;
            }
        }
    }

    private static Vector3 Closest(Vector3 p, Triangle t)
    {
        var u=t.B-t.A; var v=t.C-t.A; var q=p-t.A;
        double uu=Dot(u,u),vv=Dot(v,v),uv=Dot(u,v),det=uu*vv-uv*uv;
        if (det>0 && det>uu*vv*1e-12)
        {
            double qu=Dot(q,u),qv=Dot(q,v);
            double a=(qu*vv-qv*uv)/det,b=(qv*uu-qu*uv)/det;
            if (a>=0 && b>=0 && a+b<=1) return t.A+u*(float)a+v*(float)b;
        }
        var best=t.A; double distance=DistanceSquared(p,best);
        Segment(t.A,t.B); Segment(t.B,t.C); Segment(t.C,t.A);
        return best;
        void Segment(Vector3 a,Vector3 b)
        {
            var dir=b-a;double length=Dot(dir,dir);
            var sample=length>0?a+dir*(float)Math.Clamp(Dot(p-a,dir)/length,0,1):a;
            double d=DistanceSquared(p,sample);
            if(d<distance){distance=d;best=sample;}
        }
    }
}
