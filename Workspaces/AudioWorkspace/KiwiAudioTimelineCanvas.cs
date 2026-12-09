using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioTimelineCanvas : Control
{
    private readonly AudioTimelineCanvasOperations _operations = new();
    [Signal] public delegate void seek_requestedEventHandler(double seconds, bool scrub);
    [Signal] public delegate void edit_requestedEventHandler(string clip_id);
    [Signal] public delegate void context_requestedEventHandler(Vector2 at);
    [Signal] public delegate void asset_droppedEventHandler(Variant data, double seconds, string track_id);
    [Signal] public delegate void range_changedEventHandler(Vector2 selection);
    [Signal] public delegate void automation_requestedEventHandler(string lane_id, bool retarget);
    public const double LABEL_WIDTH = 174.0;
    public const double RULER = 30.0;
    public static double ruler_height() => RULER;
    public KiwiAudioEditSession? session { get; set; }
    public KiwiAudioSourceCache? cache { get; set; }
    public double playhead { get; set; } = 0;
    public double zoom { get; set; } = 100;
    public double scroll_time { get; set; } = 0;
    public double track_scroll { get; set; } = 0;
    public double track_height { get; set; } = 82;
    public bool snap { get; set; } = true;
    public double snap_beats { get; set; } = 0.25;
    public Vector2 time_selection { get; set; } = Vector2.Zero;
    public string _drag { get; set; } = "";
    public KiwiAudioEditGesture _gesture { get; set; } = new();
    public Vector2 _origin { get; set; } = Vector2.Zero;
    public Settings _clip_originals { get; set; } = new();
    public bool _changed { get; set; } = false;
    public string _lane_id { get; set; } = "";
    public Settings _lane_point { get; set; } = new();
    public KiwiAudioDocument? _lane_before { get; set; }
    public KiwiAudioEditSession? _lane_session { get; set; }
    public long _conductor_revision { get; set; } = -1;
    public KiwiAudioDocument? _conductor_document { get; set; }
    public KiwiAudioConductor? _conductor { get; set; }
    public Font? _font { get; set; }

    public override void _Ready()
    {
        _operations.ready(this);
    }

    public double time_at(double x)
    {
        return _operations.time_at(this,x);
    }

    public double x_at(double time)
    {
        return _operations.x_at(this,time);
    }

    public int track_at(double y)
    {
        return _operations.track_at(this,y);
    }

    public Rect2 clip_rect(ActorClip clip)
    {
        return _operations.clip_rect(this,clip);
    }

    public ActorClip? clip_at(Vector2 point)
    {
        return _operations.clip_at(this,point) as ActorClip;
    }

    public KiwiAudioConductor project_conductor()
    {
        return (KiwiAudioConductor)_operations.project_conductor(this);
    }

    public double snap_time(double time, Godot.Collections.Array<string> excluded)
    {
        using var values = Variant.From(excluded);
        return _operations.snap_time(this,time,values.AsGodotArray());
    }
    public double snap_time(double time) => snap_time(time, new());

    public override void _Draw()
    {
        _operations.draw(this);
    }

    public override string _GetTooltip(Vector2 at_position)
    {
        return _operations.tooltip(this,at_position);
    }

    public StyleBoxFlat _style(Color fill, Color border)
    {
        return _operations.style(fill,border);
    }

    public override void _GuiInput(InputEvent input)
    {
        _operations.gui_input(this,input);
    }

    public void finish_edit(bool keep)
    {
        _operations.finish_edit(this,keep);
    }
    public void finish_edit() => finish_edit(true);

    public override bool _CanDropData(Vector2 _at, Variant data)
    {
        return _operations.can_drop_data(this,_at,data);
    }

    public override void _DropData(Vector2 at, Variant data)
    {
        _operations.drop_data(this,at,data);
    }

    public Vector2 _automation_point_position(Settings info, Settings point, double y)
    {
        return _operations.automation_point_position(this,info,point,y);
    }

    public void _draw_automation_lane(Settings track, double y)
    {
        _operations.draw_automation_lane(this,track,y);
    }

    public int _automation_hit(Settings info, Vector2 position, double y)
    {
        return _operations.automation_hit(this,info,position,y);
    }

    public Settings _automation_value_at(Settings info, Vector2 position, double y)
    {
        return _operations.automation_value_at(this,info,position,y);
    }

    public bool _handle_automation_input(InputEvent input)
    {
        return _operations.handle_automation_input(this,input);
    }

    public void finish_automation_edit(bool keep)
    {
        _operations.finish_automation_edit(this,keep);
    }
    public void finish_automation_edit() => finish_automation_edit(true);

    public override void _Notification(int what)
    {
        _operations.canvas_notification(this,what);
    }

    public void _waveform_ready(string _key)
    {
        QueueRedraw();
    }
}
