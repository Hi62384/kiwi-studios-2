using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioComposerControls : VBoxContainer
{
    public static readonly string[] ROLES = {"melody", "chords", "bass", "drums", "pad"};
    public Settings role_controls { get; set; } = new();
    public VBoxContainer? section_rows { get; set; }
    public CheckBox? layout_toggle { get; set; }
    public LineEdit? structure_input { get; set; }
    public Settings _settings { get; set; } = new();
    public GArray _layout { get; set; } = new();
    private readonly AudioComposerControlOperations _operations = new();

    public void setup(Settings settings) => setup(settings, new GArray());
    public void setup(Settings settings, GArray sections) => _operations.setup(this, settings, sections);
    public void add_section() => _operations.add_section(this);
    public void _rebuild_rows() => _operations.rebuild_rows(this);

    public void _section_spin(Node parent, string label, double value, double low, double high, Variant callback)
    {
        parent.AddChild(new Label { Text = label });
        var spin = new SpinBox { MinValue = low, MaxValue = high, Step = .25, Value = value };
        parent.AddChild(spin);
        spin.ValueChanged += number =>
        {
            using var args = new GArray { number };
            EngineVariantDispatch.InvokeCallable(callback, args);
        };
    }

    public Settings settings_copy() => _operations.settings_copy(this);
    public static Settings snapshot_arrangement(KiwiAudioDocument document)
    {
        using var operations = new AudioComposerControlOperations();
        return operations.snapshot_arrangement(document);
    }

    public static Settings render_arrangement(Settings config, Settings previous, string role = "",
        string section_id = "", RefCounted? job = null, int rate = 44100)
    {
        using var operations = new AudioComposerControlOperations();
        return operations.render_arrangement(config, previous, role, section_id, job, rate);
    }

    public static string apply_rendered(KiwiAudioEditSession session, Settings data)
    {
        using var operations = new AudioComposerControlOperations();
        return operations.apply_rendered(session, data);
    }
}
