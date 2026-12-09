using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

internal sealed class ClipboardRawFileQueue
{
    internal sealed record Pending(string Source, string Title, string Folder, string Id, string Destination,
        long SourceLength, DateTime SourceModifiedUtc, bool DeleteSourceOnCommit = false);
    private readonly Queue<Pending> _queued = new();
    private CancellationTokenSource _cancel = new();
    private (Pending Item, Task<string> Work)? _active;
    private bool _discardActive;

    internal bool HasWork => _active.HasValue || _queued.Count > 0;
    internal bool HasCancelableWork => _queued.Count > 0 || _active.HasValue && !_discardActive;

    internal void Enqueue(Pending item) => _queued.Enqueue(item);

    internal void Process(Action<Pending, string> completed)
    {
        if (_active is { } running)
        {
            if (!running.Work.IsCompleted)
                return;
            _active = null;
            string error;
            try { error = running.Work.GetAwaiter().GetResult(); }
            catch (Exception) { error = "The background clipboard copy could not finish · " + running.Item.Title; }
            bool discard = _discardActive;
            _discardActive = false;
            if (discard)
            {
                if (error.Length == 0) RemoveUncommitted(running.Item);
            }
            else completed(running.Item, error);
        }
        if (_queued.TryDequeue(out Pending? next))
        {
            var token = _cancel.Token;
            _active = (next, Task.Run(() => Copy(next, token)));
        }
    }

    private static string Copy(Pending item, CancellationToken cancel)
    {
        string staging = item.Destination + ".pending";
        bool ready = false;
        bool ownsStaging = false;
        try
        {
            cancel.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
            const int chunkSize = 256 * 1024;
            const int streamBufferSize = 64 * 1024;
            using (var source = new FileStream(item.Source, FileMode.Open, FileAccess.Read, FileShare.Read, streamBufferSize, FileOptions.SequentialScan))
            {
                if (source.Length != item.SourceLength || File.GetLastWriteTimeUtc(item.Source) != item.SourceModifiedUtc)
                    return "The source changed while waiting to copy · " + item.Title;
                if (string.Equals(Path.GetExtension(item.Source), ".glb", StringComparison.OrdinalIgnoreCase))
                {
                    if (!SelfContainedGlb(source, cancel))
                        return "This GLB is invalid or references external files. Save it as an editable Kiwi model first.";
                    source.Position = 0;
                }
                using var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    streamBufferSize, FileOptions.SequentialScan);
                ownsStaging = true;
                byte[] buffer = new byte[chunkSize];
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                }
                if (output.Length != item.SourceLength || File.GetLastWriteTimeUtc(item.Source) != item.SourceModifiedUtc)
                    return "The source changed during the copy · " + item.Title;
                output.Flush(flushToDisk: true);
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(staging, item.Destination);
            ready = true;
            return "";
        }
        catch (OperationCanceledException)
        {
            return "Clipboard copy canceled.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException or JsonException)
        {
            return "Could not copy " + item.Title + " to Super Clipboard.";
        }
        finally
        {
            if (!ready && ownsStaging)
                RemoveStaging(item);
            else if (!ready)
                RemoveEmptyDestinationDirectory(item);
        }
    }

    private static bool SelfContainedGlb(Stream source, CancellationToken cancel)
    {
        if (source.Length < 20) return false;
        using var reader = new BinaryReader(source, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != 0x46546c67 || reader.ReadUInt32() != 2 || reader.ReadUInt32() != source.Length) return false;
        uint length = reader.ReadUInt32(), kind = reader.ReadUInt32();
        if (kind != 0x4e4f534a || length > 16 * 1024 * 1024 || length > source.Length - 20) return false;
        cancel.ThrowIfCancellationRequested();
        byte[] json = reader.ReadBytes((int)length);
        if (json.Length != length) return false;
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
        foreach (string key in new[] { "buffers", "images" })
        {
            if (!document.RootElement.TryGetProperty(key, out var items)) continue;
            if (items.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in items.EnumerateArray())
            {
                cancel.ThrowIfCancellationRequested();
                if (item.ValueKind != JsonValueKind.Object) return false;
                if (item.TryGetProperty("uri", out var uri) &&
                    (uri.ValueKind != JsonValueKind.String || !uri.GetString()!.StartsWith("data:", StringComparison.Ordinal))) return false;
            }
        }
        return true;
    }

    internal void Close()
    {
        _queued.Clear();
        _cancel.Cancel();
        if (_active is { } running)
            _ = running.Work.ContinueWith(task =>
            {
                if (task.Status == TaskStatus.RanToCompletion && task.Result.Length == 0)
                    RemoveUncommitted(running.Item);
            }, TaskScheduler.Default);
        _active = null;
        _cancel.Dispose();
    }

    internal void CancelPending()
    {
        _queued.Clear();
        if (_active == null || _discardActive) return;
        _discardActive = true;
        _cancel.Cancel();
        _cancel.Dispose();
        _cancel = new CancellationTokenSource();
    }

    internal static void RemoveUncommitted(Pending item)
    {
        try
        {
            File.Delete(item.Destination + ".pending");
            File.Delete(item.Destination);
            string? directory = Path.GetDirectoryName(item.Destination);
            if (directory != null && Directory.Exists(directory))
                Directory.Delete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void RemoveStaging(Pending item)
    {
        try
        {
            File.Delete(item.Destination + ".pending");
            string? directory = Path.GetDirectoryName(item.Destination);
            if (directory != null && Directory.Exists(directory)) Directory.Delete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void RemoveEmptyDestinationDirectory(Pending item)
    {
        try
        {
            string? directory = Path.GetDirectoryName(item.Destination);
            if (directory != null && Directory.Exists(directory)) Directory.Delete(directory);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
