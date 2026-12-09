using System;
using System.Threading.Tasks;
using Godot;

public partial class PixelSelectorTest : Node
{
    [Export(PropertyHint.Enum, "Magnet and Objects,Selection Fill,Stroke Controls,Corrected Paint")] public int Suite { get; set; }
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
        try
        {
            if (Suite == 0) TrackingAndSegmentation();
            else if (Suite == 1) await SelectionFill();
            else if (Suite == 2) await StrokeControls();
            else if (Suite == 3) await CorrectedPaint();
            else throw new InvalidOperationException("Unknown pixel selection fixture.");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"PIXEL_SELECTOR suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static Image Bitmap(int width, int height, Color clear)
    {
        var image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        image.Fill(clear);
        return image;
    }

    private static KiwiPixelEdgeField EdgeField(Image image)
    {
        var field = new KiwiPixelEdgeField();
        field.build(image, new Rect2I(Vector2I.Zero, image.GetSize()));
        return field;
    }

    private static KiwiPixelObjectSegmenter Segmenter(Image image)
    {
        var segmenter = new KiwiPixelObjectSegmenter();
        segmenter.build(image, new Rect2I(Vector2I.Zero, image.GetSize()));
        return segmenter;
    }

    private void TrackingAndSegmentation()
    {
        using var image = Bitmap(128, 96, Colors.White);
        image.FillRect(new Rect2I(20, 20, 60, 56), Colors.Black);
        image.FillRect(new Rect2I(24, 24, 52, 48), Colors.Blue);
        image.FillRect(new Rect2I(36, 24, 10, 48), Colors.Red);
        image.FillRect(new Rect2I(53, 36, 10, 12), Colors.White);
        image.FillRect(new Rect2I(100, 20, 8, 56), Colors.Black);
        using var field = EdgeField(image);
        using var magnet = new KiwiPixelEdgeMagnet { field = field };
        var start = magnet.follow(new Vector2(17, 35), 0.4, Vector2.Down);
        var next = magnet.follow(new Vector2(17, 55), 0.4, Vector2.Down);
        Check(start.Length > 0 && next.Length > 0, "Brush follows a continuous nearby edge");
        var reacquired = magnet.follow(new Vector2(98, 55), 0.4, Vector2.Right);
        Check(reacquired.Length == 1 && reacquired[0].DistanceTo(new Vector2(98, 55)) < 16,
            "Brush reacquires a disconnected edge without drawing across the gap");
        Check(magnet.follow(new Vector2(98, 58), 0.4, Vector2.Down).Length > 0, "Brush tracking keeps responding after reacquisition");

        using var parallel = Bitmap(64, 128, Colors.White);
        parallel.FillRect(new Rect2I(20, 0, 3, 128), Colors.Black);
        parallel.FillRect(new Rect2I(32, 0, 3, 128), Colors.Black);
        using var parallelField = EdgeField(parallel);
        using var responsive = new KiwiPixelEdgeMagnet { field = parallelField };
        responsive.follow(new Vector2(19, 30), 0.4, Vector2.Down);
        var switched = responsive.follow(new Vector2(31, 31), 0.4, Vector2.Down);
        Check(switched.Length == 1 && switched[0].X > 29, "An old reachable edge does not pin the pointer");
        ulong worst = 0;
        for (int index = 0; index < 80; index++)
        {
            var cursor = new Vector2(index % 2 == 0 ? 19 : 31, 32 + index);
            ulong began = Time.GetTicksUsec();
            var track = responsive.follow(cursor, 0.4, Vector2.Down);
            worst = Math.Max(worst, Time.GetTicksUsec() - began);
            Check(track.Length > 0 && Math.Abs(track[^1].X - cursor.X) < 3, $"Contour switch {index + 1} tracks its current pointer");
        }
        Check(worst < 50000, $"Repeated contour switching stays responsive (worst {worst} μs)");
        Check(field.nearest(new Vector2(5, 90), 0.4) < 0, "No magnet paint in a smooth region");

        using var circle = Bitmap(64, 64, Colors.White);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                float radius = new Vector2(x + 0.5f - 32, y + 0.5f - 32).Length();
                if (radius < 22) circle.SetPixel(x, y, radius > 17 ? Colors.Black : Colors.Blue);
            }
        using var curveField = EdgeField(circle);
        using var curveMagnet = new KiwiPixelEdgeMagnet { field = curveField };
        for (int index = 0; index < 16; index++)
        {
            float angle = Mathf.Pi + index / 15f * Mathf.Pi * 0.5f;
            var point = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            var tracked = curveMagnet.follow(new Vector2(32, 32) + point * 25, 0.4, new Vector2(-point.Y, point.X));
            Check(tracked.Length > 0, $"Brush follows the curved outline at sample {index + 1}");
        }
        Check(curveMagnet.connected(new Vector2(9, 32), 0.4).Length > 90, "Bucket follows the whole curved boundary");
        using var thin = Bitmap(128, 96, Colors.Transparent);
        using var thick = Bitmap(128, 96, Colors.Transparent);
        var edge = magnet.connected(new Vector2(19, 35), 0.4);
        KiwiPixelEdgeMagnet.paint_band(thin, edge, 2, field.domain, Colors.White, false);
        KiwiPixelEdgeMagnet.paint_band(thick, edge, 10, field.domain, Colors.White, false);
        Vector2I thinSize = thin.GetUsedRect().Size, thickSize = thick.GetUsedRect().Size;
        Check(thinSize.X * thinSize.Y > 0 && thickSize.X * thickSize.Y > thinSize.X * thinSize.Y, "Brush size controls magnetic bucket thickness");
        Check(thick.GetPixel(50, 50).A == 0 && thick.GetPixel(104, 50).A == 0, "Bucket preserves interiors and disconnected objects");

        using var weak = Bitmap(32, 32, new Color(0.3f, 0.3f, 0.3f));
        weak.FillRect(new Rect2I(16, 0, 16, 32), new Color(0.45f, 0.45f, 0.45f));
        using var weakField = EdgeField(weak);
        Check(weakField.nearest(new Vector2(16, 16), 0.05) >= 0 && weakField.nearest(new Vector2(16, 16), 0.9) < 0,
            "Sensitivity gates weak boundaries");
        using var objects = Segmenter(image);
        using var low = objects.propose(new Vector2(29, 40), 0.1);
        using var medium = objects.propose(new Vector2(29, 40), 0.5);
        Check(medium != null, "Selection finds an outlined multicolored object");
        if (medium != null)
        {
            Check(medium.GetPixel(40, 40).A > 0.5f && medium.GetPixel(58, 40).A > 0.5f, "Blue seed includes stripes and highlights");
            Check(medium.GetPixel(5, 40).A == 0 && medium.GetPixel(104, 40).A == 0, "Background and unrelated objects stay outside");
            Check(low != null && low.GetPixel(40, 40).A < medium.GetPixel(40, 40).A, "Changing threshold changes inclusiveness");
        }
        using var transparent = Bitmap(64, 64, Colors.Transparent);
        transparent.FillRect(new Rect2I(10, 10, 40, 40), Colors.Red);
        using var alpha = Segmenter(transparent);
        using var alphaMask = alpha.propose(new Vector2(20, 20), 0.5);
        Check(alphaMask != null && alphaMask.GetPixel(20, 20).A > 0.5f && alphaMask.GetPixel(5, 5).A == 0,
            "Alpha boundaries separate transparent artwork");

        using var subtle = Bitmap(128, 96, Colors.White);
        for (int y = 0; y < 96; y++)
            for (int x = 0; x < 128; x++)
            {
                float value = 0.72f + Mathf.Sin(x * 0.2f) * 0.018f + Mathf.Cos(y * 0.3f) * 0.012f;
                subtle.SetPixel(x, y, new Color(value, value, value));
            }
        var gray = new Color(0.57f, 0.58f, 0.6f);
        subtle.FillRect(new Rect2I(25, 20, 42, 52), gray);
        subtle.FillRect(new Rect2I(94, 25, 20, 35), gray);
        using var subtleSelection = Segmenter(subtle);
        foreach (double threshold in new[] { 0.25, 0.5, 1.0 })
        {
            using var proposal = subtleSelection.propose(new Vector2(40, 40), threshold);
            Check(proposal != null, $"Soft boundary produces a mask at {threshold}");
            Check(proposal != null && proposal.GetPixel(50, 50).A > 0.5f && proposal.GetPixel(80, 40).A == 0 && proposal.GetPixel(100, 40).A == 0,
                $"Mask at {threshold} excludes background texture and disconnected lookalikes");
        }
        using var subtleEdges = EdgeField(subtle);
        Check(subtleEdges.nearest(new Vector2(24, 40), 0.4) >= 0, "Default edge sensitivity detects the soft object boundary");
        Check(subtleEdges.nearest(new Vector2(5, 45), 0.4) < 0, "Smooth texture does not become a magnetic edge");

        using var cropped = Bitmap(80, 80, Colors.White);
        cropped.FillRect(new Rect2I(0, 15, 40, 50), Colors.Red);
        using var croppedSelection = Segmenter(cropped);
        using var cropMask = croppedSelection.propose(new Vector2(20, 35), 0.5);
        Check(cropMask != null && cropMask.GetPixel(1, 40).A > 0.5f && cropMask.GetPixel(60, 40).A == 0, "Subjects can touch an image border");
        using var ramp = Bitmap(96, 80, Colors.White);
        for (int y = 12; y < 68; y++)
            for (int x = 12; x < 84; x++)
            {
                float fraction = (x - 12) / 72f;
                float value = 0.2f + 0.35f * fraction * fraction;
                ramp.SetPixel(x, y, new Color(value, value, value));
            }
        using var rampSelection = Segmenter(ramp);
        using var tight = rampSelection.propose(new Vector2(20, 35), 0.05);
        using var loose = rampSelection.propose(new Vector2(20, 35), 0.9);
        Check(tight != null && loose != null && tight.GetUsedRect().Size.X < loose.GetUsedRect().Size.X, "Threshold changes the measured extent of a shaded subject");
        using var ring = Bitmap(128, 128, Colors.White);
        ring.FillRect(new Rect2I(12, 12, 104, 104), Colors.Red);
        ring.FillRect(new Rect2I(18, 18, 92, 92), Colors.White);
        using var ringSelection = Segmenter(ring);
        using var ringMask = ringSelection.propose(new Vector2(14, 60), 0.8);
        Check(ringMask != null && ringMask.GetPixel(14, 60).A > 0.5f && ringMask.GetPixel(60, 60).A == 0, "A ring does not select its enclosed background");

        using var branches = Bitmap(80, 80, Colors.White);
        branches.FillRect(new Rect2I(38, 8, 4, 64), Colors.Black);
        branches.FillRect(new Rect2I(10, 38, 60, 4), Colors.Black);
        using var branchField = EdgeField(branches);
        using var branchMagnet = new KiwiPixelEdgeMagnet { field = branchField };
        using var branchMask = Bitmap(80, 80, Colors.Transparent);
        KiwiPixelEdgeMagnet.paint_band(branchMask, branchMagnet.connected(new Vector2(37, 15), 0.4), 3, branchField.domain, Colors.White, false);
        Check(branchMask.GetPixel(10, 39).A > 0.5f && branchMask.GetPixel(69, 39).A > 0.5f && branchMask.GetPixel(39, 71).A > 0.5f,
            "Magnetic bucket reaches distinct arms of a branched outline");
        using var large = Bitmap(2048, 2048, Colors.Transparent);
        var dense = new Vector2[200];
        for (int index = 0; index < dense.Length; index++) dense[index] = new Vector2(800 + index, 900 + Mathf.Sin(index * 0.02f) * 20);
        ulong started = Time.GetTicksUsec();
        KiwiPixelEdgeMagnet.paint_band(large, dense, 500, new Rect2I(0, 0, 2048, 2048), Colors.White);
        ulong duration = Time.GetTicksUsec() - started;
        Check(duration < 100000, $"A maximum size brush avoids redundant stamps ({duration} μs)");
        Check(large.GetPixel(800, 900).A > 0.5f && large.GetPixel(999, 900).A > 0.5f, "Spaced stamps still cover both ends");
    }
}
