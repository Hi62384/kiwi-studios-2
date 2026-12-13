using Godot;
using System;
using System.Linq;
using System.Threading;

internal static class CompositeSubjectMatte
{
    internal const string CanvasMatte = "canvas_subject_matte";
    internal readonly record struct Result(float[] Scores, int Width, int Height, float Peak);
    private static readonly float[] Mean = { .485f, .456f, .406f };
    private static readonly float[] Spread = { .229f, .224f, .225f };

    internal static Result Predict(string model, byte[] image, int width, int height, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var session = new LocalOnnxSession(model);
        return Predict(session, image, width, height, cancellation);
    }

    // A footage sequence reuses one native session instead of loading the
    // weights and allocating runtime state again for every presentation frame.
    internal static Result Predict(LocalOnnxSession session, byte[] image, int width, int height, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || (long)width * height * 4 != image.LongLength)
            throw new System.IO.InvalidDataException("The subject-analysis raster is invalid.");
        var shape = session.Input.Dimensions;
        if (session.Input.Type != LocalOnnxSession.Float32 || shape.Length != 4 || shape[0] is not (1 or -1) ||
            shape[1] != 3 || shape[2] is < -1 or 0 or > 1024 || shape[3] is < -1 or 0 or > 1024)
            throw new System.IO.InvalidDataException("Use a U²-Net compatible RGB float model with shape [1, 3, height, width] up to 1024 pixels.");
        int inputHeight = shape[2] == -1 ? 320 : (int)shape[2];
        int inputWidth = shape[3] == -1 ? 320 : (int)shape[3];
        var input = Resample(image, width, height, inputWidth, inputHeight, cancellation);
        var (scores, dimensions) = session.Predict(input, new long[] { 1, 3, inputHeight, inputWidth }, cancellation);
        if (dimensions.Length < 2 || Array.Exists(dimensions[..^2], value => value != 1) ||
            dimensions[^2] is < 1 or > 2048 || dimensions[^1] is < 1 or > 2048 ||
            scores.LongLength != dimensions[^2] * dimensions[^1])
            throw new System.IO.InvalidDataException("The first output must contain one floating-point matte.");
        int outputWidth = (int)dimensions[^1], outputHeight = (int)dimensions[^2];
        float peak = 0;
        for (int i = 0; i < scores.Length; i++)
        {
            scores[i] = float.IsFinite(scores[i]) ? Math.Clamp(scores[i], 0, 1) : 0;
            peak = Math.Max(peak, scores[i]);
        }
        int longest = Math.Max(outputWidth, outputHeight);
        if (longest <= 640) return new Result(scores, outputWidth, outputHeight, peak);
        int previewWidth = Math.Max(1, outputWidth * 640 / longest);
        int previewHeight = Math.Max(1, outputHeight * 640 / longest);
        var preview = new float[previewWidth * previewHeight];
        for (int y = 0; y < previewHeight; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            int sourceY = (int)((y + .5f) * outputHeight / previewHeight);
            for (int x = 0; x < previewWidth; x++)
                preview[y * previewWidth + x] = scores[sourceY * outputWidth + (int)((x + .5f) * outputWidth / previewWidth)];
        }
        return new Result(preview, previewWidth, previewHeight, peak);
    }

    private static float[] Resample(byte[] image, int width, int height, int targetWidth, int targetHeight,
        CancellationToken cancellation)
    {
        int plane = targetWidth * targetHeight;
        var input = new float[plane * 3];
        float peak = 1;
        for (int i = 0; i < image.Length; i += 4)
            peak = Math.Max(peak, Math.Max(image[i], Math.Max(image[i + 1], image[i + 2])) * image[i + 3] / 255f);
        float Pixel(int x, int y, int channel)
        {
            int i = (y * width + x) * 4;
            return image[i + channel] * image[i + 3] / (255f * peak);
        }
        for (int y = 0; y < targetHeight; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            float py = Math.Clamp((y + .5f) * height / targetHeight - .5f, 0, height - 1);
            int y0 = (int)py, y1 = Math.Min(height - 1, y0 + 1);
            for (int x = 0; x < targetWidth; x++)
            {
                float px = Math.Clamp((x + .5f) * width / targetWidth - .5f, 0, width - 1);
                int x0 = (int)px, x1 = Math.Min(width - 1, x0 + 1);
                for (int channel = 0; channel < 3; channel++)
                {
                    float top = Mathf.Lerp(Pixel(x0, y0, channel), Pixel(x1, y0, channel), px - x0);
                    float bottom = Mathf.Lerp(Pixel(x0, y1, channel), Pixel(x1, y1, channel), px - x0);
                    input[channel * plane + y * targetWidth + x] = (Mathf.Lerp(top, bottom, py - y0) - Mean[channel]) / Spread[channel];
                }
            }
        }
        return input;
    }

    internal static Vector2[] Outline(Result result, float threshold)
        => Outlines(result, threshold).FirstOrDefault() ?? Array.Empty<Vector2>();

    internal static Vector2[][] Outlines(Result result, float threshold)
    {
        const int maxOutlines = 8;
        var mask = new byte[result.Scores.Length * 2];
        int included = 0;
        for (int i = 0; i < result.Scores.Length; i++)
        {
            if (result.Scores[i] < threshold) continue;
            included++;
            mask[i * 2 + 1] = 255;
        }
        if (included < 4 || included >= result.Scores.Length * .98) return Array.Empty<Vector2[]>();
        using var alpha = Image.CreateFromData(result.Width, result.Height, false, Image.Format.La8, mask);
        using var bitmap = new Bitmap();
        bitmap.CreateFromImageAlpha(alpha);
        var bounds = new Rect2I(0, 0, result.Width, result.Height);
        var best = Array.Empty<Vector2[]>();
        for (float tolerance = 1.25f; tolerance <= 20; tolerance *= 1.6f)
        {
            var candidates = bitmap.OpaqueToPolygons(bounds, tolerance)
                .Where(points => points.Length >= 3)
                .Select(points => (Points: points, Area: Area(points)))
                .Where(item => Math.Abs(item.Area) >= Math.Max(1, result.Scores.Length * .0001))
                .OrderByDescending(item => Math.Abs(item.Area))
                .Take(maxOutlines).ToArray();
            if (candidates.Length == 0) break;
            double outerWinding = Math.Sign(candidates[0].Area);
            var outer = candidates.Where(item => Math.Sign(item.Area) == outerWinding).ToArray();
            if (outer[0].Points.Length > 64) continue;
            var fitting = outer.Where(item => item.Points.Length <= 64).Select(item => item.Points).ToArray();
            if (fitting.Length > best.Length) best = fitting;
            if (fitting.Length == outer.Length) break;
        }
        var size = new Vector2(result.Width, result.Height);
        return best.Select(outline => Array.ConvertAll(outline, point => point / size)).ToArray();
    }

    internal static Image SoftMatte(Result result, Vector2I size, Rect2I region, float edgeShift = 0, float feather = 0)
    {
        var alpha = Array.ConvertAll(result.Scores, score => (byte)Mathf.RoundToInt(Mathf.Clamp(score, 0, 1) * 255));
        RefineAlpha(alpha, result.Width, result.Height, region.Size, edgeShift, feather);
        using var crop = Image.CreateFromData(result.Width, result.Height, false, Image.Format.L8, alpha);
        crop.Resize(region.Size.X, region.Size.Y, Image.Interpolation.Bilinear);
        var sampled = crop.GetData();
        var matte = new byte[checked(size.X * size.Y * 4)];
        for (int y = 0; y < region.Size.Y; y++)
        for (int x = 0; x < region.Size.X; x++)
        {
            int destination = ((region.Position.Y + y) * size.X + region.Position.X + x) * 4;
            matte[destination] = matte[destination + 1] = matte[destination + 2] = 255;
            matte[destination + 3] = sampled[y * region.Size.X + x];
        }
        return Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgba8, matte);
    }

    private static void RefineAlpha(byte[] alpha, int width, int height, Vector2I output, float shift, float feather)
    {
        int Radius(float pixels, int source, int destination) =>
            Math.Clamp(Mathf.RoundToInt(pixels * source / Math.Max(1, destination)), 0, Math.Min(32, source - 1));
        int shiftX = Radius(Math.Abs(shift), width, output.X), shiftY = Radius(Math.Abs(shift), height, output.Y);
        int blurX = Radius(feather, width, output.X), blurY = Radius(feather, height, output.Y);
        if ((shiftX | shiftY | blurX | blurY) == 0) return;

        var scratch = new byte[alpha.Length];
        if ((shiftX | shiftY) != 0)
        {
            var queue = new int[Math.Max(width, height)];
            for (int y = 0; y < height; y++) Extreme(alpha, scratch, y * width, 1, width, shiftX, shift > 0, queue);
            for (int x = 0; x < width; x++) Extreme(scratch, alpha, x, width, height, shiftY, shift > 0, queue);
        }
        if ((blurX | blurY) != 0)
        {
            for (int y = 0; y < height; y++) Average(alpha, scratch, y * width, 1, width, blurX);
            for (int x = 0; x < width; x++) Average(scratch, alpha, x, width, height, blurY);
        }
    }

    private static void Extreme(byte[] input, byte[] output, int offset, int stride, int length,
        int radius, bool maximum, int[] queue)
    {
        int start = 0, end = 0, read = 0;
        for (int i = 0; i < length; i++)
        {
            while (start < end && queue[start] < i - radius) start++;
            int right = Math.Min(length - 1, i + radius);
            while (read <= right)
            {
                byte value = input[offset + read * stride];
                while (start < end)
                {
                    byte previous = input[offset + queue[end - 1] * stride];
                    if (maximum ? previous > value : previous < value) break;
                    end--;
                }
                queue[end++] = read++;
            }
            output[offset + i * stride] = input[offset + queue[start] * stride];
        }
    }

    private static void Average(byte[] input, byte[] output, int offset, int stride, int length, int radius)
    {
        int count = radius * 2 + 1;
        byte At(int index) => input[offset + Math.Clamp(index, 0, length - 1) * stride];
        int total = 0;
        for (int i = -radius; i <= radius; i++) total += At(i);
        for (int i = 0; i < length; i++)
        {
            output[offset + i * stride] = (byte)((total + count / 2) / count);
            total += At(i + radius + 1) - At(i - radius);
        }
    }

    private static double Area(Vector2[] points)
    {
        double area = 0;
        for (int i = 0; i < points.Length; i++) area += points[i].Cross(points[(i + 1) % points.Length]);
        return area * .5;
    }
}
