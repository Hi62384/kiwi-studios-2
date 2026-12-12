using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;

internal static class FootageSurfaceFusion
{
    private const int LatticeLimit = 1_600_000, TriangleLimit = 400_000;
    private static readonly int[][] Tetrahedra =
    {
        new[] { 0, 5, 1, 6 }, new[] { 0, 1, 2, 6 }, new[] { 0, 2, 3, 6 },
        new[] { 0, 3, 7, 6 }, new[] { 0, 7, 4, 6 }, new[] { 0, 4, 5, 6 }
    };
    private readonly record struct Sample(float Distance, Color Color, bool Known);

    internal static FootageDepthFusion.Cloud? Build(FootageDepthFusion.Cloud cloud, FootageDepthConsistency.DepthView[] views,
        Vector2I size, FootageCameraCalibration.Intrinsics lens, float spacing, CancellationToken cancellation)
    {
        var sources = views.Where(view =>
        {
            var dimensions = view.PixelSize ?? size;
            long pixels = (long)dimensions.X * dimensions.Y;
            return FootageDepthConsistency.ValidDepthView(view, size, lens) &&
                pixels <= int.MaxValue / 4 &&
                view.View.Rgba?.Length == pixels * 4 && view.Result.Depth.LongLength == pixels &&
                view.Result.Confidence.LongLength == pixels && view.Result.ValidPixels > 0;
        }).ToArray();
        if (sources.Length < 2 || cloud.Geometry.Vertices.Length < 4 || !float.IsFinite(spacing) || spacing <= 0) return null;
        var bounds = new Aabb(cloud.Geometry.Vertices[0], Vector3.Zero);
        foreach (var point in cloud.Geometry.Vertices) bounds = bounds.Expand(point);
        float band = spacing * 2.5f;
        bounds = bounds.Grow(band);
        var counts = (bounds.Size / spacing).Ceil() + Vector3.One;
        if (!counts.IsFinite() || (double)counts.X * counts.Y * counts.Z > LatticeLimit)
            throw new InvalidOperationException("The surface grid is too large. Increase voxel spacing or narrow the depth range.");
        int width = (int)counts.X, height = (int)counts.Y, depth = (int)counts.Z;
        int slice = width * height;
        var grid = new Sample[slice * depth];
        for (int z = 0; z < depth; z++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int y = 0; y < height; y++)
            {
              cancellation.ThrowIfCancellationRequested();
              for (int x = 0; x < width; x++)
              {
                int index = z * slice + y * width + x;
                var world = bounds.Position + new Vector3(x, y, z) * spacing;
                double sum = 0, total = 0, colorWeight = 0;
                var color = new Color(0, 0, 0, 0);
                int supporting = 0;
                foreach (var view in sources)
                {
                    var cameraPoint = view.Inverse * world;
                    float expected = -cameraPoint.Z;
                    if (!float.IsFinite(expected) || expected <= 0) continue;
                    var uv = FootageCameraCalibration.ProjectCameraSpace(view.Calibration ?? lens, cameraPoint);
                    if (!uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) continue;
                    var dimensions = view.PixelSize ?? size;
                    int pixel = FootageDepthConsistency.PixelIndex(uv, dimensions);
                    float distance = view.Result.Depth[pixel];
                    if (distance <= 0 || !float.IsFinite(distance) || view.Result.Confidence[pixel] == 0 ||
                        Math.Abs(distance - expected) > band) continue;
                    float signed = distance - expected;
                    float weight = Math.Max(1, (int)view.Result.Confidence[pixel]);
                    sum += signed * weight;
                    total += weight;
                    supporting++;
                    var rgba = view.View.Rgba!;
                    int offset = pixel * 4;
                    var mask = view.ProjectionMask;
                    float maskValue = mask != null && mask.LongLength == (long)dimensions.X * dimensions.Y
                        ? mask[pixel] / 255f : 1;
                    float coverage = maskValue * (rgba[offset + 3] / 255f);
                    float contribution = weight * coverage;
                    color += new Color(rgba[offset] / 255f, rgba[offset + 1] / 255f, rgba[offset + 2] / 255f).SrgbToLinear() * contribution;
                    colorWeight += contribution;
                }
                if (supporting >= 2)
                {
                    Color resolved = colorWeight > 0 ? color / (float)colorWeight : Colors.Transparent;
                    resolved.A = (float)(colorWeight / total);
                    grid[index] = new Sample((float)(sum / total), resolved, true);
                }
              }
            }
        }

        return Triangulate(grid, bounds.Position, spacing, width, height, depth, cloud.ViewsUsed, cancellation);
    }

    private static FootageDepthFusion.Cloud? Triangulate(Sample[] grid, Vector3 origin, float spacing, int width, int height,
        int depth, int views, CancellationToken cancellation)
    {
        var vertices = new List<Vector3>();
        var colors = new List<Color>();
        var normals = new List<Vector3>();
        var triangles = new List<int>();
        var welded = new Dictionary<ulong, int>();
        int slice = width * height;
        Vector3 Coordinate(int index) => origin + new Vector3(index % width, index % slice / width, index / slice) * spacing;
        Span<int> corners = stackalloc int[8];
        for (int z = 0; z < depth - 1; z++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int y = 0; y < height - 1; y++)
            {
              cancellation.ThrowIfCancellationRequested();
              for (int x = 0; x < width - 1; x++)
              {
                int first = z * slice + y * width + x;
                corners[0] = first;
                corners[1] = first + 1;
                corners[2] = first + width + 1;
                corners[3] = first + width;
                for (int i = 0; i < 4; i++) corners[i + 4] = corners[i] + slice;
                foreach (var tetrahedron in Tetrahedra)
                    Cut(corners[tetrahedron[0]], corners[tetrahedron[1]], corners[tetrahedron[2]], corners[tetrahedron[3]]);
              }
            }
        }
        if (triangles.Count == 0) return null;
        return new FootageDepthFusion.Cloud(new FootageDepthMesher.Geometry(vertices.ToArray(),
            normals.Select(normal => normal.Normalized()).ToArray(), new Vector2[vertices.Count], triangles.ToArray()),
            colors.ToArray(), views);

        int Edge(int a, int b)
        {
            float amount = Math.Clamp(grid[a].Distance / (grid[a].Distance - grid[b].Distance), 0, 1);
            uint low = (uint)Math.Min(a, b), high = (uint)Math.Max(a, b);
            if (amount < 1e-6f) low = high = (uint)a;
            else if (amount > 1 - 1e-6f) low = high = (uint)b;
            ulong key = ((ulong)low << 32) | high;
            if (welded.TryGetValue(key, out int index)) return index;
            index = vertices.Count;
            welded[key] = index;
            vertices.Add(Coordinate(a).Lerp(Coordinate(b), amount));
            // Interpolate color premultiplied by coverage to avoid dark rims
            // where only one end of an edge has a usable source observation.
            var first = grid[a].Color;
            var second = grid[b].Color;
            float alpha = Mathf.Lerp(first.A, second.A, amount);
            var rgb = new Vector3(first.R, first.G, first.B) * first.A * (1 - amount) +
                new Vector3(second.R, second.G, second.B) * second.A * amount;
            if (alpha > 0) rgb /= alpha;
            colors.Add(new Color(rgb.X, rgb.Y, rgb.Z, alpha).LinearToSrgb());
            normals.Add(Vector3.Zero);
            return index;
        }

        void Triangle(int a, int b, int c, Vector3 towardCamera)
        {
            var normal = (vertices[c] - vertices[a]).Cross(vertices[b] - vertices[a]);
            if (normal.LengthSquared() <= 1e-18f) return;
            if (triangles.Count >= TriangleLimit * 3)
                throw new InvalidOperationException("The surface has too many triangles. Increase voxel spacing.");
            if (normal.Dot(towardCamera) < 0) { (b, c) = (c, b); normal = -normal; }
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
            normals[a] += normal;
            normals[b] += normal;
            normals[c] += normal;
        }

        void Cut(int a, int b, int c, int d)
        {
            if (!(grid[a].Known && grid[b].Known && grid[c].Known && grid[d].Known)) return;
            Span<int> inside = stackalloc int[4];
            Span<int> outside = stackalloc int[4];
            int inner = 0, outer = 0;
            foreach (int index in (ReadOnlySpan<int>)[a, b, c, d])
            {
                if (grid[index].Distance < 0) inside[inner++] = index;
                else outside[outer++] = index;
            }
            if (inner is 0 or 4) return;
            if (inner == 1)
            {
                int seed = inside[0];
                Triangle(Edge(seed, outside[0]), Edge(seed, outside[1]), Edge(seed, outside[2]),
                    Coordinate(outside[0]) - Coordinate(seed));
            }
            else if (outer == 1)
            {
                int seed = outside[0];
                Triangle(Edge(seed, inside[0]), Edge(seed, inside[1]), Edge(seed, inside[2]),
                    Coordinate(seed) - Coordinate(inside[0]));
            }
            else
            {
                Vector3 normal = Coordinate(outside[0]) + Coordinate(outside[1]) -
                    Coordinate(inside[0]) - Coordinate(inside[1]);
                int ac = Edge(inside[0], outside[0]), ad = Edge(inside[0], outside[1]);
                int bc = Edge(inside[1], outside[0]), bd = Edge(inside[1], outside[1]);
                Triangle(ac, ad, bd, normal);
                Triangle(ac, bd, bc, normal);
            }
        }
    }
}
