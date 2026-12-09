using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioWaveformCanvas : Control
{
    private readonly AudioWaveformCanvasOperations _operations = new();
    [Signal] public delegate void selection_changedEventHandler(int first_sample, int last_sample);
    [Signal] public delegate void seek_requestedEventHandler(double seconds);
    [Signal] public delegate void detail_requestedEventHandler(double start, double duration);
    public AudioStream? stream { get; set; }
    public KiwiAudioSourceCache? cache { get; set; }
    public int rate { get; set; } = 44100;
    public double view_start { get; set; } = 0;
    public double view_duration { get; set; } = 5;
    public Vector2I selection { get; set; } = Vector2I.Zero;
    public int channel { get; set; } = -1;
    public bool zero_crossing { get; set; } = true;
    public Texture2D? spectrogram { get; set; }
    public double spectrogram_start { get; set; } = 0;
    public double spectrogram_duration { get; set; } = 0;
    public bool show_spectrogram { get; set; } = false;
    public Vector2[] detail { get; set; } = System.Array.Empty<Vector2>();
    public double detail_start { get; set; } = 0;
    public bool _drag { get; set; } = false;
    public int _anchor { get; set; } = 0;
    public string _last_detail { get; set; } = "";

    public override void _Ready()
    {
        _operations.ready(this);
    }

    public void open(AudioStream value, double start, double duration)
    {
        _operations.open(this,value,start,duration);
    }
    public void open(AudioStream value) => open(value, 0, -1);
    public void open(AudioStream value, double start) => open(value, start, -1);

    public int _sample_at(double x)
    {
        return _operations.sample_at(this,x);
    }

    public override void _Draw()
    {
        _operations.draw(this);
    }

    public override void _Process(double _delta)
    {
        _operations.process(this);
    }

    public override void _GuiInput(InputEvent input)
    {
        _operations.gui_input(this,input);
    }
}
