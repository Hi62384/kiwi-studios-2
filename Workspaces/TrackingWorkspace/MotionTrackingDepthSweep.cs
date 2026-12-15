using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    internal readonly record struct SweepFrame(double Time, Transform3D Camera);
    private enum SweepOutput { Depth, Points, ColorSurface, TexturedSurface }

    private void DepthSweepDialog()
    {
        if (_video.Count == 0) { _status.Text = FootageStatus(); return; }
        if (_work != null || document.camera_samples.Count < 3)
        {
            _status.Text = "Set footage and solve at least three views with camera motion.";
            return;
        }
        var project = document;
        long sourceSignature = ReconstructionSource(project);
        var frames = project.camera_samples.Where(row => row.GetValueOrDefault("valid", true).AsBool() &&
                row.ContainsKey("time") && row.ContainsKey("pose"))
            .Select(row => new SweepFrame(row["time"].AsDouble(), row["pose"].AsTransform3D()))
            .Where(frame => double.IsFinite(frame.Time) && FootageCameraCalibration.ValidCamera(frame.Camera)).ToArray();
        if (frames.Length < 3)
        {
            _status.Text = "At least three valid, rigid calibrated camera poses are required.";
            return;
        }
        var reference = frames.MinBy(frame => Math.Abs(frame.Time - project.cursor));
        if (Math.Abs(reference.Time - project.cursor) > 1.1 / FrameRate())
        {
            _status.Text = "Move the playhead to a solved camera frame.";
            return;
        }

        var inverse = reference.Camera.AffineInverse();
        var known = project.reconstructed_points.Select(row => -(inverse * row["position"].AsVector3()).Z)
            .Where(distance => float.IsFinite(distance) && distance > .001f).OrderBy(distance => distance).ToArray();
        var dialog = new ConfirmationDialog { Name = "DepthSweepDialog", Title = "Estimate Depth from Footage", OkButtonText = "Estimate depth" };
        AddChild(dialog);
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(470, 500),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        dialog.AddChild(scroll);
        var form = new VBoxContainer { CustomMinimumSize = new Vector2(430, 0), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        scroll.AddChild(form);
        form.AddChild(new Label { Text = $"Reference frame at {reference.Time:F3} s" });
        var near = new SpinBox { Name = "DepthSweepNear", MinValue = .001, MaxValue = 10000, Step = .001,
            Value = known.Length == 0 ? .5 : known[(known.Length - 1) / 10] * .65, Suffix = " units" };
        var far = new SpinBox { Name = "DepthSweepFar", MinValue = .002, MaxValue = 100000, Step = .001,
            Value = known.Length == 0 ? 40 : known[(known.Length - 1) * 9 / 10] * 1.6, Suffix = " units" };
        var size = new SpinBox { Name = "DepthSweepSize", MinValue = 64, MaxValue = 384, Step = 16, Value = 256, Suffix = " px" };
        var steps = new SpinBox { MinValue = 16, MaxValue = 96, Step = 1, Value = 64 };
        var search = new SpinBox { MinValue = .1, MaxValue = 60, Step = .1, Value = 3, Suffix = " s" };
        var confidence = new CheckButton { Text = "Include confidence in EXR", ButtonPressed = true,
            TooltipText = "Red stores scene depth. Green stores match confidence from 0 to 1." };
        var crossCheck = new CheckButton { Text = "Cross-check depth in nearby views", ButtonPressed = true,
            TooltipText = "Solves depth from two additional viewpoints to remove inconsistent surfaces." };
        var excludeMoving = new CheckButton { Text = "Exclude tracked objects and people", ButtonPressed = true,
            TooltipText = "Masks tracked objects, body landmarks, and camera exclusion regions before depth matching." };
        var recovery = new CheckButton { Text = "Recover additional stereo-supported depth", ButtonPressed = true,
            TooltipText = "Keeps additional pixels only if two independent calibrated stereo pairs agree. Increases analysis time, not invented coverage." };
        var output = new OptionButton { Name = "DepthSweepOutput" };
        output.AddItem("Depth map (EXR)");
        output.AddItem("Fused color point cloud");
        output.AddItem("Fused color surface mesh");
        output.AddItem("Fused textured surface mesh");
        var shotRange = new CheckButton { Name = "SweepShotRange", Text = "Reconstruct a shot range", Disabled = true,
            TooltipText = "Reconstruct several overlapping regions around the playhead, without crossing shot cuts." };
        var duration = new SpinBox { MinValue = .5, MaxValue = 600, Step = .5, Value = 12, Suffix = " s", Editable = false };
        var regions = new SpinBox { MinValue = 2, MaxValue = 8, Step = 1, Value = 4, Editable = false };
        void UpdateRange()
        {
            shotRange.Disabled = output.Selected == 0;
            duration.Editable = regions.Editable = !shotRange.Disabled && shotRange.ButtonPressed;
        }
        shotRange.Toggled += _ => UpdateRange();
        var simplify = SurfaceSimplificationControl();
        simplify.Editable = false;
        var balance = ProjectionBalancePicker();
        var projectionInset = ProjectionInsetControl();
        var fillGaps = ProjectionGapToggle();
        balance.Disabled = fillGaps.Disabled = true;
        projectionInset.Editable = false;
        projectionInset.ValueChanged += inset => fillGaps.Disabled = output.Selected != (int)SweepOutput.TexturedSurface || inset > 0;
        var spacing = new SpinBox { Name = "DepthFusionSpacing", MinValue = .0001, MaxValue = 10000, Step = .0001,
            Value = Math.Sqrt(near.Value * far.Value) / 200, Suffix = " units", Editable = false,
            TooltipText = "Samples in the same 3D cell merge. Smaller cells retain more detail." };
        output.ItemSelected += choice =>
        {
            bool fuse = choice != 0;
            spacing.Editable = fuse;
            simplify.Editable = choice == (long)SweepOutput.ColorSurface || choice == (long)SweepOutput.TexturedSurface;
            UpdateRange();
            balance.Disabled = !fuse;
            projectionInset.Editable = choice == (long)SweepOutput.TexturedSurface;
            fillGaps.Disabled = !projectionInset.Editable || projectionInset.Value > 0;
            confidence.Disabled = crossCheck.Disabled = fuse;
            dialog.OkButtonText = (SweepOutput)choice switch
            {
                SweepOutput.Points => "Build point cloud",
                SweepOutput.ColorSurface or SweepOutput.TexturedSurface => "Build surface mesh",
                _ => "Estimate depth"
            };
        };
        var preset = new OptionButton { Name = "ReconstructionQualityPreset",
            TooltipText = "Apply a practical CPU budget; all settings can still be adjusted individually." };
        foreach (string label in new[] { "Custom", "Fast preview", "Balanced", "Detailed", "Final" }) preset.AddItem(label);
        preset.ItemSelected += choice =>
        {
            if (choice == 0) return;
            size.Value = choice == 1 ? 128 : choice == 2 ? 256 : 384;
            steps.Value = choice == 1 ? 32 : choice == 2 ? 64 : choice == 3 ? 80 : 96;
            regions.Value = choice == 1 ? 2 : choice == 2 ? 4 : choice == 3 ? 6 : 8;
            double baseSpacing = Math.Sqrt(near.Value * far.Value) / 200;
            spacing.Value = baseSpacing * (choice == 1 ? 2 : choice == 2 ? 1 : choice == 3 ? .75 : .5);
            simplify.Value = choice == 1 ? spacing.Value : 0;
            crossCheck.ButtonPressed = true;
        };
        Setting(form, "Quality preset", preset);
        Setting(form, "Output", output);
        Setting(form, "Color matching", balance);
        Setting(form, "Projection inset", projectionInset);
        form.AddChild(fillGaps);
        Setting(form, "Nearest depth", near);
        Setting(form, "Farthest depth", far);
        Setting(form, "Longest image side", size);
        Setting(form, "Depth samples", steps);
        Setting(form, "Nearby views within", search);
        form.AddChild(shotRange);
        Setting(form, "Shot range duration", duration);
        Setting(form, "Reference regions", regions);
        Setting(form, "Voxel spacing", spacing);
        Setting(form, "Simplification error", simplify);
        form.AddChild(crossCheck);
        form.AddChild(confidence);
        form.AddChild(excludeMoving);
        form.AddChild(recovery);
        var subjectOptions = AddSubjectExclusionControls(dialog, form);
        string maskPath = "";
        var maskControls = new HBoxContainer();
        var chooseMask = new Button { Text = "Choose Fixed Frame Mask…" };
        var clearMask = new Button { Text = "Clear", Disabled = true };
        form.AddChild(maskControls);
        maskControls.AddChild(chooseMask);
        maskControls.AddChild(clearMask);
        chooseMask.TooltipText = "White pixels are allowed in each view. Black pixels are excluded from matching.";
        chooseMask.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose Frame Mask", Access = FileDialog.AccessEnum.Filesystem,
                FileMode = FileDialog.FileModeEnum.OpenFile };
            picker.AddFilter("*.png, *.webp, *.bmp, *.exr", "Raster mask");
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.FileSelected += path =>
            {
                maskPath = path;
                chooseMask.Text = path.GetFile();
                clearMask.Disabled = false;
                picker.QueueFree();
            };
            picker.PopupCentered(new Vector2I(640, 420));
        };
        clearMask.Pressed += () => { maskPath = ""; chooseMask.Text = "Choose Fixed Frame Mask…"; clearMask.Disabled = true; };
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (project == document)
            {
                int longest = (int)size.Value, levels = (int)steps.Value;
                float minimum = (float)near.Value, maximum = (float)far.Value;
                double window = search.Value;
                bool includeConfidence = confidence.ButtonPressed;
                bool verifyMatches = crossCheck.ButtonPressed;
                bool maskMotion = excludeMoving.ButtonPressed;
                bool recoverStereo = recovery.ButtonPressed;
                var subject = subjectOptions();
                string fixedMask = maskPath;
                var kind = (SweepOutput)output.Selected;
                var matching = (FootageTextureAtlas.Balance)balance.Selected;
                bool fillTextureGaps = !fillGaps.Disabled && fillGaps.ButtonPressed;
                float frameInset = (float)projectionInset.Value / 100;
                float voxelSize = kind != SweepOutput.Depth ? (float)spacing.Value : 0;
                double rangeDuration = !shotRange.Disabled && shotRange.ButtonPressed ? duration.Value : 0;
                int regionCount = (int)regions.Value;
                float simplifyError = simplify.Editable ? (float)simplify.Value : 0;
                Callable.From(() =>
                {
                    if (GodotObject.IsInstanceValid(this) && IsInsideTree() && project == document &&
                        sourceSignature == ReconstructionSource(project))
                        _ = EstimateDepthSweep(project, frames, reference, minimum, maximum, longest, levels, window,
                            includeConfidence, verifyMatches, voxelSize, kind, matching, fillTextureGaps, frameInset, maskMotion, fixedMask, rangeDuration, regionCount, simplifyError, recoverStereo, subject);
                }).CallDeferred();
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private static SweepFrame[] SelectSweepSupports(SweepFrame[] frames, SweepFrame reference,
        double[] cuts, float typicalDepth, double window, int maximum)
    {
        if (!double.IsFinite(reference.Time) || !FootageCameraCalibration.ValidCamera(reference.Camera) ||
            !float.IsFinite(typicalDepth) || typicalDepth <= 0 || !double.IsFinite(window) || window <= 0 || maximum < 1)
            return Array.Empty<SweepFrame>();
        var supporting = new List<SweepFrame>(3);
        var suitable = frames.Where(frame => double.IsFinite(frame.Time) && FootageCameraCalibration.ValidCamera(frame.Camera) &&
                Math.Abs(frame.Time - reference.Time) is > .00001 &&
                Math.Abs(frame.Time - reference.Time) <= window && frame.Camera.Basis.Z.Dot(reference.Camera.Basis.Z) > .65f &&
                FootageShotCuts.SameShot(cuts, reference.Time, frame.Time))
            .DistinctBy(frame => frame.Time)
            .Select(frame =>
            {
                Vector3 offset = frame.Camera.Origin - reference.Camera.Origin;
                // Forward/backward movement creates radial parallax away from
                // the optical axis. Lateral displacement alone rejects useful
                // dolly footage; count axial motion conservatively, while pure
                // rotation still has zero translation. Bound the actual axial
                // displacement as well so cameras past the reference subject
                // do not look like a useful small-baseline match.
                float axial = offset.Dot(reference.Camera.Basis.Z) / typicalDepth;
                float lateral = offset.Cross(reference.Camera.Basis.Z).Length() / typicalDepth;
                float parallax = MathF.Sqrt(lateral * lateral + .16f * axial * axial);
                if (Math.Abs(axial) > .6f) parallax = float.PositiveInfinity;
                return (Frame: frame, Parallax: parallax);
            })
            .Where(item => item.Parallax is > .006f and < .6f)
            .OrderBy(item => Math.Abs(item.Parallax - .14f));
        foreach (var item in suitable)
        {
            if (supporting.Any(other => other.Camera.Origin.DistanceTo(item.Frame.Camera.Origin) < typicalDepth * .006f)) continue;
            supporting.Add(item.Frame);
            if (supporting.Count == maximum) break;
        }
        return supporting.ToArray();
    }

    // All reference/support frames remain in one shot. Pick temporally
    // separated groups, bounded to three decoded/solved cameras per region.
    internal static SweepFrame[][] PlanShotSweeps(SweepFrame[] frames, SweepFrame reference,
        double[] cuts, float typicalDepth, double window, double duration, int regions)
    {
        if (!float.IsFinite(typicalDepth) || typicalDepth <= 0 || !double.IsFinite(duration) || duration <= 0 ||
            !double.IsFinite(reference.Time) || !FootageCameraCalibration.ValidCamera(reference.Camera) ||
            !double.IsFinite(window) || window <= 0)
            return Array.Empty<SweepFrame[]>();
        regions = Math.Clamp(regions, 2, FootageDepthFusion.MaxViews / 3);
        var candidates = frames.Where(f => double.IsFinite(f.Time) && FootageCameraCalibration.ValidCamera(f.Camera) &&
            Math.Abs(f.Time - reference.Time) <= duration * .5 && FootageShotCuts.SameShot(cuts, reference.Time, f.Time))
            .OrderBy(f => f.Time).DistinctBy(f => f.Time).ToArray();
        if (candidates.Length < 3) return Array.Empty<SweepFrame[]>();
        var plans = new List<SweepFrame[]>(regions);
        var selected = new HashSet<double>();
        void TryRegion(SweepFrame frame)
        {
            if (plans.Count >= regions || selected.Contains(frame.Time) ||
                plans.Any(group => group[0].Camera.Origin.DistanceTo(frame.Camera.Origin) < typicalDepth * .015f &&
                    group[0].Camera.Basis.Z.Dot(frame.Camera.Basis.Z) > .995f)) return;
            var supports = SelectSweepSupports(candidates, frame, cuts, typicalDepth, window, 2);
            if (supports.Length != 2) return;
            plans.Add(supports.Prepend(frame).ToArray());
            selected.Add(frame.Time);
        }
        TryRegion(reference);
        // Try each time bin's midpoint, then nearby candidates if its center
        // lacks baseline. Candidate checks are capped for very long clips.
        int probes = Math.Min(candidates.Length, 96);
        var sampled = Enumerable.Range(0, probes).Select(i =>
            candidates[(int)Math.Round(i * (candidates.Length - 1.0) / (probes - 1))]).ToArray();
        for (int i = 0; i < regions && plans.Count < regions; i++)
        {
            double target = candidates[0].Time + (candidates[^1].Time - candidates[0].Time) * i / (regions - 1);
            int before = plans.Count;
            foreach (var frame in sampled.OrderBy(f => Math.Abs(f.Time - target)))
            {
                TryRegion(frame);
                if (plans.Count != before) break;
            }
        }
        return plans.OrderBy(group => group[0].Time).ToArray();
    }

    internal static bool AcceptSweepPresentation(double requested, double decoded, double tolerance, double[] cuts) =>
        double.IsFinite(requested) && double.IsFinite(decoded) && double.IsFinite(tolerance) && tolerance >= 0 &&
        Math.Abs(requested - decoded) <= tolerance &&
        FootageShotCuts.SameShot(cuts, requested, decoded);

    private async Task EstimateDepthSweep(MotionTrackingDocument project, SweepFrame[] frames, SweepFrame reference,
        float near, float far, int longest, int levels, double window, bool includeConfidence, bool verifyMatches,
        float voxelSize, SweepOutput output, FootageTextureAtlas.Balance balance, bool fillGaps, float frameInset,
        bool excludeMoving, string fixedMask, double rangeDuration = 0, int regionCount = 4, float simplifyError = 0,
        bool recoverStereo = false, FootageSubjectExclusion.Options subject = default)
    {
        if (_work != null) { _status.Text = "Another tracking or reconstruction operation is still active."; return; }
        long sourceSignature = ReconstructionSource(project);
        if (far <= near) { _status.Text = "Farthest depth must exceed nearest depth."; return; }
        float typicalDepth = MathF.Sqrt(near * far);
        bool range = rangeDuration > 0 && voxelSize > 0;
        var supporting = SelectSweepSupports(frames, reference, project.shot_cuts, typicalDepth, window, 3);
        var plans = range ? PlanShotSweeps(frames, reference, project.shot_cuts, typicalDepth, window, rangeDuration, regionCount)
            : supporting.Length >= 2 ? new[] { supporting.Prepend(reference).ToArray() } : Array.Empty<SweepFrame[]>();
        if (plans.Length == 0)
        {
            _status.Text = "Choose a range with overlapping solved views and camera movement.";
            return;
        }
        var needed = plans.SelectMany(group => group).DistinctBy(frame => frame.Time).ToArray();
        if (range) longest = FootageDepthFusion.BoundedSide(longest, needed.Length);
        int width = _video.GetValueOrDefault("width", 0).AsInt32(), height = _video.GetValueOrDefault("height", 0).AsInt32();
        if (width < 1 || height < 1) { _status.Text = "The footage stream could not be read."; return; }
        if (Math.Abs(_video.GetValueOrDefault("rotation", 0).AsInt32()) % 180 == 90) (width, height) = (height, width);
        double scale = (double)longest / Math.Max(width, height);
        var size = new Vector2I((int)Math.Round(width * scale), (int)Math.Round(height * scale));
        if (Math.Min(size.X, size.Y) < 24) { _status.Text = "Increase the analysis size to at least 24 pixels on both sides."; return; }

        using var operation = new CancellationTokenSource();
        _work = operation;
        bool surfaceMesh = output is SweepOutput.ColorSurface or SweepOutput.TexturedSurface;
        try
        {
            Refresh();
            _status.Text = "Decoding views and estimating depth…";
            string file = ProjectSettings.GlobalizePath(project.footage);
            var footageStamp = AlignedSourceStamp.Capture(file);
            var maskStamp = fixedMask.Length == 0 ? (AlignedSourceStamp?)null : AlignedSourceStamp.Capture(fixedMask);
            var subjectStamp = subject.Enabled ? (AlignedSourceStamp?)AlignedSourceStamp.Capture(subject.Model) : null;
            bool CurrentSources() => footageStamp.Current() && (!maskStamp.HasValue || maskStamp.Value.Current()) &&
                (!subjectStamp.HasValue || subjectStamp.Value.Current());
            string ffmpeg = ActorVideo.executable("ffmpeg"), ffprobe = ActorVideo.executable("ffprobe");
            var lens = Lens(project);
            double tolerance = 1.1 / FrameRate();
            var cuts = (double[])project.shot_cuts.Clone();
            // The worker owns these collections until its awaited result
            // completes. Record only actual decoded frames and verified views.
            var decodedTimes = new Dictionary<double, double>();
            var verifiedTimes = new HashSet<double>();
            var exclusions = excludeMoving ? needed.ToDictionary(frame => frame.Time,
                frame => SweepExclusionPolygons(project, frame.Time, tolerance)) : null;
            var progress = new Progress<string>(message =>
            {
                if (_work == operation && IsInsideTree() && document == project && !operation.IsCancellationRequested)
                    _status.Text = message;
            });
            var (result, cloud, atlas) = await Task.Run(async () =>
            {
                using var decode = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                decode.CancelAfter(TimeSpan.FromSeconds(35));
                var index = await CompositeFootageDecoder.ReadIndex(ffprobe, file, decode.Token).ConfigureAwait(false);
                var baseMask = fixedMask.Length == 0 ? null : ReadProjectionMask(fixedMask, size, decode.Token);
                if (baseMask != null)
                    for (int i = 0; i < baseMask.Length; i++) baseMask[i] = baseMask[i] >= 128 ? byte.MaxValue : (byte)0;
                using var subjectSession = subject.Open();
                var used = new HashSet<double>();
                var cache = new Dictionary<double, FootageDepthSweep.View>();
                async Task<FootageDepthSweep.View?> Load(SweepFrame frame)
                {
                    double time = ResolveAlignedPresentation(index.Times, frame.Time) ?? double.NaN;
                    if (!AcceptSweepPresentation(frame.Time, time, tolerance * .5, cuts)) return null;
                    if (cache.TryGetValue(frame.Time, out var cached)) return cached;
                    if (!used.Add(time)) return null;
                    using var frameDecode = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
                    frameDecode.CancelAfter(TimeSpan.FromSeconds(35));
                    var decoded = await CompositeFootageDecoder.Decode(ffmpeg, file, time, size.X, size.Y,
                        frameDecode.Token, index.Color).ConfigureAwait(false);
                    var rgba = index.Color.LinearDecode ? LinearProjectionBytes(decoded, size.X, size.Y, frameDecode.Token) : decoded;
                    var pixels = new byte[size.X * size.Y];
                    for (int i = 0, row = 0; i < pixels.Length; i++, row += 4)
                        pixels[i] = (byte)((54 * rgba[row] + 183 * rgba[row + 1] + 19 * rgba[row + 2] + 128) >> 8);
                    byte[]? mask = exclusions != null && exclusions.TryGetValue(frame.Time, out var polygons)
                        ? RasterizeSweepExclusions(polygons, size) : null;
                    if (mask == null) mask = baseMask;
                    else if (baseMask != null)
                        for (int i = 0; i < mask.Length; i++) mask[i] = Math.Min(mask[i], baseMask[i]);
                    mask = FootageSubjectExclusion.Predict(subjectSession, subject, rgba, size, mask, operation.Token);
                    var view = new FootageDepthSweep.View(frame.Camera, pixels, voxelSize > 0 ? rgba : null, mask)
                        { PresentationTime = time };
                    cache.Add(frame.Time, view);
                    decodedTimes.Add(frame.Time, time);
                    return view;
                }
                if (range)
                {
                    var solved = new List<FootageDepthConsistency.DepthView>(needed.Length);
                    var lastUse = new Dictionary<double, int>(needed.Length);
                    for (int region = 0; region < plans.Length; region++)
                        foreach (var frame in plans[region])
                            lastUse[frame.Time] = region;
                    for (int region = 0; region < plans.Length; region++)
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        var plan = plans[region];
                        ((IProgress<string>)progress).Report($"Estimating region {region + 1}/{plans.Length} · {plan[0].Time:F2}s");
                        await SolveRegion(plan).ConfigureAwait(false);
                        // Depth results retain their color and mask, but the
                        // solver's grayscale raster is needed only until the
                        // frame's last use in an overlapping region.
                        foreach (var frame in plan)
                            if (lastUse[frame.Time] == region) cache.Remove(frame.Time);
                    }

                    async Task SolveRegion(SweepFrame[] plan)
                    {
                        // The plan's depth interval and source identity refer
                        // to its anchor. Do not silently substitute a peer if
                        // the exact anchor could not be decoded.
                        var anchor = await Load(plan[0]).ConfigureAwait(false);
                        if (anchor == null) return;
                        var group = new List<FootageDepthSweep.View>(plan.Length - 1);
                        foreach (var frame in plan.Skip(1))
                            if (await Load(frame).ConfigureAwait(false) is { } view) group.Add(view);
                        if (group.Count < 2) return;
                        var neighbors = group.ToArray();
                        var measured = FootageDepthSweep.Estimate(anchor, neighbors, size, lens, near, far, levels, operation.Token, recoverStereo);
                        if (measured == null || measured.ValidPixels == 0) return;
                        var witnesses = FootageDepthConsistency.SolvePeers(anchor, neighbors, size, lens, near, far, levels, operation.Token, recoverStereo);
                        var measuredViews = witnesses.Prepend(new FootageDepthConsistency.DepthView(anchor, measured,
                            (1 / near - 1 / far) / Math.Max(1, levels - 1), ProjectionMask: anchor.AnalysisMask));
                        foreach (var candidate in measuredViews)
                        {
                            int existing = solved.FindIndex(v => v.Camera == candidate.Camera);
                            var clean = candidate with { View = candidate.View with { Pixels = Array.Empty<byte>() } };
                            if (existing < 0) solved.Add(clean);
                            else if (candidate.Result.ValidPixels > solved[existing].Result.ValidPixels) solved[existing] = clean;
                        }
                    }
                    subjectSession?.Dispose();
                    ((IProgress<string>)progress).Report("Cross-checking depth and fusing points…");
                    var verified = FootageDepthFusion.VerifyViews(solved.ToArray(), size, lens, operation.Token);
                    foreach (var view in verified)
                        if (view.Result.ValidPixels > 0) verifiedTimes.Add(view.View.PresentationTime);
                    var fused = FootageDepthFusion.Fuse(verified, size, lens, voxelSize, operation.Token, balance: balance);
                    if (surfaceMesh && fused != null)
                        fused = FootageSurfaceFusion.Build(fused, verified, size, lens, voxelSize, operation.Token);
                    if (surfaceMesh && fused != null && simplifyError > 0)
                        fused = FootageSurfaceSimplifier.Simplify(fused, simplifyError, operation.Token);
                    var texture = output == SweepOutput.TexturedSurface && fused != null
                        ? FootageTextureAtlas.Bake(fused, verified, size, lens, voxelSize, operation.Token, balance, fillGaps, frameInset) : null;
                    return ((FootageDepthSweep.Result?)null, fused, texture);
                }
                var first = await Load(reference).ConfigureAwait(false);
                if (first == null) return ((FootageDepthSweep.Result?)null, (FootageDepthFusion.Cloud?)null,
                    (FootageTextureAtlas.Atlas?)null);
                var views = new List<FootageDepthSweep.View>(3);
                foreach (var frame in supporting)
                    if (await Load(frame).ConfigureAwait(false) is { } view) views.Add(view);
                subjectSession?.Dispose();
                var matches = views.ToArray();
                var initial = FootageDepthSweep.Estimate(first, matches, size, lens, near, far, levels, operation.Token, recoverStereo);
                if (voxelSize > 0 && initial != null)
                {
                    var referenceDepth = new FootageDepthConsistency.DepthView(first, initial,
                        (1 / near - 1 / far) / Math.Max(1, levels - 1), ProjectionMask: first.AnalysisMask);
                    var peers = FootageDepthConsistency.SolvePeers(first, matches, size, lens, near, far, levels, operation.Token, recoverStereo);
                    var solvedViews = FootageDepthFusion.VerifyViews(peers.Prepend(referenceDepth).ToArray(), size, lens, operation.Token);
                    foreach (var view in solvedViews)
                        if (view.Result.ValidPixels > 0) verifiedTimes.Add(view.View.PresentationTime);
                    var fused = FootageDepthFusion.Fuse(solvedViews, size, lens, voxelSize, operation.Token, balance: balance);
                    if (surfaceMesh && fused != null)
                        fused = FootageSurfaceFusion.Build(fused, solvedViews, size, lens, voxelSize, operation.Token);
                    if (surfaceMesh && fused != null && simplifyError > 0)
                        fused = FootageSurfaceSimplifier.Simplify(fused, simplifyError, operation.Token);
                    var texture = output == SweepOutput.TexturedSurface && fused != null
                        ? FootageTextureAtlas.Bake(fused, solvedViews, size, lens, voxelSize, operation.Token, balance, fillGaps, frameInset) : null;
                    return (initial, fused, texture);
                }
                var depth = verifyMatches && initial != null
                    ? FootageDepthConsistency.Verify(initial, first, matches, size, lens, near, far, levels, operation.Token, recoverStereo)
                    : initial;
                return (depth, null, null);
            }, operation.Token);
            if (_work != operation || project != document || !IsInsideTree() || operation.IsCancellationRequested) return;
            if (sourceSignature != ReconstructionSource(project) || !CurrentSources())
            {
                _status.Text = "Reconstruction inputs changed during processing. Estimate depth again.";
                return;
            }
            if (voxelSize > 0)
            {
                var decoded = needed.Where(frame => decodedTimes.ContainsKey(frame.Time)).ToArray();
                var sources = new Godot.Collections.Array<Godot.Collections.Dictionary>(decoded.Select(frame =>
                    new Godot.Collections.Dictionary { ["footage"] = project.footage, ["time"] = decodedTimes[frame.Time],
                        ["pose"] = frame.Camera, ["verified_depth"] = verifiedTimes.Contains(decodedTimes[frame.Time]),
                        ["subject_model"] = subject.Enabled ? subject.Model.GetFile() : "", ["subject_threshold"] = subject.Enabled ? subject.Threshold : 0f }));
                // Preview from an actually measured camera near the playhead,
                // not a failed or skipped planned region.
                double previewTime = decoded.Where(frame => verifiedTimes.Contains(decodedTimes[frame.Time]))
                    .OrderBy(frame => Math.Abs(decodedTimes[frame.Time] - reference.Time))
                    .Select(frame => decodedTimes[frame.Time]).DefaultIfEmpty(reference.Time).First();
                string title = surfaceMesh ? "Fused Footage Surface" : "Fused Footage Points";
                if (atlas != null) await SaveReconstructedMesh(project, atlas.Geometry, "Textured Footage Surface", false,
                    previewTime, cancellation: operation.Token, atlas: atlas, expectedSource: sourceSignature, sources: sources,
                    externalSourcesCurrent: CurrentSources);
                else if (cloud == null) _status.Text = "The views did not agree on enough depth for this output.";
                else await SaveReconstructedMesh(project, cloud.Geometry, title, false, previewTime, cloud.Colors, operation.Token,
                    expectedSource: sourceSignature, sources: sources, externalSourcesCurrent: CurrentSources);
                return;
            }
            if (result == null || result.ValidPixels == 0)
            {
                _status.Text = "No reliable depth found. Check the depth range, camera poses, and scene overlap.";
                return;
            }
            float[] channels = result.Depth;
            if (includeConfidence)
            {
                channels = new float[result.Depth.Length * 3];
                for (int i = 0; i < result.Depth.Length; i++)
                {
                    channels[3 * i] = result.Depth[i];
                    channels[3 * i + 1] = result.Confidence[i] / 255f;
                }
            }
            byte[] bytes = new byte[channels.Length * sizeof(float)];
            Buffer.BlockCopy(channels, 0, bytes, 0, bytes.Length);
            using var image = Image.CreateFromData(size.X, size.Y, false, includeConfidence ? Image.Format.Rgbf : Image.Format.Rf, bytes);
            await SaveDepthMap(project, operation, image, "Footage Depth", (double)result.ValidPixels / result.Depth.Length,
                KiwiFootageDepthMap.Method.Multiview, decodedTimes[reference.Time], reference.Camera, Lens(project), project.footage, includeConfidence,
                expectedSource: sourceSignature, externalSourcesCurrent: CurrentSources);
        }
        catch (OperationCanceledException)
        {
            if (!operation.IsCancellationRequested && IsInsideTree()) _status.Text = "The footage could not be decoded in time.";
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

    private static Vector2[][] SweepExclusionPolygons(MotionTrackingDocument project, double time, double tolerance)
    {
        var result = new List<Vector2[]>();
        foreach (var rectangle in project.camera_exclusion_regions)
        {
            if (!rectangle.HasArea() || !rectangle.Position.IsFinite() || !rectangle.Size.IsFinite()) continue;
            result.Add([rectangle.Position, new Vector2(rectangle.End.X, rectangle.Position.Y), rectangle.End,
                new Vector2(rectangle.Position.X, rectangle.End.Y)]);
        }
        foreach (var track in project.object_tracks) AddObject(track.region, track.samples, track.reference_time);
        if (project.object_tracks.Count == 0) AddObject(project.object_region, project.object_samples, project.object_reference_time);
        var people = new Dictionary<string, List<Vector2>>();
        foreach (var track in project.tracks)
        {
            string group = track.GetValueOrDefault("body_group", "").AsString();
            if (group.Length == 0) continue;
            var samples = ReadSamples(track);
            if (samples.Count == 0) continue;
            var sample = samples.MinBy(row => Math.Abs(row.Time - time));
            if (sample.Lost || !sample.Point.IsFinite() || Math.Abs(sample.Time - time) > tolerance ||
                !FootageShotCuts.SameShot(project.shot_cuts, sample.Time, time)) continue;
            if (!people.TryGetValue(group, out var points)) people[group] = points = new List<Vector2>();
            points.Add(sample.Point);
        }
        foreach (var person in people.Values)
        {
            if (person.Count < 3) continue;
            var min = person.Aggregate(Vector2.One, (corner, point) => corner.Min(point));
            var max = person.Aggregate(Vector2.Zero, (corner, point) => corner.Max(point));
            var margin = ((max - min) * .15f).Max(Vector2.One * .01f);
            min -= margin;
            max += margin;
            result.Add([min, new Vector2(max.X, min.Y), max, new Vector2(min.X, max.Y)]);
        }
        // Explicit moving point tracks also protect their immediate
        // neighborhood even when no object-region or body group exists.
        foreach (var track in project.tracks.Where(track => !IsStaticTrack(track) &&
            track.GetValueOrDefault("body_group", "").AsString().Length == 0))
        {
            var samples = ReadSamples(track);
            int index = Nearest(samples, time, tolerance);
            if (index < 0 || !samples[index].Observed ||
                !FootageShotCuts.SameShot(project.shot_cuts, samples[index].Time, time)) continue;
            var point = samples[index].Point;
            var margin = Vector2.One * .025f;
            var min = point - margin; var max = point + margin;
            result.Add([min, new Vector2(max.X, min.Y), max, new Vector2(min.X, max.Y)]);
        }
        return result.ToArray();

        void AddObject(Rect2 region, Godot.Collections.Array<Godot.Collections.Dictionary> samples, double reference)
        {
            if (!region.HasArea()) return;
            var row = ObjectObservationAt(samples, project.shot_cuts, time, tolerance);
            if (row != null && row.GetValueOrDefault("valid", false).AsBool() &&
                !row.GetValueOrDefault("identity_uncertain", false).AsBool() &&
                time - row.GetValueOrDefault("time", double.NegativeInfinity).AsDouble() <= tolerance)
            {
                var polygon = ObjectCorners(region, row.GetValueOrDefault("matrix", Array.Empty<double>()).AsFloat64Array());
                if (polygon.Length == 4 && polygon.All(point => point.IsFinite())) result.Add(polygon);
            }
            else if (Math.Abs(reference - time) <= tolerance * .5)
                result.Add([region.Position, new Vector2(region.End.X, region.Position.Y), region.End,
                    new Vector2(region.Position.X, region.End.Y)]);
        }
    }

    private static byte[]? RasterizeSweepExclusions(Vector2[][] polygons, Vector2I size)
    {
        if (polygons.Length == 0) return null;
        var mask = new byte[size.X * size.Y];
        Array.Fill(mask, byte.MaxValue);
        foreach (var polygon in polygons)
        {
            var min = polygon.Aggregate(Vector2.One, (corner, point) => corner.Min(point)).Clamp(Vector2.Zero, Vector2.One);
            var max = polygon.Aggregate(Vector2.Zero, (corner, point) => corner.Max(point)).Clamp(Vector2.Zero, Vector2.One);
            for (int y = (int)(min.Y * size.Y); y < Math.Min(size.Y, Mathf.CeilToInt(max.Y * size.Y)); y++)
            for (int x = (int)(min.X * size.X); x < Math.Min(size.X, Mathf.CeilToInt(max.X * size.X)); x++)
            {
                var at = new Vector2((x + .5f) / size.X, (y + .5f) / size.Y);
                bool inside = false;
                for (int i = 0, previous = polygon.Length - 1; i < polygon.Length; previous = i++)
                {
                    var a = polygon[previous];
                    var b = polygon[i];
                    if ((a.Y > at.Y) == (b.Y > at.Y)) continue;
                    if (at.X < a.X + (b.X - a.X) * (at.Y - a.Y) / (b.Y - a.Y)) inside = !inside;
                }
                if (inside) mask[y * size.X + x] = 0;
            }
        }
        return mask;
    }

    private async Task SaveDepthMap(MotionTrackingDocument project, CancellationTokenSource operation, Image image,
        string title, double coverage, KiwiFootageDepthMap.Method method, double time, Transform3D? camera,
        FootageCameraCalibration.Intrinsics lens, string source, bool confidence = false, Vector2 approximateRange = default,
        string secondaryImage = "", long? expectedSource = null,
        FootageMonocularDepthCalibration.Fit? monocularCalibration = null, int? depthUnitsOverride = null,
        double secondaryTime = -1, Transform3D? secondaryCamera = null, Func<bool>? externalSourcesCurrent = null,
        FootageCameraCalibration.Intrinsics? secondaryLens = null, bool localPairFrame = false, int pairInliers = 0, double pairRms = 0, bool pairPoseEstimated = false)
    {
        int depthUnits = depthUnitsOverride ?? (method == KiwiFootageDepthMap.Method.Monocular ? 3 :
            method == KiwiFootageDepthMap.Method.Stereo || project.metric_scale_known ? 1 : 2);
        var answer = await GodotRequest.Resolve(this, ActorProjectResourceSaveDialog.pick(this, "Save depth map",
            title, depthUnits == 1 && !secondaryCamera.HasValue ? "exr" : "res", false, new[] { "exr", "res", "tres" }, image));
        if (project != document || _work != operation || !IsInsideTree() || operation.IsCancellationRequested ||
            answer.VariantType != Variant.Type.Dictionary) return;
        if (expectedSource.HasValue && expectedSource.Value != ReconstructionSource(project) ||
            externalSourcesCurrent != null && !externalSourcesCurrent())
        {
            _status.Text = "Reconstruction inputs changed. The stale depth map was not saved.";
            return;
        }
        using var result = answer.AsGodotDictionary();
        string path = result.GetValueOrDefault("path", "").AsString();
        if (result.GetValueOrDefault("cancelled", true).AsBool() || path.Length == 0) return;
        string assetId = project.ReconstructionAssetId(path);
        long signature = expectedSource ?? ReconstructionSource(project);
        Error saved;
        if (path.GetExtension().Equals("exr", StringComparison.OrdinalIgnoreCase))
            saved = image.SaveExr(ProjectSettings.GlobalizePath(path), !confidence);
        else
        {
            using var asset = new KiwiFootageDepthMap
            {
                ResourceName = title, Samples = image, SourceMethod = method, FootagePath = source,
                SecondaryImage = secondaryImage, SourceTime = time, SecondarySourceTime = secondaryTime,
                HasSecondaryCamera = secondaryCamera.HasValue, SecondaryCameraPose = secondaryCamera ?? Transform3D.Identity,
                HasSecondaryLens = secondaryLens.HasValue, SecondaryVerticalFov = secondaryLens?.VerticalFov ?? lens.VerticalFov,
                SecondaryLensAspect = secondaryLens?.Aspect ?? lens.Aspect, SecondaryPrincipal = secondaryLens?.Principal ?? lens.Principal,
                SecondaryRadial = secondaryLens is { } other ? new Vector2((float)other.K1, (float)other.K2) : Vector2.Zero,
                SecondaryTangential = secondaryLens is { } tangent ? new Vector2((float)tangent.P1, (float)tangent.P2) : Vector2.Zero,
                SecondaryProjectionModel = (int)(secondaryLens?.Model ?? lens.Model),
                LocalPairFrame = localPairFrame, PairPoseEstimated = pairPoseEstimated, PairInlierCount = pairInliers, PairReprojectionRms = pairRms,
                ValidFraction = coverage, HasConfidence = confidence,
                DepthUnits = depthUnits,
                HasAlignedCamera = camera.HasValue, CameraPose = camera ?? Transform3D.Identity,
                VerticalFov = lens.VerticalFov, LensAspect = lens.Aspect, Principal = lens.Principal,
                Radial = new Vector2((float)lens.K1, (float)lens.K2), Tangential = new Vector2((float)lens.P1, (float)lens.P2),
                ProjectionModel = (int)lens.Model,
                ApproximateRange = approximateRange,
                CalibrationAnchorCount = monocularCalibration?.Anchors ?? 0,
                CalibrationInverseFit = monocularCalibration is { } fit ? new Vector2((float)fit.Slope, (float)fit.Offset) : Vector2.Zero,
                CalibrationInverseSupport = monocularCalibration is { } support ? new Vector2(support.Minimum, support.Maximum) : Vector2.Zero,
                CalibrationRelativeRms = monocularCalibration?.RelativeRms ?? 0,
                CalibrationMetricAnchors = monocularCalibration.HasValue && project.metric_scale_known
            };
            asset.SetMeta("reconstruction_asset_id", assetId);
            asset.SetMeta("reconstruction_document_id", project.reconstruction_id);
            saved = ResourceSaver.Save(asset, path, ResourceSaver.SaverFlags.Compress);
            if (saved == Error.Ok) FileOperationsNative.UpdateDepthThumbnail(path, asset);
        }
        if (saved == Error.Ok)
        {
            Godot.Collections.Array<Godot.Collections.Dictionary>? sources = null;
            if (secondaryCamera.HasValue)
                sources = new Godot.Collections.Array<Godot.Collections.Dictionary>
                {
                    new Godot.Collections.Dictionary { ["footage"] = source, ["time"] = time, ["pose"] = camera ?? Transform3D.Identity },
                    new Godot.Collections.Dictionary { ["footage"] = secondaryImage, ["time"] = secondaryTime, ["pose"] = secondaryCamera.Value,
                        ["local_pair_frame"] = localPairFrame, ["pose_estimated"] = pairPoseEstimated, ["pose_inliers"] = pairInliers, ["pose_rms"] = pairRms }
                };
            RecordSavedReconstruction(project, assetId, path, title, "depth", time, signature, depthUnits, sources);
        }
        string quality = method == KiwiFootageDepthMap.Method.Monocular ? "approximate single-frame estimate" :
            $"{coverage:P0} matched · {(depthUnits == 1 ? "meters" : "relative scale")}";
        _status.Text = saved == Error.Ok ? "Saved depth · " + quality : "Could not save depth · " + saved;
        if (saved == Error.Ok) LocalProjectFilesystem.update_root_folder();
    }
}
