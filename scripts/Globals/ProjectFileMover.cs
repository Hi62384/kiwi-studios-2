using Godot;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ProjectFileMover : Node
{
    private readonly ProjectFileMoverOperations _operations = new();

    public ProjectFileBrowser? file_system { get; set; }
    public TextureRect? folder_mover_icon { get; set; }
    public ExpandableButtonControl? _hovered_expandable_button { get; set; }
    public bool _moving_selected_files { get; set; } = false;

    public override void _Ready()
    {
        file_system = GetNode<ProjectFileBrowser>("..");
        folder_mover_icon = GetNode<TextureRect>("FolderMoverIcon");
    }

    public void set_hovered_expandable_button(ExpandableButtonControl? button) => _operations.set_hovered(this, button);
    public void start_moving_selected_files() => _operations.start(this);
    public void stop_moving_selected_files() => _operations.stop(this);
    public void _move_selected_files_to_hovered_expandable_button() => _operations.move_to_hovered(this);
    public void _properly_position_folder_mover_icon() => _operations.position_icon(this);
    public override void _Process(double _delta) => _operations.process(this);
}
