using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiEnvironmentViewport : KiwiModelViewport
{
    private readonly EnvironmentViewportRuntime _environment = new();

    [Signal] public delegate void brush_settings_changedEventHandler();
    [Signal] public delegate void scatter_instance_pickedEventHandler(string layer,string identity);
    [Signal] public delegate void asset_placedEventHandler(string path, Vector3 point, Vector3 normal);
    [Signal] public delegate void cave_replacedEventHandler(string terrain_id, KiwiTerrainCave cave);
    [Signal] public delegate void water_replacedEventHandler(string terrain_id, Resource source);
    [Signal] public delegate void biomes_replacedEventHandler(string terrain_id, Resource source);
    [Signal] public delegate void world_replacedEventHandler(string world_id, Resource source);
    public Node3D renderer { get; set; } = new KiwiEnvironmentRuntime();
    public string environment_tool { get; set; } = "Select";
    public string terrain_debug_mode { get; set; } = "Off";
    public string scatter_debug_mode { get; set; } = "Off";
    public int terrain_preview_quality { get; set; } = 1;
    public double brush_radius { get; set; } = 2.0;
    public double brush_strength { get; set; } = .2;
    public double brush_falloff { get; set; } = 1.0;
    public int scatter_density_species { get; set; } = -1;
    public double scatter_density_target { get; set; } = .5;
    public double brush_spacing { get; set; } = .2;
    public int material_brush_mode { get; set; } = 0;
    public string material_brush_layer { get; set; } = "";
    public double material_brush_weight { get; set; } = 1.0;
    public double brush_target_height { get; set; } = 0.0;
    public double brush_terrace_step { get; set; } = .5;
    public double brush_shore_width { get; set; } = 4.0;
    public bool brush_square { get; set; } = false;
    public bool brush_symmetry_x { get; set; } = false;
    public bool brush_symmetry_z { get; set; } = false;
    public string stamp_path { get; set; } = "";
    public Image? stamp_image { get; set; }
    public string placement_asset { get; set; } = "";
    public bool _painting { get; set; } = false;
    public string _painting_id { get; set; } = "";
    public Vector2 _last_dab { get; set; } = Vector2.Zero;
    public double _flatten_height { get; set; } = 0.0;
    public Settings _brush_hit { get; set; } = new();
    public Settings _triangles { get; set; } = new();
    public Node3D? _drop_preview { get; set; }
    public string _drop_path { get; set; } = "";
    public Godot.Environment? _preview_environment { get; set; }
    public long _environment_key { get; set; } = 0;
    public RefCounted cave_tool { get; set; } = new KiwiEnvironmentCaveTool();
    public RefCounted water_tool { get; set; } = new KiwiEnvironmentWaterTool();
    public RefCounted biome_tool { get; set; } = new KiwiEnvironmentBiomeTool();
    public WorldRoadTool road_tool { get; set; } = new();
    private static readonly string[] _brush_tools = { "Raise","Lower","Smooth","Flatten","Level to height","Terrace","Noise","Ridge","Valley","Pinch / sharpen","Relax","Erode brush","Stamp","Smooth shoreline" };
    public static string[] brush_tools() => (string[])_brush_tools.Clone();

    public override void _Ready() => _environment.setup(this);
    public override void _ExitTree()
    {
        _environment.release_diagnostics(this);
        base._ExitTree();
    }
    public override Settings capture_state() => _environment.capture(this);
    public override void restore_state(Settings state) => _environment.restore(this, state);
    public bool terrain_base_wireframe()=>_environment.base_wireframe(this);
    public void toggle_terrain_wireframe()=>_environment.toggle_wireframe(this);
    public override void frame(bool all) => _environment.frame(this, all);
    public KiwiEnvironmentSession? environment_session() => _environment.environment_session(this) as KiwiEnvironmentSession;
    public override void sync() => _environment.sync(this);
    public void _sync_lighting() => _environment.sync_lighting(this);
    public override Settings geometry() => _environment.geometry(this);
    public override void _Process(double delta) => _environment.process(this, delta);
    public Settings _pick(Vector2 point, bool terrain_only, Godot.Collections.Array<string> excluded) => _environment.pick(this, point, terrain_only, excluded.ToArray());
    public override void _draw_overlay() => _environment.draw(this);
    public void _dab(Vector2 point, bool subtract) => _environment.dab(this, point, subtract);
    public override void _gui_input(InputEvent input) => _environment.handle(this, input);
    public bool _can_drop_data(Vector2 point, Variant data) => _environment.can_drop_data(this, point, data);
    public override bool _CanDropData(Vector2 point, Variant data) => _can_drop_data(point, data);
    public void _drop_data(Vector2 point, Variant data) => _environment.drop_data(this, point, data);
    public override void _DropData(Vector2 point, Variant data) => _drop_data(point, data);
    public Vector3 _placement_point(Vector3 point, string terrain_id) => _environment.placement_point(this, point, terrain_id);
    public Vector3 _placement_point(Vector3 point) => _placement_point(point, "");
    public void _clear_preview() => _environment.clear_preview(this);
    public override void cancel_all() => _environment.cancel_all(this);
    public void _finish_brush(bool cancelled) => _environment.finish_brush(this, cancelled);
    public void _finish_brush() => _finish_brush(false);
    public override Settings pick(Vector2 point, Godot.Collections.Array<string> excluded) =>
        _pick(point, false, excluded);

    public Settings pick_terrain(Vector2 point) => _pick(point, true, new());

    public override void _Notification(int what)
    {
        if (what == NotificationDragEnd)
            _environment.clear_preview(this);
    }
}
