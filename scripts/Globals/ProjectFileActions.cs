using Godot;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ProjectFileActions : Node
{
    [Signal] public delegate void file_path_movedEventHandler(string previous_path,string destination_path);
    private readonly ProjectFileActionsOperations _operations = new();

    public ProjectFileBrowser? file_system { get; set; }
    public UndoRedo _undo_redo { get; set; } = new();

    public override void _Ready()
    {
        file_system = GetNode<ProjectFileBrowser>("..");
    }

    public override void _ExitTree() => _operations.exit_tree(this);
    public void _emit_file_path_moved(string previous_path,string destination_path) => EmitSignal(SignalName.file_path_moved,previous_path,destination_path);
    public void undo() => _operations.undo(this);
    public void redo() => _operations.redo(this);
    public void move_files(string dir_to_move_to, Godot.Collections.Array<string> files_to_move) => _operations.move_files(this, dir_to_move_to, files_to_move);
    public void delete_files(Godot.Collections.Array<string> file_paths) => _operations.delete_files(file_paths);
    public void send_files_to_recycle_bin(Godot.Collections.Array<string> file_paths) => _operations.send_files_to_recycle_bin(this, file_paths);
    public void duplicate_files(Godot.Collections.Array<string> file_paths) => _operations.duplicate_files(this, file_paths);
    public void create_folder(string folder_path) => _operations.create_folder(this, folder_path);
    public void rename_file(string file_path_to_change, string new_name) => _operations.rename_file(this, file_path_to_change, new_name);
}
