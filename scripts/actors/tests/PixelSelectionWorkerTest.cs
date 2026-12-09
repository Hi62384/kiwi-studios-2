using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

public partial class PixelSelectionWorkerTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        var engine = new KiwiPixelSelectionEngine();
        AddChild(engine);
        using var image = Image.CreateEmpty(1920, 1080, false, Image.Format.Rgba8);
        image.Fill(Colors.White);
        image.FillRect(new Rect2I(400, 220, 1000, 640), Colors.Black);
        image.FillRect(new Rect2I(410, 230, 980, 620), Colors.Blue);
        image.FillRect(new Rect2I(700, 230, 100, 620), Colors.Red);
        var proposals = new List<(Image? Mask, long Request)>();
        engine.proposed += (mask, kind, id) => proposals.Add((mask, id));

        async Task<int> WaitForProposal(ulong milliseconds)
        {
            ulong deadline = Time.GetTicksMsec() + milliseconds;
            int frames = 0;
            while (proposals.Count == 0 && Time.GetTicksMsec() < deadline)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                frames++;
            }
            return frames;
        }

        try
        {
            engine.prepare(image, new Rect2I(Vector2I.Zero, image.GetSize()));
            var point = new Vector2(500, 400);
            engine.request("object", point, .1);
            long latest = engine.request("object", point, .5);
            int frames = await WaitForProposal(20000);
            Check(proposals.Count > 0, "1080p object selection completes asynchronously");
            if (proposals.Count > 0)
            {
                var proposal = proposals[0];
                Check(proposal.Request == latest && proposals.Count == 1, "Only the newest queued request is published");
                Check(proposal.Mask != null && proposal.Mask.GetPixel(750, 400).A > .5f,
                    "Large-image selection includes the multicolored foreground");
            }
            Check(frames > 5, "The main thread advances while analysis runs");
            var edges = engine.edges;
            var regions = engine.objects;
            proposals.Clear();
            ulong started = Time.GetTicksMsec();
            long adjusted = engine.request("object", point, .4);
            await WaitForProposal(10000);
            Check(proposals.Count == 1 && proposals[0].Request == adjusted && engine.edges == edges && engine.objects == regions,
                "Threshold changes publish a new proposal using the same caches");
            GD.Print($"Cached 1080p proposal took {Time.GetTicksMsec() - started} ms");
            proposals.Clear();
            engine.request("object", point, .5);
            engine.invalidate();
            for (int frame = 0; frame < 10; frame++)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Check(proposals.Count == 0, "Source changes prevent stale proposals from publishing");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            engine.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        GD.Print($"PIXEL_SELECTION_WORKER checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
