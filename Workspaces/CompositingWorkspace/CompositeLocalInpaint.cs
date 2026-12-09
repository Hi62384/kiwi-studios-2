using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal const string LocalInpaintPath = "inpaint_model_path";
    internal const string WaitingForInpaint = "Waiting for local inpainting:";
    private static readonly SemaphoreSlim InpaintSlot = new(1);

    private readonly record struct InpaintKey(string Path, ulong Modified, long Bytes, Rect2I Bounds, int Signature);
    private sealed record InpaintResult(float[] Channels, int Width, int Height);
    private sealed record InpaintWork(InpaintKey Key, CancellationTokenSource Cancel, Task<InpaintResult> Result);
    private InpaintWork? _inpaint;
    private readonly Dictionary<InpaintKey, InpaintResult> _inpaintResults = new();

    private void ClearLocalInpaint()
    {
        _inpaintResults.Clear();
        if (_inpaint == null) return;
        _inpaint.Cancel.Cancel();
        _inpaint.Cancel.Dispose();
        _inpaint = null;
    }

    private CompositeBuffer? LocalInpaint(CompositeBuffer source, Settings settings, Rect2I bounds, Vector2I extent,
        byte[] output, ReadOnlySpan<float> matte, float strength)
    {
        string authored = Value(settings, LocalInpaintPath, "").AsString();
        string path = CompositeSourceAssets.Resolve(authored, ProjectAssetReference.Root());
        var (modified, length) = TrackingFileStamp(path);
        if (length is < 1 or > 64L * 1024 * 1024 || !path.GetExtension().Equals("onnx", StringComparison.OrdinalIgnoreCase))
            return Fail("Choose a locally installed ONNX inpainting model up to 64 MiB.");
        int width = bounds.Size.X, height = bounds.Size.Y;
        if (width > 768 || height > 768 || (long)width * height > 262_144)
            return Fail("The selected repair area exceeds the local model's processing budget. Use a smaller matte or a clean plate.");
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(output.AsSpan());
        var signature = new HashCode();
        for (int y = bounds.Position.Y; y < bounds.End.Y; y++)
        for (int x = bounds.Position.X; x < bounds.End.X; x++)
        {
            int p = (y * extent.X + x) * 4;
            signature.Add(pixels[p]); signature.Add(pixels[p + 1]); signature.Add(pixels[p + 2]); signature.Add(matte[p / 4]);
        }
        var key = new InpaintKey(path, modified, length, bounds, signature.ToHashCode());
        if (!_inpaintResults.TryGetValue(key, out var result))
        {
            if (_inpaint is { } previous && previous.Key != key)
            {
                if (!previous.Result.IsCompleted) return Fail(WaitingForInpaint + " finishing another repair.");
                if (previous.Result.IsCompletedSuccessfully)
                {
                    if (_inpaintResults.Count >= 4)
                    {
                        using var entries = _inpaintResults.Keys.GetEnumerator();
                        if (entries.MoveNext()) _inpaintResults.Remove(entries.Current);
                    }
                    _inpaintResults[previous.Key] = previous.Result.Result;
                }
                else _ = previous.Result.Exception;
                previous.Cancel.Dispose();
                _inpaint = null;
            }
            if (_inpaint == null)
            {
                int area = width * height;
                var input = new float[area * 4];
                int index = 0;
                for (int y = bounds.Position.Y; y < bounds.End.Y; y++)
                for (int x = bounds.Position.X; x < bounds.End.X; x++, index++)
                {
                    int p = (y * extent.X + x) * 4;
                    float covered = Coverage(matte[p / 4]);
                    var color = new Color(pixels[p], pixels[p + 1], pixels[p + 2]).LinearToSrgb();
                    input[index] = Coverage(color.R) * (1 - covered);
                    input[index + area] = Coverage(color.G) * (1 - covered);
                    input[index + area * 2] = Coverage(color.B) * (1 - covered);
                    input[index + area * 3] = covered;
                }
                var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var token = cancel.Token;
                var task = Task.Run(() => PredictInpaint(path, input, width, height, token));
                _inpaint = new InpaintWork(key, cancel, task);
            }
            var pending = _inpaint.Result;
            if (!pending.IsCompleted) return Fail(WaitingForInpaint + " processing the selected area on the CPU.");
            if (!pending.IsCompletedSuccessfully)
                return Fail(pending.Exception?.GetBaseException().Message ?? "The local inpainting request timed out or was cancelled.");
            result = pending.Result;
        }
        int resultArea = result.Width * result.Height;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int target = ((y + bounds.Position.Y) * extent.X + x + bounds.Position.X) * 4;
            float mix = Coverage(matte[target / 4]) * strength;
            if (mix <= .0001f) continue;
            int sample = ((2 * y + 1) * result.Height / (2 * height)) * result.Width +
                (2 * x + 1) * result.Width / (2 * width);
            var color = new Color(Coverage(result.Channels[sample]), Coverage(result.Channels[sample + resultArea]),
                Coverage(result.Channels[sample + resultArea * 2])).SrgbToLinear();
            pixels[target] = Mathf.Lerp(pixels[target], color.R, mix);
            pixels[target + 1] = Mathf.Lerp(pixels[target + 1], color.G, mix);
            pixels[target + 2] = Mathf.Lerp(pixels[target + 2], color.B, mix);
        }
        var repaired = ProcessStraightColor(source, Image.CreateFromData(extent.X, extent.Y, false, Image.Format.Rgbaf, output),
            "local-inpaint:" + source.source_identity);
        repaired.InputInterpretation = $"Synthesized patch · local ONNX model {path.GetFile()}";
        return repaired;
    }

    private static async Task<InpaintResult> PredictInpaint(string path, float[] pixels, int sourceWidth, int sourceHeight,
        CancellationToken cancel)
    {
        await InpaintSlot.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            cancel.ThrowIfCancellationRequested();
            using var model = new LocalOnnxSession(path);
            var dimensions = model.Input.Dimensions;
            if (model.Input.Type != LocalOnnxSession.Float32 || dimensions.Length != 4 || dimensions[0] is > 1 || dimensions[1] != 4)
                throw new InvalidDataException("Choose a float32 ONNX model with one NCHW RGB-plus-mask input.");
            long width = dimensions[3] > 0 ? dimensions[3] : Math.Min(512, sourceWidth);
            long height = dimensions[2] > 0 ? dimensions[2] : Math.Min(512, sourceHeight);
            if (width is < 1 or > 512 || height is < 1 or > 512)
                throw new InvalidDataException("Local inpainting supports model inputs up to 512 × 512.");
            int w = (int)width, h = (int)height;
            int area = w * h, sourceArea = sourceWidth * sourceHeight;
            var scaled = new float[area * 4];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int target = y * w + x;
                int source = ((2 * y + 1) * sourceHeight / (2 * h)) * sourceWidth +
                    (2 * x + 1) * sourceWidth / (2 * w);
                for (int channel = 0; channel < 4; channel++)
                    scaled[target + channel * area] = pixels[source + channel * sourceArea];
            }
            var (output, shape) = model.Predict(scaled, [1, 4, h, w], cancel);
            if (shape.Length != 4 || shape[0] != 1 || shape[1] != 3 || shape[2] != h || shape[3] != w ||
                output.Length != area * 3)
                throw new InvalidDataException("The inpainting model must return an NCHW RGB image at its input size.");
            return new InpaintResult(output, w, h);
        }
        finally { InpaintSlot.Release(); }
    }
}
