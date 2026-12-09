using Godot;

[GlobalClass]
public partial class ActorValueCurve : Control
{
    [Signal] public delegate void edit_startedEventHandler();
    [Signal] public delegate void preview_changedEventHandler(Curve curve);
    [Signal] public delegate void edit_committedEventHandler();
    [Signal] public delegate void edit_cancelledEventHandler();

    public Curve? curve { get; set; }
    public bool editable { get; set; }
    public bool stepped { get; set; }
    public int _drag_point { get; set; } = -1;
    public Curve? _before { get; set; }
    public int selected_point { get; set; }
    public int _drag_handle { get; set; }

    private readonly ValueCurveOperations _operations = new();

    public static Curve preset(string name)
    {
        using var curves = new ValueCurveOperations();
        return curves.preset(name);
    }

    public static Curve for_key(ActorKeyframe key)
    {
        using var curves = new ValueCurveOperations();
        return curves.for_key(key);
    }

    public static double template_value(string name, double adjustment, double x)
    {
        using var curves = new ValueCurveOperations();
        return curves.template_value(name, adjustment, x);
    }

    public static Curve template(string name, double adjustment)
    {
        using var curves = new ValueCurveOperations();
        return curves.template(name, adjustment);
    }

    public Rect2 graph_rect() => _operations.graph_rect(this);
    public void reset_tangents() => _operations.reset_tangents(this);
    public Vector2 graph_point(Vector2 point) => _operations.graph_point(this, point);
    public Vector2 tangent_position(int index, int side) => _operations.tangent_position(this, index, side);
    public override void _Draw() => _operations.draw(this);
    public StyleBoxFlat _style() => _operations.style();
    public override void _GuiInput(InputEvent input) => _operations.gui_input(this, input);
    public void _gui_input(InputEvent input) => _GuiInput(input);
    public Vector2 _normalized(Vector2 position) => _operations.normalized(this, position);
    public void cancel_edit() => _operations.cancel_edit(this);
    public override void _Input(InputEvent input) => _operations.input(this, input);
}
