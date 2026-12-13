using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    private readonly Button _play = new() { Text = "Play" };
    private bool _playing;
    private CancellationTokenSource? _previewWork;
    private double _exactTime = double.NaN;
    private double _exactDelay = .18;
    private Task<CompositeFootageDecoder.Index?>? _presentationIndex;
    private CancellationTokenSource? _presentationWork;
    private int _stepRequest;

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
        var operation = _previewWork;
        _previewWork = null;
        try { operation?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void SchedulePreview()
    {
        CancelPreview();
        _exactTime = double.NaN;
        _exactDelay = .18;
    }

    private void ResetPresentationIndex()
    {
        ++_stepRequest;
        try { _presentationWork?.Cancel(); }
        catch (ObjectDisposedException) { }
        _presentationWork = null;
        _presentationIndex = null;
    }

    private Task<CompositeFootageDecoder.Index?> PresentationIndex()
    {
        if (_presentationIndex != null) return _presentationIndex;
        string probe = ActorVideo.executable("ffprobe");
        string path = ProjectSettings.GlobalizePath(document.footage);
        var work = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _presentationWork = work;
        return _presentationIndex = LoadPresentationIndex(probe, path, work);
    }

    private static async Task<CompositeFootageDecoder.Index?> LoadPresentationIndex(string probe, string path,
        CancellationTokenSource work)
    {
        using (work)
        {
            try { return await CompositeFootageDecoder.ReadIndex(probe, path, work.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return null; }
            catch (System.IO.IOException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }
    }

    internal static double StepPresentation(CompositeFootageDecoder.Index index, double cursor, int sign)
    {
        if (sign is not (-1 or 1)) throw new ArgumentOutOfRangeException(nameof(sign));
        double held = index.At(cursor);
        if (sign < 0 && cursor - held > .0000005) return held;
        double next = index.Offset(cursor, sign);
        return double.IsFinite(next) ? next : held;
    }

    internal async Task StepFrameAsync(int sign)
    {
        if (_work != null) return;
        var project = document;
        double cursor = project.cursor;
        int request = ++_stepRequest;
        _playing = false;
        _play.Text = "Play";
        if (_video.Count > 0)
        {
            var index = await PresentationIndex();
            if (!GodotObject.IsInstanceValid(this) || !IsInsideTree() || document != project ||
                _stepRequest != request || project.cursor != cursor) return;
            if (index != null)
            {
                Seek(StepPresentation(index, cursor, sign));
                return;
            }
            _status.Text = "Presentation timestamps unavailable; stepping at the nominal frame rate.";
            Seek(cursor + sign / FrameRate());
            return;
        }
        // Offline resources retain their measured samples, not a fictional frame index.
        const double epsilon = .00002;
        var times = project.tracks.SelectMany(ReadSamples).Select(sample => sample.Time);
        var nearby = times.Where(time => sign * (time - cursor) > epsilon)
            .OrderBy(time => Math.Abs(time - cursor)).FirstOrDefault(double.NaN);
        Seek(double.IsFinite(nearby) ? nearby : cursor + sign / FrameRate());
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
            string decoder = ActorVideo.executable("ffmpeg");
            string input = ProjectSettings.GlobalizePath(project.footage);
            var index = await PresentationIndex().WaitAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            double presented = index?.At(time) ?? time;
            var bytes = await FootageTrackingDecode.Preview(decoder, input, size.X, size.Y, presented, request.Token);
            if (_previewWork != request || project != document || bytes == null || document.cursor != time ||
                !GodotObject.IsInstanceValid(this) || !IsInsideTree())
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
