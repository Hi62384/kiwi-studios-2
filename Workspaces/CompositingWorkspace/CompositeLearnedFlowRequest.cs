using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal const string LearnedFlowPath = "learned_flow_model";
    internal const string WaitingForLearnedFlow = "Waiting for local optical flow:";
    private const string UnreliableLearnedFlow = "The learned flow has insufficient consistent visible motion.";
    internal static bool IsLearnedFlowConsumer(string kind) =>
        kind is "Frame Repair" or "Temporal Denoise" or "Temporal Matte" or "Temporal Smooth";

    private static bool UsesLearnedFlow(Resource document, Settings settings) =>
        !DraftTemporal(document) && Value(settings, LearnedFlowPath, "").AsString().Length > 0;

    private bool SkipUnreliableLearnedFlow()
    {
        if (last_error != UnreliableLearnedFlow) return false;
        last_error = "";
        return true;
    }
    private static readonly SemaphoreSlim LearnedFlowSlot = new(1);
    private readonly record struct FlowKey(string Model, ulong Modified, long Length, int Range, int Output,
        Vector2I Extent, string Before, string After);
    private sealed record FlowResult(CompositeLearnedFlow.Pair? Pair, string Error);
    private sealed record FlowWork(FlowKey Key, CancellationTokenSource Cancel, Task<FlowResult> Task);
    private FlowWork? _learnedFlow;
    // Only compact, content-keyed motion grids are retained. They survive
    // clear_cache(), which is also called between pending render retries.
    private readonly Dictionary<FlowKey, FlowResult> _learnedFlowResults = new();

    // Called on the owning editor/render thread. Ordinary render retries must
    // retain this cache; document switches and explicit cancellation do not.
    internal Task CancelLearnedFlow(bool clearResults = true)
    {
        if (clearResults) _learnedFlowResults.Clear();
        var work = _learnedFlow;
        _learnedFlow = null;
        if (work == null) return Task.CompletedTask;
        work.Cancel.Cancel();
        return work.Task.ContinueWith(task =>
        {
            _ = task.Exception;
            work.Cancel.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private CompositeLearnedFlow.Pair? RequestLearnedFlow(Image before, Image after, Settings settings)
    {
        string path = CompositeSourceAssets.Resolve(Value(settings, LearnedFlowPath, "").AsString(), ProjectAssetReference.Root());
        var stamp = TrackingFileStamp(path);
        if (stamp.Length is < 1 or > CompositeLearnedFlow.MaximumModelBytes ||
            !path.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
        { Fail("Choose a trusted local two-image ONNX optical-flow model up to 64 MiB."); return null; }
        int range = Math.Clamp(Value(settings, "learned_flow_range", 0).AsInt32(), 0, 2);
        int output = Math.Clamp(Value(settings, "learned_flow_output", 1).AsInt32(), 0, 63);
        var a = PrepareLearnedFlow(before);
        var b = PrepareLearnedFlow(after);
        var key = new FlowKey(path, stamp.Modified, stamp.Length, range, output, new Vector2I(a.Width, a.Height),
            Convert.ToHexString(SHA256.HashData(a.Rgba)), Convert.ToHexString(SHA256.HashData(b.Rgba)));
        if (_learnedFlow is { } work && work.Task.IsCompleted)
        {
            // Two temporal levels and up to two neighbors per side can share
            // at most sixteen recent motion pairs; the bounded grids cost < 7 MiB.
            if (_learnedFlowResults.Count >= 16) _learnedFlowResults.Remove(_learnedFlowResults.Keys.First());
            _learnedFlowResults[work.Key] = work.Task.IsCompletedSuccessfully ? work.Task.Result
                : new FlowResult(null, work.Task.Exception?.GetBaseException().Message ?? "Optical flow was canceled.");
            work.Cancel.Dispose();
            _learnedFlow = null;
        }
        if (_learnedFlowResults.TryGetValue(key, out var ready))
        {
            if (ready.Pair == null) Fail(ready.Error);
            return ready.Pair;
        }
        // Inference already produces both directions. Temporal filters may
        // approach the exact same recorded pair in the opposite order.
        var reversed = key with { Before = key.After, After = key.Before };
        if (_learnedFlowResults.TryGetValue(reversed, out var reverseReady))
        {
            if (reverseReady.Pair == null) { Fail(reverseReady.Error); return null; }
            return new CompositeLearnedFlow.Pair(reverseReady.Pair.Backward, reverseReady.Pair.Forward);
        }
        if (_learnedFlow == null)
        {
            // Only managed, small rasters cross the worker boundary. Neither
            // render-thread resources nor an unbounded model cache are shared.
            var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var token = timeout.Token;
            _learnedFlow = new FlowWork(key, timeout, Task.Run(async () =>
            {
                try
                {
                    await LearnedFlowSlot.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var pair = CompositeLearnedFlow.Predict(path, a, b, (CompositeLearnedFlow.InputRange)range, output, token);
                        return pair != null ? new FlowResult(pair, "") :
                            new FlowResult(null, UnreliableLearnedFlow);
                    }
                    finally { LearnedFlowSlot.Release(); }
                }
                catch (OperationCanceledException) { return new FlowResult(null, "The local optical-flow request was canceled or timed out."); }
                catch (Exception error) { return new FlowResult(null, "Local optical flow: " + error.Message); }
            }));
        }
        Fail(WaitingForLearnedFlow + " processing a bounded frame pair on the CPU.");
        return null;
    }

    internal static CompositeLearnedFlow.Raster PrepareLearnedFlow(Image image)
    {
        var source = image.GetSize();
        double scale = Math.Min(1, 480.0 / Math.Max(source.X, source.Y));
        var size = new Vector2I(Math.Max(1, (int)Math.Round(source.X * scale)), Math.Max(1, (int)Math.Round(source.Y * scale)));
        var samples = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(image));
        var bytes = new byte[checked(size.X * size.Y * 4)];
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            var uv = (new Vector2(x, y) + Vector2.One * .5f) / (Vector2)size;
            var value = Straight(SampleAssociated(samples, source, uv));
            var color = new Color(Math.Clamp(value.X, 0, 1), Math.Clamp(value.Y, 0, 1),
                Math.Clamp(value.Z, 0, 1), value.W).LinearToSrgb();
            int i = (y * size.X + x) * 4;
            bytes[i] = (byte)Mathf.RoundToInt(Coverage(color.R) * 255);
            bytes[i + 1] = (byte)Mathf.RoundToInt(Coverage(color.G) * 255);
            bytes[i + 2] = (byte)Mathf.RoundToInt(Coverage(color.B) * 255);
            bytes[i + 3] = (byte)Mathf.RoundToInt(Coverage(value.W) * 255);
        }
        return new CompositeLearnedFlow.Raster(size.X, size.Y, bytes);
    }
}
