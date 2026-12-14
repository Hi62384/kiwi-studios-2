using Godot;
using System;
using System.Collections.Generic;
using Array = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private sealed class GraphDependencies
    {
        internal readonly record struct Wire(string Node, string Output, string Input);
        internal readonly record struct Dependency(long Key, bool Reuse, bool Source);
        private readonly CompositingEvaluator _evaluator;
        private readonly Resource _document;
        private readonly Resource _graph;
        private readonly Dictionary<string, Resource> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SortedDictionary<string, Wire>> _inputs = new(StringComparer.Ordinal);
        private readonly Dictionary<(string, double, int, string, double), Dependency?> _keys = new();
        private long? _sourceSignature;
        private (int Version, bool ImageSequences)? _linkedVersion;
        internal bool Cache { get; }

        internal GraphDependencies(CompositingEvaluator evaluator, Resource document, Resource graph)
        {
            _evaluator = evaluator;
            _document = document;
            _graph = graph;
            Cache = CacheEnabled(document);
            using var nodes = graph.Get("nodes").AsGodotArray();
            foreach (var value in nodes)
                if (value.As<Resource>() is { } node) _nodes.TryAdd(Text(node, "id"), node);
            using var connections = graph.Get("connections").AsGodotArray();
            foreach (var value in connections)
            {
                if (value.As<Resource>() is not { } wire) continue;
                string id = Text(wire, "to_node"), input = Text(wire, "to_port");
                if (!_inputs.TryGetValue(id, out var ports))
                    _inputs.Add(id, ports = new SortedDictionary<string, Wire>(StringComparer.Ordinal));
                ports.TryAdd(input, new Wire(Text(wire, "from_node"), Text(wire, "from_port"), input));
            }
        }

        internal Resource? Node(string id) => _nodes.GetValueOrDefault(id);
        internal Wire? InputWire(string id, string port) =>
            _inputs.TryGetValue(id, out var ports) && ports.TryGetValue(port, out var wire) ? wire : null;

        internal string? Input(string id, string port) => InputWire(id, port)?.Node;

        internal Dependency? KeyAt(string id, double time)
        {
            var observation = _evaluator._cgiExposureObservation;
            var evaluation = (id, time, _evaluator._temporalDepth,
                observation?.Plate ?? "", observation?.SourceTime ?? 0);
            if (_keys.TryGetValue(evaluation, out var existing)) return existing;
            _keys[evaluation] = null;
            if (Node(id) is not { } node) return null;
            string kind = Text(node, "kind");
            bool source = kind is "Image Source" or CompositeImageSequence.Kind or "Layer Source" or "Scene Depth" or "Occlusion Proxy Depth" or "Scene Normals" or
                "Scene Shadows" or "Scene Reflections" or "Scene Specular" or "Scene Emission" or "Scene Volumetrics" or
                "Scene Object IDs" or "Scene Material IDs" or "Scene Motion";
            bool local = CompositeChannelNodes.Contains(kind) || CompositePatternNodes.Contains(kind) || CompositeDepthNodes.Contains(kind) || CompositeMatteNodes.Contains(kind) || CompositeSurfaceNodes.Contains(kind) || CompositeWarpNodes.Contains(kind) || kind is "Over" or "Merge" or "Color Grade" or "Color Match" or "Color LUT" or
                "Alpha Extract" or "Mask" or "Blur" or "Glow" or "Grain" or "Vignette" or
                "Chromatic Aberration" or "Light Wrap" or "Lens Correction" or "Chroma Key" or "Luma Key" or
                "Normal Matte" or "Depth Compare" or "Depth of Field" or "Depth Range Matte" or "Reference Plane Depth" or
                "Deblock" or "Spatial Denoise" or "Sharpen";
            if (!source && !local && kind is not ("Solid Color" or "Depth Map" or "Output")) return null;
            using var settings = NodeSettings(node, time);
            // The selected linked depth resource can change independently.
            // Do not cache an entire sequence or stale downstream branches.
            if (kind == "Depth Map" && CompositeDepthSequence.Enabled(settings)) return null;
            using var key = new Array
            {
                "compositor node", Text(_document, "document_id"), Text(_graph, "id"), id, kind, settings,
                Canvas(_document), Number(_document, "frame_rate"), _document.Get("pixel_aspect_ratio"), time,
                PackPreviewCache(_document), _evaluator._temporalDepth,
                observation?.Plate ?? "", observation?.SourceTime ?? 0
            };
            if (settings.ContainsKey(CompositeCgiShot.Plate))
            {
                key.Add(_sourceSignature ??= _evaluator._documents.SignatureWithGraph(_document, null,
                    includeLayout: false, includeGraphs: false));
                var shotPlate = _evaluator._documents.layer_resource(_document, Value(settings, CompositeCgiShot.Plate, "").AsString());
                if (shotPlate != null && _evaluator.CgiShotCalibration(shotPlate) is { } shotSolve)
                {
                    key.Add(MotionTrackingWorkspace.Lens(shotSolve).GetHashCode());
                    key.Add(GD.Hash(shotSolve.camera_samples));
                    var footage = Text(shotPlate, "source_path");
                    var shotIndex = _evaluator.FootageReader?.ReadyIndex(footage);
                    key.Add(shotIndex != null);
                    if (shotIndex != null) key.Add(shotIndex.At(_evaluator.source_time_for_layer(shotPlate, time)));
                }
            }
            if (kind is "Spatial Denoise" or "Sharpen") key.Add(DraftTemporal(_document));
            bool scenePass = kind == "Occlusion Proxy Depth" || kind.StartsWith("Scene ", StringComparison.Ordinal);
            if (kind is "Layer Source" or "Depth Compare" || scenePass)
                key.Add((int)SceneQuality(_document));
            if (kind is CompositeWarpNodes.Reframe or "Light Wrap" or "Depth of Field" or "Chroma Key")
                key.Add(PreviewRasterScale(_document));
            if (kind == "Depth of Field") key.Add(DraftTemporal(_document));
            if (kind is "Lens Correction" or "Reference Plane Depth" or CompositeWarpNodes.Tracked)
            {
                var calibrationValue = Value(settings, "tracking_document");
                if (calibrationValue.VariantType == Variant.Type.Object &&
                    calibrationValue.AsGodotObject() is MotionTrackingDocument calibration)
                {
                    key.Add(MotionTrackingWorkspace.Lens(calibration).GetHashCode());
                    key.Add(calibration.metric_scale_known);
                    if (kind == "Reference Plane Depth")
                    {
                        key.Add(calibration.calibration_plane);
                        key.Add(calibration.calibration_size);
                        key.Add(GD.Hash(calibration.camera_samples));
                    }
                }
                string trackPath = Value(settings, "tracking_path", "").AsString();
                if (kind is (CompositeWarpNodes.Tracked or "Lens Correction" or "Reference Plane Depth") &&
                    _evaluator._documents.layer_resource(_document, Value(settings, "layer_id", "").AsString()) is { } timingLayer)
                {
                    using var options = Options(timingLayer);
                    if (trackPath.Length == 0) trackPath = Value(options, "tracking_path", "").AsString();
                    key.Add(options);
                    var embedded = Value(options, "tracking_document");
                    if (embedded.VariantType == Variant.Type.Object && embedded.AsGodotObject() is MotionTrackingDocument camera)
                    {
                        var lens = MotionTrackingWorkspace.Lens(camera);
                        key.Add(lens.GetHashCode());
                        if (kind == "Reference Plane Depth")
                        {
                            key.Add(camera.metric_scale_known);
                            key.Add(camera.calibration_plane);
                            key.Add(camera.calibration_size);
                            key.Add(GD.Hash(camera.camera_samples));
                        }
                    }
                    key.Add(Number(timingLayer, "source_time_offset"));
                    key.Add(Number(timingLayer, "start_time"));
                    key.Add(Number(timingLayer, "playback_speed"));
                    if (kind == "Reference Plane Depth")
                    {
                        string footage = Text(timingLayer, "source_path");
                        key.Add(footage);
                        var footageStamp = TrackingFileStamp(footage);
                        key.Add(footageStamp.Modified);
                        key.Add(footageStamp.Length);
                        double footageTime = _evaluator.source_time_for_layer(timingLayer, time);
                        if (double.IsFinite(footageTime) && footage.Length > 0 &&
                            _evaluator.FootageReader?.ReadyIndex(footage) is { } index)
                            footageTime = index.At(footageTime);
                        key.Add(footageTime);
                    }
                }
                string resolvedPath = ResolveTrackingPath(trackPath);
                key.Add(resolvedPath);
                var stamp = TrackingFileStamp(resolvedPath);
                key.Add(stamp.Modified);
                key.Add(stamp.Length);
            }
            if (kind == "Depth Map")
            {
                if (Value(settings, "texture").AsGodotObject() is Texture2D texture)
                    key.Add(CompositingDocument.TextureSignature(texture));
                string timingId = Value(settings, "layer_id", "").AsString();
                if (timingId.Length > 0)
                {
                    // A still depth observation may not be reused for a different
                    // trim, speed, relink, or indexed presentation timestamp.
                    key.Add(_sourceSignature ??= _evaluator._documents.SignatureWithGraph(_document, null,
                        includeLayout: false, includeGraphs: false));
                    if (_evaluator._documents.layer_resource(_document, timingId) is { } depthPlate)
                    {
                        string path = Text(depthPlate, "source_path");
                        var footageStamp = TrackingFileStamp(path);
                        key.Add(footageStamp.Modified);
                        key.Add(footageStamp.Length);
                        if (_evaluator.CgiShotCalibration(depthPlate) is { } depthSolve)
                        {
                            key.Add(MotionTrackingWorkspace.Lens(depthSolve).GetHashCode());
                            if (observation?.Plate == timingId)
                                key.Add(GD.Hash(depthSolve.camera_samples));
                        }
                        using var depthOptions = Options(depthPlate);
                        string solvePath = ResolveTrackingPath(Value(depthOptions, "tracking_path", "").AsString());
                        if (solvePath.Length > 0)
                        {
                            var solveStamp = TrackingFileStamp(solvePath);
                            key.Add(solveStamp.Modified);
                            key.Add(solveStamp.Length);
                        }
                        var index = _evaluator.FootageReader?.ReadyIndex(path);
                        key.Add(index != null);
                        if (index != null) key.Add(index.At(_evaluator.source_time_for_layer(depthPlate, time)));
                    }
                }
                string depthPath = ResolveDepthPath(Value(settings, "path", "").AsString());
                key.Add(depthPath);
                var stamp = TrackingFileStamp(depthPath);
                key.Add(stamp.Modified);
                key.Add(stamp.Length);
            }
            if (source)
            {
                string path = Value(settings, "path", "").AsString();
                if (scenePass &&
                    _evaluator._documents.layer_resource(_document, Value(settings, "layer_id", "").AsString()) is { } sceneLayer)
                    path = Text(sceneLayer, "source_path");
                var stamp = TrackingFileStamp(path);
                key.Add(stamp.Modified);
                key.Add(stamp.Length);
                if (scenePass && _evaluator.SceneRenderer is { } renderer)
                    key.Add(renderer.SourceVersion(path, stamp));
                key.Add(_sourceSignature ??= _evaluator._documents.SignatureWithGraph(_document, null,
                    includeLayout: false, includeGraphs: false));
                if (kind == "Layer Source")
                {
                    var layer = _evaluator._documents.layer_resource(_document, Value(settings, "layer_id", "").AsString());
                    if (layer?.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Group) return null;
                    _linkedVersion ??= _evaluator.LinkedVersion(_document);
                    var linked = _linkedVersion.Value;
                    if (linked.ImageSequences) return null;
                    key.Add(linked.Version);
                }
                if (kind == CompositeImageSequence.Kind && SequenceFrame(settings, time, out string frame))
                {
                    var frameStamp = TrackingFileStamp(frame);
                    key.Add(frameStamp.Modified);
                    key.Add(frameStamp.Length);
                    var bake = CompositeImageSequence.BakeSource.Capture(Value(settings, "bake_origin", "").AsString());
                    key.Add(bake.Modified);
                    key.Add(bake.Length);
                    key.Add(_evaluator.CheckBakeDependencies(settings).Version);
                }
            }
            if (_inputs.TryGetValue(id, out var inputs))
            {
                foreach (var wire in inputs.Values)
                {
                    if (KeyAt(wire.Node, time) is not { } dependency) return null;
                    key.Add(wire.Input);
                    key.Add(wire.Output);
                    key.Add(dependency.Key);
                }
            }
            return _keys[evaluation] = new Dependency(GD.Hash(key), Reuse: source || local, Source: source);
        }
    }

    private static Settings NodeSettings(Resource node, double time) =>
        node is CompositeGraphNode keyedNode && keyedNode.parameter_tracks.Count > 0
            ? keyedNode.SampledSettings(time) : Options(node);
}
