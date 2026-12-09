using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class BuildingPlan : Control
{
    private static readonly BuildingPlanOperations Operations = new();

    public Control? workspace { get; set; }
    public string building_id { get; set; } = "";
    public int current_floor { get; set; }
    public string tool { get; set; } = "Select";
    public double zoom { get; set; } = 35;
    public Vector2 pan { get; set; }
    public bool snap { get; set; } = true;
    public double grid_step { get; set; } = .25;
    public int selected_wall { get; set; } = -1;
    public int selected_opening { get; set; } = -1;
    public bool cutaway { get; set; }
    public int view_mode { get; set; } = 1;
    public Settings _drag { get; set; } = new();
    public bool _panning { get; set; }

    public override void _Ready() => Operations.ready(this);

    public Resource? authored() => Operations.authored(this);

    public Vector2 to_screen(Vector2 point) => Operations.to_screen(this, point);

    public Vector2 to_plan(Vector2 point) => Operations.to_plan(this, point);

    public Vector2 _snap_point(Vector2 point, bool control) => Operations.snap_point(this, point, control);
    public Vector2 _snap_point(Vector2 point) => _snap_point(point, false);

    public override void _Process(double _delta) => Operations.process(this);

    public override void _Notification(int what) => Operations.notification(this, what);

    public void _apply_cutaway() => Operations.apply_cutaway(this);

    public override void _Draw() => Operations.draw(this);

    public Settings _pick(Vector2 point, bool openings) => Operations.pick(this, point, openings);
    public Settings _pick(Vector2 point) => _pick(point, true);

    public override void _GuiInput(InputEvent input) => Operations.input(this, input);

    public bool _apply(Resource source, bool preview) => Operations.apply(this, source, preview);

    public void cancel() => Operations.cancel(this);

    public static void _replace_points(Resource source, Settings floor, Settings replacements) => Operations.replace_points(source, floor, replacements);

    public bool _room(Resource source, Settings floor, Rect2 box, string id) => Operations.room(this, source, floor, box, id);

    public static Settings partition_walls(GArray walls) => Operations.partition_walls(walls);

    public static void _set_footprint(Resource source, Settings floor, Vector2[] polygon) => Operations.set_footprint(source, floor, polygon);
}
