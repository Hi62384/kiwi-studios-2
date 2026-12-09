using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioPatternCanvas : Control
{
    private readonly AudioPatternCanvasOperations _operations = new();
    [Signal] public delegate void notes_changedEventHandler();
    [Signal] public delegate void auditionEventHandler(int pitch);
    public const double KEYS = 70.0;
    public const double TOP = 24.0;
    public static readonly int[] DRUMS = {36,38,42,46,45,49,51,39};
    public static readonly string[] DRUM_NAMES = {"Kick","Snare","Closed hat","Open hat","Tom","Crash","Ride","Clap"};
    public KiwiAudioEditSession? session { get; set; }
    public string mode { get; set; } = "piano";
    public double pixels_per_beat { get; set; } = 90;
    public double row_height { get; set; } = 16;
    public int start_pitch { get; set; } = 84;
    public double scroll_beat { get; set; } = 0;
    public double snap_beat { get; set; } = 0.25;
    public double pattern_beats { get; set; } = 4;
    public Godot.Collections.Array<string> selected { get; set; } = new();
    public GArray _clipboard { get; set; } = new();
    public string _drag { get; set; } = "";
    public KiwiAudioEditGesture _gesture { get; set; } = new();
    public string _drag_clip { get; set; } = "";
    public bool _drag_changed { get; set; } = false;
    public Vector2 _origin { get; set; } = Vector2.Zero;
    public Settings _original { get; set; } = new();
    public Font? _font { get; set; }

    public override void _Ready()
    {
        _operations.ready(this);
    }

    public GArray notes()
    {
        return _operations.notes(this);
    }

    public int _pitch(double y)
    {
        return _operations.pitch(this,y);
    }

    public Rect2 _note_rect(Settings note)
    {
        return _operations.note_rect(this,note);
    }

    public Settings _hit(Vector2 point)
    {
        return _operations.hit(this,point);
    }

    public override void _Draw()
    {
        _operations.draw(this);
    }

    public bool editable()
    {
        return _operations.editable(this);
    }

    public void _mark_changed()
    {
        _operations.mark_changed(this);
    }

    public void _changed()
    {
        EmitSignal(SignalName.notes_changed); QueueRedraw();
    }

    public void finish_edit(bool keep)
    {
        _operations.finish_edit(this,keep);
    }
    public void finish_edit() => finish_edit(true);

    public override void _Notification(int what)
    {
        _operations.canvas_notification(this,what);
    }

    public override void _GuiInput(InputEvent input)
    {
        _operations.gui_input(this,input);
    }

    public void delete_selected()
    {
        _operations.delete_selected(this);
    }

    public void copy()
    {
        _operations.copy(this);
    }

    public void paste(double at)
    {
        _operations.paste(this,at);
    }
    public void paste() => paste(0);

    public void quantize()
    {
        _operations.quantize(this);
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        _operations.key_input(this,input);
    }
}
