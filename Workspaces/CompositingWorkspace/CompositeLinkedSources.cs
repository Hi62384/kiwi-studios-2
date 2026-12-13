using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class CompositingEvaluator
{
    private readonly Dictionary<string, ((ulong Modified, long Length) Stamp, Resource? Source)> _linkedSources =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static string LinkedPath(string path) => ProjectSettings.GlobalizePath(path).SimplifyPath();

    internal Resource? LoadLinked(string path)
    {
        if (path.Length == 0) return null;
        string key = LinkedPath(path);
        var stamp = TrackingFileStamp(path);
        if (_linkedSources.TryGetValue(key, out var saved) && saved.Stamp == stamp) return saved.Source;
        var resource = ResourceLoader.Exists(path) ? ResourceLoader.Load<Resource>(path, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
        if (_linkedSources.Count >= 64 && !_linkedSources.ContainsKey(key))
            _linkedSources.Remove(_linkedSources.Keys.First());
        _linkedSources[key] = (stamp, resource);
        return resource;
    }

    private (int Version, bool ImageSequences) LinkedVersion(Resource document, Resource? extraGraph = null)
    {
        bool imageSequences = false;
        bool embeddedLensVersion = false;
        var signature = new HashCode();
        var visited = new HashSet<string>(_linkedSources.Comparer);
        void Visit(Resource source, int depth)
        {
            if (depth >= 32 || visited.Count >= 512) return;
            using var layers = source.Get("layers").AsGodotArray();
            foreach (var value in layers)
            {
                if (value.As<Resource>() is not { } layer) continue;
                int kind = layer.Get("kind").AsInt32();
                using var options = Options(layer);
                AddTrackingVersion(options);
                string path;
                if (kind == (int)CompositeLayer.Kind.LinkedComposition) path = Text(layer, "source_path");
                else if ((CompositeLayer.Kind)kind is CompositeLayer.Kind.Image or CompositeLayer.Kind.Video or
                         CompositeLayer.Kind.Cgi or CompositeLayer.Kind.Vfx)
                {
                    path = Text(layer, "source_path");
                    if (path.Length == 0 || visited.Count >= 512) continue;
                    string key = LinkedPath(path);
                    if (visited.Add(key)) signature.Add(TrackingFileStamp(path));
                    if ((CompositeLayer.Kind)kind is CompositeLayer.Kind.Cgi or CompositeLayer.Kind.Vfx)
                    {
                        if (Value(options, "live_scene", false).AsBool() && SceneRenderer is { } scenes && visited.Add("scene:" + key))
                            signature.Add(scenes.SourceVersion(path, TrackingFileStamp(path)));
                    }
                    continue;
                }
                else if (kind == (int)CompositeLayer.Kind.Mask)
                {
                    if (Value(options, CompositePaintedMatte.Enabled, false).AsBool())
                    {
                        // Long disk-backed mattes sample and stamp only their
                        // active raster(s). Skip thousands of file stats per
                        // frame and disable outer-cache reuse, as for image sequences.
                        if (options.Count > 512) imageSequences = true;
                        else
                        {
                            foreach (var frame in CompositePaintedMatte.Frames(options))
                            {
                                string resolved = CompositeSourceAssets.Resolve(frame.Path, ProjectAssetReference.Root());
                                if (visited.Count >= 512) { imageSequences = true; break; }
                                if (visited.Add(LinkedPath(resolved))) signature.Add(TrackingFileStamp(resolved));
                            }
                        }
                    }
                    path = Value(options, CompositingWorkspace.LinkedMatte, "").AsString();
                }
                else continue;
                if (path.Length == 0 || !visited.Add(LinkedPath(path))) continue;
                signature.Add(TrackingFileStamp(path));
                if (LoadLinked(path) is { } linked && IsDocument(linked))
                {
                    signature.Add(_documents.SignatureWithGraph(linked, null, includeLayout: false));
                    Visit(linked, depth + 1);
                }
            }
            using var graphs = source.Get("graphs").AsGodotArray();
            foreach (var graph in graphs)
                if (graph.As<Resource>() is { } processing) VisitGraph(processing, source, depth);
        }
        void VisitGraph(Resource graph, Resource source, int depth)
        {
            if (depth >= 32 || visited.Count >= 512)
            {
                // Avoid reusing a result when some of its inputs could not be scanned.
                imageSequences = true;
                return;
            }
            using var nodes = graph.Get("nodes").AsGodotArray();
            foreach (var value in nodes)
            {
                if (value.As<Resource>() is not { } node) continue;
                string kind = Text(node, "kind");
                // Frame paths driven through typed references may resolve at subframes or inside a linked group.
                imageSequences |= kind is CompositeImageSequence.Kind or CompositeValueNodes.ResourceValue;
                using var options = Options(node);
                imageSequences |= kind == "Depth Map" && CompositeDepthSequence.Enabled(options);
                if (kind == CompositeLinkedGroup.Kind)
                {
                    string groupPath = Value(options, CompositeLinkedGroup.Path, "").AsString();
                    if (groupPath.Length > 0)
                    {
                        if (!visited.Add(LinkedPath(groupPath))) continue;
                        signature.Add(TrackingFileStamp(groupPath));
                    }
                    if (CompositeLinkedGroup.Definition(options, LoadLinked) is { } group)
                        VisitGraph(group, source, depth + 1);
                    continue;
                }
                if (kind is "Lens Correction" or "Reference Plane Depth" or CompositeWarpNodes.Tracked)
                {
                    AddTrackingVersion(options);
                    continue;
                }
                if (kind == "Patch Repair" && Value(options, "mode", 0).AsInt32() == 2)
                {
                    string model = CompositeSourceAssets.Resolve(Value(options, LocalInpaintPath, "").AsString(), ProjectAssetReference.Root());
                    if (model.Length > 0 && visited.Add(LinkedPath(model))) signature.Add(TrackingFileStamp(model));
                    continue;
                }
                if (IsLearnedFlowConsumer(kind))
                {
                    // Model settings may be animated. Avoid outer-cache reuse
                    // when an external flow model is present.
                    string model = CompositeSourceAssets.Resolve(Value(options, LearnedFlowPath, "").AsString(), ProjectAssetReference.Root());
                    if (model.Length > 0 && visited.Add(LinkedPath(model))) signature.Add(TrackingFileStamp(model));
                    if (model.Length > 0 || node is CompositeGraphNode flowNode && flowNode.parameter_tracks.ContainsKey(LearnedFlowPath))
                        imageSequences = true;
                    continue;
                }
                if (kind is not ("Depth Map" or "Image Source")) continue;
                string path = Value(options, "path", "").AsString();
                if (path.Length == 0 || visited.Count >= 512 || !visited.Add(LinkedPath(path))) continue;
                signature.Add(TrackingFileStamp(path));
            }
        }
        void AddTrackingVersion(Godot.Collections.Dictionary settings)
        {
            string authored = Value(settings, "tracking_path", "").AsString();
            var embedded = Value(settings, "tracking_document");
            if (embedded.VariantType == Variant.Type.Object)
            {
                if (embedded.AsGodotObject() is MotionTrackingDocument track)
                {
                    embeddedLensVersion = true;
                    signature.Add(MotionTrackingWorkspace.Lens(track));
                    signature.Add(track.metric_scale_known);
                    // An embedded solve can change while its resource identity
                    // and intrinsics remain unchanged. Include pose content in
                    // the outer cache key, not just the individual node key.
                    signature.Add(track.footage, StringComparer.Ordinal);
                    signature.Add(track.source_frame_rate);
                    signature.Add(track.camera_samples.Count);
                    foreach (var row in track.camera_samples)
                    {
                        signature.Add(row.GetValueOrDefault("time", 0.0).AsDouble());
                        signature.Add(row.GetValueOrDefault("valid", true).AsBool());
                        signature.Add(row.ContainsKey("pose"));
                        if (row.ContainsKey("pose")) signature.Add(row["pose"].AsTransform3D());
                    }
                    foreach (double cut in track.shot_cuts) signature.Add(cut);
                }
                return;
            }
            if (authored.Length == 0 || visited.Count >= 512) return;
            string path = ResolveTrackingPath(authored);
            if (path.Length > 0 && visited.Add(LinkedPath(path))) signature.Add(TrackingFileStamp(path));
        }
        Visit(document, 0);
        if (extraGraph != null) VisitGraph(extraGraph, document, 0);
        return (visited.Count > 0 || embeddedLensVersion ? signature.ToHashCode() : 0, imageSequences);
    }
}
