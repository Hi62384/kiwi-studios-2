using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorProjectResourceSaveDialog : PopupPanel
{
    public string project_root { get; set; } = "";
    public string selected_directory { get; set; } = "";
    public string extension { get; set; } = "";
    public OptionButton? format_picker { get; set; }
    public Tree? folders { get; set; }
    public ItemList? files { get; set; }
    public LineEdit? filename { get; set; }
    public Label? breadcrumb { get; set; }
    public Label? destination { get; set; }
    public Label? status { get; set; }
    public Button? save_button { get; set; }
    public CheckButton? embedded_toggle { get; set; }
    public bool allow_embedded { get; set; } = true;
    public bool _resolved { get; set; } = false;
    public int _file_generation { get; set; } = 0;
    public Settings _thumbnail_cache { get; set; } = new();
    public Variant clipboard_value { get; set; }

    [Signal] public delegate void finishedEventHandler(Settings result);
    private readonly ActorProjectSaveOperations _operations = new();

    public static ActorProjectResourceSaveDialog open(Node owner, string title_text, string suggested_name,
        string file_extension, bool can_embed, string[] formats, Variant snapshot)
    {
        var dialog = new ActorProjectResourceSaveDialog { clipboard_value = snapshot };
        owner.AddChild(dialog);
        dialog._build(title_text, suggested_name, file_extension, can_embed, formats);
        dialog.Connect(SignalName.finished, new Callable(dialog, nameof(CloseAfterResult)),
            (uint)(ConnectFlags.OneShot | ConnectFlags.Deferred));
        dialog.PopupCentered(new Vector2I(900, 620));
        dialog.filename?.GrabFocus();
        dialog.filename?.SelectAll();
        return dialog;
    }

    public static Variant pick(Node owner, string title_text, string suggested_name, string file_extension = "tres",
        bool can_embed = true, string[]? formats = null, Variant snapshot = default)
    {
        var dialog = open(owner, title_text, suggested_name, file_extension, can_embed, formats ?? System.Array.Empty<string>(), snapshot);
        return Variant.From(new Signal(dialog, SignalName.finished));
    }

    private void CloseAfterResult(Settings result) => QueueFree();

    public void _build(string title_text, string suggested_name, string file_extension)
        => _build(title_text, suggested_name, file_extension, true, System.Array.Empty<string>());

    public void _build(string title_text, string suggested_name, string file_extension, bool can_embed)
        => _build(title_text, suggested_name, file_extension, can_embed, System.Array.Empty<string>());

    public void _build(string title_text, string suggested_name, string file_extension, bool can_embed, string[] formats)
        => _operations.build(this, title_text, suggested_name, file_extension, can_embed, formats);

    public async void _load_thumbnail(string path, int index, int generation)
    {
        Texture2D? thumbnail = null;
        try
        {
            if (_thumbnail_cache.TryGetValue(path, out var cached)) thumbnail = cached.As<Texture2D>();
            thumbnail ??= await ProjectFileThumbnailRequest.Load(this, path);
        }
        catch (System.Exception error) { GD.PushWarning("Could not render save-dialog thumbnail: " + error.Message); }
        if (ProjectFileThumbnailRequest.Current(this)) _operations.thumbnail_complete(this, path, index, generation, thumbnail);
    }

    public override void _ExitTree()
    {
        if (_resolved) return;
        _resolved = true;
        EmitSignal(SignalName.finished, new Settings { ["cancelled"] = true, ["embedded"] = false, ["path"] = "" });
    }

    public string _relative_to_project(string path)
    {
        using var operations = new ActorProjectFilePickerOperations();
        return operations.relative_to_project(this, path);
    }

    public Variant _clipboard_snapshot()
    {
        if (clipboard_value.VariantType != Variant.Type.Callable) return clipboard_value;
        using var args = new GArray();
        return EngineVariantDispatch.InvokeCallable(clipboard_value, args);
    }
    public GodotObject? _clipboard_library()
        => KiwiSuperClipboardService.active();

    public void _rebuild_tree() => _operations.rebuild_tree(this);

    public void _add_tree_entries(TreeItem parent, string directory) => _operations.add_tree_entries(this,parent,directory);

    public void _tree_selected() => _operations.tree_selected(this);

    public void _tree_activated() => _operations.tree_activated(this);

    public void _refresh_files() => _operations.refresh_files(this);

    public void _existing_file_selected(int index) => _operations.existing_file_selected(this,index);

    public void _select_existing_path(string path) => _operations.select_existing_path(this,path);

    public string _target_path() => _operations.target_path(this);

    public void _validate() => _operations.validate(this);

    public void _save() => _operations.save(this);

    public void _resolve(Variant result) => _operations.resolve(this,result);

    public StyleBoxFlat _box(Color background, Color border, int radius, int border_width) => _operations.box(background,border,radius,border_width);
}
