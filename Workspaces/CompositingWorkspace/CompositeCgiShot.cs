using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeCgiShot
{
    internal const string Plate = "cgi_shot_plate_id";
    internal const string Scene = "cgi_shot_scene_id";
    internal const string ShutterControl = "cgi_shutter_control";
    internal const string SourceShutter = "cgi_source_shutter";
    internal static string ShutterLabel(string role) => role switch
    {
        "exposure" => "CGI · Source exposure (s)",
        "center" => "CGI · Shutter center",
        "samples" => "CGI · Shutter samples",
        _ => ""
    };
    internal static readonly string[] LayerReferenceKeys = ["layer_id", Plate, Scene];

    // A matching source filename does not imply a matching projection.
    // Allow only rounding-level differences from serialized calibration.
    internal static bool SameLens(FootageCameraCalibration.Intrinsics a, FootageCameraCalibration.Intrinsics b)
    {
        static bool Near(double x, double y) => Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));
        return FootageCameraCalibration.Valid(a) && FootageCameraCalibration.Valid(b) &&
            a.Model == b.Model && Near(a.Fx, b.Fx) && Near(a.Fy, b.Fy) &&
            Near(a.Principal.X, b.Principal.X) && Near(a.Principal.Y, b.Principal.Y) &&
            Near(a.K1, b.K1) && Near(a.K2, b.K2) && Near(a.P1, b.P1) && Near(a.P2, b.P2);
    }

    // Reproject a measured view-Z raster using two poses from the same
    // calibrated solve. A nearest-depth splat preserves discontinuities;
    // disocclusions remain unknown rather than acquiring fabricated depth.
    internal static bool ReprojectDepth(ReadOnlySpan<float> source, Span<float> destination, Vector2I size,
        FootageCameraCalibration.Intrinsics lens, Transform3D measured, Transform3D target)
    {
        long count = (long)size.X * size.Y;
        if (size.X <= 0 || size.Y <= 0 || count > 32_000_000 ||
            source.Length != count || destination.Length != count || source.Overlaps(destination) ||
            !FootageCameraCalibration.Valid(lens) ||
            !FootageCameraCalibration.ValidCamera(measured) || !FootageCameraCalibration.ValidCamera(target))
            return false;
        destination.Clear();
        var relative = target.AffineInverse() * measured;
        var focal = new Vector2((float)lens.Fx, (float)lens.Fy);
        for (int y = 0; y < size.Y; y++)
        for (int x = 0; x < size.X; x++)
        {
            float depth = source[y * size.X + x];
            if (!float.IsFinite(depth) || depth <= 0) continue;
            var uv = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
            var ray = (FootageCameraCalibration.Undistort(lens, uv) - lens.Principal) / focal;
            if (!ray.IsFinite()) continue;
            var point = relative * new Vector3(ray.X * depth, -ray.Y * depth, -depth);
            float z = -point.Z;
            if (!point.IsFinite() || z <= .00001f) continue;
            var projected = FootageCameraCalibration.ProjectCameraSpace(lens, point);
            if (!projected.IsFinite() || projected.X < 0 || projected.X >= 1 || projected.Y < 0 || projected.Y >= 1) continue;
            int index = (int)(projected.Y * size.Y) * size.X + (int)(projected.X * size.X);
            if (destination[index] <= 0 || z < destination[index]) destination[index] = z;
        }
        return true;
    }

    internal static bool RequiresFullFrame(Settings settings) =>
        settings.ContainsKey(Plate) || CompositeDepthSequence.Enabled(settings) || settings.GetValueOrDefault("fit_mask", false).AsBool();
}

public partial class CompositingEvaluator
{
    // During calibrated shutter integration keep the original recorded
    // observation fixed. Geometry can move at subframe times, but the
    // discrete real plate/depth observation must not jump to another frame.
    private (string Plate, double SourceTime)? _cgiExposureObservation;

    private double CgiDepthObservationTime(string timingId, double normalTime) =>
        _cgiExposureObservation is { } observation && observation.Plate == timingId
            ? observation.SourceTime : normalTime;

    internal MotionTrackingDocument? CgiShotCalibration(Resource plate)
    {
        if (plate.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video) return null;
        using var options = Options(plate);
        var tracking = ResolveTracking(options);
        return tracking is { metric_scale_known: true, camera_samples.Count: > 0 } &&
            CompositeFootageRelink.SameSource(tracking.footage, Text(plate, "source_path")) &&
            FootageCameraCalibration.Valid(MotionTrackingWorkspace.Lens(tracking))
            ? tracking : null;
    }

    // A graph's ordinary Layer Source intentionally returns native video
    // pixels in source coordinates. Calibrated shots instead require one
    // common canvas raster for the plate, depth, beauty and all holdouts.
    // Keep the original distorted plate (no lens correction or shutter
    // resampling), and only rescale when the composition size differs.
    private CompositeBuffer? AlignCgiPlate(Resource document, Resource layer, CompositeBuffer source)
    {
        bool transferred = false;
        try
        {
            if (source.image is not { } image || image.IsEmpty() ||
                CgiShotCalibration(layer) is not { } solve)
                return Fail("Calibrated CGI shot needs a valid metric camera solve for its original footage.");
            var extent = Canvas(document);
            var native = image.GetSize();
            double canvasPixelAspect = Number(document, "pixel_aspect_ratio");
            double sourceAspect = native.X * (double)source.pixel_aspect_ratio / native.Y;
            double targetAspect = extent.X * canvasPixelAspect / extent.Y;
            double lensAspect = MotionTrackingWorkspace.Lens(solve).Aspect;
            if (!double.IsFinite(sourceAspect) || !double.IsFinite(targetAspect) ||
                Math.Abs(sourceAspect / lensAspect - 1) > .02 ||
                Math.Abs(targetAspect / lensAspect - 1) > .02 ||
                Math.Abs(canvasPixelAspect - 1) > .001)
                return Fail("Calibrated CGI needs matching footage, lens and composition display aspects with square canvas pixels.");
            if (native == extent)
            {
                // No extra copy or filtering for a source-resolution shot.
                source.coordinate_domain = "canvas";
                source.pixel_aspect_ratio = (float)canvasPixelAspect;
                transferred = true;
                return source;
            }
            using var fit = new Settings { ["fit"] = 2, ["clamp_edges"] = true };
            var resized = EvaluateWarp(document, CompositeWarpNodes.Reframe, fit,
                port => port == "image" ? source : null, "image");
            if (resized != null)
            {
                resized.FootagePath = source.FootagePath;
                resized.FootageTime = source.FootageTime;
                resized.InputInterpretation = source.InputInterpretation + "\nCalibrated plate fitted to composition raster.";
            }
            return resized;
        }
        finally
        {
            if (!transferred) ReleaseBuffer(source);
        }
    }

    // Read the solved camera in source time, never from an unrelated scene actor.
    // The isolated scene still evaluates its actors in its own timeline.
    private bool ResolveCgiCamera(Resource document, Settings settings, double time,
        out CompositeSceneRenderHost.CalibratedCamera? camera)
    {
        camera = null;
        string id = Value(settings, CompositeCgiShot.Plate, "").AsString();
        if (id.Length == 0 || Value(settings, CompositeCgiShot.Scene, "").AsString().Length == 0)
            return true;
        var plate = _documents.layer_resource(document, id);
        var solve = plate == null ? null : CgiShotCalibration(plate);
        if (solve == null || plate == null)
        {
            Fail("Calibrated CGI requires a metric camera solve for its original footage.");
            return false;
        }
        double at = source_time_for_layer(plate, time);
        string footage = Text(plate, "source_path");
        if (_temporalDepth == 0 && FootageReader is { } reader)
        {
            // Start the same indexed decode the plate will use. Shutter samples
            // instead interpolate the camera continuously within the shot.
            if (reader.ReadyIndex(footage) is { } index) at = index.At(at);
            else
            {
                using var options = Options(plate);
                var decoded = reader.Frame(footage, at, fields: ReadFieldMode(options),
                    inputColor: CompositeInputColor.Read(Value(options, CompositeInputColor.Property, 0)));
                if (decoded.Image == null) { Fail(decoded.Error); return false; }
                at = decoded.Time;
            }
        }
        double fps = solve.source_frame_rate;
        if (!double.IsFinite(fps) || fps <= 0) fps = TrackingFrameRate(solve);
        var pose = MotionTrackingWorkspace.CameraAt(solve, at, 1.1 / Math.Max(1, fps));
        if (pose == null || !FootageCameraCalibration.ValidCamera(pose.Value))
        {
            Fail($"No solved camera with a valid rigid transform at footage time {at:F3} s. Solve that interval before rendering CGI.");
            return false;
        }
        camera = new CompositeSceneRenderHost.CalibratedCamera(pose.Value, MotionTrackingWorkspace.Lens(solve));
        return true;
    }

    private bool TryCgiShotGate(Resource document, string kind, Settings settings, double time,
        out CompositeBuffer? result)
    {
        result = null;
        if (!settings.ContainsKey(CompositeCgiShot.Plate)) return false;
        string plateId = Value(settings, CompositeCgiShot.Plate, "").AsString();
        var plate = _documents.layer_resource(document, plateId);
        if (plateId.Length == 0 || plate == null || !CompositeRotoTiming.TryResolve(document, plateId, out var timing))
        {
            result = Fail("Calibrated CGI shot needs its original footage layer.");
            return true;
        }

        bool active = timing.Contains(time);
        string sceneId = Value(settings, CompositeCgiShot.Scene, "").AsString();
        if (settings.ContainsKey(CompositeCgiShot.Scene) &&
            (sceneId.Length == 0 || Value(settings, "layer_id", "").AsString() != sceneId))
        {
            result = Fail("Calibrated CGI pass needs its original linked scene layer. Rebind the shot references.");
            return true;
        }
        if (sceneId.Length > 0)
        {
            var scene = _documents.layer_resource(document, sceneId);
            if (scene == null || scene.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Cgi)
            {
                result = Fail("Calibrated CGI shot needs its linked scene layer.");
                return true;
            }
            using var sceneOptions = Options(scene);
            if (!Value(sceneOptions, "live_scene", false).AsBool())
            {
                result = Fail("Calibrated CGI shot requires a live scene source.");
                return true;
            }
            double start = Number(scene, "start_time"), end = Number(scene, "end_time");
            if (end < 0) end = Number(document, "duration");
            active &= time >= start && time < end;
        }
        if (!active)
        {
            var size = Canvas(document);
            result = kind is "Scene Depth" or "Occlusion Proxy Depth"
                ? DepthBuffer(Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rf), time, "inactive_shot_depth")
                : Transparent(document, time);
            result.pixel_aspect_ratio = (float)Number(document, "pixel_aspect_ratio");
            if (kind == "Roto Matte") result.channel_layout = "mask_coverage";
            return true;
        }

        if (kind == "Output" || kind == "Layer Source" && sceneId.Length > 0)
        {
            var tracking = CgiShotCalibration(plate);
            if (tracking == null)
            {
                result = Fail("Calibrated CGI shot needs a metric camera solve for this exact footage source.");
                return true;
            }
            var size = Canvas(document);
            double aspect = (double)size.X / Math.Max(1, size.Y);
            var lens = MotionTrackingWorkspace.Lens(tracking);
            // The native camera renders to square-pixel viewports. Refuse
            // stretched render geometry rather than claim calibrated alignment.
            if (Math.Abs(aspect / lens.Aspect - 1) > .02 ||
                Math.Abs(Number(document, "pixel_aspect_ratio") - 1) > .001)
            {
                result = Fail("Set the composition to the calibrated display aspect and square pixels before rendering CGI.");
                return true;
            }
        }
        if (kind == "Roto Matte")
        {
            var matte = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
            if (matte != null)
            {
                using var options = Options(matte);
                string linked = Value(options, CompositeRotoTiming.Property, "").AsString();
                if (linked.Length > 0 && linked != plateId)
                {
                    result = Fail("The foreground matte is timed to a different footage layer.");
                    return true;
                }
            }
        }
        return false;
    }
}
