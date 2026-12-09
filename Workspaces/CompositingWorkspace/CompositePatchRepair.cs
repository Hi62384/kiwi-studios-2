using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? EvaluateRepair(Resource document, string kind, Settings settings, double time,
        Func<string, double, CompositeBuffer?> input, RepairOutput view, bool useReferenceDepth)
    {
        var source = input("image", time);
        if (source == null) return null;
        if (Value(settings, "limit_range", false).AsBool())
        {
            double start = Value(settings, "active_start", 0d).AsDouble();
            double end = Value(settings, "active_end", Number(document, "duration")).AsDouble();
            if (!double.IsFinite(start) || !double.IsFinite(end) || start > end)
                return Fail(kind + " needs a valid active range.");
            if (time < start || time > end)
            {
                if (view == RepairOutput.MissingCoverage && source.image is { } original)
                    return MissingRepairCoverage(source, original.GetSize(), default, null, null);
                return view == RepairOutput.Plate ? Transparent(document, time) : source;
            }
        }
        double maskOffset = Value(settings, "mask_time_offset", 0d).AsDouble();
        var shift = new Vector2(Value(settings, "mask_x", 0f).AsSingle(), Value(settings, "mask_y", 0f).AsSingle());
        if (!double.IsFinite(maskOffset) || !shift.IsFinite()) return Fail(kind + " needs finite mask offsets.");
        double MaskTime(double at) => Math.Clamp(at + maskOffset, 0, Math.Max(0, Number(document, "duration")));
        var mask = input("mask", MaskTime(time));
        if (mask?.image is not { } image) return null;
        using var canonicalImage = mask.alpha_association == "premultiplied"
            ? CoverageImage(ReadTemporalCoverage(image, true), image.GetSize()) : null;
        using var canonicalMask = canonicalImage == null ? null : mask.WithImage(canonicalImage);
        if (canonicalMask != null)
        {
            canonicalMask.alpha_association = "straight";
            canonicalMask.color_space = "linear_srgb";
            mask = canonicalMask;
            image = canonicalImage!;
        }
        using var translated = shift.IsZeroApprox() ? null : TranslateRepairMask(mask, image, shift);
        using var translatedImage = translated?.image;
        var protectionBuffer = input("protect", time);
        var protection = protectionBuffer?.image;
        using var canonicalProtection = protection != null && protectionBuffer!.alpha_association == "premultiplied"
            ? CoverageImage(ReadTemporalCoverage(protection, true), protection.GetSize()) : null;
        protection = canonicalProtection ?? protection;
        if (last_error.Length > 0) return null;
        if (kind == "Patch Repair")
        {
            using var gated = ProtectRepairMatte(translatedImage ?? image, protection, source.image?.GetSize() ?? image.GetSize());
            using var masked = gated == null ? null : (translated ?? mask).WithImage(gated);
            return PatchRepair(source, masked ?? translated ?? mask, settings);
        }
        var reference = input("reference", time);
        var depth = Value(settings, "align", false).AsBool() && Value(settings, "patch_alignment_model", 0).AsInt32() == 2
            ? input("depth", time) : null;
        Image? ReferenceMask(double at)
        {
            if (at < 0 || at > Number(document, "duration")) return null;
            var sampled = input("mask", MaskTime(at));
            if (sampled?.image is not { } raster) return null;
            using var canonicalDonor = sampled.alpha_association == "premultiplied"
                ? CoverageImage(ReadTemporalCoverage(raster, true), raster.GetSize()) : null;
            using var donorBuffer = canonicalDonor == null ? null : sampled.WithImage(canonicalDonor);
            if (donorBuffer != null)
            {
                donorBuffer.alpha_association = "straight";
                donorBuffer.color_space = "linear_srgb";
                sampled = donorBuffer;
                raster = canonicalDonor!;
            }
            using var shifted = shift.IsZeroApprox() ? null : TranslateRepairMask(sampled, raster, shift);
            var donorMask = shifted?.image ?? raster;
            var donorProtectionBuffer = input("protect", at);
            var donorProtection = donorProtectionBuffer?.image;
            using var canonicalDonorProtection = donorProtection != null && donorProtectionBuffer!.alpha_association == "premultiplied"
                ? CoverageImage(ReadTemporalCoverage(donorProtection, true), donorProtection.GetSize()) : null;
            donorProtection = canonicalDonorProtection ?? donorProtection;
            if (last_error.Length > 0)
            {
                if (shifted != null) donorMask.Dispose();
                return null;
            }
            var combined = ProtectRepairMatte(donorMask, donorProtection, donorMask.GetSize(), includeProtection: true);
            if (combined == null) return shifted == null ? (Image)raster.Duplicate() : donorMask;
            if (shifted != null) donorMask.Dispose();
            return combined;
        }
        return last_error.Length == 0 ? CleanPlate(document, source, translated ?? mask, reference, settings, time,
            Value(settings, "reject_reference_matte", false).AsBool() ? ReferenceMask : null, view, protection, depth,
            useReferenceDepth && depth != null ? at => input("reference_depth", at) : null) : null;
    }

    private CompositeBuffer TranslateRepairMask(CompositeBuffer mask, Image image, Vector2 offset)
    {
        var size = image.GetSize();
        var pixels = (Vector2)size;
        var translated = mask.WithImage(_pixels.Transform(image, size, pixels * (.5f * Vector2.One + offset), 0,
            Vector2.One, Vector2.One / 2, mask.color_space == "srgb"));
        translated.color_space = "linear_srgb";
        return translated;
    }

    private CompositeBuffer? PatchRepair(CompositeBuffer source, CompositeBuffer matte, Settings settings)
    {
        if (source.image is not { } image || matte.image is not { } mask) return null;
        float strength = Math.Clamp(Value(settings, "strength", 1f).AsSingle(), 0, 1);
        if (strength < .0001f) return source;
        int mode = Value(settings, "mode", 0).AsInt32();
        if (mode == 2 && _inpaint is { Result.IsCompleted: false })
            return Fail(WaitingForInpaint + " processing the selected area on the CPU.");
        int passes = Math.Clamp(Value(settings, "passes", 12).AsInt32(), 1, 48);
        bool guideEdges = Value(settings, "inpaint_method", 0).AsInt32() == 1;
        float edgeAmount = Math.Clamp(Value(settings, "inpaint_edge_preservation", .6f).AsSingle(), 0, 1);
        int radius = Math.Clamp(Value(settings, "inpaint_radius", 1).AsInt32(), 1, 8);
        var extent = image.GetSize();
        float[] ReadCoverage()
        {
            if (mask.GetSize() == extent) return ReadTemporalCoverage(mask);
            using var resized = (Image)mask.Duplicate();
            if (resized.HasMipmaps()) resized.ClearMipmaps();
            resized.Resize(extent.X, extent.Y, Image.Interpolation.Bilinear);
            return ReadTemporalCoverage(resized);
        }
        var alpha = ReadCoverage();
        Rect2I roi = new(extent, Vector2I.Zero);
        Vector2I end = Vector2I.Zero;
        for (int y = 0; y < extent.Y; y++) for (int x = 0; x < extent.X; x++)
        {
            float weight = alpha[y * extent.X + x];
            if (!(weight > .0001f)) continue;
            roi.Position = roi.Position.Min(new Vector2I(x, y));
            end = end.Max(new Vector2I(x + 1, y + 1));
        }
        if (end.X <= roi.Position.X || end.Y <= roi.Position.Y) return source;
        var margin = Vector2I.One * radius;
        roi.Position = (roi.Position - margin).Max(Vector2I.Zero);
        roi.Size = (end + margin).Min(extent) - roi.Position;
        int width = roi.Size.X, height = roi.Size.Y, length = checked(width * height);
        if (length > 3_000_000) return Fail("Patch Repair needs a smaller matte or a clean plate for the missing area.");

        using var linear = StraightLinearCopy(source, image);
        var outputBytes = TemporalPixels(linear ?? image);
        var pixels = MemoryMarshal.Cast<byte, float>(outputBytes);
        if (mode == 2) return LocalInpaint(source, settings, roi, extent, outputBytes, alpha, strength);
        if (mode == 1)
        {
            int dx = Mathf.RoundToInt(Math.Clamp(Value(settings, "clone_x", .1f).AsSingle(), -1, 1) * extent.X);
            int dy = Mathf.RoundToInt(Math.Clamp(Value(settings, "clone_y", 0f).AsSingle(), -1, 1) * extent.Y);
            if (dx == 0 && dy == 0) return source;
            bool changed = false;
            // Read each donor before it can be modified, even when donor and destination overlap.
            for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
            {
                int y = dy < 0 ? roi.End.Y - 1 - row : roi.Position.Y + row;
                int x = dy == 0 && dx < 0 ? roi.End.X - 1 - column : roi.Position.X + column;
                int sampleX = x + dx, sampleY = y + dy;
                if ((uint)sampleX >= (uint)extent.X || (uint)sampleY >= (uint)extent.Y) continue;
                int at = (y * extent.X + x) * 4;
                float weight = alpha[at / 4] * strength;
                if (weight <= .0001f) continue;
                int from = (sampleY * extent.X + sampleX) * 4;
                float a = pixels[at + 3] * (1 - weight), b = pixels[from + 3] * weight;
                float coverage = a + b;
                for (int channel = 0; channel < 3; channel++)
                    pixels[at + channel] = coverage > .000001f
                        ? (pixels[at + channel] * a + pixels[from + channel] * b) / coverage : 0;
                pixels[at + 3] = coverage;
                changed = true;
            }
            if (!changed) return source;
            var clone = ProcessStraightColor(source, Image.CreateFromData(extent.X, extent.Y, false, Image.Format.Rgbaf, outputBytes),
                "clone_patch:" + source.source_identity);
            clone.color_space = "linear_srgb";
            return clone;
        }
        var field = new Vector4[length];
        var known = new bool[length];
        var missing = new List<int>();
        var queue = new Queue<int>();
        int Pixel(int x, int y) => ((roi.Position.Y + y) * extent.X + roi.Position.X + x) * 4;
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            int index = y * width + x, at = Pixel(x, y);
            float a = pixels[at + 3];
            field[index] = new Vector4(pixels[at] * a, pixels[at + 1] * a, pixels[at + 2] * a, a);
            known[index] = alpha[at / 4] < .001f;
            if (!known[index]) missing.Add(index);
        }
        if (missing.Count == 0) return source;
        if (missing.Count == length) return Fail("Patch Repair needs some visible pixels around the matte.");
        int[] neighbors = new int[4];
        void Adjacent(int index)
        {
            int x = index % width;
            neighbors[0] = x > 0 ? index - 1 : -1;
            neighbors[1] = x < width - 1 ? index + 1 : -1;
            neighbors[2] = index >= width ? index - width : -1;
            neighbors[3] = index < length - width ? index + width : -1;
        }
        var queued = new bool[length];
        foreach (int index in missing)
        {
            Adjacent(index);
            foreach (int next in neighbors)
            {
                if (next < 0 || !known[next]) continue;
                queued[index] = true;
                queue.Enqueue(index);
                break;
            }
        }
        while (queue.TryDequeue(out int index))
        {
            Adjacent(index);
            var sum = Vector4.Zero;
            int found = 0;
            foreach (int next in neighbors)
            {
                if (next < 0) continue;
                if (known[next]) { found++; sum += field[next]; }
                else if (!queued[next]) { queued[next] = true; queue.Enqueue(next); }
            }
            if (found == 0) continue;
            field[index] = sum / found;
            known[index] = true;
        }

        // Red-black relaxation keeps the surrounding pixels fixed while smoothing the filled region.
        int cost = radius > 1 ? 2 : 1;
        int iterations = Math.Min(passes, Math.Max(1, 24_000_000 / (missing.Count * cost)));
        for (int iteration = 0; iteration < iterations; iteration++)
        for (int parity = 0; parity < 2; parity++)
        foreach (int index in missing)
        {
            if (((index / width + index % width) & 1) != parity) continue;
            Adjacent(index);
            var total = Vector4.Zero;
            float weight = 0;
            foreach (int next in neighbors) Include(next, 1);
            if (radius > 1)
            {
                int x = index % width;
                float influence = 1f / radius;
                Include(x >= radius ? index - radius : -1, influence);
                Include(x + radius < width ? index + radius : -1, influence);
                Include(index >= width * radius ? index - width * radius : -1, influence);
                Include(index + width * radius < length ? index + width * radius : -1, influence);
            }
            if (weight > 0) field[index] = total / weight;

            void Include(int next, float influence)
            {
                if (next < 0) return;
                if (guideEdges && edgeAmount > 0)
                {
                    float contrast = field[index].DistanceSquaredTo(field[next]);
                    influence /= 1 + 24 * edgeAmount * contrast;
                }
                weight += influence;
                total += field[next] * influence;
            }
        }
        foreach (int index in missing)
        {
            int at = Pixel(index % width, index / width);
            float factor = alpha[at / 4] * strength;
            var repair = field[index];
            var before = new Vector4(pixels[at] * pixels[at + 3], pixels[at + 1] * pixels[at + 3],
                pixels[at + 2] * pixels[at + 3], pixels[at + 3]);
            repair = before.Lerp(repair, factor);
            float inverse = repair.W > .000001f ? 1 / repair.W : 0;
            pixels[at] = repair.X * inverse;
            pixels[at + 1] = repair.Y * inverse;
            pixels[at + 2] = repair.Z * inverse;
            pixels[at + 3] = repair.W;
        }
        var output = ProcessStraightColor(source, Image.CreateFromData(extent.X, extent.Y, false, Image.Format.Rgbaf, outputBytes),
            "patch:" + source.source_identity);
        output.color_space = "linear_srgb";
        output.InputInterpretation = "Spatial repair estimates missing pixels from the visible boundary.";
        return output;
    }
}
