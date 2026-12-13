using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

internal static class FootageTextureAtlas
{
    private const int MaximumSide = 4096;
    private const int Padding = 2;
    private static readonly float[] Linear = Enumerable.Range(0, 256)
        .Select(value => new Color(value / 255f, 0, 0).SrgbToLinear().R).ToArray();

    internal sealed record Atlas(FootageDepthMesher.Geometry Geometry, int Size, byte[] Pixels, bool TransparentGaps = false,
        bool SoftMask = false);
    internal enum Balance { Off, Exposure, ExposureAndColor }
    private readonly record struct Overlap(int First, int Second, Vector3 Delta, float Weight);

    internal static Atlas Bake(FootageDepthFusion.Cloud surface, FootageDepthConsistency.DepthView[] views,
        Vector2I sourceSize, FootageCameraCalibration.Intrinsics lens, float spacing, CancellationToken cancellation,
        Balance balance = Balance.Exposure, bool fillGaps = true, float frameInset = 0)
    {
        var sources = views.Where(view =>
        {
            var dimensions = view.PixelSize ?? sourceSize;
            long pixels = (long)dimensions.X * dimensions.Y;
            return FootageDepthConsistency.ValidDepthView(view, sourceSize, lens) &&
                pixels <= int.MaxValue / 4 &&
                view.View.Rgba?.LongLength == pixels * 4 && view.Result.Depth.LongLength == pixels &&
                view.Result.Confidence.LongLength == pixels && view.Result.ValidPixels > 0;
        }).ToArray();
        // A vertex color may include a masked observation, so leave unsupported
        // texels transparent when any input has an authored projection mask.
        bool softMask = sources.Any(view => view.ProjectionMask != null || HasTransparency(view.View.Rgba!, cancellation));
        frameInset = float.IsFinite(frameInset) ? Math.Clamp(frameInset, 0, .25f) : 0;
        fillGaps &= !softMask && frameInset <= 0;
        var input = surface.Geometry;
        if (!float.IsFinite(spacing) || spacing <= 0 || input.Indices.Length % 3 != 0 ||
            input.Normals.Length != input.Vertices.Length || surface.Colors.Length != input.Vertices.Length)
            throw new InvalidOperationException("The surface or voxel spacing is invalid for texture projection.");
        for (int i = 0; i < input.Indices.Length; i++)
        {
            if ((i & 8191) == 0) cancellation.ThrowIfCancellationRequested();
            if ((uint)input.Indices[i] >= (uint)input.Vertices.Length)
                throw new InvalidOperationException("The surface contains an invalid triangle index.");
        }
        int count = input.Indices.Length / 3;
        int columns = (int)Math.Ceiling(Math.Sqrt(count));
        int cell = Math.Min(12, MaximumSide / Math.Max(1, columns));
        if (cell < 8 || count < 1 || sources.Length < 2)
            throw new InvalidOperationException("The surface is too dense for a texture atlas or lacks two reliable views. Increase voxel spacing or change the reference frame.");
        var gains = MatchViews(input.Vertices, sources, sourceSize, lens, spacing, frameInset, balance, cancellation);
        int dimension = columns * cell;
        var pixels = new byte[dimension * dimension * 4];
        var vertices = new Vector3[count * 3];
        var normals = new Vector3[vertices.Length];
        var uv = new Vector2[vertices.Length];
        int span = cell - Padding * 2 - 1;
        void BakeFace(int face)
        {
            int index = face * 3;
            int a = input.Indices[index], b = input.Indices[index + 1], c = input.Indices[index + 2];
            int x0 = face % columns * cell, y0 = face / columns * cell;
            for (int corner = 0; corner < 3; corner++)
            {
                int source = input.Indices[index + corner];
                vertices[index + corner] = input.Vertices[source];
                normals[index + corner] = input.Normals[source];
                uv[index + corner] = new Vector2(x0 + Padding + .5f + (corner == 1 ? span : 0),
                    y0 + Padding + .5f + (corner == 2 ? span : 0)) / dimension;
            }
            var pa = vertices[index];
            var ab = vertices[index + 1] - pa;
            var ac = vertices[index + 2] - pa;
            var faceNormal = ac.Cross(ab).Normalized();
            if (faceNormal.IsZeroApprox()) faceNormal = normals[index];
            var ca = surface.Colors[a].SrgbToLinear();
            var cb = surface.Colors[b].SrgbToLinear();
            var cc = surface.Colors[c].SrgbToLinear();
            for (int y = 0; y < cell; y++)
            for (int x = 0; x < cell; x++)
            {
                float u = Math.Clamp((x - Padding) / (float)span, 0, 1);
                float v = Math.Clamp((y - Padding) / (float)span, 0, 1);
                // Extend edge colors around each island so texture filtering
                // at a seam does not pick up a neighboring triangle.
                if (u + v > 1)
                {
                    float excess = (u + v - 1) * .5f;
                    u -= excess;
                    v -= excess;
                }
                var point = pa + ab * u + ac * v;
                var fallback = fillGaps ? ca * (1 - u - v) + cb * u + cc * v : Colors.Transparent;
                var color = Sample(point, faceNormal, fallback, sources, gains, sourceSize, lens, spacing, frameInset);
                int pixel = ((y0 + y) * dimension + x0 + x) * 4;
                pixels[pixel] = Byte(color.R);
                pixels[pixel + 1] = Byte(color.G);
                pixels[pixel + 2] = Byte(color.B);
                pixels[pixel + 3] = fillGaps ? (byte)255 : Byte(color.A);
            }
        }
        if (count < 1024)
        {
            for (int face = 0; face < count; face++)
            {
                cancellation.ThrowIfCancellationRequested();
                BakeFace(face);
            }
        }
        else
            Parallel.For(0, count, new ParallelOptions { CancellationToken = cancellation,
                MaxDegreeOfParallelism = Math.Clamp(System.Environment.ProcessorCount / 2, 1, 2) }, BakeFace);
        return new Atlas(new FootageDepthMesher.Geometry(vertices, normals, uv, Array.Empty<int>()),
            dimension, pixels, !fillGaps, softMask);
    }

    private static Color Sample(Vector3 point, Vector3 normal, Color fallback, FootageDepthConsistency.DepthView[] sources,
        Vector3[] gains, Vector2I size, FootageCameraCalibration.Intrinsics lens, float spacing, float frameInset)
    {
        var sum = new Color(0, 0, 0, 0);
        float total = 0, coverage = 0;
        for (int index = 0; index < sources.Length; index++)
        {
            var view = sources[index];
            var camera = view.Camera;
            var direction = (camera.Origin - point).Normalized();
            float angular = direction.Dot(normal);
            if (angular <= .04f) continue;
            float weight = Project(point, view, size, lens, spacing, frameInset, out float viewCoverage, out var pixel) * angular * angular;
            if (weight <= 0) continue;
            var gain = gains[index];
            sum += new Color(pixel.R * gain.X, pixel.G * gain.Y, pixel.B * gain.Z, 1) * weight;
            total += weight;
            coverage = Math.Max(coverage, viewCoverage);
        }
        if (total <= 1e-6f) return fallback.LinearToSrgb();
        var color = (sum / total).LinearToSrgb();
        color.A = coverage;
        return color;
    }

    private static float Project(Vector3 point, FootageDepthConsistency.DepthView view, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, float spacing, float frameInset, out float coverage, out Color color)
    {
        var cameraPoint = view.Inverse * point;
        float expected = -cameraPoint.Z;
        size = view.PixelSize ?? size;
        coverage = 0;
        color = Colors.Transparent;
        var uv = FootageCameraCalibration.ProjectCameraSpace(view.Calibration ?? lens, cameraPoint);
        if (!float.IsFinite(expected) || expected <= .001f || !uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) return 0;
        float edgeWeight = 1;
        if (frameInset > 0)
        {
            float edge = Math.Min(Math.Min(uv.X, 1 - uv.X), Math.Min(uv.Y, 1 - uv.Y));
            if (edge <= frameInset) return 0;
            edgeWeight = Mathf.SmoothStep(frameInset, frameInset + Math.Min(.08f, frameInset * .5f), edge);
        }
        var pixel = (uv * (Vector2)size - Vector2.One * .5f).Clamp(Vector2.Zero, (Vector2)size - Vector2.One);
        int x = (int)pixel.X, y = (int)pixel.Y;
        int right = Math.Min(x + 1, size.X - 1), bottom = Math.Min(y + 1, size.Y - 1);
        float fx = pixel.X - x, fy = pixel.Y - y, tolerance = 2 * spacing;
        Span<int> samples = stackalloc int[4] { y * size.X + x, y * size.X + right,
            bottom * size.X + x, bottom * size.X + right };
        Span<float> weights = stackalloc float[4] { (1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy };
        var rgba = view.View.Rgba!;
        var mask = view.ProjectionMask;
        bool hasMask = mask != null && mask.LongLength == (long)size.X * size.Y;
        Vector3 sum = Vector3.Zero;
        float total = 0, support = 0;
        for (int i = 0; i < 4; i++)
        {
            int sample = samples[i];
            float measured = view.Result.Depth[sample];
            float distance = Math.Abs(measured - expected);
            if (!float.IsFinite(measured) || measured <= 0 || distance >= tolerance || view.Result.Confidence[sample] == 0) continue;
            int offset = sample * 4;
            float maskValue = (hasMask ? mask![sample] / 255f : 1) * (rgba[offset + 3] / 255f);
            float weight = weights[i] * maskValue * view.Result.Confidence[sample] * (1 - distance / tolerance);
            sum += new Vector3(Linear[rgba[offset]], Linear[rgba[offset + 1]], Linear[rgba[offset + 2]]) * weight;
            total += weight;
            support += weights[i] * maskValue;
        }
        if (total <= 1e-6f) return 0;
        var rgb = sum / total;
        color = new Color(rgb.X, rgb.Y, rgb.Z, 1);
        coverage = edgeWeight * Math.Clamp(support, 0, 1);
        return edgeWeight * total / expected;
    }

    private static bool HasTransparency(byte[] rgba, CancellationToken cancellation)
    {
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if ((i & 65535) == 3) cancellation.ThrowIfCancellationRequested();
            if (rgba[i] != 255) return true;
        }
        return false;
    }

    internal static Vector3[] MatchViews(Vector3[] points, FootageDepthConsistency.DepthView[] views,
        Vector2I size, FootageCameraCalibration.Intrinsics lens, float spacing, float frameInset, Balance balance, CancellationToken cancellation)
    {
        var gains = Enumerable.Repeat(Vector3.One, views.Length).ToArray();
        if (balance == Balance.Off || points.Length < 12) return gains;
        var overlaps = new List<Overlap>();
        var light = new List<float>(2048);
        var red = new List<float>(2048);
        var green = new List<float>(2048);
        var blue = new List<float>(2048);
        int stride = Math.Max(1, (points.Length + 2047) / 2048);
        for (int first = 0; first < views.Length; first++)
        for (int second = first + 1; second < views.Length; second++)
        {
            light.Clear();
            red.Clear();
            green.Clear();
            blue.Clear();
            for (int index = 0; index < points.Length; index += stride)
            {
                cancellation.ThrowIfCancellationRequested();
                var point = points[index];
                if (Project(point, views[first], size, lens, spacing, frameInset, out float referenceCoverage, out var reference) <= 0 ||
                    Project(point, views[second], size, lens, spacing, frameInset, out float peerCoverage, out var candidate) <= 0 ||
                    Math.Min(referenceCoverage, peerCoverage) < .25f) continue;
                float a = Luminance(reference), b = Luminance(candidate);
                if (a is < .035f or > .85f || b is < .035f or > .85f ||
                    Math.Max(reference.R, Math.Max(reference.G, reference.B)) > .94f ||
                    Math.Max(candidate.R, Math.Max(candidate.G, candidate.B)) > .94f) continue;
                light.Add(MathF.Log(a / b));
                if (balance == Balance.ExposureAndColor)
                {
                    AddChannel(red, reference.R, candidate.R);
                    AddChannel(green, reference.G, candidate.G);
                    AddChannel(blue, reference.B, candidate.B);
                }
            }
            if (!Median(light, out float exposure, out float spread)) continue;
            float Channel(List<float> samples) => Median(samples, out float median, out _)
                ? exposure + Math.Clamp(median - exposure, -.4f, .4f) : exposure;
            var delta = balance == Balance.ExposureAndColor
                ? new Vector3(Channel(red), Channel(green), Channel(blue)) : Vector3.One * exposure;
            overlaps.Add(new Overlap(first, second, delta, MathF.Sqrt(light.Count) / (.1f + spread)));
        }

        // Keep the first view in each connected region as its reference. Views with
        // no shared surface retain their original exposure and color.
        var anchored = new bool[views.Length];
        var adjacent = new List<(int View, Vector3 Delta, float Weight)>[views.Length];
        for (int i = 0; i < adjacent.Length; i++) adjacent[i] = new();
        foreach (var edge in overlaps)
        {
            adjacent[edge.First].Add((edge.Second, -edge.Delta, edge.Weight));
            adjacent[edge.Second].Add((edge.First, edge.Delta, edge.Weight));
        }
        var visited = new bool[views.Length];
        var queue = new Queue<int>();
        for (int i = 0; i < views.Length; i++)
        {
            if (visited[i]) continue;
            anchored[i] = visited[i] = true;
            queue.Enqueue(i);
            while (queue.TryDequeue(out int current))
            {
                foreach (var link in adjacent[current])
                {
                    if (visited[link.View]) continue;
                    visited[link.View] = true;
                    queue.Enqueue(link.View);
                }
            }
        }
        var corrections = new Vector3[views.Length];
        float limit = MathF.Log(2);
        // A chain of overlapping shots converges more slowly than a set in
        // which every view overlaps the reference. Stop early for easy graphs
        // but allow longer chains to settle before applying their gains.
        for (int pass = 0; pass < 256; pass++)
        {
            float largestChange = 0;
            for (int view = 0; view < views.Length; view++)
            {
                if (anchored[view]) continue;
                Vector3 sum = Vector3.Zero;
                float weight = 0;
                foreach (var link in adjacent[view])
                {
                    sum += (corrections[link.View] + link.Delta) * link.Weight;
                    weight += link.Weight;
                }
                if (!(weight > 0) || !float.IsFinite(weight)) continue;
                var next = (sum / weight).Clamp(-Vector3.One * limit, Vector3.One * limit);
                if (!next.IsFinite()) continue;
                largestChange = Math.Max(largestChange, (next - corrections[view]).LengthSquared());
                corrections[view] = next;
            }
            if (largestChange < 1e-10f) break;
        }
        for (int i = 0; i < views.Length; i++)
        {
            var offset = corrections[i];
            gains[i] = new Vector3(MathF.Exp(offset.X), MathF.Exp(offset.Y), MathF.Exp(offset.Z));
        }
        return gains;

        static float Luminance(Color color) => color.R * .2126f + color.G * .7152f + color.B * .0722f;
        static void AddChannel(List<float> samples, float reference, float candidate)
        {
            if (reference >= .035f && candidate >= .035f)
                samples.Add(MathF.Log(reference / candidate));
        }
        static bool Median(List<float> samples, out float median, out float spread)
        {
            median = spread = 0;
            if (samples.Count < 12) return false;
            samples.Sort();
            spread = samples[samples.Count * 3 / 4] - samples[samples.Count / 4];
            median = samples[samples.Count / 2];
            return spread <= .35f;
        }
    }

    private static byte Byte(float value) => (byte)Mathf.Round(Math.Clamp(value, 0, 1) * 255);
}
