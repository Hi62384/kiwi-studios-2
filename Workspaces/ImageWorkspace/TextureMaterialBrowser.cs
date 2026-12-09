using Godot;
using System;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class TextureMaterialBrowser : PanelContainer
{
    [Signal] public delegate void material_changedEventHandler(KiwiTextureMaterial value);
    [Signal] public delegate void edit_committedEventHandler();

    internal static readonly Settings Thumbnails = new();
    internal static Resource? SettingsClipboard;

    public Control? studio { get; set; }
    public KiwiTextureMaterial? value { get; set; }
    public GridContainer grid { get; set; } = new();
    public VBoxContainer fields { get; set; } = new();
    public VBoxContainer catalog_panel { get; set; } = new();
    public ScrollContainer settings_scroll { get; set; } = new();
    public Button? browse_tab { get; set; }
    public Button? settings_tab { get; set; }
    public LineEdit search { get; set; } = new();
    public string category { get; set; } = "All";
    public SubViewport? preview_viewport { get; set; }
    public double preview_zoom { get; set; } = 1.0;
    public Vector2 preview_pan { get; set; } = Vector2.Zero;
    public bool preview_drag { get; set; } = false;
    public string[] favorites { get; set; } = Array.Empty<string>();
    public string[] recent { get; set; } = Array.Empty<string>();
    public Settings custom_materials { get; set; } = new();
    public string active_path { get; set; } = "";
    public long _filter_generation { get; set; } = 0;
    public bool _closed { get; set; } = false;
    public bool _thumbnail_busy { get; set; } = false;
    public KiwiTextureMaterial? _original_value { get; set; }
    public bool _comparing { get; set; } = false;
    public bool _advanced_open { get; set; } = false;
    public double _sidebar_width { get; set; } = -1.0;

    private readonly ImageMaterialBrowserOperations _operations = new();

    public static void open(Control workspace)
    {
        using var operations = new ImageMaterialBrowserOperations();
        operations.open(workspace);
    }
    public static PanelContainer open_for_material(Node host, KiwiTextureMaterial material, Variant changed_callback)
    {
        using var operations = new ImageMaterialBrowserOperations();
        return operations.open_for_material(host, material, changed_callback);
    }
    public override void _Ready() => _operations.ready(this);
    public Button _button(Node parent, string caption, Variant callback) => _operations.button(this, parent, caption, callback);
    public void set_material_value(KiwiTextureMaterial next) => _operations.set_material_value(this, next);
    public void refresh_from_layer() => _operations.refresh_from_layer(this);
    public void changed() => _operations.changed(this);
    public void update_preview() => _operations.update_preview(this);
    public void reload_shared_presets() => _operations.reload_shared_presets(this);
    public void rebuild_fields() => _operations.rebuild_fields(this);
    public void _choice(Node parent, string caption, GArray captions, GArray ids, string current, Variant callback) => _operations.choice(this, parent, caption, captions, ids, current, callback);
    public void _number(Node parent, string caption, double current, double minimum, double maximum, double step, Variant callback) => _operations.number(this, parent, caption, current, minimum, maximum, step, callback);
    public void _load_history() => _operations.load_history(this);
    public void _save_history() => _operations.save_history(this);
    public void save_material(bool as_new) => _operations.save_material(this, as_new);
    public void save_material() => save_material(false);
    public void _restore_sidebar() => _operations.restore_sidebar(this);
    public override void _ExitTree() => _operations.exit_tree(this);
    public void preview_input(InputEvent input) => _operations.preview_input(this, input);
    public void _compare(bool enabled) => _operations.compare(this, enabled);
    public void _show_catalog(bool browse) => _operations.show_catalog(this, browse);

    public bool is_closed() => _closed;

    private bool Current => IsInstanceValid(this) && IsInsideTree() && !IsQueuedForDeletion();
    private bool CurrentRequest(long request) => Current && !_closed && request == _filter_generation;

    public async void refresh_grid()
    {
        try
        {
            var state = _operations.prepare_grid(this);
            if (state.Count == 0) return;
            long request = state["request"].AsInt64();
            foreach (var value in state["jobs"].AsGodotArray())
            {
                while (_thumbnail_busy)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    if (!CurrentRequest(request)) return;
                }

                var job = value.AsGodotDictionary();
                _thumbnail_busy = true;
                Image? bitmap;
                try
                {
                    bitmap = await TextureMaterialRenderer.ReadPreview(this, job["sample"].As<Resource>(),
                        new Vector2I(88, 64), Vector2.Zero, Transform2D.Identity, null, new Rect2(0, 0, 1, 1));
                }
                finally { _thumbnail_busy = false; }

                using (bitmap)
                {
                    if (!CurrentRequest(request) || !_operations.complete_thumbnail(this, request, job, bitmap))
                        return;
                }
            }
        }
        catch (Exception error) { GD.PushError(error.ToString()); }
    }

    public Variant load_material() => GodotAsyncResult.StartVariant(PickMaterial(false));
    public Variant import_image() => GodotAsyncResult.StartVariant(PickMaterial(true));

    private async Task<Variant> PickMaterial(bool image)
    {
        string[] extensions = image ? KiwiImageWorkspace.IMAGE_EXTENSIONS : new[] { "tres", "res" };
        var property = new ActorProperty { options = new Settings { ["extensions"] = extensions, ["file_picker"] = true } };
        var picker = ActorProjectFilePicker.open(this, property, image ? "Choose material image" : "Import Natural Material preset", false);
        var result = await ToSignal(picker, ActorProjectFilePicker.SignalName.finished);
        if (!Current || _closed || result.Length == 0) return default;
        string path = result[0].AsString();
        if (path.Length == 0 || path == ActorProjectFilePicker.EMPTY_RESOURCE) return default;

        if (image) _operations.complete_image(this, path);
        else _operations.complete_load(this, path);
        return default;
    }

    public async void close()
    {
        try
        {
            if (!_operations.begin_close(this)) return;
            while (Current && _thumbnail_busy)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (Current) QueueFree();
        }
        catch (Exception error) { GD.PushError(error.ToString()); }
    }

    public void _connect_material(Variant callback)
    {
        using var args = new GArray { "material_changed", callback };
        EngineVariantDispatch.Call(this, "connect", args);
    }

    public void _invoke_action(Variant callback)
    {
        using var args = new GArray();
        EngineVariantDispatch.InvokeCallable(callback, args);
    }

    public void _invoke_value(Variant callback, Variant value)
    {
        using var args = new GArray { value };
        EngineVariantDispatch.InvokeCallable(callback, args);
    }
}
