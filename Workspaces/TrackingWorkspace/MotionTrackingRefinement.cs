using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    internal async Task RefineCameraSolve(bool refineTangential = false, bool refineIntrinsics = false)
    {
        if (_work != null) return;
        var project = document;
        if (project.camera_original_samples.Count > 0)
        {
            _status.Text = "Restore the original camera solve before refining it.";
            return;
        }
        if (project.camera_samples.Count < 3 || project.reconstructed_points.Count < 6)
        {
            _status.Text = "Refinement needs at least three solved frames and six reconstructed points.";
            return;
        }
        var cameraRows = project.camera_samples.ToArray();
        var points = project.reconstructed_points.ToArray();
        var times = cameraRows.Select(row => row["time"].AsDouble()).ToArray();
        if (times.Any(time => !double.IsFinite(time)) ||
            !FootageShotCuts.SameShot(project.shot_cuts, times.Min(), times.Max()))
        {
            _status.Text = "Refinement needs a camera solve within one shot.";
            return;
        }
        var poses = cameraRows.Select(row => row["pose"].AsTransform3D()).ToArray();
        var anchors = cameraRows.Select(row => row.GetValueOrDefault("anchor", false).AsBool()).ToArray();
        if (anchors.Count(anchored => anchored) < 2) anchors[0] = anchors[^1] = true;
        var landmarks = points.Select(row => row["position"].AsVector3()).ToArray();
        var tracks = project.tracks.Where(IsStaticTrack).DistinctBy(track => track["id"].AsString()).ToDictionary(track => track["id"].AsString(),
            track => ReadSamples(track).Where(sample => !sample.Lost && sample.Point.IsFinite() && double.IsFinite(sample.Time))
                .OrderBy(sample => sample.Time).ToArray());
        var observations = new List<FootageBundleRefinement.Observation>();
        double frameTolerance = .45 / FrameRate();
        for (int point = 0; point < points.Length; point++)
        {
            if (!tracks.TryGetValue(points[point].GetValueOrDefault("track_id", "").AsString(), out var source)) continue;
            for (int frame = 0; frame < times.Length; frame++)
            {
                int index = Nearest(source, times[frame], frameTolerance);
                if (index >= 0 && FootageShotCuts.SameShot(project.shot_cuts, times[frame], source[index].Time))
                    observations.Add(new FootageBundleRefinement.Observation(frame, point, source[index].Point));
            }
        }
        var actual = observations.ToArray();
        var lens = Lens(project);
        refineTangential &= lens.Model == FootageCameraCalibration.ProjectionModel.Rectilinear;
        double threshold = Math.Clamp(3 / _video.GetValueOrDefault("height", 720.0).AsDouble(), .001, .01);
        long signature = ReconstructionSource(project);
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        _status.Text = refineTangential || refineIntrinsics ? "Refining cameras, landmarks and lens…" : "Refining cameras and landmarks…";
        try
        {
            var solved = await Task.Run(() => FootageBundleRefinement.Solve(lens, poses, landmarks, anchors,
                actual, threshold, operation.Token, refineTangential, refineIntrinsics), operation.Token);
            if (_work != operation || project != document || signature != ReconstructionSource(project)) return;
            if (solved is not { } result)
            {
                _status.Text = "The tracked observations did not produce a better fit.";
                return;
            }
            var before = project.Snapshot();
            StoreLens(project, result.Lens);
            var errors = new List<(int Camera, int Landmark, double Squared)>();
            foreach (var row in actual)
            {
                double squared = FootageCameraCalibration.Project(result.Lens, result.Cameras[row.Camera],
                    result.Landmarks[row.Landmark]).DistanceSquaredTo(row.Pixel);
                if (double.IsFinite(squared) && squared <= threshold * threshold)
                    errors.Add((row.Camera, row.Landmark, squared));
            }
            var cameraErrors = errors.ToLookup(row => row.Camera, row => row.Squared);
            var pointErrors = errors.ToLookup(row => row.Landmark, row => row.Squared);
            for (int index = 0; index < poses.Length; index++)
            {
                var row = cameraRows[index];
                row["pose"] = result.Cameras[index];
                row["inliers"] = cameraErrors[index].Count();
                row["error"] = Math.Sqrt(cameraErrors[index].DefaultIfEmpty(threshold * threshold).Average());
            }
            for (int index = 0; index < points.Length; index++)
            {
                var row = points[index];
                row["position"] = result.Landmarks[index];
                row["inliers"] = pointErrors[index].Count();
                row["error"] = Math.Sqrt(pointErrors[index].DefaultIfEmpty(threshold * threshold).Average());
            }
            string lensStatus = refineTangential || refineIntrinsics
                ? result.Lens == lens ? " · Lens unchanged" : " · Lens updated"
                : "";
            _status.Text = $"Robust reprojection error {result.Before:P2} → {result.After:P2}{lensStatus}";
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
