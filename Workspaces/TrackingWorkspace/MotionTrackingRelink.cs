using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class MotionTrackingWorkspace
{
    private readonly Button _relinkFootage = new() { Text = "Relink footage…", Visible = false };
    private double _offlineDuration;
    private bool _footagePresent;
    private double _footagePoll = 1;

    private void PollFootage(double delta)
    {
        if (document.footage.Length == 0 || (_footagePoll -= delta) > 0) return;
        _footagePoll = 1;
        if (Godot.FileAccess.FileExists(document.footage) == _footagePresent) return;
        Cancel();
        ReadMedia();
        _status.Text = FootageStatus();
        Refresh();
    }

    private string FootageStatus()
    {
        if (document.footage.Length == 0) return "Choose footage to start tracking.";
        if (_video.Count > 0) return "";
        return Godot.FileAccess.FileExists(document.footage)
            ? "Unreadable footage · " + document.footage.GetFile() + ". Use Relink footage."
            : "Missing footage · " + document.footage.GetFile() + ". Use Relink footage.";
    }

    private static Vector2I MediaSize(Settings info)
    {
        int width = info.GetValueOrDefault("width", 0).AsInt32(), height = info.GetValueOrDefault("height", 0).AsInt32();
        int rotation = info.GetValueOrDefault("rotation", 0).AsInt32() % 180;
        return rotation is 90 or -90 ? new Vector2I(height, width) : new Vector2I(width, height);
    }

    private void RememberMedia(string location, Settings info)
    {
        using var file = Godot.FileAccess.Open(location, Godot.FileAccess.ModeFlags.Read);
        _footagePresent = file != null;
        _footagePoll = 1;
        document.source_bytes = file == null ? 0 : checked((long)file.GetLength());
        document.source_modified = (long)Godot.FileAccess.GetModifiedTime(location);
        document.source_frame_size = MediaSize(info);
        document.source_frame_rate = info.GetValueOrDefault("fps", 0.0).AsDouble();
        document.source_duration = info.GetValueOrDefault("duration", 0.0).AsDouble();
    }

    private double SavedObservationEnd()
    {
        double last = 0;
        void Include(double at) { if (double.IsFinite(at) && at > last) last = at; }
        Include(document.cursor);
        Include(document.object_reference_time);
        foreach (double cut in document.shot_cuts) Include(cut);
        foreach (var track in document.tracks)
            foreach (double time in track.GetValueOrDefault("times", Array.Empty<double>()).AsFloat64Array()) Include(time);
        IncludeRows(document.planar_samples);
        IncludeRows(document.camera_samples);
        IncludeRows(document.object_samples);
        foreach (var track in document.object_tracks)
        {
            Include(track.reference_time);
            IncludeRows(track.samples);
        }
        return last;

        void IncludeRows(Godot.Collections.Array<Settings> rows)
        {
            foreach (var row in rows) Include(row.GetValueOrDefault("time", 0.0).AsDouble());
        }
    }

    private void OpenRelinkFootage()
    {
        if (document.footage.Length == 0 || !IsVisibleInTree()) return;
        var expected = document;
        string previous = expected.footage;
        var dialog = new FileDialog
        {
            Title = "Locate the original footage", Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFile
        };
        string folder = ProjectAssetReference.Normalize(previous).GetBaseDir();
        dialog.CurrentDir = DirAccess.DirExistsAbsolute(folder) ? folder : ProjectAssetReference.Root();
        using var formats = ActorVideo.extensions();
        var patterns = new List<string>();
        foreach (var format in formats) patterns.Add("*." + format.AsString());
        dialog.AddFilter(string.Join(", ", patterns), "Video");
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.FileSelected += chosen =>
        {
            dialog.QueueFree();
            if (!IsVisibleInTree() || document != expected || document.footage != previous) return;
            ConfirmRelink(expected, previous, ProjectSettings.LocalizePath(chosen));
        };
        dialog.PopupCenteredRatio(.7f);
    }

    private void ConfirmRelink(MotionTrackingDocument expected, string previous, string chosen)
    {
        using var info = ActorVideo.info(chosen);
        if (info.Count == 0)
        {
            _status.Text = "The selected file does not contain readable video.";
            return;
        }
        var differences = new List<string>();
        var before = expected.source_frame_size != Vector2I.Zero ? expected.source_frame_size : MediaSize(_video);
        var after = MediaSize(info);
        if (before != Vector2I.Zero && before != after)
            differences.Add($"Frame size changed from {before.X} × {before.Y} to {after.X} × {after.Y}.");
        double oldRate = expected.source_frame_rate > 0 ? expected.source_frame_rate : _video.GetValueOrDefault("fps", 0.0).AsDouble();
        double newRate = info.GetValueOrDefault("fps", 0.0).AsDouble();
        if (oldRate > 0 && newRate > 0 && Math.Abs(oldRate - newRate) > .001) differences.Add("Frame rate changed.");
        double oldDuration = expected.source_duration > 0 ? expected.source_duration : _video.GetValueOrDefault("duration", 0.0).AsDouble();
        double newDuration = info.GetValueOrDefault("duration", 0.0).AsDouble();
        if (oldDuration > 0 && Math.Abs(oldDuration - newDuration) > .5 / Math.Max(1, newRate)) differences.Add("Duration changed.");
        using (var file = Godot.FileAccess.Open(chosen, Godot.FileAccess.ModeFlags.Read))
            if (file != null && expected.source_bytes > 0 && file.GetLength() != (ulong)expected.source_bytes)
                differences.Add("File size changed.");
        if (SavedObservationEnd() > newDuration + .5 / Math.Max(1, newRate))
            differences.Add("Some saved observations are later than the replacement footage.");
        string details = differences.Count == 0 ? "" :
            "\n\n" + string.Join("\n", differences) + "\nReview alignment before relying on the saved solves.";
        var dialog = new ConfirmationDialog
        {
            Title = "Relink footage", OkButtonText = "Relink and keep tracking",
            DialogText = previous.GetFile() + " → " + chosen.GetFile() +
                "\nTracking, shot cuts, and saved solves will be kept." + details
        };
        AddChild(dialog);
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            if (IsVisibleInTree() && document == expected && document.footage == previous) RelinkFootage(chosen);
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(490, 190));
    }

    private void RelinkFootage(string newPath)
    {
        var info = ActorVideo.info(newPath);
        if (info.Count == 0)
        {
            info.Dispose();
            _status.Text = "The replacement video could not be read.";
            return;
        }
        Cancel();
        ResetPresentationIndex();
        var before = document.Snapshot();
        document.footage = newPath;
        // Retain authored observations, but do not reuse appearance evidence from the old media.
        foreach (var track in document.tracks) { track.Remove("body_association"); track.Remove("body_association_reverse"); }
        RememberMedia(newPath, info);
        _video = info;
        _offlineDuration = 0;
        _playing = false;
        _play.Text = "Play";
        _canvas.Frame = null;
        _previewRetry = 0;
        SchedulePreview();
        _status.Text = "Footage relinked. Tracking and solves are preserved.";
        Commit(before, keepSolutions: true);
    }
}
