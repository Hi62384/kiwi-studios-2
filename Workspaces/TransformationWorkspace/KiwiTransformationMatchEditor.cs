using Godot;

[GlobalClass]
public partial class KiwiTransformationMatchEditor : PopupPanel
{
    public Control? workspace { get; set; }
    public RefCounted? source_session { get; set; }
    public string component_id { get; set; } = "";
    public string key_id { get; set; } = "";
    public string next_key_id { get; set; } = "";
    public string source_state_id { get; set; } = "";
    public string next_state_id { get; set; } = "";
    public Control? surface { get; set; }
    public bool overlays { get; set; } = true;
    public bool show_source { get; set; } = true;
    public bool show_destination { get; set; } = true;

    private readonly TransformationMatchOperations _operations = new();

    public Control _create_surface() => new TransformationMatchSurface { host = this };
    public KiwiTransformationKey? key() => _operations.key(this) as KiwiTransformationKey;
    public void open() => _operations.open(this);
}

internal partial class TransformationMatchSurface : Control
{
    public TransformationMatchSurface() { FocusMode = FocusModeEnum.All; }
    public KiwiTransformationMatchEditor? host { get; set; }
    public Variant pending { get; set; }
    public int drag { get; set; } = -1;
    public string drag_token { get; set; } = "";
    public int side { get; set; }
    public Vector2 drag_origin { get; set; }
    public int selected_pair { get; set; } = -1;

    private readonly TransformationMatchOperations _operations = new();

    public Rect2 rect(int index) => _operations.rect(this, index);
    public override void _Draw() => _operations.draw(this);
    public override void _GuiInput(InputEvent input) => _operations.input(this, input);
}
