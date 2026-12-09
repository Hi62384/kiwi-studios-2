using Godot;

[GlobalClass]
public partial class ImageWorkspaceTestFixture : KiwiImageWorkspace
{
    public bool use_normal_brush { get; set; }
    public int saves { get; set; }
    public double saved_strength { get; set; }

    public override void _load_paint_presets(string path)
    {
        base._load_paint_presets(path);
        if (!use_normal_brush) return;
        canvas.brush_type = "normal";
        foreach (var value in _paint_presets["brush"].AsGodotArray())
        {
            var preset = value.AsGodotDictionary();
            preset["brush_type"] = "normal";
            preset["stroke_correct"] = false;
        }
    }

    public override void _persist_paint_presets(string path)
    {
        saves++;
        saved_strength = canvas.correction_strength;
        if (path != PAINT_PRESETS_PATH) base._persist_paint_presets(path);
    }
}
