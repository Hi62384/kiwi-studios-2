using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Godot;

internal static class FootageDepthMesher
{
    internal const string ConfidenceMetadata = "depth_confidence";
    internal sealed record Geometry(Vector3[] Vertices, Vector3[] Normals, Vector2[] UV, int[] Indices, bool PointCloud = false,
        byte[]? Confidence = null)
    {
        internal ArrayMesh Mesh(Color[]? colors = null)
        {
            var result = new ArrayMesh { ResourceName = "Reconstructed Depth Surface" };
            using var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Godot.Mesh.ArrayType.Max);
            arrays[(int)Godot.Mesh.ArrayType.Vertex] = Vertices;
            arrays[(int)Godot.Mesh.ArrayType.Normal] = Normals;
            arrays[(int)Godot.Mesh.ArrayType.TexUV] = UV;
            if (Indices.Length > 0) arrays[(int)Godot.Mesh.ArrayType.Index] = Indices;
            if (colors != null) arrays[(int)Godot.Mesh.ArrayType.Color] = colors;
            result.AddSurfaceFromArrays(PointCloud ? Godot.Mesh.PrimitiveType.Points : Godot.Mesh.PrimitiveType.Triangles, arrays);
            if (PointCloud && Confidence?.Length == Vertices.Length) result.SetMeta(ConfidenceMetadata, Confidence);
            return result;
        }
    }

    internal readonly record struct RasterOptions(bool Interleaved, float Cutoff, bool PreserveConfidence,
        bool Normalized, bool Reversed, float Near, float Far, byte[]? Provenance, bool PreserveNarrowHoles = false);

    private readonly ref struct DepthRaster
    {
        private readonly ReadOnlySpan<float> _samples;
        private readonly Image? _image;
        private readonly int _width, _stride;

        internal DepthRaster(ReadOnlySpan<float> samples, int stride)
        {
            _samples = samples;
            _image = null;
            _width = 0;
            _stride = stride;
        }

        internal DepthRaster(Image image, int width, int stride)
        {
            _samples = default;
            _image = image;
            _width = width;
            _stride = stride;
        }

        internal Vector2 Sample(int index)
        {
            if (_image != null)
            {
                Color pixel = _image.GetPixel(index % _width, index / _width);
                return new Vector2(pixel.R, _stride == 3 ? pixel.G : 0);
            }

            int offset = index * _stride;
            return new Vector2(_samples[offset], _stride == 3 ? _samples[offset + 1] : 0);
        }
    }

    internal static Geometry? Build(Image image, FootageCameraCalibration.Intrinsics lens,
        Transform3D camera, int density, float maximumJump, bool pointCloud, bool rayDistance,
        RasterOptions raster, int minimumIslandFaces, CancellationToken cancellation)
    {
        if (image.IsEmpty() || image.IsCompressed()) return null;
        var size = image.GetSize();
        return Build(new DepthRaster(image, size.X, raster.Interleaved ? 3 : 1), size, lens, camera,
            density, maximumJump, pointCloud, rayDistance, raster, minimumIslandFaces, cancellation);
    }

    internal static Geometry? Build(ReadOnlySpan<float> depth, Vector2I size, FootageCameraCalibration.Intrinsics lens,
        Transform3D camera, int density, float maximumJump, bool pointCloud = false, bool rayDistance = false,
        RasterOptions raster = default, int minimumIslandFaces = 0, CancellationToken cancellation = default)
    {
        int stride = raster.Interleaved ? 3 : 1;
        if (depth.Length != (long)size.X * size.Y * stride) return null;
        return Build(new DepthRaster(depth, stride), size, lens, camera, density, maximumJump,
            pointCloud, rayDistance, raster, minimumIslandFaces, cancellation);
    }

    private static Geometry? Build(DepthRaster depth, Vector2I size, FootageCameraCalibration.Intrinsics lens,
        Transform3D camera, int density, float maximumJump, bool pointCloud, bool rayDistance,
        RasterOptions raster, int minimumIslandFaces, CancellationToken cancellation)
    {
        if (size.X < 2 || size.Y < 2 || !float.IsFinite(maximumJump) || maximumJump <= 0 || !FootageCameraCalibration.Valid(lens) || !camera.IsFinite() ||
            camera.Basis.Determinant() <= 1e-8f) return null;
        // Camera-Z depth describes a rigid camera frame. A saved camera may
        // inherit scale from a scene parent; it must not distort the rays or
        // change the conversion from ray length to axial depth.
        camera.Basis = camera.Basis.Orthonormalized();
        int step = Math.Max(1, (int)Math.Ceiling((Math.Max(size.X, size.Y) - 1) / (double)Math.Clamp(density - 1, 1, 511)));
        int columns = (size.X - 1 + step - 1) / step + 1;
        int rows = (size.Y - 1 + step - 1) / step + 1;
        var vertices = new List<Vector3>(columns * rows);
        var uv = new List<Vector2>(columns * rows);
        var confidence = pointCloud && raster.Interleaved && raster.PreserveConfidence ? new List<byte>(columns * rows) : null;
        var grid = new int[columns * rows];
        var meters = new float[grid.Length];
        Array.Fill(grid, -1);
        for (int row = 0; row < rows; row++)
        {
          cancellation.ThrowIfCancellationRequested();
          for (int col = 0; col < columns; col++)
          {
            int x = Math.Min(col * step, size.X - 1), y = Math.Min(row * step, size.Y - 1);
            int sample = y * size.X + x;
            var measured = depth.Sample(sample);
            float score = measured.Y;
            float z = DepthSample(measured, sample, raster);
            if (!float.IsFinite(z) || z <= .00001f) continue;
            var pixel = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
            var ray = FootageCameraCalibration.WorldRay(lens, camera, pixel);
            float component = ray.Dot(-camera.Basis.Z);
            if (!ray.IsFinite() || component <= .00001f) continue;
            var world = camera.Origin + ray * (rayDistance ? z : z / component);
            if (!world.IsFinite()) continue;
            int i = row * columns + col;
            grid[i] = vertices.Count;
            meters[i] = rayDistance ? z * component : z;
            vertices.Add(world);
            uv.Add(pixel);
            if (confidence != null)
            {
                confidence.Add((byte)Mathf.RoundToInt((float.IsFinite(score) ? Math.Clamp(score, 0, 1) : 0) * 255));
            }
          }
        }
        if (pointCloud)
        {
            if (vertices.Count == 0) return null;
            var pointNormals = Enumerable.Repeat(camera.Basis.Z.Normalized(), vertices.Count).ToArray();
            for (int row = 0; row < rows; row++)
            {
              cancellation.ThrowIfCancellationRequested();
              for (int col = 0; col < columns; col++)
              {
                int slot = row * columns + col, vertex = grid[slot];
                if (vertex < 0) continue;
                Vector3 position = vertices[vertex];
                bool Neighbor(int x, int y, DepthRaster samples, out Vector3 point)
                {
                    point = Vector3.Zero;
                    if ((uint)x >= (uint)columns || (uint)y >= (uint)rows) return false;
                    int adjacent = y * columns + x;
                    if (grid[adjacent] < 0 || Math.Abs(meters[adjacent] - meters[slot]) > maximumJump ||
                        raster.PreserveNarrowHoles && step > 1 && !Connect(slot, adjacent, samples)) return false;
                    point = vertices[grid[adjacent]];
                    return true;
                }
                Vector3 horizontal = Vector3.Zero, vertical = Vector3.Zero;
                if (Neighbor(col + 1, row, depth, out var right)) horizontal = right - position;
                else if (Neighbor(col - 1, row, depth, out var left)) horizontal = position - left;
                if (Neighbor(col, row + 1, depth, out var down)) vertical = down - position;
                else if (Neighbor(col, row - 1, depth, out var up)) vertical = position - up;
                var normal = horizontal.Cross(vertical);
                if (!normal.IsFinite() || normal.LengthSquared() < 1e-14f) continue;
                normal = normal.Normalized();
                if (normal.Dot(camera.Origin - position) < 0) normal = -normal;
                pointNormals[vertex] = normal;
              }
            }
            return new Geometry(vertices.ToArray(), pointNormals, uv.ToArray(), Array.Empty<int>(), true, confidence?.ToArray());
        }

        var index = new List<int>();
        var normals = new Vector3[vertices.Count];
        void Triangle(int a, int b, int c, DepthRaster samples)
        {
            if (grid[a] < 0 || grid[b] < 0 || grid[c] < 0) return;
            float difference = Math.Max(meters[a], Math.Max(meters[b], meters[c])) - Math.Min(meters[a], Math.Min(meters[b], meters[c]));
            if (difference > maximumJump) return;
            if (raster.PreserveNarrowHoles && step > 1 &&
                !(Connect(a, b, samples) && Connect(b, c, samples) && Connect(c, a, samples))) return;
            a = grid[a]; b = grid[b]; c = grid[c];
            var face = (vertices[c] - vertices[a]).Cross(vertices[b] - vertices[a]);
            if (!face.IsFinite() || face.LengthSquared() <= 1e-12f) return;
            index.Add(a); index.Add(b); index.Add(c);
            normals[a] += face; normals[b] += face; normals[c] += face;
        }
        bool Connect(int a, int b, DepthRaster samples)
        {
            int x0 = Math.Min(a % columns * step, size.X - 1), y0 = Math.Min(a / columns * step, size.Y - 1);
            int x1 = Math.Min(b % columns * step, size.X - 1), y1 = Math.Min(b / columns * step, size.Y - 1);
            int count = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
            float near = Math.Min(meters[a], meters[b]) - maximumJump, far = Math.Max(meters[a], meters[b]) + maximumJump;
            for (int i = 1; i < count; i++)
            {
                if ((i & 255) == 0) cancellation.ThrowIfCancellationRequested();
                float t = (float)i / count;
                int x = Mathf.RoundToInt(Mathf.Lerp(x0, x1, t)), y = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
                int sample = y * size.X + x;
                float z = DepthSample(samples.Sample(sample), sample, raster);
                if (!float.IsFinite(z) || z <= .00001f) return false;
                if (rayDistance)
                {
                    var ray = FootageCameraCalibration.WorldRay(lens, camera, new Vector2((x + .5f) / size.X, (y + .5f) / size.Y));
                    z *= ray.Dot(-camera.Basis.Z);
                    if (!float.IsFinite(z) || z <= .00001f) return false;
                }
                if (z < near || z > far) return false;
            }
            return true;
        }
        for (int row = 0; row < rows - 1; row++)
        {
          cancellation.ThrowIfCancellationRequested();
          for (int col = 0; col < columns - 1; col++)
          {
            int tl = row * columns + col, tr = tl + 1, bl = tl + columns, br = bl + 1;
            float Span(int a, int b) => grid[a] < 0 || grid[b] < 0 ? float.PositiveInfinity : Math.Abs(meters[a] - meters[b]);
            float forward = Span(tl, br), backward = Span(tr, bl);
            if (raster.PreserveNarrowHoles && step > 1)
            {
                if (float.IsFinite(forward) && !Connect(tl, br, depth)) forward = float.PositiveInfinity;
                if (float.IsFinite(backward) && !Connect(tr, bl, depth)) backward = float.PositiveInfinity;
            }
            if (forward < backward)
            {
                Triangle(tl, tr, br, depth);
                Triangle(tl, br, bl, depth);
            }
            else
            {
                Triangle(tl, tr, bl, depth);
                Triangle(tr, br, bl, depth);
            }
          }
        }
        if (minimumIslandFaces > 1) RemoveSmallIslands(vertices, normals, index, minimumIslandFaces, cancellation);
        return Compact(vertices, normals, uv, index, camera.Basis.Z, cancellation);
    }

    private static float DepthSample(Vector2 sample, int index, RasterOptions raster)
    {
        byte provenance = raster.Provenance != null && raster.Provenance.Length > index
            ? raster.Provenance[index] : FootageDepthEdits.Measured;
        if (provenance == FootageDepthEdits.Invalid) return float.NaN;
        bool authored = provenance == FootageDepthEdits.Authored;
        bool filled = provenance == FootageDepthEdits.Interpolated;
        if (raster.Interleaved && !authored && !filled &&
            (!float.IsFinite(sample.Y) || sample.Y <= 0)) return float.NaN;
        if (raster.Cutoff > 0 && (!raster.Interleaved || !(sample.Y >= raster.Cutoff)) && !authored)
            return float.NaN;
        float depth = sample.X;
        return raster.Normalized && float.IsFinite(depth)
            ? Mathf.Lerp(raster.Near, raster.Far, Math.Clamp(raster.Reversed ? 1 - depth : depth, 0, 1)) : depth;
    }

    private static void RemoveSmallIslands(List<Vector3> vertices, Vector3[] normals, List<int> triangles, int minimumFaces,
        CancellationToken cancellation)
    {
        var parent = new int[vertices.Count];
        var counts = new int[parent.Length];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        for (int i = 0; i < triangles.Count; i += 3)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            Union(triangles[i], triangles[i + 1]);
            Union(triangles[i], triangles[i + 2]);
        }
        for (int i = 0; i < triangles.Count; i += 3) counts[Root(triangles[i])]++;
        Array.Clear(normals);
        int kept = 0;
        for (int i = 0; i < triangles.Count; i += 3)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
            if (counts[Root(a)] < minimumFaces) continue;
            triangles[kept++] = a;
            triangles[kept++] = b;
            triangles[kept++] = c;
            var face = (vertices[c] - vertices[a]).Cross(vertices[b] - vertices[a]);
            normals[a] += face; normals[b] += face; normals[c] += face;
        }
        triangles.RemoveRange(kept, triangles.Count - kept);

        int Root(int index)
        {
            while (index != parent[index])
            {
                parent[index] = parent[parent[index]];
                index = parent[index];
            }
            return index;
        }
        void Union(int a, int b)
        {
            a = Root(a);
            b = Root(b);
            if (a != b) parent[Math.Max(a, b)] = Math.Min(a, b);
        }
    }

    internal static Geometry? BuildSparse(Vector3[] points, FootageCameraCalibration.Intrinsics lens,
        Transform3D camera, float maximumEdge, float maximumDepthGap, CancellationToken cancellation = default)
    {
        if (!float.IsFinite(maximumEdge) || !float.IsFinite(maximumDepthGap) || maximumEdge <= 0 || maximumDepthGap <= 0)
            return null;
        var vertices = new List<Vector3>();
        var depths = new List<float>();
        var uv = new List<Vector2>();
        var occupied = new HashSet<Vector2>();
        var view = camera.AffineInverse();
        foreach (var point in points)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!point.IsFinite()) continue;
            float depth = -(view * point).Z;
            if (depth <= .00001f) continue;
            Vector2 projected = FootageCameraCalibration.Project(lens, camera, point);
            if (!projected.IsFinite() || projected.X is < 0 or > 1 || projected.Y is < 0 or > 1 ||
                !occupied.Add(projected.Snapped(Vector2.One * .00001f))) continue;
            vertices.Add(point);
            depths.Add(depth);
            uv.Add(projected);
        }
        if (vertices.Count < 3) return null;
        cancellation.ThrowIfCancellationRequested();
        var triangles = Geometry2D.TriangulateDelaunay(uv.ToArray());
        cancellation.ThrowIfCancellationRequested();
        var normals = new Vector3[vertices.Count];
        var indices = new List<int>(triangles.Length);
        float lengthSquared = maximumEdge * maximumEdge;
        for (int i = 0; i < triangles.Length; i += 3)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
            if (Math.Max(depths[a], Math.Max(depths[b], depths[c])) - Math.Min(depths[a], Math.Min(depths[b], depths[c])) > maximumDepthGap ||
                vertices[a].DistanceSquaredTo(vertices[b]) > lengthSquared ||
                vertices[a].DistanceSquaredTo(vertices[c]) > lengthSquared ||
                vertices[b].DistanceSquaredTo(vertices[c]) > lengthSquared) continue;
            Vector3 face = (vertices[c] - vertices[a]).Cross(vertices[b] - vertices[a]);
            if (!face.IsFinite() || face.LengthSquared() <= 1e-12f) continue;
            if (face.Dot(camera.Origin - vertices[a]) < 0)
            {
                (b, c) = (c, b);
                face = -face;
            }
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
            normals[a] += face;
            normals[b] += face;
            normals[c] += face;
        }
        return Compact(vertices, normals, uv, indices, camera.Basis.Z, cancellation);
    }

    private static Geometry? Compact(List<Vector3> vertices, Vector3[] normals, List<Vector2> uv,
        List<int> indices, Vector3 facing, CancellationToken cancellation = default)
    {
        if (indices.Count == 0) return null;
        var used = new bool[vertices.Count];
        for (int i = 0; i < indices.Count; i++)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            used[indices[i]] = true;
        }
        var newIndex = new int[vertices.Count];
        var surface = new List<Vector3>();
        var surfaceNormals = new List<Vector3>();
        var surfaceUv = new List<Vector2>();
        for (int i = 0; i < used.Length; i++)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            if (!used[i]) continue;
            newIndex[i] = surface.Count;
            surface.Add(vertices[i]);
            surfaceNormals.Add(normals[i].IsZeroApprox() ? facing.Normalized() : normals[i].Normalized());
            surfaceUv.Add(uv[i]);
        }
        var surfaceIndices = new int[indices.Count];
        for (int i = 0; i < indices.Count; i++)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            surfaceIndices[i] = newIndex[indices[i]];
        }
        return new Geometry(surface.ToArray(), surfaceNormals.ToArray(), surfaceUv.ToArray(), surfaceIndices);
    }

    internal static (Geometry Mesh, int Inliers, double Error)? BuildPlane(Vector3[] points,
        FootageCameraCalibration.Intrinsics lens, Transform3D camera, float tolerance, float margin,
        Rect2? region = null, float minTilt = 0, float maxTilt = 90,
        Vector2? dimensionsScale = null, Vector3 offset = default, float rollDegrees = 0)
    {
        points = points.Where(point =>
        {
            var uv = FootageCameraCalibration.Project(lens, camera, point);
            return uv.IsFinite() && uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1 &&
                (region == null || region.Value.HasPoint(uv));
        }).Distinct().ToArray();
        if (FootageGroundPlane.Find(points, tolerance, maxTilt, minTilt) is not { } plane) return null;
        Vector3 origin = plane.Normal * plane.Offset, normal = plane.Normal;
        if (normal.Dot(camera.Origin - origin) < 0) normal = -normal;
        Vector3 right = camera.Basis.X - normal * normal.Dot(camera.Basis.X);
        if (right.LengthSquared() < .001f) right = camera.Basis.Y - normal * normal.Dot(camera.Basis.Y);
        right = right.Normalized();
        Vector3 up = normal.Cross(right).Normalized();
        float roll = Mathf.DegToRad(rollDegrees);
        right = right.Rotated(normal, roll);
        up = up.Rotated(normal, roll);
        Vector2 minimum = new(float.PositiveInfinity, float.PositiveInfinity), maximum = -minimum;
        foreach (var point in points)
        {
            Vector3 pointOffset = point - origin;
            if (Math.Abs(pointOffset.Dot(normal)) > tolerance) continue;
            var flat = new Vector2(pointOffset.Dot(right), pointOffset.Dot(up));
            minimum = minimum.Min(flat);
            maximum = maximum.Max(flat);
        }
        Vector2 center = (minimum + maximum) * .5f;
        Vector2 half = (maximum - minimum) * (.5f + Math.Clamp(margin, 0, .5f)) * (dimensionsScale ?? Vector2.One);
        minimum = center - half;
        maximum = center + half;
        origin += right * offset.X + up * offset.Y + normal * offset.Z;
        var vertices = new[]
        {
            origin + right * minimum.X + up * minimum.Y, origin + right * maximum.X + up * minimum.Y,
            origin + right * maximum.X + up * maximum.Y, origin + right * minimum.X + up * maximum.Y
        };
        var coordinates = vertices.Select(point => FootageCameraCalibration.Project(lens, camera, point)).ToArray();
        if (coordinates.Any(uv => !uv.IsFinite())) return null;
        var mesh = new Geometry(vertices, Enumerable.Repeat(normal, 4).ToArray(), coordinates, new[] { 0, 2, 1, 0, 3, 2 });
        return (mesh, plane.Inliers, plane.Rms);
    }

    internal static Geometry? TrimPlane(Geometry plane, IReadOnlyList<Vector2> polygon,
        FootageCameraCalibration.Intrinsics lens, Transform3D camera)
    {
        if (polygon.Count is < 3 or > 128 || plane.Vertices.Length < 4) return null;
        var origin = plane.Vertices[0];
        var normal = plane.Normals[0];
        var right = (plane.Vertices[1] - origin).Normalized();
        var up = normal.Cross(right).Normalized();
        float distance = normal.Dot(origin - camera.Origin);
        var vertices = new Vector3[polygon.Count];
        var local = new Vector2[polygon.Count];
        for (int i = 0; i < polygon.Count; i++)
        {
            var ray = FootageCameraCalibration.WorldRay(lens, camera, polygon[i]);
            float angle = normal.Dot(ray);
            if (!ray.IsFinite() || Math.Abs(angle) < 1e-6f) return null;
            float t = distance / angle;
            if (!float.IsFinite(t) || t <= 0) return null;
            vertices[i] = camera.Origin + ray * t;
            var relative = vertices[i] - origin;
            local[i] = new Vector2(relative.Dot(right), relative.Dot(up));
        }
        var indices = Geometry2D.TriangulatePolygon(local);
        if (indices.Length != (polygon.Count - 2) * 3) return null;
        for (int i = 0; i < indices.Length; i += 3)
        {
            var a = vertices[indices[i]];
            if ((vertices[indices[i + 2]] - a).Cross(vertices[indices[i + 1]] - a).Dot(normal) < 0)
                (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        }
        return new Geometry(vertices, Enumerable.Repeat(normal, vertices.Length).ToArray(), polygon.ToArray(), indices);
    }

    internal static Geometry? ManualPlane(FootageCameraCalibration.Intrinsics lens, Transform3D camera, float depth,
        int alignment, Vector2 dimensions, Vector3 offset, float rollDegrees)
    {
        if (!float.IsFinite(depth) || depth <= 0) return null;
        var facing = camera.Basis.Z.Normalized();
        var normal = alignment == 1 ? Vector3.Up : alignment == 2
            ? new Vector3(facing.X, 0, facing.Z).Normalized() : facing;
        if (normal.LengthSquared() < .9f) normal = Vector3.Back;
        var right = (camera.Basis.X - normal * normal.Dot(camera.Basis.X)).Normalized();
        if (right.LengthSquared() < .9f)
            right = normal.Cross(Math.Abs(normal.Y) > .9f ? Vector3.Back : Vector3.Up).Normalized();
        right = right.Rotated(normal, Mathf.DegToRad(rollDegrees));
        var up = normal.Cross(right).Normalized();
        var origin = camera.Origin - normal * depth + right * offset.X + up * offset.Y + normal * offset.Z;
        if (alignment == 1) origin -= new Vector3(facing.X, 0, facing.Z).Normalized() * depth * 2;
        right *= dimensions.X * depth * .5f;
        up *= dimensions.Y * depth * .5f;
        var vertices = new[] { origin - right - up, origin + right - up, origin + right + up, origin - right + up };
        var uv = vertices.Select(point => FootageCameraCalibration.Project(lens, camera, point)).ToArray();
        if (uv.Any(point => !point.IsFinite())) return null;
        return new Geometry(vertices, Enumerable.Repeat(normal, 4).ToArray(), uv, [0, 2, 1, 0, 3, 2]);
    }

    internal static Geometry ExtrudePlane(Geometry face, float thickness)
    {
        if (!float.IsFinite(thickness) || thickness <= 0 || face.Vertices.Length < 3) return face;
        int count = face.Vertices.Length;
        var normal = face.Normals[0];
        var shift = normal * thickness;
        var vertices = new List<Vector3>(count * 6);
        var normals = new List<Vector3>(count * 6);
        var uv = new List<Vector2>(count * 6);
        var triangles = new List<int>(face.Indices.Length * 2 + count * 6);
        vertices.AddRange(face.Vertices);
        normals.AddRange(face.Normals);
        uv.AddRange(face.UV);
        triangles.AddRange(face.Indices);
        Vector3 winding = Vector3.Zero;
        for (int i = 0; i < count; i++)
        {
            vertices.Add(face.Vertices[i] - shift);
            normals.Add(-normal);
            uv.Add(face.UV[i]);
            winding += (face.Vertices[i] - face.Vertices[0]).Cross(face.Vertices[(i + 1) % count] - face.Vertices[0]);
        }
        for (int i = 0; i < face.Indices.Length; i += 3)
        {
            triangles.Add(face.Indices[i] + count);
            triangles.Add(face.Indices[i + 2] + count);
            triangles.Add(face.Indices[i + 1] + count);
        }
        for (int i = 0; i < count; i++)
        {
            int a = i, b = (i + 1) % count;
            if (winding.Dot(normal) < 0) (a, b) = (b, a);
            var left = face.Vertices[a];
            var right = face.Vertices[b];
            var outward = (right - left).Cross(normal).Normalized();
            int start = vertices.Count;
            vertices.Add(left); vertices.Add(right); vertices.Add(right - shift); vertices.Add(left - shift);
            normals.Add(outward); normals.Add(outward); normals.Add(outward); normals.Add(outward);
            uv.Add(face.UV[a]); uv.Add(face.UV[b]); uv.Add(face.UV[b]); uv.Add(face.UV[a]);
            triangles.Add(start); triangles.Add(start + 1); triangles.Add(start + 2);
            triangles.Add(start); triangles.Add(start + 2); triangles.Add(start + 3);
        }
        return new Geometry(vertices.ToArray(), normals.ToArray(), uv.ToArray(), triangles.ToArray());
    }

    internal static Geometry? CutPlaneOpening(Geometry face, Rect2 opening, FootageCameraCalibration.Intrinsics lens,
        Transform3D camera)
    {
        Vector2[] corners = [opening.Position, new(opening.End.X, opening.Position.Y), opening.End,
            new(opening.Position.X, opening.End.Y)];
        var hole = TrimPlane(face, corners, lens, camera);
        if (hole == null) return null;
        var normal = face.Normals[0];
        var clip = hole.Vertices;
        if ((clip[1] - clip[0]).Cross(clip[2] - clip[0]).Dot(normal) < 0) Array.Reverse(clip);
        var vertices = new List<Vector3>();
        var uv = new List<Vector2>();
        var indices = new List<int>();
        for (int i = 0; i < face.Indices.Length; i += 3)
        {
            List<Vector3> remaining = [face.Vertices[face.Indices[i]], face.Vertices[face.Indices[i + 1]], face.Vertices[face.Indices[i + 2]]];
            for (int edge = 0; edge < 4 && remaining.Count >= 3; edge++)
            {
                var start = clip[edge];
                var inward = normal.Cross(clip[(edge + 1) % 4] - start).Normalized();
                var inside = new List<Vector3>(remaining.Count + 1);
                var outside = new List<Vector3>(remaining.Count + 1);
                var previous = remaining[^1];
                float before = inward.Dot(previous - start);
                foreach (var point in remaining)
                {
                    float after = inward.Dot(point - start);
                    if ((before >= 0) != (after >= 0))
                    {
                        var crossing = previous.Lerp(point, before / (before - after));
                        inside.Add(crossing);
                        outside.Add(crossing);
                    }
                    if (after >= 0) inside.Add(point);
                    else outside.Add(point);
                    previous = point;
                    before = after;
                }
                Emit(outside);
                remaining = inside;
            }
        }
        return indices.Count == 0 || uv.Any(point => !point.IsFinite()) ? null :
            new Geometry(vertices.ToArray(), Enumerable.Repeat(normal, vertices.Count).ToArray(), uv.ToArray(), indices.ToArray());

        void Emit(List<Vector3> polygon)
        {
            for (int i = 1; i + 1 < polygon.Count; i++)
            {
                var a = polygon[0];
                var b = polygon[i];
                var c = polygon[i + 1];
                if ((c - a).Cross(b - a).LengthSquared() < 1e-14f) continue;
                int first = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                uv.Add(FootageCameraCalibration.Project(lens, camera, a));
                uv.Add(FootageCameraCalibration.Project(lens, camera, b));
                uv.Add(FootageCameraCalibration.Project(lens, camera, c));
                indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
            }
        }
    }

    internal static Geometry RefineProjection(Geometry surface, FootageCameraCalibration.Intrinsics lens, Transform3D camera,
        Vector2I sourceSize, CancellationToken cancellation = default)
    {
        if (surface.PointCloud || surface.Indices.Length == 0 || surface.Indices.Length > 24_000) return surface;
        var pixels = (Vector2)sourceSize;
        for (int level = 0; level < 5 && surface.Indices.Length <= 24_000; level++)
        {
            cancellation.ThrowIfCancellationRequested();
            Vector2 Project(Vector3 point) => FootageCameraCalibration.Project(lens, camera, point);
            var marked = new HashSet<(int, int)>();
            static (int, int) Edge(int a, int b) => (Math.Min(a, b), Math.Max(a, b));
            void Mark(int a, int b)
            {
                var expected = Project(surface.Vertices[a].Lerp(surface.Vertices[b], .5f));
                if (expected.IsFinite() &&
                    ((expected - surface.UV[a].Lerp(surface.UV[b], .5f)) * pixels).LengthSquared() > .5f * .5f)
                    marked.Add(Edge(a, b));
            }
            for (int i = 0; i < surface.Indices.Length; i += 3)
            {
                if ((i & 2047) == 0) cancellation.ThrowIfCancellationRequested();
                int a = surface.Indices[i], b = surface.Indices[i + 1], c = surface.Indices[i + 2];
                Mark(a, b); Mark(b, c); Mark(c, a);
            }
            if (marked.Count == 0) break;
            var positions = new List<Vector3>(surface.Vertices);
            var normals = new List<Vector3>(surface.Normals);
            var uv = new List<Vector2>(surface.UV);
            var indices = new List<int>(surface.Indices.Length * 2);
            var midpoints = new Dictionary<(int, int), int>();
            for (int i = 0; i < surface.Indices.Length; i += 3)
            {
                if ((i & 2047) == 0) cancellation.ThrowIfCancellationRequested();
                int a = surface.Indices[i], b = surface.Indices[i + 1], c = surface.Indices[i + 2];
                bool splitAB = marked.Contains(Edge(a, b)), splitBC = marked.Contains(Edge(b, c)), splitCA = marked.Contains(Edge(c, a));
                int ab = splitAB ? Midpoint(a, b) : -1, bc = splitBC ? Midpoint(b, c) : -1, ca = splitCA ? Midpoint(c, a) : -1;
                int mask = (splitAB ? 1 : 0) | (splitBC ? 2 : 0) | (splitCA ? 4 : 0);
                switch (mask)
                {
                    case 0: Write(a, b, c); break;
                    case 1: Write(a, ab, c); Write(ab, b, c); break;
                    case 2: Write(b, bc, a); Write(bc, c, a); break;
                    case 4: Write(c, ca, b); Write(ca, a, b); break;
                    case 3: Write(a, ab, c); Write(ab, bc, c); Write(ab, b, bc); break;
                    case 6: Write(b, bc, a); Write(bc, ca, a); Write(bc, c, ca); break;
                    case 5: Write(c, ca, b); Write(ca, ab, b); Write(ca, a, ab); break;
                    default: Write(a, ab, ca); Write(ab, b, bc); Write(ca, bc, c); Write(ab, bc, ca); break;
                }
            }
            surface = new Geometry(positions.ToArray(), normals.ToArray(), uv.ToArray(), indices.ToArray());

            int Midpoint(int a, int b)
            {
                var key = Edge(a, b);
                if (midpoints.TryGetValue(key, out int index)) return index;
                var position = positions[a].Lerp(positions[b], .5f);
                var projected = Project(position);
                index = positions.Count;
                positions.Add(position);
                normals.Add((normals[a] + normals[b]).Normalized());
                uv.Add(projected.IsFinite() ? projected : uv[a].Lerp(uv[b], .5f));
                midpoints.Add(key, index);
                return index;
            }
            void Write(int a, int b, int c)
            {
                indices.Add(a); indices.Add(b); indices.Add(c);
            }
        }
        return surface;
    }
}
