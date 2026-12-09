using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ActorSceneExportButton : Button
{
    private readonly SceneExportButtonOperations _operations = new();

    public ActorTimelineEditor? timeline { get; set; }
    public PanelContainer? panel { get; set; }
    public CanvasLayer? overlay_layer { get; set; }
    public SpinBox? duration_input { get; set; }
    public Button? duration_reset { get; set; }
    public OptionButton? resolution_input { get; set; }
    public OptionButton? fps_input { get; set; }
    public OptionButton? motion_input { get; set; }
    public OptionButton? aa_input { get; set; }
    public Label? destination_label { get; set; }
    public Label? status_label { get; set; }
    public Button? export_button { get; set; }
    public Button? project_button { get; set; }
    public Button? computer_button { get; set; }
    public Button? clipboard_button { get; set; }
    public string destination { get; set; } = "";
    public string destination_kind { get; set; } = "";
    public bool busy { get; set; }
    public int _destination_tab { get; set; } = -1;

    public override void _Ready() => _operations.ready(this);
    public override void _ExitTree() => _operations.close(this);
    public void _open() => _operations.open(this);
    public void _close() => _operations.close(this);

    public void _field(VBoxContainer parent, string label_text, Control control) =>
        _field(parent, label_text, control, "");
    public void _field(VBoxContainer parent, string label_text, Control control, string hint) =>
        _operations.field(parent, label_text, control, hint);

    public async void _choose_project()
    {
        var request = ActorProjectResourceSaveDialog.pick(this, "Export video to project",
            _operations.suggested_name(this), "mp4", false);
        var result = await GodotRequest.Resolve(this, request);
        if (!ProjectFileThumbnailRequest.Current(this) || result.VariantType != Variant.Type.Dictionary)
            return;
        var selection = result.AsGodotDictionary();
        if (selection.TryGetValue("cancelled", out var cancelled) && !cancelled.AsBool() &&
            selection.TryGetValue("path", out var path))
            _set_destination(path.AsString(), "project");
    }

    public void _choose_external() => _operations.choose_external(this);
    public void _choose_clipboard() => _operations.choose_clipboard(this);
    public void _set_destination(string path) => _set_destination(path, "");
    public void _set_destination(string path, string kind) => _operations.set_destination(this, path, kind);
    public void _update_destination_buttons() => _operations.update_destination_buttons(this);
    public void _style_destination_button(Button button, string label, bool selected) =>
        _operations.style_destination_button(button, label, selected);
    public void _sync_duration_ui() => _operations.sync_duration_ui(this);
    public void _export() => _operations.request_export(this);

    public async void _render_to_destination()
    {
        if (timeline == null || busy)
            return;
        var plan = _operations.prepare_render(this);
        var error = await ActorSceneExporter.Render(timeline, plan["destination"].AsString(),
            plan["width"].AsInt32(), plan["height"].AsInt32(), plan["fps"].AsInt32(),
            Variant.From(new Callable(this, nameof(_progress))), plan["options"].AsGodotDictionary());
        if (ProjectFileThumbnailRequest.Current(this))
            _operations.finish_render(this, plan, error.AsString());
        else if(error.AsString()=="" && plan["destination_kind"].AsString()=="clipboard")
        {
            // The render can finish after its panel has closed. Its destination
            // was captured before rendering, so it can still be handed off.
            var clipboard=KiwiSuperClipboardService.active();
            string path=plan["destination"].AsString();
            if(clipboard==null||!clipboard.SaveTemporaryFile(path,plan["title"].AsString()))
                GD.PushWarning("Rendered video was retained but could not be queued for Super Clipboard: "+path);
        }
    }

    public void _progress(int done, int total, string stage) => _operations.progress(this, done, total, stage);
    public Button _button(string label_text, bool accent) => _operations.button(label_text, accent);
    public StyleBoxFlat _style(Color background, Color border, int radius) => _operations.style(background, border, radius);
}
