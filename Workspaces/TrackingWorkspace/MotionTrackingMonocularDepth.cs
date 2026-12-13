using Godot;
using System;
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
            if (!IsInsideTree() || document != project || _work != operation) return;
            var range = await PreviewMonocularDepth(result.Depth, size, result.Time, operation.Token);
            if (range == null || !IsInsideTree() || document != project || _work != operation) return;
            var depth = FootageMonocularDepth.ToApproximateDepth(result.Depth, range.Value.X, range.Value.Y);
            using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rf, FootageMonocularDepth.ToBytes(depth));
            await SaveDepthMap(project, operation, image, "Approximate Relative Depth", 1, KiwiFootageDepthMap.Method.Monocular,
                result.Time, CameraAt(project, result.Time, 1.1 / FrameRate()), Lens(project), project.footage,
                approximateRange: range.Value);
        }
        catch (OperationCanceledException)
        {
            if (!operation.IsCancellationRequested && _work == operation && IsInsideTree())
                _status.Text = "The footage could not be decoded in time.";
        }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally { if (_work == operation && IsInsideTree()) { _work = null; Refresh(); } }
    }

    private async Task<Vector2?> PreviewMonocularDepth(float[] inverse, Vector2I size, double time, CancellationToken cancellation)
    {
        var dialog = new ConfirmationDialog { Name = "PreviewMonocularDepth", Title = "Relative Depth Preview", OkButtonText = "Save EXR…" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(405, 0) };
        dialog.AddChild(form);
        var pixels = Array.ConvertAll(inverse, value => (byte)Mathf.RoundToInt(255 * value));
        using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.L8, pixels);
        using var texture = ImageTexture.CreateFromImage(image);
        form.AddChild(new TextureRect { Name = "RelativeDepthImage", Texture = texture, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered, CustomMinimumSize = new Vector2(0, 230) });
        form.AddChild(new Label { Text = $"{time:F3} s · Bright areas are closer. Set the approximate distance range." });
        var near = new SpinBox { MinValue = .001, MaxValue = 100_000, Value = .5, Step = .001, Suffix = " units" };
        var far = new SpinBox { MinValue = .001, MaxValue = 100_000, Value = 20, Step = .001, Suffix = " units" };
        Setting(form, "Near distance", near);
        Setting(form, "Far distance", far);
        void CheckRange(double _) => dialog.GetOkButton().Disabled = far.Value <= near.Value;
        near.ValueChanged += CheckRange;
        far.ValueChanged += CheckRange;
        var completion = new TaskCompletionSource<Vector2?>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Confirmed += () => completion.TrySetResult(new Vector2((float)near.Value, (float)far.Value));
        dialog.Canceled += () => completion.TrySetResult(null);
        dialog.CloseRequested += () => completion.TrySetResult(null);
        dialog.PopupCentered();
        try { return await completion.Task.WaitAsync(cancellation); }
        finally { if (GodotObject.IsInstanceValid(dialog)) dialog.QueueFree(); }
    }
}
