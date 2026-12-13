using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal CompositeBuffer? TemporalEffect(Resource document, Resource graph, double time, string kind,
        Settings settings, Func<double, CompositeBuffer?> sample)
    {
        double fps = Number(document, "frame_rate");
        if (!double.IsFinite(fps) || fps <= 0) return Fail($"{kind} needs a valid frame rate.");
        if (_temporalDepth >= 2) return Fail("The graph nests too many temporal effects.");

        bool difference = kind == "Frame Difference";
        bool smooth = kind == "Temporal Smooth";
        bool echo = kind == "Echo Trails";
        static float FiniteSetting(Settings values, string key, float fallback, float maximum)
        {
            float value = Value(values, key, fallback).AsSingle();
            return float.IsFinite(value) ? Math.Clamp(value, 0, maximum) : fallback;
        }
        float strength = FiniteSetting(settings, "strength", .5f, 1);
        float decay = FiniteSetting(settings, "decay", .6f, 1);
        float gain = FiniteSetting(settings, "gain", 1f, 16);
        float falloff = FiniteSetting(settings, "temporal_falloff", 1f, 8);
        float cutThreshold = FiniteSetting(settings, "cut_threshold", 0, 1);
        float motionThreshold = smooth ? FiniteSetting(settings, "motion_threshold", 0, 1) : 0;
        float motionSoftness = smooth ? FiniteSetting(settings, "motion_softness", 0, 1) : 0;
        int directionMode = Math.Clamp(Value(settings, "temporal_direction", 0).AsInt32(), 0, 2);
        bool autoAlign = smooth && Value(settings, "auto_align", false).AsBool();
        bool denseAlign = autoAlign && Value(settings, "dense_motion", false).AsBool();
        bool learned = denseAlign && UsesLearnedFlow(document, settings);
        int alignSearch = Math.Clamp(Value(settings, "align_search", 20).AsInt32(), 4, 48);
        int offset = Math.Clamp(Value(settings, "offset", -1).AsInt32(), -24, 24);
        int spacing = Math.Clamp(Value(settings, "spacing", 2).AsInt32(), 1, 24);
        int radius = smooth || echo ? Math.Clamp(Value(settings, "radius", 3).AsInt32(), 1, 6) : 1;
        if (_temporalDepth > 0 || DraftTemporal(document) || learned) radius = Math.Min(radius, 2);
        if (learned && _temporalDepth > 0) radius = 1;
        var (start, end, layer) = TemporalClipBounds(document, graph, time, settings);

        _temporalDepth++;
        try
        {
            var current = sample(time);
            if (current?.image is not { } frame) return null;
            if (!difference && strength <= 0) return current;

            var size = frame.GetSize();
            using var normalized = StraightLinearCopy(current, frame);
            var sourceImage = normalized ?? frame;
            byte[] bytes = TemporalPixels(sourceImage);
            var output = MemoryMarshal.Cast<byte, float>(bytes);
            int pixelCount = output.Length / 4;
            var guide = autoAlign && !learned ? CompositeTemporalAlignment.Proxy(sourceImage) : null;
            var features = guide != null ? FootagePointTracker.Detect(guide, 22) : Array.Empty<Vector2>();
            float[]? sampleWeights = autoAlign || motionThreshold > 0 ? new float[pixelCount] : null;
            if (sampleWeights != null) Array.Fill(sampleWeights, 1f);
            int probeStep = Math.Max(1, (pixelCount + 1199) / 1200);
            Vector4[]? cutProbes = cutThreshold > 0 && !difference ? new Vector4[(pixelCount + probeStep - 1) / probeStep] : null;
            if (cutProbes != null)
                for (int pixel = 0, probe = 0; pixel < pixelCount; pixel += probeStep, probe++)
                {
                    int i = pixel * 4; var color = TemporalColor(output, i, false);
                    cutProbes[probe] = new Vector4(color.R, color.G, color.B, color.A);
                }
            float totalWeight = smooth ? 1 : 1 - strength;
            if (echo) totalWeight = 1;
            for (int i = 0; i < output.Length; i += 4)
            {
                float alpha = TemporalAlpha(output[i + 3]) * (difference ? 1 : totalWeight);
                var color = TemporalColor(output, i, false);
                output[i] = color.R * alpha;
                output[i + 1] = color.G * alpha;
                output[i + 2] = color.B * alpha;
                output[i + 3] = alpha;
            }

            int added = 0;
            for (int direction = -1; direction <= (smooth ? 1 : -1); direction += 2)
            {
            if (smooth && (directionMode == 1 && direction > 0 || directionMode == 2 && direction < 0)) continue;
            string lastPath = current.FootagePath;
            for (int index = 1; index <= radius; index++)
            {
                int delta = smooth ? direction * index : echo ? -index * spacing : offset;
                if (delta == 0 || echo && index > 1 && decay == 0) break;
                double at = TemporalSampleTime(layer, time, delta, fps);
                if (!double.IsFinite(at) || at < start - .000001 || at > end + .000001 || Math.Abs(at - time) < .000001)
                    break;
                if (sample(Math.Clamp(at, start, end)) is not { image: { } neighbor } buffer)
                {
                    if (last_error.Length > 0) return null;
                    break;
                }
                if (neighbor.GetSize() != size) return Fail($"{kind} requires frames of the same size.");
                if (!difference && buffer.FootagePath.Length > 0)
                {
                    if (lastPath.Length > 0 && !CompositeFootageRelink.SameSource(lastPath, buffer.FootagePath)) break;
                    lastPath = buffer.FootagePath;
                }

                using var normalizedNeighbor = StraightLinearCopy(buffer, neighbor);
                var neighborSource = normalizedNeighbor ?? neighbor;
                var neighborGuide = guide == null ? null : CompositeTemporalAlignment.Proxy(neighborSource);
                int search = Math.Min(48, alignSearch * index);
                double[]? alignment = guide == null || neighborGuide == null ? null :
                    CompositeTemporalAlignment.Match(guide, features, neighborGuide, search);
                CompositeDenseFlow.Field? flow;
                if (learned)
                {
                    var solved = RequestLearnedFlow(sourceImage, neighborSource, settings);
                    if (solved == null)
                    {
                        if (SkipUnreliableLearnedFlow()) break;
                        return null;
                    }
                    flow = solved.Forward;
                    if (!RepairFramesAgree(sourceImage, neighborSource, null,
                        cutThreshold > 0 ? cutThreshold : .22f, flow.Map)) break;
                }
                else flow = denseAlign && guide != null && neighborGuide != null
                    ? CompositeDenseFlow.Estimate(guide, neighborGuide, alignment, search, DraftTemporal(document)) : null;
                // Smooth stationary, low-texture footage even when there are
                // too few features for a motion fit, provided frames agree.
                if (autoAlign && flow == null && alignment == null && !RepairFramesAgree(sourceImage, neighborSource, null,
                    cutThreshold > 0 ? cutThreshold * .4f : .04f)) break;
                if (flow != null) alignment = null;
                using var aligned = flow != null
                    ? _pixels.Transform(neighborSource, size, (Vector2)size / 2, 0, Vector2.One, Vector2.One / 2, false, null, flow.Map)
                    : alignment == null ? null : _pixels.Transform(neighborSource, size,
                        (Vector2)size / 2, 0, Vector2.One, Vector2.One / 2, false, alignment);
                var candidate = MemoryMarshal.Cast<byte, float>(TemporalPixels(aligned ?? neighborSource));
                if (cutProbes != null)
                {
                    double sum = 0; int compared = 0;
                    for (int pixel = 0, probe = 0; pixel < pixelCount; pixel += probeStep, probe++)
                    {
                        if (alignment != null || flow != null)
                        {
                            var uv = new Vector2((pixel % size.X + .5f) / size.X, (pixel / size.X + .5f) / size.Y);
                            var mapped = flow != null ? flow.Map(uv) : FootagePlanarSolver.Map(alignment!, uv);
                            if (!mapped.IsFinite() || mapped.X < 0 || mapped.Y < 0 || mapped.X > 1 || mapped.Y > 1) continue;
                        }
                        var prior = cutProbes[probe]; var color = TemporalColor(candidate, pixel * 4, false);
                        if (prior.W <= .005f && color.A <= .005f) continue;
                        sum += Math.Min(1, (Math.Abs(prior.X * prior.W - color.R * color.A) +
                            Math.Abs(prior.Y * prior.W - color.G * color.A) + Math.Abs(prior.Z * prior.W - color.B * color.A)) / 3 +
                            Math.Abs(prior.W - color.A));
                        compared++;
                    }
                    if (compared > 0 && sum / compared > cutThreshold) break;
                }
                if (difference)
                {
                    for (int i = 0; i < output.Length; i += 4)
                    {
                        float alpha = TemporalAlpha(candidate[i + 3]);
                        var color = TemporalColor(candidate, i, false);
                        output[i] = Math.Abs(output[i] - color.R * alpha) * gain;
                        output[i + 1] = Math.Abs(output[i + 1] - color.G * alpha) * gain;
                        output[i + 2] = Math.Abs(output[i + 2] - color.B * alpha) * gain;
                        output[i + 3] = Math.Max(output[i + 3], alpha);
                    }
                }
                else
                {
                    float weight = smooth ? strength / MathF.Pow(index, falloff) : echo ? strength * MathF.Pow(decay, index - 1) : strength;
                    for (int i = 0; i < output.Length; i += 4)
                    {
                        int pixel = i / 4;
                        if (alignment != null || flow != null)
                        {
                            var uv = new Vector2((pixel % size.X + .5f) / size.X, (pixel / size.X + .5f) / size.Y);
                            var mapped = flow != null ? flow.Map(uv) : FootagePlanarSolver.Map(alignment!, uv);
                            if (!mapped.IsFinite() || mapped.X < 0 || mapped.Y < 0 || mapped.X > 1 || mapped.Y > 1) continue;
                        }
                        var color = TemporalColor(candidate, i, false);
                        float effectiveWeight = weight;
                        if (motionThreshold > 0)
                        {
                            float currentAlpha = output[i + 3];
                            float referenceCoverage = currentAlpha / sampleWeights![pixel];
                            float inverse = currentAlpha > .000001f ? 1 / currentAlpha : 0;
                            float colorDifference = referenceCoverage > .005f && color.A > .005f
                                ? (Math.Abs(output[i] * inverse - color.R) + Math.Abs(output[i + 1] * inverse - color.G) +
                                    Math.Abs(output[i + 2] * inverse - color.B)) / 3 : 0;
                            float change = Math.Max(colorDifference, Math.Abs(referenceCoverage - color.A));
                            if (change > motionThreshold)
                            {
                                if (motionSoftness <= 0 || change >= motionThreshold + motionSoftness) continue;
                                effectiveWeight *= 1 - Mathf.SmoothStep(motionThreshold, motionThreshold + motionSoftness, change);
                            }
                        }
                        if (sampleWeights != null) sampleWeights[pixel] += effectiveWeight;
                        float alpha = color.A * effectiveWeight;
                        output[i] += color.R * alpha;
                        output[i + 1] += color.G * alpha;
                        output[i + 2] += color.B * alpha;
                        output[i + 3] += alpha;
                    }
                    totalWeight += weight;
                }
                added++;
            }
            }

            if (added == 0 && !difference) return current;
            for (int i = 0; i < output.Length; i += 4)
            {
                float alpha = output[i + 3];
                float inverseAlpha = alpha > .000001f && (!difference || added > 0) ? 1 / alpha : 0;
                for (int channel = 0; channel < 3; channel++) output[i + channel] *= inverseAlpha;
                if (!difference) output[i + 3] = Math.Clamp(alpha / (sampleWeights?[i / 4] ?? totalWeight), 0, 1);
            }
            var result = ProcessStraightColor(current, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes),
                $"{kind}:{current.source_identity}");
            result.color_space = "linear_srgb";
            result.frame_time = time;
            result.FootagePath = "";
            result.FootageTime = double.NaN;
            if (learned) result.InputInterpretation = "Temporal smooth · learned bidirectional optical flow";
            return result;
        }
        finally { _temporalDepth--; }
    }

    private static byte[] TemporalPixels(Image image)
    {
        if (image.GetFormat() == Image.Format.Rgbaf && !image.HasMipmaps()) return image.GetData();
        using var copy = (Image)image.Duplicate();
        if (copy.HasMipmaps()) copy.ClearMipmaps();
        copy.Convert(Image.Format.Rgbaf);
        return copy.GetData();
    }

    private static Color TemporalColor(ReadOnlySpan<float> pixels, int index, bool srgb)
    {
        var color = new Color(float.IsFinite(pixels[index]) ? pixels[index] : 0,
            float.IsFinite(pixels[index + 1]) ? pixels[index + 1] : 0,
            float.IsFinite(pixels[index + 2]) ? pixels[index + 2] : 0, TemporalAlpha(pixels[index + 3]));
        return srgb ? color.SrgbToLinear() : color;
    }
    private static float TemporalAlpha(float alpha) => float.IsFinite(alpha) ? Math.Clamp(alpha, 0, 1) : 0;
}
