using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;

public partial class CompositingEvaluator
{
    private PreviewMetrics? _previewMetrics;
    private long _memoryCheckedAt;
    private long _workingSetBytes;

    internal PreviewMetrics MeasurePreview() => _previewMetrics = new PreviewMetrics(this);

    private long PreviewWorkingSet()
    {
        long now = Stopwatch.GetTimestamp();
        if (_memoryCheckedAt != 0 && Stopwatch.GetElapsedTime(_memoryCheckedAt, now).TotalSeconds < 1)
            return _workingSetBytes;
        _memoryCheckedAt = now;
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            _workingSetBytes = process.WorkingSet64;
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _workingSetBytes = 0;
        }
        return _workingSetBytes;
    }

    internal sealed class PreviewMetrics : IDisposable
    {
        private readonly CompositingEvaluator _owner;
        private readonly long _started = Stopwatch.GetTimestamp();
        private readonly Dictionary<(string Graph, string Node, string Kind), (double Milliseconds, int Evaluations, int Hits)> _nodes = new();
        internal int CacheHits { get; set; }
        internal int TilesRendered { get; set; }
        internal int TilesReused { get; set; }

        internal PreviewMetrics(CompositingEvaluator owner) => _owner = owner;

        internal void RecordNode(string graph, string id, string kind, long started, bool cached = false)
        {
            var key = (graph, id, kind);
            var previous = _nodes.GetValueOrDefault(key);
            _nodes[key] = (previous.Milliseconds + (cached ? 0 : Stopwatch.GetElapsedTime(started).TotalMilliseconds),
                previous.Evaluations + (cached ? 0 : 1), previous.Hits + (cached ? 1 : 0));
        }

        internal string Describe(CompositeBuffer? result, string selectedGraph = "", string selectedNode = "")
        {
            var lines = new List<string>();
            if (result?.image is { } image)
            {
                lines.Add($"{image.GetWidth()} × {image.GetHeight()}  ·  {result.channel_layout}  ·  {result.precision}  ·  {result.color_space}");
                lines.Add($"Alpha {result.alpha_association}  ·  Estimated raster {CacheBytes(result) / 1048576d:F1} MiB");
                if (result.channel_layout == "motion_xy")
                    lines.Add($"Motion {result.motion_units} · {result.motion_direction.Replace('_', ' ')} · {result.motion_interval:F6} s");
                if (result.InputInterpretation.Length > 0) lines.Add(result.InputInterpretation);
                if (result.FootagePath.Length > 0 && double.IsFinite(result.FootageTime))
                {
                    int frame = _owner.FootageReader?.ReadyIndex(result.FootagePath)?.Ordinal(result.FootageTime) ?? -1;
                    string ordinal = frame >= 0 ? $" · Frame index {frame}" : "";
                    lines.Add($"Source {Path.GetFileName(result.FootagePath)} · Clip time {result.FootageTime:F6} s{ordinal}");
                }
                lines.Add($"Output time {result.frame_time:F6} s · {result.coordinate_domain}");
            }
            lines.Add($"Evaluation {Stopwatch.GetElapsedTime(_started).TotalMilliseconds:F1} ms");
            long resident = _owner.PreviewWorkingSet();
            if (resident > 0) lines.Add($"Kiwi process memory  ·  {resident / 1048576d:F1} MiB resident");
            lines.Add($"Cache hits {CacheHits}  ·  {(_owner._cacheBytes + _owner._tileCacheBytes + _owner._textCacheBytes) / 1048576d:F1} MiB estimated");
            if (_owner.SceneRenderer is { } scenes &&
                (scenes.Footage.LastDecode != null || scenes.PassTimings.Count > 0))
            {
                lines.Add($"Source frame caches  ·  {(scenes.CachedBytes + scenes.Footage.CachedBytes) / 1048576d:F1} MiB estimated");
                lines.Add("Last completed source work");
                if (scenes.Footage.LastDecode is { } decode)
                    lines.Add($"  Video decode  ·  {decode.Milliseconds:F1} ms  ·  {Path.GetFileName(decode.Path)} at {decode.Time:F3} s");
                foreach (var (pass, timing) in scenes.PassTimings.OrderBy(pair => pair.Key))
                    lines.Add($"  {pass} pass  ·  {timing.Milliseconds:F1} ms wall time  ·  {Path.GetFileName(timing.Path)} at {timing.Time:F3} s");
            }
            double occlusion = _nodes.Where(pair => pair.Key.Kind == "Depth Compare").Sum(pair => pair.Value.Milliseconds);
            if (occlusion > 0) lines.Add($"Depth occlusion including inputs  ·  {occlusion:F1} ms");
            if (TilesRendered > 0) lines.Add($"Output tiles {TilesRendered}  ·  Reused intermediate tiles {TilesReused}");
            foreach (var (node, stats) in _nodes)
                if (node.Graph == selectedGraph && node.Node == selectedNode)
                    lines.Add($"Selected {node.Kind}  ·  {stats.Evaluations} evaluated  ·  {stats.Hits} cache hits  ·  {stats.Milliseconds:F1} ms");
            if (_nodes.Any(pair => pair.Value.Evaluations > 0))
            {
                lines.Add("Node time including inputs");
                foreach (var (node, stats) in _nodes.Where(pair => pair.Value.Evaluations > 0)
                             .OrderByDescending(pair => pair.Value.Milliseconds).Take(5))
                    lines.Add($"  {node.Kind}  {stats.Milliseconds:F1} ms  ·  {stats.Evaluations}×");
            }
            return string.Join("\n", lines);
        }

        public void Dispose()
        {
            if (_owner._previewMetrics == this) _owner._previewMetrics = null;
        }
    }
}
