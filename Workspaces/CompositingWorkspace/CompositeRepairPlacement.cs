using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private static CompositeBuffer MissingRepairCoverage(CompositeBuffer original, Vector2I extent, Rect2I region,
        Image? matte, Image? reference)
    {
        var bytes = new byte[checked(extent.X * extent.Y)];
        if (matte != null && region.HasArea())
        {
            var weight = ReadTemporalCoverage(matte);
            var donor = MemoryMarshal.Cast<byte, Vector4>(reference == null ? Array.Empty<byte>() : TemporalPixels(reference));
            int i = 0;
            for (int y = region.Position.Y; y < region.End.Y; y++)
            for (int x = region.Position.X; x < region.End.X; x++, i++)
            {
                float available = donor.IsEmpty ? 0 : Coverage(donor[i].W);
                bytes[y * extent.X + x] = (byte)Mathf.RoundToInt(255 * weight[i] * (1 - available));
            }
        }
        var result = Buffer(Image.CreateFromData(extent.X, extent.Y, false, Image.Format.L8, bytes),
            original.frame_time, "uncovered clean plate:" + original.source_identity);
        result.channel_layout = "mask_coverage";
        result.color_space = "data";
        result.coordinate_domain = original.coordinate_domain;
        result.pixel_aspect_ratio = original.pixel_aspect_ratio;
        result.InputInterpretation = "White marks requested repair pixels without reliable donor coverage.";
        return result;
    }
    private static Image? ProtectRepairMatte(Image matte, Image? protection, Vector2I size, bool includeProtection = false)
    {
        if (protection == null || protection.IsEmpty()) return null;
        using var resizedMatte = matte.GetSize() == size ? null : (Image)matte.Duplicate();
        using var resizedProtect = protection.GetSize() == size ? null : (Image)protection.Duplicate();
        resizedMatte?.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
        resizedProtect?.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
        var weights = ReadTemporalCoverage(resizedMatte ?? matte);
        var protect = ReadTemporalCoverage(resizedProtect ?? protection);
        var bytes = new byte[checked(weights.Length * 16)];
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int i = 0; i < pixels.Length; i++)
        {
            float remaining = weights[i] * (1 - protect[i]);
            pixels[i] = new Vector4(1, 1, 1, includeProtection ? remaining + protect[i] : remaining);
        }
        return Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes);
    }

    private Image PlaceRepairSource(Image source, Vector2I size, Settings settings, bool srgb,
        RepairMapping? mapping, Rect2I? crop = null)
    {
        float Read(string property, float fallback, float minimum, float maximum)
        {
            float value = Value(settings, property, fallback).AsSingle();
            return float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
        }
        if (!Value(settings, "transform_reference_patch", false).AsBool())
            return _pixels.Transform(source, size, (Vector2)size / 2, 0,
                (Vector2)size / (Vector2)source.GetSize(), Vector2.One / 2, srgb, mapping?.Homography, mapping?.Field, crop: crop);
        var offset = new Vector2(Read("patch_x", 0, -2, 2), Read("patch_y", 0, -2, 2));
        var scale = new Vector2(Read("patch_scale_x", 1, .01f, 20), Read("patch_scale_y", 1, .01f, 20));
        float angle = Mathf.DegToRad(Read("patch_rotation", 0, -360, 360));
        return _pixels.Transform(source, size, (Vector2)size * (Vector2.One / 2 + offset), angle,
            (Vector2)size / (Vector2)source.GetSize() * scale, Vector2.One / 2, srgb, mapping?.Homography, mapping?.Field, crop: crop);
    }

    private static Image? FeatherRepairMatte(Image source, Settings settings)
    {
        int radius = Math.Clamp(Value(settings, "patch_feather", 0).AsInt32(), 0, 64);
        if (radius == 0) return null;
        var size = source.GetSize();
        var values = ReadTemporalCoverage(source);
        FilterMatte(values, size, radius, 1, normalizeEdges: true);
        var bytes = new byte[checked(values.Length * 16)];
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int i = 0; i < pixels.Length; i++) pixels[i] = new Vector4(1, 1, 1, Coverage(values[i]));
        return Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes);
    }

    private static Image? MatchRepairColor(Image source, Image plate, Image matte, Settings settings)
    {
        float strength = Value(settings, "patch_color_match", 0f).AsSingle();
        if (!float.IsFinite(strength) || strength <= 0 || plate.GetSize() != source.GetSize() || matte.GetSize() != source.GetSize())
            return null;
        var bounds = MatteBounds(matte);
        if (!bounds.HasArea()) return null;
        var size = source.GetSize();
        var region = bounds.Grow(12).Intersection(new Rect2I(Vector2I.Zero, size));
        int columns = Math.Min(region.Size.X, 24), rows = Math.Min(region.Size.Y, 24);
        var r = new float[columns * rows];
        var g = new float[r.Length];
        var b = new float[r.Length];
        int count = 0;
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            int px = region.Position.X + ((2 * x + 1) * region.Size.X) / (2 * columns);
            int py = region.Position.Y + ((2 * y + 1) * region.Size.Y) / (2 * rows);
            var coverage = matte.GetPixel(px, py);
            if (coverage.A * coverage.Luminance > .02f) continue;
            var current = source.GetPixel(px, py);
            var reference = plate.GetPixel(px, py);
            if (current.A < .8f || reference.A < .8f) continue;
            var delta = new Vector3(current.R - reference.R, current.G - reference.G, current.B - reference.B);
            if (!delta.IsFinite()) continue;
            r[count] = delta.X;
            g[count] = delta.Y;
            b[count++] = delta.Z;
        }
        if (count < 8) return null;
        Array.Sort(r, 0, count);
        Array.Sort(g, 0, count);
        Array.Sort(b, 0, count);
        var correction = new Vector3(r[count / 2], g[count / 2], b[count / 2]) * Math.Clamp(strength, 0, 1);
        byte[] bytes = TemporalPixels(plate);
        var pixels = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int i = 0; i < pixels.Length; i++)
        {
            ref var color = ref pixels[i];
            if (color.W <= .001f) continue;
            color.X = Math.Max(0, color.X + correction.X);
            color.Y = Math.Max(0, color.Y + correction.Y);
            color.Z = Math.Max(0, color.Z + correction.Z);
        }
        return Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes);
    }

    private Image BlendRepairPatch(Image target, Image patch, Image matte, Settings settings)
    {
        int mode = RepairBlendMode(settings);
        float strength = Math.Clamp(Value(settings, "strength", 1.0).AsSingle(), 0, 1);
        if (mode != (int)CompositeLayer.Blend.Crossfade)
            return _pixels.blend(target, patch, mode, strength, matte, false);
        var size = patch.GetSize();
        var coverage = ReadTemporalCoverage(matte);
        var source = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(patch));
        var bytes = new byte[checked(coverage.Length * 16)];
        var corrected = MemoryMarshal.Cast<byte, Vector4>(bytes);
        for (int i = 0; i < coverage.Length; i++)
            corrected[i] = new Vector4(1, 1, 1, source[i].W > .000001f ? coverage[i] : 0);
        using var available = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes);
        return _pixels.blend(target, patch, mode, strength, available, false);
    }

    private static int RepairBlendMode(Settings settings) => (int)(Value(settings, "patch_blend", 0).AsInt32() switch
    {
        1 => CompositeLayer.Blend.Crossfade,
        2 => CompositeLayer.Blend.Add,
        3 => CompositeLayer.Blend.Multiply,
        4 => CompositeLayer.Blend.Screen,
        _ => CompositeLayer.Blend.Over
    });
}
