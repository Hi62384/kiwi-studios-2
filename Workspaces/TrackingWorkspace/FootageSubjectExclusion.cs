using Godot;
using System;
using System.IO;
using System.Threading;

// Subject exclusion is explicitly opt-in. A saliency matte identifies a
// subject, not its motion or semantic class; it can remove static subjects.
internal static class FootageSubjectExclusion
{
    internal readonly record struct Options(string Model, float Threshold = .65f, int Padding = 3)
    {
        internal bool Enabled => !string.IsNullOrWhiteSpace(Model);
        internal LocalOnnxSession? Open()
        {
            if (!Enabled) return null;
            // Keep this optional backend within the lightweight model budget.
            // The supported default slot is U2NetP (about 5 MB).
            var file = new FileInfo(Model);
            if (!file.Exists || file.Length <= 0 || file.Length > 32_000_000)
                throw new InvalidDataException("Choose an installed lightweight subject-matte ONNX model (up to 32 MB).");
            // Return inference scratch allocations between frames instead
            // of retaining an ONNX arena alongside depth and surface data.
            return new LocalOnnxSession(file.FullName, useCpuMemoryArena: false);
        }
    }

    internal static byte[]? Predict(LocalOnnxSession? session, Options options, byte[] rgba,
        Vector2I size, byte[]? existing, CancellationToken token)
        => session == null ? existing : Apply(CompositeSubjectMatte.Predict(session, rgba, size.X, size.Y, token),
            size, existing, options.Threshold, options.Padding, token);

    internal static byte[]? Apply(CompositeSubjectMatte.Result prediction, Vector2I size, byte[]? existing,
        float threshold, int padding, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long pixels = (long)size.X * size.Y;
        if (size.X <= 0 || size.Y <= 0 || pixels > FootageDepthFusion.MaxInputPixels ||
            prediction.Width <= 0 || prediction.Height <= 0 ||
            (long)prediction.Width * prediction.Height != prediction.Scores.LongLength ||
            existing != null && existing.LongLength != pixels ||
            !float.IsFinite(threshold) || threshold <= 0 || threshold >= 1)
            throw new InvalidDataException("The subject exclusion raster or settings are invalid.");
        padding = Math.Clamp(padding, 0, 16);
        int count = (int)pixels;
        var excluded = new byte[count];
        int hits = 0;
        for (int y = 0; y < size.Y; y++)
        {
            token.ThrowIfCancellationRequested();
            float py = Math.Clamp((y + .5f) * prediction.Height / size.Y - .5f, 0, prediction.Height - 1);
            int y0 = (int)py, y1 = Math.Min(y0 + 1, prediction.Height - 1);
            for (int x = 0; x < size.X; x++)
            {
                float px = Math.Clamp((x + .5f) * prediction.Width / size.X - .5f, 0, prediction.Width - 1);
                int x0 = (int)px, x1 = Math.Min(x0 + 1, prediction.Width - 1);
                float a = prediction.Scores[y0 * prediction.Width + x0];
                float b = prediction.Scores[y0 * prediction.Width + x1];
                float c = prediction.Scores[y1 * prediction.Width + x0];
                float d = prediction.Scores[y1 * prediction.Width + x1];
                // Invalid model output is unknown; fail closed for that pixel.
                if (!float.IsFinite(a) || !float.IsFinite(b) || !float.IsFinite(c) || !float.IsFinite(d) ||
                    Mathf.Lerp(Mathf.Lerp(a, b, px - x0), Mathf.Lerp(c, d, px - x0), py - y0) >= threshold)
                { excluded[y * size.X + x] = 1; hits++; }
            }
        }
        if (hits == 0) return existing;
        if (padding > 0)
        {
            var scratch = new byte[count];
            // Separable box dilation protects silhouette edges without a
            // quadratic neighborhood search or an image-sized float buffer.
            for (int y = 0; y < size.Y; y++)
            {
                token.ThrowIfCancellationRequested();
                int row = y * size.X, sum = 0;
                for (int x = 0; x <= Math.Min(padding, size.X - 1); x++) sum += excluded[row + x];
                for (int x = 0; x < size.X; x++)
                {
                    scratch[row + x] = sum > 0 ? (byte)1 : (byte)0;
                    if (x - padding >= 0) sum -= excluded[row + x - padding];
                    if (x + padding + 1 < size.X) sum += excluded[row + x + padding + 1];
                }
            }
            for (int x = 0; x < size.X; x++)
            {
                token.ThrowIfCancellationRequested();
                int sum = 0;
                for (int y = 0; y <= Math.Min(padding, size.Y - 1); y++) sum += scratch[y * size.X + x];
                for (int y = 0; y < size.Y; y++)
                {
                    excluded[y * size.X + x] = sum > 0 ? (byte)1 : (byte)0;
                    if (y - padding >= 0) sum -= scratch[(y - padding) * size.X + x];
                    if (y + padding + 1 < size.Y) sum += scratch[(y + padding + 1) * size.X + x];
                }
            }
        }
        // Never mutate the shared fixed mask or restore an authored exclusion.
        for (int i = 0; i < count; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            excluded[i] = excluded[i] == 0 && (existing == null || existing[i] >= 128) ? (byte)255 : (byte)0;
        }
        return excluded;
    }
}
