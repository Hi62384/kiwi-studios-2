using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal CompositeBuffer? SmoothMatte(Resource document, Resource graph, double time, Settings settings,
        Func<double, CompositeBuffer?> sampleMask, Func<double, CompositeBuffer?>? sampleGuide)
    {
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0 || !double.IsFinite(time)) return Fail("Temporal Matte needs a valid frame time and rate.");
        int radius = Math.Clamp(Value(settings, "radius", 2).AsInt32(), 1, _temporalDepth > 0 || DraftTemporal(document) ? 1 : 3);
        float Setting(string name, float fallback, float minimum, float maximum)
        {
            float value = Value(settings, name, fallback).AsSingle();
            return float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
        }
        float strength = Setting("strength", .65f, 0, 1);
        float edgeTolerance = Setting("tolerance", .4f, .02f, 1);
        float cut = Setting("cut", .22f, .03f, .7f);
        float decay = Setting("temporal_decay", 1f, 0, 4);
        int search = Math.Clamp(Value(settings, "motion_search", 20).AsInt32(), 4, 48);
        bool denseMotion = Value(settings, "dense_motion", false).AsBool();
        bool learned = denseMotion && UsesLearnedFlow(document, settings);
        if (learned)
        {
            if (sampleGuide == null) return Fail("Connect original footage to the Guide input for learned matte motion.");
            radius = Math.Min(radius, 2);
        }
        bool holdCore = Value(settings, "hold_core", true).AsBool();
        bool stabilizeHardEdges = Value(settings, "stabilize_hard_edges", false).AsBool();
        int direction = Math.Clamp(Value(settings, "temporal_direction", 0).AsInt32(), 0, 2);
        var (start, end, layer) = TemporalClipBounds(document, graph, time, settings);

        _temporalDepth++;
        try
        {
            var source = sampleMask(time);
            if (source?.image is not { } frame || frame.IsEmpty()) return null;
            var size = frame.GetSize();
            var current = ReadTemporalCoverage(frame, source.alpha_association == "premultiplied");
            if (strength <= 0) return CoverageResult(source, current, size, time);
            float[]? sums = null, weights = null;
            CompositeBuffer? guide = sampleGuide?.Invoke(time);
            if (sampleGuide != null && guide?.image == null) return null;
            using var guideCopy = guide is { image: { } guideImage } ? LinearRepairCopy(guide, guideImage) : null;
            var guideRaster = guideCopy ?? guide?.image;
            var features = guideRaster == null || learned ? null : CompositeTemporalAlignment.Proxy(guideRaster);
            var points = features == null ? Array.Empty<Vector2>() : FootagePointTracker.Detect(features, 20);
            bool changed = false;
            foreach (int side in new[] { -1, 1 })
            {
                if (direction == 1 && side > 0 || direction == 2 && side < 0) continue;
                for (int index = 1; index <= radius; index++)
                {
                    double at = TemporalSampleTime(layer, time, side * index, fps);
                    if (!double.IsFinite(at) || at < start - 1e-7 || at > end + 1e-7) break;
                    at = Math.Clamp(at, start, end);
                    double[]? motion = null;
                    CompositeDenseFlow.Field? flow = null;
                    if (sampleGuide != null && guideRaster != null && (features != null || learned))
                    {
                        var otherGuide = sampleGuide(at);
                        if (otherGuide?.image is not { } otherFrame) return null;
                        if (otherFrame.GetSize() != guideRaster.GetSize()) break;
                        if (guide!.FootagePath.Length > 0 && otherGuide.FootagePath.Length > 0)
                        {
                            if (!CompositeFootageRelink.SameSource(guide.FootagePath, otherGuide.FootagePath)) break;
                        }
                        using var otherCopy = LinearRepairCopy(otherGuide, otherFrame);
                        var otherRaster = otherCopy ?? otherFrame;
                        if (learned)
                        {
                            var solved = RequestLearnedFlow(guideRaster, otherRaster, settings);
                            if (solved == null)
                            {
                                if (SkipUnreliableLearnedFlow()) break;
                                return null;
                            }
                            flow = solved.Forward;
                            if (!RepairFramesAgree(guideRaster, otherRaster, null, cut, flow.Map)) break;
                        }
                        else
                        {
                            var neighborGuide = CompositeTemporalAlignment.Proxy(otherRaster);
                            int motionSearch = Math.Min(48, search * index);
                            motion = CompositeTemporalAlignment.Match(features!, points, neighborGuide, motionSearch);
                            if (denseMotion) flow = CompositeDenseFlow.Estimate(features!, neighborGuide, motion, motionSearch, DraftTemporal(document));
                        }
                        // Dense motion has its own bidirectional and photometric gates;
                        // otherwise retain the existing conservative planar/static check.
                        if (flow != null) motion = null;
                        else if (!RepairFramesAgree(guideRaster, otherRaster, motion, motion == null ? cut * .4f : cut)) break;
                    }
                    var otherMask = sampleMask(at);
                    if (otherMask?.image is not { } maskFrame) return null;
                    if (maskFrame.GetSize() != size) break;
                    var neighbor = ReadTemporalCoverage(maskFrame, otherMask.alpha_association == "premultiplied");
                    if (!MatteOverlapAgrees(current, neighbor, size, motion, cut, flow)) break;
                    float temporalWeight = strength / Mathf.Pow(index, decay);
                    for (int y = 0; y < size.Y; y++)
                    for (int x = 0; x < size.X; x++)
                    {
                        int atPixel = y * size.X + x;
                        float alpha = current[atPixel];
                        bool solid = alpha <= .005f || alpha >= .995f;
                        bool boundary = stabilizeHardEdges && solid &&
                            (x > 0 && Math.Abs(current[atPixel - 1] - alpha) >= .25f ||
                             x + 1 < size.X && Math.Abs(current[atPixel + 1] - alpha) >= .25f ||
                             y > 0 && Math.Abs(current[atPixel - size.X] - alpha) >= .25f ||
                             y + 1 < size.Y && Math.Abs(current[atPixel + size.X] - alpha) >= .25f);
                        if (holdCore && solid && !boundary) continue;
                        if (!FindNeighborCoverage(neighbor, size, x, y, motion, out float value, flow)) continue;
                        float difference = Math.Abs(value - alpha);
                        if (difference <= .00001f || !boundary && difference >= edgeTolerance) continue;
                        float weight = boundary
                            ? temporalWeight * .35f
                            : temporalWeight * (1 - Mathf.SmoothStep(0, edgeTolerance, difference));
                        if (weight <= 0) continue;
                        sums ??= (float[])current.Clone();
                        weights ??= new float[current.Length];
                        sums[atPixel] += value * weight;
                        weights[atPixel] += weight;
                        changed = true;
                    }
                }
            }
            if (!changed) return CoverageResult(source, current, size, time);
            var bytes = new byte[checked(current.Length * 4 * sizeof(float))];
            var pixels = MemoryMarshal.Cast<byte, float>(bytes);
            for (int i = 0; i < current.Length; i++)
            {
                int j = i * 4;
                pixels[j] = pixels[j + 1] = pixels[j + 2] = sums![i] / (1 + weights![i]);
                pixels[j + 3] = 1;
            }
            var result = MatteResult(source, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes), time);
            if (learned) result.InputInterpretation = "Temporal matte · learned bidirectional optical flow";
            return result;
        }
        finally { _temporalDepth--; }
    }

    private static CompositeBuffer MatteResult(CompositeBuffer source, Image image, double time)
    {
        var result = Process(source, image, "temporal_matte:" + source.source_identity);
        result.channel_layout = "mask_coverage";
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        result.frame_time = time;
        return result;
    }

    private static CompositeBuffer CoverageResult(CompositeBuffer source, float[] coverage, Vector2I size, double time)
        => MatteResult(source, CoverageImage(coverage, size), time);

    private static Image CoverageImage(float[] coverage, Vector2I size)
    {
        var bytes = new byte[checked(coverage.Length * 4 * sizeof(float))];
        var pixels = MemoryMarshal.Cast<byte, float>(bytes);
        for (int i = 0; i < coverage.Length; i++)
        {
            int at = i * 4;
            pixels[at] = pixels[at + 1] = pixels[at + 2] = coverage[i];
            pixels[at + 3] = 1;
        }
        return Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes);
    }

    internal static float[] ReadTemporalCoverage(Image image, bool premultiplied = false)
    {
        var result = new float[checked(image.GetWidth() * image.GetHeight())];
        if (image.GetFormat() == Image.Format.L8)
        {
            var bytes = image.GetData();
            for (int i = 0; i < result.Length; i++) result[i] = bytes[i] / 255f;
            return result;
        }
        if (image.GetFormat() == Image.Format.Rgba8)
        {
            var bytes = image.GetData();
            const float byteScale = 1f / (255 * 255);
            for (int i = 0; i < result.Length; i++)
            {
                int p = i * 4;
                float luminance = .2126f * bytes[p] + .7152f * bytes[p + 1] + .0722f * bytes[p + 2];
                result[i] = premultiplied ? luminance / 255f : luminance * bytes[p + 3] * byteScale;
            }
            return result;
        }
        using var copy = image.GetFormat() == Image.Format.Rgbaf ? null : (Image)image.Duplicate();
        copy?.Convert(Image.Format.Rgbaf);
        var pixels = MemoryMarshal.Cast<byte, float>((copy ?? image).GetData());
        for (int i = 0; i < result.Length; i++)
        {
            int p = i * 4;
            float coverage = .2126f * pixels[p] + .7152f * pixels[p + 1] + .0722f * pixels[p + 2];
            if (!premultiplied) coverage *= pixels[p + 3];
            result[i] = float.IsFinite(coverage) ? Math.Clamp(coverage, 0, 1) : 0;
        }
        return result;
    }

    private static float SampleTemporalCoverage(float[] coverage,Vector2I extent,int x,int y,Vector2I output)
    {
        if(extent.X<=0||extent.Y<=0||output.X<=0||output.Y<=0||coverage.Length!=extent.X*extent.Y)return 0;
        if(extent==output)return coverage[y*extent.X+x];
        double sx=Math.Clamp((x+.5)*extent.X/output.X-.5,0,extent.X-1);
        double sy=Math.Clamp((y+.5)*extent.Y/output.Y-.5,0,extent.Y-1);
        int x0=(int)sx,y0=(int)sy,x1=Math.Min(x0+1,extent.X-1),y1=Math.Min(y0+1,extent.Y-1);
        float tx=(float)(sx-x0),ty=(float)(sy-y0);
        return Mathf.Lerp(Mathf.Lerp(coverage[y0*extent.X+x0],coverage[y0*extent.X+x1],tx),
            Mathf.Lerp(coverage[y1*extent.X+x0],coverage[y1*extent.X+x1],tx),ty);
    }

    private static bool MatteOverlapAgrees(float[] current, float[] neighbor, Vector2I size, double[]? motion, float limit,
        CompositeDenseFlow.Field? flow = null)
    {
        double delta = 0, coverage = 0;
        int valid = 0, total = 0;
        int strideX = Math.Max(1, size.X / 48), strideY = Math.Max(1, size.Y / 48);
        // Sample on a grid rather than a flattened stride so the same columns don't repeat.
        for (int y = strideY / 2; y < size.Y; y += strideY)
        for (int x = strideX / 2; x < size.X; x += strideX)
        {
            total++;
            if (!FindNeighborCoverage(neighbor, size, x, y, motion, out float value, flow)) continue;
            valid++;
            float alpha = current[y * size.X + x];
            delta += Math.Abs(value - alpha);
            coverage += Math.Max(value, alpha);
        }
        // A transform that maps almost the whole frame out of view is not a
        // reliable match, even if the few remaining samples happen to be empty.
        if (total == 0 || valid * 4 < total) return false;
        return coverage < .001 || delta <= coverage * limit;
    }

    private static bool FindNeighborCoverage(float[] pixels, Vector2I size, int x, int y, double[]? motion, out float value,
        CompositeDenseFlow.Field? flow = null)
    {
        if (motion == null && flow == null)
        {
            value = pixels[y * size.X + x];
            return true;
        }
        var uv = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
        var p = flow != null ? flow.Map(uv) : FootagePlanarSolver.Map(motion!, uv);
        value = 0;
        if (!p.IsFinite() || p.X < 0 || p.X >= 1 || p.Y < 0 || p.Y >= 1) return false;
        float u = Math.Clamp(p.X * size.X - .5f, 0, size.X - 1);
        float v = Math.Clamp(p.Y * size.Y - .5f, 0, size.Y - 1);
        int x0 = (int)u, y0 = (int)v;
        int x1 = Math.Min(size.X - 1, x0 + 1), y1 = Math.Min(size.Y - 1, y0 + 1);
        value = Mathf.Lerp(Mathf.Lerp(pixels[y0 * size.X + x0], pixels[y0 * size.X + x1], u - x0),
            Mathf.Lerp(pixels[y1 * size.X + x0], pixels[y1 * size.X + x1], u - x0), v - y0);
        return true;
    }
}
