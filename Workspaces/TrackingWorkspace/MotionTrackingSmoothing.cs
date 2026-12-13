using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private void OpenSmoothPointCopy()
    {
        if (Current() is not { } track || TrackLocked(track) || ReadSamples(track).Count == 0)
        { _status.Text = "Select a point track with samples."; return; }
        var project = document;
        string targetId = track["id"].AsString();
        string sourceId = track.GetValueOrDefault("derived_from_track", "").AsString();
        bool update = sourceId.Length > 0;
        if (!update) sourceId = targetId;
        if (!update && FeatureTrackCount(project) >= 64) { _status.Text = "Free a point-track slot first."; return; }
        var dialog = new ConfirmationDialog { Title = update ? "Edit point smoothing" : "Smooth a copy of this point", OkButtonText = update ? "Update copy" : "Create copy" };
        AddChild(dialog);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(330, 0) };
        dialog.AddChild(rows);
        var mode = new OptionButton();
        foreach (string label in new[] { "None", "Light", "Moderate", "Custom" }) mode.AddItem(label);
        mode.Select(update ? 3 : 1); Setting(rows, "Smoothing", mode);
        var radius = new SpinBox { MinValue = 1, MaxValue = 12, Step = 1, Value = 2 };
        var strength = new SpinBox { MinValue = 0, MaxValue = 1, Step = .05, Value = .5 };
        var limit = new SpinBox { MinValue = .001, MaxValue = 1, Step = .005, Value = .05 };
        var quality = new SpinBox { MinValue = 0, MaxValue = 1, Step = .05, Value = .2 };
        if (update)
        {
            radius.Value = track.GetValueOrDefault("smoothing_radius", 1).AsDouble();
            strength.Value = track.GetValueOrDefault("smoothing_strength", .35).AsDouble();
            limit.Value = track.GetValueOrDefault("smoothing_limit", .05).AsDouble();
            quality.Value = track.GetValueOrDefault("smoothing_min_quality", .2).AsDouble();
        }
        Setting(rows, "Neighbor frames", radius); Setting(rows, "Strength", strength); Setting(rows, "Maximum movement", limit);
        Setting(rows, "Minimum source quality", quality);
        void SelectMode(long selected)
        {
            bool custom = selected == 3;
            radius.Editable = strength.Editable = custom;
            if (selected == 0) { radius.Value = 1; strength.Value = 0; }
            else if (selected == 1) { radius.Value = 1; strength.Value = .35; }
            else if (selected == 2) { radius.Value = 3; strength.Value = .65; }
        }
        mode.ItemSelected += SelectMode;
        SelectMode(mode.Selected);
        rows.AddChild(new Label { Text = "Original measurements remain unchanged. Lost or low-quality frames, shot cuts and manual keys are preserved.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        dialog.Confirmed += () =>
        {
            if (document != project || _work != null || !update && FeatureTrackCount(project) >= 64) { dialog.QueueFree(); return; }
            var current = project.tracks.FirstOrDefault(item => item.GetValueOrDefault("id", "").AsString() == sourceId);
            var target = update ? project.tracks.FirstOrDefault(item => item.GetValueOrDefault("id", "").AsString() == targetId) : null;
            if (current == null || update && (target == null || TrackLocked(target))) { _status.Text = "The source or smoothed track is no longer available."; dialog.QueueFree(); return; }
            var before = project.Snapshot();
            var input = ReadSamples(current);
            if (target != null) input = PreserveManualSamples(input, ReadSamples(target));
            var samples = SmoothPointSamples(input, project.shot_cuts, FrameRate(), (int)radius.Value, (float)strength.Value, (float)limit.Value, (float)quality.Value);
            var copy = target ?? new Settings { ["id"] = ActorData.new_id(), ["title"] = current.GetValueOrDefault("title", "Point").AsString() + " · Smoothed",
                ["exclude_camera"] = true, ["derived_from_track"] = sourceId };
            copy["smoothing_strength"] = strength.Value; copy["smoothing_radius"] = (int)radius.Value;
            copy["smoothing_limit"] = limit.Value; copy["smoothing_min_quality"] = quality.Value;
            Store(copy, samples); if (!update) project.tracks.Add(copy); project.selected_track = copy["id"].AsString();
            Commit(before, !IsStaticTrack(copy)); _status.Text = update ? "Updated the smoothed copy." : "Created a smoothed copy; the original track is unchanged.";
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree; dialog.CloseRequested += dialog.QueueFree; dialog.PopupCentered();
    }

    private static List<Sample> PreserveManualSamples(List<Sample> calculated, List<Sample> existing)
    {
        var manual = existing.Where(sample => sample.Manual && double.IsFinite(sample.Time)).OrderBy(sample => sample.Time).ToArray();
        if (manual.Length == 0) return calculated;
        var result = new List<Sample>(calculated.Count + manual.Length); int position = 0;
        foreach (var sample in calculated.OrderBy(sample => sample.Time))
        {
            while (position < manual.Length && manual[position].Time < sample.Time - 1e-5) position++;
            if (position >= manual.Length || Math.Abs(manual[position].Time - sample.Time) > 1e-5) result.Add(sample);
        }
        result.AddRange(manual); return result;
    }

    private static List<Sample> SmoothPointSamples(List<Sample> input, double[] cuts, double fps, int radius, float strength, float maximumMovement, float minimumQuality)
    {
        var samples = input.OrderBy(sample => sample.Time).ToArray();
        var output = new List<Sample>(samples.Length);
        double maxGap = double.IsFinite(fps) && fps > 0 ? 3 / fps : double.PositiveInfinity;
        radius = Math.Clamp(radius, 1, 12); strength = float.IsFinite(strength) ? Math.Clamp(strength, 0, 1) : 0;
        maximumMovement = float.IsFinite(maximumMovement) ? Math.Max(0, maximumMovement) : 0;
        minimumQuality = float.IsFinite(minimumQuality) ? Math.Clamp(minimumQuality, 0, 1) : 0;
        for (int i = 0; i < samples.Length; i++)
        {
            var current = samples[i];
            if (current.Lost || current.Manual || !float.IsFinite(current.Quality) || current.Quality < minimumQuality || !current.Point.IsFinite() || !double.IsFinite(current.Time) || strength <= 0)
            { output.Add(current); continue; }
            Vector2 sum = current.Point; float total = 1;
            foreach (int direction in new[] { -1, 1 })
            {
                double previousTime = current.Time;
                for (int step = 1; step <= radius; step++)
                {
                    int index = i + direction * step;
                    if (index < 0 || index >= samples.Length) break;
                    var neighbor = samples[index];
                    if (neighbor.Lost || neighbor.Manual || !float.IsFinite(neighbor.Quality) || neighbor.Quality < minimumQuality || !neighbor.Point.IsFinite() || !double.IsFinite(neighbor.Time) ||
                        Math.Abs(neighbor.Time - previousTime) > maxGap || !FootageShotCuts.SameShot(cuts, current.Time, neighbor.Time)) break;
                    previousTime = neighbor.Time;
                    if (neighbor.Point.DistanceTo(current.Point) > maximumMovement) continue;
                    float weight = 1f / (step + 1); sum += neighbor.Point * weight; total += weight;
                }
            }
            output.Add(current with { Point = current.Point.Lerp(sum / total, strength) });
        }
        return output;
    }
}
