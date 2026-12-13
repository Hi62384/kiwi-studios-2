using System;
using System.Collections.Generic;
using System.Threading;
using Godot;

// A conservative, non-destructive pre-atlas mesh simplifier. Only collapse
// connected interior vertices in the same small spatial cell; retain original
// geometry if topology or orientation changes cannot be certified.
internal static class FootageSurfaceSimplifier
{
    private readonly record struct Edge(int A, int B)
    {
        internal static Edge Of(int a, int b) => new(Math.Min(a, b), Math.Max(a, b));
    }
    private readonly record struct Face(int A, int B, int C)
    {
        internal static Face Of(int a, int b, int c)
        {
            if (a > b) (a, b) = (b, a);
            if (b > c) (b, c) = (c, b);
            if (a > b) (a, b) = (b, a);
            return new Face(a, b, c);
        }
    }
    internal static FootageDepthFusion.Cloud Simplify(FootageDepthFusion.Cloud source, float maxError,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var g = source.Geometry;
        int n = g.Vertices.Length;
        if (!float.IsFinite(maxError) || maxError <= 0 || g.PointCloud || n < 4 ||
            g.Normals.Length != n || g.UV.Length != n || source.Colors.Length != n ||
            g.Indices.Length < 6 || g.Indices.Length % 3 != 0 || g.Indices.Length > 1_200_000) return source;
        var edges = new Dictionary<Edge, int>();
        var pinned = new bool[n];
        void Count(Dictionary<Edge, int> map, int a, int b)
        {
            var key = Edge.Of(a, b);
            map.TryGetValue(key, out int count);
            map[key] = count + 1;
        }
        for (int i = 0; i < g.Indices.Length; i += 3)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            int a = g.Indices[i], b = g.Indices[i + 1], c = g.Indices[i + 2];
            if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n || a == b || b == c || a == c) return source;
            Count(edges, a, b); Count(edges, b, c); Count(edges, c, a);
        }
        foreach (var pair in edges)
        {
            int a = pair.Key.A, b = pair.Key.B;
            if (pair.Value != 2 || g.Normals[a].Dot(g.Normals[b]) < .96f)
                pinned[a] = pinned[b] = true;
        }
        float side = maxError / MathF.Sqrt(3);
        if (!float.IsFinite(side) || side < 1e-8f) return source;
        var parents = new int[n];
        var cells = new (long X, long Y, long Z)[n];
        Vector3 origin = g.Vertices[0];
        for (int i = 0; i < n; i++)
        {
            if ((i & 2047) == 0) cancellation.ThrowIfCancellationRequested();
            var v = g.Vertices[i];
            if (!v.IsFinite() || !g.Normals[i].IsFinite()) return source;
            var scaled = (v - origin) / side;
            if (!scaled.IsFinite() || Math.Abs(scaled.X) > 1e12 || Math.Abs(scaled.Y) > 1e12 || Math.Abs(scaled.Z) > 1e12) return source;
            cells[i] = ((long)MathF.Floor(scaled.X), (long)MathF.Floor(scaled.Y), (long)MathF.Floor(scaled.Z));
            parents[i] = i;
        }
        int Root(int i)
        {
            while (parents[i] != i) { parents[i] = parents[parents[i]]; i = parents[i]; }
            return i;
        }
        // No geometric proximity alone can merge two disconnected sheets.
        foreach (var pair in edges)
        {
            int a = pair.Key.A, b = pair.Key.B;
            if (pair.Value != 2 || pinned[a] || pinned[b] || cells[a] != cells[b] ||
                g.Normals[a].Dot(g.Normals[b]) < .96f) continue;
            int ra = Root(a), rb = Root(b);
            if (ra != rb) parents[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }
        var compact = new int[n];
        Array.Fill(compact, -1);
        var mapping = new int[n];
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var uv = new List<Vector2>();
        var color = new List<Vector4>();
        var weights = new List<int>();
        for (int i = 0; i < n; i++)
        {
            if ((i & 2047) == 0) cancellation.ThrowIfCancellationRequested();
            int root = Root(i), k = compact[root];
            if (k < 0)
            {
                compact[root] = k = positions.Count;
                positions.Add(Vector3.Zero); normals.Add(Vector3.Zero); uv.Add(Vector2.Zero);
                color.Add(Vector4.Zero); weights.Add(0);
            }
            mapping[i] = k;
            positions[k] += g.Vertices[i];
            normals[k] += g.Normals[i];
            uv[k] += g.UV[i];
            var srgb = source.Colors[i];
            var linear = srgb.SrgbToLinear();
            color[k] += new Vector4(linear.R * srgb.A, linear.G * srgb.A, linear.B * srgb.A, srgb.A);
            weights[k]++;
        }
        if (positions.Count == n) return source;
        var colors = new Color[positions.Count];
        for (int i = 0; i < positions.Count; i++)
        {
            positions[i] /= weights[i];
            normals[i] = normals[i].Normalized();
            uv[i] /= weights[i];
            var c = color[i];
            float alpha = c.W / weights[i];
            var linear = c.W > 0 ? new Color(c.X / c.W, c.Y / c.W, c.Z / c.W, alpha) : Colors.Transparent;
            colors[i] = linear.LinearToSrgb();
            colors[i].A = alpha;
        }
        for (int i = 0; i < n; i++)
            if (g.Vertices[i].DistanceTo(positions[mapping[i]]) > maxError + 1e-6f) return source;

        var faces = new HashSet<Face>();
        var indices = new List<int>(g.Indices.Length);
        var outputEdges = new Dictionary<Edge, int>();
        for (int i = 0; i < g.Indices.Length; i += 3)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            int ia = g.Indices[i], ib = g.Indices[i + 1], ic = g.Indices[i + 2];
            int a = mapping[ia], b = mapping[ib], c = mapping[ic];
            if (a == b || b == c || a == c) continue;
            var original = (g.Vertices[ib] - g.Vertices[ia]).Cross(g.Vertices[ic] - g.Vertices[ia]);
            var simplified = (positions[b] - positions[a]).Cross(positions[c] - positions[a]);
            if (simplified.LengthSquared() <= 1e-18f || original.Dot(simplified) <= 0 ||
                !faces.Add(Face.Of(a, b, c))) return source;
            Count(outputEdges, a, b); Count(outputEdges, b, c); Count(outputEdges, c, a);
            indices.Add(a); indices.Add(b); indices.Add(c);
        }
        if (indices.Count == 0 || indices.Count >= g.Indices.Length) return source;
        // Preserve every measured boundary and reject new holes, duplicated
        // triangles and nonmanifold edges. Fall back instead of guessing.
        var boundaries = new HashSet<Edge>();
        foreach (var pair in edges)
        {
            if (pair.Value > 2) return source;
            if (pair.Value == 1) boundaries.Add(Edge.Of(mapping[pair.Key.A], mapping[pair.Key.B]));
        }
        foreach (var pair in outputEdges)
        {
            if (pair.Value > 2 || pair.Value == 1 && !boundaries.Remove(pair.Key)) return source;
        }
        if (boundaries.Count != 0) return source;
        // Compact vertices unused by surviving faces. No empty geometry or
        // orphan vertex survives into a material, mesh actor or texture atlas.
        var remap = new int[positions.Count];
        Array.Fill(remap, -1);
        var outPositions = new List<Vector3>();
        var outNormals = new List<Vector3>();
        var outUv = new List<Vector2>();
        var outColors = new List<Color>();
        for (int i = 0; i < indices.Count; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            int old = indices[i];
            if (remap[old] < 0)
            {
                remap[old] = outPositions.Count;
                outPositions.Add(positions[old]); outNormals.Add(normals[old]);
                outUv.Add(uv[old]); outColors.Add(colors[old]);
            }
            indices[i] = remap[old];
        }
        return new FootageDepthFusion.Cloud(new FootageDepthMesher.Geometry(outPositions.ToArray(), outNormals.ToArray(),
            outUv.ToArray(), indices.ToArray()), outColors.ToArray(), source.ViewsUsed);
    }
}
