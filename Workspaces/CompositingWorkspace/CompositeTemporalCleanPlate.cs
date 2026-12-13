using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? TemporalCleanPlate(CompositeBuffer original, Resource? video, Image matte,
        Settings settings, double time, double start, int count, Func<double, Image?>? referenceMask, RepairOutput view,
        Image? protection, CompositeBuffer? depth, Func<double, CompositeBuffer?>? referenceDepth)
    {
        if (original.image is not { } target || video?.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
            return Fail("Choose a video reference layer for the clean range.");
        if (FootageReader is not { } reader) return Fail("The clean range needs the footage preview decoder.");
        string path = Text(video, "source_path");
        using var format = ActorVideo.info(path);
        double end = Value(settings, "reference_end", 1.0).AsDouble();
        double duration = Value(format, "duration", 0.0).AsDouble();
        if (!double.IsFinite(end) || end <= start || start >= duration || end > duration + 1e-5)
            return Fail("Set a clean reference range inside the source video.");
        if (!CleanPlateWithinShot(video, original, time, start, end))
            return Fail("Set the clean reference range inside the current shot.");

        bool align = Value(settings, "align", false).AsBool();
        var projection = align ? CleanPlateAlignment(video, original, time, format, settings, depth, referenceDepth) : null;
        if (align && projection == null) return null;
        var size = target.GetSize();
        using var resized = matte.GetSize() == size ? null : (Image)matte.Duplicate();
        resized?.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
        using var feathered = FeatherRepairMatte(resized ?? matte, settings);
        using var protectedMatte = ProtectRepairMatte(feathered ?? resized ?? matte, protection, size);
        var coverage = protectedMatte ?? feathered ?? resized ?? matte;
        var crop = MatteBounds(coverage);
        if (!crop.HasArea())
            return view switch
            {
                RepairOutput.Plate => ProcessStraightColor(original, Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgbaf),
                    "empty clean plate"),
                RepairOutput.MissingCoverage => MissingRepairCoverage(original, size, crop, null, null),
                _ => original
            };
        if (Value(settings, "patch_color_match", 0f).AsSingle() > 0)
            crop = crop.Grow(12).Intersection(new Rect2I(Vector2I.Zero, size));
        if ((long)crop.Size.X * crop.Size.Y * count > 20_000_000)
            return Fail("The repair area is too large for this many reference samples. Shorten the sample count or use a smaller mask.");

        long sourcePixels = (long)Value(format, "width", 0).AsInt32() * Value(format, "height", 0).AsInt32();
        long remaining = CompositeFootageFrames.Budget - Math.Min(CompositeFootageFrames.Budget - 4_000_000, sourcePixels * 8);
        int limit = (int)Math.Clamp(remaining / (8 * (count + 1)), 1, 4_000_000);
        var frames = new List<(Image Image, double Time)>(count);
        var fields = LayerFieldMode(video);
        var inputColor = LayerInputColor(video);
        var used = new HashSet<double>();
        string pending = "";
        string unavailable = "";
        try
        {
            for (int i = 0; i < count; i++)
            {
                double at = Math.Min(duration - .000001, start + (end - start) * i / (count - 1));
                var decoded = reader.Frame(path, at, limit, fields, inputColor);
                if (decoded.Image == null)
                {
                    if (CompositeSceneRenderHost.Pending(decoded.Error)) pending = decoded.Error;
                    else unavailable = decoded.Error;
                    continue;
                }
                if (!used.Add(decoded.Time)) continue;
                if (!CleanPlateWithinShot(video, original, time, decoded.Time, decoded.Time)) continue;
                frames.Add(((Image)decoded.Image.Duplicate(), decoded.Time));
            }
            if (pending.Length > 0) return Fail(pending);
            if (frames.Count < 3)
            {
                if (view == RepairOutput.MissingCoverage)
                {
                    using var local = coverage.GetRegion(crop);
                    return MissingRepairCoverage(original, size, crop, local, null);
                }
                return Fail(unavailable.Length > 0 ? unavailable : "Choose a range with three different, usable reference frames.");
            }
            var crops = new List<byte[]>(frames.Count);
            // The current matte identifies a known obstruction in the target
            // presentation frame. That frame is not a clean observation at
            // those pixels. Do not infer source identity from composition time,
            // and do not apply the target mask to a manually relocated donor.
            bool sameTarget = double.IsFinite(original.FootageTime) &&
                original.FootagePath.Length > 0 &&
                CompositeFootageRelink.SameSource(original.FootagePath, path) &&
                !Value(settings, "transform_reference_patch", false).AsBool();
            int currentReference = -1;
            double speed = Number(video, "playback_speed");
            if (referenceMask != null && (!double.IsFinite(speed) || speed <= 0))
                return Fail("The reference video speed must be positive.");
            foreach (var (frame, sourceTime) in frames)
            {
                var mapping = projection?.Invoke(sourceTime);
                if (last_error.Length > 0) return null;
                if (align && mapping == null) continue;
                using var warped = PlaceRepairSource(frame, size, settings, frame.GetFormat() != Image.Format.Rgbah, mapping, crop);
                byte[] pixels = warped.GetData();
                if (referenceMask != null)
                {
                    double timelineTime = Number(video, "start_time") + (sourceTime - Number(video, "source_time_offset")) / speed;
                    using var obstruction = referenceMask(timelineTime);
                    if (obstruction == null)
                    {
                        if (last_error.Length > 0) return null;
                        continue;
                    }
                    using var alignedMask = PlaceRepairSource(obstruction, size, settings, false, mapping, crop);
                    var removed = ReadTemporalCoverage(alignedMask);
                    var candidate = MemoryMarshal.Cast<byte, Vector4>(pixels);
                    for (int pixel = 0; pixel < candidate.Length; pixel++)
                        if (removed[pixel] > .08f) candidate[pixel].W = 0;
                }
                if (sameTarget && Math.Abs(sourceTime - original.FootageTime) <= .0000005)
                    currentReference = crops.Count;
                crops.Add(pixels);
            }
            int minimum = referenceMask == null ? 3 : 2;
            if (crops.Count < minimum && view != RepairOutput.MissingCoverage)
                return Fail("The repair range has too few unoccluded reference frames.");
            float tolerance = Value(settings, "reference_agreement", .15f).AsSingle();
            tolerance = float.IsFinite(tolerance) ? Math.Clamp(tolerance, 0, 1) : .15f;
            // Use the authored obstruction rather than its feathered/protected
            // output, which can include clear background around the edge.
            using var obstructionRegion = currentReference >= 0 && tolerance > 0
                ? (resized ?? matte).GetRegion(crop) : null;
            var knownOcclusion = obstructionRegion == null ? null : ReadTemporalCoverage(obstructionRegion);
            var selected = SelectTemporalColors(crops, crop.Size, minimum, tolerance, currentReference, knownOcclusion);
            using var patch = Image.CreateFromData(crop.Size.X, crop.Size.Y, false, Image.Format.Rgbaf, selected);
            using var localMatte = coverage.GetRegion(crop);
            if (view == RepairOutput.MissingCoverage)
                return MissingRepairCoverage(original, size, crop, localMatte, patch);
            using var sourceLinear = StraightLinearCopy(original, target);
            var linearTarget = sourceLinear ?? target;
            using var originalRegion = linearTarget.GetRegion(crop);
            using var matched = MatchRepairColor(originalRegion, patch, localMatte, settings);
            string detail = TemporalCoverageReport(patch, localMatte);
            if (view == RepairOutput.Plate)
            {
                using var blank = Image.CreateEmpty(crop.Size.X, crop.Size.Y, false, Image.Format.Rgbaf);
                using var maskedPatch = _pixels.blend(blank, matched ?? patch, (int)CompositeLayer.Blend.Over, 1, localMatte, false);
                var plate = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgbaf);
                plate.BlitRect(maskedPatch, new Rect2I(Vector2I.Zero, crop.Size), crop.Position);
                var extracted = ProcessStraightColor(original, plate, "temporal plate");
                extracted.InputInterpretation = detail;
                return extracted;
            }
            using var blended = BlendRepairPatch(originalRegion, matched ?? patch, localMatte, settings);
            var output = (Image)linearTarget.Duplicate();
            if (output.GetFormat() != Image.Format.Rgbaf) output.Convert(Image.Format.Rgbaf);
            output.BlitRect(blended, new Rect2I(Vector2I.Zero, crop.Size), crop.Position);
            var result = ProcessStraightColor(original, output, "temporal-clean:" + original.source_identity + ":" + start + ":" + end + ":" + count);
            result.InputInterpretation = detail;
            return result;
        }
        finally
        {
            foreach (var frame in frames) frame.Image.Dispose();
        }
    }

    internal static byte[] SelectTemporalColors(IReadOnlyList<byte[]> frames, Vector2I size, int minimum = 3, float tolerance = .15f,
        int currentReference = -1, float[]? currentOcclusion = null)
    {
        var result = new byte[checked(size.X * size.Y * sizeof(float) * 4)];
        if (frames.Count > 7) throw new ArgumentOutOfRangeException(nameof(frames));
        foreach (var frame in frames)
            if (frame.Length != result.Length) throw new ArgumentException("Reference rasters must have matching extents.", nameof(frames));
        minimum = Math.Clamp(minimum, 1, 7);
        tolerance = float.IsFinite(tolerance) ? Math.Clamp(tolerance, 0, 1) : .15f;
        var output = MemoryMarshal.Cast<byte, Vector4>(result);
        if (currentOcclusion != null && (currentOcclusion.Length != output.Length ||
            currentReference < 0 || currentReference >= frames.Count))
            throw new ArgumentException("The current-frame obstruction must match a reference raster.", nameof(currentOcclusion));
        Span<Vector4> samples = stackalloc Vector4[7];
        for (int i = 0; i < output.Length; i++)
        {
            bool excludeCurrent = tolerance > 0 && currentOcclusion != null && currentOcclusion[i] > .08f;
            int valid = 0;
            for (int frame = 0; frame < frames.Count; frame++)
            {
                if (excludeCurrent && frame == currentReference) continue;
                var value = MemoryMarshal.Cast<byte, Vector4>(frames[frame])[i];
                if (value.W > .001f && value.IsFinite()) samples[valid++] = value;
            }
            // After rejecting a known obstruction, two distinct agreeing
            // observations are sufficient. Without that evidence retain the
            // existing minimum; one surviving reference is never consensus.
            int needed = excludeCurrent ? Math.Min(minimum, 2) : minimum;
            if (valid < needed) continue;
            int best = -1, bestSupport = 0;
            float smallest = float.PositiveInfinity;
            for (int candidate = 0; candidate < valid; candidate++)
            {
                float distance = 0;
                int support = 0;
                for (int peer = 0; peer < valid; peer++)
                {
                    var a = samples[candidate];
                    var b = samples[peer];
                    if (tolerance > 0)
                    {
                        // A clean pixel needs repeated, consistent observations;
                        // a single moving foreground or conflicting surface is
                        // not evidence of the hidden background. Relative HDR
                        // distances preserve the meaning of the tolerance above 1.
                        float difference = ReferenceDifference(a, b);
                        if (difference > tolerance) continue;
                        distance += difference;
                    }
                    else
                    {
                        var difference = (a - b).Abs();
                        distance += difference.X + difference.Y + difference.Z + difference.W;
                    }
                    support++;
                }
                if (support < bestSupport || support == bestSupport && distance >= smallest) continue;
                best = candidate;
                bestSupport = support;
                smallest = distance;
            }
            // Keep the chosen sample's actual color rather than synthesizing
            // a false intermediate. Transparent holes feed the existing missing
            // coverage output and preserve the original image in the composite.
            int required = tolerance > 0 ? Math.Max(2, valid / 2 + 1) : valid;
            if (best >= 0 && bestSupport >= required) output[i] = samples[best];
        }
        return result;
    }

    private static float ReferenceDifference(Vector4 a, Vector4 b)
    {
        static float Relative(float x, float y)
        {
            float scale = Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
            return Math.Abs(x / scale - y / scale);
        }
        return Math.Max(Math.Max(Relative(a.X, b.X), Relative(a.Y, b.Y)),
            Math.Max(Relative(a.Z, b.Z), Math.Abs(a.W - b.W)));
    }

    private static Rect2I MatteBounds(Image matte)
    {
        var size = matte.GetSize();
        var coverage = ReadTemporalCoverage(matte);
        var minimum = size;
        var maximum = Vector2I.Zero;
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            if (coverage[y * size.X + x] <= .0001f) continue;
            minimum = minimum.Min(new Vector2I(x, y));
            maximum = maximum.Max(new Vector2I(x + 1, y + 1));
        }
        return maximum.X > minimum.X && maximum.Y > minimum.Y ? new Rect2I(minimum, maximum - minimum) : default;
    }

    private static string TemporalCoverageReport(Image plate, Image matte)
    {
        var size = plate.GetSize();
        int columns = Math.Min(32, size.X);
        int rows = Math.Min(32, size.Y);
        double selected = 0, visible = 0;
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            int px = ((2 * x + 1) * size.X) / (2 * columns);
            int py = ((2 * y + 1) * size.Y) / (2 * rows);
            var mask = matte.GetPixel(px, py);
            float coverage = Coverage(mask.A * mask.Luminance);
            selected += coverage;
            if (plate.GetPixel(px, py).A > .001f) visible += coverage;
        }
        if (selected <= .001) return "Temporal repair · no sampled matte coverage";
        double fraction = visible / selected;
        return $"Temporal repair · observed references cover about {fraction:P0} of the matte" +
            (fraction < .995 ? " · gaps need another reference or spatial repair" : "");
    }
}
