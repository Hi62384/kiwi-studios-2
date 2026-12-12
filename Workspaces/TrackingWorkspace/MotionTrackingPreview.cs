using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

public partial class MotionTrackingWorkspace
{
    private readonly Button _play = new() { Text = "Play" };
    private bool _playing;
    private CancellationTokenSource? _previewWork;
    private double _exactTime = double.NaN;
    private double _exactDelay = .18;

    private readonly OptionButton _trackingDetail = new() { Name = "TrackingDetail" };

    // Preview remains cheap. Analysis can use more source pixels, while the
    // decode window always has room for at least four luma frames.
    internal static Vector2I TrackingRaster(int width, int height, int detail)
    {
        width = Math.Max(1, width); height = Math.Max(1, height);
        int side = detail == 2 ? 4096 : detail == 1 ? 1440 : 720;
        double ratio = Math.Min(1, side / (double)Math.Max(width,height));
        ratio = Math.Min(ratio, Math.Sqrt((FootageTrackingDecode.MemoryBudget / 4d) / ((double)width * height)));
        return new Vector2I(Math.Max(11, (int)Math.Floor(width*ratio)), Math.Max(11, (int)Math.Floor(height*ratio)));
    }

    private Vector2I TrackingDimensions()
    {
        int width = _video.GetValueOrDefault("width", 1).AsInt32(), height = _video.GetValueOrDefault("height", 1).AsInt32();
        if (Math.Abs(_video.GetValueOrDefault("rotation", 0).AsInt32()) % 180 == 90) (width,height) = (height,width);
        return _trackingDetail.Selected <= 0 ? DecodeDimensions() : TrackingRaster(width,height,_trackingDetail.Selected);
    }

    private Vector2I DecodeDimensions()
    {
        int width = _video.GetValueOrDefault("width", 1).AsInt32(), height = _video.GetValueOrDefault("height", 1).AsInt32();
        if (Math.Abs(_video.GetValueOrDefault("rotation", 0).AsInt32()) % 180 == 90) (width, height) = (height, width);
        double ratio = Math.Min(1, 720.0 / Math.Max(1, Math.Max(width, height)));
        return new Vector2I(Math.Max(11, (int)Math.Round(width * ratio)), Math.Max(11, (int)Math.Round(height * ratio)));
    }

    private void CancelPreview()
    {
        _previewWork?.Cancel();
        _previewWork = null;
    }

    private void SchedulePreview()
    {
        CancelPreview();
        _exactTime = double.NaN;
        _exactDelay = .18;
    }

    private void StepFrame(int sign)
    {
        const double epsilon = .00002;
        var times = document.tracks.SelectMany(ReadSamples).Select(sample => sample.Time);
        var nearby = times.Where(time => sign * (time - document.cursor) > epsilon)
            .OrderBy(time => Math.Abs(time - document.cursor)).FirstOrDefault(double.NaN);
        Seek(double.IsFinite(nearby) ? nearby : document.cursor + sign / FrameRate());
    }

    private async void StepPreview(double delta)
    {
        if (_playing || _work != null || _previewWork != null || _exactDelay < 0) return;
        _exactDelay -= delta;
        if (_exactDelay > 0) return;
        _exactDelay = -1;
        var project = document;
        double time = document.cursor;
        var size = DecodeDimensions();
        using var request = new CancellationTokenSource();
        _previewWork = request;
        try
        {
            var bytes = await FootageTrackingDecode.Preview(ActorVideo.executable("ffmpeg"),
                ProjectSettings.GlobalizePath(document.footage), size.X, size.Y, time, request.Token);
            if (_previewWork != request || project != document || bytes == null || document.cursor != time || !IsInsideTree())
                return;
            using var picture = Image.CreateFromData(size.X, size.Y, false, Image.Format.Rgb8, bytes);
            _canvas.Frame = ImageTexture.CreateFromImage(picture);
            _exactTime = time;
            _previewRetry = -1;
            _canvas.QueueRedraw();
        }
        catch (OperationCanceledException) { }
        catch (System.IO.IOException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { if (_previewWork == request) _previewWork = null; }
    }
}
