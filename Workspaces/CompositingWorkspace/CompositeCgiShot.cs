using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

internal static class CompositeCgiShot
{
    internal const string Plate = "cgi_shot_plate_id";
    internal const string Scene = "cgi_shot_scene_id";

    internal static bool RequiresFullFrame(Settings settings) =>
        settings.ContainsKey(Plate) || settings.GetValueOrDefault("fit_mask", false).AsBool();
}

public partial class CompositingEvaluator
{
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
