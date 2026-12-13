using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal static class ParticleMeshEmission
{
    private const int SampleCount = 1024;
    private const int MaximumFaces = 100000;

    private readonly record struct Triangle(int Start, Vector3 Normal, double EndArea);
    internal readonly record struct Samples(Vector3[] Points, Vector3[] Normals, string Error);

    internal static (Texture2D Points, Texture2D? Normals, int Count)? Prepare(Mesh source, uint seed)
    {
        var sample = SurfaceSamples(source.GetFaces(), seed);
        return sample.Points.Length == 0 ? null : (Texture(sample.Points), Texture(sample.Normals), sample.Points.Length);
    }

    internal static Samples SurfaceSamples(Vector3[] vertices, uint seed, Vector2[]? uv = null, Func<Vector2, bool>? filter = null, int sampleCount = SampleCount)
    {
        sampleCount = Math.Clamp(sampleCount, 1, SampleCount);
        if (vertices.Length < 3 || vertices.Length % 3 != 0 || vertices.Length / 3 > MaximumFaces)
            return new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "Choose a mesh with up to 100,000 triangle faces.");
        bool masked = filter != null;
        if (masked && uv?.Length != vertices.Length)
            return new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "The emission mask needs UV coordinates.");
        var triangles = new List<Triangle>(vertices.Length / 3);
        double totalArea = 0;
        for (int i = 0; i < vertices.Length; i += 3)
        {
            var a = vertices[i];
            var b = vertices[i + 1];
            var c = vertices[i + 2];
            if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite() || masked &&
                (!uv![i].IsFinite() || !uv[i + 1].IsFinite() || !uv[i + 2].IsFinite())) continue;
            double ux = (double)b.X - a.X, uy = (double)b.Y - a.Y, uz = (double)b.Z - a.Z;
            double vx = (double)c.X - a.X, vy = (double)c.Y - a.Y, vz = (double)c.Z - a.Z;
            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
            double magnitude = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            double area = magnitude * .5;
            if (!double.IsFinite(area) || area <= 0) continue;
            totalArea += area;
            triangles.Add(new Triangle(i, new Vector3((float)(nx / magnitude), (float)(ny / magnitude), (float)(nz / magnitude)), totalArea));
        }
        if (!(totalArea > 0))
            return new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "The emission mesh has no usable triangle area.");

        var points = new Vector3[sampleCount];
        var normals = new Vector3[sampleCount];
        using var random = new RandomNumberGenerator { Seed = seed };
        int count = 0;
        int attempts = masked ? sampleCount * 16 : sampleCount;
        for (int i = 0; i < attempts && count < sampleCount; i++)
        {
            double area = (masked ? random.Randf() : (i + random.Randf()) / sampleCount) * totalArea;
            int low = 0, high = triangles.Count - 1;
            while (low < high)
            {
                int mid = (low + high) / 2;
                if (triangles[mid].EndArea <= area) low = mid + 1;
                else high = mid;
            }
            var triangle = triangles[low];
            float u = MathF.Sqrt(random.Randf());
            float v = random.Randf();
            float a = 1 - u, b = u * (1 - v), c = u * v;
            int start = triangle.Start;
            if (masked && !filter!(uv![start] * a + uv[start + 1] * b + uv[start + 2] * c)) continue;
            points[count] = vertices[start] * a + vertices[start + 1] * b + vertices[start + 2] * c;
            normals[count++] = triangle.Normal;
        }
        Array.Resize(ref points, count);
        Array.Resize(ref normals, count);
        return new(points, normals, count > 0 ? "" : "No mesh surface passed the emission mask threshold.");
    }

    internal static (Texture2D Points, Texture2D? Normals, int Count)? PrepareVolume(Mesh source, uint seed)
    {
        var sample = ReadSamples(source, seed, true);
        return sample.Points.Length == 0 ? null : (Texture(sample.Points), null, sample.Points.Length);
    }

    internal static Samples ReadSamples(Mesh source, uint seed, bool volume)
    {
        var faces = source.GetFaces();
        if (!volume) return SurfaceSamples(faces, seed);
        if (faces.Length < 12 || faces.Length / 3 > MaximumFaces)
            return new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "Choose a closed mesh with up to 100,000 triangle faces.");
        using var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = faces;
        using var surfaces = new Godot.Collections.Array { arrays };
        using var item = new Settings { ["local"] = Transform3D.Identity, ["surfaces"] = surfaces };
        using var meshes = new Godot.Collections.Array { item };
        using var geometry = new Settings { ["meshes"] = meshes };
        return VolumeSamples(geometry, seed);
    }

    internal static Samples VolumeSamples(Settings geometry, uint seed)
    {
        using var volume = KiwiVolumeSampler.closed_mesh(geometry);
        string error = volume["error"].AsString();
        if (error.Length > 0) return new(Array.Empty<Vector3>(), Array.Empty<Vector3>(), error);
        using var mesh = volume["mesh"].As<TriangleMesh>();
        var bounds = volume["bounds"].AsAabb();
        double rayLength = Math.Max(.001, bounds.Size.Length() * 3);
        var points = new Vector3[SampleCount];
        using var random = new RandomNumberGenerator { Seed = seed };
        int count = 0;
        for (int attempt = 0; attempt < SampleCount * 32 && count < SampleCount; attempt++)
        {
            Vector3 point = bounds.Position + bounds.Size * new Vector3(random.Randf(), random.Randf(), random.Randf());
            if (!KiwiVolumeSampler.inside(mesh, point, rayLength)) continue;
            points[count++] = point;
        }
        Array.Resize(ref points, count);
        return new(points, Array.Empty<Vector3>(), count > 0 ? "" : "The volume is too thin to sample. Try emitting from its surface.");
    }

    private static Texture2D Texture(Vector3[] coordinates)
    {
        const int width = 32;
        var values = new float[SampleCount * 3];
        for (int i = 0; i < coordinates.Length; i++)
        {
            values[i * 3] = coordinates[i].X;
            values[i * 3 + 1] = coordinates[i].Y;
            values[i * 3 + 2] = coordinates[i].Z;
        }
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        using var image = Image.CreateFromData(width, SampleCount / width, false, Image.Format.Rgbf, bytes);
        return ImageTexture.CreateFromImage(image);
    }
}
