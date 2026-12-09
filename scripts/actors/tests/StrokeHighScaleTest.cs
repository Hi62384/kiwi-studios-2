using Godot;
using System;

public partial class StrokeHighScaleTest : Node
{
    private int _failures;
    public override void _Ready()
    {
        foreach (double strength in new[] { .8, 1 })
        foreach (string profile in new[] { "oval", "noisy oval", "organic" })
        foreach (double scale in new[] { 4.0, 8.0, 16.0 })
            CheckStroke(strength, profile, scale);
        GD.Print($"High-scale correction checks: {_failures} failures");
        GetTree().Quit(_failures);
    }

    private void CheckStroke(double strength, string profile, double scale)
    {
        using var corrector = new KiwiStrokeCorrector();
        corrector.begin(new Vector2(150, 0), strength, 4, 0, scale);
        double maximumTurn = 0, maximumJump = 0;
        string kink = "";
        for (int step = 1; step <= 600; step++)
        {
            double angle = step / 600.0 * Math.PI * 1.75;
            var point = new Vector2((float)(Math.Cos(angle) * 150), (float)(Math.Sin(angle) * 90));
            if (profile == "noisy oval") point *= 1 + (float)(Math.Sin(step * 1.7) * .004);
            if (profile == "organic") point *= 1 + (float)(.12 * Math.Sin(angle * 3));
            corrector.add(point, step / 120.0);
            corrector.update();
            Vector2[] knots = corrector.knots.AsVector2Array();
            double previousTurn = 0;
            for (int index = 5; index < knots.Length - 5; index++)
            {
                var current = knots[index] - knots[index - 1];
                var next = knots[index + 1] - knots[index];
                double turn = current.AngleTo(next);
                if (Math.Abs(turn) > maximumTurn)
                {
                    maximumTurn = Math.Abs(turn);
                    kink = $"step {step}, knot {index}/{knots.Length}, raw {corrector._raw(index)}, fitted {knots[index]}, neighbors {current} {next}";
                }
                if (index > 5)
                    maximumJump = Math.Max(maximumJump, Math.Abs(turn - previousTurn));
                previousTurn = turn;
            }
        }
        GD.Print($"{profile} strength {strength} scale {scale}, largest turn {maximumTurn:F3}, curvature jump {maximumJump:F3}");
        if (maximumTurn > .65 || maximumJump > .4)
        {
            _failures++;
            GD.PushError($"High-scale correction introduced a kink: {kink}");
        }
    }
}
