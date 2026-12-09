using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingWorkspace
{
    private static readonly string[] DropResources = [nameof(ActorSceneData), nameof(CompositingDocument)];
    private static readonly string[] VideoDropExtensions = GetVideoDropExtensions();

    private static string[] GetVideoDropExtensions()
    {
        using var formats = ActorVideo.extensions();
        return formats.Select(format => format.AsString()).ToArray();
    }

    internal void InstallAssetDropTarget(Control target)
    {
        target.SetDragForwarding(default,
            Callable.From<Vector2, Variant, bool>((_, payload) =>
                IsVisibleInTree() && ActorTimelineCanvas.dropped_paths(payload).Any(CanDropAsset)),
            Callable.From<Vector2, Variant>((_, payload) => DropAssets(payload)));
        target.TooltipText = "Drop images, video, saved scenes, or compositions.";
    }

    private static bool CanDropAsset(string path)
    {
        if (path.Length == 0) return false;
        string extension = path.GetExtension().ToLowerInvariant();
        return CompositeWorkspaceFiles.RasterExtensions.Contains(extension) || VideoDropExtensions.Contains(extension) ||
            extension is "tres" or "res";
    }

    private void DropAssets(Variant data)
    {
        if (!IsVisibleInTree()) return;
        var paths = ActorTimelineCanvas.dropped_paths(data)
            .Where(source => source.Length > 0).Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        if (paths.Length == 0) return;
        var before = Snapshot();
        var sequences = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        int added = 0;
        string linkError = "";
        foreach (string source in paths)
        {
            if (!CanDropAsset(source) || !Godot.FileAccess.FileExists(source)) continue;
            string extension = source.GetExtension().ToLowerInvariant();
            if (CompositeWorkspaceFiles.RasterExtensions.Contains(extension))
            {
                if (AddImageAsset(source, sequences)) added++;
            }
            else if (VideoDropExtensions.Contains(extension))
            {
                using var metadata = ActorVideo.info(source);
                if (AddVideoAsset(source, metadata)) added++;
            }
            else if (AddResourceAsset(source, out string error)) added++;
            else if (error.Length > 0) linkError = error;
        }
        if (added == 0)
        {
            before.Dispose();
            status.Text = linkError.Length > 0 ? linkError : "None of the dropped files could be added.";
            return;
        }
        string message = added == 1 ? "Added 1 source layer" : $"Added {added} source layers";
        if (paths.Length > added) message += $" · Skipped {paths.Length - added}";
        _commit(message, before);
    }

    private Resource AddSourceLayer(CompositeLayer.Kind kind, string source)
    {
        var layer = _documents.add_layer_resource(document, (int)kind, source.GetFile().GetBaseName());
        layer.Set("source_path", source);
        selected_id = Text(layer, "id");
        return layer;
    }

    private bool AddImageAsset(string source, HashSet<string>? importedSequences = null)
    {
        bool namedSequence = CompositeImageSequence.TryPattern(source, out string pattern, out int first) &&
            CompositeNamedExrSequence.TryLayout(pattern, first, out _);
        if (namedSequence && importedSequences != null && !importedSequences.Add(pattern)) return false;
        var layer = AddSourceLayer(CompositeLayer.Kind.Image, source);
        if (!namedSequence) return true;
        if (_graphs.create_graph(document, Text(layer, "id")) is not CompositeGraph graph ||
            graph.nodes.Count == 0 || graph.nodes[0] is not CompositeGraphNode input) return true;
        input.kind = CompositeImageSequence.Kind;
        input.settings = new Settings();
        CompositeImageSequence.SetPattern(input.settings, pattern, first);
        selected_graph_node_id = input.id;
        SetSequenceLength(layer, input.settings);
        return true;
    }

    private void SetSequenceLength(Resource layer, Settings settings)
    {
        int first = settings.GetValueOrDefault("first", 0).AsInt32();
        int last = settings.GetValueOrDefault("last", -1).AsInt32();
        double rate = settings.GetValueOrDefault("fps", 24d).AsDouble();
        if (last < first || !double.IsFinite(rate) || rate <= 0) return;
        double length = ((long)last - first + 1) / rate;
        layer.Set("end_time", Math.Min(length, document.Get("duration").AsDouble()));
    }

    private bool AddVideoAsset(string source, Settings metadata)
    {
        double duration = metadata.GetValueOrDefault("duration", 0d).AsDouble();
        if (!double.IsFinite(duration) || duration <= 0) return false;
        using var layers = document.Get("layers").AsGodotArray();
        if (IsFootage() && !layers.Any(entry => entry.As<Resource>()?.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video))
        {
            var geometry = CompositeFootageGeometry.Read(metadata);
            if (geometry.Size.X > 0 && geometry.Size.Y > 0)
            {
                document.Set("canvas_size", geometry.Size);
                document.Set("pixel_aspect_ratio", geometry.PixelAspect);
            }
            document.Set("duration", Math.Max(.001, duration));
            double fps = metadata.GetValueOrDefault("fps", double.NaN).AsDouble();
            if (double.IsFinite(fps)) document.Set("frame_rate", Math.Clamp(fps, 1, 240));
        }
        var layer = AddSourceLayer(CompositeLayer.Kind.Video, source);
        layer.Set("end_time", Math.Min(duration, document.Get("duration").AsDouble()));
        return true;
    }

    private bool AddResourceAsset(string source, out string error)
    {
        error = "";
        if (!FileOperationsNative.NativeHeaderMayMatch(source, DropResources)) return false;
        using var original = ResourceLoader.Exists(source)
            ? ResourceLoader.Load(source, "", ResourceLoader.CacheMode.Ignore) : null;
        if (original is ActorSceneData)
        {
            var layer = AddSourceLayer(CompositeLayer.Kind.Cgi, source);
            layer.Set("settings", new Settings { ["live_scene"] = true });
            return true;
        }
        if (original is not CompositingDocument composition || !double.IsFinite(composition.duration) || composition.duration <= 0)
            return false;
        error = CompositionLinkError(source, composition);
        if (error.Length > 0) return false;
        var linked = AddSourceLayer(CompositeLayer.Kind.LinkedComposition, source);
        linked.Set("end_time", Math.Min(composition.duration, document.Get("duration").AsDouble()));
        return true;
    }

    internal bool IsCurrentCompositionPath(string source)
    {
        string authored = path.Length > 0 ? path : document.ResourcePath;
        return authored.Length > 0 && source.Length > 0 && string.Equals(ProjectAssetReference.Normalize(authored),
            ProjectAssetReference.Normalize(source), ProjectAssetReference.Comparison);
    }
}
