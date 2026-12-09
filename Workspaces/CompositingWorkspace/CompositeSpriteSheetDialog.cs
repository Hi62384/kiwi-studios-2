using Godot;
using System;

public partial class CompositingWorkspace
{
    public void _choose_sprite_sheet()
    {
        if (media_exporter.busy) { status.Text = "A frame render is already running."; return; }
        var source = document;
        var canvas = source.Get("canvas_size").AsVector2I();
        double duration = source.Get("duration").AsDouble();
        if (duration <= 0) { status.Text = "Add frames to the composition before baking a sprite sheet."; return; }
        double rate = Math.Clamp(source.Get("frame_rate").AsDouble(), 1, 240);
        var dialog = new ConfirmationDialog { Title = "Bake Sprite Sheet", OkButtonText = "Choose Destination…" };
        var tabs = new TabContainer { CustomMinimumSize = new Vector2(385, 265) };
        dialog.AddChild(tabs);
        GridContainer Tab(string title)
        {
            var page = new GridContainer { Columns = 2, Name = title };
            tabs.AddChild(page);
            return page;
        }
        SpinBox Field(GridContainer page, string name, double value, double min, double max, double step)
        {
            page.AddChild(new Label { Text = name, SizeFlagsHorizontal = SizeFlags.ExpandFill });
            var field = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = value };
            page.AddChild(field);
            return field;
        }
        var frames = Tab("Frames");
        var start = Field(frames, "Start (seconds)", 0, 0, duration, .001);
        var end = Field(frames, "End (seconds)", duration, 0, duration, .001);
        var fps = Field(frames, "Frames per second", rate, 1, 240, .001);
        int initialWidth = Math.Min(256, canvas.X);
        int initialHeight = Math.Max(1, Mathf.RoundToInt(initialWidth * (double)canvas.Y / Math.Max(1, canvas.X)));
        var width = Field(frames, "Frame width", initialWidth, 1, 8192, 1);
        var height = Field(frames, "Frame height", initialHeight, 1, 8192, 1);
        var columns = Field(frames, "Columns", 8, 1, 512, 1);
        var rows = Field(frames, "Rows (0 for automatic)", 0, 0, 512, 1);
        var padding = Field(frames, "Padding (pixels)", 2, 0, 256, 1);
        var layout = Tab("Crop and Playback");
        var cropX = Field(layout, "Crop left", 0, 0, Math.Max(0, canvas.X - 1), 1);
        var cropY = Field(layout, "Crop top", 0, 0, Math.Max(0, canvas.Y - 1), 1);
        var cropWidth = Field(layout, "Crop width", canvas.X, 1, Math.Max(1, canvas.X), 1);
        var cropHeight = Field(layout, "Crop height", canvas.Y, 1, Math.Max(1, canvas.Y), 1);
        var pivotX = Field(layout, "Pivot X", .5, 0, 1, .01);
        var pivotY = Field(layout, "Pivot Y", .5, 0, 1, .01);
        layout.AddChild(new Label { Text = "Playback" });
        var playback = new OptionButton();
        foreach (string name in new[] { "Once", "Loop", "Ping-pong" }) playback.AddItem(name);
        playback.Select(1);
        layout.AddChild(playback);
        var columnMajor = new CheckButton { Text = "Columns first" };
        var alpha = new CheckButton { Text = "Transparent", ButtonPressed = true };
        layout.AddChild(columnMajor);
        layout.AddChild(alpha);
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var options = new CompositeSpriteBake.Options(start.Value, end.Value, fps.Value,
                new Vector2I((int)width.Value, (int)height.Value), (int)columns.Value, (int)rows.Value, (int)padding.Value,
                new Rect2I((int)cropX.Value, (int)cropY.Value, (int)cropWidth.Value, (int)cropHeight.Value),
                new Vector2((float)pivotX.Value, (float)pivotY.Value), (KiwiSpriteSheet.Playback)playback.Selected,
                columnMajor.ButtonPressed, alpha.ButtonPressed);
            dialog.Hide();
            dialog.QueueFree();
            using var files = new ActorProjectFilePickerOperations();
            var destination = new FileDialog
            {
                Title = "Save Sprite Sheet", FileMode = FileDialog.FileModeEnum.SaveFile,
                Access = FileDialog.AccessEnum.Filesystem, CurrentDir = files.root_directory(), CurrentFile = "Sprite Sheet.res"
            };
            destination.AddFilter("*.res", "Kiwi Sprite Sheet");
            destination.Canceled += destination.QueueFree;
            destination.FileSelected += path =>
            {
                if (document == source && !media_exporter.StartSpriteSheet(source, path, options))
                    status.Text = "A frame render is already running.";
                destination.QueueFree();
            };
            AddChild(destination);
            destination.PopupCentered(new Vector2I(690, 450));
        };
        dialog.PopupCentered();
    }
}
