using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private readonly record struct CameraSample(double Time, Transform3D Pose, double Error);

    private void CalibrateCamera()
    {
        if (_work != null || document.tracks.Count(IsStaticTrack) < 4)
        {
            _status.Text = "Track the four corners of a rectangular surface first.";
            return;
        }

        var dialog = new ConfirmationDialog { Title = "Calibrate Camera", OkButtonText = "Solve camera" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(340, 0) };
        dialog.AddChild(fields);
        var corners = new List<OptionButton>();
        foreach (string label in new[] { "Top left", "Top right", "Bottom right", "Bottom left" })
        {
            var picker = new OptionButton { FitToLongestItem = false, CustomMinimumSize = new Vector2(140, 0) };
            foreach (var track in document.tracks.Where(IsStaticTrack))
            {
                picker.AddItem(track.GetValueOrDefault("title", "Point").AsString());
                picker.SetItemMetadata(picker.ItemCount - 1, track["id"]);
            }
            picker.Select(corners.Count);
            corners.Add(picker);
            Setting(fields, label, picker);
        }

        var pattern = new OptionButton();
        pattern.AddItem("Tracked Rectangle");
        pattern.AddItem("Checkerboard");
        Setting(fields, "Reference target", pattern);
        var gridFields = new VBoxContainer { Visible = false };
        fields.AddChild(gridFields);
        var columns = new SpinBox { MinValue = 3, MaxValue = 18, Step = 1, Value = 9 };
        var rows = new SpinBox { MinValue = 3, MaxValue = 18, Step = 1, Value = 6 };
        var square = new SpinBox { MinValue = .001, MaxValue = 1, Step = .001, Suffix = " m", Value = .03 };
        var contrast = new SpinBox { MinValue = 8, MaxValue = 80, Step = 1, Value = 16 };
        Setting(gridFields, "Inner corners across", columns);
        Setting(gridFields, "Inner corners down", rows);
        Setting(gridFields, "Square size", square);
        Setting(gridFields, "Minimum corner contrast", contrast);
        gridFields.AddChild(new Label
        {
            Text = "Track the four outermost inner intersections. Use one shot with the board visible at several angles.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        });
        var width = new SpinBox { MinValue = .01, MaxValue = 10000, Value = document.calibration_size.X > 0 ? document.calibration_size.X : 2, Step = .01, Suffix = " m" };
        var height = new SpinBox { MinValue = .01, MaxValue = 10000, Value = document.calibration_size.Y > 0 ? document.calibration_size.Y : 1, Step = .01, Suffix = " m" };
        var lens = new SpinBox { MinValue = 5, MaxValue = 170, Value = document.camera_fov, Step = .001, Suffix = "°" };
        SpinBox LensValue(double value, double minimum, double maximum) =>
            new() { MinValue = minimum, MaxValue = maximum, Value = value, Step = .00001 };
        var centerX = LensValue(document.camera_principal.X, 0, 1);
        var centerY = LensValue(document.camera_principal.Y, 0, 1);
        var radial1 = LensValue(document.camera_radial.X, -1, 1);
        var radial2 = LensValue(document.camera_radial.Y, -1, 1);
        var tangential1 = LensValue(document.camera_tangential.X, -.15, .15);
        var tangential2 = LensValue(document.camera_tangential.Y, -.15, .15);
        var floor = new CheckButton { Text = "Place reference surface on the ground" };
        var rectangle = new VBoxContainer();
        fields.AddChild(rectangle);
        Setting(rectangle, "Surface width", width);
        Setting(rectangle, "Surface height", height);
        Setting(fields, "Vertical field of view", lens);
        var lensDetails = new FoldableContainer { Title = "Lens and Frame Geometry", Folded = true };
        fields.AddChild(lensDetails);
        var geometry = new VBoxContainer();
        lensDetails.AddChild(geometry);
        lensDetails.FoldingChanged += _ => dialog.ResetSize();
        var projection = new OptionButton();
        projection.AddItem("Rectilinear");
        projection.AddItem("Fisheye");
        projection.Select(Math.Clamp(document.camera_projection, 0, 1));
        Setting(geometry, "Lens projection", projection);
        var sourceGeometry = CompositeFootageGeometry.Read(_video);
        double aspect = document.camera_samples.Count > 0 ? document.camera_aspect : FootageAspect();
        var intrinsicAspect = new SpinBox
        {
            MinValue = .05, MaxValue = 20, Step = .0001, Value = Math.Clamp(aspect, .05, 20),
            TooltipText = "Normalized vertical focal length divided by normalized horizontal focal length. A calibrated lens can differ from the source display aspect."
        };
        Setting(geometry, "Normalized focal aspect", intrinsicAspect);
        double Horizontal(double vertical) => Mathf.RadToDeg(2 * Math.Atan(Math.Tan(Mathf.DegToRad(vertical * .5)) * intrinsicAspect.Value));
        double Vertical(double horizontal) => Mathf.RadToDeg(2 * Math.Atan(Math.Tan(Mathf.DegToRad(horizontal * .5)) / intrinsicAspect.Value));
        var horizontal = new SpinBox
        {
            MinValue = .01, MaxValue = 179.99, Step = .001, Suffix = "°",
            Value = Horizontal(lens.Value)
        };
        Setting(geometry, "Horizontal field of view", horizontal);
        horizontal.ValueChanged += value =>
        {
            lens.Value = Vertical(value);
            horizontal.SetValueNoSignal(Horizontal(lens.Value));
        };
        lens.ValueChanged += value => horizontal.SetValueNoSignal(Horizontal(value));
        intrinsicAspect.ValueChanged += _ => horizontal.SetValueNoSignal(Horizontal(lens.Value));
        if (sourceGeometry.Size.Y > 0 && sourceGeometry.Size.X > 0)
        {
            double Focal(double vertical) => sourceGeometry.Size.Y * .5 / Math.Tan(Mathf.DegToRad(vertical * .5));
            var focal = new SpinBox { MinValue = Focal(170), MaxValue = Focal(5), Step = .01, Suffix = " px", Value = Focal(lens.Value) };
            Setting(geometry, "Vertical focal length", focal);
            focal.ValueChanged += value => lens.Value = Mathf.RadToDeg(2 * Math.Atan(sourceGeometry.Size.Y * .5 / value));
            lens.ValueChanged += value => focal.SetValueNoSignal(Focal(value));
            geometry.AddChild(new Label
            {
                Text = $"{sourceGeometry.Size.X} × {sourceGeometry.Size.Y} · {sourceGeometry.PixelAspect:F3} pixel aspect"
            });
        }
        Setting(fields, "Horizontal lens center", centerX);
        Setting(fields, "Vertical lens center", centerY);
        Setting(fields, "Radial K1", radial1);
        Setting(fields, "Radial K2", radial2);
        Setting(fields, "Tangential P1", tangential1);
        Setting(fields, "Tangential P2", tangential2);
        void SyncProjection() => tangential1.Editable = tangential2.Editable = projection.Selected == 0;
        projection.ItemSelected += _ => SyncProjection();
        SyncProjection();
        var compareLens = new Button { Text = "Preview at Playhead…" };
        fields.AddChild(compareLens);
        compareLens.Pressed += () =>
        {
            bool rectilinear = projection.Selected == 0;
            PreviewLens(new FootageCameraCalibration.Intrinsics(lens.Value, intrinsicAspect.Value,
                new Vector2((float)centerX.Value, (float)centerY.Value), radial1.Value, radial2.Value,
                rectilinear ? tangential1.Value : 0, rectilinear ? tangential2.Value : 0,
                (FootageCameraCalibration.ProjectionModel)projection.Selected), dialog);
        };
        var estimate = new CheckButton { Text = "Estimate field of view and lens center",
            TooltipText = "Uses the four tracked board corners in several frames with different camera angles." };
        fields.AddChild(estimate);
        var estimateAspect = new CheckButton { Text = "Estimate both focal lengths (unknown focal aspect)", ButtonPressed = true,
            TooltipText = "Requires several independent tilted board views. Turn off to lock the calibrated focal aspect." };
        fields.AddChild(estimateAspect);
        void UpdateLensFit() => estimateAspect.Visible = pattern.Selected == 1 || estimate.ButtonPressed;
        estimate.Toggled += _ => { UpdateLensFit(); dialog.ResetSize(); };
        UpdateLensFit();
        pattern.ItemSelected += index =>
        {
            gridFields.Visible = index == 1;
            rectangle.Visible = estimate.Visible = index == 0;
            UpdateLensFit();
            dialog.ResetSize();
        };
        var load = new Button { Text = "Load lens preset…" };
        fields.AddChild(load);
        var presetStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        fields.AddChild(presetStatus);
        load.Pressed += async () =>
        {
            if (await ChooseLensPreset(dialog, presetStatus) is not { } selected) return;
            intrinsicAspect.Value = selected.Aspect;
            lens.Value = selected.VerticalFov;
            centerX.Value = selected.Principal.X;
            centerY.Value = selected.Principal.Y;
            radial1.Value = selected.K1;
            radial2.Value = selected.K2;
            tangential1.Value = selected.P1;
            tangential2.Value = selected.P2;
            projection.Select((int)selected.Model);
            SyncProjection();
        };
        fields.AddChild(floor);
        var measured = new CheckButton { Text = "Dimensions were measured in meters", ButtonPressed = document.metric_scale_known };
        fields.AddChild(measured);
        var project = document;
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var ids = corners.Select(picker => picker.GetItemMetadata(picker.Selected).AsString()).ToArray();
            FootageCheckerboardCalibration.Grid? grid = pattern.Selected == 1
                ? new((int)columns.Value, (int)rows.Value, (float)square.Value, (float)contrast.Value) : null;
            if (project == document) _ = SolveCameraAsync(ids, new Vector2((float)width.Value, (float)height.Value), lens.Value, floor.ButtonPressed,
                new Vector2((float)centerX.Value, (float)centerY.Value), new Vector2((float)radial1.Value, (float)radial2.Value),
                projection.Selected == 0 ? new Vector2((float)tangential1.Value, (float)tangential2.Value) : Vector2.Zero,
                estimate.ButtonPressed, grid, (FootageCameraCalibration.ProjectionModel)projection.Selected, measured.ButtonPressed,
                intrinsicAspect.Value, estimateAspect.ButtonPressed && (grid.HasValue || estimate.ButtonPressed));
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private async Task<FootageCameraCalibration.Intrinsics?> ChooseLensPreset(ConfirmationDialog dialog, Label status)
    {
        using var property = ActorProperty.create("calibration", "Lens preset", "");
        property.options["extensions"] = new[] { "tres", "res" };
        property.options["native_resource_types"] = new[] { nameof(KiwiCameraCalibrationPreset) };
        var reply = await GodotRequest.Resolve(dialog, ActorProjectFilePicker.pick(dialog, property, "Choose a lens preset"));
        if (!GodotObject.IsInstanceValid(dialog) || dialog.IsQueuedForDeletion() || reply.VariantType != Variant.Type.String) return null;
        string path = reply.AsString();
        if (path.Length == 0 || path == ActorProjectFilePicker.EMPTY_RESOURCE) return null;
        if (ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore) is not KiwiCameraCalibrationPreset preset || !preset.IsValid())
        {
            status.Text = "Choose a valid camera calibration preset.";
            return null;
        }
        using (preset)
        {
            var frame = CompositeFootageGeometry.Read(_video);
            if (!preset.MatchesFrame(frame.Size, frame.PixelAspect))
            {
                status.Text = "This preset uses a different oriented frame geometry or pixel aspect.";
                return null;
            }
            status.Text = path.GetFile().GetBaseName();
            return preset.Lens;
        }
    }

    private async Task SaveLensPreset()
    {
        if (_work != null) return;
        var project = document;
        if (project.camera_samples.Count == 0)
        {
            _status.Text = "Calibrate the camera or solve a camera track first.";
            return;
        }
        var sourceGeometry = CompositeFootageGeometry.Read(_video);
        using var preset = new KiwiCameraCalibrationPreset
        {
            ResourceName = "Camera Calibration",
            VerticalFov = project.camera_fov, LensAspect = project.camera_aspect,
            Principal = project.camera_principal, Radial = project.camera_radial, Tangential = project.camera_tangential,
            ProjectionModel = project.camera_projection,
            FrameSize = sourceGeometry.Size, FramePixelAspect = sourceGeometry.PixelAspect
        };
        if (!preset.IsValid()) { _status.Text = "The current lens values cannot be saved as a preset."; return; }
        var answer = await GodotRequest.Resolve(this, ActorProjectResourceSaveDialog.pick(this, "Save lens preset",
            "Camera Calibration", "tres", false, new[] { "tres", "res" }, preset));
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || project != document ||
            answer.VariantType != Variant.Type.Dictionary) return;
        using var result = answer.AsGodotDictionary();
        string target = result.GetValueOrDefault("path", "").AsString();
        if (result.GetValueOrDefault("cancelled", true).AsBool() || target.Length == 0) return;
        var error = ResourceSaver.Save(preset, target);
        _status.Text = error == Error.Ok ? "Lens preset saved." : $"Could not save the lens preset ({error}).";
        if (error == Error.Ok) LocalProjectFilesystem.update_root_folder();
    }

    private double FootageAspect()
    {
        var geometry = CompositeFootageGeometry.Read(_video);
        if (geometry.Size.X <= 0 || geometry.Size.Y <= 0) return 1;
        return Math.Clamp((double)geometry.Size.X * geometry.PixelAspect / geometry.Size.Y, .05, 20);
    }

    internal async Task SolveCameraAsync(string[] ids, Vector2 size, double fov, bool horizontal,
        Vector2? principal = null, Vector2 radial = default, Vector2 tangential = default, bool estimateLens = false,
        FootageCheckerboardCalibration.Grid? grid = null,
        FootageCameraCalibration.ProjectionModel projection = FootageCameraCalibration.ProjectionModel.Rectilinear,
        bool measuredScale = false, double? intrinsicAspect = null, bool estimateAspect = false)
    {
        if (_work != null || ids.Length != 4 || ids.Distinct().Count() != 4)
        {
            _status.Text = "Choose four distinct corner tracks.";
            return;
        }
        var cornerTracks = new List<Sample[]>();
        foreach (var id in ids)
        {
            var track = document.tracks.FirstOrDefault(item => item.GetValueOrDefault("id", "").AsString() == id);
            if (track == null || !IsStaticTrack(track))
            {
                _status.Text = "Choose four included tracks from the static reference surface.";
                return;
            }
            cornerTracks.Add(ReadCameraSamples(document, track).Where(sample => double.IsFinite(sample.Time)).OrderBy(sample => sample.Time).ToArray());
        }
        var lens = new FootageCameraCalibration.Intrinsics(fov, intrinsicAspect ?? FootageAspect(), principal ?? Vector2.One / 2,
            radial.X, radial.Y, tangential.X, tangential.Y, projection);
        if (!FootageCameraCalibration.Valid(lens))
        {
            _status.Text = "Choose valid focal and distortion values for the lens model.";
            return;
        }
        Transform3D plane = horizontal
            ? new Transform3D(new Basis(Vector3.Right, -Mathf.Pi / 2), Vector3.Zero)
            : Transform3D.Identity;
        double time = document.cursor;
        double frameRate = FrameRate(), duration = Duration();
        double tolerance = .55 / frameRate;
        var raster = grid.HasValue ? DecodeDimensions() : Vector2I.Zero;
        var decoder = grid.HasValue ? ActorVideo.executable("ffmpeg") : "";
        var source = grid.HasValue ? ProjectSettings.GlobalizePath(document.footage) : "";
        if (grid is { } checkerboard)
        {
            if (!checkerboard.Valid || decoder.Length == 0 || raster.X < 11 || raster.Y < 11)
            {
                _status.Text = "Checkerboard calibration needs valid board dimensions and footage that FFmpeg can open.";
                return;
            }
            size = checkerboard.Size;
        }
        var project = document;
        var cuts = (double[])project.shot_cuts.Clone();
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        _status.Text = grid.HasValue ? "Detecting checkerboard intersections…" :
            estimateLens ? "Estimating lens from tracked board corners…" : "Matching camera…";
        try
        {
            var samples = await Task.Run(async () =>
            {
                var frames = cornerTracks[0].Select(sample => sample.Time)
                    .Where(at => FootageShotCuts.SameShot(cuts, time, at)).Distinct()
                    .OrderBy(at => Math.Abs(at - time)).Take(640).OrderBy(at => at);
                var observations = new List<(double Time, Vector2[] Corners)>();
                foreach (double at in frames)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var corners = new Vector2[4];
                    bool valid = true;
                    for (int i = 0; i < corners.Length; i++)
                    {
                        int index = Nearest(cornerTracks[i], at, tolerance);
                        if (index < 0 || !cornerTracks[i][index].Observed ||
                            !FootageShotCuts.SameShot(cuts, at, cornerTracks[i][index].Time)) { valid = false; break; }
                        corners[i] = cornerTracks[i][index].Point;
                    }
                    if (valid) observations.Add((at, corners));
                }
                var sameShot = observations.Where(item => FootageShotCuts.SameShot(cuts, time, item.Time)).ToArray();
                FootageCheckerboardCalibration.Fit? gridFit = null;
                var attempts = new List<(double Time, FootageCheckerboardCalibration.View? Detected)>();
                int detectedViews = 0;
                FootageCameraCalibration.Intrinsics? cameraLens;
                if (grid is { } board)
                {
                    int count = Math.Min(12, sameShot.Length);
                    var views = new List<FootageCheckerboardCalibration.View>();
                    if (count >= 5)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            operation.Token.ThrowIfCancellationRequested();
                            var (at, anchors) = sameShot[i * (sameShot.Length - 1) / (count - 1)];
                            double from = Math.Max(0, at - .85 / frameRate);
                            double to = Math.Min(duration, at + 1.2 / frameRate);
                            if (to <= from) continue;
                            var decoded = await FootageTrackingDecode.Read(decoder, source, raster.X, raster.Y,
                                from, to, operation.Token, lowResource: true).ConfigureAwait(false);
                            var frame = decoded.MinBy(entry => Math.Abs(entry.Seconds - at));
                            if (frame == null || Math.Abs(frame.Seconds - at) > tolerance ||
                                FootageCheckerboardCalibration.Detect(frame.Image, at, board, anchors, lens, operation.Token) is not { } view)
                            {
                                attempts.Add((at, null));
                                continue;
                            }
                            attempts.Add((at, view));
                            views.Add(view);
                        }
                        detectedViews = views.Count;
                        gridFit = FootageCheckerboardCalibration.Estimate(lens, board, views, raster, operation.Token, estimateAspect);
                    }
                    cameraLens = gridFit?.Lens;
                }
                else cameraLens = estimateLens ? FootageBoardLens.Fit(lens, size, sameShot.Select(item => item.Corners).ToArray(), operation.Token, estimateAspect) : lens;
                var results = new List<CameraSample>();
                if (cameraLens is { } calibratedLens)
                    foreach (var (at, corners) in observations)
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        var calibratedFrame = gridFit is { } fit && fit.Frames.TryGetValue(at, out var fitted)
                            ? fitted : FootageCameraCalibration.Solve(calibratedLens, size, corners);
                        if (calibratedFrame is { } calibrated)
                            results.Add(new CameraSample(at, plane * calibrated.Camera, calibrated.ReprojectionError));
                    }
                return (Lens: cameraLens, Samples: results, GridFit: gridFit, Attempts: attempts, Detected: detectedViews);
            }, operation.Token);
            if (project != document || _work != operation || signature != ReconstructionSource(project)) return;
            if (samples.Lens is not { } resolvedLens || samples.Samples.Count == 0)
            {
                _status.Text = grid.HasValue
                    ? $"Checkerboard solve failed. Detected {samples.Detected} of {samples.Attempts.Count} sampled views. Use at least five sharp, tilted views."
                    : samples.Lens == null ? "Lens estimation needs independent board tilts around both axes in one shot. Lock the focal aspect if it is known."
                    : "The corner tracks have no consistent camera solution.";
                return;
            }
            var before = document.Snapshot();
            StoreLens(document, resolvedLens);
            document.metric_scale_known = measuredScale;
            document.calibration_report = samples.GridFit is { } report && grid is { } fittedGrid
                ? CheckerboardReport(fittedGrid, raster, samples.Attempts, report) : new Settings();
            document.calibration_size = size;
            document.calibration_plane = plane;
            document.camera_samples.Clear();
            document.camera_original_samples.Clear();
            document.camera_original_points.Clear();
            document.reconstructed_points.Clear();
            foreach (var sample in samples.Samples)
                document.camera_samples.Add(new Settings { ["time"] = sample.Time, ["pose"] = sample.Pose, ["error"] = sample.Error });
            _status.Text = samples.GridFit is { } checkedGrid
                ? $"Checkerboard · {checkedGrid.Frames.Count}/{samples.Attempts.Count} views accepted · {checkedGrid.MeanError:F2} px at {raster.X} × {raster.Y}"
                : $"Matched {samples.Samples.Count} frames · mean error {samples.Samples.Average(sample => sample.Error):P2}";
            Commit(before, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; Refresh(); }
        }
    }

    internal static FootageCameraCalibration.Intrinsics Lens(MotionTrackingDocument document) =>
        new(document.camera_fov, document.camera_aspect, document.camera_principal, document.camera_radial.X, document.camera_radial.Y,
            document.camera_tangential.X, document.camera_tangential.Y, (FootageCameraCalibration.ProjectionModel)document.camera_projection);

    private static void StoreLens(MotionTrackingDocument project, FootageCameraCalibration.Intrinsics lens)
    {
        project.camera_fov = lens.VerticalFov;
        project.camera_aspect = lens.Aspect;
        project.camera_principal = lens.Principal;
        project.camera_radial = new Vector2((float)lens.K1, (float)lens.K2);
        project.camera_tangential = new Vector2((float)lens.P1, (float)lens.P2);
        project.camera_projection = (int)lens.Model;
    }

    internal static Transform3D? CameraAt(MotionTrackingDocument document, double time, double maximumGap)
        => SampleCamera(document, time, maximumGap, out _);

    internal static Transform3D? CameraAt(MotionTrackingDocument document, double time, double maximumGap, out double residual)
        => SampleCamera(document, time, maximumGap, out residual, readResidual: true);

    private static Transform3D? SampleCamera(MotionTrackingDocument document, double time, double maximumGap,
        out double residual, bool readResidual = false)
    {
        residual = double.NaN;
        var samples = document.camera_samples;
        if (samples.Count == 0 || !double.IsFinite(time) || double.IsNaN(maximumGap) || maximumGap < 0) return null;
        int lo = 0, hi = samples.Count - 1;
        double Time(int index) => samples[index]["time"].AsDouble();
        // A filtered pose no longer has the original solve's measured residual.
        double Error(int index) => samples[index].GetValueOrDefault("smoothed", false).AsBool()
            ? double.NaN : samples[index].GetValueOrDefault("error", double.NaN).AsDouble();
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Time(mid) < time) lo = mid + 1;
            else hi = mid;
        }
        double after = Time(lo);
        double before = lo > 0 ? Time(lo - 1) : double.NegativeInfinity;
        bool Usable(int index)
        {
            var row = samples[index];
            if (!row.GetValueOrDefault("valid", true).AsBool() || !row.ContainsKey("pose")) return false;
            var pose = row["pose"].AsTransform3D();
            return FootageCameraCalibration.ValidCamera(pose);
        }
        bool beforeInShot = lo > 0 && double.IsFinite(before) && Usable(lo - 1) && FootageShotCuts.SameShot(document.shot_cuts, before, time);
        bool afterInShot = double.IsFinite(after) && Usable(lo) && FootageShotCuts.SameShot(document.shot_cuts, after, time);
        if (!afterInShot && double.IsFinite(after) && Math.Abs(after - time) < 1e-6) return null;
        if (beforeInShot && afterInShot && before <= time && time <= after && after - before <= maximumGap * 2)
        {
            var a = samples[lo - 1]["pose"].AsTransform3D();
            var b = samples[lo]["pose"].AsTransform3D();
            double weight = (time - before) / Math.Max(.000001, after - before);
            if (readResidual)
            {
                double left = Error(lo - 1), right = Error(lo);
                residual = weight <= 0 ? left : weight >= 1 ? right : left + (right - left) * weight;
            }
            return a.InterpolateWith(b, (float)weight);
        }
        if (beforeInShot && (!afterInShot || Math.Abs(before - time) < Math.Abs(after - time))) lo--;
        else if (!afterInShot) return null;
        if (!(Math.Abs(Time(lo) - time) <= maximumGap)) return null;
        if (readResidual) residual = Error(lo);
        return samples[lo]["pose"].AsTransform3D();
    }
}
