using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiModelViewport : Control
{
    private string _modelDropCandidate = "";
    private bool _modelDropAccepted;
    private string DroppedModelPath(Variant data)
    {
        var paths = ActorTimelineCanvas.dropped_paths(data);
        if (paths.Length != 1) return "";
        string path = paths[0];
        string extension = path.GetExtension().ToLowerInvariant();
        if (extension is not ("tres" or "res" or "mesh" or "glb" or "gltf" or "obj" or "fbx")) return "";
        if ((extension is "obj" or "fbx") && !ResourceLoader.Exists(path)) return "";
        if (_modelDropCandidate != path)
        {
            _modelDropCandidate = path;
            using var imports = new ActorFileImportOperations();
            _modelDropAccepted = imports.type_for_path(path).ToString() == "basic_mesh";
        }
        return _modelDropAccepted ? path : "";
    }
    public override bool _CanDropData(Vector2 atPosition, Variant data) => DroppedModelPath(data).Length > 0;
    public override void _DropData(Vector2 atPosition, Variant data)
    {
        string path = DroppedModelPath(data);
        if (path.Length > 0) GetTree().GetFirstNodeInGroup("actor_scene_tabs")?.Call("open_model", path);
    }
    public override void _Notification(int what)
    {
        if (what == NotificationDragEnd) { _modelDropCandidate = ""; _modelDropAccepted = false; }
    }
    [Signal] public delegate void command_requestedEventHandler(string command);
    [Signal] public delegate void gesture_finishedEventHandler();
    [Signal] public delegate void mesh_edit_committedEventHandler(string operation, double amount);
    [Signal] public delegate void noticeEventHandler(string message);
    private readonly ModelViewportState _state_native = new();
    private readonly ModelViewportInput _input_native = new();
    private readonly ModelViewportSync _sync_native = new();
    private readonly ModelViewportTransforms _transforms_native = new();
    public ModelViewportNavigation _navigation_native { get; } = new();
    private readonly ModelViewportPicking _picking_native = new();
    private readonly ModelViewportOverlay _overlay_native = new();
    public KiwiModelSession? session { get; set; }
    public SubViewport viewport { get; set; } = new();
    public Node3D world { get; set; } = new();
    public Camera3D camera { get; set; } = new();
    public TextureRect display { get; set; } = new();
    public Control overlay { get; set; } = new();
    public MeshInstance3D grid { get; set; } = new();
    public Settings visuals { get; set; } = new();
    public Settings evaluated { get; set; } = new();
    public Settings signatures { get; set; } = new();
    public Settings preview_hidden { get; set; } = new();
    public int upload_budget_usec { get; set; } = 4000;
    public Settings _material_scope { get; set; } = new();
    public double _natural_preview_time { get; set; } = 0.0;
    public string tool { get; set; } = "Move";
    public bool local_axes { get; set; } = false;
    public bool xray { get; set; } = false;
    public bool wireframe { get; set; } = false;
    public bool show_normals { get; set; } = false;
    public bool show_edges { get; set; } = true;
    public double grid_step { get; set; } = .25;
    public bool snap { get; set; } = false;
    public int sculpt_symmetry { get; set; } = -1;
    public double sculpt_symmetry_offset { get; set; }
    public int transform_symmetry { get; set; } = -1;
    public double transform_symmetry_offset { get; set; }
    public string snap_kind { get; set; } = "Grid";
    public bool align_surface { get; set; } = false;
    public bool proportional { get; set; } = false;
    public bool proportional_connected { get; set; } = true;
    public bool _weights_connected { get; set; } = true;
    public string proportional_falloff { get; set; } = "Smooth";
    public string sculpt_falloff { get; set; } = "Smooth";
    public double radius { get; set; } = 1.5;
    public double strength { get; set; } = .3;
    public string sculpt { get; set; } = "";
    public bool sculpt_remesh { get; set; }
    public int sculpt_remesh_resolution { get; set; } = 48;
    public bool push_pull { get; set; } = false;
    public bool _extruding { get; set; } = false;
    public double _extrude_amount { get; set; } = 0.0;
    internal KiwiModelMesh? ExtrusionDisplay { get; set; }
    internal Vector3[] ExtrusionShapeOffsets { get; set; } = Array.Empty<Vector3>();
    internal int[] ExtrusionFaces { get; set; } = Array.Empty<int>();
    internal Transform3D ExtrusionWorld { get; set; } = Transform3D.Identity;
    public int _extrude_reference_face { get; set; } = -1;
    public string _extrude_numeric { get; set; } = "";
    public Vector3 target { get; set; } = Vector3.Zero;
    public double distance { get; set; } = 7.0;
    public double yaw { get; set; } = .65;
    public double pitch { get; set; } = -.4;
    public double fly_speed { get; set; } = 4.0;
    public bool _pending_sync { get; set; } = true;
    public bool _navigating { get; set; } = false;
    public bool _panning { get; set; } = false;
    public bool _orbiting { get; set; } = false;
    public bool _pressed { get; set; } = false;
    public bool _box { get; set; } = false;
    public Vector2 _start { get; set; } = Vector2.Zero;
    public Vector2 _mouse { get; set; } = Vector2.Zero;
    public bool _drag { get; set; } = false;
    public string _transform_component_id { get; set; } = "";
    public bool _modal { get; set; } = false;
    public int _axis { get; set; } = -1;
    public bool _plane { get; set; } = false;
    public Vector3 _pivot { get; set; } = Vector3.Zero;
    public Godot.Collections.Array<Vector3> _axes { get; set; } = new();
    public Vector3 _start_world { get; set; } = Vector3.Zero;
    public KiwiModelDocument? _source { get; set; }
    public string _numeric { get; set; } = "";
    public string _create { get; set; } = "";
    public int _create_phase { get; set; } = 0;
    internal readonly System.Collections.Generic.List<Vector3> TubePath = new();
    internal Basis TubePlane;
    internal Vector3 TubeOrigin;
    internal Vector3 TubeCursor;
    internal float TubeRadius = .15f;
    public Vector3 _create_origin { get; set; } = Vector3.Zero;
    internal Basis CreationSurface;
    internal Vector3 CreationCenter;
    internal string CreationTarget = "";
    internal readonly System.Collections.Generic.List<Vector2> SurfaceSketch = new();
    internal KiwiModelDocument? SurfaceSketchDocument;
    internal long SurfaceSketchRevision;
    internal string SurfaceCreationToken = "";
    internal KiwiModelDocument? PrimitiveCreationDocument;
    internal string PrimitiveCreationToken = "";
    internal KiwiModelDocument? MeshGestureDocument;
    internal string MeshGestureToken = "";
    internal readonly System.Collections.Generic.List<Vector3> RetopologyPoints = new();
    internal bool RetopologySketching;
    internal int RetopologyDragPoint = -1;
    internal bool RetopologyDragInserted;
    internal Vector3 RetopologyDragOriginal;
    internal Vector3 RetopologyDragOriginalNormal;
    internal ulong RetopologySnapMeshId;
    internal Vector2I[] RetopologySnapEdges = Array.Empty<Vector2I>();
    internal int[] RetopologySnapVertices = Array.Empty<int>();
    internal Vector2 RetopologySketchLast;
    internal string RetopologyReference = "";
    internal string RetopologyTarget = "";
    internal Vector3 RetopologyNormal = Vector3.Zero;
    internal float RetopologyOffset;
    internal readonly ModelRetopologyDraftResources RetopologyDraftResources = new();
    internal long RetopologyDraftRevision;
    internal long RetopologyReferenceSignature;
    internal long RetopologyTargetSignature;
    internal long RetopologyReferenceVisualSignature;
    internal long RetopologyTargetVisualSignature;
    public KiwiModelComponent? _create_component { get; set; }
    public int[] _selected_vertices { get; set; } = System.Array.Empty<int>();
    internal int[] TransformMirrorPairs = System.Array.Empty<int>();
    internal int[] TransformMirrorSources = System.Array.Empty<int>();
    public Settings _selected_lookup { get; set; } = new();
    public float[] _weights { get; set; } = System.Array.Empty<float>();
    public double _weights_radius { get; set; } = -1.0;
    public string _weights_falloff { get; set; } = "";
    public bool _weights_failed { get; set; }
    public RefCounted? rig_tool { get; set; }
    public RefCounted groom_tool { get; set; } = new KiwiGroomTool();

    public override void _Ready() => _state_native.setup(this);
    public override void _ExitTree()
    {
        _input_native.cancel_sculpt(this);
        if (GodotObject.IsInstanceValid(session))
        {
            if (_extruding) _transforms_native.finish_extrusion(this,true);
            else if (_drag) _transforms_native.finish_transform(this,true);
        }
        RetopologyDraftResources.Clear();
        ExtrusionDisplay?.Dispose(); ExtrusionDisplay=null;
        _picking_native.clear_triangle_cache(); _picking_native.clear_shape_display();
    }
    public void update_camera() => _navigation_native.update_camera(this);
    public void set_view(string view) => _navigation_native.set_view(this, view);
    public virtual void frame(bool all) => _navigation_native.frame(this, all);
    public void frame() => frame(false);
    public void rebuild_grid() => _navigation_native.rebuild_grid(this);
    public long marker_visibility_revision { get; set; }
    public virtual void sync()
    {
        marker_visibility_revision++;
        _sync_native.sync(this);
    }
    public override void _Process(double delta) => _sync_native.process(this, delta);
    public Vector2 project(Vector3 point) => _picking_native.project(this, point);
    public Settings ray(Vector2 point) => _picking_native.ray(this, point);
    public virtual Settings pick(Vector2 point, Godot.Collections.Array<string> excluded) => _picking_native.pick(this, point, excluded);
    public Settings pick_reference(Vector2 point, Godot.Collections.Array<string> excluded) => _picking_native.pick_reference(this, point, excluded);
    internal TriangleMesh? ImportedSkinTriangles(MeshInstance3D visual) => _picking_native.ImportedSkinTriangles(visual);
    public Settings pick(Vector2 point) => pick(point, new());
    public int face_at(KiwiModelComponent item, Vector2 point) => _picking_native.face_at(this, item, point);
    public bool visible_point(Vector3 point) => _picking_native.visible_point(this, point);
    public int element_at(Vector2 point) => _picking_native.element_at(this, point);
    public void select_at(Vector2 point, bool additive) => _picking_native.select_at(this, point, additive);
    public void box_select(Rect2 rect, bool additive) => _picking_native.box_select(this, rect, additive);
    public virtual Settings geometry() => _picking_native.geometry(this);
    public int handle_at(Vector2 point, Settings data) => _picking_native.handle_at(this, point, data);
    public bool begin_transform(int index, Vector2 point, bool modal) => _transforms_native.begin_transform(this, index, point, modal);
    public bool begin_transform(int index, Vector2 point) => begin_transform(index, point, false);
    public Vector3 screen_plane(Vector2 point, Vector3 pivot, Vector3 normal) => _transforms_native.screen_plane(this, point, pivot, normal);
    public Vector3 screen_plane(Vector2 point, Vector3 pivot) => screen_plane(point, pivot, Vector3.Zero);
    public void update_transform(Vector2 point, bool ctrl) => _transforms_native.update_transform(this, point, ctrl);
    public void update_transform(Vector2 point) => update_transform(point, false);
    public void finish_transform(bool cancel) => _transforms_native.finish_transform(this, cancel);
    public void finish_transform() => finish_transform(false);
    public bool begin_extrusion(Vector2 point) => _transforms_native.begin_extrusion(this, point);
    public void update_extrusion(Vector2 point, bool ctrl) => _transforms_native.update_extrusion(this, point, ctrl);
    public void update_extrusion(Vector2 point) => update_extrusion(point, false);
    public void finish_extrusion(bool cancel) => _transforms_native.finish_extrusion(this, cancel);
    public void finish_extrusion() => finish_extrusion(false);
    public Settings snap_target(Vector2 point) => _transforms_native.snap_target(this, point);
    public virtual void _draw_overlay() => _overlay_native.draw(this);
    public void _draw_handles_and_navigation(string custom_hint) => _overlay_native.draw_handles_and_navigation(this, custom_hint);
    public void _draw_handles_and_navigation() => _draw_handles_and_navigation("");
    public void start_creation(string kind) => _input_native.start_creation(this, kind);
    public bool _creation_input(InputEvent input) => _input_native.creation_input(this, input);
    public void sculpt_at(Vector2 point, Vector2 previous, bool erase) => _transforms_native.sculpt_at(this, point, previous, erase);
    public void cancel_sculpt() => _input_native.cancel_sculpt(this);
    public void sculpt_at(Vector2 point, Vector2 previous) => sculpt_at(point, previous, false);
    public virtual void _gui_input(InputEvent input) => _input_native.handle(this, input);
    public override void _GuiInput(InputEvent input) => _gui_input(input);
    public virtual Settings capture_state() => _state_native.capture(this);
    public virtual void cancel_all() => _state_native.cancel_all(this);
    public virtual void restore_state(Settings state) => _state_native.restore(this, state);
    public void _resize()
    {
        viewport.Size = new Vector2I(Math.Max(64, (int)Size.X), Math.Max(64, (int)Size.Y));
    }

    public void request_sync()
    {
        _pending_sync = true;
        overlay.QueueRedraw();
    }

    public Variant flush_preview() => GodotAsyncResult.Start(FlushPreview());

    private async Task<bool> FlushPreview()
    {
        while (_pending_sync && ProjectFileThumbnailRequest.Current(this))
        {
            sync();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        return !_pending_sync;
    }

    public Vector2 _source_screen() => project(_pivot);
}
