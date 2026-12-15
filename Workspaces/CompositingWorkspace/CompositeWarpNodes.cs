using Godot;
using System;
using System.Runtime.InteropServices;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeWarpNodes
{
    internal const string Reframe = "Reframe", CornerPin = "Corner Pin", UvMap = "UV Map", Mesh = "Mesh Warp", Tracked = "Tracked Warp";
    internal static readonly string[] Names = [Reframe, CornerPin, UvMap, Mesh, Tracked];
    internal static readonly string[] Corners = ["Top left", "Top right", "Bottom right", "Bottom left"];
    internal static readonly Vector2[] UnitCorners = [Vector2.Zero, Vector2.Right, Vector2.One, Vector2.Down];
    internal static bool Contains(string kind) => kind is Reframe or CornerPin or UvMap or Mesh or Tracked;
    internal static bool SupportsMask(string kind) => Contains(kind) || kind is "Lens Correction" or "Rolling Shutter";
    internal static bool LegacyOutput(string kind) => kind is "Lens Correction" or "Rolling Shutter";
    internal static bool Auxiliary(string kind, string port) =>
        kind == Tracked && (port is "pass" or "depth") || kind == "Lens Correction" && port == "depth";
    internal static string[] Inputs(string kind) => kind switch
    {
        UvMap => ["image", "uv_map", "mask"],
        Tracked => ["image", "mask", "pass", "depth"],
        "Lens Correction" => ["image", "mask", "depth", "plate"],
        _ => ["image", "mask"]
    };
    internal static string[] Outputs(string kind) => kind switch
    {
        Tracked => ["image", "mask", "pass", "depth"],
        "Lens Correction" => ["image", "mask", "depth"],
        _ => ["image", "mask"]
    };
    internal static string[] Required(string kind) => kind == UvMap ? ["image", "uv_map"] : ["image"];

    internal static bool ValidCornerLayout(Vector2[] corners)
    {
        float winding = (corners[1] - corners[0]).Cross(corners[2] - corners[1]);
        if (!float.IsFinite(winding) || Math.Abs(winding) < 1e-7f) return false;
        for (int i = 0; i < 4; i++)
        {
            Vector2 a = corners[i], b = corners[(i + 1) % 4], c = corners[(i + 2) % 4];
            float turn = (b - a).Cross(c - b);
            if (!float.IsFinite(turn) || Math.Abs(turn) < 1e-7f || Math.Sign(turn) != Math.Sign(winding)) return false;
        }
        return true;
    }
}

public partial class CompositingEvaluator
{
    private static float PreviewRasterScale(Resource document)
    {
        using var processing = document.Get("processing_settings").AsGodotDictionary();
        float scale = Value(processing, "preview_raster_scale", 1f).AsSingle();
        return float.IsFinite(scale) && scale > 0 && scale <= 1 ? scale : 1;
    }

    private CompositeBuffer? EvaluateWarp(Resource document, string kind, Settings settings, Func<string, CompositeBuffer?> input,
        string outputPort)
    {
        var source = input("image");
        if (source?.image is not { } frame || frame.IsEmpty()) return null;
        bool maskOutput = outputPort == "mask";
        bool depthOutput = outputPort == "depth" && kind == CompositeWarpNodes.Tracked;
        bool alternate = maskOutput || depthOutput || outputPort == "pass" && kind == CompositeWarpNodes.Tracked;
        var sampled = alternate ? input(outputPort) : source;
        if (sampled?.image is not { } raster || raster.IsEmpty())
            return last_error.Length == 0 ? Fail($"Connect the warp's {outputPort} input.") : null;

        var sourceSize = frame.GetSize();
        var size = Canvas(document);
        float pixelAspect = (float)Number(document, "pixel_aspect_ratio");
        if (!float.IsFinite(pixelAspect) || pixelAspect <= 0) pixelAspect = 1;
        var outputExtent = (Vector2)size;
        Func<Vector2, Vector2>? mapping = null;
        Image? mapImage = null;
        bool missingStabilization = false;
        if (kind == CompositeWarpNodes.CornerPin)
        {
            var corners = new Vector2[4];
            var pairs = new FootagePlanarSolver.PointPair[4];
            for (int i = 0; i < corners.Length; i++)
            {
                var initial = CompositeWarpNodes.UnitCorners[i];
                var corner = new Vector2(Value(settings, $"corner_{i}_x", initial.X).AsSingle(),
                    Value(settings, $"corner_{i}_y", initial.Y).AsSingle());
                if (!corner.IsFinite()) return Fail("Corner Pin needs finite corner positions.");
                corners[i] = corner;
                pairs[i] = new FootagePlanarSolver.PointPair(corner, initial);
            }
            if (!CompositeWarpNodes.ValidCornerLayout(corners))
                return Fail("Corner Pin needs four corners forming a convex quadrilateral.");
            if (FootagePlanarSolver.Solve(pairs) is not { } solved)
                return Fail("Corner Pin cannot map these corners.");
            mapping = center => FootagePlanarSolver.Map(solved.Matrix, center / outputExtent) * (Vector2)sourceSize;
        }
        else if (kind == CompositeWarpNodes.Tracked)
        {
            var timingLayer = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
            using var layerSettings = timingLayer == null ? null : Options(timingLayer);
            bool explicitTrack = Value(settings, "tracking_path", "").AsString().Length > 0 ||
                Value(settings, "tracking_document").VariantType == Variant.Type.Object;
            var binding = explicitTrack ? settings : layerSettings ?? settings;
            var track = ResolveTracking(binding);
            if (track == null) return Fail(TrackingDependencyError(binding, "Tracked Warp needs a tracking project."));
            bool stabilize = Value(settings, "stabilize", false).AsBool();
            var model = CompositeStabilizationModel.Read(settings);
            if (stabilize && model.Kind == CompositeStabilizationModel.CameraPath)
            {
                if (track.camera_samples.Count == 0 || MotionTrackingWorkspace.Lens(track).HasDistortion)
                    return Fail("3D camera stabilization needs a solved camera path and an undistorted lens.");
            }
            else if (track.planar_samples.Count == 0)
                return Fail("Tracked Warp needs a tracking project with planar samples.");
            if (!explicitTrack && timingLayer != null && timingLayer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video &&
                !CompositeFootageRelink.SameSource(track.footage, Text(timingLayer, "source_path")))
                return Fail("The inherited tracking belongs to different footage. Relink the tracking project.");
            double time = source.frame_time;
            if (double.IsFinite(source.FootageTime) && source.FootagePath.Length > 0 &&
                string.Equals(LinkedPath(source.FootagePath), LinkedPath(track.footage),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                time = source.FootageTime;
            else if (timingLayer != null)
                time = source_time_for_layer(timingLayer, time);
            double at = time + Value(settings, "source_offset", 0d).AsDouble();
            if (!double.IsFinite(at) || at < 0) return MissingWarpFrame();
            double fps = TrackingFrameRate(track);
            double zoom = Value(settings, "zoom", 1d).AsDouble();
            double window = Value(settings, "smoothing", 0d).AsDouble();
            window = double.IsFinite(window) ? Math.Clamp(window, 0, 4) : 0;
            double strength = Value(settings, "strength", 1d).AsDouble();
            double maximum = Value(settings, "stabilize_crop_max_zoom", 0d).AsDouble();
            bool autoCrop = stabilize && Value(settings, "auto_crop", false).AsBool();
            var shot = timingLayer != null && timingLayer.Get("kind").AsInt32() == (int)CompositeLayer.Kind.Video &&
                CompositeFootageRelink.SameSource(track.footage, Text(timingLayer, "source_path"))
                ? SourceShotBounds(timingLayer, at)
                : (Start: double.NegativeInfinity, End: double.PositiveInfinity);
            var projection = autoCrop && Value(settings, "stabilize_shot_crop", false).AsBool()
                ? ShotProjection(track, at, fps, window, zoom, maximum, shot.Start, shot.End, strength, model)
                : StabilizedProjection(track, at, fps, stabilize ? 2 : 1, window, zoom, autoCrop,
                    cropMaxZoom: maximum, shotStart: shot.Start, shotEnd: shot.End, strength: strength, model: model);
            if (projection == null && !stabilize) return MissingWarpFrame();
            missingStabilization = projection == null;
            mapping = projection == null
                ? center => center / outputExtent * (Vector2)sourceSize
                : center => FootagePlanarSolver.Map(projection, center / outputExtent) * (Vector2)sourceSize;
        }
        else if (kind == CompositeWarpNodes.Mesh)
        {
            var points = new Vector2[9];
            for (int i = 0; i < points.Length; i++)
            {
                var initial = CompositeMeshWarp.Source(i);
                points[i] = new Vector2(Value(settings, $"vertex_{i}_x", initial.X).AsSingle(),
                    Value(settings, $"vertex_{i}_y", initial.Y).AsSingle());
            }
            if (CompositeMeshWarp.Create(points) is not { } mesh)
                return Fail("Mesh Warp needs a grid with no folded or intersecting cells.");
            mapping = center => mesh.Map(center / outputExtent) * (Vector2)sourceSize;
        }
        else if (kind == CompositeWarpNodes.Reframe)
        {
            float sourceAspect = float.IsFinite(source.pixel_aspect_ratio) && source.pixel_aspect_ratio > 0
                ? source.pixel_aspect_ratio : 1;
            var platePixel = new Vector2(pixelAspect, 1);
            var sourcePixel = new Vector2(sourceAspect, 1);
            var fit = outputExtent * platePixel / ((Vector2)sourceSize * sourcePixel);
            var scale = Value(settings, "fit", 0).AsInt32() switch
            {
                1 => Vector2.One * Math.Max(fit.X, fit.Y),
                2 => fit,
                3 => Vector2.One,
                _ => Vector2.One * Math.Min(fit.X, fit.Y)
            };
            float zoom = Value(settings, "zoom", 1f).AsSingle();
            var offset = new Vector2(Value(settings, "offset_x", 0f).AsSingle(), Value(settings, "offset_y", 0f).AsSingle());
            if (input("offset") is { ValueType: "vector2" } displacement) offset = displacement.Value.AsVector2();
            float rotate = -Mathf.DegToRad(Value(settings, "rotation", 0f).AsSingle());
            if (!float.IsFinite(zoom) || zoom <= 0 || !offset.IsFinite() || !float.IsFinite(rotate))
                return Fail("Reframe needs positive zoom and finite transform values.");
            var centerOut = outputExtent * .5f + offset * PreviewRasterScale(document);
            var centerIn = (Vector2)sourceSize * .5f;
            var outputToInput = sourcePixel * scale * zoom;
            var inverse = Transform2D.Identity;
            if (input("transform") is { ValueType: "transform" } transformSignal)
            {
                var transform = transformSignal.Value.AsTransform2D();
                transform.Origin *= PreviewRasterScale(document) * platePixel;
                if (!transform.X.IsFinite() || !transform.Y.IsFinite() || !transform.Origin.IsFinite() ||
                    MathF.Abs(transform.Determinant()) < 1e-6f) return Fail("Reframe needs an invertible transform.");
                inverse = transform.AffineInverse();
            }
            if (last_error.Length > 0) return null;
            mapping = center => (inverse * ((center - centerOut) * platePixel)).Rotated(rotate) / outputToInput + centerIn;
        }
        else
        {
            var map = input("uv_map");
            if (map?.image is not { } image || image.IsEmpty()) return null;
            if (map.color_space == "srgb" || map.alpha_association != "straight")
                return Fail("UV Map needs linear, straight RGB coordinate data.");
            mapImage = image;
        }

        var rasterSize = raster.GetSize();
        var rasterScale = (Vector2)rasterSize / (Vector2)sourceSize;
        if (depthOutput)
        {
            if (sampled.channel_layout != "depth" || mapping == null)
                return Fail("Tracked Warp needs a typed depth image for its Depth input.");
            var depths = ValidDepthSpan(sampled);
            var depthBytes = new byte[checked(size.X * size.Y * sizeof(float))];
            var resampled = MemoryMarshal.Cast<byte, float>(depthBytes);
            for (int y = 0; y < size.Y; y++)
            for (int x = 0; x < size.X; x++)
            {
                var point = mapping(new Vector2(x + .5f, y + .5f)) * rasterScale;
                if (!point.IsFinite() || point.X < 0 || point.Y < 0 || point.X >= rasterSize.X || point.Y >= rasterSize.Y)
                    continue;
                // Nearest preserves layer discontinuities and keeps unknown depth out of synthesized borders.
                float depth = depths[(int)point.Y * rasterSize.X + (int)point.X];
                if (KnownDepth(depth)) resampled[y * size.X + x] = depth;
            }
            var aligned = DepthResult(sampled, Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, depthBytes),
                kind + ":" + sampled.source_identity);
            aligned.coordinate_domain = "canvas";
            aligned.pixel_aspect_ratio = pixelAspect;
            aligned.depth_convention = sampled.depth_convention;
            return aligned;
        }
        var pixels = MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(raster));
        var mapPixels = mapImage == null ? default : MemoryMarshal.Cast<byte, Vector4>(TemporalPixels(mapImage));
        var mapSize = mapImage?.GetSize() ?? Vector2I.Zero;
        var mapScale = (Vector2)mapSize / outputExtent;
        var bytes = new byte[checked(size.X * size.Y * 16)];
        var output = MemoryMarshal.Cast<byte, Vector4>(bytes);
        bool srgb = sampled.color_space == "srgb", premultiplied = sampled.alpha_association == "premultiplied";
        bool flipV = Value(settings, "flip_v", false).AsBool();
        bool clamp = kind == CompositeWarpNodes.Mesh || Value(settings, "clamp_edges", false).AsBool();
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            var center = new Vector2(x + .5f, y + .5f);
            float coverage = 1;
            Vector2 point;
            if (mapping != null) point = mapping(center);
            else
            {
                var uv = ReadSurfacePixel(mapPixels, mapSize, center * mapScale, clamp: true);
                coverage = Coverage(uv.W);
                point = new Vector2(uv.X, flipV ? 1 - uv.Y : uv.Y) * (Vector2)sourceSize;
            }
            if (!point.IsFinite() || coverage <= 0) continue;
            var color = ReadSurfacePixel(pixels, rasterSize, point * rasterScale, clamp, true, srgb, premultiplied);
            color.W *= coverage;
            output[y * size.X + x] = color;
        }
        var result = ChannelResult(sampled, size, bytes, maskOutput ? "mask_coverage" : "RGBA");
        result.pixel_aspect_ratio = pixelAspect;
        result.coordinate_domain = "canvas";
        result.source_identity = kind + ":" + sampled.source_identity;
        if (missingStabilization) result.InputInterpretation = "Showing source framing. No reliable stabilization pose at this frame.";
        return result;

        CompositeBuffer MissingWarpFrame()
        {
            if (depthOutput)
            {
                var depth = DepthResult(sampled, Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rf),
                    kind + ":missing depth");
                depth.coordinate_domain = "canvas";
                depth.pixel_aspect_ratio = pixelAspect;
                depth.depth_convention = sampled.depth_convention;
                return depth;
            }
            var empty = Transparent(document, source.frame_time);
            if (maskOutput) empty.channel_layout = "mask_coverage";
            return empty;
        }
    }
}
