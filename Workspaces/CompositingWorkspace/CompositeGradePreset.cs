using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class CompositeGradePreset : Resource
{
    [Export] public Settings values { get; set; } = new();

    private static readonly (string Name, Variant Default)[] Basics =
    [
        ("exposure", 0d), ("brightness", 0d), ("contrast", 1d), ("contrast_pivot", .18d),
        ("saturation", 1d), ("hue_rotation", 0d), ("vibrance", 0d), ("temperature", 0d),
        ("tint", 0d), ("gamma", 1d), ("luminance", 0d), ("white_reference", Colors.White), ("white_amount", 1d),
        ("input_black", 0d), ("input_white", 1d), ("tone_lift", 0d), ("tone_gain", 1d), ("tone_balance", 0d),
        ("grade_range", 0), ("grade_range_strength", 1d), ("grade_range_invert", false),
        ("hue_center", 120d), ("hue_width", 30d), ("hue_feather", 15d),
        ("sat_center", .5d), ("sat_width", .2d), ("sat_feather", .1d),
        ("luma_center", .5d), ("luma_width", .2d), ("luma_feather", .1d)
    ];

    private static readonly (string Name, double Center)[] TonalRegions =
        [("global", 0), ("shadows", .12), ("midtones", .47), ("highlights", .85)];

    internal static Settings Capture(Settings source)
    {
        var output = new Settings();
        foreach (var (key, fallback) in Basics) Copy(key, fallback);
        foreach (var (name, center) in TonalRegions)
        {
            string prefix = "tone_" + name;
            Copy(prefix + "_strength", 0d);
            Copy(prefix + "_color", Colors.White);
            if (name == "global") continue;
            Copy(prefix + "_center", center);
            Copy(prefix + "_width", .14d);
            Copy(prefix + "_falloff", .22d);
        }
        using var curves = new Settings();
        var saved = source.GetValueOrDefault("curves", default(Variant));
        if (saved.VariantType == Variant.Type.Dictionary)
        {
            using var input = saved.AsGodotDictionary();
            foreach (string name in new[] { "master", "red", "green", "blue", "luminance", "alpha", "hue_saturation" })
            {
                if (!input.TryGetValue(name, out var points) || points.VariantType != Variant.Type.Array) continue;
                using var from = points.AsGodotArray();
                using var to = new Godot.Collections.Array();
                foreach (var point in from)
                    if (point.VariantType == Variant.Type.Vector2 && point.AsVector2().IsFinite()) to.Add(point);
                if (to.Count >= 2) curves[name] = to;
            }
        }
        output["curves"] = curves;
        return output;

        void Copy(string key, Variant fallback)
        {
            var value = source.GetValueOrDefault(key, fallback);
            output[key] = fallback.VariantType switch
            {
                Variant.Type.Int when value.VariantType == Variant.Type.Int => value,
                Variant.Type.Float when (value.VariantType is Variant.Type.Int or Variant.Type.Float) &&
                    float.IsFinite(value.AsSingle()) => value,
                Variant.Type.Color when value.VariantType == Variant.Type.Color && Finite(value.AsColor()) => value,
                Variant.Type.Bool when value.VariantType == Variant.Type.Bool => value,
                _ => fallback
            };
        }

        static bool Finite(Color color) => float.IsFinite(color.R) && float.IsFinite(color.G) &&
            float.IsFinite(color.B) && float.IsFinite(color.A);
    }
}

public partial class CompositingWorkspace
{
    internal void AddGradePresetControls(Control parent, Resource target)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        var save = new Button { Text = "Save grade…" };
        var load = new Button { Text = "Load grade…", Disabled = target is not CompositeGraphNode && target.Get("locked").AsBool() };
        row.AddChild(save);
        row.AddChild(load);
        save.Pressed += () => PickGradePreset(target, true);
        load.Pressed += () => PickGradePreset(target, false);
    }

    private void PickGradePreset(Resource target, bool save)
    {
        Resource project = document;
        string id = Text(target, "id"), graphId = Text(project, "active_graph_id");
        var dialog = new FileDialog
        {
            Title = save ? "Save Color Grade" : "Load Color Grade",
            Access = FileDialog.AccessEnum.Resources,
            FileMode = save ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenFile
        };
        dialog.AddFilter("*.tres", "Kiwi Color Grade");
        if (save) dialog.CurrentFile = "Color Grade.tres";
        AddChild(dialog);
        dialog.Canceled += dialog.QueueFree;
        dialog.FileSelected += file =>
        {
            dialog.QueueFree();
            if (project != document) return;
            Resource? current = target is CompositeGraphNode
                ? (_graph_by_id(graphId) as CompositeGraph)?.node(id) : Layer(id);
            if (current != target || current == null) return;
            if (save)
            {
                using var sampled = current is CompositeGraphNode keyframed
                    ? keyframed.SampledSettings(preview_time) : current.Get("settings").AsGodotDictionary();
                using var preset = new CompositeGradePreset
                {
                    ResourceName = System.IO.Path.GetFileNameWithoutExtension(file),
                    values = CompositeGradePreset.Capture(sampled)
                };
                var result = ResourceSaver.Save(preset, file);
                status.Text = result == Error.Ok ? "Saved color grade · " + file : "Could not save color grade · " + result;
                return;
            }
            if (current is not CompositeGraphNode && current.Get("locked").AsBool()) return;
            using var asset = ResourceLoader.Load(file, "", ResourceLoader.CacheMode.Ignore);
            if (asset is not CompositeGradePreset stored)
            {
                status.Text = "Choose a saved Kiwi color grade.";
                return;
            }
            using var grade = CompositeGradePreset.Capture(stored.values);
            var before = Snapshot();
            using var settings = current.Get("settings").AsGodotDictionary();
            foreach (var field in grade)
            {
                settings[field.Key] = field.Value;
                string name = field.Key.AsString();
                if (current is CompositeGraphNode node && field.Value.VariantType != Variant.Type.Dictionary &&
                    node.parameter_tracks.ContainsKey(name))
                    node.SetKey(name, preview_time, field.Value);
            }
            current.Set("settings", settings);
            if (current is CompositeGraphNode) CommitGraphChange("Apply color grade", before);
            else _commit("Apply color grade", before);
        };
        dialog.PopupCenteredRatio(.65f);
    }
}
