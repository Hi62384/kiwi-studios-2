using Godot;
using System;
using System.IO;
using System.Threading;

internal static class FootageMonocularDepth
{
    internal const int MaxRasterPixels = 4_194_304;
    private static readonly float[] Mean = { .485f, .456f, .406f };
    private static readonly float[] Deviation = { .229f, .224f, .225f };

    internal static float[] Estimate(byte[] frame, Vector2I size, string model, CancellationToken cancellation)
    {
        using var session = new LocalOnnxSession(model);
        return Estimate(frame, size, session, cancellation);
    }

    // Reuse the model session across a shot instead of loading the network per view.
    internal static float[] Estimate(byte[] frame, Vector2I size, LocalOnnxSession session, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        long framePixels = (long)size.X * size.Y;
        if (size.X <= 0 || size.Y <= 0 || framePixels > MaxRasterPixels || frame.LongLength != framePixels * 4)
            throw new InvalidDataException("Choose a valid RGBA analysis frame with at most four million pixels.");
        var input = session.Input.Dimensions;
        if (session.Input.Type != LocalOnnxSession.Float32 || input.Length != 4 ||
            (input[0] > 0 && input[0] != 1) || (input[1] > 0 && input[1] != 3))
            throw new InvalidDataException("Choose a relative Depth Anything ONNX model with a float RGB image input.");
        if (input[2] > 1024 || input[3] > 1024)
            throw new InvalidDataException("The model input needs at most 1024 pixels per side.");
        int DynamicSide(int side) => Math.Max(14, (int)Math.Round(518.0 * side / Math.Max(size.X, size.Y) / 14) * 14);
        int width = input[3] > 0 ? (int)input[3] : DynamicSide(size.X);
        int height = input[2] > 0 ? (int)input[2] : DynamicSide(size.Y);
        using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgba8, frame);
        image.Resize(width, height, Image.Interpolation.Cubic);
        byte[] rgba = image.GetData();
        int count = width * height;
        var pixels = new float[count * 3];
        for (int channel = 0; channel < 3; channel++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int i = 0; i < count; i++)
                pixels[channel * count + i] = (rgba[4 * i + channel] / 255f - Mean[channel]) / Deviation[channel];
        }
        var (depth, dimensions) = session.Predict(pixels, new long[] { 1, 3, height, width }, cancellation);
        if (dimensions.Length < 2 || dimensions.Length > 4 || (dimensions.Length > 2 && dimensions[0] != 1) ||
            (dimensions.Length == 4 && dimensions[1] != 1) ||
            dimensions[^1] is < 1 or > MaxRasterPixels || dimensions[^2] is < 1 or > MaxRasterPixels)
            throw new InvalidDataException("The model must return one relative depth value per pixel.");
        return Normalize(depth, new Vector2I((int)dimensions[^1], (int)dimensions[^2]), size, cancellation);
    }

    internal static float[] Normalize(float[] inverseDepth, Vector2I source, Vector2I size, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (source.X < 1 || source.Y < 1 || size.X < 1 || size.Y < 1 ||
            (long)source.X * source.Y != inverseDepth.LongLength || inverseDepth.Length > MaxRasterPixels ||
            (long)size.X * size.Y > MaxRasterPixels)
            throw new InvalidDataException("The depth model returned an invalid or oversized output raster.");
        var sorted = Array.FindAll(inverseDepth, float.IsFinite);
        if (sorted.Length == 0) throw new InvalidDataException("The model returned no valid depth.");
        Array.Sort(sorted);
        float low = sorted[(int)((sorted.Length - 1) * .02)], high = sorted[(int)((sorted.Length - 1) * .98)];
        double span = (double)high - low;
        if (span <= 1e-7) throw new InvalidDataException("The model returned a flat depth prediction; no relative depth could be measured.");
        var normalized = new float[inverseDepth.Length];
        for (int i = 0; i < normalized.Length; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            normalized[i] = float.IsFinite(inverseDepth[i])
                ? (float)Math.Clamp((inverseDepth[i] - low) / span, 0, 1) : float.NaN;
        }
        cancellation.ThrowIfCancellationRequested();
        if (size == source) return normalized;
        var resized = new float[size.X * size.Y];
        for (int y = 0; y < size.Y; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = 0; x < size.X; x++)
            {
                var uv = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
                resized[y * size.X + x] = TrySamplePrediction(normalized, source, uv, out float value)
                    ? value : float.NaN;
            }
        }
        return resized;
    }

    // Preserve unknown pixels and avoid interpolating across abrupt model
    // depth changes. Use the same sampling convention for landmark fitting.
    internal static bool TrySamplePrediction(float[] prediction, Vector2I size, Vector2 uv, out float value)
    {
        value = float.NaN;
        if (size.X <= 0 || size.Y <= 0 || (long)size.X * size.Y != prediction.LongLength ||
            !uv.IsFinite() || uv.X < 0 || uv.X >= 1 || uv.Y < 0 || uv.Y >= 1) return false;
        int nearest = FootageDepthConsistency.PixelIndex(uv, size);
        float center = prediction[nearest];
        if (!float.IsFinite(center)) return false;
        value = center;
        float px = uv.X * size.X - .5f, py = uv.Y * size.Y - .5f;
        int x = (int)Math.Floor(px), y = (int)Math.Floor(py);
        if (x < 0 || y < 0 || x >= size.X - 1 || y >= size.Y - 1) return true;
        int i = y * size.X + x, j = i + size.X;
        float a = prediction[i], b = prediction[i + 1], c = prediction[j], d = prediction[j + 1];
        if (!float.IsFinite(a) || !float.IsFinite(b) || !float.IsFinite(c) || !float.IsFinite(d)) return true;
        if (Math.Max(Math.Max(a, b), Math.Max(c, d)) - Math.Min(Math.Min(a, b), Math.Min(c, d)) > .12f) return true;
        value = Mathf.Lerp(Mathf.Lerp(a, b, px - x), Mathf.Lerp(c, d, px - x), py - y);
        return true;
    }

    internal static byte[] ToBytes(float[] values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    internal static float[] ToApproximateDepth(float[] inverse, float near, float far)
    {
        if (!float.IsFinite(near) || !float.IsFinite(far) || near <= 0 || far <= near ||
            !float.IsFinite(1 / near) || 1 / far <= 0)
            throw new ArgumentException("Choose a finite positive near and far depth, with far greater than near.");
        return Array.ConvertAll(inverse, value =>
            float.IsFinite(value) ? 1 / Mathf.Lerp(1 / far, 1 / near, Mathf.Clamp(value, 0, 1)) : 0);
    }
}
