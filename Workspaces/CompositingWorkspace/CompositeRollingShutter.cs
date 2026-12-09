using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? CorrectReadout(Resource document, CompositeBuffer source, Settings settings, double time,
        CompositeBuffer? reference = null)
    {
        double duration = Math.Clamp(Value(settings, "readout_ms", 15.0).AsDouble(), 0, 250) / 1000;
        double strength = ReadStabilizationStrength(Value(settings, "readout_strength", 1d).AsDouble());
        if (source.image is not { } image || !double.IsFinite(duration)) return Fail("Invalid rolling shutter readout.");
        var guide = reference ?? source;
        var size = guide.image!.GetSize();
        if (!Value(settings, "enabled", true).AsBool() || duration <= 0 || strength <= 0) return Resample(null);
        var video = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        if (video == null || video.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
            return Fail("Choose the source video layer for Rolling Shutter.");
        using var options = Options(video);
        var tracking = ResolveTracking(options);
        string videoPath = ProjectSettings.GlobalizePath(Text(video, "source_path"));
        if (tracking == null || !CompositeFootageRelink.SameSource(tracking.footage, videoPath))
            return Fail("Link a tracking project from the source footage to its video layer.");
        if (guide.FootagePath.Length > 0 && !CompositeFootageRelink.SameSource(guide.FootagePath, videoPath))
            return Fail("Connect an image from the selected tracked footage.");
        using var info = ActorVideo.info(tracking.footage);
        double fps = Math.Clamp(Value(info, "fps", Number(document, "frame_rate")).AsDouble(), 1, 240);
        int direction = Math.Clamp(Value(settings, "readout_direction", 0).AsInt32(), 0, 3);
        int slices = Math.Clamp(Value(settings, "readout_quality", 16).AsInt32(), 4, 64);
        double exposureTime = double.IsFinite(guide.FootageTime) ? guide.FootageTime : source_time_for_layer(video, time);
        var shot = SourceShotBounds(video, exposureTime);
        if (exposureTime - duration / 2 < shot.Start || exposureTime + duration / 2 >= shot.End) return Resample(null);
        bool camera = Value(settings, "readout_motion_model", 0).AsInt32() == 1;
        bool matchReadout = Value(settings, "readout_operation", 0).AsInt32() == 1;
        double depth = Math.Clamp(Value(settings, "readout_reference_depth", 0d).AsDouble(), 0, 100000);
        var map = ReadoutMap(tracking, exposureTime, 1.1 / fps, duration, direction, slices, camera, depth, matchReadout);
        if (map == null) return Fail(camera
            ? "3D readout correction needs a continuous solved camera and an undistorted lens."
            : "The readout interval needs a continuous planar track around this frame.");
        return Resample(point => point.Lerp(map(point), (float)strength));

        CompositeBuffer Resample(Func<Vector2, Vector2>? field)
        {
            if (field == null && reference == null) return source;
            using var linear = StraightLinearCopy(source, image);
            var result = ProcessStraightColor(source, _pixels.Transform(linear ?? image, size, (Vector2)size / 2, 0,
                (Vector2)size / (Vector2)image.GetSize(), Vector2.One / 2, false, null, field), "rolling_shutter:" + source.source_identity);
            result.coordinate_domain = guide.coordinate_domain;
            result.pixel_aspect_ratio = guide.pixel_aspect_ratio;
            if (reference != null) result.channel_layout = "mask_coverage";
            return result;
        }
    }

    internal static Func<Vector2, Vector2>? ReadoutMap(MotionTrackingDocument tracking, double time, double tolerance,
        double duration, int direction, int slices, bool useCamera = false, double referenceDepth = 0, bool matchReadout = false)
    {
        var center = useCamera ? null : MotionTrackingWorkspace.ProjectionAt(tracking, time, tolerance);
        var inverse = center == null ? null : FootagePlanarSolver.Inverse(center);
        var centerPose = useCamera ? MotionTrackingWorkspace.CameraAt(tracking, time, tolerance) : null;
        var lens = MotionTrackingWorkspace.Lens(tracking);
        if (slices < 1 || (useCamera
            ? centerPose == null || !centerPose.Value.IsFinite() || !FootageCameraCalibration.Valid(lens) || lens.HasDistortion
            : inverse == null)) return null;
        var matrices = new double[slices + 1][];
        for (int index = 0; index <= slices; index++)
        {
            double sampleTime = time + duration * ((double)index / slices - .5);
            if (!FootageShotCuts.SameShot(tracking.shot_cuts, time, sampleTime)) return null;
            if (useCamera)
            {
                if (MotionTrackingWorkspace.CameraAt(tracking, sampleTime, tolerance) is not { } exposure || !exposure.IsFinite() ||
                    CompositeStabilizationModel.BetweenCameraPoses(lens, exposure, centerPose!.Value, referenceDepth) is not { } map)
                    return null;
                matrices[index] = map;
            }
            else
            {
                var pose = MotionTrackingWorkspace.ProjectionAt(tracking, sampleTime, tolerance);
                if (pose == null) return null;
                matrices[index] = FootagePlanarSolver.Multiply(pose, inverse!);
            }
            if (matchReadout)
            {
                var reverseMap = FootagePlanarSolver.Inverse(matrices[index]);
                if (reverseMap == null) return null;
                matrices[index] = reverseMap;
            }
        }
        bool horizontal = direction >= 2, reverse = direction % 2 == 1;
        return destination =>
        {
            Vector2 sample = destination;
            // Correcting footage follows the source scanline. Matching it follows the destination scanline.
            for (int attempt = 0; attempt < (matchReadout ? 1 : 3); attempt++)
            {
                float scan = horizontal ? sample.X : sample.Y;
                float phase = Math.Clamp(reverse ? 1 - scan : scan, 0, 1) * slices;
                int index = Math.Min((int)phase, slices - 1);
                Vector2 first = FootagePlanarSolver.Map(matrices[index], destination);
                Vector2 next = FootagePlanarSolver.Map(matrices[index + 1], destination);
                var mapped = first.Lerp(next, phase - index);
                if (!mapped.IsFinite() || mapped.DistanceSquaredTo(sample) < 1e-10f) return mapped;
                sample = mapped;
            }
            return sample;
        };
    }
}
