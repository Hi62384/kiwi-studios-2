using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorSceneTree : Tree
{
    private readonly ActorSceneTreeOperations _operations = new();

    public ActorTimeline? model { get; set; }
    public ActorRegistry? registry { get; set; }
    public bool _rebuilding { get; set; } = false;
    public bool _rebuild_scheduled { get; set; } = false;
    public Settings _items { get; set; } = new();
    public string _selection_anchor { get; set; } = "";
    public string _structure_signature { get; set; } = "";

    public override void _Ready() => _operations.ready(this);
    public void _section_button_clicked(TreeItem item, int _column, int id, int mouse_button) => _operations.section_button_clicked(this, item, _column, id, mouse_button);
    public void _section_edited() => _operations.section_edited(this);
    public void setup(ActorTimeline? timeline, ActorRegistry? types) => _operations.setup(this, timeline, types);
    public override void _ExitTree() => _operations.exit_tree(this);
    public void _request_rebuild() => _operations.request_rebuild(this);
    public void _refresh_from_model() => _operations.refresh_from_model(this);
    public void _rebuild() => _operations.rebuild(this);
    public string _model_structure_signature() => _operations.model_structure_signature(this);
    public void _sync_selection() => _operations.sync_selection(this);
    public void _add_children(TreeItem parent_item, string parent_id, Settings children, Settings collapsed, Settings visited) => _operations.add_children(this, parent_item, parent_id, children, collapsed, visited);
    public override void _Input(InputEvent input) => _operations.input(this, input);
    public override void _GuiInput(InputEvent input) => _operations.gui_input(this, input);
    public void _gui_input(InputEvent input) => _GuiInput(input);
    public void _select_range(string clicked_actor_id) => _operations.select_range(this, clicked_actor_id);
    public Godot.Collections.Array<string> _visible_actor_ids() => _operations.visible_actor_ids(this);
    public override Variant _GetDragData(Vector2 at_position) => _operations.get_drag_data(this, at_position);
    public override bool _CanDropData(Vector2 at_position, Variant data) => _operations.can_drop_data(this, at_position, data);
    public override void _DropData(Vector2 at_position, Variant data) => _operations.drop_data(this, at_position, data);
    public void _apply_theme() => _operations.apply_theme(this);
}
