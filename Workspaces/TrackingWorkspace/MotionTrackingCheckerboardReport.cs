using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private static Settings CheckerboardReport(FootageCheckerboardCalibration.Grid grid, Vector2I raster,
        List<(double Time, FootageCheckerboardCalibration.View? Detected)> attempts, FootageCheckerboardCalibration.Fit fit)
    {
        var views = new Godot.Collections.Array<Settings>();
        foreach (var (time, view) in attempts)
        {
            var observed = view?.Pixels ?? [];
            Vector2[] predicted = [];
            string status = view == null ? "No intersections" : "Outside error limit";
            double error = -1;
            if (view != null && fit.Frames.TryGetValue(time, out var solution))
            {
                var inverse = solution.Camera.AffineInverse();
                predicted = Array.ConvertAll(view.Board, point =>
                    FootageCameraCalibration.ProjectCameraSpace(fit.Lens, inverse * new Vector3(point.X, point.Y, 0)));
                error = FootageCheckerboardCalibration.FrameError(fit.Lens, solution.Camera, view, raster);
                status = "Accepted";
            }
            using var entry = new Settings
            {
                ["time"] = time, ["observed"] = observed, ["predicted"] = predicted,
                ["error"] = error, ["status"] = status
            };
            views.Add(entry);
        }
        return new Settings
        {
            ["target"] = "checkerboard", ["grid"] = new Vector2I(grid.Columns, grid.Rows),
            ["square_meters"] = grid.SquareMeters, ["analysis_size"] = raster, ["views"] = views,
            ["sampled_views"] = attempts.Count, ["detected_views"] = attempts.Count(item => item.Detected != null),
            ["accepted_views"] = fit.Frames.Count, ["rms_pixels"] = fit.MeanError,
            ["vertical_fov"] = fit.Lens.VerticalFov, ["principal"] = fit.Lens.Principal,
            ["projection"] = fit.Lens.Model.ToString(),
            ["radial"] = new Vector2((float)fit.Lens.K1, (float)fit.Lens.K2),
            ["tangential"] = new Vector2((float)fit.Lens.P1, (float)fit.Lens.P2)
        };
    }

    private void ReviewCameraCalibration()
    {
        if (GetNodeOrNull<AcceptDialog>("CameraCalibrationReport") is { } existing && !existing.IsQueuedForDeletion())
        {
            existing.GrabFocus();
            return;
        }
        var report = document.calibration_report;
        var value = report.GetValueOrDefault("views");
        if (value.VariantType != Variant.Type.Array)
        {
            _status.Text = "Solve a checkerboard calibration to review its detected corners.";
            return;
        }
        using var saved = value.AsGodotArray();
        var frames = new List<(double Time, string State, double Error, Vector2[] Observed, Vector2[] Predicted)>();
        foreach (var raw in saved)
        {
            using var row = raw.AsGodotDictionary();
            frames.Add((row["time"].AsDouble(), row["status"].AsString(), row["error"].AsDouble(),
                row["observed"].AsVector2Array(), row["predicted"].AsVector2Array()));
        }
        var window = new AcceptDialog { Name = "CameraCalibrationReport", Title = "Checkerboard Calibration", OkButtonText = "Close" };
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(720, 425) };
        window.AddChild(layout);
        AddChild(window);
        var raster = report.GetValueOrDefault("analysis_size", DecodeDimensions()).AsVector2I();
        int accepted = report.GetValueOrDefault("accepted_views", 0).AsInt32();
        double error = report.GetValueOrDefault("rms_pixels", 0d).AsDouble();
        layout.AddChild(new Label { Text = $"{accepted}/{frames.Count} views accepted · {error:F2} px mean reprojection error at {raster.X} × {raster.Y}" });
        var center = report.GetValueOrDefault("principal", Vector2.One * .5f).AsVector2();
        var radial = report.GetValueOrDefault("radial", Vector2.Zero).AsVector2();
        var tangent = report.GetValueOrDefault("tangential", Vector2.Zero).AsVector2();
        double fov = report.GetValueOrDefault("vertical_fov", 0d).AsDouble();
        string projection = report.GetValueOrDefault("projection", "Rectilinear").AsString();
        layout.AddChild(new Label { Text = $"{projection} · FOV {fov:F2}° · Center {center.X:F3}, {center.Y:F3} · K {radial.X:F4}, {radial.Y:F4} · P {tangent.X:F4}, {tangent.Y:F4}" });
        var split = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(split);
        var list = new ItemList { CustomMinimumSize = new Vector2(210, 0) };
        split.AddChild(list);
        var canvas = new MotionTrackCanvas { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        split.AddChild(canvas);
        var detail = new Label { Text = "Cyan marks detected corners. Purple marks the projected grid." };
        layout.AddChild(detail);
        foreach (var frame in frames)
            list.AddItem($"{frame.Time:F3} s   {frame.State}");
        string decoder = ActorVideo.executable("ffmpeg");
        string path = ProjectSettings.GlobalizePath(document.footage);
        double duration = Duration(), period = 1 / FrameRate();
        CancellationTokenSource? loading = null;
        window.Confirmed += window.QueueFree;
        window.Canceled += window.QueueFree;
        window.TreeExiting += () =>
        {
            loading?.Cancel();
            canvas.Frame?.Dispose();
            canvas.Frame = null;
        };
        list.ItemSelected += Select;
        window.PopupCentered();
        if (frames.Count > 0)
        {
            list.Select(0);
            Select(0);
        }

        async void Select(long index)
        {
            var frame = frames[(int)index];
            loading?.Cancel();
            using var request = new CancellationTokenSource();
            loading = request;
            var previous = canvas.Frame;
            canvas.Frame = null;
            previous?.Dispose();
            canvas.Markers = [];
            canvas.Reconstructed = [];
            canvas.QueueRedraw();
            detail.Text = $"Loading {frame.Time:F3} s…";
            try
            {
                var pictures = await FootageTrackingDecode.ReadRgb(decoder, path, raster.X, raster.Y,
                    Math.Max(0, frame.Time - period), Math.Min(duration, frame.Time + 1.3 * period),
                    request.Token, lowResource: true);
                if (loading != request || request.IsCancellationRequested || !GodotObject.IsInstanceValid(window) || window.IsQueuedForDeletion()) return;
                var picture = pictures.MinBy(item => Math.Abs(item.Seconds - frame.Time));
                if (picture == null || Math.Abs(picture.Seconds - frame.Time) > .55 * period)
                {
                    detail.Text = "The source frame is unavailable.";
                    return;
                }
                using var image = Image.CreateFromData(raster.X, raster.Y, false, Image.Format.Rgb8, picture.Pixels);
                canvas.Frame = ImageTexture.CreateFromImage(image);
                canvas.Markers = Array.ConvertAll(frame.Observed, point => (point, false, false));
                canvas.Reconstructed = frame.Observed.Zip(frame.Predicted, (point, projected) =>
                    new MotionTrackCanvas.Reprojection(projected, point)).ToArray();
                canvas.QueueRedraw();
                detail.Text = frame.Error >= 0 && double.IsFinite(frame.Error)
                    ? $"{frame.Observed.Length} corners · {frame.Error:F2} px" : frame.State;
            }
            catch (OperationCanceledException) { }
            catch (Exception problem) when (problem is ArgumentException or InvalidOperationException or System.IO.IOException or System.ComponentModel.Win32Exception)
            {
                if (loading == request && GodotObject.IsInstanceValid(detail)) detail.Text = "The source frame could not be opened.";
            }
            finally { if (loading == request) loading = null; }
        }
    }
}
