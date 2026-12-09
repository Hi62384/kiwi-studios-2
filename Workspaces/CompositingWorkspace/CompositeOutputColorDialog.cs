using Godot;
using System.Collections.Generic;

public partial class CompositingWorkspace
{
    public void _choose_output_color()
    {
        var active = document;
        using var settings = active.Get("output_color_settings").AsGodotDictionary();
        using var render = active.Get("render_settings").AsGodotDictionary();
        using var processing = active.Get("processing_settings").AsGodotDictionary();
        var dialog = new ConfirmationDialog { Title = "Output Settings", OkButtonText = "Apply" };
        var layout = new VBoxContainer { CustomMinimumSize = new Vector2(355, 0) };
        dialog.AddChild(layout);
        HBoxContainer Row(string title)
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = title, SizeFlagsHorizontal = SizeFlags.ExpandFill });
            layout.AddChild(row);
            return row;
        }
        OptionButton Choose(string title, int selected, params string[] labels)
        {
            var choice = new OptionButton();
            foreach (string label in labels) choice.AddItem(label);
            choice.Select(selected);
            Row(title).AddChild(choice);
            return choice;
        }
        var outputRate = new SpinBox
        {
            MinValue = 0, MaxValue = 240, Step = .001, Suffix = " fps",
            Value = render.GetValueOrDefault("output_frame_rate", 0.0).AsDouble(),
            TooltipText = "Enter 0 to use the composition frame rate. The timeline and effect settings keep their original timing."
        };
        Row("Output frame rate (0 = timeline)").AddChild(outputRate);
        var transform = Choose("PNG transfer", settings.GetValueOrDefault("transform", "sRGB").AsString() == "Linear" ? 1 : 0, "sRGB", "Linear sRGB");
        var depth = Choose("PNG bit depth", settings.GetValueOrDefault("png_depth", 8).AsInt32() == 16 ? 1 : 0, "8 bit", "16 bit");
        var tone = Choose("SDR tone mapping", settings.GetValueOrDefault("tone_map", "Clip").AsString() switch { "Reinhard" => 1, "Rolloff" => 2, _ => 0 },
            "Clip", "Reinhard", "Highlight rolloff");
        var matte = new CheckButton { ButtonPressed = settings.GetValueOrDefault("flatten_alpha", false).AsBool() };
        Row("Flatten still-image transparency").AddChild(matte);
        var background = new ColorPickerButton { Color = settings.GetValueOrDefault("background", Colors.Black).AsColor(),
            EditAlpha = false, CustomMinimumSize = new Vector2(64, 0) };
        Row("Matte and video background").AddChild(background);
        var dither = new CheckButton { ButtonPressed = settings.GetValueOrDefault("dither", false).AsBool() };
        Row("Ordered dithering").AddChild(dither);
        var video = Choose("MP4 video profile", settings.GetValueOrDefault("video_profile", "Rec709").AsString() switch
            { "PQ" => 1, "HLG" => 2, _ => 0 }, "Rec.709 SDR", "Rec.2100 PQ HDR", "Rec.2100 HLG HDR");
        var white = new SpinBox { MinValue = 80, MaxValue = 500, Value = settings.GetValueOrDefault("hdr_white", 203.0).AsDouble(), Suffix = " nits" };
        var peak = new SpinBox { MinValue = 80, MaxValue = 10000, Value = settings.GetValueOrDefault("hdr_peak", 1000.0).AsDouble(), Suffix = " nits" };
        var whiteRow = Row("HDR reference white");
        var peakRow = Row("HDR peak");
        whiteRow.AddChild(white);
        peakRow.AddChild(peak);
        void ShowHdr()
        {
            whiteRow.Visible = video.Selected > 0;
            peakRow.Visible = video.Selected == 1;
        }
        video.ItemSelected += _ => ShowHdr();
        ShowHdr();
        layout.AddChild(new Label { Text = "EXR preserves linear HDR. HDR video uses 10-bit HEVC.", Modulate = new Color("#9cb4c6") });
        layout.AddChild(new HSeparator());
        var viewTone = Choose("Viewer tone mapping", settings.GetValueOrDefault("view_tone_map", "Clip").AsString() switch
            { "Reinhard" => 1, "Rolloff" => 2, _ => 0 }, "Clip", "Reinhard", "Highlight rolloff");
        viewTone.TooltipText = "Changes the preview display without changing output or scopes.";
        var viewExposure = new SpinBox { MinValue = -12, MaxValue = 12, Step = .1, Suffix = " stops",
            Value = settings.GetValueOrDefault("view_exposure", 0f).AsDouble() };
        Row("Viewer exposure").AddChild(viewExposure);
        var compactCache = new CheckButton
        {
            ButtonPressed = processing.GetValueOrDefault("compact_preview_cache", true).AsBool(),
            TooltipText = "Store eligible draft color frames as half-floats to reduce preview cache memory."
        };
        Row("Compact draft preview cache").AddChild(compactCache);
        var tiles = new CheckButton
        {
            ButtonPressed = processing.GetValueOrDefault("tiled_graphs", true).AsBool(),
            TooltipText = "Use bounded tiles for supported graph branches at larger resolutions."
        };
        Row("Tile supported graphs").AddChild(tiles);
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            if (active == document)
            {
                var before = Snapshot();
                using var colors = active.Get("output_color_settings").AsGodotDictionary();
                colors["transform"] = transform.Selected == 1 ? "Linear" : "sRGB";
                colors["png_depth"] = depth.Selected == 1 ? 16 : 8;
                colors["tone_map"] = tone.Selected switch { 1 => "Reinhard", 2 => "Rolloff", _ => "Clip" };
                colors["flatten_alpha"] = matte.ButtonPressed;
                colors["background"] = background.Color;
                colors["dither"] = dither.ButtonPressed;
                colors["video_profile"] = video.Selected switch { 1 => "PQ", 2 => "HLG", _ => "Rec709" };
                colors["hdr_white"] = white.Value;
                colors["hdr_peak"] = System.Math.Max(peak.Value, white.Value);
                colors["view_tone_map"] = viewTone.Selected switch { 1 => "Reinhard", 2 => "Rolloff", _ => "Clip" };
                colors["view_exposure"] = viewExposure.Value;
                using var output = active.Get("render_settings").AsGodotDictionary();
                output["output_frame_rate"] = outputRate.Value;
                active.Set("render_settings", output);
                using var processingSettings = active.Get("processing_settings").AsGodotDictionary();
                processingSettings["compact_preview_cache"] = compactCache.ButtonPressed;
                processingSettings["tiled_graphs"] = tiles.ButtonPressed;
                active.Set("processing_settings", processingSettings);
                _commit("Change output settings", before);
            }
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }
}
