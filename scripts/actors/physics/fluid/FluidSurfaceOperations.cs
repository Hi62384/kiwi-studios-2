using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class FluidSurfaceOperations : RefCounted
{
    private static readonly Vector3I[] Corners =
    [
        new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0),
        new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1)
    ];

    private static readonly int[][] Tetrahedra =
    [
        [0, 5, 1, 6], [0, 1, 2, 6], [0, 2, 3, 6],
        [0, 3, 7, 6], [0, 7, 4, 6], [0, 4, 5, 6]
    ];

    private readonly record struct Sample(double Density, Vector3 Gradient, double Foam, Vector3 TextureSum);
    private readonly record struct Vertex(Vector3 Point, Vector3 Normal, double Foam, Vector3 TexturePosition);

    private static Vector3I Truncate(Vector3 value) => new((int)value.X, (int)value.Y, (int)value.Z);

    public Settings build(Vector3[] points, float[] foam, Settings values) => Build(points, foam, values, null);

    internal Settings Build(Vector3[] points, float[] foam, Settings values, float[]? supports, int fieldBudget = 180000, Vector3[]? textureOrigins = null, int vertexBudget = 300000)
    {
        ulong started = Time.GetTicksUsec();
        float cell = values["cell"].AsSingle();
        double defaultRadius = values["spacing"].AsDouble() * 1.65;
        double level = values["fluid_surface_level"].AsDouble();
        var field = new Dictionary<Vector3I, Sample>();
        var mesh = new ArrayMesh();
        Settings BudgetError() => new() { ["mesh"] = mesh, ["error"] = "Surface budget exceeded. Increase spacing or choose Fast quality.",
            ["microseconds"] = Time.GetTicksUsec() - started };
        if (vertexBudget < 3) return BudgetError();
        if (!float.IsFinite(cell) || cell <= 0 || fieldBudget <= 0)
            return new Settings { ["mesh"] = mesh, ["error"] = "Surface cell size must be positive and finite.",
                ["microseconds"] = Time.GetTicksUsec() - started };
        if (!double.IsFinite(level) || level <= 0)
            return new Settings { ["mesh"] = mesh, ["error"] = "Surface level must be positive and finite.",
                ["microseconds"] = Time.GetTicksUsec() - started };
        for (int index = 0; index < points.Length; index++)
        {
            double radius = supports == null || index >= supports.Length ? defaultRadius : supports[index];
            if (!double.IsFinite(radius) || radius <= 0 || !points[index].IsFinite()) continue;
            double radiusSquared = radius * radius;
            if (!double.IsFinite(radiusSquared) || radiusSquared <= 0) continue;
            Vector3 point = points[index], extent = Vector3.One * (float)radius;
            var minimum = (point - extent) / cell;
            var maximum = (point + extent) / cell;
            // Bound each particle's rasterization before entering three nested
            // loops; checking only after the particle can freeze on bad input.
            if (!minimum.IsFinite() || !maximum.IsFinite() || !double.IsFinite(radiusSquared) ||
                minimum.X < int.MinValue + 2d || minimum.Y < int.MinValue + 2d || minimum.Z < int.MinValue + 2d ||
                maximum.X > int.MaxValue - 2d || maximum.Y > int.MaxValue - 2d || maximum.Z > int.MaxValue - 2d)
                return BudgetError();
            var low = Truncate(minimum) - Vector3I.One;
            var high = Truncate(maximum) + Vector3I.One;
            double cells = ((double)high.X - low.X + 1) * ((double)high.Y - low.Y + 1) * ((double)high.Z - low.Z + 1);
            if (!double.IsFinite(cells) || cells > Math.Max(1000d, fieldBudget * 8d)) return BudgetError();
            float foamWeight = index < foam.Length ? foam[index] : 0;
            if (!float.IsFinite(foamWeight)) foamWeight = 0;
            Vector3 texturePosition = textureOrigins != null && index < textureOrigins.Length && textureOrigins[index].IsFinite()
                ? textureOrigins[index] : point;
            for (int x = low.X; x <= high.X; x++)
            for (int y = low.Y; y <= high.Y; y++)
            for (int z = low.Z; z <= high.Z; z++)
            {
                var key = new Vector3I(x, y, z);
                var delta = (Vector3)key * cell - point;
                double q = 1 - delta.LengthSquared() / radiusSquared;
                if (q <= 0) continue;
                double weight = q * q * q;
                var previous = field.GetValueOrDefault(key);
                field[key] = new Sample(previous.Density + weight,
                    previous.Gradient + delta * (float)(6 * q * q / radiusSquared),
                    previous.Foam + weight * foamWeight,
                    textureOrigins == null ? Vector3.Zero : previous.TextureSum + texturePosition * (float)weight);
                if (field.Count > fieldBudget) return BudgetError();
            }
        }

        var visited = new HashSet<Vector3I>();
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var colors = new List<Color>();
        var uv = new List<Vector2>();
        var uv2 = new List<Vector2>();
        var positions = new Vector3[8];
        var samples = new Sample[8];
        Span<int> inside = stackalloc int[4];
        Span<int> outside = stackalloc int[4];
        Span<Vertex> cuts = stackalloc Vertex[4];
        foreach (var (point, sample) in field)
        {
            if (sample.Density < level) continue;
            foreach (var corner in Corners)
            {
                var origin = point - corner;
                if (!visited.Add(origin)) continue;
                if (visited.Count > Math.Min(360000L, fieldBudget * 2L)) return BudgetError();
                for (int i = 0; i < Corners.Length; i++)
                {
                    var at = origin + Corners[i];
                    positions[i] = (Vector3)at * cell;
                    samples[i] = field.GetValueOrDefault(at);
                }
                foreach (var tetrahedron in Tetrahedra)
                {
                    int inner = 0, outer = 0;
                    foreach (int index in tetrahedron)
                    {
                        if (samples[index].Density >= level) inside[inner++] = index;
                        else outside[outer++] = index;
                    }
                    if (inner == 0 || outer == 0) continue;
                    int count = 0;
                    foreach (int a in inside[..inner])
                    foreach (int b in outside[..outer])
                    {
                        Sample first = samples[a], second = samples[b];
                        double t = Math.Clamp((level - first.Density) / (second.Density - first.Density), 0, 1);
                        var normal = first.Gradient.Lerp(second.Gradient, (float)t).Normalized();
                        double froth = Mathf.Lerp(first.Foam / Math.Max(.00001, first.Density),
                            second.Foam / Math.Max(.00001, second.Density), t);
                        var firstTexture = first.Density > 1e-8 ? first.TextureSum / (float)first.Density : positions[a];
                        if (!firstTexture.IsFinite()) firstTexture = positions[a];
                        var secondTexture = second.Density > 1e-8 ? second.TextureSum / (float)second.Density : firstTexture;
                        if (!secondTexture.IsFinite()) secondTexture = firstTexture;
                        cuts[count++] = new Vertex(positions[a].Lerp(positions[b], (float)t), normal, froth,
                            firstTexture.Lerp(secondTexture, (float)t));
                    }
                    if (vertices.Count > vertexBudget - (count == 4 ? 6 : 3)) return BudgetError();
                    Triangle(cuts[0], cuts[1], cuts[2]);
                    if (count == 4) Triangle(cuts[1], cuts[3], cuts[2]);
                }
            }
        }
        if (vertices.Count > 0)
        {
            using var arrays = new GArray();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = normals.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = colors.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
            if (textureOrigins != null) arrays[(int)Mesh.ArrayType.TexUV2] = uv2.ToArray();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        }
        return new Settings { ["mesh"] = mesh, ["error"] = "", ["microseconds"] = Time.GetTicksUsec() - started,
            ["vertices"] = vertices.Count, ["grid"] = field.Count };

        void Triangle(Vertex a, Vertex b, Vertex c)
        {
            var cross = (b.Point - a.Point).Cross(c.Point - a.Point);
            if (cross.Dot(a.Normal) > 0) (b, c) = (c, b);
            AddVertex(a);
            AddVertex(b);
            AddVertex(c);
        }

        void AddVertex(Vertex value)
        {
            vertices.Add(value.Point);
            normals.Add(value.Normal);
            colors.Add(new Color((float)value.Foam, 0, 0, 1));
            uv.Add(textureOrigins == null ? new Vector2(value.Point.X, value.Point.Z) : new Vector2(value.TexturePosition.X, value.TexturePosition.Y));
            if (textureOrigins != null) uv2.Add(new Vector2(value.TexturePosition.Z, 0));
        }
    }
}
