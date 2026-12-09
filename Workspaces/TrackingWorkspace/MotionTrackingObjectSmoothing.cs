using Godot;
using System;
using System.Linq;

public partial class MotionTrackingWorkspace
{
    private void OpenSmoothObjectCopy()
    {
        var project = document;
        var selected = project.ObjectTrack();
        bool update = selected != null && !string.IsNullOrEmpty(selected.smoothing_source_id);
        var source = update ? project.ObjectTrack(selected!.smoothing_source_id) : selected;
        if (update && source == null) { _status.Text = "The source object for this smoothed copy no longer exists."; return; }
        bool legacy = selected == null && project.object_region.HasArea();
        var sourceSamples = source?.samples ?? project.object_samples;
        if ((!legacy && source?.region.HasArea() != true) || !sourceSamples.Any(row => row.GetValueOrDefault("valid", false).AsBool()))
        { _status.Text = "Select a tracked object first."; return; }
        string sourceId = source?.id ?? "", targetId = update ? selected!.id : "";
        var dialog = new ConfirmationDialog { Title = update ? "Edit object smoothing" : "Smooth a copy of this object", OkButtonText = update ? "Update copy" : "Create copy" };
        AddChild(dialog);
        var rows = new VBoxContainer { CustomMinimumSize = new Vector2(340, 0) }; dialog.AddChild(rows);
        var mode = new OptionButton();
        foreach (string label in new[] { "None", "Light", "Moderate", "Custom" }) mode.AddItem(label);
        mode.Select(update ? 3 : 1); Setting(rows, "Smoothing", mode);
        var radius = new SpinBox { MinValue = 1, MaxValue = 12, Step = 1, Value = update ? selected!.smoothing_radius : 1 };
        var strength = new SpinBox { MinValue = 0, MaxValue = 1, Step = .05, Value = update ? selected!.smoothing_strength : .35 };
        var limit = new SpinBox { MinValue = .001, MaxValue = 1, Step = .005, Value = update ? selected!.smoothing_limit : .05 };
        var quality = new SpinBox { MinValue = 0, MaxValue = 1, Step = .05, Value = update ? selected!.smoothing_min_confidence : .2 };
        Setting(rows, "Neighbor frames", radius); Setting(rows, "Strength", strength); Setting(rows, "Maximum corner movement", limit);
        Setting(rows, "Minimum source confidence", quality);
        void SelectMode(long choice)
        {
            bool custom = choice == 3; radius.Editable = strength.Editable = custom;
            if (choice == 0) { radius.Value = 1; strength.Value = 0; }
            else if (choice == 1) { radius.Value = 1; strength.Value = .35; }
            else if (choice == 2) { radius.Value = 3; strength.Value = .65; }
        }
        mode.ItemSelected += SelectMode; SelectMode(mode.Selected);
        rows.AddChild(new Label { Text = "The original object remains unchanged. Lost or low-confidence frames, manual corrections and shot cuts are retained.", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        dialog.Confirmed += () =>
        {
            if (document != project || _work != null || legacy && project.object_tracks.Count > 0) { dialog.QueueFree(); return; }
            var before = project.Snapshot();
            var current = legacy ? project.AdoptLegacyObject() : project.ObjectTrack(sourceId);
            if (current == null) { dialog.QueueFree(); return; }
            var target = update ? project.ObjectTrack(targetId) : null;
            if (update && (target == null || target.region != current.region || target.reference_time != current.reference_time))
            { _status.Text = "The source region changed or the copy was removed; create a new smoothed copy."; dialog.QueueFree(); return; }
            var copy = target ?? current.Snapshot();
            if (!update) { copy.id = ActorData.new_id(); copy.title = current.title + " · Smoothed"; }
            var smoothingInput = current.samples;
            if (target != null)
            {
                var manual = target.samples.Where(row => row.GetValueOrDefault("manual", false).AsBool() &&
                    double.IsFinite(row.GetValueOrDefault("time", double.NaN).AsDouble())).Select(row => row.Duplicate(true))
                    .OrderBy(row => row["time"].AsDouble()).ToArray();
                int manualIndex = 0;
                bool HasManualAt(Godot.Collections.Dictionary row)
                {
                    double time = row.GetValueOrDefault("time", double.NaN).AsDouble();
                    while (manualIndex < manual.Length && manual[manualIndex]["time"].AsDouble() < time - .00001) manualIndex++;
                    return manualIndex < manual.Length && Math.Abs(manual[manualIndex]["time"].AsDouble() - time) <= .00001;
                }
                var merged = current.samples.OrderBy(row => row.GetValueOrDefault("time", double.NaN).AsDouble()).Where(row => !HasManualAt(row))
                    .Concat(manual).OrderBy(row => row.GetValueOrDefault("time", double.NaN).AsDouble());
                smoothingInput = new Godot.Collections.Array<Godot.Collections.Dictionary>(merged);
            }
            copy.samples = SmoothPlaneSamples(smoothingInput, current.region, project.shot_cuts, FrameRate(),
                (int)radius.Value, (float)strength.Value, (float)limit.Value,
                FootageObjectMotion.Minimum((FootageObjectMotion.Model)Math.Clamp(current.model, 0, 4)), (float)quality.Value);
            copy.model = current.model;
            copy.smoothing_source_id = current.id; copy.smoothing_radius = (int)radius.Value;
            copy.smoothing_strength = strength.Value; copy.smoothing_limit = limit.Value; copy.smoothing_min_confidence = quality.Value;
            Vector2 dimensions = (Vector2)DecodeDimensions();
            if (dimensions.X > 0 && dimensions.Y > 0)
                foreach (var row in copy.samples)
                {
                    if (!row.GetValueOrDefault("valid", false).AsBool() || !row.GetValueOrDefault("smoothed", false).AsBool() || row.GetValueOrDefault("manual", false).AsBool()) continue;
                    using var geometry = ObjectRow(copy.region, dimensions, row["time"].AsDouble(), row["matrix"].AsFloat64Array(),
                        row.GetValueOrDefault("inliers", 0).AsInt32(), row.GetValueOrDefault("confidence", 0d).AsDouble());
                    row.Merge(geometry, true);
                }
            if (!update) project.object_tracks.Add(copy); project.selected_object_id = copy.id;
            Commit(before, true); _status.Text = update ? "Updated the smoothed object copy; manual corrections were retained." : "Created a smoothed object copy; the original remains available.";
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree; dialog.CloseRequested += dialog.QueueFree; dialog.PopupCentered();
    }
}
