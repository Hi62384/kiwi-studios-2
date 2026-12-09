using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorTimelineCanvas : Control
{
    private readonly TimelineCanvasOperations _operations = new();

    [Signal] public delegate void time_selectedEventHandler(double time);
    [Signal] public delegate void scroll_requestedEventHandler(double time);
    [Signal] public delegate void layer_scroll_requestedEventHandler(double offset);
    [Signal] public delegate void assets_droppedEventHandler(string[] paths, double time, int layer);
    [Signal] public delegate void interaction_changedEventHandler(string hint);
    [Signal] public delegate void context_requestedEventHandler(Vector2 screen_position, bool actor_clicked, double timeline_time, int layer);
    public ActorTimeline? model { get; set; }
    public ActorRegistry? registry { get; set; }
    public double pixels_per_second { get; set; } = 65.0;
    public double row_height { get; set; } = RowHeight;
    public double scroll_time { get; set; } = 0.0;
    public double scroll_rows { get; set; } = 0.0;
    public double playhead { get; set; } = 0.0;
    public bool snap_enabled { get; set; } = true;
    public bool magnet_enabled { get; set; } = false;
    public bool split_tool { get; set; } = false;
    public string drag_id { get; set; } = "";
    public double preview_time { get; set; } = 0.0;
    public double _drag_offset { get; set; } = 0.0;
    public bool scrubbing { get; set; } = false;
    public double _scrub_origin { get; set; } = 0.0;
    public string drag_mode { get; set; } = "move";
    public double preview_duration { get; set; } = 0.0;
    public int preview_layer { get; set; } = 0;
    public bool preview_valid { get; set; } = true;
    public double _original_start { get; set; } = 0.0;
    public double _original_end { get; set; } = 0.0;
    public double _pointer_x { get; set; } = 0.0;
    public bool _bypass_snap { get; set; } = false;
    public Godot.Collections.Array<string> _drag_ids { get; set; } = new();
    public Settings _drag_originals { get; set; } = new();
    public Settings _preview_states { get; set; } = new();
    public bool box_selecting { get; set; } = false;
    public Vector2 _box_start { get; set; } = new();
    public Vector2 _box_current { get; set; } = new();
    public Godot.Collections.Array<string> _box_base_selection { get; set; } = new();
    public ActorData? _fade_actor { get; set; }
    public StringName _fade_key { get; set; } = new();
    public double _fade_original { get; set; } = 0.0;
    public double _fade_pointer { get; set; } = 0.0;
    public Settings recording_preview { get; set; } = new();
    public float[] recording_peaks { get; set; } = System.Array.Empty<float>();
    public string[] _asset_paths { get; set; } = System.Array.Empty<string>();
    public Godot.Collections.Array<Settings> _asset_templates { get; set; } = new();
    public Godot.Collections.Array<Settings> _asset_previews { get; set; } = new();

    public double magnetic_delta(double delta, Godot.Collections.Array<double> moving_times, Godot.Collections.Array<string> exclude_clips, Godot.Collections.Array<string> exclude_keys, bool keyframe_view, bool include_playhead) => _operations.magnetic_delta(this, delta, (GArray)moving_times, (GArray)exclude_clips, (GArray)exclude_keys, keyframe_view, include_playhead);
    public double magnetic_delta(double delta, Godot.Collections.Array<double> moving_times) => magnetic_delta(delta, moving_times, new(), new(), false, true);
    public double magnetic_delta(double delta, Godot.Collections.Array<double> moving_times, Godot.Collections.Array<string> exclude_clips) => magnetic_delta(delta, moving_times, exclude_clips, new(), false, true);
    public double magnetic_delta(double delta, Godot.Collections.Array<double> moving_times, Godot.Collections.Array<string> exclude_clips, Godot.Collections.Array<string> exclude_keys) => magnetic_delta(delta, moving_times, exclude_clips, exclude_keys, false, true);
    public double magnetic_delta(double delta, Godot.Collections.Array<double> moving_times, Godot.Collections.Array<string> exclude_clips, Godot.Collections.Array<string> exclude_keys, bool keyframe_view) => magnetic_delta(delta, moving_times, exclude_clips, exclude_keys, keyframe_view, true);
    public double snapped_playhead(double time, bool bypass, bool keyframe_view) => _operations.snapped_playhead(this, time, bypass, keyframe_view);
    public double snapped_playhead(double time) => snapped_playhead(time, false, false);
    public double snapped_playhead(double time, bool bypass) => snapped_playhead(time, bypass, false);
    public int display_layer_count() => _operations.display_layer_count(this);
    public void _clear_asset_drag() => _operations.clear_asset_drag(this);
    public bool preview_assets(Vector2 at_position, string[] paths) => _operations.preview_assets(this, at_position, paths);
    public Vector2 fade_handle(int index, bool incoming) => _operations.fade_handle(this, index, incoming);
    public void _draw_fades(int index, Rect2 rect) => _operations.draw_fades(this, index, rect);
    public void _cancel_fade() => _operations.cancel_fade(this);
    public override void _Ready() => _operations.ready(this);
    public static string[] dropped_paths(Variant data)
    {
        using var operations = new TimelineCanvasOperations();
        return operations.dropped_paths(data);
    }
    public bool _can_drop_data(Vector2 at_position, Variant data) => _operations.can_drop_data(this, at_position, data);
    public override bool _CanDropData(Vector2 at_position, Variant data) => _can_drop_data(at_position, data);
    public void _drop_data(Vector2 at_position, Variant data) => _operations.drop_data(this, at_position, data);
    public override void _DropData(Vector2 at_position, Variant data) => _drop_data(at_position, data);
    public double time_at(double x) => _operations.time_at(this, x);
    public Rect2 clip_rect(int index) => _operations.clip_rect(this, index);
    public void cancel_drag() => _operations.cancel_drag(this);
    public void _gui_input(InputEvent input) => _operations.gui_input(this, input);
    public override void _GuiInput(InputEvent input) => _gui_input(input);
    public void _begin_box_select(Vector2 position, bool add, bool subtract) => _operations.begin_box_select(this, position, add, subtract);
    public Rect2 _selection_box() => _operations.selection_box(this);
    public void _update_box_selection(bool add, bool subtract) => _operations.update_box_selection(this, add, subtract);
    public int _clip_hit_index(Vector2 position) => _operations.clip_hit_index(this, position);
    public Rect2 _expanded_hit_rect(Rect2 rect) => _operations.expanded_hit_rect(rect);
    public int layer_at(double y) => _operations.layer_at(this, y);
    public override void _Input(InputEvent input) => _operations.input(this, input);
    public void update_drag(double pointer_x, bool bypass_snap) => _operations.update_drag(this, pointer_x, bypass_snap);
    public void update_drag(double pointer_x) => update_drag(pointer_x, false);
    public Vector2 _trim_delta_bounds(bool left_edge) => _operations.trim_delta_bounds(this, left_edge);
    public override void _Process(double delta) => _operations.process(this, delta);
    public void advance_auto_scroll(double delta) => _operations.advance_auto_scroll(this, delta);
    public void finish_drag() => _operations.finish_drag(this);
    public void _draw_video_frames(int index, Rect2 rect, Rect2 visible_rect) => _operations.draw_video_frames(this, index, rect, visible_rect);
    public void _draw_waveform(int index, Rect2 rect, Rect2 visible_rect) => _operations.draw_waveform(this, index, rect, visible_rect);
    public void _draw_media_preview(Settings state, bool recording) => _operations.draw_media_preview(this, state, recording);
    public void _draw_media_preview(Settings state) => _draw_media_preview(state, false);
    public override void _Draw() => _operations.draw(this);

    internal const double HeaderHeight = 34.0;
    internal const double RowHeight = 48.0;
    internal const double LabelWidth = 140.0;

    public static double header_height() => HeaderHeight;
    public static double label_width() => LabelWidth;

    public override void _Notification(int what)
    {
        if (what == NotificationDragEnd || what == NotificationApplicationFocusOut)
            _operations.notify_canvas(this, what);
    }
}
