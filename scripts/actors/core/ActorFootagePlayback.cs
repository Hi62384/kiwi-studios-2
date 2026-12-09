using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Quality = CompositeSceneRenderHost.Quality;

internal sealed class ActorFootagePlayback : IDisposable
{
    internal const string Property = "footage_edit";
    internal const string TexturePixelAspect = "kiwi_edited_video_pixel_aspect";
    private sealed record Entry(CompositingDocument Document, (ulong Modified, long Length) Stamp,
        int Axis, Quality Quality);
    private readonly Dictionary<string, ((ulong Modified, long Length) Stamp, string Source, string Message)> _failures = new();
    private readonly record struct FrameKey(string Link, string Source, (ulong Modified, long Length) SourceStamp,
        double Time, int Axis, Quality Quality);
    private readonly Dictionary<string, Entry> _documents = new(ProjectAssetReference.Comparison == StringComparison.OrdinalIgnoreCase
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<FrameKey, ImageTexture> _frames = new();
    private readonly Dictionary<(string Actor, string Link, string Source),
        (double Requested, ImageTexture? Texture, ulong Deadline, string Error)> _interactive = new();
    private readonly CompositingEvaluator _evaluate;
    private readonly CompositeWorkspacePreview _display = new();

    internal ActorFootagePlayback(CompositeSceneRenderHost host) => _evaluate = new CompositingEvaluator { FootageReaderOverride = host.Footage };

    internal static string Check(CompositingDocument document, string source)
    {
        if (!document.processing_settings.GetValueOrDefault("footage_workspace", false).AsBool())
            return "Choose a saved document from Footage Editing.";
        if (!double.IsFinite(document.duration) || document.duration <= 0)
            return "The footage edit has an invalid duration.";
        if (FindSource(document, source) == null)
            return "The footage edit does not contain this actor’s original video.";
        if (document.layers.OfType<CompositeLayer>().Any(layer => layer.kind is
            (int)CompositeLayer.Kind.Cgi or (int)CompositeLayer.Kind.Vfx or (int)CompositeLayer.Kind.LinkedComposition))
            return "Use a footage edit without linked scenes or nested compositions.";
        if (document.graphs.OfType<CompositeGraph>().SelectMany(graph => graph.nodes.OfType<CompositeGraphNode>())
            .Any(node => node.kind.StartsWith("Scene ", StringComparison.Ordinal) || node.kind == "Object Matte"))
            return "Use a footage edit without scene render nodes.";
        return "";
    }

    private static CompositeLayer? FindSource(CompositingDocument document, string source)
    {
        string root = ProjectAssetReference.Root();
        string expected = CompositeSourceAssets.Resolve(source, root);
        if (expected.Length == 0) return null;
        string primary = document.processing_settings.GetValueOrDefault("footage_source_layer", "").AsString();
        return document.layers.OfType<CompositeLayer>().FirstOrDefault(layer => layer.kind == (int)CompositeLayer.Kind.Video &&
            (primary.Length == 0 || layer.id == primary) &&
            string.Equals(CompositeSourceAssets.Resolve(layer.source_path, root), expected, ProjectAssetReference.Comparison));
    }

    internal static bool CoversClip(CompositingDocument document, string source, ActorClip clip)
    {
        if (FindSource(document, source) is not { } basis || !double.IsFinite(basis.playback_speed) || basis.playback_speed <= 0)
            return false;
        double extent = Math.Min(document.duration, basis.end_time) - basis.start_time;
        double last = basis.source_time_offset + extent * basis.playback_speed;
        return clip.source_offset >= basis.source_time_offset - .000001 &&
            clip.source_offset + clip.duration * clip.playback_speed <= last + .000001;
    }

    internal Texture2D? Preview(string actor, string link, string source, double sourceTime)
    {
        if (!double.IsFinite(sourceTime)) return null;
        var identity = (actor, link, source);
        ulong now = Time.GetTicksMsec();
        if (!_interactive.TryGetValue(identity, out var preview) || now >= preview.Deadline ||
            Math.Abs(sourceTime - preview.Requested) > .6)
        {
            if (_interactive.Count >= 8 && !_interactive.ContainsKey(identity)) _interactive.Remove(_interactive.Keys.First());
            preview = (sourceTime, null, now + 2000, "");
        }
        var frame = Frame(link, source, preview.Requested, 640, Quality.Fast);
        if (frame.Texture is ImageTexture texture)
        {
            _interactive[identity] = (sourceTime, texture, now + 2000, "");
            return texture;
        }
        if (!CompositeSceneRenderHost.Pending(frame.Error))
        {
            _interactive[identity] = (sourceTime, null, now + 2000, frame.Error);
            return null;
        }
        _interactive[identity] = (preview.Requested, preview.Texture, preview.Deadline, "");
        return preview.Texture;
    }

    internal string PreviewError(string actor, string link, string source) =>
        _interactive.TryGetValue((actor, link, source), out var state) ? state.Error : "";

    internal (Texture2D? Texture, string Error) Frame(string link, string source, double sourceTime, int axis, Quality quality)
    {
        link = CompositeSourceAssets.Resolve(link, ProjectAssetReference.Root());
        if (link.Length == 0 || !Godot.FileAccess.FileExists(link)) return (null, "The linked footage edit is missing.");
        var stamp = CompositingEvaluator.TrackingFileStamp(link);
        if (_failures.TryGetValue(link, out var failed) && failed.Stamp == stamp && failed.Source == source)
            return (null, failed.Message);
        if (!_documents.TryGetValue(link, out var entry) || entry.Stamp != stamp || entry.Axis != axis || entry.Quality != quality)
        {
            if (entry != null) Remove(link);
            if (_documents.Count >= 3) Remove(_documents.Keys.First());
            using var loaded = ResourceLoader.Load(ProjectSettings.LocalizePath(link), cacheMode: ResourceLoader.CacheMode.Ignore);
            if (loaded is not CompositingDocument original) return LoadError("The linked footage edit could not be read.");
            string problem = Check(original, source);
            if (problem.Length > 0) return LoadError(problem);
            var prepared = (CompositingDocument)_display.Prepare(original, axis, quality == Quality.Fast, quality);
            prepared.processing_settings["cache"] = false;
            entry = new Entry(prepared, stamp, axis, quality);
            _documents.Add(link, entry);
        }

        var basis = FindSource(entry.Document, source);
        if (basis == null) return (null, "The linked footage edit uses a different source video.");
        if (!double.IsFinite(sourceTime) || !double.IsFinite(basis.playback_speed) || basis.playback_speed <= 0)
            return (null, "The linked footage edit has invalid source timing.");
        double time = basis.start_time + (sourceTime - basis.source_time_offset) / basis.playback_speed;
        double end = Math.Min(basis.end_time, entry.Document.duration);
        if (!double.IsFinite(time) || !double.IsFinite(end) || time < basis.start_time - .000001 || time >= end)
            return (null, "This frame is outside the linked footage edit. Extend the edit or trim the scene clip.");
        time = Math.Max(basis.start_time, time);
        var sourceStamp = CompositingEvaluator.TrackingFileStamp(CompositeSourceAssets.Resolve(source, ProjectAssetReference.Root()));
        if (sourceStamp.Modified == 0) return (null, "The actor’s original video is missing.");
        var key = new FrameKey(link, source, sourceStamp, Math.Round(sourceTime, 6), axis, quality);
        if (_frames.TryGetValue(key, out var existing)) return (existing, "");

        var doc = entry.Document;
        var graph = doc.workspace_state.GetValueOrDefault("mode", 0).AsInt32() == 1
            ? doc.graphs.OfType<CompositeGraph>().FirstOrDefault(item => item.id == doc.active_graph_id) : null;
        using var frame = graph == null ? _evaluate.evaluate(doc, time) : _evaluate.evaluate_graph(doc, graph, time);
        if (frame?.image is not { } pixels)
            return (null, _evaluate.last_error.Length > 0 ? _evaluate.last_error : "The footage edit did not produce a frame.");
        using (pixels)
        using (var display = _display.DisplayColor(frame, doc))
        {
            // The actor material holds a reference after a texture leaves this cache.
            if (_frames.Count >= (axis > 1280 ? 2 : 6)) _frames.Remove(_frames.Keys.First());
            var texture = ImageTexture.CreateFromImage(display);
            texture.SetMeta(TexturePixelAspect, frame.pixel_aspect_ratio);
            _frames.Add(key, texture);
            return (texture, "");
        }

        (Texture2D?, string) LoadError(string message)
        {
            if (_failures.Count >= 8 && !_failures.ContainsKey(link)) _failures.Remove(_failures.Keys.First());
            _failures[link] = (stamp, source, message);
            return (null, message);
        }
    }

    private void Remove(string path)
    {
        if (_documents.Remove(path, out var entry)) entry.Document.Dispose();
        foreach (var key in _frames.Keys.Where(key => key.Link == path).ToArray()) _frames.Remove(key);
        _evaluate.clear_cache();
    }

    public void Dispose()
    {
        foreach (var entry in _documents.Values) entry.Document.Dispose();
        _documents.Clear();
        _failures.Clear();
        _frames.Clear();
        _interactive.Clear();
        _evaluate.clear_cache();
        _evaluate.Dispose();
        _display.Dispose();
    }
}
