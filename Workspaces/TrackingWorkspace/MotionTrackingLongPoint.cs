using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    // Only the last reliable image survives a window boundary. An occlusion
    // never replaces that reference with a failed observation.
    internal sealed class PointContinuation
    {
        private FootageTrackingDecode.TimedFrame _trusted;
        private Vector2 _point, _velocity;
        private readonly Vector2 _dimensions;
        private readonly int _radius, _search;
        private readonly double _threshold;
        private readonly bool _recover, _scale, _rotation;
        private int _lost;
        internal bool Stopped { get; private set; }

        internal PointContinuation(FootageTrackingDecode.TimedFrame first, Sample seed, Vector2 dimensions,
            int radius, int search, double threshold, bool recover, bool scale, bool rotation)
        {
            _trusted = first; _point = seed.Point * dimensions; _dimensions = dimensions;
            _radius = radius; _search = search; _threshold = threshold;
            _recover = recover; _scale = scale; _rotation = rotation;
        }

        internal Sample Step(FootageTrackingDecode.TimedFrame frame, Sample? manual, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (manual is { } anchor)
            {
                if (!anchor.Observed) { _lost++; return anchor; }
                _point = anchor.Point * _dimensions; _velocity = Vector2.Zero;
                _trusted = frame; _lost = 0;
                return anchor;
            }
            if (_lost >= 8 && _lost % 4 != 0)
            {
                _lost++;
                return new Sample(frame.Seconds, _point / _dimensions, 0, false, true);
            }
            int reach = _lost == 0 ? _search : Math.Max(_search, Math.Min(96, _search + Math.Min(_lost, 24) * 4));
            double elapsed = frame.Seconds - _trusted.Seconds;
            var prediction = _point + (_velocity * (float)elapsed).LimitLength(reach);
            double quality = _lost == 0 ? _threshold : Math.Min(.995, Math.Max(.83, _threshold + .07));
            var match = FootagePointTracker.Track(_trusted.Image, frame.Image, _point, prediction, _radius, reach,
                quality, token, _scale, _rotation);
            if (!match.Found)
            {
                _lost++; Stopped = !_recover;
                return new Sample(frame.Seconds, _point / _dimensions, (float)match.Quality, false, true);
            }
            _velocity = Math.Abs(elapsed) > .000001 ? (match.Position - _point) / (float)elapsed : Vector2.Zero;
            _point = match.Position; _trusted = frame; _lost = 0;
            return new Sample(frame.Seconds, _point / _dimensions, (float)match.Quality, false, false,
                ForwardBackwardError: double.IsFinite(match.ReprojectionError) ? (float)match.ReprojectionError : -1);
        }
    }

    internal const int LongPointSampleLimit = 60000;

    // The window reader receives ascending presentation ordinals, even
    // when tracking backwards. Only the requested window may be retained.
    internal static async Task<(List<Sample> Samples,double[] Times)> TrackIndexedPoint(
        double[] times, int direction, int window, Sample seed, Sample[] manual, Vector2 dimensions,
        int radius, int search, double threshold, bool recover, bool scale, bool rotation, double[] cuts,
        Func<int,int,CancellationToken,Task<List<FootageTrackingDecode.TimedFrame>>> read,
        CancellationToken token, IProgress<int>? progress = null)
    {
        if (direction is not (-1 or 1) || times.Length == 0 || times.Length > LongPointSampleLimit ||
            window < 1 || window > FootageTrackingDecode.FrameLimit)
            throw new ArgumentException("Invalid long tracking range.");
        for (int i = 0; i < times.Length; i++)
            if (!double.IsFinite(times[i]) || i > 0 && times[i] <= times[i-1])
                throw new ArgumentException("Source presentation timestamps must increase.");
        var anchors = ManualFrameAnchors(times, manual, cuts);
        var samples = new List<Sample>(times.Length);
        var used = new List<double>(times.Length);
        PointContinuation? state = null;
        int cursor = direction > 0 ? 0 : times.Length - 1;
        while (cursor >= 0 && cursor < times.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(window, direction > 0 ? times.Length - cursor : cursor + 1);
            int first = direction > 0 ? cursor : cursor - count + 1;
            var frames = await read(first, count, token).ConfigureAwait(false);
            if (frames.Count != count) throw new InvalidOperationException("A tracking decode window did not match its presentation index.");
            for (int j = 0; j < count; j++)
            {
                int local = direction > 0 ? j : count - 1 - j;
                int ordinal = first + local;
                double time = times[ordinal];
                var frame = frames[local];
                // showinfo prints fewer significant digits for long PTS;
                // allow its rounding, but never accept a neighboring frame.
                double neighbor = Math.Min(ordinal > 0 ? time - times[ordinal-1] : double.PositiveInfinity,
                    ordinal+1 < times.Length ? times[ordinal+1]-time : double.PositiveInfinity);
                double tolerance = Math.Min(neighbor*.25, Math.Max(.00001, Math.Abs(time)*.000005));
                if (!double.IsFinite(frame.Seconds) || Math.Abs(frame.Seconds-time) > tolerance ||
                    frame.Image.Width != (int)dimensions.X || frame.Image.Height != (int)dimensions.Y || !frame.Image.IsValid)
                    throw new InvalidOperationException("Decoded tracking frame disagrees with the indexed presentation time or raster.");
                if (!FootageShotCuts.SameShot(cuts, seed.Time, time))
                    return (samples, used.Order().ToArray());
                frame = frame with { Seconds = time };
                used.Add(time);
                if (state == null)
                {
                    state = new PointContinuation(frame, seed, dimensions, radius, search, threshold, recover, scale, rotation);
                    samples.Add(seed.Manual ? seed : seed with { Time = time });
                }
                else samples.Add(state.Step(frame, anchors.TryGetValue(ordinal, out var anchor) ? anchor : null, token));
                if (state.Stopped) return (samples, used.Order().ToArray());
            }
            frames.Clear(); // the state owns at most its one trusted image
            cursor += count * direction;
            progress?.Report(samples.Count);
        }
        return (samples, used.Order().ToArray());
    }

    private async Task TrackLongPointAsync(Settings selected, List<Sample> original, Sample seed,
        int direction, Vector2I raster, double span)
    {
        var project = document;
        var cuts = (double[])project.shot_cuts.Clone();
        var manual = original.Where(row => row.Manual).ToArray();
        int radius = (int)_radius.Value, search = (int)_search.Value;
        double threshold = _threshold.Value, duration = Duration();
        bool recover = _recover.ButtonPressed, scale = _adaptScale.ButtonPressed, rotation = _adaptRotation.ButtonPressed;
        string decoder = ActorVideo.executable("ffmpeg"), input = ProjectSettings.GlobalizePath(project.footage);
        // Reserve space for the previous trusted image and its pyramid.
        int window = Math.Min(FootageTrackingDecode.FrameLimit, FootageTrackingDecode.MemoryBudget / (raster.X*raster.Y) - 1);
        using var operation = new CancellationTokenSource();
        _work = operation; _playing = false; _play.Text = "Play";
        _forward.Disabled = _backward.Disabled = true; _stop.Disabled = false;
        CancelPreview(); _status.Text = "Indexing footage for long-range point tracking…";
        try
        {
            var index = await PresentationIndex().WaitAsync(operation.Token);
            if (index == null) throw new InvalidOperationException("Long-range tracking needs a valid source presentation index.");
            var all = index.Times;
            int at = NearestFrameInShotIndex(all, seed.Time, cuts);
            if (at < 0) throw new InvalidOperationException("No source presentation frame in this shot.");
            double end = Math.Clamp(seed.Time + direction*span, 0, duration);
            int lo = at, hi = at;
            if (direction > 0)
                while (hi+1 < all.Length && all[hi+1] <= end && FootageShotCuts.SameShot(cuts, seed.Time, all[hi+1])) hi++;
            else
                while (lo > 0 && all[lo-1] >= end && FootageShotCuts.SameShot(cuts, seed.Time, all[lo-1])) lo--;
            if (hi-lo+1 > LongPointSampleLimit)
                throw new InvalidOperationException("Choose a range with at most 60,000 source frames per operation.");
            var times = all[lo..(hi+1)];
            int offset = lo;
            async Task<List<FootageTrackingDecode.TimedFrame>> Read(int first,int count,CancellationToken token)
            {
                return await ReadIndexedPointWindow(decoder, input, raster, all, offset + first, count, duration, token).ConfigureAwait(false);
            }
            var progress = new Progress<int>(count => { if (_work == operation && IsInsideTree()) _status.Text = $"Tracking {count}/{times.Length} source frames…"; });
            var result = await Task.Run(() => TrackIndexedPoint(times,direction,window,seed,manual,raster,
                radius,search,threshold,recover,scale,rotation,cuts,Read,operation.Token,progress), operation.Token);
            if (_work != operation || project != document || !IsInsideTree() || result.Samples.Count < 2) return;
            var before = document.Snapshot();
            MergeTrackingResult(selected,original,result.Samples,result.Times,cuts);
            document.cursor = Math.Clamp(result.Samples[^1].Time,0,Duration());
            int lost = result.Samples.Count(row => row.Lost);
            _status.Text = $"Tracked {result.Samples.Count} source frames in bounded windows · {lost} lost.";
            CommitPointEdit(before,selected);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally { if (_work == operation && IsInsideTree()) { _work = null; SchedulePreview(); Refresh(); } }
    }

    internal static Task<List<FootageTrackingDecode.TimedFrame>> ReadIndexedPointWindow(string decoder, string input,
        Vector2I raster, double[] times, int first, int count, double duration, CancellationToken cancellation)
    {
        if (first < 0 || count < 1 || first + (long)count > times.Length)
            throw new ArgumentOutOfRangeException(nameof(first));
        int last = first + count - 1;
        double from = first > 0 ? (times[first - 1] + times[first]) * .5 : Math.Max(0, times[first] - .00001);
        double to = last + 1 < times.Length ? (times[last] + times[last + 1]) * .5 : Math.Max(times[last] + .00001, duration);
        return FootageTrackingDecode.Read(decoder, input, raster.X, raster.Y, from, to, cancellation, lowResource: true);
    }

    private static int NearestFrameInShotIndex(double[] times,double time,double[] cuts)
    {
        int at = Array.BinarySearch(times,time);
        if (at >= 0) return at;
        at = ~at;
        int best = -1;
        foreach(int i in new[]{at-1,at})
            if (i>=0 && i<times.Length && FootageShotCuts.SameShot(cuts,time,times[i]) &&
                (best<0 || Math.Abs(times[i]-time)<Math.Abs(times[best]-time))) best=i;
        return best;
    }
}
