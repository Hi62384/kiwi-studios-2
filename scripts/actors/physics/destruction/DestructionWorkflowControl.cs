using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class DestructionWorkflowControl : VBoxContainer
{
    private static readonly DestructionWorkflowOperations Operations = new();

    public ActorInspector? host { get; set; }
    public ActorData? actor { get; set; }
    public bool workflow { get; set; }
    public Label? status { get; set; }

    public void setup(ActorInspector inspector, ActorData data) => setup(inspector, data, false);
    public void setup(ActorInspector inspector, ActorData data, bool actions) => Operations.setup(this, inspector, data, actions);
    public Button button(Node parent, string title, Variant action) => Operations.button(this, parent, title, action);
    public ActorTimelineEditor? editor() => Operations.editor(this) as ActorTimelineEditor;
    public void capture() => Operations.capture(this);
    public void apply_setup() => Operations.apply_setup(this);
    public void capture_baked() => Operations.capture_baked(this);
    public void instantiate_baked() => Operations.instantiate_baked(this);
    public void run(string title) => Operations.run(this, title);
    public void bake_dialog(ActorTimelineEditor view) => Operations.bake_dialog(this, view);
    public void open_fragments() => Operations.open_fragments(this);

    public void _connect_button(Button button, Variant callback) =>
        button.Pressed += () => EngineVariantDispatch.InvokeCallable(callback, new GArray());

    public async void _await_group_bake(ActorTimelineEditor view, double start, double end, int rate, Variant progress, Settings options, Settings job)
    {
        if (view.physics is not KiwiTimelinePhysics physics) return;
        string error;
        try
        {
            error = (await GodotRequest.Resolve(view, physics.bake_group(view, start, end, rate, progress, options))).AsString();
        }
        catch (System.Exception failure)
        {
            error = failure.Message;
        }
        Operations.group_bake_finished(job, error);
    }
}
