using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Guide = CompositeShotInspection.Guide;
using Mode = CompositeShotInspection.Mode;
using Overlay = CompositeShotInspection.Overlay;
using Pass = CompositeSceneRenderHost.Pass;

public partial class CompositingEvaluator
{
    internal CompositeBuffer? InspectShot(Resource document, string layerId, string nodeId, double time, Mode mode,
        out Overlay? overlay)
    {
        last_error = "";
        nodes_evaluated = 0;
        overlay = null;
        if (mode is Mode.RealDepth or Mode.Occlusion or Mode.ColorMatch or Mode.RepairChanges or Mode.RepairFlicker or
            Mode.RepairBeforeAfter or Mode.RepairMotion or Mode.RepairMask or Mode.RepairUncertainty or Mode.OutputAlpha)
            return InspectShotGraph(document, nodeId, time, mode, out overlay);
        if (SceneRenderer is not { } renderer) return Fail("The shot inspector needs a scene render host.");
        bool footageOnly = mode == Mode.Footage;
        bool videoSource = footageOnly || mode is Mode.Tracking or Mode.Stabilization or Mode.ProcessedTracking;
        var layer = InspectionLayer(document, layerId, time, videoSource);
        if (layer == null) return Fail(videoSource ? "Select a video layer to inspect its source." :
            "Select a live CGI or VFX scene layer to inspect its render passes.");
        using var sampled = _animated_layer(document, layer, time);
        string path = Text(sampled, "source_path");
        string name = Text(sampled, "name");
        double end = Number(sampled, "end_time");
        if (time < Number(sampled, "start_time") || end >= 0 && time >= end)
            return Fail($"“{name}” is outside the playhead.");
        double at = source_time_for_layer(sampled, time);
        var size = Canvas(document);
        if (videoSource)
        {
            using var settings = Options(sampled);
            var profile = CompositeInputColor.Read(Value(settings, CompositeInputColor.Property, 0));
            var footage = renderer.Footage.Frame(path, at, size.X * size.Y, ReadFieldMode(settings), profile);
            if (footage.Image == null) return Fail(WithShot(footage.Error, name, path));
            var source = Buffer(_pixels.normalize(footage.Image, footage.Image.GetFormat() != Image.Format.Rgbah, false),
                time, "inspection:" + path, document);
            if (profile == CompositeInputColor.Profile.RawData) source.color_space = "data";
            source.FootagePath = path;
            source.FootageTime = footage.Time;
            source.coordinate_domain = "source";
            using var metadata = ActorVideo.info(path);
            source.pixel_aspect_ratio = CompositeFootageGeometry.Read(metadata).PixelAspect;
            if (mode is Mode.Stabilization or Mode.ProcessedTracking)
            {
                using var owned = source;
                using var input = source.image!;
                return InspectStabilized(document, Text(layer, "id"), sampled, settings, source, footage.Time, time, mode, out overlay);
            }
            if (!footageOnly) overlay = TrackOverlay(sampled, settings, footage.Time);
            return source;
        }
        var pass = CompositeShotInspection.RenderPass(mode) ?? Pass.Beauty;
        double interval = pass == Pass.Motion ? Number(sampled, "playback_speed") / Number(document, "frame_rate") : 0;
        var reflection = pass == Pass.Reflection
            ? new CompositeSceneRenderHost.ReflectionOptions("", .1f, .25f) : default;
        var frame = renderer.Frame(path, at, size, pass, interval, reflection, SceneQuality(document));
        if (frame.Frame == null) return Fail(WithShot(frame.Error, name, path));
        overlay = frame.Overlay ?? new Overlay($"{name} · {path.GetFile()} · source {at:F3} s", []);
        var image = pass is Pass.Setup or Pass.Beauty
            ? _pixels.normalize(frame.Frame, true, false) : (Image)frame.Frame.Duplicate();
        var result = Buffer(image, time, "inspection:" + path, document);
        result.channel_layout = pass switch
        {
            Pass.Depth or Pass.OccluderDepth => "depth", Pass.Shadow => "mask_coverage", Pass.Normals => "normal_roughness", Pass.Motion => "motion_xy",
            Pass.ObjectIds => CompositeObjectIds.Layout, Pass.MaterialIds => CompositeMaterialIds.Layout, _ => "RGBA"
        };
        if (pass is Pass.Depth or Pass.OccluderDepth or Pass.Normals or Pass.Motion or Pass.ObjectIds or Pass.MaterialIds)
            result.color_space = "data";
        if (pass is Pass.Depth or Pass.OccluderDepth)
        {
            result.depth_units = "meters";
            result.depth_convention = "view_z";
        }
        if (pass == Pass.Motion) SetSceneMotionMetadata(result, Number(document, "frame_rate"), interval);
        result.Identities = frame.Identities;
        return result;
    }

    private CompositeBuffer? InspectStabilized(Resource document, string layerId, Resource layer,
        Godot.Collections.Dictionary settings, CompositeBuffer source, double sourceTime, double time, Mode mode,
        out Overlay? overlay)
    {
        overlay = null;
        if (Value(settings, "tracking_mode", 0).AsInt32() != 2)
            return Fail("Enable stabilization on the selected video to inspect its corrected framing.");
        if (RotoVideoMapping(document, layerId, time, out var error, out _) is not { } mapping) return Fail(error);
        if (mapping.FrameToLayer == null || mapping.LayerToFrame == null)
            return Fail("No reliable stabilization transform is available at this frame.");
        if (mode == Mode.ProcessedTracking)
        {
            var tracks = TrackOverlay(layer, settings, sourceTime);
            var projected = tracks.Guides.Select(guide =>
                new Guide(mapping.ToFrame(guide.From), mapping.ToFrame(guide.To), guide.Color)).ToArray();
            overlay = new Overlay("Stabilized view · source track positions mapped through the correction\n" + tracks.Summary, projected);
            return Buffer(ApplyRotoFraming(source.image!, Canvas(document), mapping), time, "stabilized tracks", document);
        }
        var original = CompositeWarpNodes.UnitCorners;
        var corrected = original.Select(mapping.ToLayer).ToArray();
        if (!CompositeWarpNodes.ValidCornerLayout(corrected))
            return Fail("The corrected frame bounds are invalid at this time.");
        var guides = new List<Guide>(8);
        Add(original, new Color("79bfff"));
        Add(corrected, new Color("ffce75"));
        double area = 0;
        foreach (var section in Geometry2D.IntersectPolygons(original, corrected))
        {
            double twiceArea = 0;
            for (int i = 0; i < section.Length; i++) twiceArea += section[i].Cross(section[(i + 1) % section.Length]);
            area += Math.Abs(twiceArea) / 2;
        }
        var model = CompositeStabilizationModel.Read(settings);
        overlay = new Overlay($"{CompositeStabilizationModel.Labels[model.Kind]} · Keeps {Math.Clamp(area, 0, 1):P0} of the source area\n" +
            "Blue shows the source frame. Amber shows the corrected frame in source coordinates.", guides.ToArray());
        return source.duplicate_buffer();

        void Add(Vector2[] outline, Color color)
        {
            for (int i = 0; i < outline.Length; i++) guides.Add(new Guide(outline[i], outline[(i + 1) % outline.Length], color));
        }
    }

    private static string WithShot(string error, string name, string path) =>
        CompositeSceneRenderHost.Pending(error) ? error : $"{error} Layer “{name}”, source “{path.GetFile()}”.";

    private Resource? InspectionLayer(Resource document, string selected, double time, bool tracking)
    {
        bool Compatible(Resource layer)
        {
            int kind = layer.Get("kind").AsInt32();
            if (tracking) return kind == (int)CompositeLayer.Kind.Video;
            if (kind != (int)CompositeLayer.Kind.Cgi && kind != (int)CompositeLayer.Kind.Vfx) return false;
            using var settings = Options(layer);
            return Value(settings, "live_scene", false).AsBool();
        }
        if (_documents.layer_resource(document, selected) is { } layer && Compatible(layer)) return layer;
        using var layers = document.Get("layers").AsGodotArray();
        Resource? only = null;
        foreach (var value in layers)
        {
            if (value.As<Resource>() is not { } candidate || !Compatible(candidate) ||
                time < Number(candidate, "start_time")) continue;
            double end = Number(candidate, "end_time");
            if (end >= 0 && time >= end) continue;
            if (only != null) return null;
            only = candidate;
        }
        return only;
    }

    private Overlay TrackOverlay(Resource layer, Godot.Collections.Dictionary settings, double time)
    {
        var tracking = ResolveTracking(settings);
        string name = Text(layer, "name");
        if (tracking == null) return new Overlay(TrackingDependencyError(settings, $"“{name}” has no linked tracking project."), []);
        if (!CompositeFootageRelink.SameSource(tracking.footage, Text(layer, "source_path")))
            return new Overlay($"“{tracking.title}” tracks different footage. Relink the tracking project on “{name}”.", []);
        var guides = new List<Guide>();
        var observations = new Dictionary<string, Vector2>(StringComparer.Ordinal);
        double rate = TrackingFrameRate(tracking);
        double tolerance = .75 / rate;
        var camera = MotionTrackingWorkspace.CameraAt(tracking, time, 1.1 / rate, out double residual);
        var lens = MotionTrackingWorkspace.Lens(tracking);
        var mint = new Color("80edcd");
        var amber = new Color("ffd273");
        var blue = new Color("86c7ff");
        if (FootageCameraCalibration.Valid(lens))
        {
            var center = lens.Principal;
            guides.Add(new Guide(center - new Vector2(.012f, 0), center + new Vector2(.012f, 0), mint));
            guides.Add(new Guide(center - new Vector2(0, .012f), center + new Vector2(0, .012f), mint));
        }
        int inspected = 0;
        foreach (var track in tracking.tracks)
        {
            if (++inspected > 96) break;
            var times = track.GetValueOrDefault("times", Array.Empty<double>()).AsFloat64Array();
            if (times.Length == 0) continue;
            int index = Array.BinarySearch(times, time);
            if (index < 0)
            {
                index = Math.Min(~index, times.Length - 1);
                if (index > 0 && Math.Abs(times[index - 1] - time) < Math.Abs(times[index] - time)) index--;
            }
            if (Math.Abs(times[index] - time) > tolerance ||
                !FootageShotCuts.SameShot(tracking.shot_cuts, times[index], time)) continue;
            var points = track.GetValueOrDefault("points", Array.Empty<Vector2>()).AsVector2Array();
            var flags = track.GetValueOrDefault("flags", Array.Empty<int>()).AsInt32Array();
            int flag = index < flags.Length ? flags[index] : 0;
            if (index >= points.Length || (flag & 2) != 0 || !points[index].IsFinite()) continue;
            var point = points[index];
            observations[track.GetValueOrDefault("id", "").AsString()] = point;
            guides.Add(new Guide(point, point, (flag & 1) != 0 ? amber : mint));
        }
        if (camera is { } pose && pose.IsFinite() && FootageCameraCalibration.Valid(lens))
        {
            foreach (var point in tracking.reconstructed_points)
            {
                if (guides.Count >= 256) break;
                var position = point.GetValueOrDefault("position", Vector3.Zero).AsVector3();
                var projected = FootageCameraCalibration.Project(lens, pose, position);
                if (!projected.IsFinite()) continue;
                guides.Add(new Guide(projected, projected, blue));
                if (observations.TryGetValue(point.GetValueOrDefault("track_id", "").AsString(), out var observed))
                    guides.Add(new Guide(observed, projected, amber));
            }
        }
        if (MotionTrackingWorkspace.PlaneAt(tracking, time, 1.1 / rate) is { Length: 4 } plane)
            for (int index = 0; index < plane.Length; index++)
                guides.Add(new Guide(plane[index], plane[(index + 1) % plane.Length], blue));
        string information = $"{tracking.title} · source {time:F3} s · {observations.Count} visible tracks";
        if (camera == null) information += " · No camera solve at this frame";
        else if (!FootageCameraCalibration.Valid(lens)) information += " · Invalid camera lens calibration";
        else
        {
            if (double.IsFinite(residual))
                information += $" · reprojection error {residual:P2}" + (residual >= .02 ? " · Review alignment" : "");
            information += $"\nVertical FOV {lens.VerticalFov:F1}° · center {lens.Principal.X:F3}, {lens.Principal.Y:F3}";
        }
        if (!CompositeFootageRelink.CutsMatch(layer, settings))
            information += "\nSaved shot cuts belong to different footage. Temporal effects omit those cuts.";
        return new Overlay(information + "\nMint: tracks and lens center · amber: anchors and error · blue: projected landmarks and plane", guides.ToArray());
    }

    private CompositeBuffer? InspectShotGraph(Resource document, string nodeId, double time, Mode mode, out Overlay? overlay)
    {
        overlay = null;
        using var graphEdits = new CompositeWorkspaceGraphEdits();
        var graph = graphEdits.find_graph(document, Text(document, "active_graph_id"));
        if (graph == null || _graphs.node_resource(graph, nodeId) is not { } node)
            return Fail("Select the graph node to inspect.");
        string kind = Text(node, "kind");
        if (mode is Mode.RepairMask or Mode.RepairUncertainty or Mode.OutputAlpha)
        {
            if (mode == Mode.RepairMask && kind is not ("Patch Repair" or "Clean Plate"))
                return Fail("Select Patch Repair or Clean Plate to inspect its removal matte.");
            if (mode == Mode.RepairUncertainty && kind != "Frame Repair")
                return Fail("Select Frame Repair to inspect interpolation uncertainty.");
            using var component = mode switch
            {
                Mode.RepairMask => GraphInput("mask"),
                Mode.RepairUncertainty => EvaluateOwnedGraphBranch(document, graph, new GraphDependencies(this, document, graph),
                    nodeId, time, false, output: "uncertainty"),
                _ => evaluate_node_output(document, graph, nodeId, time)
            };
            if (component?.image is not { } channel)
                return last_error.Length > 0 ? null : Fail("Connect the required input to preview this channel.");
            using (channel)
            {
                var original = channel.GetSize();
                var raster = CompositeFootageGeometry.Fit(original, 1_048_576);
                using var resized = raster == original ? null : (Image)channel.Duplicate();
                resized?.Resize(raster.X, raster.Y, Image.Interpolation.Bilinear);
                byte[] channelBytes = new byte[checked(raster.X * raster.Y)];
                if (mode == Mode.OutputAlpha)
                {
                    var rgba = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(resized ?? channel));
                    for (int i = 0; i < channelBytes.Length; i++) channelBytes[i] = (byte)Mathf.RoundToInt(255 * Coverage(rgba[i].W));
                }
                else
                {
                    var coverage = ReadTemporalCoverage(resized ?? channel, component.alpha_association == "premultiplied");
                    for (int i = 0; i < channelBytes.Length; i++) channelBytes[i] = (byte)Mathf.RoundToInt(255 * coverage[i]);
                }
                var map = Buffer(Image.CreateFromData(raster.X, raster.Y, false, Image.Format.L8, channelBytes),
                    time, "inspection:" + nodeId, document);
                map.color_space = "data";
                map.coordinate_domain = component.coordinate_domain;
                map.pixel_aspect_ratio = component.pixel_aspect_ratio;
                overlay = new Overlay(mode switch
                {
                    Mode.RepairMask => "White marks the authored removal area. Black leaves the original intact.",
                    Mode.RepairUncertainty => "White marks areas with missing or conflicting reference pixels.",
                    _ => "White is opaque. Black is transparent."
                }, []);
                return map;
            }
        }
        if (mode is Mode.RepairChanges or Mode.RepairFlicker or Mode.RepairBeforeAfter or Mode.RepairMotion)
        {
            if (kind is not ("Patch Repair" or "Clean Plate" or "Frame Repair" or "Deblock" or "Stuck Pixels" or
                "Spatial Denoise" or "Temporal Denoise" or "Deflicker" or "Sharpen"))
                return Fail("Select a repair node to inspect its changes.");
            if (mode != Mode.RepairBeforeAfter)
                return InspectRepairChange(document, graph, nodeId, time, mode, out overlay);
        }
        if (mode == Mode.RealDepth)
        {
            if (kind == "Depth Compare")
            {
                var depth = GraphInput("depth");
                if (depth == null && last_error.Length == 0) return Fail("Connect the photographed depth to Depth Compare.");
                return depth;
            }
            if (kind is "Depth Map" or "Reference Plane Depth" or "Depth Merge" or "Depth Remap")
                return evaluate_node_output(document, graph, nodeId, time);
            return Fail("Select Depth Compare or a real-depth source node.");
        }
        if (mode == Mode.Occlusion && kind != "Depth Compare")
            return Fail("Select a Depth Compare node to preview its occlusion mask.");
        if (mode == Mode.ColorMatch && kind is not ("Color Match" or "Color Grade" or "Color LUT"))
            return Fail("Select Color Match, Color Grade, or Color LUT to compare before and after.");
        using var before = GraphInput("image");
        if (before == null) return last_error.Length == 0 ? Fail("Connect the image to inspect.") : null;
        using var after = evaluate_node_output(document, graph, nodeId, time);
        if (after == null) return null;
        if (before.image is not { } input || after.image is not { } output || input.GetSize() != output.GetSize())
            return Fail("The before and after images must have the same size.");

        var size = input.GetSize();
        var a = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(input));
        byte[] bytes = TemporalPixels(output);
        var b = MemoryMarshal.Cast<byte, Vector4>(bytes);
        bool occlusion = mode == Mode.Occlusion;
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            int index = y * size.X + x;
            if (occlusion)
            {
                float hidden = a[index].W > 1e-6f ? 1 - Coverage(b[index].W / a[index].W) : 0;
                b[index] = new Vector4(hidden, hidden, hidden, hidden);
            }
            else
            {
                bool left = x < size.X / 2;
                var source = left ? before : after;
                b[index] = StraightLinear(left ? a[index] : b[index], source.color_space == "srgb",
                    source.alpha_association == "premultiplied");
            }
        }
        var result = Buffer(Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbaf, bytes),
            time, "inspection:" + nodeId, document);
        result.coordinate_domain = before.coordinate_domain;
        result.pixel_aspect_ratio = before.pixel_aspect_ratio;
        if (occlusion) result.channel_layout = "mask_coverage";
        overlay = occlusion ? new Overlay("White shows coverage removed by depth or the occlusion mask.", []) :
            new Overlay("Left: source · right: processed", [new Guide(new Vector2(.5f, 0), new Vector2(.5f, 1), Colors.White)]);
        return result;

        CompositeBuffer? GraphInput(string key)
        {
            var plan = new GraphDependencies(this, document, graph);
            return plan.InputWire(nodeId, key) is { } input
                ? EvaluateOwnedGraphBranch(document, graph, plan, input.Node, time, false, output: input.Output) : null;
        }
    }
}
