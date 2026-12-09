using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private void OpenSmoothCamera()
    {
        if (document.camera_samples.Count == 0) { _status.Text = "Solve a camera before smoothing it."; return; }
        var project = document;
        var dialog = new ConfirmationDialog { Title = "Smooth camera tracking", OkButtonText = "Apply smoothing" };
        AddChild(dialog);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(350, 0) }; dialog.AddChild(rows);
        var mode = new OptionButton();
        foreach (string label in new[] { "None", "Light", "Moderate", "Custom" }) mode.AddItem(label);
        bool previous = project.camera_original_samples.Count > 0 && project.camera_smoothing_settings.Count > 0;
        mode.Select(previous ? 3 : 1); Setting(rows, "Smoothing", mode);
        var radius = new SpinBox { MinValue = 1, MaxValue = 12, Step = 1, Value = 1 };
        var strength = new SpinBox { MinValue = 0, MaxValue = 1, Step = .05, Value = .35 };
        var distance = new SpinBox { MinValue = .001, MaxValue = 100000, Step = .05, Value = .5 };
        var angle = new SpinBox { MinValue = 1, MaxValue = 180, Step = 1, Value = 20, Suffix = "°" };
        var error = new SpinBox { MinValue = 0, MaxValue = 100000, Step = .01, Value = 0 };
        if (previous)
        {
            radius.Value = project.camera_smoothing_settings.GetValueOrDefault("radius", 1).AsDouble();
            strength.Value = project.camera_smoothing_settings.GetValueOrDefault("strength", .35).AsDouble();
            distance.Value = project.camera_smoothing_settings.GetValueOrDefault("distance", .5).AsDouble();
            angle.Value = project.camera_smoothing_settings.GetValueOrDefault("angle", 20).AsDouble();
            error.Value = project.camera_smoothing_settings.GetValueOrDefault("error", 0).AsDouble();
        }
        Setting(rows, "Neighbor frames", radius); Setting(rows, "Strength", strength); Setting(rows, "Maximum translation", distance);
        Setting(rows, "Maximum rotation", angle); Setting(rows, "Maximum source error (0 = off)", error);
        void SelectMode(long selected)
        {
            bool custom = selected == 3; radius.Editable = strength.Editable = custom;
            if (selected == 0) { radius.Value = 1; strength.Value = 0; }
            else if (selected == 1) { radius.Value = 1; strength.Value = .35; }
            else if (selected == 2) { radius.Value = 3; strength.Value = .65; }
        }
        mode.ItemSelected += SelectMode; SelectMode(mode.Selected);
        rows.AddChild(new Label { Text = "Original solves and residuals are retained. Smoothing does not improve the underlying solve; reconstruction may need updating.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        dialog.Confirmed += () =>
        {
            if (document != project || _work != null || project.camera_samples.Count == 0) { dialog.QueueFree(); return; }
            var before = project.Snapshot();
            if (mode.Selected == 0)
            {
                if (project.camera_original_samples.Count > 0)
                {
                    project.camera_samples = project.camera_original_samples.Duplicate(true); project.camera_original_samples.Clear();
                    project.reconstructed_points = project.camera_original_points.Duplicate(true); project.camera_original_points.Clear();
                    Commit(before, true); _status.Text = "Restored the original camera solve.";
                }
            }
            else
            {
                var original = project.camera_original_samples.Count > 0 ? project.camera_original_samples : project.camera_samples;
                var smoothed = SmoothCameraSamples(original, project.shot_cuts, FrameRate(),
                    (int)radius.Value, (float)strength.Value, (float)distance.Value, (float)angle.Value, error.Value);
                if (!smoothed.Any(row => row.GetValueOrDefault("smoothed", false).AsBool()))
                    _status.Text = "No camera samples met the smoothing limits.";
                else
                {
                    if (project.camera_original_samples.Count == 0)
                    {
                        project.camera_original_samples = project.camera_samples.Duplicate(true);
                        project.camera_original_points = project.reconstructed_points.Duplicate(true);
                    }
                    project.camera_samples = smoothed; project.reconstructed_points.Clear();
                    project.camera_smoothing_settings = new Settings { ["radius"] = (int)radius.Value, ["strength"] = strength.Value,
                        ["distance"] = distance.Value, ["angle"] = angle.Value, ["error"] = error.Value };
                    Commit(before, true); _status.Text = "Smoothed the camera. Restore the original solve before refining or extending it.";
                }
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree; dialog.CloseRequested += dialog.QueueFree; dialog.PopupCentered();
    }

    private static Godot.Collections.Array<Settings> SmoothCameraSamples(Godot.Collections.Array<Settings> input,
        double[] cuts, double fps, int radius, float strength, float maxDistance, float maxAngle, double maxError)
    {
        var source = input.OrderBy(row => row.GetValueOrDefault("time", double.NaN).AsDouble()).ToArray();
        var result = new Godot.Collections.Array<Settings>();
        double maxGap = double.IsFinite(fps) && fps > 0 ? 3 / fps : double.PositiveInfinity;
        radius = Math.Clamp(radius, 1, 12); strength = float.IsFinite(strength) ? Math.Clamp(strength, 0, 1) : 0;
        maxDistance = float.IsFinite(maxDistance) ? Math.Max(0, maxDistance) : 0;
        maxAngle = float.IsFinite(maxAngle) ? Math.Clamp(maxAngle, 0, 180) : 0;
        bool Eligible(Settings row, out Transform3D pose)
        {
            pose = row.GetValueOrDefault("pose", Transform3D.Identity).AsTransform3D();
            if (!row.GetValueOrDefault("valid", true).AsBool() || !row.ContainsKey("pose") || !pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8f) return false;
            if (row.TryGetValue("error", out var raw))
            {
                double residual = raw.AsDouble();
                if (!double.IsFinite(residual) || residual < 0 || double.IsFinite(maxError) && maxError > 0 && residual > maxError) return false;
            }
            return true;
        }
        for (int i = 0; i < source.Length; i++)
        {
            var row = source[i].Duplicate(true); result.Add(row);
            double time = row.GetValueOrDefault("time", double.NaN).AsDouble();
            if (!double.IsFinite(time) || strength <= 0 || row.GetValueOrDefault("manual", false).AsBool() ||
                row.GetValueOrDefault("anchor", false).AsBool() || !Eligible(row, out var original)) continue;
            var rotation = original.Basis.Orthonormalized().GetRotationQuaternion();
            if (!rotation.IsFinite()) continue;
            var averageRotation = rotation; Vector3 positionSum = original.Origin; float total = 1;
            foreach (int direction in new[] { -1, 1 })
            {
                double previous = time;
                for (int step = 1; step <= radius; step++)
                {
                    int index = i + direction * step; if (index < 0 || index >= source.Length) break;
                    double at = source[index].GetValueOrDefault("time", double.NaN).AsDouble();
                    if (!double.IsFinite(at) || Math.Abs(at - previous) > maxGap || !FootageShotCuts.SameShot(cuts, time, at) ||
                        source[index].GetValueOrDefault("manual", false).AsBool() || source[index].GetValueOrDefault("anchor", false).AsBool() ||
                        !Eligible(source[index], out var neighbor)) break;
                    previous = at;
                    var other = neighbor.Basis.Orthonormalized().GetRotationQuaternion();
                    if (!other.IsFinite()) continue;
                    float dot = Math.Clamp(Math.Abs(rotation.Dot(other)), 0, 1);
                    float degrees = Mathf.RadToDeg(2 * Mathf.Acos(dot));
                    if (neighbor.Origin.DistanceTo(original.Origin) > maxDistance || degrees > maxAngle) continue;
                    float weight = 1f / (step + 1);
                    averageRotation = averageRotation.Slerp(other, weight / (total + weight)).Normalized();
                    positionSum += neighbor.Origin * weight; total += weight;
                }
            }
            if (total <= 1) continue;
            var smoothedRotation = rotation.Slerp(averageRotation, strength).Normalized();
            var position = original.Origin.Lerp(positionSum / total, strength);
            if (!position.IsFinite() || !smoothedRotation.IsFinite()) continue;
            if (position.DistanceSquaredTo(original.Origin) < 1e-12f && Math.Abs(rotation.Dot(smoothedRotation)) > .9999999f) continue;
            row["pose"] = new Transform3D(new Basis(smoothedRotation), position); row["smoothed"] = true;
        }
        return result;
    }
}
