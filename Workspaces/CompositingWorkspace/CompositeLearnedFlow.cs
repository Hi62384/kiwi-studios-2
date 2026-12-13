using Godot;
using System;
using System.IO;
using System.Threading;

// Explicit RAFT-compatible contract: two RGB NCHW float inputs, and one
// selected [1,2,H,W] output of forward displacement in model raster pixels.
// No model downloads or inference are required for the classical tools.
internal static class CompositeLearnedFlow
{
    internal const int MaximumAxis = 512;
    internal const long MaximumModelBytes = 64L * 1024 * 1024;
    internal enum InputRange { Byte, Unit, SignedUnit }
    internal sealed record Raster(int Width, int Height, byte[] Rgba);
    internal sealed record Pair(CompositeDenseFlow.Field Forward, CompositeDenseFlow.Field Backward);

    internal static Pair? Predict(string path, Raster before, Raster after, InputRange range, int outputIndex, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is < 1 or > MaximumModelBytes || !path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a trusted local two-image ONNX flow model up to 64 MiB.");
        ValidateRaster(before);
        ValidateRaster(after);
        if (before.Width != after.Width || before.Height != after.Height)
            throw new ArgumentException("Learned flow needs matching source raster sizes.");
        using var model = new LocalOnnxSession(path, 2, outputIndex);
        var shape = model.Inputs[0].Dimensions;
        if (shape.Length != 4 || shape[0] is not (1 or -1) || shape[1] != 3)
            throw new InvalidDataException("Flow model inputs must be two float32 NCHW RGB images.");
        int width = Axis(shape[3], before.Width), height = Axis(shape[2], before.Height);
        var dimensions = new long[] { 1, 3, height, width };
        foreach (var input in model.Inputs)
        {
            if (input.Type != LocalOnnxSession.Float32 || input.Dimensions.Length != 4)
                throw new InvalidDataException("Flow model inputs must use float32 NCHW tensors.");
            for (int axis = 0; axis < 4; axis++)
                if (input.Dimensions[axis] != -1 && input.Dimensions[axis] != dimensions[axis])
                    throw new InvalidDataException("Both flow inputs must accept matching RGB raster dimensions.");
        }
        var a = Resize(before, width, height, cancel);
        var b = Resize(after, width, height, cancel);
        var first = Input(a, range);
        var second = Input(b, range);
        float[] forward = Run(first, second);
        float[] backward = Run(second, first);
        return ValidatePair(a, b, forward, backward, cancel);

        float[] Run(float[] left, float[] right)
        {
            var (values, output) = model.PredictInputs(new[] { left, right }, new[] { dimensions, dimensions }, cancel);
            if (output.Length != 4 || output[0] != 1 || output[1] != 2 || output[2] != height || output[3] != width ||
                values.Length != width * height * 2)
                throw new InvalidDataException("The selected flow output must be [1,2,H,W], in model-pixel displacement units.");
            return values;
        }
    }

    private static int Axis(long model, int source)
    {
        long value = model == -1 ? Math.Clamp((source + 7) / 8 * 8, 128, 480) : model;
        if (value is < 32 or > MaximumAxis)
            throw new InvalidDataException("Flow model raster axes must be between 32 and 512 pixels.");
        return (int)value;
    }

    private static void ValidateRaster(Raster raster)
    {
        if (raster.Width is < 1 or > MaximumAxis || raster.Height is < 1 or > MaximumAxis ||
            raster.Rgba.LongLength != (long)raster.Width * raster.Height * 4)
            throw new ArgumentException("Invalid bounded flow analysis raster.");
    }

    private static float[] Input(Raster raster, InputRange range)
    {
        int count = raster.Width * raster.Height;
        var values = new float[count * 3];
        for (int p = 0; p < count; p++)
        {
            float alpha = raster.Rgba[p * 4 + 3] / 255f;
            for (int channel = 0; channel < 3; channel++)
            {
                float code = raster.Rgba[p * 4 + channel] * alpha;
                values[p + channel * count] = range switch
                {
                    InputRange.Unit => code / 255f,
                    InputRange.SignedUnit => code / 127.5f - 1,
                    _ => code
                };
            }
        }
        return values;
    }

    internal static Raster Resize(Raster raster, int width, int height, CancellationToken cancel)
    {
        ValidateRaster(raster);
        if (width < 1 || width > MaximumAxis || height < 1 || height > MaximumAxis)
            throw new ArgumentException("Invalid flow resampling extent.");
        if (raster.Width == width && raster.Height == height) return raster;
        var pixels = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                var p = new Vector2((x + .5f) * raster.Width / width - .5f, (y + .5f) * raster.Height / height - .5f);
                var color = SampleColor(raster, p);
                int i = (y * width + x) * 4;
                pixels[i] = Byte(color.X); pixels[i + 1] = Byte(color.Y);
                pixels[i + 2] = Byte(color.Z); pixels[i + 3] = Byte(color.W);
            }
        }
        return new Raster(width, height, pixels);
    }

    private static byte Byte(float value) => (byte)Mathf.RoundToInt(Math.Clamp(value, 0, 255));

    private static Vector4 SampleColor(Raster raster, Vector2 point)
    {
        float x = Math.Clamp(point.X, 0, raster.Width - 1), y = Math.Clamp(point.Y, 0, raster.Height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, raster.Width - 1), y1 = Math.Min(y0 + 1, raster.Height - 1);
        Vector4 Pixel(int a, int b)
        {
            int i = (b * raster.Width + a) * 4;
            return new Vector4(raster.Rgba[i], raster.Rgba[i + 1], raster.Rgba[i + 2], raster.Rgba[i + 3]);
        }
        return Pixel(x0, y0).Lerp(Pixel(x1, y0), x - x0).Lerp(
            Pixel(x0, y1).Lerp(Pixel(x1, y1), x - x0), y - y0);
    }

    // The neural estimate alone is not permission to synthesize a pixel.
    // Validate directional consistency, finite bounds, alpha and local color
    // agreement on a compact grid before exposing it to temporal consumers.
    internal static Pair? ValidatePair(Raster a, Raster b, float[] forward, float[] backward, CancellationToken cancel)
    {
        ValidateRaster(a); ValidateRaster(b);
        int width = a.Width, height = a.Height, count = checked(width * height);
        if (width < 20 || height < 20 || width != b.Width || height != b.Height ||
            forward.Length != count * 2 || backward.Length != count * 2)
            throw new InvalidDataException("Flow output does not match the source raster.");
        var first = Field(a, b, forward, backward);
        var second = Field(b, a, backward, forward);
        return first != null && second != null ? new Pair(first, second) : null;

        CompositeDenseFlow.Field? Field(Raster from, Raster to, float[] flow, float[] inverse)
        {
            const int margin = 5, stride = 4;
            int columns = Math.Max(2, (width - 1 - margin * 2 + stride - 1) / stride + 1);
            int rows = Math.Max(2, (height - 1 - margin * 2 + stride - 1) / stride + 1);
            var offsets = new Vector2[columns * rows];
            var confidence = new float[offsets.Length];
            int valid = 0;
            for (int y = 0; y < rows; y++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int x = 0; x < columns; x++)
                {
                    var p = new Vector2(margin + (width - 1 - margin * 2) * x / (float)(columns - 1),
                        margin + (height - 1 - margin * 2) * y / (float)(rows - 1));
                    var delta = Sample(flow, p);
                    var q = p + delta;
                    if (!delta.IsFinite() || delta.Length() > Math.Max(width, height) * .65f ||
                        !Inside(q, 2)) continue;
                    var reverse = Sample(inverse, q);
                    float roundTrip = (delta + reverse).Length();
                    float limit = Math.Clamp(1.5f + .025f * delta.Length(), 1.5f, 4f);
                    if (!reverse.IsFinite() || roundTrip > limit) continue;
                    float difference = 0;
                    bool visible = true;
                    for (int dy = -1; dy <= 1 && visible; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var offset = new Vector2(dx, dy);
                        var ca = SampleColor(from, p + offset);
                        var cb = SampleColor(to, q + offset);
                        if (ca.W < 24 || cb.W < 24 || Math.Abs(ca.W - cb.W) > 80) { visible = false; break; }
                        difference += (Math.Abs(ca.X - cb.X) + Math.Abs(ca.Y - cb.Y) + Math.Abs(ca.Z - cb.Z)) / (3 * 255f);
                    }
                    difference /= 9;
                    if (!visible || difference > .18f) continue;
                    int i = y * columns + x;
                    offsets[i] = delta;
                    confidence[i] = Math.Clamp((1 - difference / .24f) * (1 - .45f * roundTrip / limit), .25f, 1);
                    valid++;
                }
            }
            return valid >= Math.Max(4, offsets.Length / 4)
                ? new CompositeDenseFlow.Field(width, height, columns, rows, offsets, confidence, valid) : null;
        }

        bool Inside(Vector2 p, int margin) => p.IsFinite() && p.X >= margin && p.Y >= margin &&
            p.X < width - margin - 1 && p.Y < height - margin - 1;
        Vector2 Sample(float[] values, Vector2 p)
        {
            if (!Inside(p, 0)) return new Vector2(float.NaN, float.NaN);
            int x = (int)p.X, y = (int)p.Y;
            Vector2 Pixel(int px, int py)
            {
                int i = py * width + px;
                return new Vector2(values[i], values[i + count]);
            }
            return Pixel(x, y).Lerp(Pixel(x + 1, y), p.X - x).Lerp(
                Pixel(x, y + 1).Lerp(Pixel(x + 1, y + 1), p.X - x), p.Y - y);
        }
    }
}
