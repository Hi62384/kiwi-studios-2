using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorProjectFilePicker : PopupPanel
{
    public string project_root { get; set; } = "";
    public string[] allowed_extensions { get; set; } = System.Array.Empty<string>();
    public string[] allowed_raw_extensions { get; set; } = System.Array.Empty<string>();
    public StringName allowed_resource_type { get; set; } = new();
    public string[] accepted_object_types { get; set; } = System.Array.Empty<string>();
    public string[] allowed_native_types { get; set; } = System.Array.Empty<string>();
    public string current_directory { get; set; } = "";
    public string selected_path { get; set; } = "";
    public LineEdit? search { get; set; }
    public Tree? folders { get; set; }
    public ItemList? files { get; set; }
    public Label? breadcrumb { get; set; }
    public Label? file_count { get; set; }
    public Label? selection_name { get; set; }
    public Label? selection_path { get; set; }
    public TextureRect? selection_preview { get; set; }
    public Button? choose_button { get; set; }
    public bool _resolved { get; set; } = false;
    public int _refresh_generation { get; set; } = 0;
    public int _tree_generation { get; set; } = 0;
    public Settings _thumbnail_cache { get; set; } = new();
    public Godot.Collections.Array<Settings> _thumbnail_jobs { get; set; } = new();
    public bool _thumbnail_running { get; set; } = false;
    public Godot.Collections.Array<string> _indexed_paths { get; set; } = new();
    public bool _scan_ready { get; set; } = false;
    public int _scan_entries { get; set; } = 0;
    public Settings _path_match_cache { get; set; } = new();
    public bool clipboard_source { get; set; } = false;
    public string clipboard_folder { get; set; } = "default";
    public string selected_clipboard_id { get; set; } = "";
    public Settings _clipboard_ids { get; set; } = new();
    public Button? source_project { get; set; }
    public Button? source_clipboard { get; set; }

    [Signal] public delegate void finishedEventHandler(string path);
    public const string EMPTY_RESOURCE = "::empty-resource::";
    public static string empty_resource() => EMPTY_RESOURCE;
    private readonly ActorProjectFilePickerOperations _operations = new();
    private ActorProjectFileScan? _scan;
    private int _scanGeneration;

    public static ActorProjectFilePicker open(Node owner, ActorProperty property, string title, bool from_clipboard)
    {
        var picker = new ActorProjectFilePicker();
        owner.AddChild(picker);
        picker._build(property, title);
        if (from_clipboard) picker._set_clipboard_source(true);
        picker.Connect(SignalName.finished, new Callable(picker, nameof(CloseAfterResult)),
            (uint)(ConnectFlags.OneShot | ConnectFlags.Deferred));
        picker.PopupCentered(new Vector2I(980, 650));
        picker.search?.GrabFocus();
        return picker;
    }

    public static Variant pick(Node owner, ActorProperty property, string title = "Choose a project asset", bool from_clipboard = false)
    {
        var picker = open(owner, property, title, from_clipboard);
        return Variant.From(new Signal(picker, SignalName.finished));
    }

    private void CloseAfterResult(string path) => QueueFree();

    public void _rebuild_folders()
    {
        int generation = _operations.prepare_folders(this);
        if (generation < 0) return;
        _scan?.Dispose();
        _scan = _operations.begin_scan(this, project_root, generation);
        _scanGeneration = generation;
        ScanFrame();
    }

    private void ScanFrame()
    {
        if (_scan == null) return;
        if (!_resolved && !clipboard_source && _scanGeneration == _tree_generation && !_scan.step(16)) return;
        using var complete = _scan;
        _scan = null;
        if (!_resolved) _operations.complete_folders(this, complete.result(), _scanGeneration);
    }

    public override void _Process(double delta)
    {
        ScanFrame();
        _operations.process(this);
    }

    public async void _process_thumbnail(Settings job)
    {
        Texture2D? thumbnail = null;
        try
        {
            var path = job["path"].AsString();
            if (_thumbnail_cache.TryGetValue(path, out var cached)) thumbnail = cached.As<Texture2D>();
            thumbnail ??= await ProjectFileThumbnailRequest.Load(this, path);
        }
        catch (System.Exception error) { GD.PushWarning("Could not render asset thumbnail: " + error.Message); }
        if (ProjectFileThumbnailRequest.Current(this)) _operations.thumbnail_complete(this, job, thumbnail);
    }

    public override void _ExitTree()
    {
        _scan?.Dispose();
        _scan = null;
        if (_resolved) return;
        _resolved = true;
        EmitSignal(SignalName.finished, "");
    }

    public void _collect_files(string directory, Godot.Collections.Array<string> result, bool recursive)
        => _collect_files(directory, result, recursive, "");

    public void _collect_files(string directory, Godot.Collections.Array<string> result, bool recursive, string query)
    {
        using var values = Variant.From(result);
        _operations.collect_files(this, directory, values.AsGodotArray(), recursive, query);
    }
    public GodotObject? _clipboard_library()
        => KiwiSuperClipboardService.active();

    public static string root_directory()
    {
        using var operations = new ActorProjectFilePickerOperations();
        return operations.root_directory();
    }

    public static bool is_allowed_path(string root, string path, string[] extensions)
    {
        using var operations = new ActorProjectFilePickerOperations();
        return operations.is_allowed_path(root,path,extensions);
    }

    public void _build(ActorProperty property, string title_text) => _operations.build(this,property,title_text);

    public void _populate_tree(TreeItem parent, Settings scan) => _operations.populate_tree(this,parent,scan);

    public void _tree_item_selected() => _operations.tree_item_selected(this);

    public void _tree_item_activated() => _operations.tree_item_activated(this);

    public void _refresh_files() => _operations.refresh_files(this);

    public void _load_thumbnail(string path, int index, int generation) => _operations.load_thumbnail(this,path,index,generation);

    public void _load_tree_thumbnail(string path, TreeItem item, int generation) => _operations.load_tree_thumbnail(this,path,item,generation);

    public void _file_selected(int index) => _operations.file_selected(this,index);

    public void _select_asset(string path, Texture2D? preview) => _operations.select_asset(this,path,preview);

    public string _relative_to_project(string path) => _operations.relative_to_project(this,path);

    public bool _path_allowed(string path) => _operations.path_allowed(this,path);

    public bool _path_allowed_uncached(string path) => _operations.path_allowed_uncached(this,path);

    public string _godot_resource_path(string path) => _operations.godot_resource_path(path);

    public void _choose() => _operations.choose(this);

    public void _set_clipboard_source(bool enabled) => _operations.set_clipboard_source(this,enabled);

    public void _clipboard_folders(TreeItem parent, string id, Settings visited) => _operations.clipboard_folders(this,parent,id,visited);

    public void _refresh_clipboard_files() => _operations.refresh_clipboard_files(this);

    public bool _clipboard_compatible(Settings entry) => _operations.clipboard_compatible(this,entry);

    public void _choose_default_slot() => _operations.choose_default_slot(this);

    public void _resolve(string path) => _operations.resolve(this,path);

    public StyleBoxFlat _box(Color background, Color border, int radius, int border_width) => _operations.box(background,border,radius,border_width);
}
