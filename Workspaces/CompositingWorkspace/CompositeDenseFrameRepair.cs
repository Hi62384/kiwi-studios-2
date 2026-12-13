using Godot;
using System;
using System.Runtime.InteropServices;

public partial class CompositingEvaluator
{
    private static CompositeBuffer DenseRepairFrames(Resource document, CompositeBuffer source, Image before, Image after,
        CompositeDenseFlow.Intermediate pair, float fraction, float weight, double time, bool uncertainty, float occlusion,
        bool nativeDetail, bool learned = false)
    {
        var size = before.GetSize();
        var left = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(before));
        var right = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(after));
        int count = checked(size.X * size.Y);
        var detailA = nativeDetail ? CompositeNativeFlowRefinement.Luminance(left, size) : null;
        var detailB = detailA != null ? CompositeNativeFlowRefinement.Luminance(right, size) : null;
        // In addition to the anchors and output, the optional detailed pass
        // retains at most two byte-luminance planes, never full float flow maps.
        byte[] output = uncertainty ? new byte[count] : new byte[checked(count * 16)];
        var colors = uncertainty ? Span<Vector4>.Empty : MemoryMarshal.Cast<byte, Vector4>(output);
        int fallback = 0, disagreements = 0, refined = 0;
        float near = fraction >= .5f ? 1 : 0;
        float threshold = occlusion > 0 ? occlusion : .14f;
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int i = y * size.X + x;
            var uv = (new Vector2(x, y) + Vector2.One * .5f) / (Vector2)size;
            if (!pair.TryMap(uv, out var from, out var to))
            {
                fallback++;
                // Do not invent disoccluded pixels or average two unrelated
                // surfaces. Keep the nearest unwarped recorded observation.
                if (uncertainty) output[i] = 255;
                else colors[i] = Straight(Associated(near > 0 ? right[i] : left[i]));
                continue;
            }
            if (detailA != null && detailB != null &&
                CompositeNativeFlowRefinement.Refine(detailA, detailB, fraction, ref from, ref to)) refined++;
            var a = SampleAssociated(left, size, from);
            var b = SampleAssociated(right, size, to);
            var first = Straight(a); var second = Straight(b);
            float difference = Disagreement(first, second);
            float uncertain = Math.Max(Math.Abs(a.W - b.W), Mathf.SmoothStep(threshold * .5f, threshold * 2, difference));
            if (uncertainty) { output[i] = (byte)Mathf.RoundToInt(Coverage(uncertain) * 255); continue; }
            float mix = weight;
            if (a.W <= .00001f && b.W > .00001f) mix = 1;
            else if (b.W <= .00001f && a.W > .00001f) mix = 0;
            else if (occlusion > 0 && difference > occlusion)
            {
                disagreements++;
                mix = Mathf.Lerp(weight, near, Mathf.SmoothStep(occlusion, occlusion * 2, difference));
            }
            colors[i] = Straight(a.Lerp(b, mix));
        }
        if (uncertainty) return ConfidenceRaster(document, source, size, output, time);
        var result = RepairedFrame(source, time, "interpolated");
        result.image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, output);
        result.color_space = "linear_srgb";
        result.alpha_association = "straight";
        result.InputInterpretation = $"Frame repair · {(learned ? "learned bidirectional optical flow" : "bidirectional dense local motion")} · nearest-anchor fallback {fallback / (double)count:P1}";
        if (nativeDetail)
            result.InputInterpretation += detailA != null && detailB != null
                ? $" · native-resolution refinement {refined / (double)count:P1}"
                : " · native detail unavailable at this raster size";
        if (disagreements > 0) result.InputInterpretation += $" · conflicting anchors {disagreements / (double)count:P1}";
        return result;
    }

    private static Vector4 SampleAssociated(ReadOnlySpan<Vector4> pixels, Vector2I size, Vector2 uv)
    {
        var p = (uv * (Vector2)size - Vector2.One * .5f).Clamp(Vector2.Zero, (Vector2)(size - Vector2I.One));
        int x = (int)p.X, y = (int)p.Y;
        int x1 = Math.Min(size.X - 1, x + 1), y1 = Math.Min(size.Y - 1, y + 1);
        var top = Associated(pixels[y * size.X + x]).Lerp(Associated(pixels[y * size.X + x1]), p.X - x);
        var bottom = Associated(pixels[y1 * size.X + x]).Lerp(Associated(pixels[y1 * size.X + x1]), p.X - x);
        return top.Lerp(bottom, p.Y - y);
    }

    private static Vector4 Associated(Vector4 value)
    {
        float alpha = TemporalAlpha(value.W);
        static float Finite(float x) => float.IsFinite(x) ? x : 0;
        return new Vector4(Finite(value.X) * alpha, Finite(value.Y) * alpha, Finite(value.Z) * alpha, alpha);
    }

    private static Vector4 Straight(Vector4 value) => value.W > .00001f
        ? new Vector4(value.X / value.W, value.Y / value.W, value.Z / value.W, value.W) : Vector4.Zero;

    private static float Disagreement(Vector4 a, Vector4 b)
    {
        if (a.W <= .00001f || b.W <= .00001f) return 0;
        static float Luma(Vector4 v) => .2126f * v.X + .7152f * v.Y + .0722f * v.Z;
        return (Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) + Math.Abs(a.Z - b.Z)) /
            (3 * Math.Max(1, Math.Max(Math.Abs(Luma(a)), Math.Abs(Luma(b)))));
    }
}
