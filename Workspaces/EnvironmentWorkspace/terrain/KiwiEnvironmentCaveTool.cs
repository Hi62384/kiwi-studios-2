using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class KiwiEnvironmentCaveTool : RefCounted
{
    private static readonly EnvironmentCaveTool Operations = new();
    public Control? canvas { get; set; }
    public string cave_id { get; set; } = "";
    public int path_index { get; set; }
    public int point_index { get; set; }
    public double strength { get; set; } = 1;
    public Settings _drag { get; set; } = new();
    public Settings _stroke { get; set; } = new();
    public Settings _hit { get; set; } = new();

    public Settings target() => Operations.target(this);
    public Godot.Collections.Array<Settings> points(Settings info) => new(Operations.points(info));
    public void draw() => Operations.draw(this);
    public bool input(InputEvent input) => Operations.input(this, input);
    public void _stroke_dab(Vector3 point, bool invert) => _stroke_dab(point, invert, false);
    public void _stroke_dab(Vector3 point, bool invert, bool first) => Operations.stroke_dab(this, point, invert, first);
    public bool _path_input(InputEvent input, Settings info) => Operations.path_input(this, input, info);
    public void _set_point(KiwiTerrainCave cave, int path_index, int point_index, Vector3 point) =>
        Operations.set_point(cave, path_index, point_index, point);
    public void cancel() => Operations.cancel(this);
}
