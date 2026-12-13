using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static class FootageMonocularDepthCalibration
{
    internal readonly record struct Anchor(float Inverse, float Depth, Vector2 Pixel);
    internal readonly record struct Fit(double Slope, double Offset, float Minimum, float Maximum, int Anchors, double RelativeRms)
    {
        internal float DepthAt(float inverse)
        {
            // Outside the measured anchor range there is no evidence for
            // the model's extrapolation. Keep these pixels unknown.
            if (!float.IsFinite(inverse) || inverse < Minimum - .025f || inverse > Maximum + .025f) return 0;
            double reciprocal = Slope * inverse + Offset;
            return reciprocal > 1e-7 && double.IsFinite(reciprocal) && 1 / reciprocal <= 100_000
                ? (float)(1 / reciprocal) : 0;
        }

        internal float[] Apply(float[] inverse, CancellationToken cancellation)
        {
            var depth = new float[inverse.Length];
            for (int i = 0; i < inverse.Length; i++)
            {
                if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                depth[i] = DepthAt(inverse[i]);
            }
            return depth;
        }
    }

    internal static Fit? Estimate(IEnumerable<Anchor> input, CancellationToken cancellation)
    {
        // Depth Anything's relative output is affine in inverse depth, not
        // in distance. Require positive slope and robustly reject mismatches.
        var anchors = input.Where(a => float.IsFinite(a.Inverse) && a.Inverse is >= 0 and <= 1 &&
                float.IsFinite(a.Depth) && a.Depth > .0001f && a.Pixel.IsFinite())
            .DistinctBy(a => a.Pixel).Take(128).ToArray();
        if (anchors.Length < 6) return null;
        int required = Math.Max(6, (int)Math.Ceiling(anchors.Length * .65));
        var best = new List<int>(anchors.Length);
        var inliers = new List<int>(anchors.Length);
        double bestError = double.PositiveInfinity;
        for (int a = 0; a < anchors.Length - 1; a++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int b = a + 1; b < anchors.Length; b++)
            {
                double span = anchors[b].Inverse - anchors[a].Inverse;
                if (Math.Abs(span) < .12) continue;
                double slope = (1.0 / anchors[b].Depth - 1.0 / anchors[a].Depth) / span;
                double offset = 1.0 / anchors[a].Depth - slope * anchors[a].Inverse;
                if (!double.IsFinite(slope) || slope <= 0 || !double.IsFinite(offset)) continue;
                inliers.Clear();
                double error = 0;
                for (int i = 0; i < anchors.Length; i++)
                {
                    double r = Residual(anchors[i], slope, offset);
                    if (r > .12) continue;
                    inliers.Add(i);
                    error += r * r;
                }
                if (inliers.Count < required || inliers.Count < best.Count ||
                    inliers.Count == best.Count && error >= bestError) continue;
                best.Clear();
                best.AddRange(inliers);
                bestError = error;
            }
        }
        if (best.Count < required) return null;

        // Weighted least squares in inverse depth: relative residuals
        // distribute the influence across near and far anchors.
        double xx = 0, x = 0, weight = 0, xy = 0, y = 0;
        foreach (int i in best)
        {
            var a = anchors[i];
            double w = (double)a.Depth * a.Depth;
            xx += w * a.Inverse * a.Inverse;
            x += w * a.Inverse;
            weight += w;
            xy += a.Depth * a.Inverse;
            y += a.Depth;
        }
        double determinant = weight * xx - x * x;
        if (!double.IsFinite(determinant) || determinant <= 1e-12) return null;
        double scale = (weight * xy - x * y) / determinant;
        double bias = (xx * y - x * xy) / determinant;
        if (!double.IsFinite(scale) || scale <= 0 || !double.IsFinite(bias)) return null;
        var accepted = anchors.Where(a => Residual(a, scale, bias) <= .12).ToArray();
        if (accepted.Length < required) return null;
        float low = accepted.Min(a => a.Inverse), high = accepted.Max(a => a.Inverse);
        if (high - low < .2f || accepted.Max(a => a.Depth) < accepted.Min(a => a.Depth) * 1.2f ||
            accepted.Max(a => a.Pixel.X) - accepted.Min(a => a.Pixel.X) < .15f ||
            accepted.Max(a => a.Pixel.Y) - accepted.Min(a => a.Pixel.Y) < .15f)
            return null;
        double rms = Math.Sqrt(accepted.Average(a => Math.Pow(Residual(a, scale, bias), 2)));
        return rms <= .09 ? new Fit(scale, bias, low, high, accepted.Length, rms) : null;
    }

    private static double Residual(Anchor a, double slope, double offset)
    {
        double predicted = slope * a.Inverse + offset;
        return predicted > 0 && double.IsFinite(predicted) ? Math.Abs(predicted * a.Depth - 1) : double.PositiveInfinity;
    }
}
