using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioConductorControls : VBoxContainer
{
    [Signal] public delegate void appliedEventHandler();
    [Signal] public delegate void seek_requestedEventHandler(double seconds);
    public KiwiAudioEditSession? session { get; set; }
    public KiwiAudioDocument? _owner { get; set; }
    public Variant _is_current { get; set; }
    public long _revision { get; set; } = -1;
    public double _tempo { get; set; } = 120;
    public Vector2I _signature { get; set; } = new(4, 4);
    public GArray _tempos { get; set; } = new();
    public GArray _meters { get; set; } = new();
    public ItemList _tempos_list { get; set; } = new();
    public ItemList _meters_list { get; set; } = new();
    public SpinBox? _tempo_beat { get; set; }
    public SpinBox? _tempo_value { get; set; }
    public SpinBox? _meter_beat { get; set; }
    public SpinBox? _meter_numerator { get; set; }
    public OptionButton? _meter_denominator { get; set; }
    public Label _status { get; set; } = new();
    private readonly AudioConductorControlOperations _operations = new();

    public void setup(KiwiAudioEditSession value) => setup(value, 0, default);
    public void setup(KiwiAudioEditSession value, double at) => setup(value, at, default);
    public void setup(KiwiAudioEditSession value, double at, Variant is_current)
    {
        _is_current = is_current;
        _operations.setup(this, value, at);
    }

    public bool _owner_current()
    {
        if (!EngineVariantDispatch.CallableValid(_is_current)) return true;
        using var args = new GArray();
        return EngineVariantDispatch.InvokeCallable(_is_current, args).AsBool();
    }

    public void _put_tempo() => _operations.put_tempo(this);
    public void _put_meter() => _operations.put_meter(this);
    public void _move_tempo() => _operations.move_tempo(this);
    public void _move_meter() => _operations.move_meter(this);
    public void _move(GArray points, ItemList list, Settings point) => _operations.move(this, points, list, point);
    public void _put(GArray points, Settings point) => _operations.put(this, points, point);
    public void _remove_tempo() => _operations.remove_tempo(this);
    public void _remove_meter() => _operations.remove_meter(this);
    public void _refresh_lists() => _operations.refresh_lists(this);
    public void _seek(double beat) => _operations.seek(this, beat);
    public void _apply() => _operations.apply(this);
    public void _label(Node parent, string text) => _operations.label(parent, text);
    public void _button(Node parent, string text, Variant callback)
    {
        var button = new Button { Text = text };
        parent.AddChild(button);
        button.Pressed += () =>
        {
            using var args = new GArray();
            EngineVariantDispatch.InvokeCallable(callback, args);
        };
    }

    public SpinBox _spin(Node parent, string text, double value, double low, double high, double step)
        => _operations.spin(parent, text, value, low, high, step);
    public OptionButton _denominator(Node parent, int selected) => _operations.denominator(parent, selected);

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete) return;
        _is_current = default;
        foreach (var control in new Control[] {_tempos_list, _meters_list, _status})
            if (GodotObject.IsInstanceValid(control) && control.GetParent() == null) control.Free();
    }
}
