using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private void OpenRelativeCamera()
    {
        if (_work != null || document.tracks.Count(IsStaticTrack) < 8)
        {
            _status.Text = "Track at least eight static features across both views.";
            return;
        }
        double duration = _video.GetValueOrDefault("duration", 0.0).AsDouble();
        var dialog = new ConfirmationDialog { Title = "Camera from Two Views", OkButtonText = "Solve camera" };
        AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        dialog.AddChild(fields);
        var first = new SpinBox { MinValue = 0, MaxValue = duration, Step = .001, Suffix = " s" };
        var second = new SpinBox { MinValue = 0, MaxValue = duration, Step = .001, Suffix = " s",
            Value = document.cursor > 0 ? document.cursor : Math.Min(duration, 1) };
        var baseline = new SpinBox { MinValue = .001, MaxValue = 10000, Step = .001, Value = 1,
            TooltipText = "Distance the camera moved between the views. Use 1 for an arbitrary scale." };
        var fov = new SpinBox { MinValue = 5, MaxValue = 170, Step = .001, Value = document.camera_fov, Suffix = "°" };
        var automatic = new CheckButton { Text = "Find views automatically",
            TooltipText = "Search the shot at the playhead for two frames with reliable parallax. The travel distance sets the scale." };
        fields.AddChild(automatic);
        Setting(fields, "First view", first);
        Setting(fields, "Second view", second);
        Setting(fields, "Camera travel distance", baseline);
        var measured = new CheckButton { Text = "Travel distance was measured in meters" };
        fields.AddChild(measured);
        Setting(fields, "Vertical field of view", fov);
        var preset = new Button { Text = "Load lens preset…" };
        fields.AddChild(preset);
        var presetStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        fields.AddChild(presetStatus);
        FootageCameraCalibration.Intrinsics? selectedLens = null;
        preset.Pressed += async () =>
        {
            if (await ChooseLensPreset(dialog, presetStatus) is not { } values) return;
            selectedLens = values;
            fov.Value = values.VerticalFov;
        };
        automatic.Toggled += enabled => { first.Editable = second.Editable = !enabled; };
        var project = document;
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (project == document) _ = SolveRelativeCamera(first.Value, second.Value, baseline.Value, fov.Value,
                automatic.ButtonPressed, selectedLens, measured.ButtonPressed);
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    internal static FootageCameraCalibration.Intrinsics RelativeSolveLens(MotionTrackingDocument project,
        double frameAspect, double fieldOfView, FootageCameraCalibration.Intrinsics? preset)
    {
        var existing = Lens(project);
        // Preserve normalized calibrated intrinsics instead of replacing
        // Fx/Fy with the display aspect when applying a preset or re-solving.
        var selected = preset ?? (project.camera_samples.Count > 0 ? existing : existing with { Aspect = frameAspect });
        return selected with { VerticalFov = fieldOfView };
    }

    internal async Task SolveRelativeCamera(double first, double second, double baseline, double fieldOfView,
        bool automatic = false, FootageCameraCalibration.Intrinsics? preset = null, bool measuredScale = false)
    {
        if (_work != null) return;
        double frameTolerance = .55 / FrameRate();
        var project = document;
        var shot = FootageShotCuts.Bounds(project.shot_cuts, project.cursor);
        var samples = project.tracks.Where(IsStaticTrack).Take(128).DistinctBy(track => track.GetValueOrDefault("id", "").AsString()).Select(track => (
            Id: track["id"].AsString(), Name: track.GetValueOrDefault("title", "Feature").AsString(),
            Samples: ReadCameraSamples(project, track).Where(sample => double.IsFinite(sample.Time))
                .OrderBy(sample => sample.Time).ToArray())).ToArray();
        double Snap(double time) => samples.Select(item =>
            {
                int index = Nearest(item.Samples, time, frameTolerance);
                return index >= 0 && item.Samples[index].Observed
                    ? item.Samples[index].Time : double.NaN;
            })
            .Where(double.IsFinite).GroupBy(at => at).OrderByDescending(group => group.Count())
            .Select(group => group.Key).DefaultIfEmpty(double.NaN).First();
        FootageRelativePose.Pair[] pairs = Array.Empty<FootageRelativePose.Pair>();
        if (!automatic)
        {
            first = Snap(first);
            second = Snap(second);
            if (!double.IsFinite(first + second) || second - first <= .00001)
            {
                _status.Text = "Choose an earlier and a later view with tracked points.";
                return;
            }
            if (!FootageShotCuts.SameShot(project.shot_cuts, first, second))
            {
                _status.Text = "Choose both views within the same shot.";
                return;
            }
            pairs = samples.Select(item =>
                (item.Id, First: Nearest(item.Samples, first, frameTolerance), Second: Nearest(item.Samples, second, frameTolerance), item.Samples))
                .Where(item => item.First >= 0 && item.Second >= 0 &&
                    item.Samples[item.First].Observed && item.Samples[item.Second].Observed &&
                    item.Samples[item.First].Point.IsFinite() && item.Samples[item.Second].Point.IsFinite() &&
                    FootageShotCuts.SameShot(project.shot_cuts, first, item.Samples[item.First].Time) &&
                    FootageShotCuts.SameShot(project.shot_cuts, second, item.Samples[item.Second].Time))
                .Select(item => new FootageRelativePose.Pair(
                    item.Id, item.Samples[item.First].Point, item.Samples[item.Second].Point)).ToArray();
            if (pairs.Length < 8)
            {
                _status.Text = "The chosen views need eight matching static features.";
                return;
            }
        }

        var lens = RelativeSolveLens(project, FootageAspect(), fieldOfView, preset);
        double tolerance = Math.Clamp(2 / _video.GetValueOrDefault("height", 720.0).AsDouble(), .001, .006);
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        _forward.Disabled = _backward.Disabled = true;
        _stop.Disabled = false;
        _status.Text = automatic ? "Finding camera views with parallax…" : "Solving the two camera views…";
        try
        {
            var result = await Task.Run<FootageRelativePose.ViewPair?>(() =>
            {
                if (!automatic)
                    return FootageRelativePose.Solve(lens, pairs, baseline, tolerance, operation.Token) is { } manual
                        ? new FootageRelativePose.ViewPair(first, second, manual) : null;
                var frames = new SortedDictionary<double, Dictionary<string, Vector2>>();
                foreach (var track in samples)
                foreach (var sample in track.Samples)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    if (!sample.Observed || sample.Time < shot.Start || sample.Time >= shot.End) continue;
                    if (!frames.TryGetValue(sample.Time, out var observations)) frames.Add(sample.Time, observations = new());
                    observations[track.Id] = sample.Point;
                }
                return FootageRelativePose.FindViews(lens, frames.Where(frame => frame.Value.Count >= 8)
                    .Select(frame => new FootageRelativePose.Frame(frame.Key, frame.Value)).ToArray(), baseline, tolerance, operation.Token);
            }, operation.Token);
            if (_work != operation || document != project || ReconstructionSource(project) != signature) return;
            if (result is not { } solvedPair)
            {
                _status.Text = "No reliable solve. Choose more static points at different depths and views with wider camera movement.";
                return;
            }
            var before = project.Snapshot();
            var solution = solvedPair.Solution;
            StoreLens(project, lens);
            project.metric_scale_known = measuredScale;
            project.calibration_plane = Transform3D.Identity;
            project.calibration_size = Vector2.Zero;
            project.camera_samples.Clear();
            project.camera_original_samples.Clear();
            project.camera_original_points.Clear();
            project.calibration_report = new Settings();
            project.camera_samples.Add(new Settings { ["time"] = solvedPair.First, ["pose"] = Transform3D.Identity,
                ["error"] = solution.Error, ["anchor"] = true });
            project.camera_samples.Add(new Settings { ["time"] = solvedPair.Second, ["pose"] = solution.Camera,
                ["error"] = solution.Error, ["anchor"] = true });
            project.reconstructed_points.Clear();
            var names = samples.ToDictionary(item => item.Id, item => item.Name);
            foreach (var point in solution.Points)
                project.reconstructed_points.Add(new Settings
                    { ["track_id"] = point.Id, ["title"] = names[point.Id], ["position"] = point.World, ["inliers"] = 2, ["error"] = point.Error });
            _status.Text = $"Solved {solvedPair.First:0.###} s and {solvedPair.Second:0.###} s · {solution.Points.Length} static points";
            Commit(before, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; Refresh(); }
        }
    }

    internal async Task ExtendCameraTrack()
    {
        if (_work != null) return;
        var project = document;
        if (project.camera_original_samples.Count > 0)
        {
            _status.Text = "Restore the original camera solve before solving additional frames.";
            return;
        }
        if (project.camera_samples.Count == 0 || project.reconstructed_points.Count < 6)
        {
            _status.Text = "Solve two views or anchor a metric depth frame with at least six reconstructed points first.";
            return;
        }

        var worldPoints = project.reconstructed_points.DistinctBy(point => point["track_id"].AsString())
            .ToDictionary(point => point["track_id"].AsString(), point => point["position"].AsVector3());
        var frames = new SortedDictionary<double, List<FootageCameraResection.Observation>>();
        foreach (var track in project.tracks.Where(IsStaticTrack).DistinctBy(track => track["id"].AsString()))
        {
            if (!worldPoints.TryGetValue(track["id"].AsString(), out var world) || !world.IsFinite()) continue;
            foreach (var sample in ReadCameraSamples(project, track)
                .Where(sample => sample.Observed).DistinctBy(sample => sample.Time))
            {
                if (!frames.TryGetValue(sample.Time, out var points)) frames.Add(sample.Time, points = new());
                points.Add(new FootageCameraResection.Observation(world, sample.Point));
            }
        }
        double[] anchors = project.camera_samples.Select(sample => sample["time"].AsDouble()).OrderBy(time => time).ToArray();
        int TrackDirection(double time)
        {
            int next = ~Array.BinarySearch(anchors, time);
            bool before = next > 0 && FootageShotCuts.SameShot(project.shot_cuts, time, anchors[next - 1]);
            bool after = next < anchors.Length && FootageShotCuts.SameShot(project.shot_cuts, time, anchors[next]);
            if (!before && !after) return -1;
            int closest = before && (!after || time - anchors[next - 1] <= anchors[next] - time) ? next - 1 : next;
            return closest * 2 + (time < anchors[closest] ? 0 : 1);
        }
        var inputs = frames.Where(frame => frame.Value.Count >= 6 && Array.BinarySearch(anchors, frame.Key) < 0)
            .Select(frame => (Time: frame.Key, Branch: TrackDirection(frame.Key),
                Seed: CameraAt(project, frame.Key, double.PositiveInfinity), Points: frame.Value.ToArray()))
            .Where(frame => frame.Seed.HasValue && frame.Branch >= 0)
            .OrderBy(frame => Math.Abs(frame.Time - anchors[frame.Branch / 2])).ToArray();
        if (inputs.Length == 0)
        {
            _status.Text = "Track the reconstructed points in additional footage frames first.";
            return;
        }
        var lens = Lens(project);
        double tolerance = Math.Clamp(3 / _video.GetValueOrDefault("height", 720.0).AsDouble(), .001, .008);
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        _forward.Disabled = _backward.Disabled = true;
        _stop.Disabled = false;
        _status.Text = "Extending the camera track…";
        try
        {
            var solved = await Task.Run(() =>
            {
                var solvedFrames = new List<(double Time, FootageCameraResection.Result Result)>();
                var preceding = new Transform3D?[anchors.Length * 2];
                foreach (var frame in inputs)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var solution = FootageCameraResection.Solve(lens, frame.Points, frame.Seed!.Value, tolerance, operation.Token);
                    if ((solution == null || solution.Value.Inliers < frame.Points.Length * .9 || solution.Value.Error > tolerance * .25) &&
                        preceding[frame.Branch] is { } neighbor &&
                        FootageCameraResection.Solve(lens, frame.Points, neighbor, tolerance, operation.Token) is { } alternate &&
                        (solution == null || alternate.Inliers > solution.Value.Inliers ||
                            alternate.Inliers == solution.Value.Inliers && alternate.Error < solution.Value.Error))
                        solution = alternate;
                    if (solution is not { } result) continue;
                    preceding[frame.Branch] = result.Camera;
                    solvedFrames.Add((frame.Time, result));
                }
                return solvedFrames;
            }, operation.Token);
            if (_work != operation || document != project || ReconstructionSource(project) != signature) return;
            if (solved.Count == 0)
            {
                _status.Text = "No additional frames had a reliable match to the reconstructed points.";
                return;
            }
            var before = project.Snapshot();
            var rows = (project.camera_original_samples.Count > 0 ? project.camera_original_samples : project.camera_samples).ToList();
            foreach (var item in solved)
                rows.Add(new Settings { ["time"] = item.Time, ["pose"] = item.Result.Camera,
                    ["error"] = item.Result.Error, ["inliers"] = item.Result.Inliers });
            project.camera_samples.Clear();
            project.camera_original_samples.Clear();
            project.camera_original_points.Clear();
            project.calibration_report = new Settings();
            foreach (var row in rows.OrderBy(row => row["time"].AsDouble())) project.camera_samples.Add(row);
            _status.Text = $"Solved {solved.Count} of {inputs.Length} additional frames";
            Commit(before, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; Refresh(); }
        }
    }
}
