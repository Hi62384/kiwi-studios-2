using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;

internal static class FootageSurfaceFusion
{
    private const int LatticeLimit = 1_600_000, TriangleLimit = 400_000, TileSide = 16, MaxTiles = 1536;
    private static readonly int[][] Tetrahedra =
    {
        new[] { 0, 5, 1, 6 }, new[] { 0, 1, 2, 6 }, new[] { 0, 2, 3, 6 },
        new[] { 0, 3, 7, 6 }, new[] { 0, 7, 4, 6 }, new[] { 0, 4, 5, 6 }
    };
    private readonly record struct Sample(float Distance, Color Color, bool Known);
    private readonly record struct Vote(float Distance, float Weight, Color Color, float Coverage);

    internal static FootageDepthFusion.Cloud? Build(FootageDepthFusion.Cloud cloud, FootageDepthConsistency.DepthView[] views,
        Vector2I size, FootageCameraCalibration.Intrinsics lens, float spacing, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var coarse = BuildGrid(cloud, views, size, lens, spacing, spacing * 2.5f, false, cancellation);
        if (!float.IsFinite(spacing) || spacing <= 0 || cloud.Geometry.Vertices.Length < 4 ||
            coarse != null && coarse.Geometry.Indices.Length >= cloud.Geometry.Vertices.Length * 3L)
            return coarse;
        // Narrow measured regions can fall between coarse lattice samples.
        // Retry once with finer cells, preserving the metric truncation band,
        // independent-view consensus and free-space rejection. Unknown
        // pixels never become measurements.
        var refined = BuildGrid(cloud, views, size, lens, spacing * .5f, spacing * 2.5f, true, cancellation);
        if (refined == null) return coarse;
        if (coarse == null) return refined;
        return SurfaceArea(refined, cancellation) > SurfaceArea(coarse, cancellation) ? refined : coarse;
    }

    private static double SurfaceArea(FootageDepthFusion.Cloud surface, CancellationToken cancellation)
    {
        var vertices = surface.Geometry.Vertices;
        var indices = surface.Geometry.Indices;
        double area = 0;
        for (int i = 0; i < indices.Length; i += 3)
        {
            if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
            area += (vertices[indices[i + 1]] - vertices[indices[i]]).Cross(
                vertices[indices[i + 2]] - vertices[indices[i]]).Length() * .5;
        }
        return area;
    }

    private static FootageDepthFusion.Cloud? BuildGrid(FootageDepthFusion.Cloud cloud,
        FootageDepthConsistency.DepthView[] views, Vector2I size, FootageCameraCalibration.Intrinsics lens,
        float spacing, float band, bool refinement, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        FootageDepthFusion.CheckBudget(views, size);
        var sources = views.Where(view =>
        {
            var dimensions = view.PixelSize ?? size;
            long pixels = (long)dimensions.X * dimensions.Y;
            return FootageDepthConsistency.ValidDepthView(view, size, lens) &&
                pixels <= int.MaxValue / 4 &&
                view.View.Rgba?.Length == pixels * 4 && view.Result.Depth.LongLength == pixels &&
                view.Result.Confidence.LongLength == pixels && view.Result.ValidPixels > 0;
        }).ToArray();
        var independent = FootageDepthFusion.GroupCenters(sources).Select(group => group.Select(view =>
        {
            var key = FootageDepthFusion.ColorView.From(view, size, lens);
            return (View: view, Gain: cloud.ColorGains != null && cloud.ColorGains.TryGetValue(key, out var gain)
                ? gain : Vector3.One);
        }).ToArray()).ToArray();
        if (independent.Length < 2 || cloud.Geometry.Vertices.Length < 4 || !float.IsFinite(spacing) || spacing <= 0 ||
            !cloud.Geometry.Vertices.All(point => point.IsFinite())) return null;
        var bounds = new Aabb(cloud.Geometry.Vertices[0], Vector3.Zero);
        foreach (var point in cloud.Geometry.Vertices) bounds = bounds.Expand(point);
        if (!float.IsFinite(band) || band <= 0) return null;
        bounds = bounds.Grow(band);
        var counts = (bounds.Size / spacing).Ceil() + Vector3.One;
        if (!counts.IsFinite() || counts.X > 1_000_000 || counts.Y > 1_000_000 || counts.Z > 1_000_000)
        {
            if (refinement) return null;
            throw new InvalidOperationException("The surface extent is too large for this voxel spacing.");
        }
        int width = (int)counts.X, height = (int)counts.Y, depth = (int)counts.Z;
        if (width < 2 || height < 2 || depth < 2) return null;
        var tiles = new HashSet<Vector3I>();
        int tileLimit = refinement ? 256 : MaxTiles;
        bool AddTile(int x, int y, int z)
        {
            if (!tiles.Add(new Vector3I(x, y, z)) || tiles.Count <= tileLimit) return true;
            if (refinement) return false;
            throw new InvalidOperationException("The active surface tile budget is exceeded. Increase voxel spacing or reconstruct smaller regions.");
        }
        long TileCount(int count) => (count - 2L) / TileSide + 1;
        if ((double)width * height * depth <= LatticeLimit &&
            TileCount(width) * TileCount(height) * TileCount(depth) <= tileLimit)
        {
            for (int z = 0; z < depth - 1; z += TileSide)
            for (int y = 0; y < height - 1; y += TileSide)
            for (int x = 0; x < width - 1; x += TileSide)
                if (!AddTile(x, y, z)) return null;
        }
        else
        {
            // Only tiles within the measured surface band are active. Empty
            // world space between distant, registered shots costs no lattice RAM.
            int first = 0;
            foreach (var point in cloud.Geometry.Vertices)
            {
                if ((first++ & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                var g = (point - bounds.Position) / spacing;
                if (!g.IsFinite()) continue;
                float padding = band / spacing + 1.5f;
                int Lower(float v) => Math.Max(0, (int)Math.Floor(v - padding)) / TileSide * TileSide;
                int Upper(float v, int count) => Math.Min(count - 2, (int)Math.Ceiling(v + padding)) / TileSide * TileSide;
                for (int z = Lower(g.Z); z <= Upper(g.Z, depth); z += TileSide)
                for (int y = Lower(g.Y); y <= Upper(g.Y, height); y += TileSide)
                for (int x = Lower(g.X); x <= Upper(g.X, width); x += TileSide)
                    if (!AddTile(x, y, z)) return null;
            }
        }
        var ordered = tiles.OrderBy(tile => tile.Z).ThenBy(tile => tile.Y).ThenBy(tile => tile.X);
        return Triangulate(ordered, ReadSample, bounds.Position, spacing, width, height, depth, cloud.ViewsUsed, cancellation,
            refinement ? 100_000 : TriangleLimit);

        Sample ReadSample(Vector3 world)
        {
            double sum = 0, total = 0, colorWeight = 0;
            var color = new Color(0, 0, 0, 0);
            int supporting = 0, freeSpace = 0;
            foreach (var group in independent)
            {
                // One confidence-weighted observation per camera center.
                // Rotated views can cover different parts of the scene, but
                // overlapping views must not inflate geometric consensus.
                Vote? strongest = null;
                foreach (var (view, gain) in group)
                {
                    var cameraPoint = view.Inverse * world;
                    float expected = -cameraPoint.Z;
                    if (!float.IsFinite(expected) || expected <= 0) continue;
                    var uv = FootageCameraCalibration.ProjectCameraSpace(view.Calibration ?? lens, cameraPoint);
                    if (!uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) continue;
                    var dimensions = view.PixelSize ?? size;
                    if (!FootageDepthConsistency.TrySampleDepth(view.Result, dimensions, uv, out float distance, out byte quality)) continue;
                    // Camera-Z is not physical distance along an off-axis ray.
                    // Convert to world-space ray distance before applying the
                    // truncation band, particularly for wide-angle footage.
                    float rayLength = cameraPoint.Length();
                    if (!float.IsFinite(rayLength) || rayLength <= 0) continue;
                    float axial = expected / rayLength;
                    if (axial < .05f) continue;
                    float signed = (distance - expected) / axial;
                    if (!float.IsFinite(signed)) continue;
                    float weight = quality * axial;
                    if (strongest.HasValue && strongest.Value.Weight >= weight) continue;
                    int pixel = FootageDepthConsistency.PixelIndex(uv, dimensions), offset = pixel * 4;
                    var rgba = view.View.Rgba!;
                    var mask = view.ProjectionMask;
                    float maskValue = mask != null && mask.LongLength == (long)dimensions.X * dimensions.Y
                        ? mask[pixel] / 255f : 1;
                    float coverage = maskValue * (rgba[offset + 3] / 255f);
                    var rgb = new Color(rgba[offset] / 255f, rgba[offset + 1] / 255f, rgba[offset + 2] / 255f).SrgbToLinear();
                    rgb = new Color(rgb.R * gain.X, rgb.G * gain.Y, rgb.B * gain.Z, 1);
                    strongest = new Vote(signed, weight, rgb, coverage);
                }
                if (strongest is not { } vote) continue;
                if (vote.Distance > band * 1.5f) { freeSpace++; continue; }
                // A nearer observed surface can occlude the sample; it
                // supplies no information about the hidden volume behind it.
                if (Math.Abs(vote.Distance) > band) continue;
                sum += vote.Distance * vote.Weight;
                total += vote.Weight;
                supporting++;
                float contribution = vote.Weight * vote.Coverage;
                color += vote.Color * contribution;
                colorWeight += contribution;
            }
            // Do not create a surface when independently measured free
            // space contradicts an equal or greater number of depth views.
            if (supporting >= 2 && supporting > freeSpace)
            {
                Color resolved = colorWeight > 0 ? color / (float)colorWeight : Colors.Transparent;
                resolved.A = (float)(colorWeight / total);
                return new Sample((float)(sum / total), resolved, true);
            }
            return default;
        }
    }

    private static FootageDepthFusion.Cloud? Triangulate(IEnumerable<Vector3I> tiles, Func<Vector3, Sample> read,
        Vector3 origin, float spacing, int width, int height, int depth, int views, CancellationToken cancellation, int triangleLimit)
    {
        var vertices = new List<Vector3>();
        var colors = new List<Color>();
        var normals = new List<Vector3>();
        var triangles = new List<int>();
        // Global lattice edge identities weld adjacent tiles, including exact
        // zero crossings on their shared boundaries.
        var welded = new Dictionary<(long, long), int>();
        const int pitch = TileSide + 1, slice = pitch * pitch;
        var grid = new Sample[slice * pitch];
        Vector3I tile = default;
        Vector3I Lattice(int index) => tile + new Vector3I(index % pitch, index % slice / pitch, index / slice);
        Vector3 Coordinate(int index) => origin + (Vector3)Lattice(index) * spacing;
        long Key(int index)
        {
            var p = Lattice(index);
            return ((long)p.Z * height + p.Y) * width + p.X;
        }
        bool budgetExceeded = false;
        Span<int> corners = stackalloc int[8];
        foreach (var next in tiles)
        {
            cancellation.ThrowIfCancellationRequested();
            tile = next;
            int nx = Math.Min(TileSide, width - 1 - tile.X);
            int ny = Math.Min(TileSide, height - 1 - tile.Y);
            int nz = Math.Min(TileSide, depth - 1 - tile.Z);
            for (int z = 0; z <= nz; z++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int y = 0; y <= ny; y++)
                for (int x = 0; x <= nx; x++)
                {
                    int index = z * slice + y * pitch + x;
                    grid[index] = read(Coordinate(index));
                }
            }
            for (int z = 0; z < nz; z++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                {
                    int first = z * slice + y * pitch + x;
                    corners[0] = first;
                    corners[1] = first + 1;
                    corners[2] = first + pitch + 1;
                    corners[3] = first + pitch;
                    for (int i = 0; i < 4; i++) corners[i + 4] = corners[i] + slice;
                    foreach (var tetrahedron in Tetrahedra)
                        Cut(corners[tetrahedron[0]], corners[tetrahedron[1]], corners[tetrahedron[2]], corners[tetrahedron[3]]);
                    if (budgetExceeded) return null;
                }
            }
        }
        if (triangles.Count == 0) return null;
        // Drop orphan vertices created by zero-area tetrahedra. Normal
        // accumulation and vertex colors are preserved through compaction.
        var remap = new int[vertices.Count];
        Array.Fill(remap, -1);
        int used = 0;
        for (int i = 0; i < triangles.Count; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            int vertex = triangles[i];
            if (remap[vertex] < 0) remap[vertex] = used++;
            triangles[i] = remap[vertex];
        }
        var positions = new Vector3[used];
        var finalNormals = new Vector3[used];
        var finalColors = new Color[used];
        for (int i = 0; i < remap.Length; i++)
        {
            if (remap[i] < 0) continue;
            positions[remap[i]] = vertices[i];
            finalNormals[remap[i]] = normals[i].Normalized();
            finalColors[remap[i]] = colors[i];
        }
        return new FootageDepthFusion.Cloud(new FootageDepthMesher.Geometry(positions, finalNormals,
            new Vector2[used], triangles.ToArray()), finalColors, views);

        int Edge(int a, int b)
        {
            float amount = Math.Clamp(grid[a].Distance / (grid[a].Distance - grid[b].Distance), 0, 1);
            long ka = Key(a), kb = Key(b);
            long low = Math.Min(ka, kb), high = Math.Max(ka, kb);
            if (amount < 1e-6f) low = high = ka;
            else if (amount > 1 - 1e-6f) low = high = kb;
            var key = (low, high);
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
            if (triangles.Count >= triangleLimit * 3)
            {
                if (triangleLimit < TriangleLimit) { budgetExceeded = true; return; }
                throw new InvalidOperationException("The surface has too many triangles. Increase voxel spacing.");
            }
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
