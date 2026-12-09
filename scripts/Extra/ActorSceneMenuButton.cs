using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class ActorSceneMenuButton : Button
{
    private readonly SceneMenuOperations _operations = new();

    public string current_scene_path { get; set; } = "";
    public PopupPanel? menu { get; set; }
    public Label? path_label { get; set; }
    public Control? timeline { get; set; }
    public ActorSceneTabs? scene_tabs { get; set; }

    public override void _Ready() => _operations.ready(this);
    public override void _UnhandledKeyInput(InputEvent input) => _operations.unhandled_key_input(this, input);
    public void _open_menu() => _operations.open_menu(this);
    public void _add_action(VBoxContainer parent, string title, string shortcut, string subtitle, Variant action) => _operations.add_action(this, parent, title, shortcut, subtitle, action);
    public void _write_scene(string path) => _operations.write_scene(this, path);
    public string _relative_path(string path) => _operations.relative_path(path);
    public StyleBoxFlat _box(Color color, Color border, int radius, int width) => _operations.box(color, border, radius, width);
    public Resource? _capture_scene() => _operations.capture_scene(this);

    public async void _save()
    {
        string path = _operations.active_path(this);
        if (path.Length == 0)
            await SaveAs();
        else
            _write_scene(path);
    }

    public async void _save_as() => await SaveAs();

    private async Task SaveAs()
    {
        if (timeline == null)
            return;
        var dialog = ActorProjectResourceSaveDialog.open(this, "Save editable scene",
            _operations.suggested_name(this), "tres", false, System.Array.Empty<string>(),
            Variant.From(Callable.From(_capture_scene)));
        var args = await ToSignal(dialog, ActorProjectResourceSaveDialog.SignalName.finished);
        if (!ProjectFileThumbnailRequest.Current(this) || args.Length == 0)
            return;
        var selection = args[0].AsGodotDictionary();
        string path = selection.GetValueOrDefault("path", "").AsString();
        if (!selection.GetValueOrDefault("cancelled", true).AsBool() && path.Length > 0)
            _write_scene(path);
    }

    public async void _load() => await SelectScene(false);
    public async void _instantiate_scene() => await SelectScene(true);

    private async Task SelectScene(bool instantiate)
    {
        if (timeline == null)
            return;
        var picker = ActorProjectFilePicker.open(this, (ActorProperty)_operations.picker_property(),
            instantiate ? "Instantiate a scene" : "Load editable scene", false);
        var args = await ToSignal(picker, ActorProjectFilePicker.SignalName.finished);
        if (!ProjectFileThumbnailRequest.Current(this) || args.Length == 0)
            return;
        if (instantiate)
            _operations.instantiate_scene(this, args[0].AsString());
        else
            _operations.load_scene(this, args[0].AsString());
    }

    public void _invoke_scene_action(Variant action)
    {
        using var arguments = new GArray();
        EngineVariantDispatch.InvokeCallable(action, arguments);
    }
}
