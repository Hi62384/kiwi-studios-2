using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private readonly record struct RepairMapping(double[]? Homography, Func<Vector2, Vector2>? Field = null);
    private enum RepairOutput { Image, Plate, MissingCoverage }

    private CompositeBuffer? CleanPlate(Resource document, CompositeBuffer original, CompositeBuffer mask,
        CompositeBuffer? reference, Settings settings, double time, Func<double, Image?>? referenceMask, RepairOutput view,
        Image? protection, CompositeBuffer? depth, Func<double, CompositeBuffer?>? referenceDepth)
    {
        if (original.image is not { } image || mask.image is not { } matte)
            return Fail("Clean Plate needs an image and a matte.");
        Image? repair = reference?.image;
        Image? fallbackFrame = null;
        bool repairIsSrgb = reference?.color_space == "srgb";
        string identity = reference?.source_identity ?? "";
        var video = _documents.layer_resource(document, Value(settings, "layer_id", "").AsString());
        double at = Value(settings, "source_time", 0.0).AsDouble();
        if (!double.IsFinite(at) || at < 0) return Fail("Choose a valid clean reference time.");
        int referenceCount = Math.Clamp(Value(settings, "reference_count", 1).AsInt32(), 1, 7);
        if (repair == null && referenceCount >= 3 && last_error.Length == 0)
            return TemporalCleanPlate(original, video, matte, settings, time, at, referenceCount, referenceMask, view,
                protection, depth, referenceDepth);
        if (repair == null)
        {
            if (last_error.Length > 0) return null;
            if (video?.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
                return Fail("Choose a video reference layer or connect a clean image.");
            string file = Text(video, "source_path");
            using var media = ActorVideo.info(file);
            if (media.Count == 0 || at >= Value(media, "duration", 0.0).AsDouble())
                return Fail("The clean reference time is outside this video.");
            if (!CleanPlateWithinShot(video, original, time, at, at))
                return Fail("The clean plate reference is from a different shot.");
            if (FootageReader is { } reader)
            {
                var decoded = reader.Frame(file, at, fields: LayerFieldMode(video), inputColor: LayerInputColor(video));
                if (decoded.Image == null) return Fail(decoded.Error);
                if (!CleanPlateWithinShot(video, original, time, decoded.Time, decoded.Time))
                    return Fail("The decoded clean reference is from a different shot.");
                repair = decoded.Image;
                repairIsSrgb = repair.GetFormat() != Image.Format.Rgbah;
                at = decoded.Time;
            }
            else
            {
                var texture = ActorVideo.frame(file, at, true);
                if (texture == null) return Fail("Waiting for the requested video frame: " + file);
                using var raw = texture.GetImage();
                if (raw == null || raw.IsEmpty()) return Fail("The clean reference frame could not be read.");
                var profile = LayerInputColor(video);
                if (profile == CompositeInputColor.Profile.Auto) profile = CompositeInputColor.Profile.Srgb;
                repair = fallbackFrame = InterpretRaster(raw, profile, false);
                repairIsSrgb = false;
            }
            identity = file + "@" + at.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }
        using var releaseFallback = fallbackFrame;
        if (repair == null || repair.IsEmpty()) return Fail("The clean reference frame could not be read.");
        using var repairLinear = reference == null ? null : StraightLinearCopy(reference, repair);
        using var sourceLinear = StraightLinearCopy(original, image);

        RepairMapping? mapping = null;
        if (Value(settings, "align", false).AsBool())
        {
            if (video == null || video.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video)
                return Fail("Tracked alignment needs a video reference layer.");
            string file = Text(video, "source_path");
            using var format = ActorVideo.info(file);
            var alignment = CleanPlateAlignment(video, original, time, format, settings, depth, referenceDepth);
            if (alignment == null) return null;
            mapping = alignment(at);
            if (mapping == null) return last_error.Length > 0 ? null : Fail("Clean plate alignment needs a reliable reference frame.");
        }

        var extent = image.GetSize();
        using var resizedMatte = matte.GetSize() == extent ? null : (Image)matte.Duplicate();
        resizedMatte?.Resize(extent.X, extent.Y, Image.Interpolation.Bilinear);
        var baseMatte = resizedMatte ?? matte;
        using var aligned = PlaceRepairSource(repairLinear ?? repair, extent, settings, repairLinear == null && repairIsSrgb, mapping);
        using var feathered = FeatherRepairMatte(baseMatte, settings);
        using var protectedMatte = ProtectRepairMatte(feathered ?? baseMatte, protection, extent);
        var coverage = protectedMatte ?? feathered ?? baseMatte;
        if (view == RepairOutput.MissingCoverage)
            return MissingRepairCoverage(original, extent, new Rect2I(Vector2I.Zero, extent), coverage, aligned);
        using var matched = MatchRepairColor(sourceLinear ?? image, aligned, baseMatte, settings);
        if (view == RepairOutput.Plate) return ProcessStraightColor(original, (Image)(matched ?? aligned).Duplicate(), "plate:" + identity);
        // The clean plate is composited over only inside the feathered repair area.
        var output = BlendRepairPatch(sourceLinear ?? image, matched ?? aligned, coverage, settings);
        return ProcessStraightColor(original, output, "clean:" + original.source_identity + ":" + identity);
    }

    private bool CleanPlateWithinShot(Resource video, CompositeBuffer original, double time, double first, double last)
    {
        string path = ProjectSettings.GlobalizePath(Text(video, "source_path"));
        if (original.FootagePath.Length > 0 && !CompositeFootageRelink.SameSource(original.FootagePath, path))
            return true;
        double sourceTime = double.IsFinite(original.FootageTime) ? original.FootageTime : source_time_for_layer(video, time);
        var shot = SourceShotBounds(video, sourceTime);
        return first >= shot.Start && last < shot.End;
    }

    private Func<double, RepairMapping?>? CleanPlateAlignment(Resource video, CompositeBuffer original, double time, Settings format, Settings settings,
        CompositeBuffer? depth, Func<double, CompositeBuffer?>? referenceDepth)
    {
        using var trackingSettings = Options(video);
        var tracking = ResolveTracking(trackingSettings);
        string path = ProjectSettings.GlobalizePath(Text(video, "source_path"));
        if (tracking == null || !CompositeFootageRelink.SameSource(tracking.footage, path))
        {
            Fail("Link this footage's tracking project to align the clean plate.");
            return null;
        }
        double fps = Math.Clamp(Value(format, "fps", 24.0).AsDouble(), 1, 240);
        double currentTime = double.IsFinite(original.FootageTime) &&
            CompositeFootageRelink.SameSource(original.FootagePath, path)
            ? original.FootageTime : source_time_for_layer(video, time);
        var shot = SourceShotBounds(video, currentTime);
        int mode = Value(settings, "patch_alignment_model", 0).AsInt32();
        if (mode is 1 or 2)
        {
            var lens = MotionTrackingWorkspace.Lens(tracking);
            double distance = Value(settings, "patch_alignment_depth", 0d).AsDouble();
            if (!double.IsFinite(distance) || distance < 0 || !FootageCameraCalibration.Valid(lens) || lens.HasDistortion ||
                MotionTrackingWorkspace.CameraAt(tracking, currentTime, 1.1 / fps) is not { } current || !current.IsFinite() ||
                Math.Abs(current.Basis.Determinant()) <= 1e-8f)
            {
                Fail("Camera alignment needs a solved pose and an undistorted lens.");
                return null;
            }
            if (mode == 2)
            {
                if (ReadRepairDepth(depth) is not { } surface)
                {
                    Fail("Connect a background depth map in camera-space meters for depth-aware repair.");
                    return null;
                }
                if (referenceDepth != null && Value(settings, "transform_reference_patch", false).AsBool())
                {
                    Fail("Use an untransformed reference patch when comparing reference depth.");
                    return null;
                }
                float tolerance = Value(settings, "patch_depth_tolerance", .04f).AsSingle();
                tolerance = float.IsFinite(tolerance) ? Math.Clamp(tolerance, 0, 100) : .04f;
                double speed = Number(video, "playback_speed"), start = Number(video, "start_time");
                double offset = Number(video, "source_time_offset");
                return at =>
                {
                    if (CameraReference(at) is not { } reference) return null;
                    RepairDepth? visibility = null;
                    if (referenceDepth != null)
                    {
                        if (!double.IsFinite(speed) || speed <= 0) return null;
                        visibility = ReadRepairDepth(referenceDepth(start + (at - offset) / speed));
                        if (visibility == null)
                        {
                            if (last_error.Length == 0) Fail("Reference depth needs camera-space meters at the reference time.");
                            return null;
                        }
                    }
                    return new RepairMapping(null, DepthRepairField(surface, visibility, lens, current, reference, tolerance));
                };
            }
            return at => CameraReference(at) is { } reference &&
                CompositeStabilizationModel.BetweenCameraPoses(lens, reference, current, distance) is { } homography
                ? new RepairMapping(homography) : null;

            Transform3D? CameraReference(double at) => at >= shot.Start && at < shot.End &&
                MotionTrackingWorkspace.CameraAt(tracking, at, 1.1 / fps) is { } pose && pose.IsFinite() &&
                Math.Abs(pose.Basis.Determinant()) > 1e-8f ? pose : null;
        }
        var currentMap = MotionTrackingWorkspace.ProjectionAt(tracking, currentTime, 1.1 / fps, shot.Start, shot.End);
        var inverse = currentMap == null ? null : FootagePlanarSolver.Inverse(currentMap);
        if (inverse == null)
        {
            Fail("Clean plate alignment is missing a confident track at the current frame.");
            return null;
        }
        return at => at >= shot.Start && at < shot.End &&
            MotionTrackingWorkspace.ProjectionAt(tracking, at, 1.1 / fps, shot.Start, shot.End) is { } clean
            ? new RepairMapping(FootagePlanarSolver.Multiply(clean, inverse)) : null;
    }

    private readonly record struct RepairDepth(float[] Values, Vector2I Size)
    {
        internal float At(Vector2 uv)
        {
            if (!uv.IsFinite() || uv.X < 0 || uv.X >= 1 || uv.Y < 0 || uv.Y >= 1) return 0;
            return Values[(int)(uv.Y * Size.Y) * Size.X + (int)(uv.X * Size.X)];
        }
    }

    private static RepairDepth? ReadRepairDepth(CompositeBuffer? depth) =>
        depth?.image is { } image && !image.IsEmpty() && depth.channel_layout == "depth" &&
        depth.depth_units == "meters" && depth.depth_convention == "view_z"
            ? new RepairDepth(ValidDepthPixels(depth), image.GetSize()) : null;

    private static Func<Vector2, Vector2> DepthRepairField(RepairDepth surface, RepairDepth? visibility,
        FootageCameraCalibration.Intrinsics lens, Transform3D current, Transform3D reference, float tolerance)
    {
        var between = reference.AffineInverse() * current;
        var focal = new Vector2((float)lens.Fx, (float)lens.Fy);
        var invalid = new Vector2(float.NaN, float.NaN);
        return uv =>
        {
            float z = surface.At(uv);
            if (!KnownDepth(z)) return invalid;
            var ray = (uv - lens.Principal) / focal;
            var sample = between * new Vector3(ray.X * z, -ray.Y * z, -z);
            var point = FootageCameraCalibration.ProjectCameraSpace(lens, sample);
            if (visibility is { } map)
            {
                float actual = map.At(point), expected = -sample.Z;
                if (!KnownDepth(actual) || Math.Abs(actual - expected) > tolerance + expected * .02f) return invalid;
            }
            return point;
        };
    }
}
