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
        fields.AddChild(new Label { Text = "Use synchronized rectified images with matching dimensions and principal points.",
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
            if (project == document) _ = EstimateStereo(paths[0], paths[1], baseline.Value, focal.Value, (int)disparity.Value, (float)uniqueness.Value);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private async Task EstimateStereo(string leftPath, string rightPath, double baseline, double focalLength, int disparity, float uniqueness)
    {
        if (_work != null) return;
        var project = document;
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        try
        {
            using var left = Image.LoadFromFile(leftPath);
            using var right = Image.LoadFromFile(rightPath);
            if (left == null || right == null || left.IsEmpty() || right.IsEmpty() || left.GetSize() != right.GetSize())
            { _status.Text = "Choose two readable images with matching dimensions."; return; }
            var size = left.GetSize();
            if ((long)size.X * size.Y > 1_200_000)
            { _status.Text = "Use a rectified pair with at most 1.2 million pixels per image."; return; }
            FootageCameraCalibration.Intrinsics lens;
            if (focalLength <= 0)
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
            _status.Text = "Matching stereo views…";
            var depth = await Task.Run(() => StereoDepth.Estimate(first, second, size, focalLength, baseline, disparity,
                uniqueness, operation.Token), operation.Token);
            if (project != document || _work != operation || !IsInsideTree()) return;
            if (depth == null || depth.ValidPixels == 0)
            { _status.Text = "No reliable disparities found. Check rectification, baseline, and the search range."; return; }
            var channels = new float[depth.Depth.Length * 3];
            for (int i = 0; i < depth.Depth.Length; i++)
            {
                channels[i * 3] = depth.Depth[i];
                channels[i * 3 + 1] = depth.Confidence[i] / 255f;
            }
            using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbf, FootageMonocularDepth.ToBytes(channels));
            await SaveDepthMap(project, operation, image, "Stereo Depth", (double)depth.ValidPixels / depth.Depth.Length,
                KiwiFootageDepthMap.Method.Stereo, 0, null, lens, leftPath, confidence: true, secondaryImage: rightPath);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; Refresh(); }
        }
    }
}
