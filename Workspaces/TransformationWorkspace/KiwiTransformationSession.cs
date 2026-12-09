using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiTransformationSession : RefCounted
{
    [Signal] public delegate void changedEventHandler();

    public KiwiTransformationImage2D document { get; set; } = KiwiTransformationImage2D.blank();
    public Godot.Collections.Array<string> selected { get; set; } = new();
    public Settings edit_states { get; set; } = new();
    public Godot.Collections.Array<string> selected_keys { get; set; } = new();
    public double playhead { get; set; }
    public bool dirty { get; set; } = true;
    public long revision { get; set; }
    public Godot.Collections.Array<Settings> undo_stack { get; set; } = new();
    public Godot.Collections.Array<Settings> redo_stack { get; set; } = new();
    public Settings pending { get; set; } = new();
    private static Godot.Collections.Array<KiwiTransformationComponent> sharedClipboard = new();
    private static Godot.Collections.Array sharedClipboardEvents = new();
    private static Godot.Collections.Array<KiwiLiveMaterialTemplate> sharedClipboardMaterials = new();
    private static KiwiTransformationState? sharedStateClipboard;
    private static Godot.Collections.Array<KiwiLiveMaterialTemplate> sharedStateClipboardMaterials = new();

    public Godot.Collections.Array<KiwiTransformationComponent> clipboard
    {
        get => sharedClipboard;
        set => sharedClipboard = value;
    }
    public Godot.Collections.Array clipboard_events
    {
        get => sharedClipboardEvents;
        set => sharedClipboardEvents = value;
    }
    public Godot.Collections.Array<KiwiLiveMaterialTemplate> clipboard_live_materials
    {
        get => sharedClipboardMaterials;
        set => sharedClipboardMaterials = value;
    }
    public KiwiTransformationState? state_clipboard
    {
        get => sharedStateClipboard;
        set => sharedStateClipboard = value;
    }
    public Godot.Collections.Array<KiwiLiveMaterialTemplate> state_clipboard_materials
    {
        get => sharedStateClipboardMaterials;
        set => sharedStateClipboardMaterials = value;
    }
    public string message { get; set; } = "";
    public Image? pixel_mask { get; set; }
    public Settings pixel_reference { get; set; } = new();

    private readonly TransformationSessionOperations _operations = new();

    public void restore_view_state(Settings saved) => _operations.restore_view_state(this, saved);
    public KiwiTransformationComponent? primary() => _operations.primary(this) as KiwiTransformationComponent;
    public KiwiTransformationState? active_state() => active_state(null);
    public KiwiTransformationState? active_state(KiwiTransformationComponent? item) => _operations.active_state(this, item) as KiwiTransformationState;
    public Settings snapshot() => _operations.snapshot(this);
    public void restore(Settings state) => _operations.restore(this, state);
    public void begin() => _operations.begin(this);
    public void begin_selection() => _operations.begin_selection(this);
    public void cancel() => _operations.cancel(this);
    public void commit(string label) => _operations.commit(this, label);
    public long history_bytes() => _operations.history_bytes(this);

    public void action(string label, Variant operation)
    {
        begin();
        using var args = new GArray();
        EngineVariantDispatch.InvokeCallable(operation, args);
        commit(label);
    }

    public void undo() => _operations.undo(this);
    public void redo() => _operations.redo(this);
    public void select(string id) => select(id, false);
    public void select(string id, bool additive) => _operations.select(this, id, additive);
    public KiwiTransformationComponent? add_component() => _operations.add_component(this) as KiwiTransformationComponent;
    public void delete_components() => _operations.delete_components(this);
    public void copy_components() => _operations.copy_components(this);
    public void paste_components() => _operations.paste_components(this);
    public void duplicate_components() => _operations.duplicate_components(this);
    public void copy_state_to_clipboard() => _operations.copy_state_to_clipboard(this);
    public string paste_state_from_clipboard() => _operations.paste_state_from_clipboard(this);
    public void reorder(string id, int target) => _operations.reorder(this, id, target);
    public void reset_state() => _operations.reset_state(this);
    public KiwiTransformationState? add_state() => add_state(false);
    public KiwiTransformationState? add_state(bool blank) => _operations.add_state(this, blank) as KiwiTransformationState;
    public void delete_state() => _operations.delete_state(this);
    public KiwiTransformationKey? key_at(KiwiTransformationComponent item, double at) => _operations.key_at(item, at) as KiwiTransformationKey;
    public void insert_key() => _operations.insert_key(this);
    public void delete_keys() => _operations.delete_keys(this);
    public void duplicate_keys() => _operations.duplicate_keys(this);
    public void set_duration(double value) => _operations.set_duration(this, value);
    public Settings sampled(KiwiTransformationComponent item, double time) => _operations.sampled(item, time);
}
