using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class CompositingEvaluator
{
    private static Image FloatImage(Vector2I size, float[] pixels, Image.Format format)
    {
        var bytes = new byte[pixels.Length * sizeof(float)];
        System.Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
        return Image.CreateFromData(size.X, size.Y, false, format, bytes);
    }

    private static CompositeBuffer DepthBuffer(Image image, double time, string id, string camera = "") => new()
    {
        image = image, frame_time = time, source_identity = id, channel_layout = "depth",
        color_space = "data", depth_convention = "view_z", depth_units = "meters", camera_reference = camera
    };

    private CompositeBuffer? DepthMap(Resource document, Settings settings, double time, KiwiFootageDepthMap? loadedAsset = null)
    {
        if (CompositeDepthSequence.Enabled(settings)) return DepthSequence(document, settings, time);
        string path = ResolveDepthPath(Value(settings, "path", "").AsString());
        var property = Value(settings, "texture");
        var texture = property.VariantType == Variant.Type.Object ? property.AsGodotObject() as Texture2D : null;
        string namedLayer = Value(settings, CompositeNamedExrSequence.Layer, "").AsString();
        var asset = texture == null ? loadedAsset ?? KiwiFootageDepthMap.LoadAsset(path) : null;
        if (texture == null && asset == null && KiwiFootageDepthMap.IsResourcePath(path))
            return Fail("Choose a valid Kiwi depth resource.");
        bool outsideMeasuredFrame = false, reprojected = false, missingSubframePose = false;
        Transform3D? observationPose = null, targetPose = null;
        string timingId = Value(settings, "layer_id", "").AsString();
        if (timingId.Length > 0)
        {
            if (asset is not { HasAlignedCamera: true } || asset.FootagePath.Length == 0)
                return Fail("Footage timing requires a Kiwi depth asset with its recorded camera and source frame.");
            var plate = _documents.layer_resource(document, timingId);
            if (plate == null || !CompositeRotoTiming.TryResolve(document, timingId, out var timing))
                return Fail("Depth Map needs its linked footage timing layer.");
            string footage = Text(plate, "source_path");
            if (!CompositeFootageRelink.SameSource(asset.FootagePath, footage))
                return Fail("Depth Map belongs to a different recorded footage source.");
            // Depth is camera-Z in the raster's original projection. A lens
            // edited after reconstruction cannot safely be compared pixelwise
            // to a newly rendered CGI camera, even when the path is unchanged.
            var solve = CgiShotCalibration(plate);
            if (solve != null &&
                !CompositeCgiShot.SameLens(asset.Lens, MotionTrackingWorkspace.Lens(solve)))
                return Fail("Depth Map calibration does not match the current footage camera. Reconstruct or re-align the depth before compositing.");
            double at = CgiDepthObservationTime(timingId, timing.SourceTime(time)), measured = asset.SourceTime;
            double tolerance = .0001;
            if (FootageReader?.ReadyIndex(footage) is { } index)
            {
                at = index.At(at);
                measured = index.At(measured);
            }
            else
            {
                using var media = ActorVideo.info(footage);
                double fps = media.GetValueOrDefault("fps", 0.0).AsDouble();
                if (double.IsFinite(fps) && fps > 0) tolerance = .49 / fps;
            }
            outsideMeasuredFrame = !timing.Contains(time) || !double.IsFinite(at) ||
                !double.IsFinite(measured) || Math.Abs(at - measured) > tolerance;
            if (!outsideMeasuredFrame && solve != null && asset.DepthUnits == 1 &&
                _cgiExposureObservation is { } observation && observation.Plate == timingId)
            {
                // Depth is local camera-Z. Use the same solve at both
                // timestamps, independent of the asset's world origin.
                double target = timing.SourceTime(time);
                double fps = solve.source_frame_rate;
                if (!double.IsFinite(fps) || fps <= 0) fps = TrackingFrameRate(solve);
                if (FootageShotCuts.SameShot(solve.shot_cuts, measured, target))
                {
                    observationPose = MotionTrackingWorkspace.CameraAt(solve, measured, 1.1 / Math.Max(1, fps));
                    targetPose = MotionTrackingWorkspace.CameraAt(solve, target, 1.1 / Math.Max(1, fps));
                }
                missingSubframePose = observationPose == null || targetPose == null ||
                    !FootageCameraCalibration.ValidCamera(observationPose.Value) ||
                    !FootageCameraCalibration.ValidCamera(targetPose.Value);
            }
        }
        float pixelAspect = 1;
        using var source = texture != null ? texture.GetImage() : asset != null ? asset.CopySamples() : path.Length > 0 && Godot.FileAccess.FileExists(path)
            ? namedLayer.Length > 0 ? CompositeNamedExrReader.ReadLayer(path, namedLayer, out pixelAspect, redOnly: true) : Image.LoadFromFile(path) : null;
        if (source == null || source.IsEmpty())
            return Fail(namedLayer.Length > 0 ? $"Depth Map cannot read EXR layer “{namedLayer}” in “{path.GetFile()}”." :
                path.Length > 0 ? "Depth Map could not read “" + path.GetFile() + "”." : "Depth Map needs a depth image.");
        float near = Value(settings, "near", .1f).AsSingle();
        float far = Value(settings, "far", 50f).AsSingle();
        int interpretation = asset == null
            ? Value(settings, "interpretation", Value(settings, "normalized", false).AsBool() ? 1 : 0).AsInt32() : 0;
        bool normalized = interpretation is 1 or 2;
        if (normalized && (!float.IsFinite(near) || !float.IsFinite(far) || near <= 0 || far <= near))
            return Fail("Depth Map needs positive near and far distances in ascending order.");
        bool reversed = Value(settings, "reversed", false).AsBool();
        bool missingFar = Value(settings, "missing_far", interpretation == 2).AsBool();
        var data = DepthPixelSpan(source, out var depthBytes);
        float confidenceThreshold = Coverage(Value(settings, "asset_minimum_confidence", 0f).AsSingle());
        if (asset?.HasConfidence == true)
        {
            // Kiwi depth resources store distance in red and confidence in green.
            var channels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(source.GetData().AsSpan());
            for (int i = 0; i < data.Length; i++)
                if (!float.IsFinite(channels[i * 3 + 1]) || channels[i * 3 + 1] <= 0 ||
                    Coverage(channels[i * 3 + 1]) < confidenceThreshold) data[i] = 0;
        }
        for (int i = 0; i < data.Length; i++)
        {
            if (!float.IsFinite(data[i])) { data[i] = 0; continue; }
            if (normalized)
            {
                float value = reversed ? 1 - data[i] : data[i];
                if (interpretation == 1) value = Math.Clamp(value, 0, 1);
                if (value < 0 || value > 1 || missingFar && value >= 1 - 1e-7f) data[i] = 0;
                else if (interpretation == 2)
                    data[i] = (float)(1.0 / ((1.0 - value) / near + value / (double)far));
                else data[i] = Mathf.Lerp(near, far, value);
            }
            else if (data[i] < 0) data[i] = 0;
        }
        if (outsideMeasuredFrame || missingSubframePose) Array.Clear(depthBytes);
        else if (observationPose is { } from && targetPose is { } to && from != to && asset != null)
        {
            var lens = asset.Lens;
            if (Value(settings, "rectified", false).AsBool())
                lens = lens with { K1 = 0, K2 = 0, P1 = 0, P2 = 0,
                    Model = FootageCameraCalibration.ProjectionModel.Rectilinear };
            var projected = new byte[depthBytes.Length];
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(projected);
            reprojected = CompositeCgiShot.ReprojectDepth(data, samples, source.GetSize(), lens, from, to);
            if (reprojected) depthBytes = projected;
            else { Array.Clear(depthBytes); missingSubframePose = true; }
        }
        string camera = Value(settings, "camera_reference", "").AsString().Trim();
        if (camera.Length == 0) camera = asset?.FootagePath ?? "";
        if (asset is { HasAlignedCamera: true })
            pixelAspect = (float)(asset.LensAspect * source.GetHeight() / source.GetWidth());
        var result = DepthBuffer(Image.CreateFromData(source.GetWidth(), source.GetHeight(), false, Image.Format.Rf, depthBytes),
            time, "depth:" + path, camera);
        result.pixel_aspect_ratio = pixelAspect;
        if (timingId.Length > 0 && asset is { HasAlignedCamera: true })
        {
            var lens = asset.Lens;
            if (lens.HasDistortion) result.LensMapping = (lens, !Value(settings, "rectified", false).AsBool());
            result.InputInterpretation = outsideMeasuredFrame
                ? "No aligned depth at this source frame; unknown-depth policy applies."
                : missingSubframePose ? "No valid subframe camera for measured depth; unknown-depth policy applies."
                : reprojected ? $"Source depth {asset.SourceTime:F3} s reprojected to the shutter camera; uncovered pixels remain unknown."
                : $"Depth aligned to source frame {asset.SourceTime:F3} s.";
        }
        if (asset?.SourceMethod == KiwiFootageDepthMap.Method.Monocular || asset?.DepthUnits == 3)
        {
            result.depth_units = "approximate";
            if (!outsideMeasuredFrame && asset is { CalibrationAnchorCount: > 0 })
                result.InputInterpretation = $"Estimated depth fitted to {asset.CalibrationAnchorCount} {(asset.CalibrationMetricAnchors ? "metric" : "relative")} landmarks · inverse-depth residual {asset.CalibrationRelativeRms:P1}. Not measured depth.";
        }
        else if (asset?.DepthUnits == 2 || interpretation == 3)
            result.depth_units = "relative";
        return result;
    }

    internal static string ResolveDepthPath(string path)
    {
        string resolved = CompositeSourceAssets.Resolve(path.Trim(), ProjectAssetReference.Root());
        return resolved.Length == 0 ? "" : ProjectSettings.LocalizePath(resolved);
    }

    private CompositeBuffer? SceneDepth(Resource composition, Settings settings, double time, bool proxiesOnly = false)
    {
        var layer = _documents.layer_resource(composition, Value(settings, "layer_id", "").AsString());
        if (layer == null || SceneRenderer == null || !Value(Options(layer), "live_scene", false).AsBool())
            return Fail("Scene Depth needs a linked Kiwi scene layer.");
        string path = Text(layer, "source_path");
        if (!ResolveCgiCamera(composition, settings, time, out var calibrated)) return null;
        var frame = SceneRenderer.Frame(path, source_time_for_layer(layer, time), Canvas(composition),
            proxiesOnly ? CompositeSceneRenderHost.Pass.OccluderDepth : CompositeSceneRenderHost.Pass.Depth,
            quality: SceneQuality(composition), calibrated: calibrated);
        if (frame.Frame == null) return Fail(frame.Error);
        var result = DepthBuffer((Image)frame.Frame.Duplicate(), time, (proxiesOnly ? "proxy_depth:" : "scene_depth:") + path,
            Value(settings, "camera_reference", "").AsString().Trim());
        result.pixel_aspect_ratio = composition.Get("pixel_aspect_ratio").AsSingle();
        if (calibrated is { } shot)
        {
            if (shot.Lens.HasDistortion) result.LensMapping = (shot.Lens, false);
            // Explicit camera labels remain supported for independently
            // authored graphs; the calibrated preset supplies source identity.
            if (result.camera_reference.Length == 0 &&
                _documents.layer_resource(composition, Value(settings, CompositeCgiShot.Plate, "").AsString()) is { } plate)
                result.camera_reference = Text(plate, "source_path");
        }
        if (frame.Overlay != null) result.InputInterpretation = frame.Overlay.Summary;
        return result;
    }

    private CompositeBuffer? PlaneDepth(Resource composition, Settings settings, double time)
    {
        string timingLayerId = Value(settings, "layer_id", "").AsString();
        var layer = _documents.layer_resource(composition, timingLayerId);
        if (timingLayerId.Length > 0 && (layer == null || layer.Get("kind").AsInt32() != (int)CompositeLayer.Kind.Video))
            return Fail("Reference Plane Depth needs a replacement footage timing layer.");
        var document = ResolveTracking(settings);
        if (document == null && layer != null && Value(settings, "tracking_path", "").AsString().Length == 0)
            document = ResolveTracking(Options(layer));
        if (document == null)
            return Fail(TrackingDependencyError(settings, "Reference Plane Depth needs a tracking project."));
        var lens = MotionTrackingWorkspace.Lens(document);
        var plane = document.calibration_plane;
        if (!ValidReferencePlane(document))
            return Fail($"Reference Plane Depth needs valid camera and surface calibration in “{document.title}”.");
        bool rectified = Value(settings, "rectified", false).AsBool();
        var rayLens = rectified ? new FootageCameraCalibration.Intrinsics(lens.VerticalFov, lens.Aspect, lens.Principal) : lens;
        double sourceTime = (layer == null ? time : TrackingTime(composition, layer, document, time))
            + Value(settings, "source_offset", 0.0).AsDouble();
        if (!double.IsFinite(sourceTime)) return Fail("Reference Plane Depth needs a finite source time.");
        double fps = TrackingFrameRate(document);
        var size = Canvas(composition);
        var pose = MotionTrackingWorkspace.CameraAt(document, sourceTime, 1.1 / fps, out double residual);
        Image planeRaster;
        if (pose is not { } worldCamera)
        {
            planeRaster = Image.CreateEmpty(size.X, size.Y, false, Image.Format.Rf);
        }
        else
        {
            if (!worldCamera.IsFinite() || Math.Abs(worldCamera.Basis.Determinant()) < 1e-8f)
                return Fail($"“{document.title}” has an invalid camera pose at {sourceTime:F3} s.");
            var planeInverse = plane.AffineInverse();
            var localCameraOrigin = planeInverse * worldCamera.Origin;
            var worldForward = -worldCamera.Basis.Z.Normalized();
            var half = document.calibration_size * .5f;
            var bytes = new byte[checked(size.X * size.Y * sizeof(float))];
            // Bound preview workers so a large composition does not consume
            // every CPU core while the user is editing.
            Parallel.For(0, size.Y, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(System.Environment.ProcessorCount / 2, 1, 2) }, y =>
            {
                var row = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(
                    bytes.AsSpan(y * size.X * sizeof(float), size.X * sizeof(float)));
                for (int x = 0; x < size.X; x++)
                {
                    var pixel = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
                    var worldDirection = FootageCameraCalibration.WorldRay(rayLens, worldCamera, pixel);
                    var localDirection = planeInverse.Basis * worldDirection;
                    if (!localDirection.IsFinite() || localDirection.Z == 0) continue;
                    float rayDistance = -localCameraOrigin.Z / localDirection.Z;
                    if (!KnownDepth(rayDistance)) continue;
                    var intersection = localCameraOrigin + localDirection * rayDistance;
                    if (Math.Abs(intersection.X) <= half.X && Math.Abs(intersection.Y) <= half.Y)
                    {
                        float viewDepth = rayDistance * worldDirection.Dot(worldForward);
                        if (KnownDepth(viewDepth)) row[x] = viewDepth;
                    }
                }
            });
            planeRaster = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, bytes);
        }
        var result = DepthBuffer(planeRaster, time, "reference_plane", document.footage);
        result.pixel_aspect_ratio = composition.Get("pixel_aspect_ratio").AsSingle();
        if (lens.HasDistortion) result.LensMapping = (lens, !rectified);
        result.depth_units = document.metric_scale_known ? "meters" : "relative";
        result.InputInterpretation = pose == null ? $"“{document.title}” has no solved camera at {sourceTime:F3} s." :
            $"{document.title} · Vertical FOV {lens.VerticalFov:F1}° · Lens center {lens.Principal.X:F3}, {lens.Principal.Y:F3}";
        if (pose != null && double.IsFinite(residual) && residual >= 0)
            result.InputInterpretation += $"\nCamera reprojection error {residual:P2}" + (residual >= .02 ? " · Review alignment" : "");
        return result;
    }

    internal static bool ValidReferencePlane(MotionTrackingDocument document) =>
        document.calibration_size.IsFinite() && document.calibration_size.X > 0 && document.calibration_size.Y > 0 &&
        document.calibration_plane.IsFinite() && Math.Abs(document.calibration_plane.Basis.Determinant()) >= 1e-8f &&
        FootageCameraCalibration.Valid(MotionTrackingWorkspace.Lens(document));

    private static Span<float> DepthPixelSpan(Image image)
        => DepthPixelSpan(image, out _);

    private static Span<float> DepthPixelSpan(Image image, out byte[] bytes)
    {
        using var copy = image.GetFormat() == Image.Format.Rf && !image.HasMipmaps() ? null : (Image)image.Duplicate();
        if (copy != null)
        {
            if (copy.HasMipmaps()) copy.ClearMipmaps();
            if (copy.GetFormat() != Image.Format.Rf) copy.Convert(Image.Format.Rf);
        }
        bytes = (copy ?? image).GetData();
        return System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan())
            [..checked(image.GetWidth() * image.GetHeight())];
    }

    private CompositeBuffer? DepthRangeMatte(CompositeBuffer depth, Settings settings)
    {
        if (depth.image is not { } input || input.IsEmpty() || depth.depth_convention != "view_z")
            return Fail("Depth Range Matte needs view-space depth.");
        float Setting(string key, float fallback)
        {
            float value = Value(settings, key, fallback).AsSingle();
            return float.IsFinite(value) ? Math.Max(0, value) : fallback;
        }
        float near = Setting("near", 0), far = Setting("far", 10);
        if (near > far) (near, far) = (far, near);
        float feather = Setting("feather", 0);
        bool invert = Value(settings, "invert", false).AsBool();
        var values = ValidDepthSpan(depth);
        var pixels = new byte[checked(values.Length * 4)];
        for (int i = 0; i < values.Length; i++)
        {
            float distance = values[i];
            if (distance <= 0 || !float.IsFinite(distance)) continue;
            float outside = Math.Max(near - distance, distance - far);
            float coverage = outside <= 0 ? 1 : feather > 0 ? 1 - Mathf.SmoothStep(0, feather, outside) : 0;
            if (invert) coverage = 1 - coverage;
            int at = i * 4;
            pixels[at] = pixels[at + 1] = pixels[at + 2] = 255;
            pixels[at + 3] = (byte)Mathf.RoundToInt(coverage * 255);
        }
        var matte = Image.CreateFromData(input.GetWidth(), input.GetHeight(), false, Image.Format.Rgba8, pixels);
        var result = Buffer(matte, depth.frame_time, "depth_range:" + depth.source_identity);
        result.channel_layout = "mask_coverage";
        result.pixel_aspect_ratio = depth.pixel_aspect_ratio;
        result.coordinate_domain = depth.coordinate_domain;
        result.LensMapping = depth.LensMapping;
        return result;
    }

    // Compare against the photographed receiver surface, not the virtual caster or reflected object.
    // The capture owns its single-channel receiver raster; this borrowed buffer does not dispose it.
    private CompositeBuffer? OccludeCatcher(Resource document, Settings settings, CompositeBuffer surface,
        CompositeSceneRenderHost.CaptureResult capture, CompositeBuffer? occluder)
    {
        if (occluder == null || capture.ReceiverDepth == null) return surface;
        try
        {
            string camera = Value(settings, "camera_reference", "").AsString().Trim();
            if (camera.Length == 0 && _documents.layer_resource(document,
                Value(settings, CompositeCgiShot.Plate, "").AsString()) is { } plate)
                camera = Text(plate, "source_path");
            using var receiver = DepthBuffer(capture.ReceiverDepth, surface.frame_time, "catcher_receiver", camera);
            receiver.pixel_aspect_ratio = surface.pixel_aspect_ratio;
            receiver.LensMapping = surface.LensMapping;
            using var comparison = new Settings
            {
                ["bias"] = Value(settings, "receiver_depth_bias", .05f),
                ["softness"] = Value(settings, "receiver_depth_softness", .02f),
                ["hide_unknown"] = false
            };
            return DepthCompare(document, surface, occluder, receiver, null, null, null, comparison, false);
        }
        finally { ReleaseBuffer(surface); }
    }

    private CompositeBuffer? DepthCompare(Resource document, CompositeBuffer image, CompositeBuffer depth, CompositeBuffer? foreground,
        CompositeBuffer? occlusionMask, CompositeBuffer? confidenceMask, CompositeBuffer? bypassMask, Settings settings, bool visibilityOnly)
    {
        if (image.image is not { } raster || raster.IsEmpty() || depth.image is not { } depthRaster ||
            depthRaster.IsEmpty() || foreground != null && (foreground.image == null || foreground.image.IsEmpty()))
            return Fail("Depth Compare needs a valid image and depth rasters.");
        if (depth.depth_convention != "view_z" || depth.depth_units != "meters" ||
            foreground != null && (foreground.depth_convention != "view_z" || foreground.depth_units != "meters"))
            return Fail("Depth Compare requires view-space depth in meters.");
        if (foreground != null && foreground.camera_reference != "" &&
            depth.camera_reference != "" && !SameDepthCamera(foreground.camera_reference, depth.camera_reference))
            return Fail($"Depth Compare inputs refer to different cameras ({foreground.camera_reference} and {depth.camera_reference}).");
        if (ConflictingLens(image, depth) || foreground != null &&
            (ConflictingLens(image, foreground) || ConflictingLens(depth, foreground)))
            return Fail("Depth Compare needs the image and both depth passes in the same lens coordinates.");
        foreach (var mask in new[] { occlusionMask, confidenceMask, bypassMask })
        {
            if (mask == null) continue;
            if (mask.image == null || mask.image.IsEmpty())
                return Fail("Depth Compare received an empty occlusion, confidence, or bypass image.");
            if (ConflictingLens(image, mask) || ConflictingLens(depth, mask) ||
                foreground != null && ConflictingLens(foreground, mask))
                return Fail("Depth Compare needs its masks in the same lens coordinates as the image and depth passes.");
        }
        var occlusion = occlusionMask?.image;
        var confidence = confidenceMask?.image;
        var bypass = bypassMask?.image;

        float constant = foreground == null ? Value(settings, "subject_depth", 3f).AsSingle() : 0;
        float softness = Value(settings, "softness", .02f).AsSingle();
        float bias = Value(settings, "bias", 0f).AsSingle();
        float minimumConfidence = confidence == null ? 0 : Value(settings, "minimum_confidence", 0f).AsSingle();
        if (!float.IsFinite(constant) || !float.IsFinite(softness) || !float.IsFinite(bias) ||
            !float.IsFinite(minimumConfidence))
            return Fail("Depth Compare needs finite depth, softness, bias, and minimum confidence.");
        constant = Math.Max(.00001f, constant);
        softness = Math.Max(0, softness);
        minimumConfidence = Coverage(minimumConfidence);

        var plate = ValidDepthSpan(depth);
        var subject = foreground == null ? Span<float>.Empty : ValidDepthSpan(foreground);
        var plateSize = depthRaster.GetSize();
        var subjectSize = foreground?.image?.GetSize() ?? Vector2I.One;
        var size = raster.GetSize();
        float[]? obscured = occlusion != null && !occlusion.IsEmpty()
            ? ReadTemporalCoverage(occlusion, occlusionMask?.alpha_association == "premultiplied") : null;
        float[]? trust = confidence != null && !confidence.IsEmpty()
            ? ReadTemporalCoverage(confidence, confidenceMask?.alpha_association == "premultiplied") : null;
        float[]? ignored = bypass != null
            ? ReadTemporalCoverage(bypass, bypassMask?.alpha_association == "premultiplied") : null;
        var occlusionSize = occlusion?.GetSize() ?? Vector2I.Zero;
        var confidenceSize = confidence?.GetSize() ?? Vector2I.Zero;
        var bypassSize = bypass?.GetSize() ?? Vector2I.Zero;
        float fallback = Value(settings, "hide_unknown", false).AsBool() ? 0 : 1;
        bool srgb = image.color_space == "srgb", premultiplied = image.alpha_association == "premultiplied";

        var bytes = visibilityOnly ? new byte[checked(size.X * size.Y * 16)] : TemporalPixels(raster);
        var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Vector4>(bytes);
        static int Sample(int coordinate, int extent, int sourceExtent, int offset, int taps) =>
            (int)((((long)coordinate * taps + offset) * 2 + 1) * sourceExtent / (extent * taps * 2L));
        static float SampleMatte(float[] values, Vector2I extent, double u, double v)
        {
            double x = Math.Clamp(u * extent.X - .5, 0, extent.X - 1);
            double y = Math.Clamp(v * extent.Y - .5, 0, extent.Y - 1);
            int left = (int)x, top = (int)y;
            int right = Math.Min(left + 1, extent.X - 1), bottom = Math.Min(top + 1, extent.Y - 1);
            float across = (float)(x - left), down = (float)(y - top);
            float upper = Mathf.Lerp(values[top * extent.X + left], values[top * extent.X + right], across);
            float lower = Mathf.Lerp(values[bottom * extent.X + left], values[bottom * extent.X + right], across);
            return Mathf.Lerp(upper, lower, down);
        }
        bool precise = SceneQuality(document) is CompositeSceneRenderHost.Quality.Detailed or CompositeSceneRenderHost.Quality.Final;
        int tapsX = precise && Math.Max(plateSize.X, subjectSize.X) > size.X ? 2 : 1;
        int tapsY = precise && Math.Max(plateSize.Y, subjectSize.Y) > size.Y ? 2 : 1;
        int taps = tapsX * tapsY;

        long unknownDepth = 0, lowConfidence = 0, rejectedConfidence = 0;
        for (int y = 0; y < size.Y; y++)
        {
            // Average visibility at depth edges without averaging depths of unrelated surfaces.
            for (int x = 0; x < size.X; x++)
            {
                float coverage = 0;
                for (int oy = 0; oy < tapsY; oy++)
                for (int ox = 0; ox < tapsX; ox++)
                {
                    int Index(Vector2I extent) => Sample(y, size.Y, extent.Y, oy, tapsY) * extent.X +
                        Sample(x, size.X, extent.X, ox, tapsX);
                    float plateDepth = plate[Index(plateSize)];
                    float objectDepth = foreground == null ? constant : subject[Index(subjectSize)];
                    float alpha = fallback;
                    if (KnownDepth(plateDepth) && KnownDepth(objectDepth))
                    {
                        float distance = plateDepth - objectDepth + bias;
                        float visible = softness > 1e-7f ? Mathf.SmoothStep(-softness, softness, distance) : distance >= 0 ? 1 : 0;
                        float certainty = trust == null ? 1 : trust[Index(confidenceSize)];
                        if (certainty < .5f) lowConfidence++;
                        if (certainty < minimumConfidence) rejectedConfidence++;
                        else alpha = Mathf.Lerp(fallback, visible, certainty);
                    }
                    else unknownDepth++;
                    if (ignored != null || obscured != null)
                    {
                        double u = (x + (ox + .5) / tapsX) / size.X;
                        double v = (y + (oy + .5) / tapsY) / size.Y;
                        if (ignored != null) alpha = Mathf.Lerp(alpha, 1, SampleMatte(ignored, bypassSize, u, v));
                        if (obscured != null) alpha *= 1 - SampleMatte(obscured, occlusionSize, u, v);
                    }
                    coverage += Coverage(alpha);
                }
                int index = y * size.X + x;
                if (visibilityOnly)
                {
                    float visibility = coverage / taps;
                    pixels[index] = new Vector4(visibility, visibility, visibility, 1);
                    continue;
                }
                var color = StraightLinear(pixels[index], srgb, premultiplied);
                color.W *= coverage / taps;
                pixels[index] = color;
            }
        }
        var result = ChannelResult(image, size, bytes, visibilityOnly ? "mask_coverage" : "RGBA");
        result.source_identity = (visibilityOnly ? "depth_visibility:" : "depth_compare:") + image.source_identity;
        result.LensMapping = image.LensMapping ?? depth.LensMapping ?? foreground?.LensMapping;
        double sampleCount = (double)size.X * size.Y * taps;
        if (unknownDepth + lowConfidence + rejectedConfidence > 0)
            result.InputInterpretation = $"Depth Compare · {unknownDepth / sampleCount:P1} unknown depth · " +
                $"{lowConfidence / sampleCount:P1} below 50% confidence · " +
                $"{rejectedConfidence / sampleCount:P1} rejected at minimum confidence {minimumConfidence:P0}.";
        double imageAspect = (double)size.X * image.pixel_aspect_ratio / size.Y;
        bool DifferentAspect(CompositeBuffer input, Vector2I extent)
        {
            double aspect = (double)extent.X * input.pixel_aspect_ratio / extent.Y;
            return imageAspect > 0 && aspect > 0 && Math.Abs(aspect / imageAspect - 1) > .01;
        }
        if (DifferentAspect(depth, plateSize) || foreground != null && DifferentAspect(foreground, subjectSize))
            result.InputInterpretation = (string.IsNullOrEmpty(result.InputInterpretation) ? "" : result.InputInterpretation + "\n") +
                "Depth Compare · Image and depth display aspect ratios differ. Check framing before using the result.";
        return result;
    }

}
