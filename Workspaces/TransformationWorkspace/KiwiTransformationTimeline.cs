using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class KiwiTransformationTimeline : Control
{
    [Signal] public delegate void selection_changedEventHandler();
    [Signal] public delegate void selection_updatedEventHandler();
    [Signal] public delegate void seekEventHandler(double time);
    [Signal] public delegate void gesture_changedEventHandler();
    [Signal] public delegate void gesture_finishedEventHandler();
    [Signal] public delegate void noticeEventHandler(string message);

    private RefCounted? _session;
    public RefCounted? session
    {
        get => _session;
        set
        {
            if (_session == value) return;
            // A key drag belongs to the document in which it began. Roll it
            // back before replacing the session, rather than letting a later
            // mouse release commit or cancel an unrelated document's edit.
            if (OwnsKeyGesture(_session))
                _session!.Call("cancel");
            key_gesture_started = false;
            key_gesture_token = "";
            drag = "";
            original.Clear();
            _session = value;
            QueueRedraw();
        }
    }
    public double pixels_per_second { get; set; } = 150;
    public double offset { get; set; }
    public int vertical { get; set; }
    public string drag { get; set; } = "";
    public Vector2 start { get; set; }
    public Vector2 box_end { get; set; }
    public bool box_additive { get; set; }
    public bool key_gesture_started { get; set; }
    public string key_gesture_token { get; set; } = "";
    internal bool OwnsKeyGesture(RefCounted? candidate)
    {
        if(!key_gesture_started||key_gesture_token.Length==0||!GodotObject.IsInstanceValid(candidate))return false;
        var pending=candidate!.Get("pending").AsGodotDictionary();
        return pending.TryGetValue("timeline_transaction_id",out var token)&&token.AsString()==key_gesture_token;
    }
    public Settings original { get; set; } = new();
    public double label_width { get; set; } = 140;
    public const float ROW = 26;

    private readonly TransformationTimelineOperations _operations = new();

    public override void _Ready() => _operations.ready(this);
    public override void _Draw() => _operations.draw(this);
    public override void _GuiInput(InputEvent input) => _operations.input(this, input);
    public double x(double time) => _operations.x(this, time);
    public double time_at(double value) => _operations.time_at(this, value);
    public double row_y(int index) => _operations.row_y(this, index);
    public Settings hit(Vector2 point) => _operations.hit(this, point);
}
