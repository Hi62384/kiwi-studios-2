using Godot;
using Paths = Godot.Collections.Array<string>;

[GlobalClass]
public partial class LocalProjectFilesystem : Node
{
    [Signal] public delegate void file_tree_recreatedEventHandler();

    internal static LocalProjectFilesystem? Instance { get; set; }
    internal static ProjectFolderEntry? RootFolder { get; set; }
    internal static Paths OrderedPaths { get; set; } = new();

    private readonly LocalProjectFilesystemOperations _operations = new();

    public override async void _Ready()
    {
        _operations.begin_ready(this);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (IsInstanceValid(this) && IsInsideTree() && !IsQueuedForDeletion())
            _operations.finish_ready(this);
    }

    public override void _ExitTree() => _operations.exit_tree(this);
    public void _scan_changes() => _operations.scan_changes();
    public int _scan_folder_for_change(string folder_path, Paths files_remaining, int index) =>
        _operations.scan_folder_for_change(folder_path, files_remaining, index);

    public static LocalProjectFilesystem? node_instance() => IsInstanceValid(Instance) ? Instance : null;
    public static Paths get_ordered_array_of_project_file_paths() => OrderedPaths;
    public static Project? get_current_project() => StaticData.get_loaded_project() as Project;

    public static string get_project_root_directory()
    {
        using var operations = new LocalProjectFilesystemOperations();
        return operations.get_project_root_directory();
    }

    public static string get_project_trash_directory()
    {
        using var operations = new LocalProjectFilesystemOperations();
        return operations.get_project_trash_directory();
    }

    public static string local_to_global_path(Variant local_path)
    {
        using var operations = new LocalProjectFilesystemOperations();
        return operations.local_to_global_path(local_path);
    }

    public static bool file_exists_in_project_directory(string file_absolute_path)
    {
        using var operations = new LocalProjectFilesystemOperations();
        return operations.file_exists_in_project_directory(file_absolute_path);
    }

    public static string global_to_local_path(string global_path)
    {
        using var operations = new LocalProjectFilesystemOperations();
        return operations.global_to_local_path(global_path);
    }

    public static Paths get_sensetive_file_paths()
    {
        using var operations = new LocalProjectFilesystemOperations();
        return operations.get_sensetive_file_paths();
    }

    public static void update_root_folder()
    {
        using var operations = new LocalProjectFilesystemOperations();
        operations.update_root_folder();
    }

    public static ProjectFolderEntry _create_file_tree(string folder_path)
    {
        using var operations = new LocalProjectFilesystemOperations();
        return operations.create_file_tree(folder_path);
    }

    public static void _recursive_add_files_in_folder(ProjectFolderEntry folder)
    {
        using var operations = new LocalProjectFilesystemOperations();
        operations.recursive_add_files_in_folder(folder);
    }
}
