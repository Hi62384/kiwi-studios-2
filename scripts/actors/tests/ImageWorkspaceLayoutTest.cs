using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class ImageWorkspaceLayoutTest : Node
{
    [Export] public bool BrushLayout { get; set; }
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count)
    {
        for (int frame = 0; frame < count; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        var workspace = new KiwiImageWorkspace();
        try
        {
            var root = GetTree().Root;
            root.Size = BrushLayout ? new Vector2I(1500, 800) : new Vector2I(1400, 850);
            AddChild(workspace);
            workspace.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            workspace.open_source(default);
            if (BrushLayout) await Brush(workspace);
            else await Pick(workspace);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            workspace.QueueFree();
            await Frames(1);
            string suite = BrushLayout ? "BRUSH_TOOLBAR_LAYOUT" : "IMAGE_OPEN_DIALOG";
            GD.Print($"{suite} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task Pick(KiwiImageWorkspace workspace)
    {
        await Frames(1);
        workspace._choose_image();
        await Frames(1);
        var picker = workspace.GetChildren().OfType<ActorProjectFilePicker>().FirstOrDefault()
            ?? throw new InvalidOperationException("The Open Image/Document picker was not created.");
        Check(picker.Visible, "Picker is visible during its project scan");
        ulong deadline = Time.GetTicksMsec() + 15000;
        while (!picker._scan_ready && Time.GetTicksMsec() < deadline)
            await Frames(1);
        Check(picker._scan_ready, "Project scan completes");
        GD.Print("Picker entries: ", picker.files!.ItemCount);
        picker._resolve("");
        await Frames(5);
    }

    private async Task Brush(KiwiImageWorkspace workspace)
    {
        workspace.canvas.tool = "brush";
        workspace.canvas.stroke_correct = true;
        workspace.canvas.correction_strength = 1;
        workspace.canvas.correction_scale = 16;
        workspace._refresh_context();
        foreach (int width in new[] { 1500, 900 })
        {
            GetTree().Root.Size = new Vector2I(width, 800);
            await Frames(12);
            var row = workspace.context.FindChild("BrushToolbarRow", owned: false) as HBoxContainer
                ?? throw new InvalidOperationException("No brush toolbar row.");
            Check(row.GetChildren().OfType<PanelContainer>().All(panel => Math.Abs(panel.Position.Y) <= 1),
                $"Brush controls remain on one row at width {width}");
            Check(workspace._context_panel.Size.X <= workspace._main_split.Size.X + 1, $"Toolbar fits within workspace at width {width}");
            if (width != 1500) continue;
            var scroll = workspace.context.FindChild("BrushToolbarScroll", owned: false) as ScrollContainer
                ?? throw new InvalidOperationException("No brush toolbar scroll container.");
            Check(!scroll.GetHScrollBar().Visible, "Wide workspace fits all brush controls");
            if (DisplayServer.GetName() != "headless")
            {
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = GetTree().Root.GetTexture().GetImage();
                image.SavePng("res://.godot/brush_toolbar_single_row.png");
            }
        }
    }
}
