using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiImageCanvas : Control
{
    private readonly ImageCanvasSelectionOperations _operations = new();

    private static Godot.Collections.Array<T> TypedPoints<[MustBeVariant] T>(GArray points)
    {
        var result = new Godot.Collections.Array<T>();
        foreach (var point in points) result.Add(point.As<T>());
        return result;
    }

    [Signal] public delegate void selection_changedEventHandler();
    [Signal] public delegate void gesture_startedEventHandler();
    [Signal] public delegate void gesture_changedEventHandler();
    [Signal] public delegate void gesture_finishedEventHandler();
    [Signal] public delegate void gesture_cancelledEventHandler();
    [Signal] public delegate void create_requestedEventHandler(string kind, Rect2 bounds, Vector2[] points);
    [Signal] public delegate void duplicate_requestedEventHandler();
    [Signal] public delegate void text_edit_requestedEventHandler();
    [Signal] public delegate void files_droppedEventHandler(string[] paths, Vector2 at);
    [Signal] public delegate void color_sampledEventHandler(Color color);
    [Signal] public delegate void hint_changedEventHandler(string message);
    [Signal] public delegate void brush_size_changedEventHandler(double value);
    [Signal] public delegate void correction_scale_changedEventHandler(double value);
    [Signal] public delegate void threshold_changedEventHandler(double value);
    [Signal] public delegate void polygon_committedEventHandler(Vector2[] points);

    public KiwiImageDocument? document { get; set; }
    public Texture2D? preview { get; set; }
    public bool preview_screen_space { get; set; } = false;
    public Godot.Collections.Array<string> selected { get; set; } = new();
    public string tool { get; set; } = "move";
    public double zoom = 0.7;
    public Vector2 pan { get; set; } = Vector2.Zero;
    public bool snapping { get; set; } = true;
    public Godot.Collections.Array<double> snap_guides_x { get; set; } = new();
    public Godot.Collections.Array<double> snap_guides_y { get; set; } = new();
    public Color color { get; set; } = new Color("62d9bc");
    public long _value_inverse_key { get; set; } = 0;
    public Color _value_inverse_color { get; set; } = Colors.White;
    public Image? _value_mask { get; set; }
    public Transform2D _value_mask_mapping { get; set; } = Transform2D.Identity;
    public string painting_mode { get; set; } = "color";
    public double material_strength { get; set; } = 1.0;
    public KiwiLivePaintRegion? _material_region { get; set; }
    public string _material_template_id { get; set; } = "";
    public bool _material_bake_after { get; set; } = false;
    public string _material_previous_template { get; set; } = "";
    public bool _material_busy { get; set; } = false;
    public Image? _material_flood_source { get; set; }
    public Vector2 _material_stroke_anchor { get; set; } = Vector2.Zero;
    public bool _material_direction_set { get; set; } = false;
    public RefCounted? _material_stamps { get; set; }
    public RefCounted? _live_eraser { get; set; }
    public double brush_size { get; set; } = 28.0;
    public double hardness { get; set; } = 0.8;
    public double brush_opacity { get; set; } = 1.0;
    public double fill_threshold { get; set; } = 0.08;
    public string brush_mode { get; set; } = "freehand";
    public string brush_type { get; set; } = "normal";
    public double soften_strength { get; set; } = .5;
    public Image? _soften_source { get; set; }
    public bool _soften_opaque { get; set; } = false;
    public double correction_strength { get; set; } = 0.5;
    public double correction_scale { get; set; } = 1.0;
    public bool _erase_modifier { get; set; } = false;
    public KiwiStrokeCorrector? _corrector { get; set; }
    public Rect2I _corrected_tail_bounds { get; set; } = new Rect2I();
    public Vector2I _ink_origin { get; set; } = Vector2I.Zero;
    public double _corrected_stamp_distance { get; set; } = 0.0;
    public bool _corrected_started { get; set; } = false;
    public Rect2I _corrected_all_bounds { get; set; } = new Rect2I();
    public bool paint_new_layer { get; set; } = false;
    public Image? selection { get; set; }
    public Transform2D selection_transform { get; set; } = Transform2D.Identity;
    public Transform2D selection_inverse { get; set; } = Transform2D.Identity;
    public Variant selection_forward_warp { get; set; }
    public Variant selection_inverse_warp { get; set; }
    public RefCounted? _selection_mapping { get; set; }
    public Vector2 selection_preview_origin { get; set; } = Vector2.Zero;
    public Vector2 _selection_preview_size { get; set; } = Vector2.Zero;
    public ImageTexture? selection_texture { get; set; }
    public Rect2 pixel_selection_bounds { get; set; } = new Rect2();
    public string path_layer_id { get; set; } = "";
    public string pixel_mode { get; set; } = "brush";
    public bool pixel_box_select { get; set; } = false;
    public Image? _pixel_area_base { get; set; }
    public Rect2I _pixel_area_previous { get; set; } = new Rect2I();
    public bool pixel_match_all { get; set; } = false;
    public bool edge_magnet { get; set; } = false;
    public double edge_threshold { get; set; } = .4;
    public double object_threshold = .5;
    public KiwiPixelSelectionEngine smart_selection { get; set; } = new();
    public KiwiPixelEdgeMagnet _edge_follower { get; set; } = new();
    public Vector2 _edge_preview { get; set; } = Vector2.Inf;
    public Image? _smart_base { get; set; }
    public Vector2 _smart_seed { get; set; } = Vector2.Zero;
    public Settings _object_committed { get; set; } = new();
    public string _pan_previous_drag { get; set; } = "";
    public bool _edge_motion_pending { get; set; } = false;
    public Vector2 _edge_motion_point { get; set; } = Vector2.Zero;
    public bool _edge_hover_pending { get; set; } = false;
    public long _smart_request { get; set; } = -1;
    public bool _smart_subtract { get; set; } = false;
    public bool _smart_ready { get; set; } = false;
    public bool _smart_has_proposal { get; set; } = false;
    public bool _smart_apply_when_ready { get; set; } = false;
    public bool paint_selection_only { get; set; } = false;
    public Vector2[] _polygon_before { get; set; } = Array.Empty<Vector2>();
    public long _polygon_index { get; set; } = -1;
    public TextureRect _selection_overlay { get; set; } = new();
    public RefCounted warp_tool { get; set; } = new ImageWarpInteraction();
    public RefCounted repair_tool { get; set; } = new ImageRepairInteraction();
    public Image? pixel_source { get; set; }
    public double selection_alpha { get; set; } = 1.0;
    public double selection_falloff { get; set; } = 0.0;
    public Image? _pixel_alpha_base { get; set; }
    public Image? _pixel_alpha_ink { get; set; }
    public Image? _pixel_alpha_stamp { get; set; }
    public string _pixel_alpha_stamp_key { get; set; } = "";
    public Rect2I pixel_domain { get; set; } = new Rect2I();
    public string _drag { get; set; } = "";
    public Vector2 _start { get; set; } = Vector2.Zero;
    public Vector2 _last { get; set; } = Vector2.Zero;
    public Vector2 _mouse { get; set; } = Vector2.Zero;
    public Rect2 _bounds { get; set; } = new Rect2();
    public Vector2 _resize_grab_offset { get; set; } = Vector2.Zero;
    public bool _resize_proxy_active { get; set; } = false;
    public Vector2 _resize_proxy_screen { get; set; } = Vector2.Zero;
    public Godot.Collections.Array<Settings> _originals { get; set; } = new();
    public Vector2[] _points { get; set; } = Array.Empty<Vector2>();
    public Image? _paint_image { get; set; }
    public byte[] _paint_data { get; set; } = Array.Empty<byte>();
    public KiwiImageLayer? _paint_layer { get; set; }
    public Image? _stroke_base { get; set; }
    public Vector2[] _stroke_points { get; set; } = Array.Empty<Vector2>();
    public bool _paint_created_layer { get; set; } = false;
    public long _selection_operation { get; set; } = 0;
    public bool _moved { get; set; } = false;
    public long _vertex_index { get; set; } = -1;
    public string _pending_single { get; set; } = "";
    public string _active_mode { get; set; } = "freehand";
    public Vector2 _shape_end { get; set; } = Vector2.Zero;
    public Vector2 _shape_control { get; set; } = Vector2.Zero;
    public Vector2 _shape_control_end { get; set; } = Vector2.Zero;
    public Vector2 _shape_grab_offset { get; set; } = Vector2.Zero;
    public Vector4 _circle_profiles { get; set; } = new Vector4(2,2,2,2);
    public long _shape_handle { get; set; } = -1;
    public Image? _stamp { get; set; }
    public string _stamp_key { get; set; } = "";
    public Image? _stroke_ink { get; set; }
    public Rect2I _stroke_dirty { get; set; } = new Rect2I();

    public bool stroke_correct
    {
        get => brush_type == "stroke_correct";
        set
        {
            if (value) brush_type = "stroke_correct";
            else if (stroke_correct) brush_type = "normal";
        }
    }

    public void _prepare_source_color() => _operations.prepare_source_color(this);
    public Color _source_color(Vector2 point) => _operations.source_color(this,point);
    public override void _Ready() => _operations.ready(this);
    public void _process(double delta) => _Process(delta);
    public override void _Process(double _delta) => _operations.process(this,_delta);
    public void _sync_selection_overlay() => _operations.sync_selection_overlay(this);
    public Vector2 origin() => _operations.origin(this);
    public Vector2 to_document(Vector2 point) => _operations.to_document(this,point);
    public void fit() => _operations.fit(this);
    public void set_zoom(double value, Vector2 anchor) => _operations.set_zoom(this,value,anchor);
    public void set_zoom(double value) => set_zoom(value, new Vector2(-1, -1));
    public Rect2 selection_bounds() => _operations.selection_bounds(this);
    public override void _Draw() => _operations.draw(this);
    public Godot.Collections.Array<Vector2> _projected_handles(Rect2 rect) => TypedPoints<Vector2>(_operations.projected_handles(this,rect));
    public Godot.Collections.Array<Vector2> _raw_handles(Rect2 rect) => TypedPoints<Vector2>(_operations.raw_handles(rect));
    public Godot.Collections.Array<Vector2> _handles(Rect2 rect) => TypedPoints<Vector2>(_operations.handles(this,rect));
    public Vector2 _rotation_handle(Rect2 rect) => _operations.rotation_handle(this,rect);
    public KiwiImageLayer? hit(Vector2 point) => _operations.hit(this,point) as KiwiImageLayer;
    public virtual void _input_canvas(InputEvent input) => _operations.input_canvas(this,input);
    public void _begin_transform(string action) => _operations.begin_transform(this,action);
    public virtual void _transform(Vector2 point, bool constrained, bool control) => _operations.transform(this,point,constrained,control);
    public void _transform(Vector2 point, bool constrained) => _transform(point, constrained, false);
    public void _resize_single(Vector2 point, int index, bool constrained, bool use_snap) => _operations.resize_single(this,point,index,constrained,use_snap);
    public void cancel_gesture() => _operations.cancel_gesture(this);
    public void finish_path() => _operations.finish_path(this);
    public Vector2[] _shape_path() => _operations.shape_path(this);
    public Godot.Collections.Array<Vector2> _shape_handles() => TypedPoints<Vector2>(_operations.shape_handles(this));
    public Vector2 _shape_screen_handle(Vector2 point) => _operations.shape_screen_handle(this,point);
    public void _move_shape_handle(Vector2 point, bool constrained) => _operations.move_shape_handle(this,point,constrained);
    public Vector2 _constrain_shape_point(Vector2 point, bool constrained) => _operations.constrain_shape_point(this,point,constrained);
    public void confirm_stroke() => _operations.confirm_stroke(this);
    public bool selected_pixel(Vector2 point) => _operations.selected_pixel(this,point,_has_selection_warp(true));
    public double selection_coverage(Vector2 point) => _operations.selection_coverage(this,point,_has_selection_warp(true));
    public bool _paint_pixel_allowed(Vector2 point) => _operations.paint_pixel_allowed(this,point,_has_selection_warp(true));
    public void _set_erase_modifier(bool enabled) => _operations.set_erase_modifier(this,enabled);
    public Rect2I _corrected_path_bounds(Vector2[] path) => _operations.corrected_path_bounds(this,path);
    public void _paint_corrected_path(Vector2[] path, bool commit) => _operations.paint_corrected_path(this,path,commit);
    public void _paint_corrected_path(Vector2[] path) => _paint_corrected_path(path, false);
    public void _flush_corrected_stroke() => _operations.flush_corrected_stroke(this);
    public void _paint_line(Vector2 from, Vector2 to, bool upload) => _operations.paint_line(this,from,to,upload);
    public void _paint_line(Vector2 from, Vector2 to) => _paint_line(from, to, true);
    public void _upload_paint() => _operations.upload_paint(this);
    public void _upload_native_paint() => _operations.upload_native_paint(this);
    public void _replace_paint_texture() => _operations.replace_paint_texture(this);
    public void _update_paint_texture() => _operations.update_paint_texture(this);
    public void _paint_curve(Vector2 from, Vector2 control, Vector2 to) => _operations.paint_curve(this,from,control,to);
    public Vector2 _curve_control(Vector2 from, Vector2 to) => _operations.curve_control(this,from,to);
    public void _flood(Vector2 point) => _operations.flood(this,point);
    public double canvas_threshold_bytes(double value) => _operations.threshold_bytes(value);
    public void _make_selection(string kind, Rect2 rect) => _operations.make_selection(this,kind,rect);
    public void clear_selection() => _operations.clear_selection(this);
    public void sync_pixel_selection() => _operations.sync_pixel_selection(this);
    public void _update_selection_preview() => _operations.update_selection_preview(this);
    public void _update_warped_selection_preview() => _operations.update_warped_selection_preview(this);
    public static Godot.Collections.Array<Vector3> _selection_projection(Vector2[] corners)
    {
        using var operations = new ImageCanvasSelectionOperations();
        return TypedPoints<Vector3>(operations.selection_projection(corners));
    }
    public void bake_selection_transform() => _operations.bake_selection_transform(this);
    public void _begin_pixel_selection(Vector2 point, bool lasso) => _operations.begin_pixel_selection(this,point,lasso);
    public void _begin_pixel_selection(Vector2 point) => _begin_pixel_selection(point, false);
    public void _update_pixel_box(Vector2 point) => _operations.update_pixel_box(this,point);
    public void _apply_pixel_lasso(bool coverage_only) => _operations.apply_pixel_lasso(this,coverage_only);
    public void _apply_pixel_lasso() => _apply_pixel_lasso(false);
    public void _flush_edge_motion() => _operations.flush_edge_motion(this);
    public void _pixel_brush_line(Vector2 from, Vector2 to) => _operations.pixel_brush_line(this,from,to);
    public void prepare_smart_selection() => _operations.prepare_smart_selection(this);
    public void set_object_threshold(double value) => _operations.set_object_threshold(this,value);
    public void commit_object_selection() => _operations.commit_object_selection(this);
    public void _smart_proposed(Image? mask, string kind, long request) => _operations.smart_proposed(this,mask,kind,request);
    public long _request_smart_mask(string kind, Vector2 point, double threshold, double width) => _operations.request_smart_mask(this,kind,point,threshold,width);
    public long _request_smart_mask(string kind, Vector2 point, double threshold) => _request_smart_mask(kind, point, threshold, 1);
    public void _pixel_flood(Vector2I start) => _operations.pixel_flood(this,start);
    public void _pixel_alpha_path(Vector2[] path) => _operations.pixel_alpha_path(this,path);
    public override bool _CanDropData(Vector2 _position, Variant data) => _operations.can_drop_data(data);
    public Vector2 _snap_polygon_point(Vector2 at, bool control) => _operations.snap_polygon_point(this,at,control);
    public Vector2 _snap_polygon_point(Vector2 at) => _snap_polygon_point(at, false);
    public long _polygon_insert(Vector2 at) => _operations.polygon_insert(this,at);
    public override void _DropData(Vector2 at, Variant data) => _operations.drop_data(this,at,data.AsGodotDictionary());
    public void _material_flood(Vector2 point) => _operations.material_flood(this,point);

    public bool _has_selection_warp() => _has_selection_warp(false);

    public bool _has_selection_warp(bool inverse) =>
        EngineVariantDispatch.CallableValid(inverse ? selection_inverse_warp : selection_forward_warp);

    public Vector2 _map_selection_point(Vector2 point) => _map_selection_point(point, false);

    public Vector2 _map_selection_point(Vector2 point, bool inverse)
    {
        if (!_has_selection_warp(inverse))
            return (inverse ? selection_inverse : selection_transform) * point;
        using var args = new GArray { point };
        return EngineVariantDispatch.InvokeCallable(inverse ? selection_inverse_warp : selection_forward_warp, args).AsVector2();
    }

    private KiwiImageRenderer? PaintRenderer
    {
        get
        {
            var host = repair_tool.Get("workspace");
            return host.VariantType == Variant.Type.Object ? host.AsGodotObject()?.Get("renderer").As<KiwiImageRenderer>() : null;
        }
    }

    public Variant _finish(Vector2 point) => GodotAsyncResult.StartVariant(FinishGesture(point));

    private async Task<Variant> FinishGesture(Vector2 point)
    {
        var request = _operations.prepare_finish(this, point);
        if (request.Count == 0)
            return default;
        if (request["bake"].AsBool() && PaintRenderer is { } renderer)
            await renderer.BakeLiveMaterial(_material_template_id);
        if (IsInstanceValid(this) && IsInsideTree())
            _operations.complete_finish(this, request);
        return default;
    }

    public Variant _begin_paint(Vector2 point) => GodotAsyncResult.StartVariant(BeginPaint(point));

    private async Task<Variant> BeginPaint(Vector2 point)
    {
        var request = _operations.prepare_paint(this, point);
        if (request.Count == 0)
            return default;
        if (request["source"].AsBool())
        {
            if (PaintRenderer is not { } renderer)
                return default;
            var source = await renderer.ReadSource(request["item"].As<KiwiImageLayer>());
            if (!IsInstanceValid(this) || !IsInsideTree() || !_operations.accept_paint_source(this, request, source))
                return default;
        }
        _operations.begin_paint(this, point, request);
        return default;
    }
}
