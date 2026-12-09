using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiPhysicsInspector : RefCounted
{
    private static readonly PhysicsInspectorOperations Operations = new();

    public Control? inspector { get; set; }
    public ActorData? actor { get; set; }
    public RefCounted? model { get; set; }
    public VBoxContainer? panel { get; set; }
    public Settings settings { get; set; } = new();

    public static void build(Control host, ActorData data, VBoxContainer parent) => Operations.build(host, data, parent);

    public void _change(string key, Variant value, bool rebuild) => Operations.change(this, key, value, rebuild);
    public void _change(string key, Variant value) => _change(key, value, false);

    public void _heading(string text) => Operations.heading(this, text);

    public HBoxContainer _property(string key, string title, VBoxContainer parent, bool keyed) => Operations.property(this, key, title, parent, keyed);
    public HBoxContainer _property(string key, string title, VBoxContainer parent) => _property(key, title, parent, true);

    public void _check(string key, string title, VBoxContainer parent, bool rebuild) => Operations.check(this, key, title, parent, rebuild);
    public void _check(string key, string title, VBoxContainer parent) => _check(key, title, parent, false);

    public void _choice(string key, string title, GArray choices, VBoxContainer parent) => Operations.choice(this, key, title, choices, parent);

    public void _number(string key, string title, VBoxContainer parent, double low, double high, double step, bool keyed) => Operations.number(this, key, title, parent, low, high, step, keyed);
    public void _number(string key, string title, VBoxContainer parent) => _number(key, title, parent, 0.0, 1000.0, .01, true);
    public void _number(string key, string title, VBoxContainer parent, double low) => _number(key, title, parent, low, 1000.0, .01, true);
    public void _number(string key, string title, VBoxContainer parent, double low, double high) => _number(key, title, parent, low, high, .01, true);
    public void _number(string key, string title, VBoxContainer parent, double low, double high, double step) => _number(key, title, parent, low, high, step, true);

    public void _bind_number(DragNumber input, string key, int axis) => Operations.bind_number(this, input, key, axis);
    public void _bind_number(DragNumber input, string key) => _bind_number(input, key, -1);

    public void _vector(string key, string title, VBoxContainer parent) => Operations.vector(this, key, title, parent);

    public void _target(string key, string bone_key, string title, VBoxContainer parent) => Operations.target(this, key, bone_key, title, parent);

    public VBoxContainer _fold(string title) => Operations.fold(this, title);

    public void _build() => Operations.build_layout(this);

    public void _bones() => Operations.bones(this);

    public void _structured_number(DragNumber input, string field, Variant amend) => Operations.structured_number(this, input, field, amend);

    public void _events() => Operations.events(this);

    public Control? _editor() => Operations.editor(this);

    public void _pins() => Operations.pins(this);

    public void _actions() => Operations.actions(this);

    public void _action(string action, Button button, Label status) => Operations.action(this, action, button, status);

    public Variant _amend(Variant callback, double value) =>
        EngineVariantDispatch.InvokeCallable(callback, new GArray { value });

    public async void _await_bake(Control editor, double start, double end, Button button, Label status, ConfirmationDialog popup)
    {
        if (actor == null || editor.Get("physics").AsGodotObject() is not KiwiTimelinePhysics physics) return;
        string error;
        try
        {
            error = (await GodotRequest.Resolve(editor, physics.bake(editor, actor, start, end))).AsString();
        }
        catch (System.Exception failure)
        {
            error = failure.Message;
        }
        Operations.bake_finished(button, status, popup, error);
    }
}
