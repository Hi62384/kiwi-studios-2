using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private void OpenSmoothPlane()
    {
        if (document.planar_samples.Count == 0 || !document.planar_reference.HasArea())
        { _status.Text = "Solve a plane before smoothing it."; return; }
        var project = document;
        var dialog = new ConfirmationDialog { Title = "Smooth planar tracking", OkButtonText = "Apply smoothing" };
        AddChild(dialog);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(340, 0) }; dialog.AddChild(rows);
        var mode = new OptionButton();
        foreach (string label in new[] { "None", "Light", "Moderate", "Custom" }) mode.AddItem(label);
        bool previous = project.planar_original_samples.Count > 0 && project.planar_smoothing_settings.Count > 0;
        mode.Select(previous ? 3 : 1); Setting(rows, "Smoothing", mode);
        var radius = new SpinBox { MinValue = 1, MaxValue = 12, Step = 1, Value = 2 };
        var strength = new SpinBox { MinValue = 0, MaxValue = 1, Step = .05, Value = .5 };
        var limit = new SpinBox { MinValue = .001, MaxValue = 1, Step = .005, Value = .05 };
        if (previous)
        {
            radius.Value = project.planar_smoothing_settings.GetValueOrDefault("radius", 1).AsDouble();
            strength.Value = project.planar_smoothing_settings.GetValueOrDefault("strength", .35).AsDouble();
            limit.Value = project.planar_smoothing_settings.GetValueOrDefault("limit", .05).AsDouble();
        }
        Setting(rows, "Neighbor frames", radius); Setting(rows, "Strength", strength); Setting(rows, "Maximum corner movement", limit);
        void SelectMode(long selected)
        {
            bool custom = selected == 3;
            radius.Editable = strength.Editable = custom;
            if (selected == 0) { radius.Value = 1; strength.Value = 0; }
            else if (selected == 1) { radius.Value = 1; strength.Value = .35; }
            else if (selected == 2) { radius.Value = 3; strength.Value = .65; }
        }
        mode.ItemSelected += SelectMode; SelectMode(mode.Selected);
        rows.AddChild(new Label { Text = "Smooths corners and refits each transform. Original measurements and error values are retained.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        if (project.planar_original_samples.Count > 0)
        {
            var restore = new Button { Text = "Restore original plane" }; rows.AddChild(restore);
            restore.Pressed += () =>
            {
                if (document == project && _work == null)
                {
                    var before = project.Snapshot();
                    project.planar_samples = project.planar_original_samples.Duplicate(true);
                    project.planar_original_samples.Clear();
                    Commit(before, true); _status.Text = "Restored original planar measurements.";
                }
                dialog.QueueFree();
            };
        }
        dialog.Confirmed += () =>
        {
            if (document == project && _work == null && project.planar_samples.Count > 0)
            {
                var before = project.Snapshot();
                if (mode.Selected == 0)
                {
                    if (project.planar_original_samples.Count > 0)
                    {
                        project.planar_samples = project.planar_original_samples.Duplicate(true);
                        project.planar_original_samples.Clear();
                        Commit(before, true); _status.Text = "Restored original planar measurements.";
                    }
                }
                else
                {
                    var original = project.planar_original_samples.Count > 0 ? project.planar_original_samples : project.planar_samples;
                    var smoothed = SmoothPlaneSamples(original, project.planar_reference,
                        project.shot_cuts, FrameRate(), (int)radius.Value, (float)strength.Value, (float)limit.Value);
                    if (!smoothed.Any(row => row.GetValueOrDefault("smoothed", false).AsBool()))
                        _status.Text = "No planar samples met the smoothing limits.";
                    else
                    {
                        if (project.planar_original_samples.Count == 0) project.planar_original_samples = project.planar_samples.Duplicate(true);
                        project.planar_samples = smoothed;
                        project.planar_smoothing_settings = new Settings { ["radius"] = (int)radius.Value, ["strength"] = strength.Value, ["limit"] = limit.Value };
                        Commit(before, true); _status.Text = "Smoothed planar tracking; original measurements remain available.";
                    }
                }
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree; dialog.CloseRequested += dialog.QueueFree; dialog.PopupCentered();
    }

    private static Godot.Collections.Array<Settings> SmoothPlaneSamples(Godot.Collections.Array<Settings> input,
        Rect2 region, double[] cuts, double fps, int radius, float strength, float maximumMovement, int minimumInliers = 4, float minimumConfidence = 0)
    {
        var source = input.OrderBy(row => row.GetValueOrDefault("time", double.NaN).AsDouble()).ToArray();
        var result = new Godot.Collections.Array<Settings>();
        Vector2[] corners = { region.Position, new(region.End.X, region.Position.Y), region.End, new(region.Position.X, region.End.Y) };
        double maxGap = double.IsFinite(fps) && fps > 0 ? 3 / fps : double.PositiveInfinity;
        radius = Math.Clamp(radius, 1, 12); strength = float.IsFinite(strength) ? Math.Clamp(strength, 0, 1) : 0;
        maximumMovement = float.IsFinite(maximumMovement) ? Math.Max(0, maximumMovement) : 0;
        Vector2[]? Project(Settings row)
        {
            if (!row.GetValueOrDefault("valid", true).AsBool() ||
                row.TryGetValue("rms", out var error) && (!double.IsFinite(error.AsDouble()) || error.AsDouble() < 0 || error.AsDouble() > .006) ||
                row.TryGetValue("inliers", out var inliers) && inliers.AsInt32() < minimumInliers ||
                row.TryGetValue("confidence", out var confidence) && (!double.IsFinite(confidence.AsDouble()) || confidence.AsDouble() < minimumConfidence)) return null;
            var matrix = row.GetValueOrDefault("matrix", Array.Empty<double>()).AsFloat64Array();
            if (matrix.Length != 9 || matrix.Any(value => !double.IsFinite(value)) || FootagePlanarSolver.Inverse(matrix) == null) return null;
            var projected = corners.Select(point => FootagePlanarSolver.Map(matrix, point)).ToArray();
            return projected.All(point => point.IsFinite()) ? projected : null;
        }
        bool Convex(Vector2[] points)
        {
            float sign = 0;
            for (int i = 0; i < 4; i++)
            {
                float cross = (points[(i + 1) % 4] - points[i]).Cross(points[(i + 2) % 4] - points[(i + 1) % 4]);
                if (!float.IsFinite(cross) || Math.Abs(cross) < 1e-8f) return false;
                if (sign == 0) sign = Math.Sign(cross); else if (cross * sign <= 0) return false;
            }
            return true;
        }
        for (int i = 0; i < source.Length; i++)
        {
            var row = source[i].Duplicate(true); result.Add(row);
            double time = row.GetValueOrDefault("time", double.NaN).AsDouble();
            var original = Project(row);
            if (!double.IsFinite(time) || original == null || !Convex(original) || strength <= 0 || row.GetValueOrDefault("manual", false).AsBool()) continue;
            var sum = (Vector2[])original.Clone(); float total = 1;
            foreach (int direction in new[] { -1, 1 })
            {
                double previous = time;
                for (int step = 1; step <= radius; step++)
                {
                    int index = i + direction * step; if (index < 0 || index >= source.Length) break;
                    double at = source[index].GetValueOrDefault("time", double.NaN).AsDouble();
                    if (!double.IsFinite(at) || Math.Abs(at - previous) > maxGap || !FootageShotCuts.SameShot(cuts, time, at)) break;
                    if (source[index].GetValueOrDefault("manual", false).AsBool()) break;
                    previous = at; var candidate = Project(source[index]);
                    if (candidate == null || !Convex(candidate)) break;
                    if (Enumerable.Range(0, 4).Any(corner => candidate[corner].DistanceTo(original[corner]) > maximumMovement)) continue;
                    float weight = 1f / (step + 1); for (int corner = 0; corner < 4; corner++) sum[corner] += candidate[corner] * weight; total += weight;
                }
            }
            if (total <= 1) continue;
            var smoothed = Enumerable.Range(0, 4).Select(corner => original[corner].Lerp(sum[corner] / total, strength)).ToArray();
            if (Enumerable.Range(0, 4).All(corner => original[corner].DistanceSquaredTo(smoothed[corner]) < 1e-12f)) continue;
            if (!Convex(smoothed) || Math.Sign((original[1] - original[0]).Cross(original[2] - original[1])) !=
                Math.Sign((smoothed[1] - smoothed[0]).Cross(smoothed[2] - smoothed[1]))) continue;
            var pairs = Enumerable.Range(0, 4).Select(index => new FootagePlanarSolver.PointPair(corners[index], smoothed[index]));
            if (FootagePlanarSolver.Solve(pairs) is not { } fit) continue;
            row["matrix"] = fit.Matrix; row["smoothed"] = true;
        }
        return result;
    }
}
