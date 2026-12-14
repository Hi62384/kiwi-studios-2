using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeDepthNodes
{
    internal const string Merge = "Depth Merge", Remap = "Depth Remap", Fog = "Depth Fog", Visualize = "Depth Visualization", Edge = "Depth Edge";
    internal static readonly string[] Names = [Merge, Remap, Fog, Visualize, Edge];
    internal static bool Contains(string kind) => kind is Merge or Remap or Fog or Visualize or Edge;
    internal static string[] Inputs(string kind) => kind switch
    {
        Merge => ["depth", "foreground_depth"],
        Fog => ["image", "depth"],
        _ => ["depth"]
    };
    internal static string Output(string kind) => kind is Merge or Remap ? "depth" : kind == Edge ? "mask" : "image";
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? EvaluateDepthNode(string kind, Settings settings, CompositeBuffer? depth,
        Func<string, CompositeBuffer?> input)
    {
        // Native scene/decode inputs may be queued. Do not replace the
        // upstream retryable state (or its actual failure) with a type error.
        if (last_error.Length > 0) return null;
        if (depth?.image is not { } frame || frame.IsEmpty() || depth.depth_convention != "view_z")
            return Fail(kind + " needs view-space depth.");

        var size = frame.GetSize();
        if (kind == CompositeDepthNodes.Merge)
        {
            var foreground = input("foreground_depth");
            if (last_error.Length > 0) return null;
            if (foreground?.image is not { } otherFrame || otherFrame.IsEmpty() ||
                foreground.depth_convention != "view_z")
                return Fail("Depth Merge needs two valid view-space depth passes.");
            if (!CompatibleDepth(depth, foreground))
                return Fail($"Depth Merge needs compatible units and camera references ({depth.depth_units}/{foreground.depth_units}, {depth.camera_reference}/{foreground.camera_reference}).");
            if (!AlignedRaster(depth, foreground))
                return Fail($"Depth Merge needs aligned rasters (size {size}/{otherFrame.GetSize()}, domain {depth.coordinate_domain}/{foreground.coordinate_domain}, pixel aspect {depth.pixel_aspect_ratio}/{foreground.pixel_aspect_ratio}, conflicting lens {ConflictingLens(depth, foreground)}).");

            var depths = ValidDepthSpan(depth, out var bytes);
            var other = ValidDepthSpan(foreground);
            bool farthest = Value(settings, "farthest", false).AsBool();
            for (int i = 0; i < depths.Length; i++)
            {
                float a = depths[i], b = other[i];
                depths[i] = !KnownDepth(a) ? KnownDepth(b) ? b : 0
                    : !KnownDepth(b) ? a : farthest ? Math.Max(a, b) : Math.Min(a, b);
            }
            var result = DepthResult(depth, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, bytes), "depth-merge");
            if (result.camera_reference == "") result.camera_reference = foreground.camera_reference;
            result.LensMapping ??= foreground.LensMapping;
            return result;
        }

        if (kind == CompositeDepthNodes.Remap)
        {
            float scale = Value(settings, "scale", 1f).AsSingle(), bias = Value(settings, "offset", 0f).AsSingle();
            if (!float.IsFinite(scale) || scale <= 0 || !float.IsFinite(bias))
                return Fail("Depth Remap requires a positive scale and a finite offset.");

            var depths = ValidDepthSpan(depth, out var bytes);
            for (int i = 0; i < depths.Length; i++)
            {
                float mapped = depths[i] * scale + bias;
                depths[i] = KnownDepth(depths[i]) && KnownDepth(mapped) ? mapped : 0;
            }
            var result = DepthResult(depth, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, bytes), "depth-remap");
            if (depth.depth_units == "relative" && Value(settings, "calibrate_to_meters", false).AsBool())
            {
                result.depth_units = "meters";
                result.InputInterpretation = "Relative depth calibrated with the authored scale and offset.";
            }
            return result;
        }

        if (kind == CompositeDepthNodes.Edge) return DepthEdges(depth, size, settings);

        float near = Value(settings, "near", .1f).AsSingle();
        float far = Value(settings, "far", 20f).AsSingle();
        if (!float.IsFinite(near) || !float.IsFinite(far) || near < 0 || near >= far)
            return Fail(kind + " needs an ordered near and far range.");

        var distance = ValidDepthSpan(depth);
        float inverseRange = 1 / (far - near);
        if (kind == CompositeDepthNodes.Visualize)
        {
            var bytes = new byte[checked(distance.Length * 16)];
            var output = MemoryMarshal.Cast<byte, Vector4>(bytes);
            bool invert = Value(settings, "near_white", false).AsBool();
            for (int i = 0; i < distance.Length; i++)
            {
                if (!KnownDepth(distance[i])) continue;
                float tone = Coverage((distance[i] - near) * inverseRange);
                if (invert) tone = 1 - tone;
                output[i] = new Vector4(tone, tone, tone, 1);
            }
            return ChannelResult(depth, size, bytes, "RGBA");
        }

        var source = input("image");
        if (last_error.Length > 0) return null;
        if (depth.depth_units != "meters" || source?.image is not { } color || !AlignedRaster(depth, source))
            return Fail("Depth Fog needs an aligned image and view-space depth in meters.");

        var colorBytes = TemporalPixels(color);
        var pixels = MemoryMarshal.Cast<byte, Vector4>(colorBytes);
        var fog = Value(settings, "color", new Color(.55f, .64f, .7f)).AsColor().SrgbToLinear();
        float density = Math.Max(0, Value(settings, "density", .1f).AsSingle());
        float mix = Coverage(Value(settings, "mix", 1f).AsSingle());
        float desaturate = Coverage(Value(settings, "desaturation", 0f).AsSingle());
        bool srgb = source.color_space == "srgb", premultiplied = source.alpha_association == "premultiplied";
        for (int i = 0; i < distance.Length; i++)
        {
            var pixel = StraightLinear(pixels[i], srgb, premultiplied);
            if (KnownDepth(distance[i]))
            {
                float opticalDepth = Math.Clamp(distance[i] - near, 0, far - near) * density;
                float weight = Coverage((1 - MathF.Exp(-opticalDepth)) * mix * fog.A);
                if (desaturate > 0)
                {
                    float gray = pixel.X * .2126f + pixel.Y * .7152f + pixel.Z * .0722f;
                    float amount = weight * desaturate;
                    pixel.X = Mathf.Lerp(pixel.X, gray, amount);
                    pixel.Y = Mathf.Lerp(pixel.Y, gray, amount);
                    pixel.Z = Mathf.Lerp(pixel.Z, gray, amount);
                }
                pixel.X = Mathf.Lerp(pixel.X, fog.R, weight);
                pixel.Y = Mathf.Lerp(pixel.Y, fog.G, weight);
                pixel.Z = Mathf.Lerp(pixel.Z, fog.B, weight);
            }
            pixels[i] = pixel;
        }
        return ChannelResult(source, size, colorBytes, "RGBA");
    }

    private static bool CompatibleDepth(CompositeBuffer first, CompositeBuffer second)
    {
        if (first.depth_units != second.depth_units) return false;
        bool unknownCamera = first.camera_reference == "" || second.camera_reference == "";
        return unknownCamera ? first.depth_units == "meters" : SameDepthCamera(first.camera_reference, second.camera_reference);
    }

    private static bool SameDepthCamera(string first, string second)
    {
        first = first.Trim();
        second = second.Trim();
        if (string.Equals(first, second, StringComparison.Ordinal)) return true;
        static bool IsAssetPath(string reference) =>
            reference.Contains('/') || reference.Contains('\\') || reference.GetExtension().Length > 0;
        return IsAssetPath(first) && IsAssetPath(second) && CompositeFootageRelink.SameSource(first, second);
    }

    private static float[] ValidDepthPixels(CompositeBuffer buffer)
        => ValidDepthSpan(buffer).ToArray();

    private static Span<float> ValidDepthSpan(CompositeBuffer buffer)
        => ValidDepthSpan(buffer, out _);

    private static Span<float> ValidDepthSpan(CompositeBuffer buffer, out byte[] bytes)
    {
        var values = DepthPixelSpan(buffer.image!, out bytes);
        if (buffer.validity is not { } validity || validity.GetSize() != buffer.image!.GetSize()) return values;
        var mask = DepthPixelSpan(validity);
        for (int i = 0; i < values.Length; i++)
            if (!KnownDepth(mask[i])) values[i] = 0;
        return values;
    }

    private static CompositeBuffer DepthResult(CompositeBuffer source, Vector2I size, float[] samples, string identity)
        => DepthResult(source, FloatImage(size, samples, Image.Format.Rf), identity);

    private static CompositeBuffer DepthResult(CompositeBuffer source, Image image, string identity)
    {
        var result = DepthBuffer(image, source.frame_time, identity);
        result.pixel_aspect_ratio = source.pixel_aspect_ratio;
        result.coordinate_domain = source.coordinate_domain;
        result.depth_units = source.depth_units;
        result.camera_reference = source.camera_reference;
        result.LensMapping = source.LensMapping;
        return result;
    }

    private static CompositeBuffer DepthEdges(CompositeBuffer depth, Vector2I size, Settings settings)
    {
        var distance = ValidDepthSpan(depth);
        float threshold = Math.Max(0, Value(settings, "threshold", .05f).AsSingle());
        float softness = Math.Max(.00001f, Value(settings, "softness", .15f).AsSingle());
        var bytes = new byte[checked(distance.Length * 16)];
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        static float Delta(float value, float neighbor) => KnownDepth(neighbor) ? Math.Abs(value - neighbor) : 0;
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int i = y * size.X + x;
            float value = distance[i];
            if (!KnownDepth(value)) continue;
            float delta = 0;
            if (x > 0) delta = Math.Max(delta, Delta(value, distance[i - 1]));
            if (x + 1 < size.X) delta = Math.Max(delta, Delta(value, distance[i + 1]));
            if (y > 0) delta = Math.Max(delta, Delta(value, distance[i - size.X]));
            if (y + 1 < size.Y) delta = Math.Max(delta, Delta(value, distance[i + size.X]));
            float coverage = Mathf.SmoothStep(threshold, threshold + softness, delta);
            pixels[i] = new Vector4(coverage, coverage, coverage, 1);
        }
        return ChannelResult(depth, size, bytes, "mask_coverage");
    }

    private static bool KnownDepth(float depth) => float.IsFinite(depth) && depth > 0;

    private static bool AlignedRaster(CompositeBuffer first, CompositeBuffer second) =>
        first.image!.GetSize() == second.image!.GetSize() && first.coordinate_domain == second.coordinate_domain &&
        Mathf.IsEqualApprox(first.pixel_aspect_ratio, second.pixel_aspect_ratio) && !ConflictingLens(first, second);

    private static bool ConflictingLens(CompositeBuffer first, CompositeBuffer second) =>
        first.LensMapping is { } a && second.LensMapping is { } b &&
        (a.Distorted != b.Distorted || !CompositeCgiShot.SameLens(a.Lens, b.Lens));
}
