using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Sample = MotionTrackingWorkspace.Sample;

internal static class FootageBodyLandmarks
{
    internal static readonly string[] Names =
    {
        "Nose", "Left eye", "Right eye", "Left ear", "Right ear", "Left shoulder", "Right shoulder",
        "Left elbow", "Right elbow", "Left wrist", "Right wrist", "Left hip", "Right hip",
        "Left knee", "Right knee", "Left ankle", "Right ankle"
    };
    internal static readonly (int Start, int End)[] Bones =
    {
        (0,1), (0,2), (1,3), (2,4), (5,6), (5,7), (7,9), (6,8), (8,10),
        (5,11), (6,12), (11,12), (11,13), (13,15), (12,14), (14,16)
    };

    internal static List<Sample>[] Analyze(string model, IReadOnlyList<FootageTrackingDecode.TimedPixels> frames,
        int width, int height, Rect2 region, float confidence, CancellationToken cancellation, Rect2?[]? regions = null)
    {
        cancellation.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || !region.Position.IsFinite() || !region.Size.IsFinite() ||
            region.Size.X <= 0 || region.Size.Y <= 0 || !float.IsFinite(confidence))
            throw new InvalidDataException("Body tracking needs valid frame dimensions, a nonempty region and a finite confidence threshold.");
        if (regions != null && regions.Length != frames.Count)
            throw new InvalidDataException("Body tracking needs one crop entry for each frame.");
        confidence = Math.Clamp(confidence, 0, 1);
        using var session = new LocalOnnxSession(model);
        long[] shape = session.Input.Dimensions;
        bool channelLast = shape.Length == 4 && shape[3] == 3;
        bool channelFirst = shape.Length == 4 && shape[1] == 3;
        if ((!channelLast && !channelFirst) || shape[0] is not (1 or -1))
            throw new InvalidDataException("Choose a MoveNet SinglePose model with a three-channel image input.");
        long h = shape[channelLast ? 1 : 2], w = shape[channelLast ? 2 : 3];
        if (h is < -1 or 0 or > 1024 || w is < -1 or 0 or > 1024)
            throw new InvalidDataException("The MoveNet image dimensions are invalid.");
        int inputWidth = w == -1 ? 192 : (int)w, inputHeight = h == -1 ? 192 : (int)h;
        shape = channelLast ? new long[] { 1, inputHeight, inputWidth, 3 } : new long[] { 1, 3, inputHeight, inputWidth };
        int plane = inputWidth * inputHeight;
        Array buffer = session.Input.Type switch
        {
            LocalOnnxSession.Float32 => new float[plane * 3],
            LocalOnnxSession.UInt8 => new byte[plane * 3],
            LocalOnnxSession.Int32 => new int[plane * 3],
            LocalOnnxSession.Int64 => new long[plane * 3],
            _ => throw new InvalidDataException("Use a byte-valued RGB, int32, int64, or float32 input.")
        };
        var inputSize = new Vector2(inputWidth, inputHeight);
        var size = new Vector2(width, height);
        var coordinates = new Vector2[plane];
        var result = Enumerable.Range(0, Names.Length).Select(_ => new List<Sample>(frames.Count)).ToArray();
        var previous = Enumerable.Repeat(region.GetCenter(), Names.Length).ToArray();
        Rect2 previousCrop = default;
        Vector2 resized = default, inset = default;
        for (int index = 0; index < frames.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var frame = frames[index];
            Rect2? crop = regions == null ? region : regions[index];
            if (crop is not { } box || !box.Position.IsFinite() || !box.Size.IsFinite() ||
                box.Size.X * width < 8 || box.Size.Y * height < 8 ||
                !box.Intersection(new Rect2(Vector2.Zero, Vector2.One)).HasArea())
            {
                for (int i = 0; i < Names.Length; i++)
                    result[i].Add(new Sample(frame.Seconds, previous[i], 0, false, true));
                continue;
            }
            if (box != previousCrop)
            {
                var cropSize = box.Size * size;
                resized = cropSize * Math.Min(inputWidth / cropSize.X, inputHeight / cropSize.Y);
                inset = (inputSize - resized) * .5f;
                for (int y = 0; y < inputHeight; y++)
                {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 0; x < inputWidth; x++)
                {
                    var uv = (new Vector2(x + .5f, y + .5f) - inset) / resized;
                    int i = y * inputWidth + x;
                    if (uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) { coordinates[i] = new Vector2(-1, -1); continue; }
                    var sourceUv = box.Position + uv * box.Size;
                    if (sourceUv.X is < 0 or >= 1 || sourceUv.Y is < 0 or >= 1)
                    { coordinates[i] = new Vector2(-1, -1); continue; }
                    coordinates[i] = (sourceUv * size - Vector2.One * .5f)
                        .Clamp(Vector2.Zero, size - Vector2.One);
                }
                }
                previousCrop = box;
            }
            StorePixels(buffer, frame.Pixels, coordinates, width, height, channelLast, cancellation);
            var (values, actual) = session.Predict(buffer, shape, cancellation);
            if (values.Length != Names.Length * 3 || actual is not [1, 1, 17, 3] && actual is not [1, 17, 3])
                throw new InvalidDataException("Use a MoveNet SinglePose model with y, x and score for 17 joints.");
            for (int i = 0; i < Names.Length; i++)
            {
                int at = i * 3;
                var uv = (new Vector2(values[at + 1], values[at]) * inputSize - inset) / resized;
                var point = box.Position + uv * box.Size;
                float score = values[at + 2];
                bool lost = !point.IsFinite() || !float.IsFinite(score) || score < confidence || score is < 0 or > 1 ||
                    uv.X is < 0 or > 1 || uv.Y is < 0 or > 1 ||
                    point.X is < 0 or > 1 || point.Y is < 0 or > 1;
                if (!lost) previous[i] = point;
                result[i].Add(new Sample(frame.Seconds, previous[i], float.IsFinite(score) ? Math.Clamp(score, 0, 1) : 0,
                    false, lost));
            }
        }
        return result;
    }

    internal static void StorePixels(Array target, byte[] pixels, Vector2[] coordinates, int width, int height, bool channelLast,
        CancellationToken cancellation)
    {
        if (width <= 0 || height <= 0 || (long)width * height * 3 != pixels.LongLength)
            throw new InvalidDataException("The decoded body-tracking frame has invalid dimensions.");
        for (int i = 0; i < coordinates.Length; i++)
        {
            if ((i & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            var point = coordinates[i];
            bool valid = point.X >= 0 && point.Y >= 0;
            int x = valid ? (int)point.X : 0, y = valid ? (int)point.Y : 0;
            int right = Math.Min(x + 1, width - 1), bottom = Math.Min(y + 1, height - 1);
            float fx = valid ? point.X - x : 0, fy = valid ? point.Y - y : 0;
            for (int c = 0; c < 3; c++)
            {
                float value = valid ? Mathf.Lerp(
                    Mathf.Lerp(pixels[(y * width + x) * 3 + c], pixels[(y * width + right) * 3 + c], fx),
                    Mathf.Lerp(pixels[(bottom * width + x) * 3 + c], pixels[(bottom * width + right) * 3 + c], fx), fy) : 0;
                int rounded = Math.Clamp(Mathf.RoundToInt(value), 0, 255);
                int at = channelLast ? i * 3 + c : c * coordinates.Length + i;
                switch (target)
                {
                    case byte[] bytes: bytes[at] = (byte)rounded; break;
                    case int[] numbers: numbers[at] = rounded; break;
                    case long[] longs: longs[at] = rounded; break;
                    case float[] floats: floats[at] = value; break;
                }
            }
        }
    }
}
