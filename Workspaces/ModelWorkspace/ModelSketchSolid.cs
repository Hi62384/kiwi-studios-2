using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal static class ModelSketchSolid
{
    internal const int MaximumPoints = 128;

    internal static Vector2[]? Outline(IReadOnlyList<Vector2> stroke)
    {
        if (stroke.Count < 3 || stroke.Count > MaximumPoints || stroke.Any(point => !point.IsFinite())) return null;
        Vector2 minimum = stroke.Aggregate((a, b) => a.Min(b));
        Vector2 maximum = stroke.Aggregate((a, b) => a.Max(b));
        float extent = (maximum - minimum).Length();
        if (!float.IsFinite(extent)||extent <= 1e-12f) return null;
        // Polygon intersection and tessellation use fixed engine tolerances.
        // Work in normalized coordinates so the same screen-drawn outline is
        // valid for both tiny models and large scenes.
        var outline = stroke.Select(point=>(point-minimum)/extent).ToList();
        const float tolerance = .003f;
        for (int i = outline.Count - 1; i > 0; i--)
            if (outline[i].DistanceTo(outline[i - 1]) <= tolerance) outline.RemoveAt(i);
        if (outline.Count >= 3 && outline[0].DistanceTo(outline[^1]) <= tolerance * 2)
            outline.RemoveAt(outline.Count - 1);
        for (int i = outline.Count - 2; i > 0; i--)
        {
            var closest = Geometry2D.GetClosestPointToSegment(outline[i], outline[i - 1], outline[i + 1]);
            if (closest.DistanceTo(outline[i]) <= tolerance) outline.RemoveAt(i);
        }
        if (outline.Count < 3) return null;
        double area = 0;
        for (int i = 0; i < outline.Count; i++)
        {
            int next = (i + 1) % outline.Count;
            Vector2 a = outline[i], b = outline[next];
            area += a.Cross(b);
            for (int j = i + 2; j < outline.Count; j++)
            {
                int other = (j + 1) % outline.Count;
                if (other == i) continue;
                Vector2 c = outline[j], d = outline[other];
                if (Geometry2D.SegmentIntersectsSegment(a, b, c, d).VariantType != Variant.Type.Nil ||
                    Geometry2D.GetClosestPointToSegment(c, a, b).DistanceTo(c) <= tolerance * .1f ||
                    Geometry2D.GetClosestPointToSegment(a, c, d).DistanceTo(a) <= tolerance * .1f)
                    return null;
            }
        }
        if (Math.Abs(area) < .0001) return null;
        if (area < 0) outline.Reverse();
        var polygon = outline.ToArray();
        return Geometry2D.TriangulatePolygon(polygon).Length == (polygon.Length - 2) * 3
            ? polygon.Select(point=>point*extent+minimum).ToArray() : null;
    }

    internal static KiwiModelMesh Prism(Vector2[] outline, float height)
    {
        if (outline == null || outline.Length < 3 || outline.Length > MaximumPoints ||
            outline.Any(point => !point.IsFinite()) || !float.IsFinite(height) || height <= 0)
            return new KiwiModelMesh();
        var topology = new ModelGeometryOperations.Topology();
        int size = outline.Length;
        for (int level = 0; level < 2; level++)
        foreach (Vector2 point in outline)
            topology.Points.Add(new Vector3(point.X, (level - .5f) * height, point.Y));
        for (int i = 0; i < size; i++)
        {
            int next = (i + 1) % size;
            topology.AddFace(new[] { i, next, next + size, i + size });
        }
        topology.AddFace(Enumerable.Range(0, size).Reverse().ToArray());
        topology.AddFace(Enumerable.Range(size, size).ToArray());
        return (KiwiModelMesh)topology.Build();
    }
}
