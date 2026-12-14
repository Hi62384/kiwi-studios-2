using Godot;
using System;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    private void StereoDepthDialog()
    {
        if (_work != null) return;
        var project = document;
        var dialog = new ConfirmationDialog { Title = "Stereo Depth", OkButtonText = "Estimate" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(365, 0) };
        dialog.AddChild(fields);
        var paths = new string[2];
        var presets = new[] { "", "" };
        void Source(int eye, string label)
        {
            var choose = new Button { Text = "Choose image…", TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
            Setting(fields, label, choose);
            choose.Pressed += () =>
            {
                var picker = new FileDialog
                {
                    Title = label, Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile
                };
                picker.AddFilter("*.png, *.jpg, *.jpeg, *.webp, *.exr", "Stereo image");
                dialog.AddChild(picker);
                picker.Canceled += picker.QueueFree;
                picker.FileSelected += path =>
                {
                    paths[eye] = path;
                    choose.Text = path.GetFile();
                    dialog.GetOkButton().Disabled = string.IsNullOrEmpty(paths[0]) || string.IsNullOrEmpty(paths[1]);
                    picker.QueueFree();
                };
                picker.PopupCentered(new Vector2I(640, 435));
            };
        }
        fields.AddChild(new Label { Text = "Use synchronized overlapping images with matching dimensions. For unrectified pairs, load each camera's lens calibration.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        Source(0, "Left image");
        Source(1, "Right image");
        var baseline = new SpinBox { MinValue = .001, MaxValue = 1000, Value = .065, Step = .001, Suffix = " m" };
        var focal = new SpinBox { MinValue = 0, MaxValue = 100000, Value = 0, Step = .1, Suffix = " px",
            TooltipText = "Horizontal focal length of the rectified left image, in pixels. Use 0 to reuse a rectilinear, distortion-free calibrated lens." };
        var disparity = new SpinBox { MinValue = 4, MaxValue = 128, Value = 64, Step = 1, Suffix = " px" };
        var uniqueness = new SpinBox { MinValue = .1, MaxValue = 4, Value = .7, Step = .05 };
        Setting(fields, "Baseline", baseline);
        Setting(fields, "Horizontal focal length", focal);
        Setting(fields, "Maximum disparity", disparity);
        Setting(fields, "Match uniqueness", uniqueness);
        var auto = new CheckButton { Text = "Estimate relative camera pose from images",
            TooltipText = "Requires a measured baseline and calibrated lenses; best for overlapping views with modest rotation." };
        fields.AddChild(auto);
        var lensFields = new VBoxContainer { Visible = false };
        fields.AddChild(lensFields);
        for (int eye = 0; eye < 2; eye++)
        {
            int index = eye;
            var choose = new Button { Text = "Choose lens preset…" };
            Setting(lensFields, eye == 0 ? "Left camera lens" : "Right camera lens", choose);
            choose.Pressed += () =>
            {
                var picker = new FileDialog { Title = "Choose camera calibration", Access = FileDialog.AccessEnum.Resources,
                    FileMode = FileDialog.FileModeEnum.OpenFile, Filters = new[] { "*.res, *.tres ; Lens presets" } };
                dialog.AddChild(picker);
                picker.Canceled += picker.QueueFree;
                picker.CloseRequested += picker.QueueFree;
                picker.FileSelected += path =>
                {
                    using var preset = ResourceLoader.Load<KiwiCameraCalibrationPreset>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                    if (preset != null && preset.IsValid())
                    {
                        presets[index] = path;
                        choose.Text = path.GetFile();
                    }
                    else { presets[index] = ""; choose.Text = "Choose valid lens preset…"; }
                    picker.QueueFree();
                };
                picker.PopupCenteredRatio(.65f);
            };
        }
        auto.Toggled += enabled =>
        {
            lensFields.Visible = enabled;
            focal.Editable = !enabled;
            dialog.ResetSize();
        };
        var calibrated = new Button { Text = "Use two calibrated footage frames…",
            Disabled = _video.Count == 0 || project.camera_samples.Count < 2 };
        fields.AddChild(calibrated);
        calibrated.Pressed += () =>
        {
            dialog.QueueFree();
            OpenCalibratedStereo();
        };
        dialog.GetOkButton().Disabled = true;
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (project == document)
                _ = EstimateStereo(paths[0], paths[1], baseline.Value, focal.Value, (int)disparity.Value,
                    (float)uniqueness.Value, auto.ButtonPressed, presets[0], presets[1]);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private async Task EstimateStereo(string leftPath, string rightPath, double baseline, double focalLength, int disparity, float uniqueness,
        bool estimatePose = false, string leftPreset = "", string rightPreset = "")
    {
        if (_work != null) return;
        var project = document;
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        try
        {
            var leftStamp = AlignedSourceStamp.Capture(leftPath);
            var rightStamp = AlignedSourceStamp.Capture(rightPath);
            var presetStamps = estimatePose && leftPreset.Length > 0 && rightPreset.Length > 0
                ? new[] { AlignedSourceStamp.Capture(leftPreset), AlignedSourceStamp.Capture(rightPreset) }
                : Array.Empty<AlignedSourceStamp>();
            bool CurrentSources()
            {
                if (!leftStamp.Current() || !rightStamp.Current()) return false;
                foreach (var stamp in presetStamps) if (!stamp.Current()) return false;
                return true;
            }
            using var left = Image.LoadFromFile(leftPath);
            using var right = Image.LoadFromFile(rightPath);
            if (left == null || right == null || left.IsEmpty() || right.IsEmpty() || left.GetSize() != right.GetSize())
            { _status.Text = "Choose two readable images with matching dimensions."; return; }
            var size = left.GetSize();
            if ((long)size.X * size.Y > FootageMonocularDepth.MaxRasterPixels)
            { _status.Text = "Use source images with at most four million pixels per image."; return; }
            FootageCameraCalibration.Intrinsics lens;
            FootageCameraCalibration.Intrinsics? peerLens = null;
            if (estimatePose)
            {
                using var lp = leftPreset.Length > 0
                    ? ResourceLoader.Load<KiwiCameraCalibrationPreset>(leftPreset, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
                using var rp = rightPreset.Length > 0
                    ? ResourceLoader.Load<KiwiCameraCalibrationPreset>(rightPreset, cacheMode: ResourceLoader.CacheMode.Ignore) : null;
                if (lp == null || rp == null || !lp.IsValid() || !rp.IsValid() ||
                    !lp.MatchesFrame(size, 1) || !rp.MatchesFrame(size, 1))
                { _status.Text = "Choose compatible lens presets for both source images."; return; }
                lens = lp.Lens;
                peerLens = rp.Lens;
                double scale = Math.Min(1, 512.0 / Math.Max(size.X, size.Y));
                size = new Vector2I((int)Math.Round(size.X * scale), (int)Math.Round(size.Y * scale));
                left.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
                right.Resize(size.X, size.Y, Image.Interpolation.Bilinear);
            }
            else if ((long)size.X * size.Y > 1_200_000)
            { _status.Text = "Use a rectified pair with at most 1.2 million pixels per image."; return; }
            else if (focalLength <= 0)
            {
                if (project.camera_samples.Count == 0 || !FootageCameraCalibration.Valid(Lens(project)) ||
                    Lens(project).HasDistortion)
                { _status.Text = "Enter the rectified horizontal focal length, or use a distortion-free rectified calibration."; return; }
                lens = Lens(project);
                focalLength = StereoDepth.HorizontalFocal(lens, size);
            }
            else
            {
                // Explicit focal length assumes square rectified pixels and
                // a centered principal point; the calibrated mode preserves
                // unequal focal lengths and an off-center principal point.
                lens = new FootageCameraCalibration.Intrinsics(2 * Math.Atan(size.Y / (2 * focalLength)) * (180 / Math.PI),
                    size.X / (double)size.Y, Vector2.One * .5f);
            }
            if (!FootageCameraCalibration.Valid(lens))
            { _status.Text = "The rectified focal length is outside the supported camera range."; return; }
            if (left.HasMipmaps()) left.ClearMipmaps();
            if (right.HasMipmaps()) right.ClearMipmaps();
            left.Convert(Image.Format.L8);
            right.Convert(Image.Format.L8);
            byte[] first = left.GetData(), second = right.GetData();
            _status.Text = estimatePose ? "Matching calibrated features and solving the relative camera pose…" : "Matching stereo views…";
            var (depth, pairFit) = await Task.Run(() =>
            {
                if (peerLens is not { } other)
                    return (StereoDepth.Estimate(first, second, size, focalLength, baseline, disparity,
                        uniqueness, operation.Token), (FootageStereoPairCalibration.Fit?)null);
                var fit = FootageStereoPairCalibration.Estimate(first, second, size, lens, other, baseline, operation.Token);
                if (fit == null) return ((StereoDepth.Result?)null, fit);
                var rectifiedDepth = FootageStereoRectification.Estimate(new FootageDepthSweep.View(Transform3D.Identity, first),
                    new FootageDepthSweep.View(fit.RightCamera, second), size, lens, other, disparity, uniqueness, operation.Token);
                return (rectifiedDepth, fit);
            }, operation.Token);
            if (project != document || _work != operation || !IsInsideTree() || signature != ReconstructionSource(project) ||
                !CurrentSources()) return;
            if (estimatePose && pairFit == null)
            { _status.Text = "No reliable relative camera pose. Check lens presets, overlap and static features at different depths."; return; }
            if (depth == null || depth.ValidPixels == 0)
            { _status.Text = "No reliable disparities found. Check rectification, baseline, and the search range."; return; }
            var channels = new float[depth.Depth.Length * 3];
            for (int i = 0; i < depth.Depth.Length; i++)
            {
                channels[i * 3] = depth.Depth[i];
                channels[i * 3 + 1] = depth.Confidence[i] / 255f;
            }
            using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbf, FootageMonocularDepth.ToBytes(channels));
            if (pairFit != null)
                _status.Text = $"Relative pose: {pairFit.Inliers}/{pairFit.Matches} feature matches · {pairFit.ReprojectionRms:F2}px RMS · left-camera local frame";
            await SaveDepthMap(project, operation, image, estimatePose ? "Calibrated Image Pair Depth" : "Stereo Depth",
                (double)depth.ValidPixels / depth.Depth.Length, KiwiFootageDepthMap.Method.Stereo, 0,
                Transform3D.Identity, lens, leftPath, confidence: true, secondaryImage: rightPath,
                expectedSource: signature, secondaryTime: 0,
                secondaryCamera: pairFit?.RightCamera ?? new Transform3D(Basis.Identity, Vector3.Right * (float)baseline),
                externalSourcesCurrent: CurrentSources, secondaryLens: peerLens ?? lens, localPairFrame: true,
                pairInliers: pairFit?.Inliers ?? 0, pairRms: pairFit?.ReprojectionRms ?? 0, pairPoseEstimated: estimatePose);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; Refresh(); }
        }
    }
}
