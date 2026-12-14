using Godot;
using System;

public partial class MotionTrackingWorkspace
{
    private Func<FootageSubjectExclusion.Options> AddSubjectExclusionControls(ConfirmationDialog dialog, Control form)
    {
        string path = TrackingLocalModels.Resolve("subject");
        var enable = new CheckButton { Text = "Exclude detected foreground subjects (local ONNX)",
            TooltipText = "Optional subject matte; not a motion classifier. Static salient objects may also be excluded." };
        var choose = new Button { Text = path.Length == 0 ? "Choose lightweight U2NetP ONNX…" : path.GetFile() };
        var threshold = new SpinBox { MinValue = .1, MaxValue = .95, Step = .05, Value = .65 };
        var padding = new SpinBox { MinValue = 0, MaxValue = 16, Step = 1, Value = 3, Suffix = " px" };
        var settings = new VBoxContainer { Visible = false };
        form.AddChild(enable); form.AddChild(settings); settings.AddChild(choose);
        Setting(settings, "Subject threshold", threshold);
        Setting(settings, "Exclusion edge padding", padding);
        settings.AddChild(new Label { Text = "Subjects are masked independently in each decoded frame. No automatic model download.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart });
        enable.Toggled += active => { settings.Visible = active; dialog.ResetSize(); };
        choose.Pressed += () =>
        {
            var picker = new FileDialog { Title = "Choose local lightweight subject matte model",
                Access = FileDialog.AccessEnum.Filesystem, FileMode = FileDialog.FileModeEnum.OpenFile,
                Filters = new[] { "*.onnx ; Local subject matte model" } };
            dialog.AddChild(picker);
            picker.Canceled += picker.QueueFree;
            picker.CloseRequested += picker.QueueFree;
            picker.FileSelected += selected =>
            {
                if (TrackingLocalModels.Remember("subject", selected) == Error.Ok)
                {
                    path = selected; choose.Text = selected.GetFile();
                }
                picker.QueueFree();
            };
            picker.PopupCenteredRatio(.65f);
        };
        return () =>
        {
            if (!enable.ButtonPressed) return default;
            // A selected but unavailable model is an error, not silent
            // fallback to unmasked reconstruction.
            if (path.Length == 0) return new FootageSubjectExclusion.Options(
                ProjectSettings.GlobalizePath("user://tracking_models/u2netp.onnx"), (float)threshold.Value, (int)padding.Value);
            return new FootageSubjectExclusion.Options(ProjectSettings.GlobalizePath(path),
                (float)threshold.Value, (int)padding.Value);
        };
    }
}
