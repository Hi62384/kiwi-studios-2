using Godot;
using System;

// A native-raster, subpixel correction of an already reliable bidirectional
// correspondence. It does not create a new motion witness where the proxy
// was unknown. Two byte-luminance planes bound the extra raster memory.
internal static class CompositeNativeFlowRefinement
{
    internal const int MaximumPixels = 8 * 1024 * 1024;

    internal static FootageLumaFrame? Luminance(ReadOnlySpan<Vector4> pixels, Vector2I size)
    {
        long count = (long)size.X * size.Y;
        if (size.X < 8 || size.Y < 8 || count > MaximumPixels || count != pixels.Length) return null;
        var values = new byte[(int)count];
        for (int i = 0; i < values.Length; i++)
        {
            var v = pixels[i];
            if (!v.IsFinite()) continue;
            float luma = Math.Max(0, .2126f * v.X + .7152f * v.Y + .0722f * v.Z) * Math.Clamp(v.W, 0, 1);
            if (float.IsFinite(luma)) values[i] = (byte)Mathf.RoundToInt(255 * MathF.Sqrt(luma / (1 + luma)));
        }
        return new FootageLumaFrame(size.X, size.Y, values);
    }

    internal static bool Refine(FootageLumaFrame before, FootageLumaFrame after, float fraction,
        ref Vector2 from, ref Vector2 to)
    {
        if (!before.IsValid || !after.IsValid || before.Width != after.Width || before.Height != after.Height ||
            !from.IsFinite() || !to.IsFinite() || !float.IsFinite(fraction) || fraction <= 0 || fraction >= 1) return false;
        var size = new Vector2(before.Width, before.Height);
        var a = from * size - Vector2.One * .5f;
        var b = to * size - Vector2.One * .5f;
        if (!Interior(before, a) || !Interior(after, b)) return false;
        bool improved = false;
        float accepted = 1;
        // Symmetric Lucas-Kanade update: only the displacement changes,
        // not the common intermediate pixel position.
        for (int iteration = 0; iteration < 2; iteration++)
        {
            float xx = 0, xy = 0, yy = 0, rx = 0, ry = 0, error = 0;
            for (int y = -1; y <= 1; y++)
            for (int x = -1; x <= 1; x++)
            {
                var offset = new Vector2(x, y);
                var p = a + offset; var q = b + offset;
                float residual = Sample(after, q) - Sample(before, p);
                error += Math.Abs(residual);
                var g = Gradient(before, p) * fraction + Gradient(after, q) * (1 - fraction);
                float weight = Math.Min(1, .08f / Math.Max(.00001f, Math.Abs(residual)));
                xx += weight * g.X * g.X;
                xy += weight * g.X * g.Y;
                yy += weight * g.Y * g.Y;
                rx += weight * g.X * residual;
                ry += weight * g.Y * residual;
            }
            error /= 9;
            float trace = xx + yy, determinant = xx * yy - xy * xy;
            // Reject flat regions, aperture-problem patches and singular fits.
            if (trace < .002f || determinant <= trace * trace * .002f || error < .0015f) break;
            var step = new Vector2((xy * ry - yy * rx) / determinant, (xy * rx - xx * ry) / determinant);
            if (!step.IsFinite()) break;
            if (step.LengthSquared() > 2.25f) step = step.Normalized() * 1.5f;
            var candidateA = a - step * fraction;
            var candidateB = b + step * (1 - fraction);
            if (!Interior(before, candidateA) || !Interior(after, candidateB)) break;
            float candidateError = PatchError(before, after, candidateA, candidateB);
            if (candidateError + Math.Max(.001f, error * .025f) >= error) break;
            a = candidateA; b = candidateB; accepted = candidateError; improved = true;
        }
        // Never replace the proxy result with a still-inconsistent patch.
        if (!improved || accepted > .15f) return false;
        from = (a + Vector2.One * .5f) / size;
        to = (b + Vector2.One * .5f) / size;
        return true;
    }

    private static bool Interior(FootageLumaFrame frame, Vector2 point) =>
        point.IsFinite() && point.X >= 2 && point.Y >= 2 &&
        point.X < frame.Width - 3 && point.Y < frame.Height - 3;

    private static float PatchError(FootageLumaFrame a, FootageLumaFrame b, Vector2 first, Vector2 second)
    {
        float error = 0;
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            var offset = new Vector2(x, y);
            error += Math.Abs(Sample(a, first + offset) - Sample(b, second + offset));
        }
        return error / 9;
    }

    private static Vector2 Gradient(FootageLumaFrame frame, Vector2 point) =>
        new((Sample(frame, point + Vector2.Right) - Sample(frame, point - Vector2.Right)) * .5f,
            (Sample(frame, point + Vector2.Down) - Sample(frame, point - Vector2.Down)) * .5f);

    private static float Sample(FootageLumaFrame frame, Vector2 point)
    {
        int x = (int)point.X, y = (int)point.Y;
        float top = Mathf.Lerp(frame.Read(x, y), frame.Read(x + 1, y), point.X - x);
        float bottom = Mathf.Lerp(frame.Read(x, y + 1), frame.Read(x + 1, y + 1), point.X - x);
        return Mathf.Lerp(top, bottom, point.Y - y) / 255f;
    }
}
