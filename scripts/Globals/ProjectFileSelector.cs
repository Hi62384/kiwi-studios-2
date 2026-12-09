using Godot;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ProjectFileSelector : Node
{
    private readonly ProjectFileSelectionOperations _operations = new();

    public ProjectFileBrowser? file_system { get; set; }
    public Godot.Collections.Array<ExpandableButtonControl> _selected_expandable_buttons { get; set; } = new();

    public override void _Ready()
    {
        file_system = GetNode<ProjectFileBrowser>("..");
        _operations.ready(this);
    }

    public void clear_selected() => _operations.clear_selected(this);
    public Godot.Collections.Array<ExpandableButtonControl> get_selected_expandable_buttons() => Godot.Variant.From(_operations.get_selected_expandable_buttons(this)).AsGodotArray<ExpandableButtonControl>();
    public Godot.Collections.Array<ExpandableButtonControl> get_expandable_buttons_top_selected_files() => Godot.Variant.From(_operations.top_selected_files(this)).AsGodotArray<ExpandableButtonControl>();
    public Godot.Collections.Array<ExpandableButtonControl> _get_expandable_buttons_between(ExpandableButtonControl expandable_button1, ExpandableButtonControl expandable_button2) => Godot.Variant.From(_operations.between(this, expandable_button1, expandable_button2)).AsGodotArray<ExpandableButtonControl>();
    public ExpandableButtonControl? _get_top_selected_expandable_button() => _operations.extreme(this, true) as ExpandableButtonControl;
    public ExpandableButtonControl? _get_bottom_selected_expandable_button() => _operations.extreme(this, false) as ExpandableButtonControl;
    public ExpandableButtonControl? _get_expandable_button_to_shift_connect_to(ExpandableButtonControl expandable_button) => _operations.shift_anchor(this, expandable_button) as ExpandableButtonControl;
    public void _toggle_select_expandable_buttons(Godot.Collections.Array<ExpandableButtonControl> expandable_buttons) => _operations.toggle(this, (GArray)expandable_buttons);
    public bool expandable_button_is_selected(ExpandableButtonControl expandable_button) => _operations.is_selected(this, expandable_button);
    public void _deselect_all_expandable_buttons() => _operations.deselect_all(this);
    public void _deselect_expandable_buttons(Godot.Collections.Array<ExpandableButtonControl> expandable_buttons) => _operations.deselect(this, (GArray)expandable_buttons);
    public void _select_expandable_buttons(Godot.Collections.Array<ExpandableButtonControl> expandable_buttons) => _operations.select(this, (GArray)expandable_buttons);
    public void handle_input_for_right_clicked_file(ExpandableButtonControl expandable_button) => _operations.right_clicked(this, expandable_button);
    public void handle_input_for_clicked_file(ExpandableButtonControl expandable_button) => _operations.clicked(this, expandable_button);
}
