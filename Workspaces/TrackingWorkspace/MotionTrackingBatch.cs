using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

public partial class MotionTrackingWorkspace
{
    // One bounded decoded window for every eligible point. The source arrays
    // are shared by all trackers, and nothing is committed until all finish.
    internal async Task TrackAllAsync(int direction)
    {
        if (_work != null || _video.Count == 0 || direction is not (-1 or 0 or 1)) return;
        var project = document;
        double cursor = project.cursor, fps = FrameRate();
        double[] cuts = (double[])project.shot_cuts.Clone();
        var candidates = project.tracks.Where(track => !TrackLocked(track) && !IsLandmarkTrack(track))
            .Select(track => (Track: track, Rows: ReadSamples(track)))
            .Select(entry => (entry.Track, entry.Rows, Seeds: entry.Rows.Where(row => row.Observed &&
                FootageShotCuts.SameShot(cuts, cursor, row.Time)).ToArray()))
            .Where(entry => entry.Seeds.Length > 0)
            .Select(entry => (entry.Track, entry.Rows, Seed: entry.Seeds.MinBy(row => Math.Abs(row.Time - cursor))))
            .Where(entry => Math.Abs(entry.Seed.Time - cursor) <= 1.1 / fps).ToArray();
        if (candidates.Length == 0)
        {
            _status.Text = "No unlocked point has a measured seed at this frame.";
            return;
        }
        var raster = TrackingDimensions();
        int maxFrames = Math.Min(FootageTrackingDecode.FrameLimit,
            FootageTrackingDecode.MemoryBudget / (raster.X * raster.Y));
        double span = Math.Min(_span.Value, Math.Max(1.05 / fps, (maxFrames - 3) / fps));
        if (direction == 0) span *= .5; // keep one shared budget in both directions
        var shot = FootageShotCuts.Bounds(cuts, cursor);
        double from = Math.Max(Math.Max(0, shot.Start), cursor - (direction <= 0 ? span : 1.2 / fps));
        double to = Math.Min(Math.Min(Duration(), shot.End), cursor + (direction >= 0 ? span : 1.2 / fps));
        if (to <= from) return;
        string decoder = ActorVideo.executable("ffmpeg"), input = ProjectSettings.GlobalizePath(project.footage);
        int radius = (int)_radius.Value, search = (int)_search.Value;
        double threshold = _threshold.Value;
        bool recover = _recover.ButtonPressed, scale = _adaptScale.ButtonPressed, rotation = _adaptRotation.ButtonPressed;
        using var operation = new CancellationTokenSource();
        _work = operation;
        _playing = false;
        _play.Text = "Play";
        _forward.Disabled = _backward.Disabled = true;
        _stop.Disabled = false;
        CancelPreview();
        _status.Text = $"Tracking {candidates.Length} unlocked points…";
        try
        {
            var frames = await FootageTrackingDecode.Read(decoder, input, raster.X, raster.Y, from, to,
                operation.Token, lowResource: true);
            var frameTimes = frames.Select(frame => frame.Seconds).ToArray();
            var results = await Task.Run(() =>
            {
                var result = new List<(int Index, List<Sample> Samples)>();
                for (int i = 0; i < candidates.Length; i++)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var entry = candidates[i];
                    int first = NearestFrameInShot(frames, entry.Seed.Time, cuts);
                    if (first < 0 || Math.Abs(frames[first].Seconds - entry.Seed.Time) > .6 / fps) continue;
                    var manual = entry.Rows.Where(row => row.Manual).ToArray();
                    List<Sample> Run(int step) => TrackFrames(frames, first, step, entry.Seed, manual, raster,
                        radius, search, threshold, recover, operation.Token, scale, rotation, cuts);
                    var rows = direction == 0 ? Run(-1).Concat(Run(1)).DistinctBy(row => row.Time).ToList() : Run(direction);
                    if (rows.Count > 1) result.Add((i, rows));
                }
                return result;
            }, operation.Token);
            if (project != document || _work != operation) return;
            if (results.Count == 0) { _status.Text = "No eligible points could be tracked in this frame window."; return; }
            var before = document.Snapshot();
            bool staticChanged = false;
            foreach (var result in results)
            {
                var entry = candidates[result.Index];
                MergeTrackingResult(entry.Track, entry.Rows, result.Samples, frameTimes, cuts);
                staticChanged |= IsStaticTrack(entry.Track);
            }
            if (!staticChanged)
            {
                document.planar_samples.Clear();
                document.planar_original_samples.Clear();
            }
            document.cursor = direction == 0 ? cursor : Math.Clamp(direction > 0
                ? results.Max(result => result.Samples.Max(row => row.Time))
                : results.Min(result => result.Samples.Min(row => row.Time)), 0, Duration());
            int lost = results.Sum(result => result.Samples.Count(row => row.Lost));
            _status.Text = $"Tracked {results.Count} points in one decoded window · {lost} lost observations.";
            Commit(before, !staticChanged);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_work == operation && IsInsideTree()) _status.Text = error.Message;
        }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; SchedulePreview(); Refresh(); }
        }
    }
}
