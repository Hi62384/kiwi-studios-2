using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class KiwiEnvironmentBiomeTool : RefCounted
{
    private static readonly EnvironmentBiomeTool Operations = new();
    public Control? canvas { get; set; }
    public string biome_id { get; set; } = "";
    public Settings _stroke { get; set; } = new();
    public long _preview_revision { get; set; }

    public Settings target() => Operations.target(this);
    public bool input(InputEvent input) => Operations.input(this, input);
    public void _dab(Vector3 point, bool invert) => _dab(point, invert, false);
    public void _dab(Vector3 point, bool invert, bool first) => Operations.dab(this, point, invert, first);
    public void cancel() => Operations.cancel(this);
}
