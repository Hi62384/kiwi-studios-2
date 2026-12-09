using Godot;

internal partial class VfxGraphPane : PanelContainer
{
    internal ParticleCueGraphEditor? Editor { get; set; }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (!IsVisibleInTree() || Editor is not { } editor ||
            @event is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.IsActionPressed("redo")) editor.Redo();
        else if (key.IsActionPressed("undo")) editor.Undo();
        else if (key.Keycode != Key.S || !key.IsCommandOrControlPressed()) return;
        else if (key.ShiftPressed) editor.SaveAs();
        else editor.SaveDocument();
        GetViewport().SetInputAsHandled();
    }
}
