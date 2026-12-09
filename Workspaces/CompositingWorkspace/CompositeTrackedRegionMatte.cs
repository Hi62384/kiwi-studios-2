using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using Items = Godot.Collections.Array;

public partial class CompositingEvaluator
{
    internal const string RotoMatteSource = "roto_matte_source";

    private CompositeBuffer? RenderTrackedRegionMatte(Resource document, Settings settings, double time, bool isObject)
    {
        string id = Value(settings, "layer_id", "").AsString();
        if (_documents.layer_resource(document, id) is not { } video ||
            video.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
            return Fail("Choose a video layer with a linked track.");
        using var videoSettings = Options(video);
        string footage = Text(video, "source_path");
        var track = ResolveTracking(videoSettings);
        if (track == null || !CompositeFootageRelink.SameSource(track.footage, footage))
            return Fail("Link a tracking project for this video before using a tracked matte.");

        bool raw = Value(settings, RawRotoPort, false).AsBool();
        using var info = ActorVideo.info(footage);
        var geometry = CompositeFootageGeometry.Read(info);
        if (geometry.Size.X <= 0 || geometry.Size.Y <= 0) return Fail("The tracked footage dimensions could not be read.");
        var canvas = Canvas(document);
        var raster = CompositeFootageGeometry.Fit(geometry.Size, checked(canvas.X * canvas.Y));
        if (!CompositeRotoTiming.TryResolve(document, id, out var timing))
            return Fail("The tracked video's timing is invalid.");
        string objectId = Value(videoSettings, "tracking_object_id", "").AsString();
        Rect2 region = isObject ? track.ObjectTrack(objectId)?.region ?? track.object_region : track.planar_reference;
        if (!region.HasArea()) return Fail(isObject ? "The linked object track has no reference region." : "Solve a plane in the linked tracking project.");
        string identity = "tracked matte:" + id;

        double at = TrackingTime(document, video, track, time);
        double tolerance = 1.1 / TrackingFrameRate(track);
        var shot = SourceShotBounds(video, at);
        double[]? projection = !timing.Contains(time) ? null : isObject
            ? MotionTrackingWorkspace.ObjectProjectionAt(track, at, tolerance, objectId, requireRecent: true)
            : MotionTrackingWorkspace.ProjectionAt(track, at, tolerance, shot.Start, shot.End);

        var outputSize = raw ? raster : canvas;
        if (projection is not { Length: 9 })
            return Output(Image.CreateEmpty(outputSize.X, outputSize.Y, false, Image.Format.Rgba8), "No reliable track observation at this time");
        Vector2[] corners = [region.Position, new(region.End.X, region.Position.Y), region.End, new(region.Position.X, region.End.Y)];
        var points = corners.Select(point => FootagePlanarSolver.Map(projection, point)).ToArray();
        if (!CompositeWarpNodes.ValidCornerLayout(points))
            return Output(Image.CreateEmpty(outputSize.X, outputSize.Y, false, Image.Format.Rgba8), "Invalid tracked region at this time");
        float amount = Value(settings, "region_feather", .005f).AsSingle();
        float feather = float.IsFinite(amount) ? Math.Clamp(amount, 0, .25f) : .005f;
        using var shape = CompositeRoto.NewShape("Tracked region", new CompositeRoto.PathPose(points, new Vector2[4], new Vector2[4], feather, 1));
        using var shapes = new Items { shape };
        if (raw) return Output(CompositeRoto.Render(raster, shapes, at));
        if (RotoVideoMapping(document, id, time, out string error, out bool hidden) is not { } mapping)
            return Fail(error + " Use Source-space output with graph-driven footage.");
        if (hidden) return Output(Image.CreateEmpty(canvas.X, canvas.Y, false, Image.Format.Rgba8), "Tracked video is hidden at this time");
        using var regionImage = CompositeRoto.Render(raster, shapes, at);
        return Output(ApplyRotoFraming(regionImage, canvas, mapping));

        CompositeBuffer Output(Image image, string detail = "")
        {
            var result = Buffer(image, time, identity, document);
            result.channel_layout = "mask_coverage";
            result.InputInterpretation = detail;
            if (raw)
            {
                result.coordinate_domain = "source";
                result.pixel_aspect_ratio = geometry.PixelAspect;
            }
            return result;
        }
    }
}
