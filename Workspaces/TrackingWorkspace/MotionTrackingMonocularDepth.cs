using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{


    private void OpenMonocularDepth()
    {
        if (_video.Count == 0) { _status.Text = FootageStatus(); return; }
        if (_work != null) return;
        var project = document;
        string modelPath = TrackingLocalModels.Resolve("depth");
        double time = project.cursor;
        var dialog = new ConfirmationDialog { Name = "MonocularDepth", Title = "Estimate Relative Depth", OkButtonText = "Preview depth" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(370, 0) };
        dialog.AddChild(form);
        form.AddChild(new Label { Text = $"Frame at {time:F3} s · Approximate single-frame depth" });
        var model = new Button { Text = modelPath.Length == 0 ? "Choose Depth Anything ONNX model…" : modelPath.GetFile() };
        form.AddChild(model);
        dialog.GetOkButton().Disabled = modelPath.Length == 0;
        model.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose a relative Depth Anything ONNX model",
                Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile,
                Filters = new[] { "*.onnx ; Local model" } };
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.CloseRequested += picker.QueueFree;
            picker.FileSelected += path =>
            {
                modelPath = path;
                model.Text = path.GetFile();
                dialog.GetOkButton().Disabled = false;
                picker.QueueFree();
            };
            picker.PopupCenteredRatio(.65f);
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (project == document && modelPath.Length != 0)
            {
                TrackingLocalModels.Remember("depth", modelPath);
                _ = AnalyzeMonocularDepth(project, time, modelPath);
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private async Task AnalyzeMonocularDepth(MotionTrackingDocument project, double time, string model)
    {
        if (_work != null || document != project) return;
        if (_video.Count == 0) { _status.Text = "The footage stream could not be read."; return; }
        var size = DecodeDimensions();
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        try
        {
            _playing = false;
            _play.Text = "Play";
            Refresh();
            _status.Text = "Estimating relative depth with the local model…";
            string decoder = ActorVideo.executable("ffmpeg"), probe = ActorVideo.executable("ffprobe");
            string path = ProjectSettings.GlobalizePath(project.footage);
            var footageStamp = AlignedSourceStamp.Capture(path);
            var modelStamp = AlignedSourceStamp.Capture(model);
            bool CurrentSources() => footageStamp.Current() && modelStamp.Current();
            var result = await Task.Run(async () =>
            {
                using var decode = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                decode.CancelAfter(TimeSpan.FromSeconds(30));
                var index = await CompositeFootageDecoder.ReadIndex(probe, path, decode.Token).ConfigureAwait(false);
                double frame = index.At(time);
                byte[] bytes = await CompositeFootageDecoder.Decode(decoder, path, frame, size.X, size.Y, decode.Token, index.Color)
                    .ConfigureAwait(false);
                if (index.Color.LinearDecode) bytes = LinearProjectionBytes(bytes, size.X, size.Y, operation.Token);
                return (Depth: FootageMonocularDepth.Estimate(bytes, size, model, operation.Token), Time: frame);
            }, operation.Token);
            if (!IsInsideTree() || document != project || _work != operation || signature != ReconstructionSource(project)) return;
            if (!CurrentSources()) { _status.Text = "The source footage or local model changed. Estimate depth again."; return; }
            var camera = CameraAt(project, result.Time, 1.1 / FrameRate());
            var anchors = MonocularAnchors(project, result.Depth, size, result.Time, camera, .65 / FrameRate());
            var calibrated = await Task.Run(() => FootageMonocularDepthCalibration.Estimate(anchors, operation.Token), operation.Token);
            if (!IsInsideTree() || document != project || _work != operation || signature != ReconstructionSource(project)) return;
            var choice = await PreviewMonocularDepth(result.Depth, size, result.Time, calibrated, project.metric_scale_known, operation.Token);
            if (choice == null || !IsInsideTree() || document != project || _work != operation ||
                signature != ReconstructionSource(project) || operation.IsCancellationRequested) return;
            var fit = choice.Value.Calibration;
            var range = choice.Value.Range;
            var depth = fit.HasValue ? fit.Value.Apply(result.Depth, operation.Token)
                : FootageMonocularDepth.ToApproximateDepth(result.Depth, range.X, range.Y);
            double coverage = (double)depth.Count(value => float.IsFinite(value) && value > 0) / depth.Length;
            using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, FootageMonocularDepth.ToBytes(depth));
            await SaveDepthMap(project, operation, image, fit.HasValue ? "Landmark Calibrated Approximate Depth" : "Approximate Relative Depth",
                coverage, KiwiFootageDepthMap.Method.Monocular, result.Time, camera, Lens(project), project.footage,
                approximateRange: range, expectedSource: signature, monocularCalibration: fit,
                externalSourcesCurrent: CurrentSources);
        }
        catch (OperationCanceledException)
        {
            if (!operation.IsCancellationRequested && _work == operation && IsInsideTree())
                _status.Text = "The footage could not be decoded in time.";
        }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation)
            {
                _work = null;
                if (IsInsideTree()) Refresh();
            }
        }
    }

    private static FootageMonocularDepthCalibration.Anchor[] MonocularAnchors(MotionTrackingDocument project,
        float[] inverseDepth, Vector2I size, double time, Transform3D? camera, double tolerance)
        => FootageLearnedReconstruction.CalibrationAnchors(inverseDepth, size,
            MonocularObservationGeometry(project, size, time, camera, tolerance));

    // Snapshot only small, plain-data anchor observations on the editor thread.
    private static FootageLearnedReconstruction.Observation[] MonocularObservationGeometry(MotionTrackingDocument project,
        Vector2I size, double time, Transform3D? camera, double tolerance)
    {
        if (!camera.HasValue || !FootageCameraCalibration.ValidCamera(camera.Value)) return [];
        var lens = Lens(project);
        if (!FootageCameraCalibration.Valid(lens)) return [];
        var inverseCamera = camera.Value.AffineInverse();
        var points = new Dictionary<string, Vector3>();
        foreach (var row in project.reconstructed_points)
        {
            string id = row.GetValueOrDefault("track_id", "").AsString();
            if (id.Length == 0 || !row.ContainsKey("position")) continue;
            var point = row["position"].AsVector3();
            if (point.IsFinite()) points[id] = point;
        }
        var anchors = new List<FootageLearnedReconstruction.Observation>(128);
        var usedSlots = new HashSet<int>();
        foreach (var track in project.tracks.Where(IsStaticTrack))
        {
            if (!points.TryGetValue(track.GetValueOrDefault("id", "").AsString(), out var world)) continue;
            var samples = ReadSamples(track);
            int nearest = Nearest(samples, time, tolerance);
            if (nearest < 0) continue;
            var sample = samples[nearest];
            if (!sample.Observed || sample.Point.X is < 0 or >= 1 ||
                sample.Point.Y is < 0 or >= 1 || !FootageShotCuts.SameShot(project.shot_cuts, time, sample.Time)) continue;
            var local = inverseCamera * world;
            var projected = FootageCameraCalibration.ProjectCameraSpace(lens, local);
            if (!projected.IsFinite() || local.Z >= -.0001f || projected.DistanceTo(sample.Point) > .008f) continue;
            int slot = FootageDepthConsistency.PixelIndex(sample.Point, size);
            if (!usedSlots.Add(slot)) continue;
            anchors.Add(new FootageLearnedReconstruction.Observation(slot, -local.Z, sample.Point));
            if (anchors.Count >= 128) break;
        }
        return anchors.ToArray();
    }

    private readonly record struct MonocularChoice(Vector2 Range, FootageMonocularDepthCalibration.Fit? Calibration);

    private async Task<MonocularChoice?> PreviewMonocularDepth(float[] inverse, Vector2I size, double time,
        FootageMonocularDepthCalibration.Fit? calibrated, bool metric, CancellationToken cancellation)
    {
        var dialog = new ConfirmationDialog { Name = "PreviewMonocularDepth", Title = "Relative Depth Preview", OkButtonText = "Save EXR…" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(405, 0) };
        dialog.AddChild(form);
        var pixels = Array.ConvertAll(inverse, value => float.IsFinite(value) ? (byte)Mathf.RoundToInt(255 * value) : (byte)0);
        using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.L8, pixels);
        using var texture = ImageTexture.CreateFromImage(image);
        form.AddChild(new TextureRect { Name = "RelativeDepthImage", Texture = texture, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(0, 230) });
        form.AddChild(new Label { Text = $"{time:F3} s · Bright areas are closer. Set the approximate distance range." });
        var near = new SpinBox { MinValue = .001, MaxValue = 100_000, Value = .5, Step = .001, Suffix = " units" };
        var far = new SpinBox { MinValue = .001, MaxValue = 100_000, Value = 20, Step = .001, Suffix = " units" };
        Setting(form, "Near distance", near);
        Setting(form, "Far distance", far);
        var fit = new CheckButton
        {
            Name = "CalibrateMonocularToLandmarks",
            Text = metric ? "Fit approximate depth to metric landmarks" : "Fit approximate depth to reconstructed landmarks",
            Disabled = !calibrated.HasValue
        };
        form.AddChild(fit);
        form.AddChild(new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Text = calibrated is { } solution
                ? $"{solution.Anchors} agreeing anchors · inverse-depth residual {solution.RelativeRms:P1}. Unconstrained depths stay unknown."
                : "No reliable scale fit: reconstruct at least six static, widely distributed points at different depths."
        });
        void CheckRange(double _)
        {
            near.Editable = far.Editable = !fit.ButtonPressed;
            dialog.GetOkButton().Disabled = !fit.ButtonPressed && far.Value <= near.Value;
        }
        near.ValueChanged += CheckRange;
        far.ValueChanged += CheckRange;
        fit.Toggled += _ => CheckRange(0);
        var completion = new TaskCompletionSource<MonocularChoice?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Confirmed += () =>
        {
            if (fit.ButtonPressed && calibrated is { } result)
                completion.TrySetResult(new MonocularChoice(new Vector2(result.DepthAt(result.Maximum), result.DepthAt(result.Minimum)), result));
            else completion.TrySetResult(new MonocularChoice(new Vector2((float)near.Value, (float)far.Value), null));
        };
        dialog.Canceled += () => completion.TrySetResult(null);
        dialog.CloseRequested += () => completion.TrySetResult(null);
        dialog.PopupCentered();
        try { return await completion.Task.WaitAsync(cancellation); }
        finally { if (GodotObject.IsInstanceValid(dialog)) dialog.QueueFree(); }
    }
}
