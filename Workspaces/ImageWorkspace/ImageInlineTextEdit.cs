using Godot;
using Settings = Godot.Collections.Dictionary;

[GlobalClass]
public partial class ImageInlineTextEdit : TextEdit
{
    [Signal] public delegate void navigation_requestedEventHandler(InputEventMouseButton input);

    public KiwiImageLayer? layer { get; set; }
    public KiwiImageCanvas? canvas { get; set; }
    public TextParagraph paragraph { get; set; } = new();
    public Settings settings { get; set; } = new();
    public Font? font { get; set; }
    public int font_size { get; set; } = 16;
    public double detail { get; set; } = 1;
    public long _signature { get; set; }
    public double _blink { get; set; }
    public int _drag_anchor { get; set; } = -1;

    private readonly ImageInlineTextOperations _operations = new();

    public override void _Ready() => _operations.ready(this);
    public override void _Process(double delta) => _operations.process(this, delta);
    public override void _GuiInput(InputEvent input) => _operations.gui_input(this, input);
    public override void _Draw() => _operations.draw(this);
    public void sync_layout() => _operations.sync_layout(this);
    public long _absolute(int line, int column) => _operations.absolute(this, line, column);
    public Vector2I _line_column(int offset) => _operations.line_column(this, offset);
    public void _place_caret(int offset) => _place_caret(offset, -1);
    public void _place_caret(int offset, int select_from) => _operations.place_caret(this, offset, select_from);
    public long hit_text(Vector2 at) => _operations.hit_text(this, at);
    public Rect2 caret_rect_for_line(int line, int offset) => _operations.caret_rect_for_line(this, line, offset);
}
