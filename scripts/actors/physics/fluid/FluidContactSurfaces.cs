using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

internal static class FluidContactSurfaces
{
    private const int CircleSamples = 8;
    internal readonly record struct Sample(Vector3 Point, Vector3 Normal, float Area);
    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal, double EndArea);

    internal static bool MeshSurface(Settings geometry, Transform3D pose, List<Sample> output)
    {
        const int sampleBudget = 192, faceBudget = 100000;
        const string cacheKey = "fluid_surface_samples";
        if (!geometry.TryGetValue(cacheKey, out var cached))
        {
            var triangles = new List<Triangle>();
            double totalArea = 0;
            bool overBudget = false;
            int examinedFaces = 0;
            using var meshes = geometry.GetValueOrDefault("meshes", new GArray()).AsGodotArray();
            foreach (var entry in meshes)
            {
                using var part = entry.AsGodotDictionary();
                var local = part.GetValueOrDefault("local", Transform3D.Identity).AsTransform3D();
                if (!local.IsFinite()) continue;
                void Add(Vector3 a, Vector3 b, Vector3 c)
                {
                    a = local * a; b = local * b; c = local * c;
                    var normal = (c - a).Cross(b - a);
                    float length = normal.Length();
                    if (!float.IsFinite(length) || length < 1e-8f) return;
                    totalArea += length * .5;
                    triangles.Add(new Triangle(a, b, c, normal / length, totalArea));
                }
                if (part.TryGetValue("collision_faces", out var faceData))
                {
                    var faces = faceData.AsVector3Array();
                    examinedFaces += faces.Length / 3;
                    if (examinedFaces > faceBudget) { overBudget = true; break; }
                    for (int i = 0; i + 2 < faces.Length; i += 3) Add(faces[i], faces[i + 1], faces[i + 2]);
                }
                else
                {
                    using var surfaces = part.GetValueOrDefault("surfaces", new GArray()).AsGodotArray();
                    foreach (var value in surfaces)
                    {
                        using var arrays = value.AsGodotArray();
                        var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                        var rawIndices = arrays[(int)Mesh.ArrayType.Index];
                        var indices = rawIndices.VariantType == Variant.Type.PackedInt32Array ? rawIndices.AsInt32Array() : Array.Empty<int>();
                        int count = indices.Length == 0 ? vertices.Length : indices.Length;
                        examinedFaces += count / 3;
                        if (examinedFaces > faceBudget) { overBudget = true; break; }
                        for (int i = 0; i + 2 < count; i += 3)
                        {
                            int a = indices.Length == 0 ? i : indices[i], b = indices.Length == 0 ? i + 1 : indices[i + 1], c = indices.Length == 0 ? i + 2 : indices[i + 2];
                            if ((uint)a < vertices.Length && (uint)b < vertices.Length && (uint)c < vertices.Length) Add(vertices[a], vertices[b], vertices[c]);
                        }
                    }
                }
                if (overBudget) break;
            }
            var points = new Vector3[overBudget || triangles.Count == 0 || !double.IsFinite(totalArea) ? 0 : sampleBudget];
            var normals = new Vector3[points.Length];
            var areas = new float[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                double location = (i + .5) * totalArea / sampleBudget;
                int low = 0, high = triangles.Count - 1;
                while (low < high) { int middle = (low + high) / 2; if (triangles[middle].EndArea < location) low = middle + 1; else high = middle; }
                var triangle = triangles[low];
                // Low-discrepancy barycentric positions reduce repeated samples
                // when one large triangle owns several area strata.
                float u = Mathf.Sqrt((float)((i * .6180339887498949 + .5) % 1));
                float v = (float)((i * .7548776662466927 + .5) % 1);
                points[i] = triangle.A * (1 - u) + triangle.B * (u * (1 - v)) + triangle.C * (u * v);
                normals[i] = triangle.Normal;
                areas[i] = (float)(totalArea / sampleBudget);
            }
            cached = new Settings { ["points"] = points, ["normals"] = normals, ["areas"] = areas };
            geometry[cacheKey] = cached;
        }
        using var stored = cached.AsGodotDictionary();
        var localPoints = stored["points"].AsVector3Array();
        var localNormals = stored["normals"].AsVector3Array();
        var localAreas = stored["areas"].AsFloat32Array();
        if (localPoints.Length == 0) return false;
        var normalTransform = pose.Basis.Inverse().Transposed();
        float determinant = Math.Abs(pose.Basis.Determinant());
        for (int i = 0; i < localPoints.Length; i++)
        {
            var normal = normalTransform * localNormals[i];
            float length = normal.Length();
            var point = pose * localPoints[i];
            float area = localAreas[i] * determinant * length;
            if (point.IsFinite() && normal.IsFinite() && length > 1e-8f && float.IsFinite(length) &&
                float.IsFinite(area) && area > 0)
                output.Add(new Sample(point, normal / length, area));
        }
        return output.Count > 0;
    }

    internal static bool TryPrimitive(KiwiPhysicsCollisionWorld world, string id,
        out Shape3D? shape, out Transform3D offset, out Aabb bounds)
    {
        shape = null;
        offset = Transform3D.Identity;
        bounds = default;
        if (!world.bodies.TryGetValue(id, out var data)) return false;
        using var entry = data.AsGodotDictionary();
        if (entry.ContainsKey("compound")) return false;
        shape = entry["shape"].As<Shape3D>();
        var size = shape switch
        {
            SphereShape3D sphere => Vector3.One * (sphere.Radius * 2),
            CapsuleShape3D capsule => new Vector3(capsule.Radius * 2, capsule.Height, capsule.Radius * 2),
            CylinderShape3D cylinder => new Vector3(cylinder.Radius * 2, cylinder.Height, cylinder.Radius * 2),
            _ => Vector3.Zero
        };
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0 || !size.IsFinite()) return false;
        offset = entry["offset"].AsTransform3D();
        if (!offset.IsFinite() || Math.Abs(offset.Basis.Determinant()) < 1e-8f) return false;
        bounds = offset * new Aabb(-size * .5f, size);
        return true;
    }

    internal static void Box(Aabb local, Transform3D pose, float spacing, List<Sample> output)
    {
        var normals = pose.Basis.Inverse().Transposed();
        for (int axis = 0; axis < 3; axis++)
        {
            int across = (axis + 1) % 3, vertical = (axis + 2) % 3;
            float faceArea = pose.Basis[across].Cross(pose.Basis[vertical]).Length() * local.Size[across] * local.Size[vertical];
            int acrossCount = Math.Clamp(Mathf.CeilToInt(local.Size[across] * pose.Basis[across].Length() / spacing), 1, 3);
            int verticalCount = Math.Clamp(Mathf.CeilToInt(local.Size[vertical] * pose.Basis[vertical].Length() / spacing), 1, 3);
            float area = faceArea / (acrossCount * verticalCount);
            for (int side = 0; side < 2; side++)
            for (int y = 0; y < verticalCount; y++)
            for (int x = 0; x < acrossCount; x++)
            {
                var point = local.Position;
                point[axis] += local.Size[axis] * side;
                point[across] += local.Size[across] * (x + .5f) / acrossCount;
                point[vertical] += local.Size[vertical] * (y + .5f) / verticalCount;
                output.Add(new Sample(pose * point, normals[axis].Normalized() * (side == 0 ? -1 : 1), area));
            }
        }
    }

    internal static void Primitive(Shape3D shape, Transform3D pose, List<Sample> output)
    {
        var transformNormal = pose.Basis.Inverse().Transposed();
        float determinant = Math.Abs(pose.Basis.Determinant());
        switch (shape)
        {
            case SphereShape3D sphere:
                RoundEnds(sphere.Radius, 0);
                break;
            case CapsuleShape3D capsule:
                float half = Math.Max(0, capsule.Height * .5f - capsule.Radius);
                RoundEnds(capsule.Radius, half);
                Sides(capsule.Radius, half);
                break;
            case CylinderShape3D cylinder:
                float halfHeight = cylinder.Height * .5f;
                Sides(cylinder.Radius, halfHeight);
                for (int side = -1; side <= 1; side += 2)
                for (int angle = 0; angle < CircleSamples; angle++)
                {
                    var radial = Radial(angle);
                    float area = Mathf.Pi * cylinder.Radius * cylinder.Radius / CircleSamples;
                    Add(radial * (cylinder.Radius * .65f) + Vector3.Up * (halfHeight * side), Vector3.Up * side, area);
                }
                break;
        }

        void RoundEnds(float radius, float cylinderHalf)
        {
            const int rings = 6;
            float patchArea = 4 * Mathf.Pi * radius * radius / (rings * CircleSamples);
            for (int ring = 0; ring < rings; ring++)
            {
                float vertical = (ring + .5f) * (2f / rings) - 1;
                float horizontal = Mathf.Sqrt(1 - vertical * vertical);
                for (int angle = 0; angle < CircleSamples; angle++)
                {
                    var normal = Radial(angle) * horizontal + Vector3.Up * vertical;
                    Add(normal * radius + Vector3.Up * (Math.Sign(vertical) * cylinderHalf), normal, patchArea);
                }
            }
        }
        void Sides(float radius, float half)
        {
            if (half <= .00001f) return;
            const int rings = 3;
            float patchArea = Mathf.Tau * radius * (2 * half) / (rings * CircleSamples);
            for (int ring = 0; ring < rings; ring++)
            for (int angle = 0; angle < CircleSamples; angle++)
            {
                var normal = Radial(angle);
                float y = ((ring + .5f) * (2f / rings) - 1) * half;
                Add(normal * radius + Vector3.Up * y, normal, patchArea);
            }
        }
        static Vector3 Radial(int index)
        {
            float angle = index * (Mathf.Tau / CircleSamples);
            return new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
        }
        void Add(Vector3 position, Vector3 normal, float area)
        {
            Vector3 transformed = transformNormal * normal;
            float magnitude = transformed.Length();
            if (magnitude <= 1e-8f || !float.IsFinite(magnitude)) return;
            output.Add(new Sample(pose * position, transformed / magnitude, area * determinant * magnitude));
        }
    }
}
