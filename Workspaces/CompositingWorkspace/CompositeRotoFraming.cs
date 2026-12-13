using Godot;
using System;
using System.Linq;
using Items = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    internal const string RotoFramingProperty = "roto_follow_framing";
    internal const string RawRotoPort = "source_space";
    internal const string RotoTrackingSourceProperty = "roto_tracking_source";
    internal enum RotoTrackSource { ImageFeatures, LinkedPlane, LinkedObject, LinkedPoint }

    internal (double Start, double End) RotoSourceShotBounds(Resource video, double compositionTime)
    {
        double at = source_time_for_layer(video, compositionTime);
        var cadence = FootageReader?.ReadyIndex(Text(video, "source_path"));
        return SourceShotBounds(video, cadence == null ? at : cadence.At(at));
    }

    private static float VideoPixelAspectScale(Resource document, float pixelAspect)
    {
        float canvasAspect = document.Get("pixel_aspect_ratio").AsSingle();
        return float.IsFinite(canvasAspect) && canvasAspect > 0 ? pixelAspect / canvasAspect : pixelAspect;
    }

    internal CompositeRotoMapping? RotoVideoMapping(Resource document, string videoId, double time, out string error, out bool hidden)
    {
        error = "";
        hidden = false;
        var layer = _documents.layer_resource(document, videoId);
        if (layer == null || layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
        {
            error = "Choose a video layer to follow its framing.";
            return null;
        }
        if (Text(layer, "processing_graph_id").Length > 0)
        {
            error = $"“{Text(layer, "name")}” uses a processing graph. Follow framing supports the video layer's own transform and stabilization.";
            return null;
        }
        string path = Text(layer, "source_path");
        using var info = ActorVideo.info(path);
        var geometry = CompositeFootageGeometry.Read(info);
        if (geometry.Size.X <= 0 || geometry.Size.Y <= 0)
        {
            error = $"Could not read the source dimensions of “{Text(layer, "name")}”.";
            return null;
        }
        using var sampled = _animated_layer(document, layer, time);
        var mapping = CompositeRotoMapping.FromLayer(this, document, sampled, time, out hidden, geometry.Size,
            VideoPixelAspectScale(document, geometry.PixelAspect));
        if (!float.IsFinite(mapping.Transform.Determinant()) || Math.Abs(mapping.Transform.Determinant()) < 1e-8f ||
            mapping.FrameToLayer != null && mapping.LayerToFrame == null)
        {
            error = $"“{Text(layer, "name")}” has an invalid framing transform.";
            return null;
        }
        return mapping;
    }

    internal Func<double, double[]?>? RotoTrackingProjection(Resource video, double start, RotoTrackSource source,
        out string error)
    {
        error = "Link a tracking project for this video in its layer settings first.";
        using var settings = Options(video);
        string footage = Text(video, "source_path");
        var tracking = ResolveTracking(settings);
        if (tracking == null || !CompositeFootageRelink.SameSource(tracking.footage, footage)) return null;
        string objectId = Value(settings, "tracking_object_id", "").AsString();
        double tolerance = 1.1 / TrackingFrameRate(tracking);
        var cadence = FootageReader?.ReadyIndex(footage);
        double SourceTime(double time)
        {
            double at = source_time_for_layer(video, time);
            return cadence == null ? at : cadence.At(at);
        }
        var shot = SourceShotBounds(video, SourceTime(start));
        Func<double, double[]?> observe;
        if (source == RotoTrackSource.LinkedPoint)
        {
            error = "Select a point or landmark in the linked tracking project.";
            var active = tracking.tracks.FirstOrDefault(track => track["id"].AsString() == tracking.selected_track);
            if (active == null) return null;
            var samples = MotionTrackingWorkspace.ReadSamples(active);
            observe = time => MotionTrackingWorkspace.PointTranslationAt(samples, time, tolerance, shot.Start, shot.End);
        }
        else if (source == RotoTrackSource.LinkedObject)
            observe = time => MotionTrackingWorkspace.ObjectProjectionAt(tracking, time, tolerance, objectId, requireRecent: true);
        else
            observe = time => MotionTrackingWorkspace.ProjectionAt(tracking, time, tolerance, shot.Start, shot.End);
        error = "";
        return time =>
        {
            double at = SourceTime(time);
            if (at < shot.Start || at >= shot.End) return null;
            var result = observe(at);
            return result is { Length: 9 } && FootagePlanarSolver.Inverse(result) != null ? result : null;
        };
    }

    private CompositeBuffer? RenderFramedRoto(Resource document, Resource layer, Items shapes, string videoId, double time, double sourceTime)
    {
        if (RotoVideoMapping(document, videoId, time, out var error, out bool hidden) is not { } mapping)
            return Fail(error);
        var size = Canvas(document);
        string identity = "roto_aligned:" + Text(layer, "id");
        if (hidden) return Buffer(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8), time, identity, document);
        var raster = CompositeFootageGeometry.Fit((Vector2I)mapping.RasterExtent, checked(size.X * size.Y));
        using var local = CompositeRoto.Render(raster, shapes, sourceTime);
        return Buffer(ApplyRotoFraming(local, size, mapping), time, identity, document);
    }

    private CompositeBuffer? RenderFramedPaintedMatte(Resource document, Resource layer, Settings settings, double time)
    {
        if (!CompositePaintedMatte.TrySourceClock(document, settings, time, out _, out bool active))
            return Fail("This subject matte belongs to missing or different footage.");
        var size = Canvas(document);
        string identity = "roto_aligned:" + Text(layer, "id");
        if (!active) return Buffer(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8), time, identity, document);
        string videoId = Value(settings, CompositeRotoTiming.Property, "").AsString();
        if (RotoVideoMapping(document, videoId, time, out var error, out bool hidden) is not { } mapping)
            return Fail(error);
        if (hidden) return Buffer(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rgba8), time, identity, document);
        var raster = CompositeFootageGeometry.Fit((Vector2I)mapping.RasterExtent, checked(size.X * size.Y));
        using var local = RenderPaintedMatte(document, layer, settings, time, raster);
        using var image = local?.image;
        if (image == null) return null;
        var result = Buffer(ApplyRotoFraming(image, size, mapping), time, identity, document);
        result.channel_layout = "mask_coverage";
        result.InputInterpretation = local!.InputInterpretation;
        return result;
    }

    private Image ApplyRotoFraming(Image local, Vector2I size, CompositeRotoMapping mapping)
    {
        var inverse = mapping.Transform.AffineInverse();
        Vector2 Unframe(Vector2 point) => (inverse * (point * mapping.Extent) / mapping.RasterExtent) + mapping.Pivot;
        return _pixels.Transform(local, size, Vector2.Zero, 0, (Vector2)size / (Vector2)local.GetSize(), Vector2.Zero,
            false, null, point =>
            {
                var unprojected = mapping.FrameToLayer == null ? point : FootagePlanarSolver.Map(mapping.FrameToLayer, point);
                return Unframe(unprojected);
            });
    }

    private CompositeBuffer? RenderSourceRoto(Resource document, Resource layer, double time)
    {
        using var sampled = _animated_layer(document, layer, time);
        using var settings = Options(sampled);
        bool painted = Value(settings, CompositePaintedMatte.Enabled, false).AsBool();
        if (!painted && !settings.ContainsKey(CompositeRoto.Property))
            return Fail("Source-space Roto Matte needs a vector or painted matte layer.");
        string videoId = Value(settings, CompositeRotoTiming.Property, "").AsString();
        if (!CompositeRotoTiming.TryResolve(document, videoId, out var timing))
            return Fail($"Roto matte “{Text(layer, "name")}” has missing or invalid source timing.");
        var canvas = Canvas(document);
        var raster = canvas;
        float pixelAspect = document.Get("pixel_aspect_ratio").AsSingle();
        if (videoId.Length > 0 && _documents.layer_resource(document, videoId) is { } video)
        {
            using var info = ActorVideo.info(Text(video, "source_path"));
            var geometry = CompositeFootageGeometry.Read(info);
            if (geometry.Size.X > 0 && geometry.Size.Y > 0)
            {
                raster = CompositeFootageGeometry.Fit(geometry.Size, checked(canvas.X * canvas.Y));
                pixelAspect = geometry.PixelAspect;
            }
        }
        double end = Number(sampled, "end_time");
        bool active = time >= Number(sampled, "start_time") && (end < 0 || time < end) &&
            (videoId.Length == 0 || timing.Contains(time));
        using var shapes = painted ? null : settings[CompositeRoto.Property].AsGodotArray();
        using var paintedFrame = active && painted ? RenderPaintedMatte(document, sampled, settings, time, raster) : null;
        if (active && painted && paintedFrame?.image == null) return null;
        var mask = !active ? Image.CreateEmpty(raster.X, raster.Y, false, Image.Format.Rgba8) :
            paintedFrame?.image ?? CompositeRoto.Render(raster, shapes!, timing.SourceTime(time));
        double opacity = Number(sampled, "opacity");
        if (Math.Abs(opacity - 1) > .00001)
        {
            using var original = mask;
            mask = _pixels.opacity(original, (float)opacity);
        }
        var result = Buffer(mask, time, "roto_source:" + Text(layer, "id"), document);
        result.channel_layout = "mask_coverage";
        result.coordinate_domain = "source";
        result.pixel_aspect_ratio = pixelAspect;
        return result;
    }
}
