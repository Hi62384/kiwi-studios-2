using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiAudioAutomationRecording : RefCounted
{
    private readonly AudioAutomationRecordingOperations _operations = new();
    [Signal] public delegate void status_changedEventHandler(string message);
    public static readonly string[] MODES = {"Read", "Write", "Touch", "Latch"};
    public const double SAMPLE_SECONDS = 1.0 / 30.0;
    public const double BOUNDARY_SECONDS = 0.0001;
    public const int MAX_PASS_POINTS = 2048;
    public const int MAX_SEGMENTS = 64;
    public const int MAX_CURVE_POINTS = 10000;
    public const double MAX_PASS_SECONDS = 3600.0;
    public const int SMOOTH_STEPS = 16;
    public KiwiAudioEditSession? session { get; set; }
    public KiwiAudioPlayback? playback { get; set; }
    public string mode = "Read";
    public override Variant _Get(StringName property) => property == "mode" ? Variant.From(mode) : default;
    public override bool _Set(StringName property, Variant value)
    {
        if (property != "mode") return false;
        mode = value.AsString();
        return true;
    }
    public Settings target { get; set; } = new() { ["owner_kind"] = "master", ["owner_id"] = "", ["effect_id"] = "", ["parameter"] = "volume_db" };
    public string lane_id { get; set; } = "";
    public double control_value { get; set; } = -3.0;
    public bool touching { get; set; } = false;
    public bool active { get; set; } = false;
    public bool committing { get; set; } = false;
    public string message { get; set; } = "Read: existing curves play. Choose a target and a mode to record.";
    public KiwiAudioDocument? _document { get; set; }
    public long _revision { get; set; } = -1;
    public GArray _original { get; set; } = new();
    public Godot.Collections.Array<Settings> _segments { get; set; } = new();
    public Settings _segment { get; set; } = new();
    public double _last_position { get; set; } = 0.0;
    public double _started_at { get; set; } = 0.0;
    public double _fallback { get; set; } = 0.0;
    public double _tolerance { get; set; } = 0.001;
    public KiwiAudioDocument? _monitor { get; set; }
    public bool _live_monitor { get; set; } = false;
    public bool _latched { get; set; } = false;

    public void bind(KiwiAudioEditSession edit_session, KiwiAudioPlayback transport)
    {
        _operations.bind(this, edit_session, transport);
    }

    public Settings info()
    {
        return _operations.info(this);
    }

    public bool editable()
    {
        return _operations.editable(this);
    }

    public bool matches(Settings candidate)
    {
        return _operations.matches(this, candidate);
    }

    public void choose(Settings candidate, string source_lane)
    {
        _operations.choose(this, candidate, source_lane);
    }
    public void choose(Settings candidate) => choose(candidate, "");

    public void set_mode(string value)
    {
        _operations.set_mode(this, value);
    }

    public double read_value(double seconds)
    {
        return _operations.read_value(this, seconds);
    }

    public double display_value(double seconds)
    {
        return _operations.display_value(this, seconds);
    }

    public void transport_changed(bool playing, double seconds)
    {
        _operations.transport_changed(this, playing, seconds);
    }

    public void touch(double seconds)
    {
        _operations.touch(this, seconds);
    }

    public void change(double value, double seconds)
    {
        _operations.change(this, value, seconds);
    }

    public void release(double seconds)
    {
        _operations.release(this, seconds);
    }

    public void tick(double seconds, bool playing)
    {
        _operations.tick(this, seconds, playing);
    }

    public void document_changed()
    {
        _operations.document_changed(this);
    }

    public bool has_pending()
    {
        return _operations.has_pending(this);
    }

    public bool finish(string reason)
    {
        return _operations.finish(this, reason);
    }
    public bool finish() => finish("Pass finished");

    public void discard(string reason)
    {
        _operations.discard(this, reason);
    }

    public void announce(string value)
    {
        _operations.announce(this, value);
    }

    public bool _begin_pass(double seconds)
    {
        return _operations.begin_pass(this, seconds);
    }

    public void _start_segment(double seconds)
    {
        _operations.start_segment(this, seconds);
    }

    public void _sample(double seconds, bool force)
    {
        _operations.sample(this, seconds, force);
    }

    public int _point_count()
    {
        return _operations.point_count(this);
    }

    public void _end_segment(double seconds)
    {
        _operations.end_segment(this, seconds);
    }

    public void _monitor_value()
    {
        _operations.monitor_value(this);
    }

    public void _restore_monitor()
    {
        _operations.restore_monitor(this);
    }

    public GArray _splice(GArray original, Settings segment)
    {
        return _operations.splice(this, original, segment);
    }

    public Settings _original_point(GArray original, double seconds, string curve)
    {
        return _operations.original_point(this, original, seconds, curve);
    }

    public string _curve_at(GArray points, double seconds)
    {
        return _operations.curve_at(points, seconds);
    }
}
