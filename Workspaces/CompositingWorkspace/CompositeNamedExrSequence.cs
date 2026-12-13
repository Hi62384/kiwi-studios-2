using Godot;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Settings = Godot.Collections.Dictionary;
using BakeInfo = CompositeImageSequence.BakeInfo;
using BakeSource = CompositeImageSequence.BakeSource;

internal static class CompositeNamedExrSequence
{
    internal const string Layer = "named_exr_layer";

    internal static bool TryLayout(string pattern, int frame, out CompositeNamedExrReader.Layout layout)
    {
        layout = default;
        return CompositeImageSequence.TryFrame(pattern, frame, -1, 1, 0, out string file) &&
            CompositeNamedExrReader.TryProbe(file, out layout);
    }

    internal static void AddSelector(Control parent, CompositeNamedExrReader.Layout layout, string selected, Action<string> choose)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        row.AddChild(new Label { Text = "EXR layer" });
        var picker = new OptionButton
        {
            FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TooltipText = "Choose which layer to read from the EXR file."
        };
        picker.AddItem("Choose layer");
        picker.SetItemDisabled(0, true);
        foreach (string layer in layout.Layers)
        {
            picker.AddItem(layer);
            if (layer == selected) picker.Select(picker.ItemCount - 1);
        }
        row.AddChild(picker);
        picker.ItemSelected += slot =>
        {
            if (slot > 0) choose(layout.Layers[(int)slot - 1]);
        };
    }

    internal static void ApplyLayer(Settings settings, string name, CompositeNamedExrReader.Layout layout, bool applyTiming)
    {
        CompositeImageSequence.ClearBakeInfo(settings);
        settings[Layer] = name;
        string pattern = settings.GetValueOrDefault("pattern", "").AsString();
        int first = settings.GetValueOrDefault("first", 0).AsInt32();
        if (TryManifest(pattern, first, name, layout, out var bake))
        {
            CompositeImageSequence.ApplyBakeInfo(settings, bake, applyTiming);
            return;
        }
        if (applyTiming) settings["source_aspect"] = layout.Aspect;
        settings["baked_extent"] = layout.Size;
        settings.Remove("baked_layout");
        settings[CompositeInputColor.Property] = (int)CompositeInputColor.Profile.Auto;
        settings["premultiplied"] = false;
    }

    private static bool TryManifest(string pattern, int selectedFrame, string layer,
        CompositeNamedExrReader.Layout frameLayout, out BakeInfo info)
    {
        info = default;
        int mark = pattern.LastIndexOf('#');
        if (mark < 0) return false;
        while (mark > 0 && pattern[mark - 1] == '#') mark--;
        string manifest = pattern[..mark] + "frames.jsonl";
        if (!Godot.FileAccess.FileExists(manifest)) return false;
        try
        {
            using var reader = new StreamReader(ProjectSettings.GlobalizePath(manifest));
            string? headerLine = ReadLine(reader, CompositeBakeDependencies.MaxManifestBytes);
            string? frameLine = ReadLine(reader, 262144);
            if (headerLine == null || frameLine == null) return false;
            using var header = JsonDocument.Parse(headerLine);
            using var first = JsonDocument.Parse(frameLine);
            var h = header.RootElement;
            var f = first.RootElement;
            if (Text(h, "format") != "kiwi-named-exr-1" ||
                !Field(h, "frame_count").TryGetInt32Safe(out int count) || count < 1 || selectedFrame >= count ||
                !Field(f, "frame").TryGetInt32Safe(out int index) || index != 0 ||
                !Field(f, "width").TryGetInt32Safe(out int width) || width != frameLayout.Size.X ||
                !Field(f, "height").TryGetInt32Safe(out int height) || height != frameLayout.Size.Y ||
                !CompositeImageSequence.TryFrame(pattern, 0, count - 1, 1, 0, out string firstFile) ||
                !string.Equals(firstFile.GetFile(), Text(f, "file"), StringComparison.OrdinalIgnoreCase)) return false;
            var rateField = Field(h, "frames_per_second");
            if (rateField.ValueKind != JsonValueKind.Number || !rateField.TryGetDouble(out double rate) ||
                !double.IsFinite(rate) || rate <= 0) return false;
            var rows = Field(f, "layers");
            if (rows.ValueKind != JsonValueKind.Array) return false;
            foreach (var row in rows.EnumerateArray())
            {
                if (Text(row, "name") != layer) continue;
                string sourcePath = Text(h, "source_composition");
                long modified = Long(h, "source_modified"), bytes = Long(h, "source_bytes");
                var source = BakeSource.IsProjectResource(sourcePath) && modified > 0 && bytes >= 0
                    ? new BakeSource(sourcePath, modified, bytes) : new BakeSource("", 0, 0);
                info = new BakeInfo(0, count - 1, rate, frameLayout.Aspect, width, height,
                    Text(row, "layout"), Text(row, "color_space"), Text(row, "alpha_association"),
                    Text(row, "depth_units"), Text(row, "depth_convention"), source,
                    CompositeBakeDependencies.ReadManifest(h), CompositeImageSequence.MotionInfo.Read(row, rate));
                return true;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
        return false;
    }

    private static JsonElement Field(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : default;

    private static string Text(JsonElement row, string key) =>
        Field(row, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() ?? "" : "";

    private static long Long(JsonElement row, string key) =>
        Field(row, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long number) ? number : -1;

    private static bool TryGetInt32Safe(this JsonElement element, out int result)
    {
        result = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out result);
    }

    private static string? ReadLine(StreamReader reader, int limit)
    {
        var text = new StringBuilder();
        while (text.Length < limit)
        {
            int next = reader.Read();
            if (next == '\n') return text.ToString();
            if (next < 0) return text.Length > 0 ? text.ToString() : null;
            text.Append((char)next);
        }
        return null;
    }
}
