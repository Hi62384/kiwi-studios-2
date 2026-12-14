using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

internal sealed class CompositeFootageFrames : IDisposable
{
    private sealed record SourceKey(string Path, ulong Modified, long Size);
    private sealed record FrameKey(SourceKey Source, double Time, int Width, int Height,
        CompositeFootageDecoder.ColorProfile Color, CompositeFootageDecoder.Fields Fields)
    {
        internal long Bytes => (long)Width * Height * (Color.LinearDecode ? 8 : 4);
    }
    private readonly Dictionary<SourceKey, Task<CompositeFootageDecoder.Index>> _indices = new();
    private readonly Dictionary<FrameKey, Task<(byte[] Pixels, double Milliseconds)>> _pending = new();
    private readonly Dictionary<FrameKey, (Image Image, long Bytes, LinkedListNode<FrameKey> Recency)> _images = new();
    private readonly LinkedList<FrameKey> _recentImages = new();
    private readonly Dictionary<FrameKey, string> _errors = new();
    private readonly CancellationTokenSource _session = new();
    private readonly SemaphoreSlim _indexSlot = new(1);
    private readonly SemaphoreSlim _decoderSlots = new(2);
    private long _imageBytes;
    private long _pendingBytes;
    internal long CachedBytes => _imageBytes;
    internal (string Path, double Time, double Milliseconds)? LastDecode { get; private set; }
    internal const long Budget = 96L * 1024 * 1024;

    internal bool TryStep(string file, double time, int direction, out double next)
    {
        next = time;
        if (!TryOffset(file, time, Math.Sign(direction), out double candidate)) return false;
        if (double.IsFinite(candidate)) next = candidate;
        return true;
    }

    internal bool TryOffset(string file, double time, int offset, out double next)
    {
        next = double.NaN;
        if (!double.IsFinite(time) || file.Length == 0) return false;
        if (ReadyIndex(file) is not { } index) return false;
        next = index.Offset(time, offset);
        return true;
    }

    internal CompositeFootageDecoder.Index? ReadyIndex(string file)
    {
        if (file.Length == 0) return null;
        var stamp = CompositingEvaluator.TrackingFileStamp(file);
        var source = new SourceKey(ProjectSettings.GlobalizePath(file), stamp.Modified, stamp.Length);
        return _indices.TryGetValue(source, out var index) && index.IsCompletedSuccessfully ? index.Result : null;
    }

    internal (Image? Image, string Error, double Time, CompositeFootageDecoder.ColorProfile Color) Frame(string file, double time, int maximumPixels = int.MaxValue,
        CompositeFootageDecoder.Fields fields = CompositeFootageDecoder.Fields.Original,
        CompositeInputColor.Profile inputColor = CompositeInputColor.Profile.Auto)
    {
        if (file.Length == 0 || !Godot.FileAccess.FileExists(file)) return (null, "The footage file is missing.", double.NaN, default);
        using var media = ActorVideo.info(file);
        if (media.Count == 0) return (null, "The footage format could not be read.", double.NaN, default);
        if (!double.IsFinite(time)) return (null, "The footage time is invalid.", double.NaN, default);
        time = Math.Clamp(time, 0, Math.Max(0, media["duration"].AsDouble() - .000001));
        var size = CompositeFootageGeometry.Fit(CompositeFootageGeometry.Read(media).Size, maximumPixels);
        int width = size.X, height = size.Y;
        if (width <= 0 || height <= 0 || (long)width * height * 4 > Budget)
            return (null, "The footage frame exceeds the decode memory limit.", double.NaN, default);
        var stamp = CompositingEvaluator.TrackingFileStamp(file);
        var source = new SourceKey(ProjectSettings.GlobalizePath(file), stamp.Modified, stamp.Length);

        if (!_indices.TryGetValue(source, out var index))
        {
            if (_indices.Count >= 8)
            {
                foreach (var old in new List<SourceKey>(_indices.Keys))
                    if (_indices[old].IsCompleted && _indices.Remove(old)) break;
            }
            if (_indices.Count >= 8) return Wait(file);
            index = LoadIndex(ActorVideo.executable("ffprobe"), source.Path, _session.Token);
            _indices[source] = index;
        }
        if (!index.IsCompleted) return Wait(file);
        if (!index.IsCompletedSuccessfully) return (null, Failure(index), double.NaN, default);
        if (fields == CompositeFootageDecoder.Fields.Auto &&
            media.GetValueOrDefault("field_order", "").AsString() == "progressive")
            fields = CompositeFootageDecoder.Fields.Original;
        var color = index.Result.Color with { Interpretation = inputColor };
        var key = new FrameKey(source, index.Result.At(time), width, height, color, fields);
        if (key.Bytes > Budget) return (null, "The high-precision footage frame exceeds the decode memory limit.", double.NaN, default);
        if (ReadCached(key) is { } cached) return (cached, "", key.Time, key.Color);
        if (_errors.TryGetValue(key, out string? failed)) return (null, failed, double.NaN, default);

        foreach (var request in new List<FrameKey>(_pending.Keys))
            if (_pending[request].IsCompleted) Collect(request);
        if (ReadCached(key) is { } collected) return (collected, "", key.Time, key.Color);
        if (_errors.TryGetValue(key, out failed)) return (null, failed, double.NaN, default);
        if (_pending.Count < 8 && _pendingBytes + key.Bytes <= Budget && !_pending.ContainsKey(key))
        {
            _pending[key] = Decode(key, ActorVideo.executable("ffmpeg"), _session.Token);
            _pendingBytes += key.Bytes;
        }
        return Wait(file);
    }

    private static (Image?, string, double, CompositeFootageDecoder.ColorProfile) Wait(string file) =>
        (null, "Waiting for the requested video frame: " + file, double.NaN, default);
    private static string Failure(Task task) => task.Exception?.GetBaseException().Message ?? "The footage decode was cancelled.";

    private async Task<CompositeFootageDecoder.Index> LoadIndex(string probe, string path, CancellationToken cancellation)
    {
        await _indexSlot.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromMinutes(2));
            return await CompositeFootageDecoder.ReadIndex(probe, path, limit.Token).ConfigureAwait(false);
        }
        finally { _indexSlot.Release(); }
    }

    private async Task<(byte[] Pixels, double Milliseconds)> Decode(FrameKey frame, string ffmpeg, CancellationToken cancellation)
    {
        await _decoderSlots.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(25));
            long start = Stopwatch.GetTimestamp();
            var pixels = await CompositeFootageDecoder.Decode(ffmpeg, frame.Source.Path, frame.Time, frame.Width, frame.Height,
                limit.Token, frame.Color, frame.Fields).ConfigureAwait(false);
            return (pixels, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        finally { _decoderSlots.Release(); }
    }

    private void Collect(FrameKey key)
    {
        var task = _pending[key];
        _pending.Remove(key);
        _pendingBytes -= key.Bytes;
        if (!task.IsCompletedSuccessfully)
        {
            if (_errors.Count >= 32) _errors.Clear();
            _errors[key] = Failure(task);
            return;
        }
        var decoded = task.Result;
        LastDecode = (key.Source.Path, key.Time, decoded.Milliseconds);
        long bytes = decoded.Pixels.Length;
        RemoveCached(key);
        while (_recentImages.First is { } oldest &&
            (_imageBytes + bytes > Budget || _images.Count >= 16))
            RemoveCached(oldest.Value);
        _images[key] = (Image.CreateFromData(key.Width, key.Height, false,
            key.Color.LinearDecode ? Image.Format.Rgbah : Image.Format.Rgba8, decoded.Pixels),
            bytes, _recentImages.AddLast(key));
        _imageBytes += bytes;
    }

    private Image? ReadCached(FrameKey key)
    {
        if (!_images.TryGetValue(key, out var entry)) return null;
        _recentImages.Remove(entry.Recency);
        _recentImages.AddLast(entry.Recency);
        return entry.Image;
    }

    private void RemoveCached(FrameKey key)
    {
        if (!_images.Remove(key, out var entry)) return;
        _recentImages.Remove(entry.Recency);
        _imageBytes -= entry.Bytes;
        entry.Image.Dispose();
    }

    public void Dispose()
    {
        _session.Cancel();
        _session.Dispose();
        foreach (var entry in _images.Values) entry.Image.Dispose();
        _images.Clear();
        _recentImages.Clear();
        _imageBytes = 0;
    }
}
