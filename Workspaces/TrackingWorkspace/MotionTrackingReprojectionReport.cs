using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    private readonly record struct ReportFrame(double Time, int Observed, int Projected, double SumSquared, double Worst, float Coverage)
    {
        internal double Rms => Projected == 0 ? double.NaN : Math.Sqrt(SumSquared / Projected);
    }

    private async void OpenReprojectionReport()
    {
        if (_work != null || document.camera_samples.Count == 0 || document.reconstructed_points.Count == 0)
        {
            _status.Text = "Solve camera poses and reconstruct tracked points first.";
            return;
        }
        var project = document;
        var lens = Lens(project);
        double tolerance = .55 / FrameRate();
        var source = CompositeFootageGeometry.Read(_video).Size;
        if (source.X <= 0 || source.Y <= 0) source = project.source_frame_size;
        if (source.X <= 0 || source.Y <= 0) { _status.Text = "Source frame dimensions are unavailable."; return; }
        var positions = new Dictionary<string, Vector3>();
        foreach (var point in project.reconstructed_points)
        {
            string id = point.GetValueOrDefault("track_id", "").AsString();
            var position = point.GetValueOrDefault("position", Vector3.Zero).AsVector3();
            if (id.Length > 0 && position.IsFinite()) positions[id] = position;
        }
        var tracks = new List<(Vector3 Position, Sample[] Samples)>();
        foreach (var track in project.tracks)
        {
            if (!positions.TryGetValue(track.GetValueOrDefault("id", "").AsString(), out var position)) continue;
            var samples = ReadSamples(track).Where(row => double.IsFinite(row.Time)).OrderBy(row => row.Time).ToArray();
            if (samples.Length > 0) tracks.Add((position, samples));
        }
        if (tracks.Count == 0) { _status.Text = "No reconstructed points have matching track observations."; return; }
        var cameraRows = project.camera_samples.Select(row => (
            Time: row["time"].AsDouble(), Pose: row["pose"].AsTransform3D()))
            .Where(row => double.IsFinite(row.Time) && row.Pose.IsFinite() && Math.Abs(row.Pose.Basis.Determinant()) > .000001f)
            .OrderBy(row => row.Time).DistinctBy(row => row.Time).ToArray();
        if (cameraRows.Length == 0) { _status.Text = "No valid camera poses are available for this report."; return; }
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        Refresh();
        _status.Text = "Measuring reprojection across solved frames…";
        try
        {
            var cuts = (double[])project.shot_cuts.Clone();
            var frames = await Task.Run(() =>
            {
                int count = Math.Min(256, cameraRows.Length);
                var result = new ReportFrame[count];
                for (int i = 0; i < count; i++)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var (time, camera) = cameraRows[count == 1 ? 0 : (int)((long)i * (cameraRows.Length - 1) / (count - 1))];
                    var inverse = camera.AffineInverse();
                    int observed = 0, projected = 0;
                    uint occupied = 0;
                    double squared = 0, worst = 0;
                    foreach (var (position, samples) in tracks)
                    {
                        int at = Nearest(samples, time, tolerance);
                        if (at < 0) continue;
                        var sample = samples[at];
                        if (sample.Lost || !sample.Point.IsFinite() || sample.Point.X is < 0 or >= 1 ||
                            sample.Point.Y is < 0 or >= 1 || !FootageShotCuts.SameShot(cuts, time, sample.Time)) continue;
                        observed++;
                        var prediction = FootageCameraCalibration.ProjectCameraSpace(lens, inverse * position);
                        if (!prediction.IsFinite()) continue;
                        var error = ((prediction - sample.Point) * (Vector2)source).LengthSquared();
                        if (!float.IsFinite(error)) continue;
                        squared += error;
                        worst = Math.Max(worst, Math.Sqrt(error));
                        projected++;
                        int cell = (int)(sample.Point.X * 6) + 6 * (int)(sample.Point.Y * 4);
                        occupied |= 1u << cell;
                    }
                    result[i] = new ReportFrame(time, observed, projected, squared, worst,
                        System.Numerics.BitOperations.PopCount(occupied) / 24f);
                }
                return result;
            }, operation.Token);
            if (_work != operation || document != project || !IsInsideTree() || signature != ReconstructionSource(project))
            {
                if (_work == operation && document == project && IsInsideTree())
                    _status.Text = "Tracking data changed while the report was being calculated. Open it again.";
                return;
            }
            ShowReport(frames, source, project);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (IsInsideTree() && project == document) _status.Text = error.Message; }
        finally { if (_work == operation && IsInsideTree()) { _work = null; Refresh(); } }
    }

    private void ShowReport(ReportFrame[] frames, Vector2I source, MotionTrackingDocument project)
    {
        var dialog = new AcceptDialog { Title = "Reconstruction Accuracy", OkButtonText = "Close" };
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(695, 430) };
        dialog.AddChild(layout);
        long count = frames.Sum(frame => (long)frame.Projected);
        double error = count > 0 ? Math.Sqrt(frames.Sum(frame => frame.SumSquared) / count) : double.NaN;
        layout.AddChild(new Label
        {
            Text = $"{frames.Length} sampled poses · {count:N0} projectable observations · RMS {PixelText(error)} · {source.X} × {source.Y}"
        });
        var table = new Tree { Columns = 5, ColumnTitlesVisible = true, HideRoot = true, SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(table);
        string[] titles = ["Source time", "Projected / observed", "RMS error", "Worst error", "Coverage (6 × 4)"];
        for (int i = 0; i < titles.Length; i++) table.SetColumnTitle(i, titles[i]);
        var root = table.CreateItem();
        foreach (var frame in frames)
        {
            var row = table.CreateItem(root);
            row.SetText(0, $"{frame.Time:F3} s");
            row.SetText(1, $"{frame.Projected}/{frame.Observed}");
            row.SetText(2, PixelText(frame.Rms));
            row.SetText(3, PixelText(frame.Projected > 0 ? frame.Worst : double.NaN));
            row.SetText(4, $"{frame.Coverage:P0}");
            row.SetMetadata(0, frame.Time);
        }
        table.ItemActivated += () =>
        {
            if (document != project || table.GetSelected() is not { } row) return;
            _showReconstruction.SetPressedNoSignal(true);
            Seek(row.GetMetadata(0).AsDouble());
            dialog.QueueFree();
        };
        layout.AddChild(new Label { Text = "Double-click a row to inspect its observed and projected points." });
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        AddChild(dialog);
        dialog.PopupCentered();

        static string PixelText(double pixels) => double.IsFinite(pixels) ? $"{pixels:F2} px" : "–";
    }
}
