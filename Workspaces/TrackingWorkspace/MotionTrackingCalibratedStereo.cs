using Godot;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    private void OpenCalibratedStereo()
    {
        if (_work != null || _video.Count == 0) return;
        var project = document;
        var frames = project.camera_samples.Where(row => row.GetValueOrDefault("valid", true).AsBool() &&
            row.ContainsKey("time") && row.ContainsKey("pose"))
            .Select(row => new SweepFrame(row["time"].AsDouble(), row["pose"].AsTransform3D()))
            .Where(frame => double.IsFinite(frame.Time) && FootageCameraCalibration.ValidCamera(frame.Camera) &&
                FootageShotCuts.SameShot(project.shot_cuts, project.cursor, frame.Time))
            .OrderBy(frame => frame.Time).DistinctBy(frame => frame.Time).ToArray();
        if (frames.Length < 2) { _status.Text = "Solve two translated camera views in the current shot."; return; }
        int first = Enumerable.Range(0, frames.Length).MinBy(i => Math.Abs(frames[i].Time - project.cursor));
        // Bound the UI list for unusually long solves while retaining the playhead.
        if (frames.Length > 1024)
        {
            var anchor = frames[first];
            frames = Enumerable.Range(0, 1023).Select(i => frames[(int)((long)i * (frames.Length - 1) / 1022)])
                .Append(anchor).DistinctBy(frame => frame.Time).OrderBy(frame => frame.Time).ToArray();
            first = Array.FindIndex(frames, frame => frame.Time == anchor.Time);
        }
        var dialog = new ConfirmationDialog { Title = "Calibrated Stereo from Footage", OkButtonText = "Estimate depth" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0) };
        dialog.AddChild(fields);
        fields.AddChild(new Label { Text = "Choose two overlapping translated views of a static scene. Kiwi rectifies the pair, then restores depth to the original reference camera and source raster.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var reference = new OptionButton();
        var peer = new OptionButton();
        foreach (var frame in frames) { reference.AddItem($"{frame.Time:F3} s"); peer.AddItem($"{frame.Time:F3} s"); }
        reference.Select(first);
        peer.Select(Enumerable.Range(0, frames.Length).Where(i => i != first)
            .OrderByDescending(i => (frames[i].Camera.Origin - frames[first].Camera.Origin).Cross(frames[first].Camera.Basis.Z).LengthSquared() /
                (1 + (float)Math.Abs(frames[i].Time - frames[first].Time))).First());
        var side = new SpinBox { MinValue = 128, MaxValue = 512, Step = 16, Value = 384, Suffix = " px" };
        var disparity = new SpinBox { MinValue = 8, MaxValue = 128, Step = 1, Value = 96, Suffix = " px" };
        var uniqueness = new SpinBox { MinValue = .1, MaxValue = 4, Step = .05, Value = .7 };
        var mask = new CheckButton { Text = "Exclude tracked moving objects and people", ButtonPressed = true };
        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        Setting(fields, "Reference view", reference);
        Setting(fields, "Supporting view", peer);
        Setting(fields, "Longest analysis side", side);
        Setting(fields, "Maximum disparity", disparity);
        Setting(fields, "Match uniqueness", uniqueness);
        fields.AddChild(mask);
        var subjectOptions = AddSubjectExclusionControls(dialog, fields);
        fields.AddChild(status);
        void Update()
        {
            float baseline = frames[reference.Selected].Camera.Origin.DistanceTo(frames[peer.Selected].Camera.Origin);
            dialog.GetOkButton().Disabled = reference.Selected == peer.Selected || baseline <= .00001f;
            status.Text = $"Camera separation {baseline:G4} · {(project.metric_scale_known ? "meters" : "relative scene units")}";
        }
        reference.ItemSelected += _ => Update();
        peer.ItemSelected += _ => Update();
        Update();
        dialog.Confirmed += () =>
        {
            if (document == project && !dialog.GetOkButton().Disabled)
                _ = EstimateCalibratedStereo(project, frames[reference.Selected], frames[peer.Selected],
                    (int)side.Value, (int)disparity.Value, (float)uniqueness.Value, mask.ButtonPressed, subjectOptions());
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
    }

    private async Task EstimateCalibratedStereo(MotionTrackingDocument project, SweepFrame first, SweepFrame second,
        int longest, int disparity, float uniqueness, bool excludeMoving,
        FootageSubjectExclusion.Options subject = default)
    {
        if (_work != null || project != document) return;
        var native = DecodeDimensions();
        if (native.X <= 0 || native.Y <= 0) return;
        double scale = Math.Min(1, (double)longest / Math.Max(native.X, native.Y));
        var size = new Vector2I((int)Math.Round(native.X * scale), (int)Math.Round(native.Y * scale));
        if (Math.Min(size.X, size.Y) < 24) { _status.Text = "Increase the analysis resolution."; return; }
        var lens = Lens(project);
        double tolerance = .6 / FrameRate();
        var cuts = (double[])project.shot_cuts.Clone();
        var firstMask = excludeMoving ? RasterizeSweepExclusions(SweepExclusionPolygons(project, first.Time, tolerance), size) : null;
        var secondMask = excludeMoving ? RasterizeSweepExclusions(SweepExclusionPolygons(project, second.Time, tolerance), size) : null;
        long signature = ReconstructionSource(project);
        string source = project.footage;
        string file = ProjectSettings.GlobalizePath(source);
        int units = project.metric_scale_known ? 1 : 2;
        using var operation = new CancellationTokenSource();
        _work = operation;
        try
        {
            _playing = false; _play.Text = "Play"; Refresh();
            _status.Text = "Rectifying calibrated source views and matching disparity…";
            var stamp = AlignedSourceStamp.Capture(file);
            var subjectStamp = subject.Enabled ? (AlignedSourceStamp?)AlignedSourceStamp.Capture(subject.Model) : null;
            bool CurrentSources() => stamp.Current() && (!subjectStamp.HasValue || subjectStamp.Value.Current());
            var decoder = ActorVideo.executable("ffmpeg");
            var probe = ActorVideo.executable("ffprobe");
            var (depth, timeA, timeB) = await Task.Run(async () =>
            {
                using var decode = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                decode.CancelAfter(TimeSpan.FromSeconds(60));
                var index = await CompositeFootageDecoder.ReadIndex(probe, file, decode.Token).ConfigureAwait(false);
                double a = ResolveAlignedPresentation(index.Times, first.Time) ?? double.NaN;
                double b = ResolveAlignedPresentation(index.Times, second.Time) ?? double.NaN;
                if (!AcceptSweepPresentation(first.Time, a, tolerance, cuts) ||
                    !AcceptSweepPresentation(second.Time, b, tolerance, cuts) || a == b)
                    throw new InvalidOperationException("Choose two distinct calibrated source presentation frames.");
                using var subjectSession = subject.Open();
                async Task<FootageDepthSweep.View> Read(SweepFrame frame, double time, byte[]? mask)
                {
                    var raw = await CompositeFootageDecoder.Decode(decoder, file, time, size.X, size.Y,
                        decode.Token, index.Color).ConfigureAwait(false);
                    var rgba = index.Color.LinearDecode ? LinearProjectionBytes(raw, size.X, size.Y, decode.Token) : raw;
                    var luma = new byte[size.X * size.Y];
                    for (int i = 0; i < luma.Length; i++)
                        luma[i] = (byte)((54 * rgba[i * 4] + 183 * rgba[i * 4 + 1] + 19 * rgba[i * 4 + 2] + 128) >> 8);
                    mask = FootageSubjectExclusion.Predict(subjectSession, subject, rgba, size, mask, operation.Token);
                    return new FootageDepthSweep.View(frame.Camera, luma, AnalysisMask: mask);
                }
                var left = await Read(first, a, firstMask).ConfigureAwait(false);
                var right = await Read(second, b, secondMask).ConfigureAwait(false);
                return (FootageStereoRectification.Estimate(left, right, size, lens, lens, disparity, uniqueness, operation.Token), a, b);
            }, operation.Token);
            if (_work != operation || project != document || !IsInsideTree() || operation.IsCancellationRequested) return;
            if (signature != ReconstructionSource(project) || !CurrentSources())
            { _status.Text = "The stereo inputs changed. Estimate depth again."; return; }
            if (depth == null || depth.ValidPixels == 0)
            { _status.Text = "No reliable stereo depth. Choose overlapping views with lateral camera movement and sufficient texture."; return; }
            var channels = new float[depth.Depth.Length * 3];
            for (int i = 0; i < depth.Depth.Length; i++)
            {
                channels[i * 3] = depth.Depth[i];
                channels[i * 3 + 1] = depth.Confidence[i] / 255f;
            }
            using var image = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgbf, FootageMonocularDepth.ToBytes(channels));
            await SaveDepthMap(project, operation, image, "Calibrated Stereo Depth", depth.ValidPixels / (double)depth.Depth.Length,
                KiwiFootageDepthMap.Method.Stereo, timeA, first.Camera, lens, source, confidence: true,
                secondaryImage: source, expectedSource: signature, depthUnitsOverride: units, secondaryTime: timeB,
                secondaryCamera: second.Camera, externalSourcesCurrent: CurrentSources);
        }
        catch (OperationCanceledException)
        {
            if (!operation.IsCancellationRequested && IsInsideTree()) _status.Text = "Could not decode the stereo views in time.";
        }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally { if (_work == operation) { _work = null; if (IsInsideTree()) Refresh(); } }
    }
}
