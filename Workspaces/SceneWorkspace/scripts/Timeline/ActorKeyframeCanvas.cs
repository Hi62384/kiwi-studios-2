using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorKeyframeCanvas : Control
{
    private readonly KeyframeCanvasOperations _operations = new();

    [Signal] public delegate void selection_changedEventHandler();
    [Signal] public delegate void move_requestedEventHandler(Godot.Collections.Array<string> ids, double timeline_delta);
    [Signal] public delegate void move_preview_requestedEventHandler(Godot.Collections.Array<string> ids, double timeline_delta);
    [Signal] public delegate void delete_requestedEventHandler(Godot.Collections.Array<string> ids);
    [Signal] public delegate void interaction_changedEventHandler(string text);
    public ActorTimeline? model { get; set; }
    public ActorTimelineCanvas? timeline { get; set; }
    public ActorData? actor { get; set; }
    public Godot.Collections.Array<string> selected_keys { get; set; } = new();
    public bool _dragging { get; set; } = false;
    public double _drag_origin { get; set; } = 0;
    public double _delta { get; set; } = 0.0;
    public Settings _original_times { get; set; } = new();
    public bool overlay_mode { get; set; } = false;
    public string[] overlay_path { get; set; } = System.Array.Empty<string>();
    public bool _scrubbing { get; set; } = false;
    public double _scrub_origin { get; set; } = 0.0;
    public bool show_ruler { get; set; } = true;
    public bool ruler_only { get; set; } = false;
    public bool box_selecting { get; set; } = false;
    public Vector2 _box_start { get; set; } = new();
    public Vector2 _box_end { get; set; } = new();
    public Godot.Collections.Array<string> _box_base { get; set; } = new();

    public double track_height() => _operations.track_height(this);
    public double header_height() => _operations.header_height(this);
    public Rect2 _selection_box() => _operations.selection_box(this);
    public void _update_box(bool add, bool subtract) => _operations.update_box(this, add, subtract);
    public Rect2 overlay_rect() => _operations.overlay_rect(this);
    public override void _Ready() => _operations.ready(this);
    public void cancel_drag() => _operations.cancel_drag(this);
    public Vector2 key_position(ActorKeyframe key, int row) => _operations.key_position(this, key, row);
    public string _get_tooltip(Vector2 at_position) => _operations.tooltip(this, at_position);
    public override string _GetTooltip(Vector2 at_position) => _get_tooltip(at_position);
    public override void _Draw() => _operations.draw(this);
    public void _draw_ruler(Font font) => _operations.draw_ruler(this, font);
    public StyleBoxFlat _clip_style() => _operations.clip_style();
    public void _gui_input(InputEvent input) => _operations.gui_input(this, input);
    public override void _GuiInput(InputEvent input) => _gui_input(input);
    public override void _Input(InputEvent input) => _operations.input(this, input);

    public Godot.Collections.Array<ActorAnimationTrack> displayed_tracks()
    {
        var tracks = new Godot.Collections.Array<ActorAnimationTrack>();
        if (actor != null)
            foreach (var value in _operations.displayed_tracks(this))
                tracks.Add(value.As<ActorAnimationTrack>());
        return tracks;
    }
}
