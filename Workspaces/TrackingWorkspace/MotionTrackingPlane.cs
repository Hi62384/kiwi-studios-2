using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private readonly record struct SolvedPlane(double Time, FootagePlanarSolver.Result? Projection);

    private void DrawPlaneRegion()
    {
        if (_work != null || _video.Count == 0) return;
        _featureDrawMode = 1;
        _canvas.CancelRegion();
        _canvas.DrawObjectRegion = true;
        _playing = false;
        _play.Text = "Play";
        _status.Text = "Draw the surface region, then detect or track points and solve the plane.";
    }

    internal static Vector2[] PlaneGrid(Rect2 region, double[] matrix)
    {
        if (FootagePlanarSolver.ProjectRegion(region, matrix).Length != 4)
            return Array.Empty<Vector2>();
        var lines = new Vector2[12];
        for (int i = 1; i < 4; i++)
        {
            float x = region.Position.X + region.Size.X * i / 4f;
            float y = region.Position.Y + region.Size.Y * i / 4f;
            int at = (i - 1) * 4;
            lines[at] = FootagePlanarSolver.Map(matrix, new Vector2(x, region.Position.Y));
            lines[at + 1] = FootagePlanarSolver.Map(matrix, new Vector2(x, region.End.Y));
            lines[at + 2] = FootagePlanarSolver.Map(matrix, new Vector2(region.Position.X, y));
            lines[at + 3] = FootagePlanarSolver.Map(matrix, new Vector2(region.End.X, y));
        }
        return lines.All(point => point.IsFinite()) ? lines : Array.Empty<Vector2>();
    }

    internal async Task SolvePlaneAsync()
    {
        if (_work != null) return;
        var project = document;
        double time = document.cursor;
        double[] cuts = (double[])project.shot_cuts.Clone();
        long signature = ReconstructionSource(project);
        double tolerance = .55 / FrameRate();
        var region = project.feature_region;
        bool restrict = region.HasArea() && region.Position.IsFinite() && region.Size.IsFinite();
        var positions = new List<(Sample Reference, Sample[] Track)>();
        foreach (var track in document.tracks.Where(track => !IsLandmarkTrack(track)))
        {
            // Keep failed observations when locating the nearest source
            // frame. Filtering them first can substitute a neighboring
            // valid observation for an explicitly lost frame.
            var samples = ReadSamples(track).Where(sample => double.IsFinite(sample.Time)).OrderBy(sample => sample.Time).ToArray();
            int reference = Nearest(samples, time, tolerance);
            if (reference >= 0 && samples[reference].Observed &&
                (!restrict || region.HasPoint(samples[reference].Point)) &&
                FootageShotCuts.SameShot(cuts, time, samples[reference].Time))
                positions.Add((samples[reference], samples));
        }
        if (positions.Count < 4)
        {
            _status.Text = restrict ? "Track at least four separated points inside the surface region at this frame." :
                "Place four separated points on the same surface at this frame.";
            return;
        }
        var low = positions.Select(point => point.Reference.Point).Aggregate((a, b) => a.Min(b));
        var high = positions.Select(point => point.Reference.Point).Aggregate((a, b) => a.Max(b));
        var referenceBounds = restrict ? region : new Rect2(low, high - low);
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        _status.Text = "Solving plane…";

        try
        {
            var solved = await Task.Run(() =>
            {
                var frames = positions.SelectMany(item => item.Track.Select(sample => sample.Time))
                    .Where(at => FootageShotCuts.SameShot(cuts, time, at)).Distinct()
                    .OrderBy(at => Math.Abs(at - time)).Take(640).OrderBy(at => at);
                var result = new List<SolvedPlane>();
                foreach (double at in frames)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var pairs = new List<FootagePlanarSolver.PointPair>();
                    foreach (var item in positions)
                    {
                        int candidate = Nearest(item.Track, at, tolerance);
                        if (candidate >= 0 && item.Track[candidate].Observed &&
                            FootageShotCuts.SameShot(cuts, at, item.Track[candidate].Time))
                            pairs.Add(new(item.Reference.Point, item.Track[candidate].Point));
                    }
                    var projection = FootagePlanarSolver.Solve(pairs);
                    bool valid = projection is { } fit && fit.Inliers >= Math.Max(4, pairs.Count / 2 + 1) &&
                        FootagePlanarSolver.ProjectRegion(referenceBounds, fit.Matrix).Length == 4;
                    result.Add(new SolvedPlane(at, valid ? projection : null));
                }
                return result;
            }, operation.Token);
            if (project != document || _work != operation || signature != ReconstructionSource(project) ||
                project.feature_region != region) return;
            int accepted = solved.Count(frame => frame.Projection.HasValue);
            if (accepted == 0 && project.planar_samples.Count == 0)
            { _status.Text = "The points do not form a stable plane."; return; }
            var before = document.Snapshot();
            document.planar_reference = referenceBounds;
            document.planar_samples.Clear();
            document.planar_original_samples.Clear();
            foreach (var frame in solved)
                document.planar_samples.Add(frame.Projection is { } fit
                    ? new Settings { ["time"] = frame.Time, ["valid"] = true, ["matrix"] = fit.Matrix,
                        ["inliers"] = fit.Inliers, ["rms"] = fit.Rms }
                    : new Settings { ["time"] = frame.Time, ["valid"] = false,
                        ["matrix"] = Array.Empty<double>(), ["inliers"] = 0, ["rms"] = 0d });
            _status.Text = $"Solved a plane on {accepted} source frames · {solved.Count - accepted} lost.";
            Commit(before, true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (_work == operation && IsInsideTree()) _status.Text = error.Message; }
        finally
        {
            if (_work == operation && IsInsideTree()) { _work = null; Refresh(); }
        }
    }

    private static int Nearest(IReadOnlyList<Sample> samples, double time, double tolerance)
    {
        if (samples.Count == 0) return -1;
        int lo = 0, hi = samples.Count - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (samples[mid].Time < time) lo = mid + 1;
            else hi = mid;
        }
        int result = lo > 0 && Math.Abs(samples[lo - 1].Time - time) < Math.Abs(samples[lo].Time - time) ? lo - 1 : lo;
        return Math.Abs(samples[result].Time - time) <= tolerance ? result : -1;
    }

    internal static double[]? PointTranslationAt(IReadOnlyList<Sample> samples, double time, double tolerance, double shotStart, double shotEnd)
    {
        int index = Nearest(samples, time, tolerance);
        if (index < 0) return null;
        var sample = samples[index];
        if (sample.Lost || !sample.Point.IsFinite() || sample.Time < shotStart || sample.Time >= shotEnd) return null;
        return [1, 0, sample.Point.X, 0, 1, sample.Point.Y, 0, 0, 1];
    }

    internal static double[]? ProjectionAt(MotionTrackingDocument project, double time, double tolerance,
        double shotStart = double.NegativeInfinity, double shotEnd = double.PositiveInfinity)
    {
        if (!double.IsFinite(time) || double.IsNaN(tolerance) || tolerance < 0) return null;
        int left = 0, right = project.planar_samples.Count - 1;
        if (right < 0) return null;
        double Time(int index) => project.planar_samples[index].GetValueOrDefault("time", 0.0).AsDouble();
        while (left < right)
        {
            int mid = (left + right) / 2;
            if (Time(mid) < time) left = mid + 1;
            else right = mid;
        }
        double previousTime = left > 0 ? Time(left - 1) : double.NegativeInfinity;
        double nextTime = Time(left);
        bool InShot(double candidate) => candidate >= shotStart && candidate < shotEnd &&
            FootageShotCuts.SameShot(project.shot_cuts, time, candidate);
        double[]? Matrix(int index)
        {
            var row = project.planar_samples[index];
            if (!row.GetValueOrDefault("valid", true).AsBool()) return null;
            var matrix = row.GetValueOrDefault("matrix", Array.Empty<double>()).AsFloat64Array();
            return matrix.Length == 9 && matrix.All(double.IsFinite) && FootagePlanarSolver.Inverse(matrix) != null &&
                (!project.planar_reference.HasArea() || FootagePlanarSolver.ProjectRegion(project.planar_reference, matrix).Length == 4)
                ? matrix : null;
        }
        var previousMatrix = left > 0 ? Matrix(left - 1) : null;
        var nextMatrix = Matrix(left);
        if (nextMatrix == null && Math.Abs(nextTime - time) <= Math.Abs(previousTime - time) &&
            Math.Abs(nextTime - time) <= tolerance) return null;
        if (left > 0 && previousMatrix == null && Math.Abs(previousTime - time) < Math.Abs(nextTime - time) &&
            Math.Abs(previousTime - time) <= tolerance) return null;
        bool previousInShot = left > 0 && previousMatrix != null && InShot(previousTime);
        bool nextInShot = nextMatrix != null && InShot(nextTime);
        if (previousInShot && nextInShot && time > previousTime && time < nextTime && nextTime - previousTime <= tolerance * 2)
        {
            // Interpolate the visible quadrilateral, not arbitrary homography coefficients.
            // A valid, consistently wound quad is refitted to a perspective transform.
            // Older tracking resources (and imported normalized homographies)
            // may omit the reference rectangle. Fit the full normalized frame
            // in that case rather than stepping to the nearest observation.
            var region = project.planar_reference;
            if (!region.HasArea()) region = new Rect2(Vector2.Zero, Vector2.One);
            if (region.HasArea())
            {
                Vector2[] corners = { region.Position, new(region.End.X, region.Position.Y), region.End, new(region.Position.X, region.End.Y) };
                var a = corners.Select(point => FootagePlanarSolver.Map(previousMatrix!, point)).ToArray();
                var b = corners.Select(point => FootagePlanarSolver.Map(nextMatrix!, point)).ToArray();
                float t = (float)((time - previousTime) / (nextTime - previousTime));
                var blended = Enumerable.Range(0, 4).Select(i => a[i].Lerp(b[i], t)).ToArray();
                float Winding(Vector2[] p)
                {
                    if (p.Any(point => !point.IsFinite())) return 0;
                    float sign = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        float cross = (p[(i + 1) % 4] - p[i]).Cross(p[(i + 2) % 4] - p[(i + 1) % 4]);
                        if (!float.IsFinite(cross) || Math.Abs(cross) < 1e-8f || sign != 0 && cross * sign <= 0) return 0;
                        sign = Math.Sign(cross);
                    }
                    return sign;
                }
                float winding = Winding(a);
                if (winding != 0 && Winding(b) == winding && Winding(blended) == winding &&
                    FootagePlanarSolver.Solve(Enumerable.Range(0, 4).Select(i => new FootagePlanarSolver.PointPair(corners[i], blended[i]))) is { } fitted)
                    return fitted.Matrix;
            }
        }
        if (previousInShot && (!nextInShot || Math.Abs(previousTime - time) < Math.Abs(nextTime - time))) left--;
        else if (!nextInShot) return null;
        if (Math.Abs(Time(left) - time) > tolerance) return null;
        return Matrix(left);
    }

    internal static Vector2[] PlaneAt(MotionTrackingDocument project, double time, double tolerance)
    {
        var transform = ProjectionAt(project, time, tolerance);
        if (transform == null || !project.planar_reference.HasArea()) return Array.Empty<Vector2>();
        return FootagePlanarSolver.ProjectRegion(project.planar_reference, transform);
    }
}
