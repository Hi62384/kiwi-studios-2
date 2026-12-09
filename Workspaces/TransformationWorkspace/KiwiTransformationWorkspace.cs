using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTransformationWorkspace : Control
{
    private readonly TransformationWorkspaceOperations _operations = new();

    [Signal] public delegate void document_changedEventHandler();
    [Signal] public delegate void asset_savedEventHandler(string path, KiwiTransformationSession saved_session);

    public KiwiTransformationSession session { get; set; } = new();
    public string path { get; set; } = "";
    public KiwiTransformationCanvas canvas { get; set; } = new();
    public KiwiImageRenderer edit_renderer { get; set; } = new();
    public KiwiTransformationRenderer animation_renderer { get; set; } = new();
    public KiwiTransformationTimeline timeline { get; set; } = new();
    public KiwiTransformationComponents components { get; set; } = new();
    public VBoxContainer properties { get; set; } = new();
    public HBoxContainer key_fields { get; set; } = new();
    public Label header { get; set; } = new();
    public Label mode_label { get; set; } = new();
    public Label status { get; set; } = new();
    public Button play_button { get; set; } = new();
    public DragNumber? time_control { get; set; }
    public HBoxContainer tool_context { get; set; } = new();
    public Settings tools { get; set; } = new();
    public bool previewing { get; set; } = false;
    public bool playing { get; set; } = false;
    public bool loop { get; set; } = true;
    public bool onion { get; set; } = false;
    public string shape_kind { get; set; } = "rectangle";
    public KiwiImageDocument edit_document { get; set; } = new();
    public bool _render_pending { get; set; } = true;
    public bool _ui_pending { get; set; } = true;
    public bool _syncing { get; set; } = false;
    public bool _gesture { get; set; } = false;
    public KiwiTransformationSession? _gesture_session { get; set; }
    public string _gesture_token { get; set; } = "";
    public Godot.Collections.Array<string> _gesture_components { get; set; } = new();
    public bool _number_drag { get; set; } = false;
    public VBoxContainer _component_panel { get; set; } = new();
    public ScrollContainer _property_panel { get; set; } = new();
    public HSplitContainer? _split { get; set; }
    public HSplitContainer _right_split { get; set; } = new();
    public Settings _before_art { get; set; } = new();
    public LineEdit? _state_name { get; set; }

    public override void _Draw() => _operations.draw(this);
    public override void _Ready() => _operations.ready(this);
    public void _theme() => _operations.theme(this);
    public Button button(Node parent, string text, Variant action, string hint) => _operations.button(this, parent, text, action, hint);
    public Button button(Node parent, string text, Variant action) => button(parent, text, action, "");
    public Label label(Node parent, string text) => _operations.label(parent, text);
    public void clear(Node parent) => _operations.clear(parent);
    public void style_popup(PopupPanel popup) => _operations.style_popup(popup);
    public OptionButton choice(Node parent, GArray options, string current, Variant callback) => _operations.choice(this, parent, options, current, callback);
    public DragNumber number(Node parent, string caption, double value, double minimum, double maximum, double step, Variant setter, bool state_edit, bool undoable) => (DragNumber)_operations.number(this, parent, caption, value, minimum, maximum, step, setter, state_edit, undoable);
    public DragNumber number(Node parent, string caption, double value, double minimum, double maximum, double step, Variant setter) => number(parent, caption, value, minimum, maximum, step, setter, false, true);
    public DragNumber number(Node parent, string caption, double value, double minimum, double maximum, double step, Variant setter, bool state_edit) => number(parent, caption, value, minimum, maximum, step, setter, state_edit, true);
    public void _finish_number_transaction(KiwiTransformationSession owner_session) => _operations.finish_number_transaction(this, owner_session);
    public bool _commit_number(string caption, bool state_edit) => _operations.commit_number(this, caption, state_edit);
    public void _build() => _operations.build(this);
    public void _changed() => _operations.changed(this);
    public override void _Process(double delta) => _operations.process(this, delta);
    public void _sync_edit_document() => _operations.sync_edit_document(this);
    public void _begin_gesture() => _operations.begin_gesture(this);
    public void _capture_art() => _operations.capture_art(this);
    public void _preview_gesture() => _operations.preview_gesture(this);
    public void _finish_gesture() => _operations.finish_gesture(this);
    public void _cancel_gesture() => _operations.cancel_gesture(this);
    public void touch_states() => _operations.touch_states(this);
    public void finish_pending() => _operations.finish_pending(this);
    public void edit_mode() => _operations.edit_mode(this);
    public void seek(double value) => _operations.seek(this, value);
    public void toggle_play() => _operations.toggle_play(this);
    public void _key_selected() => _operations.key_selected(this);
    public Settings selected_key() => _operations.selected_key(this);
    public void edit_key_state() => _operations.edit_key_state(this);
    public void _refresh() => _operations.refresh(this);
    public void _refresh_components() => _operations.refresh_components(this);
    public Texture2D icon(string kind, bool active) => _operations.icon(kind, active);
    public void _tree_selected(TreeItem row, int _column, bool selected) => _operations.tree_selected(this, row, selected);
    public void _rename_component() => _operations.rename_component(this);
    public void _component_button(TreeItem row, int _column, int id, int _mouse) => _operations.component_button(this, row, id);
    public void _refresh_properties() => _operations.refresh_properties(this);
    public void _refresh_tools() => _operations.refresh_tools(this);
    public void _refresh_keys() => _operations.refresh_keys(this);
    public void change_keys(string title, Variant operation) => _operations.change_keys(this, title, operation);
    public void state_menu() => _operations.state_menu(this);
    public void component_menu() => _operations.component_menu(this);
    public void menu(string title, GArray options, Variant callback) => _operations.menu(this, title, options, callback);
    public void duration_dialog() => _operations.duration_dialog(this);
    public void canvas_size_dialog() => _operations.canvas_size_dialog(this);
    public void _shape_created(string kind, Rect2 bounds, Vector2[] _points) => _operations.shape_created(this, kind, bounds);
    public void extract_selection() => _operations.extract_selection(this);
    public void detach_at_playhead() => _operations.detach_at_playhead(this);
    public void events_dialog() => _operations.events_dialog(this);
    public void remove_component_event(string id) => _operations.remove_component_event(this, id);
    public void import_image(string source) => _operations.import_image(this, source);
    public void _add_reveal_point(Vector2 value) => _operations.add_reveal_point(this, value);
    public void morph_options() => _operations.morph_options(this);
    public void curve_dialog() => _operations.curve_dialog(this);
    public void match_dialog() => _operations.match_dialog(this);
    public static Settings resolve(Variant value)
    {
        using var operations = new TransformationWorkspaceOperations();
        return operations.resolve(value);
    }
    public bool open_source(Variant value, Settings state) => _operations.open_source(this, value, state);
    public bool open_source(Variant value) => open_source(value, new Settings());
    public static double view_number(Settings ui, string name, double fallback)
    {
        using var operations = new TransformationWorkspaceOperations();
        return operations.view_number(ui, name, fallback);
    }
    public Settings capture_state() => _operations.capture_state(this);
    public Settings ui_state() => _operations.ui_state(this);
    public void open_example(string title) => _operations.open_example(this, title);
    public override void _UnhandledKeyInput(InputEvent input) => _operations.unhandled_key_input(this, input);
    public void _examples_menu() => _operations.examples_menu(this);

    private static Variant WaitFor(TransformationWorkspaceJob job) =>
        job.finished ? default : Variant.From(new Signal(job, TransformationWorkspaceJob.SignalName.completed));

    public Variant set_tool(string value) => WaitFor(_operations.job(this, "tool", value));
    public Variant merge_at_playhead() => WaitFor(_operations.job(this, "merge", ""));
    public Variant import_dialog() => WaitFor(_operations.job(this, "import", ""));
    public Variant open_dialog() => WaitFor(_operations.job(this, "open", ""));
    public Variant save() => WaitFor(_operations.job(this, "save", path));
    public Variant save_as() => WaitFor(_operations.job(this, "save_as", ""));

    public Variant save_to(string destination)
    {
        var job = _operations.job(this, "save", destination);
        return job.finished ? Variant.From(job.result) : Variant.From(new Signal(job, TransformationWorkspaceJob.SignalName.save_completed));
    }

    public Variant _dispatch_native_callback(GodotObject binding, GArray arguments)
    {
        var callback = binding.GetMeta("native_callback", default);
        return EngineVariantDispatch.CallableValid(callback) ? EngineVariantDispatch.InvokeCallable(callback, arguments) : default;
    }
}
