using Godot;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Intrinsics = FootageCameraCalibration.Intrinsics;

public partial class MotionTrackingWorkspace
{
    private async void PreviewLens(Intrinsics? configured = null, Window? owner = null)
    {
        Node parent = owner == null ? this : owner;
        if (parent.GetNodeOrNull<AcceptDialog>("LensComparison") is { } existing && !existing.IsQueuedForDeletion())
        {
            existing.GrabFocus();
            return;
        }
        if (_video.Count == 0 || _work != null)
        {
            _status.Text = "Open footage and pause tracking to preview its lens.";
            return;
        }
        var lens = configured ?? Lens(document);
        if (!FootageCameraCalibration.Valid(lens))
        {
            _status.Text = "Choose valid lens values first.";
            return;
        }
        var size = DecodeDimensions();
        double time = document.cursor, period = 1 / FrameRate();
        double start = Math.Max(0, time - period), end = Math.Min(Duration(), time + 1.3 * period);
        string decoder = ActorVideo.executable("ffmpeg");
        string path = ProjectSettings.GlobalizePath(document.footage);
        using var close = new CancellationTokenSource();
        var dialog = new AcceptDialog { Name = "LensComparison", Title = "Lens Preview", OkButtonText = "Close" };
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(780, 340) };
        dialog.AddChild(layout);
        var info = new Label { Text = $"Opening source at {time:F3} s…" };
        layout.AddChild(info);
        var panes = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(panes);
        var original = Picture("Original");
        var corrected = Picture("Rectified");
        bool running = true;
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        dialog.TreeExiting += () =>
        {
            if (running) close.Cancel();
            var source = original.Texture;
            var rendered = corrected.Texture;
            original.Texture = null;
            corrected.Texture = null;
            source?.Dispose();
            if (rendered != source) rendered?.Dispose();
        };
        parent.AddChild(dialog);
        dialog.PopupCentered();

        try
        {
            var frames = await FootageTrackingDecode.ReadRgb(decoder, path, size.X, size.Y, start, end,
                close.Token, lowResource: true);
            if (close.IsCancellationRequested || dialog.IsQueuedForDeletion()) return;
            var frame = frames.MinBy(candidate => Math.Abs(candidate.Seconds - time));
            if (frame == null || Math.Abs(frame.Seconds - time) > period)
            {
                info.Text = "The source frame is unavailable.";
                return;
            }
            using (var raw = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgb8, frame.Pixels))
                original.Texture = ImageTexture.CreateFromImage(raw);
            if (!lens.HasDistortion)
            {
                corrected.Texture = original.Texture;
                info.Text = $"{frame.Seconds:F3} s · The current calibration has zero distortion.";
                return;
            }
            using var rectified = await Task.Run(() =>
            {
                close.Token.ThrowIfCancellationRequested();
                using var raw = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgb8, frame.Pixels);
                using var filters = new CompositePixelFilters();
                using var working = filters.Transform(raw, size, (Vector2)size * .5f, 0, Vector2.One, Vector2.One * .5f,
                    true, null, point => FootageCameraCalibration.Distort(lens, point));
                using var display = new CompositeWorkspacePreview();
                return display.display_preview(working);
            }, close.Token);
            if (close.IsCancellationRequested || dialog.IsQueuedForDeletion()) return;
            corrected.Texture = ImageTexture.CreateFromImage(rectified);
            info.Text = $"{frame.Seconds:F3} s · {lens.Model} · {lens.VerticalFov:F1}° working vertical FOV";
        }
        catch (OperationCanceledException) { }
        catch (Exception problem) when (problem is InvalidOperationException or ArgumentException or System.IO.IOException or System.ComponentModel.Win32Exception)
        {
            if (!close.IsCancellationRequested && !dialog.IsQueuedForDeletion()) info.Text = "The source frame could not be decoded.";
        }
        finally { running = false; }

        TextureRect Picture(string title)
        {
            var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            panes.AddChild(column);
            column.AddChild(new Label { Text = title });
            var view = new TextureRect
            {
                SizeFlagsVertical = SizeFlags.ExpandFill, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
            };
            column.AddChild(view);
            return view;
        }

    }
}
