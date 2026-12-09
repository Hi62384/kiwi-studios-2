using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class StrokeCorrectorTest : Node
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

    private void Run()
    {
        try
        {
            SmoothGeometry();
            Closure();
            SamplingAndPerformance();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        GD.Print($"STROKE_CORRECTOR checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static Vector2[] Points(int count, Func<int, Vector2> point) => Enumerable.Range(0, count).Select(point).ToArray();
    private static Vector2 Polar(double angle, double radius) => new((float)(Math.Cos(angle) * radius), (float)(Math.Sin(angle) * radius));

    private static KiwiStrokeCorrector Fit(Vector2[] points, double amount, double rate = 120, double width = 28, double scale = 1, int batch = 1)
    {
        var corrector = new KiwiStrokeCorrector();
        corrector.begin(points[0], amount, width, 0, scale);
        for (int index = 1; index < points.Length; index++)
        {
            corrector.add(points[index], index / rate);
            if (index % batch == 0) corrector.update().Dispose();
        }
        corrector.update().Dispose();
        return corrector;
    }

    private static double LineError(KiwiStrokeCorrector corrector)
    {
        var points = corrector.knots.AsVector2Array();
        double squared = points.Skip(12).Take(Math.Max(0, points.Length - 24)).Sum(point => (double)point.Y * point.Y);
        return Math.Sqrt(squared / Math.Max(1, points.Length - 24));
    }

    private static double CircleError(KiwiStrokeCorrector corrector, double radius)
    {
        var points = corrector.knots.AsVector2Array();
        return points.Skip(12).Take(Math.Max(0, points.Length - 24)).Sum(point => Math.Abs(point.Length() - radius)) /
            Math.Max(1, points.Length - 24);
    }

    private void SmoothGeometry()
    {
        var line = Points(250, index => new Vector2(index * 1.2f, Mathf.Sin(index * 1.9f) * 2));
        using var raw = Fit(line, 0);
        using var light = Fit(line, 0.25);
        using var medium = Fit(line, 0.5);
        using var strong = Fit(line, 1);
        Check(LineError(strong) < LineError(raw) * 0.15, "Maximum strength removes most straight-line jitter");
        Check(LineError(light) > LineError(medium) && LineError(medium) > LineError(strong), "Strength progressively increases correction");
        var knots = strong.knots.AsVector2Array();
        Check(knots[0] == line[0] && knots[^1].IsEqualApprox(line[^1]), "Correction preserves stroke endpoints");

        var arc = Points(240, index => Polar(index / 239.0 * Math.PI, 90 + Math.Sin(index * 1.7) * 1.8));
        using var rawArc = Fit(arc, 0);
        using var correctedArc = Fit(arc, 1);
        Check(CircleError(correctedArc, 90) < CircleError(rawArc, 90) * 0.15, "Arc correction removes bumps with the intended radius intact");
        var broad = Points(500, index => new Vector2(index, (float)(Math.Sin(index * Math.Tau / 22) * 3 + Math.Sin(index * 1.7) * 0.6)));
        using var thin = Fit(broad, 1, width: 2);
        using var broadRaw = Fit(broad, 0);
        Check(LineError(thin) < LineError(broadRaw) * 0.25, "A thin brush corrects broad hand wobble");
        var large = Points(1001, index => new Vector2(index, (float)Math.Sin(index * Math.Tau / 160) * 15));
        using var defaultScale = Fit(large, 1, width: 3, batch: 4);
        using var largeScale = Fit(large, 1, width: 3, scale: 4, batch: 4);
        Check(LineError(largeScale) < LineError(defaultScale) * 0.4, "Correction scale affects larger physical features");

        var corner = Points(101, index => index <= 50 ? new Vector2(index * 2, 0) : new Vector2(100, (index - 50) * 2));
        using var sharp = Fit(corner, 1);
        Check(sharp.knots.AsVector2Array().Min(point => point.DistanceTo(new Vector2(100, 0))) < 1, "Intentional right-angle corners stay sharp");
        var detail = Points(81, index => Polar(index / 80.0 * Math.PI, 5));
        using var hook = Fit(detail, 1);
        Check(hook.knots.AsVector2Array().Min(point => point.Length()) > 4, "Small intentional curves keep their shape");
    }

    private void Closure()
    {
        Vector2[] corners = { Vector2.Zero, new(400, 0), new(400, 400), new(0, 400), new(0, 60) };
        var points = Enumerable.Range(0, 4).SelectMany(edge => Points(81, index => corners[edge].Lerp(corners[edge + 1], index / 80f))).ToArray();
        foreach (double scale in new[] { 1.0, 4.0 })
        {
            using var gap = new KiwiStrokeCorrector();
            gap.begin(points[0], 1, 3, 0, scale);
            bool closed = false;
            for (int index = 1; index < points.Length; index++)
            {
                gap.add(points[index], index / 120.0);
                using var patch = gap.update();
                closed |= patch.ContainsKey("replace");
            }
            Check(!closed, $"A wide gap remains open at scale {scale}");
        }

        foreach (double scale in new[] { 0.1, 1, 4, 16 })
            foreach (double width in new[] { 3.0, 500.0 })
            {
                using var gap = new KiwiStrokeCorrector();
                gap.begin(points[0], 1, width, 0, scale);
                for (int index = 1; index < points.Length; index++) gap.add(points[index], index / 120.0);
                gap.add(new Vector2(0, 17), 3);
                using var miss = gap.update();
                Check(!miss.ContainsKey("replace"), $"17 pixels stay open at scale {scale} and width {width}");
                gap.add(new Vector2(0, 16), 3.01);
                using var join = gap.update();
                Check(join.TryGetValue("replace", out Variant result), $"16 pixels close at scale {scale} and width {width}");
                if (result.VariantType == Variant.Type.Nil) continue;
                var closed = result.AsVector2Array();
                Check(closed[0].IsEqualApprox(closed[^1]), "Corrected loops have an exact seam");
                var knots = gap.knots.AsVector2Array();
                int span = Math.Min(Math.Clamp((int)Math.Ceiling(8 / Math.Max(0.1, gap.spacing)), 1, 12), (knots.Length - 1) / 5);
                float length = knots[span].DistanceTo(knots[knots.Length - 1 - span]);
                int tail = Math.Clamp((int)Math.Ceiling(length / 0.5), 8, 128);
                Rect2 bounds = gap._raw_bounds.Grow(0.001f);
                Check(closed.TakeLast(tail).All(bounds.HasPoint), "The connector stays inside the drawn shape");
            }
    }

    private void SamplingAndPerformance()
    {
        using var click = new KiwiStrokeCorrector();
        var origin = new Vector2(7, 9);
        click.begin(origin, 1, 20);
        using var single = click.update();
        Check(single["tail"].AsVector2Array().SequenceEqual(new[] { origin }), "Single clicks paint an anchored point");
        var close = new Vector2(7.2f, 9.1f);
        click.add(close, 0.01);
        using var tiny = click.update();
        Check(tiny["tail"].AsVector2Array()[^1].IsEqualApprox(close), "Sub-spacing motion keeps the exact endpoint");
        using var fast = Fit(new[] { Vector2.Zero, Vector2.Right * 1000, Vector2.Right * 2000 }, 1, 1000);
        Check(LineError(fast) < 0.001, "Fast movement keeps a straight path");
        using var sparse = Fit(Points(101, index => Vector2.Right * index * 2), 1);
        using var dense = Fit(Points(401, index => Vector2.Right * index * 0.5f), 1);
        var a = sparse.knots.AsVector2Array();
        var b = dense.knots.AsVector2Array();
        Check(a.Length == b.Length && a.Zip(b).All(pair => pair.First.DistanceTo(pair.Second) < 0.001),
            "Arc-length resampling is independent of pointer polling density");
        using var longStroke = new KiwiStrokeCorrector();
        longStroke.begin(Vector2.Zero, 0.75, 28);
        ulong began = Time.GetTicksUsec();
        int maximumTail = 0;
        for (int index = 1; index <= 2500; index++)
        {
            longStroke.add(new Vector2(index, (float)(Math.Sin(index * 0.03) * 25 + Math.Sin(index * 2) * 0.8)), index / 240.0);
            using var patch = longStroke.update();
            maximumTail = Math.Max(maximumTail, patch["tail"].AsVector2Array().Length);
        }
        double mean = (Time.GetTicksUsec() - began) / 2500000.0;
        Check(maximumTail < 200, "Streaming updates retain a bounded preview tail");
        Check(mean < 4.0, $"Streaming correction fits within a small frame budget ({mean:F3} ms mean)");
    }
}
