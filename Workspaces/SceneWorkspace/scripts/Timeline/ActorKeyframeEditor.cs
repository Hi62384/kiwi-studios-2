using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorKeyframeEditor : Control
{
    private readonly KeyframeEditorOperations _operations = new();

    [Signal] public delegate void close_requestedEventHandler();
    public ActorTimeline? model { get; set; }
    public ActorTimelineCanvas? timeline { get; set; }
    public RefCounted? hints { get; set; }
    public ActorKeyframeCanvas? lanes { get; set; }
    public HBoxContainer? details { get; set; }
    public Label? heading { get; set; }
    public ActorKeyframeCanvas? ruler { get; set; }
    public ScrollContainer? track_scroll { get; set; }
    public ScrollContainer? detail_scroll { get; set; }
    public PanelContainer? header_panel { get; set; }
    public ActorData? _actor { get; set; }
    public bool _editing { get; set; } = false;
    public Godot.Collections.Array<ActorAnimationTrack> _before { get; set; } = new();
    public string _details_signature { get; set; } = "";
    public GArray _detail_updaters { get; set; } = new();
    public PopupPanel? curve_popup { get; set; }

    public override void _Ready() => _operations.ready(this);
    public void _layout_editor() => _operations.layout_editor(this);
    public void refresh() => _operations.refresh(this);
    public void cancel_interaction() => _operations.cancel_interaction(this);
    public void _move_keys(Godot.Collections.Array<string> ids, double timeline_delta) => _operations.move_keys(this, (GArray)ids, timeline_delta);
    public Settings _key_move_plan(Godot.Collections.Array<string> ids, double timeline_delta, Godot.Collections.Array<ActorAnimationTrack> source) => _operations.key_move_plan(this, (GArray)ids, timeline_delta, (GArray)source);
    public void _build_details() => _operations.build_details(this);
    public void _add_state_value(ActorAnimationTrack track, ActorKeyframe key) => _operations.add_state_value(this, track, key);
    public void _add_curve_button(ActorKeyframe key) => _operations.add_curve_button(this, key);
    public void _open_curve_menu(string key_id) => _operations.open_curve_menu(this, key_id);
    public void _number(string label, double value, Variant make_changes) => _operations.number(this, label, value, make_changes);
    public void _change_keys(string primary_id, Settings changes, bool preview, int axis) => _operations.change_keys(this, primary_id, changes, preview, axis);
    public void _change_keys(string primary_id, Settings changes) => _change_keys(primary_id, changes, false, -1);
    public void _change_keys(string primary_id, Settings changes, bool preview) => _change_keys(primary_id, changes, preview, -1);
    public void _begin_edit() => _operations.begin_edit(this);
    public void _finish_edit() => _operations.finish_edit(this);
    public void _cancel_edit() => _operations.cancel_edit(this);

    public Settings _invoke_number_changes(Variant callback, double number)
    {
        using var arguments = new GArray { number };
        var changes = EngineVariantDispatch.InvokeCallable(callback, arguments);
        return changes.VariantType == Variant.Type.Dictionary ? changes.AsGodotDictionary() : new Settings();
    }

    public void _run_detail_updaters()
    {
        using var arguments = new GArray();
        foreach (var update in _detail_updaters)
            EngineVariantDispatch.InvokeCallable(update, arguments);
    }
}
