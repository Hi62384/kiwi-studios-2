using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal CompositeBuffer? Denoise(Resource document, Resource graph, double time, Settings settings,
        Func<double, CompositeBuffer?> sample, Image? mask = null, bool maskPremultiplied = false)
    {
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0) return Fail("Temporal Denoise needs a valid frame rate.");
        float Setting(string key,float fallback,float minimum,float maximum)
        {float value=Value(settings,key,fallback).AsSingle();return float.IsFinite(value)?Math.Clamp(value,minimum,maximum):fallback;}
        float strength = Setting("strength",.75f,0,1);
        float tolerance = Setting("motion",.15f,.001f,1);
        float edgeProtection = Setting("edge_protection",0,0,1);
        float minimumAgreement = Setting("min_agreement",0,0,1);
        float cut = Setting("cut",.22f,.001f,1);
        float decay=Setting("temporal_decay",1,0,4);
        int direction=Math.Clamp(Value(settings,"temporal_direction",0).AsInt32(),0,2);
        bool invertMask=Value(settings,"invert_mask",false).AsBool();
        int radius = Math.Clamp(Value(settings, "radius", 2).AsInt32(), 1, _temporalDepth == 0 ? 3 : 1);
        if (DraftTemporal(document)) radius = 1;
        var (start, end, layer) = TemporalClipBounds(document, graph, time, settings);
        MotionTrackingDocument? tracking = null;
        double[]? relative = null;
        double trackingTolerance = 1.1 / fps;
        var trackingShot = (Start: double.NegativeInfinity, End: double.PositiveInfinity);
        int alignmentMode = Math.Clamp(Value(settings, "align_mode", Value(settings, "align", false).AsBool() ? 1 : 0).AsInt32(), 0, 3);
        int automaticSearch = Math.Clamp(Value(settings, "align_search", 20).AsInt32(), 4, 48);
        float localMotion = alignmentMode == 2 ? Setting("local_motion", 0, 0, 1) : 0;
        bool learned = alignmentMode == 3 && UsesLearnedFlow(document, settings);
        if (learned) radius = Math.Min(radius, 2);
        if (alignmentMode == 1)
        {
            if (layer == null) return Fail("Use a video layer's processing graph to align denoise samples.");
            using var options = Options(layer);
            tracking = ResolveTracking(options);
            if (tracking == null || !CompositeFootageRelink.SameSource(tracking.footage, Text(layer, "source_path")))
                return Fail("Link planar tracking for this footage to align denoise samples.");
            using var info = ActorVideo.info(tracking.footage);
            trackingTolerance = 1.1 / Math.Clamp(Value(info, "fps", fps).AsDouble(), 1, 240);
            double sourceTime = source_time_for_layer(layer, time);
            trackingShot = SourceShotBounds(layer, sourceTime);
            var pose = MotionTrackingWorkspace.ProjectionAt(tracking, sourceTime, trackingTolerance, trackingShot.Start, trackingShot.End);
            relative = pose == null ? null : FootagePlanarSolver.Inverse(pose);
        }

        _temporalDepth++;
        try
        {
            var reference = sample(time);
            if (reference?.image is not { } frame) return null;
            if (strength <= .000001f) return reference;
            var coverage = mask is { } && !mask.IsEmpty() ? ReadTemporalCoverage(mask, maskPremultiplied) : null;
            if(coverage!=null&&!Array.Exists(coverage,value=>invertMask?value<1:value>0))return reference;
            var maskSize = coverage == null ? Vector2I.Zero : mask!.GetSize();
            using var linear = StraightLinearCopy(reference, frame);
            var source = linear ?? frame;
            byte[] bytes = TemporalPixels(source);
            var pixels = MemoryMarshal.Cast<byte, float>(bytes);
            Vector4[]? accumulators = null;
            int pixelCount=pixels.Length/4;
            Span<double> sourceTimes = stackalloc double[2 * radius + 1];
            int sourceCount = 0;
            if (reference.FootagePath.Length > 0 && double.IsFinite(reference.FootageTime))
                sourceTimes[sourceCount++] = reference.FootageTime;
            var size = source.GetSize();
            var motionGuide = alignmentMode >= 2 && !learned ? CompositeTemporalAlignment.Proxy(source) : null;
            var featurePoints = motionGuide != null ? FootagePointTracker.Detect(motionGuide, 22) : Array.Empty<Vector2>();
            foreach (int side in new[] { -1, 1 })
            {
                if(direction==1&&side>0 || direction==2&&side<0)continue;
                string lastPath = reference.FootagePath;
                for (int offset = 1; offset <= radius; offset++)
                {
                    double at = TemporalSampleTime(layer, time, side * offset, fps);
                    if (!double.IsFinite(at) || at < start - .000001 || at > end + .000001) break;
                    at = Math.Clamp(at, start, end);
                    var other = sample(at);
                    if (other?.image is not { } otherImage)
                    {
                        if (last_error.Length > 0) return null;
                        break;
                    }
                    if (otherImage.GetSize() != size) break;
                    if (other.FootagePath.Length > 0)
                    {
                        if (lastPath.Length > 0 && !CompositeFootageRelink.SameSource(lastPath, other.FootagePath)) break;
                        lastPath = other.FootagePath;
                        if (sourceCount > 0 && double.IsFinite(other.FootageTime))
                        {
                            // Repeated presentation frames are one observation, even when the
                            // composition samples them at several different timeline times.
                            if (sourceTimes[..sourceCount].Contains(other.FootageTime)) continue;
                            sourceTimes[sourceCount++] = other.FootageTime;
                        }
                    }
                    using var neighborLinear = StraightLinearCopy(other, otherImage);
                    var neighborSource = neighborLinear ?? otherImage;
                    double[]? alignment = null;
                    Image? localWarp = null;
                    if (tracking != null)
                    {
                        if (relative == null) break;
                        var map = MotionTrackingWorkspace.ProjectionAt(tracking, source_time_for_layer(layer!, at), trackingTolerance,
                            trackingShot.Start, trackingShot.End);
                        if (map == null) break;
                        alignment = FootagePlanarSolver.Multiply(map, relative);
                    }
                    else if (learned)
                    {
                        var solved = RequestLearnedFlow(source, neighborSource, settings);
                        if (solved == null)
                        {
                            if (SkipUnreliableLearnedFlow()) break;
                            return null;
                        }
                        if (!RepairFramesAgree(source, neighborSource, null, cut, solved.Forward.Map)) break;
                        localWarp = _pixels.Transform(neighborSource, size, (Vector2)size / 2, 0, Vector2.One,
                            Vector2.One / 2, false, null, solved.Forward.Map);
                        neighborSource = localWarp;
                    }
                    else if (motionGuide != null)
                    {
                        var neighborGuide = CompositeTemporalAlignment.Proxy(neighborSource);
                        int search = Math.Min(48, automaticSearch * offset);
                        alignment = CompositeTemporalAlignment.Match(motionGuide, featurePoints, neighborGuide, search);
                        var flow = alignmentMode == 3 ? CompositeDenseFlow.Estimate(motionGuide, neighborGuide,
                            alignment, search, DraftTemporal(document)) : null;
                        if (flow != null)
                        {
                            localWarp = _pixels.Transform(neighborSource, size, (Vector2)size / 2, 0, Vector2.One,
                                Vector2.One / 2, false, null, flow.Map);
                            neighborSource = localWarp;
                            alignment = null;
                        }
                        // Static or low-texture footage may not supply enough
                        // features; accept it only when the unwarped frames agree.
                        else if (alignment == null && !RepairFramesAgree(source, neighborSource, null, cut * .4f)) break;
                        else if (alignmentMode == 3 && alignment != null && !RepairFramesAgree(source, neighborSource, alignment, cut)) break;
                        if (alignment != null && localMotion > 0)
                        {
                            var residual = CompositeTemporalAlignment.LocalResidual(motionGuide, neighborGuide, alignment, 0,
                                Math.Min(48, automaticSearch * offset), DraftTemporal(document));
                            if (residual != null)
                            {
                                var baseAlignment = alignment;
                                Func<Vector2, Vector2> map = uv => FootagePlanarSolver.Map(baseAlignment, uv) + residual(uv) * localMotion;
                                localWarp = _pixels.Transform(neighborSource, size, (Vector2)size / 2, 0, Vector2.One,
                                    Vector2.One / 2, false, null, map);
                                neighborSource = localWarp;
                                // The local warp is already in reference coordinates.
                                alignment = null;
                            }
                        }
                    }
                    using var locallyAligned = localWarp;
                    using var neighbor = alignment == null ? null :
                        _pixels.Transform(neighborSource, size, (Vector2)size / 2, 0, Vector2.One, Vector2.One / 2, false, alignment);
                    var candidate = MemoryMarshal.Cast<byte, float>(TemporalPixels(neighbor ?? neighborSource));
                    int samples = 0, probes = 0, agreement = 0;
                    double mean = 0;
                    int step = Math.Max(1, pixelCount / 1200);
                    for (int p = 0; p < pixelCount; p += step)
                    {
                        int i = p * 4;
                        if (pixels[i + 3] <= .005f) continue;
                        probes++;
                        if (candidate[i + 3] <= .005f) continue;
                        float difference = Difference(pixels, candidate, i);
                        if (!float.IsFinite(difference)) continue;
                        samples++;
                        mean += difference;
                        if (difference < tolerance && Math.Abs(candidate[i + 3] - pixels[i + 3]) <= .15f) agreement++;
                    }
                    // A nearly empty transformed neighbor is not a reliable
                    // match even when its few surviving pixels are similar.
                    if (samples == 0 || (alignment != null || localWarp != null) && samples < probes * .25 || mean / samples > cut || agreement < minimumAgreement * probes) break;
                    for (int p = 0; p < pixelCount; p++)
                    {
                        int i = p * 4;
                        if(coverage!=null)
                        {
                            float selected=SampleTemporalCoverage(coverage,maskSize,p%size.X,p/size.X,size);
                            if(invertMask?selected>=1:selected<=0)continue;
                        }
                        if (pixels[i + 3] <= .005f || Math.Abs(candidate[i + 3] - pixels[i + 3]) > .15f) continue;
                        float distance = Difference(pixels, candidate, i);
                        if (!float.IsFinite(distance) || distance >= tolerance) continue;
                        float weight = (1 - Mathf.SmoothStep(0, tolerance, distance)) * strength / (float)Math.Pow(offset,decay);
                        if (edgeProtection > 0 && weight > 0)
                        {
                            float drift = EdgeDrift(pixels, candidate, p, size);
                            weight *= 1 - edgeProtection * Mathf.SmoothStep(tolerance * .55f, tolerance * 1.5f, drift);
                        }
                        if(!float.IsFinite(weight)||weight<=0)continue;
                        accumulators ??= new Vector4[pixelCount];
                        accumulators[p] += new Vector4(candidate[i], candidate[i + 1], candidate[i + 2], 1) * weight;
                    }
                }
            }
            if (accumulators == null) return reference;
            for (int p = 0; p < accumulators.Length; p++)
            {
                var sum = accumulators[p];
                if (sum.W <= 0) continue;
                float blend = 1;
                if (coverage != null)
                {
                    blend = SampleTemporalCoverage(coverage,maskSize,p%size.X,p/size.X,size);
                    if(invertMask)blend=1-blend;
                }
                for (int channel = 0; channel < 3; channel++)
                {
                    int i = p * 4 + channel;
                    float average = (pixels[i] + sum[channel]) / (1 + sum.W);
                    pixels[i] = Mathf.Lerp(pixels[i], average, blend);
                }
            }
            var result = ProcessStraightColor(reference, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes), "denoise:" + reference.source_identity);
            result.color_space = "linear_srgb";
            if (learned) result.InputInterpretation = "Temporal denoise · learned bidirectional optical flow";
            return result;
        }
        finally { _temporalDepth--; }
    }

    private static float EdgeDrift(ReadOnlySpan<float> reference, ReadOnlySpan<float> candidate, int pixel, Vector2I size)
    {
        int x = pixel % size.X, y = pixel / size.X, i = pixel * 4;
        float a = DenoiseLuma(reference, i), b = DenoiseLuma(candidate, i);
        float drift = 0;
        if (x > 0) drift = Math.Max(drift, GradientDrift(reference, candidate, i - 4, a, b));
        if (x + 1 < size.X) drift = Math.Max(drift, GradientDrift(reference, candidate, i + 4, a, b));
        if (y > 0) drift = Math.Max(drift, GradientDrift(reference, candidate, i - size.X * 4, a, b));
        if (y + 1 < size.Y) drift = Math.Max(drift, GradientDrift(reference, candidate, i + size.X * 4, a, b));
        return drift;
    }

    private static float GradientDrift(ReadOnlySpan<float> reference, ReadOnlySpan<float> candidate, int i, float a, float b)
    {
        if (Math.Min(reference[i + 3], candidate[i + 3]) <= .005f) return 0;
        float c = DenoiseLuma(reference, i), d = DenoiseLuma(candidate, i);
        float difference = Math.Abs((a - c) - (b - d)) / Math.Max(1, Math.Max(Math.Max(a, b), Math.Max(c, d)));
        return float.IsFinite(difference) ? difference : 0;
    }

    private static float DenoiseLuma(ReadOnlySpan<float> pixels, int i) =>
        .2126f * pixels[i] + .7152f * pixels[i + 1] + .0722f * pixels[i + 2];

    private static float Difference(ReadOnlySpan<float> a, ReadOnlySpan<float> b, int i)
    {
        float delta = Math.Max(Math.Abs(a[i] - b[i]), Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2])));
        float radiance = Math.Max(Math.Max(a[i], Math.Max(a[i + 1], a[i + 2])), Math.Max(b[i], Math.Max(b[i + 1], b[i + 2])));
        return delta / Math.Max(1, radiance);
    }
}
