using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private CompositeBuffer? CorrectLens(Resource document, CompositeBuffer input, Settings settings, CompositeBuffer? reference,
        bool maskOutput, bool depthOutput = false)
    {
        if (input.image is not { } image) return null;
        if (depthOutput && input.depth_convention != "view_z")
            return Fail("Lens Correction needs view-space depth.");
        var extent = reference?.image?.GetSize() ?? image.GetSize();
        float aspect = (reference ?? input).pixel_aspect_ratio;
        if (!float.IsFinite(aspect) || aspect <= 0) aspect = 1;
        string path = Value(settings, "tracking_path", "").AsString();
        var embedded = Value(settings, "tracking_document");
        string plateId = Value(settings, "layer_id", "").AsString();
        bool inherited = false;
        string inheritedFootage = "";
        if (plateId.Length > 0 && path.Length == 0 && embedded.VariantType != Variant.Type.Object)
        {
            var layer = _documents.layer_resource(document, plateId);
            if (layer == null || (CompositeLayer.Kind)layer.Get("kind").AsInt32() != CompositeLayer.Kind.Video)
                return Fail("Choose a valid footage layer for the lens calibration.");
            using var options = Options(layer);
            path = Value(options, "tracking_path", "").AsString();
            embedded = Value(options, "tracking_document");
            inherited = true;
            inheritedFootage = Text(layer, "source_path");
        }
        Resource? calibration = embedded.VariantType == Variant.Type.Object && embedded.AsGodotObject() is MotionTrackingDocument tracking
            ? tracking : path.Length == 0 ? null : LoadLinked(ResolveTrackingPath(path));
        if (inherited && calibration is not (MotionTrackingDocument { camera_samples.Count: > 0 } or KiwiCameraCalibrationPreset))
            return Fail("The selected footage layer needs a linked camera calibration.");
        if (inherited && calibration is MotionTrackingDocument solved &&
            !CompositeFootageRelink.SameSource(solved.footage, inheritedFootage))
            return Fail("The linked lens solve belongs to different footage. Rebind the correct tracking source.");
        var model = (FootageCameraCalibration.ProjectionModel)Value(settings, "lens_projection", 0).AsInt32();
        bool tangential = model == FootageCameraCalibration.ProjectionModel.Rectilinear;
        var lens = calibration switch
        {
            MotionTrackingDocument project => MotionTrackingWorkspace.Lens(project),
            KiwiCameraCalibrationPreset preset when preset.IsValid() => preset.Lens,
            _ => new FootageCameraCalibration.Intrinsics(Value(settings, "fov", 50.0).AsDouble(),
                extent.X * (double)aspect / extent.Y, new Vector2(Value(settings, "principal_x", .5f).AsSingle(),
                    Value(settings, "principal_y", .5f).AsSingle()),
                Value(settings, "k1", 0.0).AsDouble(), Value(settings, "k2", 0.0).AsDouble(),
                tangential ? Value(settings, "p1", 0.0).AsDouble() : 0,
                tangential ? Value(settings, "p2", 0.0).AsDouble() : 0, model)
        };
        if (path.Length > 0 && calibration is not MotionTrackingDocument &&
            (calibration is not KiwiCameraCalibrationPreset linked || !linked.IsValid()))
            return Fail("Could not load valid camera calibration from “" + path.GetFile() + "”.");
        if (!FootageCameraCalibration.Valid(lens))
            return Fail("Lens Correction needs a valid field of view and distortion coefficients.");
        bool add = Value(settings, "add_distortion", false).AsBool();
        bool alreadyMapped = input.LensMapping is { } mapping && mapping.Distorted == add &&
            CompositeCgiShot.SameLens(mapping.Lens, lens);
        bool apply = lens.HasDistortion && !alreadyMapped;
        if (!apply && extent == image.GetSize())
        {
            if (reference == null) return input;
            var aligned = input.WithImage(image);
            aligned.pixel_aspect_ratio = aspect;
            aligned.coordinate_domain = reference.coordinate_domain;
            if (maskOutput) aligned.channel_layout = "mask_coverage";
            return aligned;
        }
        Func<Vector2, Vector2>? map = !apply ? null : add
            ? point => FootageCameraCalibration.Undistort(lens, point)
            : point => FootageCameraCalibration.Distort(lens, point);
        if (depthOutput)
        {
            var source = ValidDepthSpan(input);
            var size = image.GetSize();
            var samples = new float[checked(extent.X * extent.Y)];
            for (int y = 0; y < extent.Y; y++)
            for (int x = 0; x < extent.X; x++)
            {
                var uv = new Vector2((x + .5f) / extent.X, (y + .5f) / extent.Y);
                if (map != null) uv = map(uv);
                if (!uv.IsFinite() || uv.X is < 0 or >= 1 || uv.Y is < 0 or >= 1) continue;
                samples[y * extent.X + x] = source[(int)(uv.Y * size.Y) * size.X + (int)(uv.X * size.X)];
            }
            var depth = DepthResult(input, extent, samples, "lens_depth:" + input.source_identity);
            if (apply) depth.LensMapping = (lens, add);
            depth.pixel_aspect_ratio = aspect;
            if (reference != null) depth.coordinate_domain = reference.coordinate_domain;
            return depth;
        }
        using var linear = StraightLinearCopy(input, image);
        var corrected = _pixels.Transform(linear ?? image, extent, (Vector2)extent / 2, 0,
            (Vector2)extent / (Vector2)image.GetSize(), Vector2.One / 2, false, null, map);
        var output = ProcessStraightColor(input, corrected, "lens:" + input.source_identity);
        output.pixel_aspect_ratio = aspect;
        output.LensMapping = apply ? (lens, add) : input.LensMapping;
        if (apply)
            output.InputInterpretation = add ? $"Added {lens.Model.ToString().ToLowerInvariant()} lens distortion"
                : $"Rectified from {lens.Model.ToString().ToLowerInvariant()} lens coordinates";
        if (reference != null)
        {
            if (maskOutput) output.channel_layout = "mask_coverage";
            output.coordinate_domain = reference.coordinate_domain;
        }
        return output;
    }
}
