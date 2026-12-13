using Godot;
using System;
using System.Threading;

public partial class CompositorProjectWorkflowTest
{
    private void VerifySelectedSubject()
    {
        var size = new Vector2I(96, 64);
        var selection = new CompositeSelectedSubject.Selection(new Vector2(.16f, .45f), .5f, new[] { .8d });
        var selector = new CompositeSelectedSubject(selection);
        CompositeSubjectMatte.Result? Frame(double at, params (Rect2I Rect, byte R, byte G, byte B)[] objects)
        {
            var rgba = new byte[size.X * size.Y * 4];
            var scores = new float[size.X * size.Y];
            foreach (var (rect, r, g, b) in objects)
            {
                for (int y = rect.Position.Y - 1; y <= rect.End.Y; y++)
                for (int x = rect.Position.X - 1; x <= rect.End.X; x++)
                {
                    if (x < 0 || y < 0 || x >= size.X || y >= size.Y) continue;
                    int p = y * size.X + x;
                    scores[p] = rect.HasPoint(new Vector2I(x, y)) ? .85f : .24f;
                    rgba[p * 4] = r; rgba[p * 4 + 1] = g; rgba[p * 4 + 2] = b; rgba[p * 4 + 3] = 255;
                }
            }
            return selector.Select(new CompositeSubjectMatte.Result(scores, size.X, size.Y, .85f), rgba, size, at, CancellationToken.None);
        }
        float At(CompositeSubjectMatte.Result? result, int x, int y) => result?.Scores[y * size.X + x] ?? 0;
        var first = Frame(0, (new Rect2I(10, 20, 14, 20), 210, 24, 20), (new Rect2I(64, 20, 14, 20), 30, 30, 220));
        Check(At(first, 16, 28) > .8f && At(first, 68, 28) == 0 && Math.Abs(At(first, 9, 28) - .24f) < .001f,
            "A selected foreground region preserves soft alpha while excluding another learned subject");
        var moved = Frame(.1, (new Rect2I(20, 20, 14, 20), 210, 24, 20), (new Rect2I(8, 20, 8, 20), 30, 30, 220));
        Check(At(moved, 25, 28) > .8f && At(moved, 12, 28) == 0,
            "Selected subject association follows appearance and movement rather than its original position");
        Check(Frame(.2, (new Rect2I(30, 20, 14, 20), 30, 30, 220)) == null,
            "A different foreground object cannot replace a lost selected subject");
        var returned = Frame(.3, (new Rect2I(38, 20, 14, 20), 210, 24, 20));
        Check(At(returned, 43, 28) > .8f, "The original foreground appearance can be reacquired after loss");
        Check(Frame(.4, (new Rect2I(35, 20, 14, 20), 210, 24, 20),
            (new Rect2I(52, 20, 14, 20), 210, 24, 20)) == null,
            "Competing indistinguishable foreground regions are rejected rather than switching identity");
        Check(Frame(.8, (new Rect2I(38, 20, 14, 20), 210, 24, 20)) == null,
            "A selected identity is not propagated across an authored shot cut");
    }
}
