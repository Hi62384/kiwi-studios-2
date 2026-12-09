using Godot;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed class ModelNaturalLeafMesh
{
    private const int MaxVertices = 256;
    private const int MaxTriangles = 512;

    private readonly Vector3[] _points;
    private readonly int[][] _faces;
    private readonly Vector2[][] _uv;

    private ModelNaturalLeafMesh(Vector3[] points, int[][] faces, Vector2[][] uv)
    {
        _points = points;
        _faces = faces;
        _uv = uv;
    }

    internal static Settings? Capture(Mesh mesh, string name)
    {
        // Check the imported resource before converting it to editable topology.
        if (mesh.GetFaces().Length is < 3 or > MaxTriangles * 3) return null;
        using var operations = new ModelMeshOperations();
        using var topology = operations.from_mesh(mesh);
        var data = new ModelMeshOperations.Snapshot(topology);
        var snapshot = new Settings
        {
            ["name"] = name,
            ["points"] = data.Vertices,
            ["faces"] = new Godot.Collections.Array<int[]>(data.Faces),
            ["uv"] = new Godot.Collections.Array<Vector2[]>(data.Uv)
        };
        if (Read(snapshot) != null) return snapshot;
        snapshot.Dispose();
        return null;
    }

    internal static ModelNaturalLeafMesh? Read(Settings snapshot)
    {
        if (!snapshot.TryGetValue("points", out var vertices) || vertices.VariantType != Variant.Type.PackedVector3Array ||
            !snapshot.TryGetValue("faces", out var indices) || indices.VariantType != Variant.Type.Array ||
            !snapshot.TryGetValue("uv", out var coordinates) || coordinates.VariantType != Variant.Type.Array)
            return null;
        var points = vertices.AsVector3Array();
        if (points.Length is < 3 or > MaxVertices || points.Any(point => !point.IsFinite())) return null;
        using var faces = indices.AsGodotArray();
        using var uv = coordinates.AsGodotArray();
        if (faces.Count is < 1 or > MaxTriangles || uv.Count != faces.Count) return null;
        var triangles = faces.Select(face => face.AsInt32Array()).ToArray();
        var mapping = uv.Select(face => face.AsVector2Array()).ToArray();
        for (int index = 0; index < triangles.Length; index++)
        {
            var face = triangles[index];
            if (face.Length != 3 || face.Any(i => i < 0 || i >= points.Length) || mapping[index].Length != 3 ||
                mapping[index].Any(coordinate => !coordinate.IsFinite())) return null;
            if ((points[face[1]] - points[face[0]]).Cross(points[face[2]] - points[face[0]]).LengthSquared() <= 1e-14f)
                return null;
        }
        float baseY = points.Min(point => point.Y), length = points.Max(point => point.Y) - baseY;
        if (length <= 1e-5f) return null;
        // Authored origin supplies the leaf's attachment center in X and Z.
        for (int index = 0; index < points.Length; index++)
            points[index] = (points[index] - Vector3.Up * baseY) / length;
        // Natural foliage uses V as the wind weight, from the fixed stem to the tip.
        for (int face = 0; face < triangles.Length; face++)
            for (int corner = 0; corner < 3; corner++)
                mapping[face][corner].Y = points[triangles[face][corner]].Y;
        return new ModelNaturalLeafMesh(points, triangles, mapping);
    }

    internal void Append(ModelGeometryOperations.Topology mesh, Vector3 origin, Vector3 direction, float size, float width)
    {
        var forward = direction.Normalized();
        var across = forward.Cross(Mathf.Abs(forward.Y) < .95f ? Vector3.Up : Vector3.Right).Normalized();
        var normal = across.Cross(forward);
        int offset = mesh.Points.Count;
        foreach (var point in _points)
            mesh.Points.Add(origin + (across * (point.X * width) + forward * point.Y + normal * point.Z) * size);
        for (int index = 0; index < _faces.Length; index++)
        {
            var face = _faces[index];
            mesh.AddFace(new[] { offset + face[0], offset + face[1], offset + face[2] }, _uv[index], 1);
        }
    }
}
