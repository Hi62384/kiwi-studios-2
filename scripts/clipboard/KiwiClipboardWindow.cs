using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiClipboardWindow : PanelContainer
{
    private readonly ClipboardWindowOperations _operations = new();

    public Node? service { get; set; }
    public KiwiClipboardStore? store { get; set; }
    public LineEdit search { get; set; } = new();
    public Tree tree { get; set; } = new();
    public ItemList files { get; set; } = new();
    public TextureRect preview { get; set; } = new();
    public Label details { get; set; } = new();
    public Label status { get; set; } = new();
    public Button default_button { get; set; } = new();
    public string folder { get; set; } = "default";
    public bool trash { get; set; } = false;
    public bool grid { get; set; } = false;
    public string[] copied { get; set; } = Array.Empty<string>();
    public bool cut { get; set; } = false;
    public bool _dragging { get; set; } = false;
    public bool _resizing { get; set; } = false;
    public Vector2 _origin { get; set; } = Vector2.Zero;
    public Vector2 _before { get; set; } = Vector2.Zero;
    public long _generation { get; set; } = 0;
    public long _listing { get; set; } = 0;
    public Settings _thumbnails { get; set; } = new();
    public Godot.Collections.Array<Settings> _thumbnail_jobs { get; set; } = new();
    public bool _thumbnail_busy { get; set; } = false;

    public void configure(Node host) => _operations.configure(this, host);
    public void _restore_bounds(Settings state) => _operations.restore_bounds(this, state);
    public void _build_theme() => _operations.build_theme(this);
    public string[] _selection() => _operations.selection(this);
    public void _refresh() => _operations.refresh(this);
    public void _folders(TreeItem parent, string id, Settings visited) => _operations.folders(this, parent, id, visited);
    public void _queue_thumbnails() => _operations.queue_thumbnails(this);
    public override void _Process(double _dt) => _operations.process(this);
    public string[] selected() => _operations.selected(this);
    public void _use() => _operations.use(this);
    public void _rename() => _operations.rename(this);
    public void _delete() => _operations.delete(this);
    public void _prompt(string title, string value, Variant confirmed) => _operations.prompt(this, title, value, confirmed);
    public void _move_menu() => _operations.move_menu(this);
    public Variant _file_drag(Vector2 _at) => _operations.file_drag(this);
    public Variant _folder_drag(Vector2 _at) => _operations.folder_drag(this);
    public bool _can_drop(Vector2 _at, Variant data) => _operations.can_drop(data);
    public void _drop(Vector2 _at, Variant data) => _operations.drop(this, data);
    public bool _folder_can_drop(Vector2 at, Variant data) => _operations.folder_can_drop(this, at, data);
    public void _folder_drop(Vector2 at, Variant data) => _operations.folder_drop(this, at, data);
    public void _receive(Settings data, string destination) => _operations.receive(this, data, destination);
    public void _result(bool ok) => _operations.result(this, ok);
    public void _keys(InputEvent input) => _operations.keys(this, input);
    public void _title_input(InputEvent input) => _operations.title_input(this, input);
    public void _resize_input(InputEvent input) => _operations.resize_input(this, input);
    public void _clamp_window() => _operations.clamp_window(this);
    public void _remember() => _operations.remember(this);
    public void _close() => _operations.close(this);

    public Button button(Node parent, string text, Variant action) =>
        button(parent, text, action, "");

    public Button button(Node parent, string text, Variant action, string tip)
    {
        var input = _operations.make_button(parent, text, tip);
        input.Pressed += () =>
        {
            using var arguments = new GArray();
            EngineVariantDispatch.InvokeCallable(action, arguments);
        };
        return input;
    }

    public async void _refresh_files()
    {
        var plan = _operations.begin_listing(this);
        while (ProjectFileThumbnailRequest.Current(this) && _operations.continue_listing(this, plan))
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    public async void _thumbnail(Settings job)
    {
        Texture2D? texture = null;
        try
        {
            string path = _operations.thumbnail_path(this, job);
            if (path.Length > 0)
                texture = await ProjectFileThumbnailRequest.Load(this, path);
        }
        finally
        {
            if (ProjectFileThumbnailRequest.Current(this))
                _operations.finish_thumbnail(this, job, texture);
        }
    }

    public async void _preview()
    {
        var plan = _operations.begin_preview(this);
        if (plan.Count == 0)
            return;
        var texture = await ProjectFileThumbnailRequest.Load(this, plan["path"].AsString());
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_preview(this, plan, texture);
    }

    public void _invoke_window_callback(Variant callback, string text)
    {
        using var arguments = new GArray { text };
        if (EngineVariantDispatch.CallableValid(callback))
            EngineVariantDispatch.InvokeCallable(callback, arguments);
    }
}
