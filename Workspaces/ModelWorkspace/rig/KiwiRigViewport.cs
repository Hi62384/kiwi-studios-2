using Godot;
using System;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiRigViewport : RefCounted
{
    public RigViewport _native { get; } = new();

    public KiwiRigEditor? editor
    {
        get => _editor;
        set { _editor = value; _native.editor = value?._native!; }
    }
    private KiwiRigEditor? _editor;

    public KiwiModelViewport? canvas { get => _native.canvas as KiwiModelViewport; set => _native.canvas = value!; }
    public Settings nodes { get => _native.nodes; set => _native.nodes = value; }
    public Settings signatures { get => _native.signatures; set => _native.signatures = value; }
    public Settings heat_signature { get => _native.heat_signature; set => _native.heat_signature = value; }
    public string construction { get => _native.construction; set => _native.construction = value; }
    public double depth { get => _native.depth; set => _native.depth = value; }
    public double brush_radius { get => _native.brush_radius; set => _native.brush_radius = value; }
    public double brush_strength { get => _native.brush_strength; set => _native.brush_strength = value; }
    public double brush_value { get => _native.brush_value; set => _native.brush_value = value; }
    public string brush_mode { get => _native.brush_mode; set => _native.brush_mode = value; }
    public bool paint_hidden { get => _native.paint_hidden; set => _native.paint_hidden = value; }
    public Variant chain { get => _native.chain; set => _native.chain = value; }
    public int chain_parent { get => _native.chain_parent; set => _native.chain_parent = value; }
    public bool placing { get => _native.placing; set => _native.placing = value; }
    public Vector3 cursor { get => _native.cursor; set => _native.cursor = value; }
    public Vector2 mouse { get => _native.mouse; set => _native.mouse = value; }
    public string drag { get => _native.drag; set => _native.drag = value; }
    public bool drag_end { get => _native.drag_end; set => _native.drag_end = value; }
    public int drag_axis { get => _native.drag_axis; set => _native.drag_axis = value; }
    public Vector3 drag_origin { get => _native.drag_origin; set => _native.drag_origin = value; }
    public Vector3 drag_point { get => _native.drag_point; set => _native.drag_point = value; }
    public Vector2 drag_mouse { get => _native.drag_mouse; set => _native.drag_mouse = value; }
    public Vector3 drag_normal { get => _native.drag_normal; set => _native.drag_normal = value; }
    public Godot.Collections.Array<Settings> drag_before { get => _native.drag_before; set => _native.drag_before = value; }
    public Godot.Collections.Array<Vector3> drag_axes { get => _native.drag_axes; set => _native.drag_axes = value; }
    public double drag_length { get => _native.drag_length; set => _native.drag_length = value; }
    public Settings weight_before { get => _native.weight_before; set => _native.weight_before = value; }
    public Settings weight_after { get => _native.weight_after; set => _native.weight_after = value; }
    public Settings touched { get => _native.touched; set => _native.touched = value; }
    public Settings geometry_cache { get => _native.geometry_cache; set => _native.geometry_cache = value; }
    public Settings stroke_geometry { get => _native.stroke_geometry; set => _native.stroke_geometry = value; }
    public long last_paint { get => _native.last_paint; set => _native.last_paint = value; }
    public long last_hover { get => _native.last_hover; set => _native.last_hover = value; }
    public Settings hover_hit { get => _native.hover_hit; set => _native.hover_hit = value; }
    public bool compare_rest { get => _native.compare_rest; set => _native.compare_rest = value; }
    public KiwiModelSession? stroke_session { get => _native.stroke_session as KiwiModelSession; set => _native.stroke_session = value; }
    public string weight_tool { get => _native.weight_tool; set => _native.weight_tool = value; }
    public bool selected_only { get => _native.selected_only; set => _native.selected_only = value; }
    public Settings region { get => _native.region; set => _native.region = value; }
    public Vector2 region_start { get => _native.region_start; set => _native.region_start = value; }
    public bool region_additive { get => _native.region_additive; set => _native.region_additive = value; }

    public void sync() => _native.sync();

    public Godot.Collections.Array<Transform3D> world_bones() => _native.world_bones();

    public Settings pick_bone(Vector2 point, bool joints_only) => _native.pick_bone(point, joints_only);
    public Settings pick_bone(Vector2 point) => pick_bone(point, false);

    public Variant plane_hit(Vector2 point, Vector3 origin, Vector3 normal) => _native.plane_hit(point, origin, normal);

    public Vector3 placement(Vector2 point) => _native.placement(point);

    public Settings handles() => _native.handles();

    public int handle_at(Vector2 point, Settings geometry) => _native.handle_at(point, geometry);

    public void draw() => _native.draw();

    public void begin_joint(int index, bool end, Vector2 point) => _native.begin_joint(index, end, point);

    public bool begin_pose(int index, Vector2 point) => _native.begin_pose(index, point);

    public void update_drag(Vector2 point, bool snap) => _native.update_drag(point, snap);
    public void update_drag(Vector2 point) => update_drag(point, false);

    public Settings _paint_geometry(KiwiModelComponent item) => _native._paint_geometry(item);

    public void paint(Vector2 point, bool subtract, bool force) => _native.paint(point, subtract, force);
    public void paint(Vector2 point) => paint(point, false, false);
    public void paint(Vector2 point, bool subtract) => paint(point, subtract, false);

    public void finish(bool cancel) => _native.finish(cancel);
    public void finish() => finish(false);

    public bool handle_event(InputEvent input) => _native.handle_event(input);

    public void select_region(Rect2 rect, bool additive) => _native.select_region(rect, additive);
    public void select_region(Rect2 rect) => select_region(rect, false);

    public void fill_region() => _native.fill_region();

}
