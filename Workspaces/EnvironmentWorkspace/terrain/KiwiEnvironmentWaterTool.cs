using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class KiwiEnvironmentWaterTool : RefCounted
{
    private static readonly EnvironmentWaterTool Operations = new();
    public Control? canvas { get; set; }
    public int river_index { get; set; }
    public int point_index { get; set; }
    public Settings _drag { get; set; } = new();

    public Settings target() => Operations.target(this);
    public Vector3[] path_points(Settings info, int index) => Operations.path_points(info, index);
    public void draw() => Operations.draw(this);
    public bool input(InputEvent input) => Operations.input(this, input);
    public bool _remove(Settings info) => Operations.remove(this, info);
    public void cancel() => Operations.cancel(this);
}
