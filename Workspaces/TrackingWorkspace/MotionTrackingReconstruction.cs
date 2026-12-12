using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private static long ReconstructionSource(MotionTrackingDocument document)
    {
        using var values = new Godot.Collections.Array
        {
            document.footage, document.tracks, document.camera_samples, document.camera_fov,
            document.camera_aspect, document.camera_principal, document.camera_radial, document.camera_tangential, document.calibration_plane, document.camera_projection,
            document.reconstructed_points, document.shot_cuts, document.metric_scale_known,
            document.source_bytes, document.source_modified, document.source_frame_size, document.source_duration,
            document.source_frame_rate, document.calibration_size, document.object_region, document.object_reference_time,
            document.object_samples, document.object_tracks.Select(track => track.Fingerprint()).ToArray()
        };
        return GD.Hash(values);
    }

    internal static bool ReconstructionCurrent(MotionTrackingDocument document) =>
        document.reconstructed_points.Count > 0;

    internal async Task ReconstructPoints()
    {
        if (_work != null) return;
        if (document.camera_samples.Count < 3 || document.tracks.Count == 0)
        {
            _status.Text = "Calibrate at least three views with camera movement and track static features.";
            return;
        }
        var project = document;
        double referenceTime = project.cursor;
        double[] cuts = (double[])project.shot_cuts.Clone();
        if (project.camera_samples.Count(row =>
            {
                double at = row.GetValueOrDefault("time", double.NaN).AsDouble();
                return double.IsFinite(at) && FootageShotCuts.SameShot(cuts, referenceTime, at);
            }) < 3)
        {
            _status.Text = "Calibrate at least three camera views in the current shot.";
            return;
        }
        double tolerance = .6 / FrameRate();
        var lens = Lens(project);
        float errorLimit = (float)Math.Clamp(3 / _video.GetValueOrDefault("height", 720.0).AsDouble(), .001, .025);
        long signature = ReconstructionSource(project);
        var inputs = new List<(string Id, string Name, FootageTriangulation.Observation[] Rays)>();
        foreach (var track in project.tracks.Where(IsStaticTrack).Take(128))
        {
            var observations = new List<FootageTriangulation.Observation>();
            foreach (var sample in ReadSamples(track))
            {
                if (sample.Lost || !double.IsFinite(sample.Time) || !sample.Point.IsFinite() || !FootageShotCuts.SameShot(cuts, referenceTime, sample.Time) ||
                    CameraAt(project, sample.Time, tolerance) is not { } camera) continue;
                observations.Add(new FootageTriangulation.Observation(camera, sample.Point));
            }
            if (observations.Count >= 3)
                inputs.Add((track["id"].AsString(), track.GetValueOrDefault("title", "Feature").AsString(), observations.ToArray()));
        }
        using var operation = new CancellationTokenSource();
        _work = operation;
        _stop.Disabled = false;
        _forward.Disabled = _backward.Disabled = true;
        _status.Text = "Triangulating static points…";
        try
        {
            var found = await Task.Run(() =>
            {
                var points = new List<(string Id, string Name, FootageTriangulation.Point Point)>();
                foreach (var item in inputs)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    if (FootageTriangulation.Solve(lens, item.Rays, errorLimit, operation.Token) is { } result)
                        points.Add((item.Id, item.Name, result));
                }
                return points;
            }, operation.Token);
            if (_work != operation || document != project || signature != ReconstructionSource(project)) return;
            if (found.Count == 0)
            {
                _status.Text = "No stable 3D points found. Use static features with wider camera separation.";
                return;
            }
            var before = project.Snapshot();
            project.reconstructed_points.Clear();
            foreach (var item in found)
                project.reconstructed_points.Add(new Settings
                {
                    ["track_id"] = item.Id, ["title"] = item.Name, ["position"] = item.Point.World,
                    ["inliers"] = item.Point.Inliers, ["error"] = item.Point.Error
                });
            _status.Text = $"Reconstructed {found.Count} static points";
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
