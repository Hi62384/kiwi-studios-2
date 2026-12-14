using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    // Turn an independently measured, stable camera-Z observation into a
    // metric world point. Do not place anchors on depth discontinuities,
    // invalid pixels, or low-confidence reconstructed regions.
    internal static bool MetricDepthAnchor(KiwiFootageDepthMap asset, Vector2 pixel, out Vector3 world)
    {
        world = default;
        if (!asset.IsUsable || !asset.HasAlignedCamera || asset.DepthUnits != 1 ||
            asset.SourceMethod == KiwiFootageDepthMap.Method.Monocular || !pixel.IsFinite() ||
            pixel.X <= 0 || pixel.X >= 1 || pixel.Y <= 0 || pixel.Y >= 1 ||
            asset.Samples is not { } image) return false;
        int x = (int)(pixel.X * image.GetWidth()), y = (int)(pixel.Y * image.GetHeight());
        if (x <= 0 || x >= image.GetWidth() - 1 || y <= 0 || y >= image.GetHeight() - 1) return false;
        Span<float> depths = stackalloc float[9];
        int index = 0;
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
        {
            var sample = image.GetPixel(x + dx, y + dy);
            if (!float.IsFinite(sample.R) || sample.R <= .00001f ||
                asset.HasConfidence && (!float.IsFinite(sample.G) || sample.G < .35f)) return false;
            depths[index++] = sample.R;
        }
        depths.Sort();
        float z = depths[4];
        if (depths[8] - depths[0] > Math.Max(.04f, .035f * z)) return false;
        var lens = asset.Lens;
        var focal = new Vector2((float)lens.Fx, (float)lens.Fy);
        var ray = (FootageCameraCalibration.Undistort(lens, pixel) - lens.Principal) / focal;
        if (!ray.IsFinite()) return false;
        world = asset.CameraPose * new Vector3(ray.X * z, -ray.Y * z, -z);
        return world.IsFinite();
    }

    // This is an explicit replacement of the camera/3D-point solve, not
    // an implicit change to an existing shot's coordinate system. The
    // caller can snapshot/undo it. The authored 2D tracks remain intact.
    internal static bool SeedMetricDepthCamera(MotionTrackingDocument project, KiwiFootageDepthMap asset,
        double frameTolerance, out string error)
    {
        error = "";
        if (!asset.IsUsable || !asset.HasAlignedCamera || asset.DepthUnits != 1 ||
            asset.SourceMethod == KiwiFootageDepthMap.Method.Monocular)
        {
            error = "Choose an aligned, measured metric depth asset, not a relative or learned depth estimate.";
            return false;
        }
        if (!CompositeFootageRelink.SameSource(asset.FootagePath, project.footage) ||
            project.source_duration > 0 && asset.SourceTime >= project.source_duration)
        {
            error = "The depth observation must belong to this source footage and a valid source time.";
            return false;
        }
        if (!double.IsFinite(frameTolerance) || frameTolerance < 0)
        {
            error = "Invalid reference-frame tolerance.";
            return false;
        }
        var anchors = new List<(string Id, string Name, Vector2 Pixel, Vector3 World)>();
        foreach (var track in project.tracks.Where(IsStaticTrack).DistinctBy(t => t.GetValueOrDefault("id", "").AsString()).Take(128))
        {
            string id = track.GetValueOrDefault("id", "").AsString();
            if (id.Length == 0) continue;
            var samples = ReadCameraSamples(project, track).Where(s => double.IsFinite(s.Time)).OrderBy(s => s.Time).ToArray();
            int nearest = Nearest(samples, asset.SourceTime, frameTolerance);
            if (nearest < 0 || !samples[nearest].Observed ||
                !FootageShotCuts.SameShot(project.shot_cuts, samples[nearest].Time, asset.SourceTime) ||
                !MetricDepthAnchor(asset, samples[nearest].Point, out var world)) continue;
            anchors.Add((id, track.GetValueOrDefault("title", "Feature").AsString(), samples[nearest].Point, world));
        }
        if (anchors.Count < 6)
        {
            error = "At least six observed static point tracks on valid, locally stable metric depth are needed at the measured frame.";
            return false;
        }
        Vector2 mean = Vector2.Zero;
        foreach (var anchor in anchors) mean += anchor.Pixel;
        mean /= anchors.Count;
        double xx = 0, yy = 0, xy = 0;
        foreach (var anchor in anchors)
        {
            var p = anchor.Pixel - mean;
            xx += p.X * p.X; yy += p.Y * p.Y; xy += p.X * p.Y;
        }
        double minor = (xx + yy - Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy)) / (2 * anchors.Count);
        if (!double.IsFinite(minor) || minor < .001)
        {
            error = "Measured anchors are too clustered or collinear. Track points distributed over the image.";
            return false;
        }

        StoreLens(project, asset.Lens);
        project.metric_scale_known = true;
        project.calibration_plane = Transform3D.Identity;
        project.calibration_size = Vector2.Zero;
        project.calibration_report = new Settings();
        project.camera_samples.Clear();
        project.camera_original_samples.Clear();
        project.camera_original_points.Clear();
        project.camera_smoothing_settings = new Settings();
        project.reconstructed_points.Clear();
        project.camera_samples.Add(new Settings
        {
            ["time"] = asset.SourceTime, ["pose"] = asset.CameraPose, ["anchor"] = true,
            ["inliers"] = anchors.Count, ["depth_anchor"] = true
        });
        foreach (var anchor in anchors)
            project.reconstructed_points.Add(new Settings
            {
                ["track_id"] = anchor.Id, ["title"] = anchor.Name, ["position"] = anchor.World,
                ["inliers"] = 1, ["error"] = 0.0, ["depth_anchor"] = true
            });
        return true;
    }

    private void OpenMetricDepthCamera()
    {
        if (_work != null) return;
        var project = document;
        var picker = new FileDialog
        {
            Title = "Anchor camera from measured metric depth", Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Filters = new[] { "*.res, *.tres ; Aligned metric depth resource" }
        };
        AddChild(picker);
        picker.Canceled += picker.QueueFree;
        picker.CloseRequested += picker.QueueFree;
        picker.FileSelected += path =>
        {
            picker.QueueFree();
            if (_work != null || document != project) return;
            var confirm = new ConfirmationDialog
            {
                Title = "Replace camera solve from measured depth?",
                OkButtonText = "Anchor camera",
                DialogText = "Use the selected depth frame's calibrated camera and static point tracks to establish metric 3D anchors. The existing camera solution and reconstructed points are replaced; the 2D tracks remain editable. Undo restores the previous solve. Use Extend camera track to solve the other recorded frames."
            };
            AddChild(confirm);
            confirm.Canceled += confirm.QueueFree;
            confirm.CloseRequested += confirm.QueueFree;
            confirm.Confirmed += () =>
            {
                confirm.QueueFree();
                if (_work != null || document != project) return;
                using var asset = CompositeDepthSequence.Load(CompositingEvaluator.ResolveDepthPath(path));
                if (asset == null)
                {
                    _status.Text = "Choose a valid aligned metric Kiwi depth resource.";
                    return;
                }
                var before = project.Snapshot();
                if (!SeedMetricDepthCamera(project, asset, .49 / FrameRate(), out string error))
                {
                    before.Dispose();
                    _status.Text = error;
                    return;
                }
                _status.Text = $"Metric camera anchor at {asset.SourceTime:F3} s · {project.reconstructed_points.Count} measured points. Extend the camera track.";
                Commit(before, true);
                Refresh();
            };
            confirm.PopupCentered(new Vector2I(620, 240));
        };
        picker.PopupCenteredRatio(.75f);
    }
}
