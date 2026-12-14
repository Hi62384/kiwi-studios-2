using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Settings = Godot.Collections.Dictionary;

internal static class FootageDepthEdits
{
    internal const byte Invalid = 0, Measured = 1, Interpolated = 2, Adjusted = 3, Authored = 4;
    internal readonly record struct Stroke(Vector2[] Points, float Radius, bool Restore);
    internal readonly record struct ReferencePlane(Vector2 A, Vector2 B, Vector2 C, Vector3 Normal, float Distance)
    {
        internal bool Valid => A.IsFinite() && B.IsFinite() && C.IsFinite() && Normal.IsFinite() &&
            float.IsFinite(Distance) && Normal.LengthSquared() > .99f && Math.Abs((B - A).Cross(C - A)) > .00001f;
    }
    internal readonly record struct Recipe(float Scale, float Offset, int SmoothRadius, int HoleRadius, float EdgeGap, Stroke[] Strokes,
        ReferencePlane? Plane = null, bool PlaneHolesOnly = false)
    {
        internal static Recipe Read(Settings settings)
        {
            var strokes = new List<Stroke>();
            var raw = settings.GetValueOrDefault("strokes", default(Variant));
            if (raw.VariantType == Variant.Type.Array)
            {
                using var drawing = raw.AsGodotArray();
                for (int i = 0; i < Math.Min(drawing.Count, 256); i++)
                {
                    if (drawing[i].VariantType != Variant.Type.Dictionary) continue;
                    using var item = drawing[i].AsGodotDictionary();
                    float radius = item.GetValueOrDefault("radius", 0).AsSingle();
                    var points = item.GetValueOrDefault("points", Array.Empty<Vector2>()).AsVector2Array();
                    if (radius is > 0 and <= .25f && points.Length is > 0 and <= 4096)
                        strokes.Add(new Stroke(points, radius, item.GetValueOrDefault("restore", false).AsBool()));
                }
            }
            var corners = settings.GetValueOrDefault("plane_corners", Array.Empty<Vector2>()).AsVector2Array();
            ReferencePlane? plane = null;
            if (corners.Length == 3)
            {
                var candidate = new ReferencePlane(corners[0], corners[1], corners[2],
                    settings.GetValueOrDefault("plane_normal", Vector3.Zero).AsVector3(),
                    settings.GetValueOrDefault("plane_distance", 0f).AsSingle());
                if (candidate.Valid) plane = candidate;
            }
            return new Recipe(Number("scale", 1, .001f, 1000), Number("offset", 0, -10000, 10000),
                settings.GetValueOrDefault("smooth_radius", 0).AsInt32(), settings.GetValueOrDefault("hole_radius", 0).AsInt32(),
                Number("edge_gap", .2f, .001f, 1000), strokes.ToArray(), plane,
                settings.GetValueOrDefault("plane_holes_only", false).AsBool());

            float Number(string key, float fallback, float min, float max)
            {
                float value = settings.GetValueOrDefault(key, fallback).AsSingle();
                return float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
            }
        }

        internal Settings Save()
        {
            var strokes = new Godot.Collections.Array<Settings>();
            foreach (var stroke in Strokes)
            {
                using var record = new Settings { ["points"] = stroke.Points, ["radius"] = stroke.Radius, ["restore"] = stroke.Restore };
                strokes.Add(record);
            }
            var saved = new Settings
            {
                ["scale"] = Scale, ["offset"] = Offset, ["smooth_radius"] = SmoothRadius, ["hole_radius"] = HoleRadius,
                ["edge_gap"] = EdgeGap, ["strokes"] = strokes
            };
            if (Plane is { } plane)
            {
                saved["plane_corners"] = new[] { plane.A, plane.B, plane.C };
                saved["plane_normal"] = plane.Normal;
                saved["plane_distance"] = plane.Distance;
                saved["plane_holes_only"] = PlaneHolesOnly;
            }
            return saved;
        }
    }

    internal sealed record Raster(Vector2I Size, byte[] Samples, bool HasConfidence);
    internal sealed record Result(Vector2I Size, byte[] Samples, byte[] Provenance, bool HasConfidence, double Coverage);

    // At most a 4K raster per edit. The original and edited buffers, depth,
    // provenance, brush mask and smoothing scratch all coexist at peak.
    internal const int MaxEditPixels = 8_500_000;

    internal static Result Evaluate(Raster source, Recipe recipe, float scale, CancellationToken cancellation,
        FootageCameraCalibration.Intrinsics? lens = null)
    {
        cancellation.ThrowIfCancellationRequested();
        int width = source.Size.X, height = source.Size.Y;
        if (width <= 0 || height <= 0 || (long)width * height > MaxEditPixels)
            throw new ArgumentException("Depth editing is limited to 8.5 million pixels per operation.");
        int count = width * height;
        var original = MemoryMarshal.Cast<byte, float>(source.Samples);
        int stride = source.HasConfidence ? 3 : 1;
        if (count <= 0 || original.Length != count * stride) throw new ArgumentException("The depth raster is invalid.");
        var depth = new float[count];
        var provenance = new byte[count];
        bool[]? mask = recipe.Strokes.Length == 0 ? null : Paint();
        for (int i = 0; i < count; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            float z = original[i * stride];
            if (Valid(z) && (!source.HasConfidence || float.IsFinite(original[i * stride + 1]) &&
                original[i * stride + 1] > 0) && mask?[i] != true)
            {
                depth[i] = z;
                provenance[i] = Measured;
            }
        }
        int hole = ScaleRadius(recipe.HoleRadius, 12);
        if (hole > 0)
        {
            // Only bridge holes with measured samples in every cardinal direction.
            // Filled samples cannot propagate into adjacent holes during this pass.
            for (int y = 1; y < height - 1; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 1; x < width - 1; x++)
                {
                    int at = y * width + x;
                    if (provenance[at] != Invalid || mask?[at] == true) continue;
                    var left = Find(x, y, -1, 0);
                    var right = Find(x, y, 1, 0);
                    var up = Find(x, y, 0, -1);
                    var down = Find(x, y, 0, 1);
                    if (left.Distance + right.Distance > hole + 1 || up.Distance + down.Distance > hole + 1) continue;
                    float near = Math.Min(Math.Min(left.Depth, right.Depth), Math.Min(up.Depth, down.Depth));
                    float far = Math.Max(Math.Max(left.Depth, right.Depth), Math.Max(up.Depth, down.Depth));
                    if (far - near > recipe.EdgeGap) continue;
                    depth[at] = (Mathf.Lerp(left.Depth, right.Depth, (float)left.Distance / (left.Distance + right.Distance)) +
                        Mathf.Lerp(up.Depth, down.Depth, (float)up.Distance / (up.Distance + down.Distance))) * .5f;
                    provenance[at] = Interpolated;
                }
            }
        }
        int smooth = ScaleRadius(recipe.SmoothRadius, 8);
        if (smooth > 0)
        {
            var horizontal = new float[count];
            Smooth(depth, horizontal, horizontalPass: true);
            Smooth(horizontal, depth, horizontalPass: false);
        }
        if (recipe.Plane is { Valid: true } plane && lens is { } calibration)
        {
            int left = Math.Clamp((int)(Math.Min(plane.A.X, Math.Min(plane.B.X, plane.C.X)) * width), 0, width - 1);
            int right = Math.Clamp((int)(Math.Max(plane.A.X, Math.Max(plane.B.X, plane.C.X)) * width), 0, width - 1);
            int top = Math.Clamp((int)(Math.Min(plane.A.Y, Math.Min(plane.B.Y, plane.C.Y)) * height), 0, height - 1);
            int bottom = Math.Clamp((int)(Math.Max(plane.A.Y, Math.Max(plane.B.Y, plane.C.Y)) * height), 0, height - 1);
            float winding = Math.Sign((plane.B - plane.A).Cross(plane.C - plane.A));
            for (int y = top; y <= bottom; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = left; x <= right; x++)
                {
                    int i = y * width + x;
                    if (mask?[i] == true || (recipe.PlaneHolesOnly && Valid(original[i * stride]) &&
                        (!source.HasConfidence || float.IsFinite(original[i * stride + 1]) && original[i * stride + 1] > 0))) continue;
                    var uv = new Vector2((x + .5f) / width, (y + .5f) / height);
                    if ((plane.B - plane.A).Cross(uv - plane.A) * winding < 0 ||
                        (plane.C - plane.B).Cross(uv - plane.B) * winding < 0 ||
                        (plane.A - plane.C).Cross(uv - plane.C) * winding < 0) continue;
                    var ray = FootageCameraCalibration.WorldRay(calibration, Transform3D.Identity, uv);
                    float denominator = plane.Normal.Dot(ray);
                    if (Math.Abs(denominator) < 1e-6f || !ray.IsFinite()) continue;
                    float distance = plane.Distance / denominator;
                    float z = -ray.Z * distance;
                    if (distance <= 0 || !Valid(z)) continue;
                    depth[i] = z;
                    provenance[i] = Authored;
                }
            }
        }
        var edited = new byte[source.Samples.Length];
        var output = MemoryMarshal.Cast<byte, float>(edited);
        int valid = 0;
        for (int y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x, at = i * stride;
                float z = provenance[i] == Invalid ? float.NaN : depth[i] * recipe.Scale + recipe.Offset;
                if (!Valid(z))
                {
                    output[at] = float.NaN;
                    provenance[i] = Invalid;
                    continue;
                }
                if (provenance[i] == Measured && Math.Abs(z - original[at]) > Math.Max(1e-6f, original[at] * 1e-6f))
                    provenance[i] = Adjusted;
                output[at] = z;
                if (source.HasConfidence && provenance[i] is Measured or Adjusted)
                {
                    output[at + 1] = original[at + 1];
                    output[at + 2] = original[at + 2];
                }
                valid++;
            }
        }
        return new Result(source.Size, edited, provenance, source.HasConfidence, valid / (double)count);

        int ScaleRadius(int radius, int cap) => radius <= 0 ? 0 : Math.Clamp(Mathf.RoundToInt(radius * scale), 1, cap);

        (float Depth, int Distance) Find(int x, int y, int dx, int dy)
        {
            for (int step = 1; step <= hole; step++)
            {
                x += dx; y += dy;
                if ((uint)x >= (uint)width || (uint)y >= (uint)height) break;
                int i = y * width + x;
                if (mask?[i] == true) break;
                if (provenance[i] == Measured) return (depth[i], step);
            }
            return (0, int.MaxValue / 4);
        }

        void Smooth(float[] input, float[] destination, bool horizontalPass)
        {
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    int at = y * width + x;
                    if (provenance[at] == Invalid) continue;
                    float center = input[at], sum = center, weight = 1;
                    for (int delta = -smooth; delta <= smooth; delta++)
                    {
                        int sx = horizontalPass ? x + delta : x;
                        int sy = horizontalPass ? y : y + delta;
                        if (delta == 0 || (uint)sx >= (uint)width || (uint)sy >= (uint)height) continue;
                        int sample = sy * width + sx;
                        float separation = Math.Abs(input[sample] - center);
                        if (provenance[sample] == Invalid || separation >= recipe.EdgeGap) continue;
                        float influence = (1 - separation / recipe.EdgeGap) / (1 + Math.Abs(delta));
                        sum += input[sample] * influence;
                        weight += influence;
                    }
                    destination[at] = sum / weight;
                }
            }
        }

        bool[] Paint()
        {
            var invalid = new bool[count];
            var extent = (Vector2)source.Size;
            foreach (var stroke in recipe.Strokes)
            {
                cancellation.ThrowIfCancellationRequested();
                float radius = Math.Max(.5f, Math.Max(width, height) * stroke.Radius);
                Vector2? previous = null;
                foreach (var uv in stroke.Points)
                {
                    if (!uv.IsFinite()) continue;
                    var point = uv.Clamp(Vector2.Zero, Vector2.One) * extent;
                    if (previous is { } last && point.DistanceSquaredTo(last) < .25f) continue;
                    var origin = previous ?? point;
                    int divisions = Math.Max(1, Mathf.CeilToInt(origin.DistanceTo(point) / Math.Max(1, radius * .5f)));
                    for (int i = 1; i <= divisions; i++) Dab(origin.Lerp(point, (float)i / divisions), radius, !stroke.Restore);
                    previous = point;
                }
            }
            return invalid;

            void Dab(Vector2 point, float radius, bool remove)
            {
                float squared = radius * radius;
                int bottom = Math.Min(height - 1, Mathf.CeilToInt(point.Y + radius));
                for (int y = Math.Max(0, Mathf.FloorToInt(point.Y - radius)); y <= bottom; y++)
                {
                    float dy = y + .5f - point.Y;
                    if (dy * dy > squared) continue;
                    float span = MathF.Sqrt(squared - dy * dy);
                    int left = Math.Max(0, Mathf.CeilToInt(point.X - span - .5f));
                    int right = Math.Min(width - 1, Mathf.FloorToInt(point.X + span - .5f));
                    if (left <= right) System.Array.Fill(invalid, remove, y * width + left, right - left + 1);
                }
            }
        }
    }

    private static bool Valid(float depth) => float.IsFinite(depth) && depth > 0;
}
