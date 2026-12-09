using Godot;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ProjectFileBrowser : Panel
{
    private readonly ProjectFileBrowserOperations _operations = new();

    [Signal] public delegate void file_resource_openedEventHandler(string path);
    [Signal] public delegate void shader_file_openedEventHandler(string path);
    [Export] public LabelSettings? text_settings { get; set; }
    [Export] public StyleBox? panel_style { get; set; }
    public VBoxContainer? container { get; set; }
    public ProjectFileSelector? files_selector { get; set; }
    public ProjectFileContextMenu? file_system_extra_ui { get; set; }
    public ProjectFileMover? file_mover { get; set; }
    public LineEdit? file_search_line_edit { get; set; }
    public ProjectFileActions? file_system_callable_actions { get; set; }
    public Button? undo_button { get; set; }
    public Button? redo_button { get; set; }
    public Godot.Collections.Array<string> _expanded_folders { get; set; } = new();
    public Godot.Collections.Array<ExpandableButtonControl> _ordered_expandable_buttons { get; set; } = new();
    public Godot.Collections.Array<string> _filtered_files_to_display { get; set; } = new();
    public long _display_generation { get; set; } = 0;

    public override void _Ready()
    {
        container = GetNode<VBoxContainer>("VBoxContainer/Panel/ScrollContainer/VBoxContainer");
        files_selector = GetNode<ProjectFileSelector>("FilesSelector");
        file_system_extra_ui = GetNode<ProjectFileContextMenu>("FileSystemExtraUI");
        file_mover = GetNode<ProjectFileMover>("FileMover");
        file_search_line_edit = GetNode<LineEdit>("VBoxContainer/HBoxContainer/LineEdit");
        file_system_callable_actions = GetNode<ProjectFileActions>("FileSystemCallableActions");
        undo_button = GetNode<Button>("VBoxContainer/HBoxContainer/undo_button");
        redo_button = GetNode<Button>("VBoxContainer/HBoxContainer/redo_button");
        _operations.ready(this);
    }

    public void _recursive_check_for_files_to_filter(ProjectFileEntry file) => _operations.collect_filtered(this, file);
    public bool _should_display_file(string file_path) => _operations.should_display(this, file_path);
    public bool _should_filter_files() => _operations.should_filter(this);
    public void update_filesystem_display() => _operations.update_display(this);
    public void update_folder_display(ProjectFolderEntry folder, ExpandableButtonControl expandable_button) => _operations.update_folder(this, folder, expandable_button);
    public void _apply_button_thumbnail(Variant button, Texture2D? thumbnail, long generation) => _operations.apply_thumbnail(this, button, thumbnail, generation);
    public void _setup_folder_expandable_button(ProjectFolderEntry folder, ExpandableButtonControl button) => _operations.setup_folder(this, folder, button);
    public void _setup_file_expandable_button(ProjectFileEntry file, ExpandableButtonControl button) => _operations.setup_file(this, file, button);
    public string[] _dragged_file_paths(ExpandableButtonControl button) => _operations.dragged_paths(this, button);
    public Godot.Collections.Array<string> _paths_from_drag(Variant data) => _operations.paths_from_drag(data);
    public bool _can_drop_files_on_folder(Variant data, string folder_path) => _operations.can_drop(this, data, folder_path);
    public void _drop_files_on_folder(Variant data, string folder_path) => _operations.drop(this, data, folder_path);
    public void file_right_clicked(ExpandableButtonControl expandable_button) => _operations.right_clicked(this, expandable_button);
    public void _expandable_button_toggled(string file_path, bool on) => _operations.toggled(this, file_path, on);
    public void _style_expandable_button(ExpandableButtonControl expndblebton, string text, Texture2D icon, bool show_expandable) => _operations.style(this, expndblebton, text, icon, show_expandable);
    public void _style_expandable_button(ExpandableButtonControl expndblebton, string text, Texture2D icon) => _style_expandable_button(expndblebton, text, icon, true);
    public Godot.Collections.Array<string> expandable_button_arr_to_path_arr(Godot.Collections.Array<ExpandableButtonControl> buttons) => _operations.button_paths((GArray)buttons);
    public void _file_button_input(InputEvent input, Control button, string path, bool folder) => _operations.button_input(this, input, button, path, folder);

    public async void _load_button_thumbnail(string path, Variant button, long generation)
    {
        try
        {
            var thumbnail = await ProjectFileThumbnailRequest.Load(this, path);
            if (ProjectFileThumbnailRequest.Current(this))
                _operations.apply_thumbnail(this, button, thumbnail, generation);
        }
        catch (System.Exception error) { GD.PushWarning("Could not load a project thumbnail: " + error.Message); }
    }

    public void _connect_expandable_button_right_click(InputEvent input, Variant callback, ExpandableButtonControl button)
    {
        if (input is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
            EngineVariantDispatch.InvokeCallable(callback, new GArray { button });
    }

    public async void file_pressed(ExpandableButtonControl button)
    {
        if (!ProjectFileThumbnailRequest.Current(this) || !IsInstanceValid(button))
            return;
        bool selected = _operations.begin_press(this, button);
        Variant target = button;
        await ToSignal(GetTree().CreateTimer(.2), SceneTreeTimer.SignalName.Timeout);
        if (ProjectFileThumbnailRequest.Current(this)) _operations.finish_press(this, target, selected);
    }

    public void _search_changed(string text) => update_filesystem_display();
    public void _folder_toggled(bool on, string path) => _operations.toggled(this, path, on);
}
