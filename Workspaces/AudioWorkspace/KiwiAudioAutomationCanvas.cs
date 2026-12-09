using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioAutomationCanvas : Control
{
    private readonly AudioAutomationCanvasOperations _operations = new();
    public KiwiAudioEditSession? session { get; set; }
    public string owner_kind { get; set; } = "track";
    public string owner_id { get; set; } = "";
    public string effect_id { get; set; } = "";
    public string lane_id { get; set; } = "";
    public KiwiAudioDocument? _drag_before { get; set; }
    public KiwiAudioEditGesture _gesture { get; set; } = new();
    public bool _drag_changed { get; set; } = false;
    public string parameter { get; set; } = "volume_db";
    public double duration { get; set; } = 10.0;
    public double minimum { get; set; } = -60.0;
    public double maximum { get; set; } = 12.0;
    public double grid { get; set; } = 0.125;
    public int selected { get; set; } = -1;
    public bool _drag { get; set; } = false;

    public override void _Ready()
    {
        _operations.ready(this);
    }

    public void _session_changed()
    {
        _operations.session_changed(this);
    }

    public Settings owner_data()
    {
        return _operations.owner_data(this);
    }

    public bool can_edit()
    {
        return _operations.can_edit(this);
    }

    public GArray points()
    {
        return _operations.points(this);
    }

    public Vector2 position_for(Settings point)
    {
        return _operations.position_for(this,point);
    }

    public Settings value_for(Vector2 point)
    {
        return _operations.value_for(this,point);
    }

    public override void _Draw()
    {
        _operations.draw(this);
    }

    public int _hit(Vector2 position)
    {
        return _operations.hit(this,position);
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

    public void set_curve(string curve)
    {
        _operations.set_curve(this,curve);
    }

    public void clear_points()
    {
        _operations.clear_points(this);
    }

    public void modulate(Settings settings)
    {
        _operations.modulate(this,settings);
    }

    public static GArray modulation_points(Settings settings, double seconds, double tempo, double low, double high)
    {
        using var operations = new AudioAutomationCanvasOperations();
        return operations.modulation_points(settings,seconds,tempo,low,high);
    }

    public override void _ExitTree()
    {
        finish_edit();
    }
}
