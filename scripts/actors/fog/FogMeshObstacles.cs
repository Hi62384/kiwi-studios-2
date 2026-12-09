using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMotionBridgeOperations
{
    private const int MaximumObstacleFaces = 16_384;
    private const int MaximumObstacleVoxelTests = 1_000_000;
    private const int MaximumObstacleRegions = 1_024;

    private sealed class MeshObstacle
    {
        private Vector3[]? _faces;
        private TriangleMesh? _closedMesh;
        private Aabb _meshBounds;
        private bool _testedClosure;
        private (Transform3D Pose, Vector3 Size, int Resolution)? _lastGrid;
        private int[]? _lastCells;

        public MeshObstacle(ConcavePolygonShape3D mesh)
        {
            mesh.Changed += () =>
            {
                _faces = null;
                _closedMesh?.Dispose();
                _closedMesh = null;
                _testedClosure = false;
                _lastGrid = null;
                _lastCells = null;
            };
        }

        public int[]? Cells(ConcavePolygonShape3D mesh, Transform3D pose, Vector3 size, int resolution, Vector3[] points)
        {
            var key = (pose, size, resolution);
            if (_lastGrid == key) return _lastCells;
            _lastGrid = key;
            _faces ??= mesh.GetFaces();
            if (_faces.Length / 3 > MaximumObstacleFaces) return _lastCells = null;
            if (!_testedClosure)
            {
                _testedClosure = true;
                using var surface = new GArray();
                surface.Resize((int)Mesh.ArrayType.Max);
                surface[(int)Mesh.ArrayType.Vertex] = _faces;
                using var geometry = new Settings
                {
                    ["meshes"] = new GArray { new Settings
                        { ["local"] = Transform3D.Identity, ["surfaces"] = new GArray { surface } } }
                };
                using var closure = KiwiVolumeSampler.closed_mesh(geometry);
                if (closure.TryGetValue("mesh", out var closed))
                {
                    _closedMesh = closed.As<TriangleMesh>();
                    _meshBounds = closure["bounds"].AsAabb();
                }
            }
            _lastCells = MeshCells(_faces, _closedMesh, _meshBounds, pose, size, resolution, points);
            return _lastCells;
        }
    }

    private static readonly ConditionalWeakTable<ConcavePolygonShape3D, MeshObstacle> MeshObstacles = new();

    private static bool RasterizeMeshObstacle(ConcavePolygonShape3D mesh, Transform3D current, Transform3D prior,
        Vector3 dimensions, int n, float motion, Vector3[] points, byte[] solid, Vector3[] velocities)
    {
        var footprint = MeshObstacles.GetValue(mesh, static shape => new MeshObstacle(shape));
        if (footprint.Cells(mesh, current, dimensions, n, points) is not { } cells) return false;
        bool moving = motion != 0 && current != prior;
        var toPrior = moving ? prior * current.AffineInverse() : Transform3D.Identity;
        foreach (int index in cells)
        {
            solid[index] = 1;
            if (!moving) continue;
            var point = points[index] * dimensions;
            var velocity = (point - toPrior * point) * motion;
            if (!velocity.IsFinite()) continue;
            if (velocity.LengthSquared() > velocities[index].LengthSquared()) velocities[index] = velocity;
        }
        return true;
    }

    private readonly record struct Projection(Vector3 Axis, float Minimum, float Maximum)
    {
        public bool Overlaps(Vector3 center)
        {
            float projectedCenter = Axis.Dot(center);
            return projectedCenter >= Minimum && projectedCenter <= Maximum;
        }
    }

    private static int[]? MeshCells(Vector3[] faces, TriangleMesh? closedMesh, Aabb meshBounds,
        Transform3D pose, Vector3 size, int n, Vector3[] points)
    {
        Vector3 half = size / (2 * n);
        var used = new bool[points.Length];
        var indices = new List<int>();
        Span<Projection> axes = stackalloc Projection[13];
        int checks = 0;
        for (int face = 0; face + 2 < faces.Length; face += 3)
        {
            Vector3 a = pose * faces[face], b = pose * faces[face + 1], c = pose * faces[face + 2];
            var normal = (b - a).Cross(c - a);
            // Keep small but nondegenerate triangles; an absolute cutoff
            // makes the same collider disappear when it is scaled down.
            if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite() || !normal.IsFinite() || normal.LengthSquared() <= 0) continue;
            var min = ((a.Min(b).Min(c) / size + Vector3.One * .5f) * n - Vector3.One).Floor().Max(Vector3.Zero);
            var max = ((a.Max(b).Max(c) / size + Vector3.One * .5f) * n).Floor().Min(Vector3.One * (n - 1));
            if (min.X > max.X || min.Y > max.Y || min.Z > max.Z) continue;
            TriangleProjections(a, b, c, normal, half, axes);
            for (int z = (int)min.Z; z <= (int)max.Z; z++)
            for (int y = (int)min.Y; y <= (int)max.Y; y++)
            for (int x = (int)min.X; x <= (int)max.X; x++)
            {
                if (++checks > MaximumObstacleVoxelTests) return null;
                int index = x + n * (y + n * z);
                if (used[index]) continue;
                var center = points[index] * size;
                bool intersects = true;
                foreach (var axis in axes)
                    if (!axis.Overlaps(center)) { intersects = false; break; }
                if (!intersects) continue;
                used[index] = true;
                indices.Add(index);
            }
        }
        if (closedMesh != null && !FillClosedRegions(closedMesh, meshBounds, pose, size, n, points, used, indices))
            return null;
        return indices.ToArray();
    }

    private static bool FillClosedRegions(TriangleMesh mesh, Aabb bounds, Transform3D pose, Vector3 size, int n,
        Vector3[] points, bool[] boundary, List<int> indices)
    {
        var inverse = pose.AffineInverse();
        var neighbors = FogTransportOperations.Topology(n).Neighbors;
        var frontier = new int[points.Length];
        double rayLength = bounds.Size.Length() * 3;
        int regions = 0;
        // The triangle cells separate free space into connected regions.
        // One ray labels each region, including those clipped by the grid bounds.
        for (int seed = 0; seed < points.Length; seed++)
        {
            if (boundary[seed]) continue;
            int head = 0, count = 1;
            frontier[0] = seed;
            boundary[seed] = true;
            var local = inverse * (points[seed] * size);
            bool inBounds = bounds.HasPoint(local);
            if (inBounds && ++regions > MaximumObstacleRegions) return false;
            bool inside = inBounds && KiwiVolumeSampler.inside(mesh, local, rayLength);
            while (head < count)
            {
                int cell = frontier[head++];
                if (inside) indices.Add(cell);
                for (int direction = 0; direction < 6; direction++)
                {
                    int neighbor = neighbors[cell * 6 + direction];
                    if (neighbor < 0 || boundary[neighbor]) continue;
                    boundary[neighbor] = true;
                    frontier[count++] = neighbor;
                }
            }
        }
        return true;
    }

    private static void TriangleProjections(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, Vector3 half, Span<Projection> axes)
    {
        Projection Range(Vector3 axis)
        {
            float lengthSquared = axis.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared <= 0) return new(Vector3.Zero, 0, 0);
            axis /= MathF.Sqrt(lengthSquared);
            float first = axis.Dot(a), second = axis.Dot(b), third = axis.Dot(c);
            float radius = axis.Abs().Dot(half);
            // Account for floating-point projection error without imposing a
            // fixed world-space thickness on small voxels.
            radius += MathF.Max(radius, MathF.Max(MathF.Abs(first), MathF.Max(MathF.Abs(second), MathF.Abs(third)))) * 1e-6f;
            return new(axis, Math.Min(first, Math.Min(second, third)) - radius,
                Math.Max(first, Math.Max(second, third)) + radius);
        }

        axes[0] = Range(Vector3.Right);
        axes[1] = Range(Vector3.Up);
        axes[2] = Range(Vector3.Back);
        axes[3] = Range(normal);
        Span<Vector3> edges = stackalloc Vector3[] { b - a, c - b, a - c };
        for (int i = 0; i < edges.Length; i++)
        {
            axes[4 + i * 3] = Range(edges[i].Cross(Vector3.Right));
            axes[5 + i * 3] = Range(edges[i].Cross(Vector3.Up));
            axes[6 + i * 3] = Range(edges[i].Cross(Vector3.Back));
        }
    }
}
