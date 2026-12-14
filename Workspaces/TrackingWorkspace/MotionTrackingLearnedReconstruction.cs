using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private sealed record LearnedPlan(double Time, Transform3D Camera,
        FootageLearnedReconstruction.Observation[] Anchors, byte[]? Mask);

    private void OpenLearnedReconstruction()
    {
        if (_work != null) return;
        if (_video.Count == 0 || document.camera_samples.Count < 3 || document.reconstructed_points.Count < 6)
        {
            _status.Text = "Solve a moving camera and at least six distributed static landmarks first.";
            return;
        }
        var project = document;
        string modelPath = TrackingLocalModels.Resolve("depth");
        var dialog = new ConfirmationDialog { Title = "Multi-view Learned Reconstruction", OkButtonText = "Reconstruct" };
        AddChild(dialog);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(440, 0) };
        dialog.AddChild(form);
        form.AddChild(new Label { Text = "Approximate depth · landmark scale fit and independent view agreement",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var model = new Button { Text = modelPath.Length == 0 ? "Choose local Depth Anything ONNX…" : modelPath.GetFile() };
        form.AddChild(model);
        dialog.GetOkButton().Disabled = modelPath.Length == 0;
        model.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose relative Depth Anything ONNX model",
                Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile,
                Filters = new[] { "*.onnx ; Local model" } };
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.CloseRequested += picker.QueueFree;
            picker.FileSelected += path => { modelPath = path; model.Text = path.GetFile();
                dialog.GetOkButton().Disabled = false; picker.QueueFree(); };
            picker.PopupCenteredRatio(.65f);
        };
        var span = new SpinBox { MinValue = .5, MaxValue = 600, Step = .5, Value = 8, Suffix = " s" };
        var count = new SpinBox { MinValue = 3, MaxValue = 12, Step = 1, Value = 6 };
        var side = new SpinBox { MinValue = 64, MaxValue = 512, Step = 16, Value = 256, Suffix = " px" };
        var spacing = new SpinBox { MinValue = .0001, MaxValue = 10000, Step = .0001, Value = .02, Suffix = " units" };
        var surface = new CheckButton { Text = "Build color surface (instead of points)", ButtonPressed = true };
        var mask = new CheckButton { Text = "Exclude tracked people and moving objects", ButtonPressed = true };
        Setting(form, "Range centered at playhead", span);
        Setting(form, "Maximum views", count);
        Setting(form, "Longest raster side", side);
        Setting(form, "Voxel spacing", spacing);
        form.AddChild(surface);
        form.AddChild(mask);
        var subjectOptions = AddSubjectExclusionControls(dialog, form);
        form.AddChild(new Label { Text = "Only depth supported by a valid per-view scale fit and another camera is kept. Results remain approximate.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (document == project && modelPath.Length != 0)
            {
                TrackingLocalModels.Remember("depth", modelPath);
                _ = AnalyzeLearnedReconstruction(project, modelPath, project.cursor, span.Value,
                    (int)count.Value, (int)side.Value, (float)spacing.Value, surface.ButtonPressed, mask.ButtonPressed, subjectOptions());
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private async Task AnalyzeLearnedReconstruction(MotionTrackingDocument project, string model, double center,
        double duration, int maxViews, int side, float spacing, bool surface, bool excludeMoving,
        FootageSubjectExclusion.Options subject = default)
    {
        if (_work != null || document != project) return;
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        try
        {
            _playing = false; _play.Text = "Play"; Refresh();
            var lens = Lens(project);
            var native = DecodeDimensions();
            if (native.X <= 0 || native.Y <= 0) throw new InvalidOperationException("The footage stream has no readable raster.");
            int bound = FootageDepthFusion.BoundedSide(side, maxViews);
            double scale = Math.Min(1, bound / (double)Math.Max(native.X, native.Y));
            var size = new Vector2I(Math.Max(1, (int)Math.Round(native.X * scale)), Math.Max(1, (int)Math.Round(native.Y * scale)));
            double tolerance = .65 / FrameRate();
            string decoder = ActorVideo.executable("ffmpeg"), probe = ActorVideo.executable("ffprobe");
            string path = ProjectSettings.GlobalizePath(project.footage);
            var footageStamp = AlignedSourceStamp.Capture(path);
            var modelStamp = AlignedSourceStamp.Capture(model);
            var subjectStamp = subject.Enabled ? (AlignedSourceStamp?)AlignedSourceStamp.Capture(subject.Model) : null;
            bool CurrentSources() => footageStamp.Current() && modelStamp.Current() &&
                (!subjectStamp.HasValue || subjectStamp.Value.Current());
            _status.Text = "Reading source presentation times…";
            var index = await Task.Run(async () =>
            {
                using var decode = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                decode.CancelAfter(TimeSpan.FromSeconds(30));
                return await CompositeFootageDecoder.ReadIndex(probe, path, decode.Token).ConfigureAwait(false);
            }, operation.Token);
            if (!IsInsideTree() || document != project || signature != ReconstructionSource(project)) return;
            var candidates = project.camera_samples.Where(row => row.GetValueOrDefault("valid", true).AsBool() &&
                    row.ContainsKey("time") && row.ContainsKey("pose"))
                .Select(row => row["time"].AsDouble())
                .Where(t => double.IsFinite(t) && Math.Abs(t - center) <= duration * .5 &&
                    FootageShotCuts.SameShot(project.shot_cuts, center, t))
                .Select(t => (Requested: t, Decoded: ResolveAlignedPresentation(index.Times, t) ?? double.NaN))
                .Where(pair => AcceptSweepPresentation(pair.Requested, pair.Decoded, tolerance, project.shot_cuts))
                .Select(pair => pair.Decoded).Distinct().OrderBy(t => t).ToArray();
            // Collect a bounded set of eligible cameras before picking the
            // final views. Stopping as soon as maxViews is reached biases the
            // reconstruction toward the beginning of a long shot.
            var eligible = new List<LearnedPlan>();
            int samples = Math.Min(candidates.Length, maxViews * 3);
            for (int i = 0; i < samples; i++)
            {
                // Spread candidates across the shot before selecting reliable anchors.
                int slot = samples <= 1 ? 0 : (int)Math.Round(i * (candidates.Length - 1.0) / (samples - 1));
                double t = candidates[slot];
                if (!FootageShotCuts.SameShot(project.shot_cuts, center, t)) continue;
                var camera = CameraAt(project, t, tolerance);
                if (!camera.HasValue || !FootageCameraCalibration.ValidCamera(camera.Value) ||
                    eligible.Any(p => p.Camera.Origin.DistanceTo(camera.Value.Origin) < 1e-6f)) continue;
                var anchors = MonocularObservationGeometry(project, size, t, camera, tolerance);
                if (anchors.Length < 6) continue;
                eligible.Add(new LearnedPlan(t, camera.Value, anchors, null));
            }
            int selectedCount = Math.Min(maxViews, eligible.Count);
            var plans = new List<LearnedPlan>(selectedCount);
            for (int i = 0; i < selectedCount; i++)
            {
                int slot = selectedCount <= 1 ? 0 : (int)Math.Round(i * (eligible.Count - 1.0) / (selectedCount - 1));
                var plan = eligible[slot];
                byte[]? mask = excludeMoving ? RasterizeSweepExclusions(SweepExclusionPolygons(project, plan.Time, tolerance), size) : null;
                plans.Add(plan with { Mask = mask });
            }
            if (plans.Count < 2) throw new InvalidOperationException("Not enough distinct views with six visible static landmarks in this shot.");
            var progress = new Progress<string>(message => { if (IsInsideTree() && _work == operation) _status.Text = message; });
            var result = await Task.Run(async () =>
            {
                var views = new List<FootageLearnedReconstruction.CalibratedView>();
                var accepted = new List<(LearnedPlan Plan, FootageMonocularDepthCalibration.Fit Fit)>();
                // Do not keep both model sessions alive. For optional
                // segmentation retain only the bounded analysis RGBA rasters,
                // then release its session before depth inference.
                var frames = subject.Enabled ? new byte[plans.Count][] : null;
                byte[]?[]? masks = subject.Enabled ? new byte[plans.Count][] : null;
                async Task<byte[]> Read(LearnedPlan plan)
                {
                    using var decode = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                    decode.CancelAfter(TimeSpan.FromSeconds(30));
                    var bytes = await CompositeFootageDecoder.Decode(decoder, path, plan.Time, size.X, size.Y,
                        decode.Token, index.Color).ConfigureAwait(false);
                    return index.Color.LinearDecode ? LinearProjectionBytes(bytes, size.X, size.Y, operation.Token) : bytes;
                }
                if (frames != null && masks != null)
                {
                    using var subjectSession = subject.Open();
                    for (int i = 0; i < plans.Count; i++)
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        ((IProgress<string>)progress).Report($"Masking subjects in view {i + 1}/{plans.Count}…");
                        frames[i] = await Read(plans[i]).ConfigureAwait(false);
                        masks[i] = FootageSubjectExclusion.Predict(subjectSession, subject, frames[i], size, plans[i].Mask, operation.Token);
                    }
                }
                using var session = new LocalOnnxSession(model);
                for (int i = 0; i < plans.Count; i++)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var plan = plans[i];
                    ((IProgress<string>)progress).Report($"Estimating and calibrating view {i + 1}/{plans.Count}…");
                    byte[] rgba = frames != null ? frames[i] : await Read(plan).ConfigureAwait(false);
                    var viewMask = masks != null ? masks[i] : plan.Mask;
                    var inverse = FootageMonocularDepth.Estimate(rgba, size, session, operation.Token);
                    var view = FootageLearnedReconstruction.Calibrate(inverse, rgba, size, lens, plan.Camera,
                        plan.Anchors, viewMask, operation.Token);
                    if (view != null) { views.Add(view); accepted.Add((plan, view.Fit)); }
                }
                ((IProgress<string>)progress).Report("Cross-checking approximate depth and fusing geometry…");
                var fusion = FootageLearnedReconstruction.FuseWithEvidence(views.ToArray(), size, lens, spacing, surface, operation.Token);
                return (Cloud: fusion.Cloud, Accepted: accepted, Verified: fusion.Verified);
            }, operation.Token);
            if (!IsInsideTree() || _work != operation || document != project || signature != ReconstructionSource(project)) return;
            if (!CurrentSources()) { _status.Text = "The source footage or local model changed. Reconstruct again."; return; }
            if (result.Cloud == null) throw new InvalidOperationException("Learned views did not agree. Try stronger static landmarks, more overlapping views or a larger voxel spacing.");
            var sources = new Godot.Collections.Array<Settings>();
            foreach (var (plan, fit) in result.Accepted)
                sources.Add(new Settings { ["footage"] = project.footage, ["time"] = plan.Time, ["pose"] = plan.Camera,
                    ["depth_units"] = 3, ["method"] = "learned_multiview", ["model"] = model.GetFile(),
                    ["anchors"] = fit.Anchors, ["fit_rms"] = fit.RelativeRms,
                    ["verified_depth"] = result.Verified.Contains(plan.Camera),
                    ["subject_model"] = subject.Enabled ? subject.Model.GetFile() : "", ["subject_threshold"] = subject.Enabled ? subject.Threshold : 0f });
            double previewTime = result.Accepted.Where(view => result.Verified.Contains(view.Plan.Camera))
                .OrderBy(view => Math.Abs(view.Plan.Time - center)).Select(view => view.Plan.Time).First();
            await SaveReconstructedMesh(project, result.Cloud.Geometry, "Approximate Learned Reconstruction", false,
                previewTime, result.Cloud.Colors, operation.Token, preview: true, expectedSource: signature, depthUnits: 3,
                sources: sources, externalSourcesCurrent: CurrentSources);
        }
        catch (OperationCanceledException) { if (!operation.IsCancellationRequested && IsInsideTree()) _status.Text = "Learned reconstruction timed out decoding footage."; }
        catch (Exception error) { if (IsInsideTree() && _work == operation) _status.Text = error.Message; }
        finally { if (_work == operation) { _work = null; if (IsInsideTree()) Refresh(); } }
    }
}
