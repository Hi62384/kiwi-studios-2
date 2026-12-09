using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

public partial class FogMotionBridgeOperations
{
    // Build half-spaces once per collider rather than treating its bounds as
    // solid or rebuilding geometry for each fog cell.
    private sealed class ConvexObstacle
    {
        private Plane[]? _planes;

        public ConvexObstacle(ConvexPolygonShape3D shape)
        {
            shape.Changed += () => _planes = null;
        }

        public Plane[] Planes(ConvexPolygonShape3D shape)
        {
            if (_planes != null) return _planes;
            var points = shape.Points;
            if (points.Length < 4 || points.Length > 4096) return _planes = Array.Empty<Plane>();
            int a = 0, b = -1, c = -1, d = -1;
            float best = 0;
            for (int i = 1; i < points.Length; i++)
                if (points[i].DistanceSquaredTo(points[a]) > best) { best = points[i].DistanceSquaredTo(points[a]); b = i; }
            if (b < 0 || best < 1e-12f) return _planes = Array.Empty<Plane>();
            best = 0;
            var axis = points[b] - points[a];
            for (int i = 0; i < points.Length; i++)
            {
                float distance = axis.Cross(points[i] - points[a]).LengthSquared();
                if (distance > best) { best = distance; c = i; }
            }
            if (c < 0 || best < 1e-12f) return _planes = Array.Empty<Plane>();
            var baseNormal = axis.Cross(points[c] - points[a]).Normalized();
            best = 0;
            for (int i = 0; i < points.Length; i++)
            {
                float distance = Math.Abs(baseNormal.Dot(points[i] - points[a]));
                if (distance > best) { best = distance; d = i; }
            }
            if (d < 0 || best < 1e-6f) return _planes = Array.Empty<Plane>();
            Vector3 center = (points[a] + points[b] + points[c] + points[d]) / 4;
            var faces = new List<(int A, int B, int C)>();
            void AddFace(int x, int y, int z)
            {
                if ((points[y] - points[x]).Cross(points[z] - points[x]).Dot(center - points[x]) > 0)
                    (y, z) = (z, y);
                faces.Add((x, y, z));
            }
            AddFace(a, b, c); AddFace(a, d, b); AddFace(b, d, c); AddFace(c, d, a);
            for (int i = 0; i < points.Length; i++)
            {
                if (i == a || i == b || i == c || i == d) continue;
                var boundary = new Dictionary<(int, int), (int, int)>();
                void Edge(int x, int y)
                {
                    var key = x < y ? (x, y) : (y, x);
                    if (!boundary.Remove(key)) boundary[key] = (x, y);
                }
                for (int j = faces.Count - 1; j >= 0; j--)
                {
                    var face = faces[j];
                    var normal = (points[face.B] - points[face.A]).Cross(points[face.C] - points[face.A]);
                    if (normal.Dot(points[i] - points[face.A]) <= 1e-6f * normal.Length()) continue;
                    Edge(face.A, face.B); Edge(face.B, face.C); Edge(face.C, face.A);
                    faces.RemoveAt(j);
                }
                foreach (var edge in boundary.Values) AddFace(edge.Item1, edge.Item2, i);
                if (faces.Count > 8192) return _planes = Array.Empty<Plane>();
            }
            var planes = new List<Plane>();
            foreach (var face in faces)
            {
                var normal = (points[face.B] - points[face.A]).Cross(points[face.C] - points[face.A]);
                if (normal.LengthSquared() < 1e-12f) continue;
                normal = normal.Normalized();
                float distance = normal.Dot(points[face.A]);
                bool duplicate = false;
                foreach (var plane in planes)
                    if (plane.Normal.Dot(normal) > .99999f && Math.Abs(plane.D - distance) < .0001f)
                    { duplicate = true; break; }
                if (!duplicate) planes.Add(new Plane(normal, distance));
            }
            return _planes = planes.Count >= 4 ? planes.ToArray() : Array.Empty<Plane>();
        }
    }

    private static readonly ConditionalWeakTable<ConvexPolygonShape3D, ConvexObstacle> ConvexObstacles = new();

    private static Plane[] ConvexPlanes(ConvexPolygonShape3D shape) =>
        ConvexObstacles.GetValue(shape, static hull => new ConvexObstacle(hull)).Planes(shape);

    private static bool ConvexContains(ConvexPolygonShape3D shape, Vector3 point, Vector3 padding)
    {
        var planes = ConvexPlanes(shape);
        if (planes.Length == 0) return false;
        foreach (var plane in planes)
        {
            // Support of the cell's local-space bounding box along the face normal.
            float margin = plane.Normal.Abs().Dot(padding);
            if (plane.DistanceTo(point) > margin + .00001f) return false;
        }
        return true;
    }
}
