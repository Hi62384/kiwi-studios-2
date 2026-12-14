using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private void ExportData()
    {
        if (document.tracks.Count + document.planar_samples.Count + document.object_samples.Count + document.object_tracks.Count +
            document.camera_samples.Count == 0) return;
        var project = document;
        var dialog = new FileDialog
        {
            Title = "Export tracking data", FileMode = FileDialog.FileModeEnum.SaveFile, Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { "*.json ; Complete tracking data", "*.csv ; Point coordinates" }, CurrentFile = "tracking.json"
        };
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.FileSelected += destination =>
        {
            try
            {
                bool csv = destination.GetExtension().Equals("csv", StringComparison.OrdinalIgnoreCase);
                string data = csv ? ExportPoints(project) : ExportTrackingJson(project);
                using var output = Godot.FileAccess.Open(destination, Godot.FileAccess.ModeFlags.Write);
                if (output == null)
                    _status.Text = "Could not open the destination for tracking data.";
                else
                {
                    output.StoreString(data);
                    output.Flush();
                    _status.Text = output.GetError() == Error.Ok ? "Tracking data saved." : "Could not write tracking data.";
                }
            }
            catch (ArgumentException) { _status.Text = "The tracking project contains invalid coordinate values."; }
            finally { dialog.QueueFree(); }
        };
        dialog.PopupCenteredRatio(.6f);
    }

    internal static string ExportPoints(MotionTrackingDocument project)
    {
        var data = new StringBuilder().AppendLine("track,time,x,y,confidence,manual,lost,identity_uncertain,estimated,fb_analysis_px");
        foreach (var track in project.tracks)
            foreach (var sample in ReadSamples(track))
                data.AppendFormat(CultureInfo.InvariantCulture, "{0},{1:R},{2:R},{3:R},{4:R},{5},{6},{7},{8},{9:R}{10}",
                    track["id"].AsString(), sample.Time, sample.Point.X, sample.Point.Y, sample.Quality,
                    sample.Manual ? 1 : 0, sample.Lost ? 1 : 0, sample.Uncertain ? 1 : 0,
                    sample.Estimated ? 1 : 0, sample.ForwardBackwardError, System.Environment.NewLine);
        return data.ToString();
    }

    internal static string ExportTrackingJson(MotionTrackingDocument project)
    {
        static float[] Point(Vector2 point) => new[] { point.X, point.Y };
        static float[] Point3(Vector3 point) => new[] { point.X, point.Y, point.Z };
        static float[][] Rect(Rect2 bounds) => new[] { Point(bounds.Position), Point(bounds.Size) };
        static bool Valid(Settings row) => row.GetValueOrDefault("valid", true).AsBool();
        object ObjectTrack(MotionObjectTrack? track) => new
        {
            id = track?.id ?? "", title = track?.title ?? "Object",
            smoothing_source_id = track?.smoothing_source_id ?? "",
            smoothing_radius = track?.smoothing_radius ?? 1, smoothing_strength = track?.smoothing_strength ?? .35,
            smoothing_limit = track?.smoothing_limit ?? .05, smoothing_min_confidence = track?.smoothing_min_confidence ?? .2,
            region = Rect(track?.region ?? project.object_region), reference_time = track?.reference_time ?? project.object_reference_time,
            model = ObjectModels[Math.Clamp(track?.model ?? project.object_model, 0, ObjectModels.Length - 1)],
            samples = (track?.samples ?? project.object_samples).Select(row => new
            {
                time = row["time"].AsDouble(), valid = Valid(row),
                matrix = Valid(row) ? row["matrix"].AsFloat64Array() : null,
                position = Valid(row) ? Point(row.TryGetValue("position", out var position) && position.VariantType == Variant.Type.Vector2
                    ? position.AsVector2()
                    : FootagePlanarSolver.Map(row["matrix"].AsFloat64Array(), (track?.region ?? project.object_region).GetCenter())) : null,
                bounds = Valid(row) ? Rect(row.GetValueOrDefault("bounds", new Rect2()).AsRect2()) : null,
                scale = Valid(row) ? Point(row.GetValueOrDefault("scale", Vector2.One).AsVector2()) : null,
                rotation_radians = Valid(row) ? row.GetValueOrDefault("rotation", 0.0).AsDouble() : (double?)null,
                method = row.GetValueOrDefault("method", "").AsString(),
                confidence = row.GetValueOrDefault("confidence", 0.0).AsDouble(), manual = row.GetValueOrDefault("manual", false).AsBool(),
                identity_uncertain = row.GetValueOrDefault("identity_uncertain", false).AsBool(),
                smoothed = row.GetValueOrDefault("smoothed", false).AsBool(),
                confidence_basis = row.GetValueOrDefault("smoothed", false).AsBool() ? "original_observation" : "current_observation"
            })
        };
        return JsonSerializer.Serialize(new
        {
            version = 1,
            footage = project.footage,
            image_space = "normalized_top_left",
            time_unit = "seconds",
            feature_region = project.feature_region.HasArea() ? Rect(project.feature_region) : null,
            camera_exclusion_regions = project.camera_exclusion_regions.Select(Rect),
            point_tracks = project.tracks.Select(track => new
            {
                id = track["id"].AsString(), title = track.GetValueOrDefault("title", "Point").AsString(),
                use_for_camera = IsStaticTrack(track),
                body_group = track.GetValueOrDefault("body_group", "").AsString(),
                body_joint = track.GetValueOrDefault("body_joint", -1).AsInt32(),
                face_group = track.GetValueOrDefault("face_group", "").AsString(),
                face_joint = track.GetValueOrDefault("face_joint", -1).AsInt32(),
                body_session = track.GetValueOrDefault("body_session", "").AsString(),
                derived_from_track = track.GetValueOrDefault("derived_from_track", "").AsString(),
                score_basis = track.GetValueOrDefault("smoothing_strength", 0d).AsDouble() > 0 ? "original_observation" : "current_observation",
                samples = ReadSamples(track).Select(sample => new { time = sample.Time, point = Point(sample.Point),
                    confidence = sample.Quality, manual = sample.Manual, lost = sample.Lost, identity_uncertain = sample.Uncertain,
                    estimated = sample.Estimated, fb_analysis_px = float.IsFinite(sample.ForwardBackwardError) && sample.ForwardBackwardError >= 0
                        ? (float?)sample.ForwardBackwardError : null })
            }),
            face_geometry = FaceGeometry(project),
            body_skeletons = BodySkeletonExport(project),
            face_expressions = project.tracks.Where(track => track.ContainsKey("face_expressions"))
                .Select(track => FaceExpressionCurves.Export(track, project.shot_cuts, project.source_frame_rate)),
            face_head_orientation = project.tracks.Where(track => track.ContainsKey("head_pose")).Select(track => new
            {
                face_id = track.GetValueOrDefault("face_group", "").AsString(),
                title = track.GetValueOrDefault("face_title", "Face").AsString(),
                anchor_track = track["id"].AsString(),
                space = "camera_relative",
                model = "OpenVINO head pose",
                samples = track["head_pose"].AsGodotArray<Settings>().Select(row => new
                {
                    time = row["time"].AsDouble(),
                    yaw_pitch_roll_degrees = row["angles"].VariantType == Variant.Type.Vector3
                        ? Point3(row["angles"].AsVector3()) : null
                })
            }),
            plane = new
            {
                region = Rect(project.planar_reference),
                smoothing = project.planar_original_samples.Count > 0 && project.planar_smoothing_settings.Count > 0 ? new
                {
                    radius = project.planar_smoothing_settings.GetValueOrDefault("radius", 1).AsInt32(),
                    strength = project.planar_smoothing_settings.GetValueOrDefault("strength", .35).AsDouble(),
                    maximum_corner_movement = project.planar_smoothing_settings.GetValueOrDefault("limit", .05).AsDouble()
                } : null,
                samples = project.planar_samples.Select(row => new { time = row["time"].AsDouble(),
                    valid = Valid(row), matrix = Valid(row) ? row["matrix"].AsFloat64Array() : null,
                    inliers = row.GetValueOrDefault("inliers", 0).AsInt32(),
                    rms = Valid(row) ? row.GetValueOrDefault("rms", 0.0).AsDouble() : (double?)null,
                    smoothed = row.GetValueOrDefault("smoothed", false).AsBool(),
                    rms_basis = row.GetValueOrDefault("smoothed", false).AsBool() ? "original_solve" : "current_solve" })
            },
            object_tracks = project.object_tracks.Count > 0 ? project.object_tracks.Select(ObjectTrack).ToArray() :
                project.object_region.HasArea() ? new[] { ObjectTrack(null) } : Array.Empty<object>(),
            camera = new
            {
                vertical_fov_degrees = project.camera_fov, aspect = project.camera_aspect,
                projection = Lens(project).Model.ToString(),
                units = project.metric_scale_known ? "meters" : "relative",
                principal = Point(project.camera_principal), radial = Point(project.camera_radial),
                tangential = Point(project.camera_tangential),
                reference_surface_size = Point(project.calibration_size),
                smoothing = project.camera_original_samples.Count > 0 && project.camera_smoothing_settings.Count > 0 ? new
                {
                    radius = project.camera_smoothing_settings.GetValueOrDefault("radius", 1).AsInt32(),
                    strength = project.camera_smoothing_settings.GetValueOrDefault("strength", .35).AsDouble(),
                    maximum_translation = project.camera_smoothing_settings.GetValueOrDefault("distance", .5).AsDouble(),
                    maximum_rotation_degrees = project.camera_smoothing_settings.GetValueOrDefault("angle", 20).AsDouble(),
                    maximum_source_error = project.camera_smoothing_settings.GetValueOrDefault("error", 0).AsDouble()
                } : null,
                samples = project.camera_samples.Select(row =>
                {
                    var pose = row["pose"].AsTransform3D();
                    return new { time = row["time"].AsDouble(), origin = Point3(pose.Origin),
                        basis_columns = new[] { Point3(pose.Basis.X), Point3(pose.Basis.Y), Point3(pose.Basis.Z) },
                        error = row.GetValueOrDefault("error", 0.0).AsDouble(),
                        smoothed = row.GetValueOrDefault("smoothed", false).AsBool(),
                        error_basis = row.GetValueOrDefault("smoothed", false).AsBool() ? "original_solve" : "current_solve" };
                })
            },
            reconstructed_points = project.reconstructed_points.Select(row => new
            {
                track_id = row.GetValueOrDefault("track_id", "").AsString(), title = row.GetValueOrDefault("title", "").AsString(),
                position = Point3(row["position"].AsVector3()), inliers = row.GetValueOrDefault("inliers", 0).AsInt32(),
                error = row.GetValueOrDefault("error", 0.0).AsDouble()
            })
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    // Stable COCO joint names and track IDs are the mapping adapter for
    // rigs and external animation tools. These remain measured 2D landmarks,
    // not inferred world-space bone rotations or metric skeletons.
    private static IEnumerable<object> BodySkeletonExport(MotionTrackingDocument project)
    {
        foreach (var group in project.tracks.Where(track => track.GetValueOrDefault("body_group", "").AsString().Length > 0)
            .GroupBy(track => track.GetValueOrDefault("body_group", "").AsString()))
        {
            var joints = group.Where(track => track.GetValueOrDefault("body_joint", -1).AsInt32() is >= 0 and < 17)
                .GroupBy(track => track["body_joint"].AsInt32()).ToDictionary(g => g.Key, g => g.First());
            yield return new
            {
                body_id = group.Key, topology = "COCO_17", space = "normalized_image_2d",
                joints = Enumerable.Range(0, FootageBodyLandmarks.Names.Length).Select(i => new
                {
                    index = i, name = FootageBodyLandmarks.Names[i],
                    track_id = joints.TryGetValue(i, out var track) ? track["id"].AsString() : null
                }),
                connections = FootageBodyLandmarks.Bones.Select(edge => new[] { edge.Start, edge.End })
            };
        }
    }

    private static IEnumerable<object> FaceGeometry(MotionTrackingDocument project)
    {
        var sourceSize = project.source_frame_size;
        double aspect = sourceSize.X > 0 && sourceSize.Y > 0 ? sourceSize.X / (double)sourceSize.Y : project.camera_aspect;
        if (!double.IsFinite(aspect) || aspect is <= 0 or > 1000) aspect = 1;
        var groups = project.tracks.Where(track => track.GetValueOrDefault("face_group", "").AsString().Length > 0)
            .GroupBy(track => track.GetValueOrDefault("face_group", "").AsString());
        foreach (var group in groups)
        {
            var tracks = group.GroupBy(track => track.GetValueOrDefault("face_joint", -1).AsInt32())
                .ToDictionary(rows => rows.Key, rows => rows.First());
            int[] required = { 0, 1, 2, 3, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17 };
            var points = new Dictionary<int, Sample[]>();
            foreach (int joint in required)
                if (tracks.TryGetValue(joint, out var track))
                    points[joint] = ReadSamples(track).Where(row => double.IsFinite(row.Time)).OrderBy(row => row.Time).ToArray();
            static Sample? At(Sample[] series, double time)
            {
                int low = 0, high = series.Length;
                while (low < high) { int middle = low + (high - low) / 2; if (series[middle].Time < time) low = middle + 1; else high = middle; }
                Sample? closest = null;
                if (low < series.Length) closest = series[low];
                if (low > 0 && (closest == null || Math.Abs(series[low - 1].Time - time) < Math.Abs(closest.Value.Time - time))) closest = series[low - 1];
                return closest is { } found && Math.Abs(found.Time - time) <= 1e-5 ? found : null;
            }
            var rows = new List<object>();
            var times = points.Values.SelectMany(series => series.Select(row => row.Time)).OrderBy(time => time);
            double lastTime = double.NegativeInfinity;
            foreach (double time in times)
            {
                if (time - lastTime <= 1e-5) continue;
                lastTime = time;
                var coordinates = new Dictionary<int, Vector2>();
                foreach (int joint in required)
                    if (points.TryGetValue(joint, out var series) && At(series, time) is { } point &&
                        point.Observed)
                    {
                        var scaled = point.Point * new Vector2((float)aspect, 1);
                        if (scaled.IsFinite()) coordinates[joint] = scaled;
                    }
                float? aperture = null, width = null, leftBrow = null, rightBrow = null, mouthHeight = null, eyeRoll = null;
                static float? Finite(float value) => float.IsFinite(value) ? value : null;
                bool Has(params int[] ids) => ids.All(coordinates.ContainsKey);
                float mouthWidth = Has(8, 9) ? coordinates[8].DistanceTo(coordinates[9]) : 0;
                if (mouthWidth > .000001f && float.IsFinite(mouthWidth) && Has(10, 11))
                    aperture = Finite(coordinates[10].DistanceTo(coordinates[11]) / mouthWidth);
                Vector2? Eye(int first, int second)
                {
                    bool a = coordinates.TryGetValue(first, out var firstPoint), b = coordinates.TryGetValue(second, out var secondPoint);
                    return a && b ? (firstPoint + secondPoint) / 2 : a ? firstPoint : b ? secondPoint : null;
                }
                if (Eye(0, 1) is { } leftEye && Eye(2, 3) is { } rightEye)
                {
                    Vector2 eyeLine = rightEye - leftEye;
                    float eyeDistance = eyeLine.Length();
                    if (eyeDistance > .000001f && float.IsFinite(eyeDistance))
                    {
                        eyeRoll = Finite(Mathf.Wrap(Mathf.RadToDeg(eyeLine.Angle()), -90, 90));
                        Vector2 up = new Vector2(eyeLine.Y, -eyeLine.X).Normalized();
                        if (up.Y > 0) up = -up;
                        if (mouthWidth > .000001f && float.IsFinite(mouthWidth)) width = Finite(mouthWidth / eyeDistance);
                        if (Has(12, 13, 14)) leftBrow = Finite((((coordinates[12] + coordinates[13] + coordinates[14]) / 3) - leftEye).Dot(up) / eyeDistance);
                        if (Has(15, 16, 17)) rightBrow = Finite((((coordinates[15] + coordinates[16] + coordinates[17]) / 3) - rightEye).Dot(up) / eyeDistance);
                        if (Has(8, 9, 10, 11))
                            mouthHeight = Finite((((coordinates[8] + coordinates[9]) / 2) - (coordinates[10] + coordinates[11]) / 2).Dot(up) / eyeDistance);
                    }
                }
                bool valid = aperture.HasValue || width.HasValue || leftBrow.HasValue || rightBrow.HasValue || mouthHeight.HasValue || eyeRoll.HasValue;
                bool partialEyes = !Has(0, 1, 2, 3) && (coordinates.ContainsKey(0) || coordinates.ContainsKey(1)) &&
                    (coordinates.ContainsKey(2) || coordinates.ContainsKey(3));
                rows.Add(new { time, valid, partial_eye_landmarks = partialEyes, mouth_opening_ratio = aperture, mouth_width_over_eye_distance = width,
                    left_brow_height_over_eye_distance = leftBrow, right_brow_height_over_eye_distance = rightBrow,
                    mouth_corner_height_over_eye_distance = mouthHeight, eye_line_roll_degrees = eyeRoll });
            }
            yield return new { face_id = group.Key, title = group.First().GetValueOrDefault("face_title", "Face").AsString(),
                description = "Landmark geometry ratios, not emotion or calibrated expression coefficients.",
                image_aspect_used = aspect, samples = rows };
        }
    }
}
