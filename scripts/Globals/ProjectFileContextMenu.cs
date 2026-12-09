using Godot;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ProjectFileContextMenu : Node
{
    private readonly ProjectFileContextOperations _operations = new();

    public ProjectFileActions? file_system_callable_actions { get; set; }
    public ProjectFileBrowser? file_system { get; set; }
    public ColorRect? screen_cover { get; set; }
    public DialogParamChooser? rename_file_panel { get; set; }
    public DialogParamChooser? create_folder_panel { get; set; }
    public Panel? delete_file_panel { get; set; }
    public Button? delete_file_panel_close_button { get; set; }
    public Button? delete_file_panel_delete_button { get; set; }
    public Button? delete_file_panel_to_recycle_bin_button { get; set; }
    public LineEdit? rename_file_panel_line_edit { get; set; }
    public ExpandableButtonControl? _clicked_expandable_button { get; set; }
    public FileActionDialogueControl? _current_dialouge { get; set; }

    public override void _Ready()
    {
        file_system_callable_actions = GetNode<ProjectFileActions>("../FileSystemCallableActions");
        file_system = GetNode<ProjectFileBrowser>("..");
        screen_cover = GetNode<ColorRect>("ScreenCover");
        rename_file_panel = GetNode<DialogParamChooser>("RenameFilePanel");
        create_folder_panel = GetNode<DialogParamChooser>("CreateFolderPanel");
        delete_file_panel = GetNode<Panel>("DeleteFilePanel");
        delete_file_panel_close_button = GetNode<Button>("DeleteFilePanel/VBoxContainer/HBoxContainer/Button");
        delete_file_panel_delete_button = GetNode<Button>("DeleteFilePanel/VBoxContainer/DeleteFileButton");
        delete_file_panel_to_recycle_bin_button = GetNode<Button>("DeleteFilePanel/VBoxContainer/ToRecycleBinButton");
        rename_file_panel_line_edit = GetNode<LineEdit>("RenameFilePanel/VBoxContainer/LineEdit");
        _operations.ready(this);
    }

    public void display_operations(ExpandableButtonControl expandable_button) => _operations.display_operations(this, expandable_button);
    public Godot.Collections.Array<string> _arr_of_top_selected_file_paths() => _operations.selected_paths(this);
    public void set_panel_visible(Control panel, bool visible) => _operations.set_panel_visible(this, panel, visible);
    public string _get_clicked_expandable_button_path() => _operations.clicked_path(this);
    public void copy_file_path() => _operations.copy_file_path(this);
    public void copy_absolute_file_path() => _operations.copy_absolute_file_path(this);
    public void _show_in_file_manager() => _operations.show_in_file_manager(this);
    public void _open_in_external_program() => _operations.open_in_external_program(this);
    public void duplicate_files() => _operations.duplicate_files(this);
    public void show_delete_options() => _operations.show_delete_options(this);
    public void delete_files() => _operations.delete_files(this);
    public void recycle_files() => _operations.recycle_files(this);
    public void _for_top_files(Variant fun) => _operations.for_top_files(this, fun);
    public void _close_delete_panel() => _operations.close_delete_panel(this);

    public void _invoke_file_callback(Variant callback, Variant button, string path)
    {
        using var args = new GArray { button, path };
        EngineVariantDispatch.InvokeCallable(callback, args);
    }

    public async void rename_file()
    {
        string path = _operations.begin_rename(this);
        if (path.Length == 0) return;
        var signal = rename_file_panel!.select_params();
        var selected = await ToSignal(signal.Owner, signal.Name);
        if (ProjectFileThumbnailRequest.Current(this) && selected.Length > 0)
            _operations.finish_rename(this, path, selected[0].AsGodotDictionary());
    }

    public async void create_folder()
    {
        string path = _operations.begin_create_folder(this);
        if (path.Length == 0) return;
        var signal = create_folder_panel!.select_params();
        var selected = await ToSignal(signal.Owner, signal.Name);
        if (ProjectFileThumbnailRequest.Current(this) && selected.Length > 0)
            _operations.finish_create_folder(this, path, selected[0].AsGodotDictionary());
    }
}
