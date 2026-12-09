using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioStepControls : VBoxContainer
{
    private readonly AudioStepControlOperations _operations = new();
    [Signal] public delegate void changedEventHandler();
    public static readonly double[] DIVISIONS = {1.0, 0.5, 1.0 / 3.0, 0.25, 1.0 / 6.0, 0.125, 1.0 / 12.0};
    public static readonly string[] DIVISION_LABELS = {"1/4", "1/8", "1/8 triplet", "1/16", "1/16 triplet", "1/32", "1/32 triplet"};
    public KiwiAudioEditSession? session { get; set; }
    public KiwiAudioPatternCanvas? canvas { get; set; }
    public SpinBox? step_count { get; set; }
    public OptionButton? division { get; set; }
    public SpinBox? swing { get; set; }
    public SpinBox? accent_variation { get; set; }
    public SpinBox? seed_input { get; set; }
    public Settings lane_controls { get; set; } = new();
    public bool _syncing { get; set; } = false;

    public static Settings default_settings()
    {
        using var operations = new AudioStepControlOperations();
        return operations.default_settings();
    }

    public void setup(KiwiAudioEditSession value, KiwiAudioPatternCanvas view)
    {
        _operations.setup(this, value, view);
    }

    public SpinBox _spin(Node parent, string label, double low, double high, double step, Callable callback)
    {
        parent.AddChild(new Label { Text = label });
        var spin = new SpinBox { Name = label.Replace(" ", ""), MinValue = low, MaxValue = high, Step = step,
            CustomMinimumSize = new Vector2(70, 0) };
        parent.AddChild(spin);
        spin.ValueChanged += amount =>
        {
            using var values = new GArray { amount };
            EngineVariantDispatch.InvokeCallable(callback, values);
        };
        return spin;
    }

    public void sync_selection()
    {
        _operations.sync_selection(this);
    }

    public void _set_setting(string key, Variant value, bool resize_pattern)
    {
        _operations.set_setting(this, key, value, resize_pattern);
    }
    public void _set_setting(string key, Variant value) => _set_setting(key, value, false);

    public void _set_lane(int pitch, string key, bool value)
    {
        _operations.set_lane(this, pitch, key, value);
    }

    public static GArray render_copy(GArray notes, Settings settings, Settings instrument)
    {
        using var operations = new AudioStepControlOperations();
        return operations.render_copy(notes, settings, instrument);
    }
    public static GArray render_copy(GArray notes, Settings settings) => render_copy(notes, settings, new Settings());
}
