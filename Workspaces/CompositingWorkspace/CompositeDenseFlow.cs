using Godot;
using System;

// A dense resampling map from a bounded grid of independently validated local
// correspondences. Unlike one homography or sparse residual interpolation,
// each grid sample has its own match, uncertainty and displacement.
internal static class CompositeDenseFlow
{
    private static readonly Vector2 Invalid = new(float.NaN, float.NaN);
    private const int Margin = 5;

    internal sealed class Field
    {
        private readonly int _columns, _rows;
        private readonly Vector2 _size, _span;
        private readonly Vector2[] _offsets;
        private readonly float[] _confidence;
        internal int ValidCount { get; }
        internal Vector2 Size => _size;
        internal int Columns => _columns;
        internal int Rows => _rows;
        internal Field(int width, int height, int columns, int rows, Vector2[] offsets, float[] confidence, int valid)
        {
            _size = new(width, height);
            _span = _size - new Vector2(2 * Margin + 1, 2 * Margin + 1);
            _columns = columns; _rows = rows; _offsets = offsets; _confidence = confidence; ValidCount = valid;
        }

        internal Vector2 Map(Vector2 uv)
        {
            var mapped = uv + OffsetAt(uv);
            return InFrame(mapped) ? mapped : Invalid;
        }

        internal Vector2 OffsetAt(Vector2 uv)
        {
            if (!InFrame(uv)) return Invalid;
            var point = uv * _size - Vector2.One * (.5f + Margin);
            var grid = (point / _span).Clamp(Vector2.Zero, Vector2.One) * new Vector2(_columns - 1, _rows - 1);
            int x = Math.Min((int)grid.X, _columns - 2), y = Math.Min((int)grid.Y, _rows - 2);
            float fx = grid.X - x, fy = grid.Y - y;
            int first = y * _columns + x;
            Span<int> slots = stackalloc int[4] { first, first + 1, first + _columns, first + _columns + 1 };
            Span<float> weights = stackalloc float[4] { (1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy };
            int dominant = -1;
            float best = 0;
            for (int i = 0; i < 4; i++)
            {
                float weight = weights[i] * _confidence[slots[i]];
                if (weight > best) { best = weight; dominant = slots[i]; }
            }
            if (dominant < 0) return Invalid;
            var sum = Vector2.Zero;
            float total = 0, support = 0;
            for (int i = 0; i < 4; i++)
            {
                int slot = slots[i];
                // Do not average incompatible motion at a foreground boundary.
                // The locally dominant consistent cluster wins, or the pixel
                // remains unknown and is excluded from temporal averaging.
                if (_confidence[slot] <= 0 || _offsets[slot].DistanceSquaredTo(_offsets[dominant]) > 9) continue;
                float weight = weights[i] * _confidence[slot];
                support += weights[i];
                sum += _offsets[slot] * weight;
                total += weight;
            }
            if (support < .35f || total < .18f) return Invalid;
            return sum / total / _size;
        }
    }

    private static bool InFrame(Vector2 p) => p.IsFinite() && p.X >= 0 && p.X < 1 && p.Y >= 0 && p.Y < 1;

    // One paired displacement field in intermediate-time coordinates, so
    // left/right samples use the same motion cluster at an object boundary.
    internal sealed class Intermediate
    {
        private readonly Field _displacement;
        private readonly float _fraction;
        internal Intermediate(Field displacement, float fraction) { _displacement = displacement; _fraction = fraction; }
        internal int ValidCount => _displacement.ValidCount;
        internal bool TryMap(Vector2 point, out Vector2 before, out Vector2 after)
        {
            var delta = _displacement.OffsetAt(point);
            before = point - delta * _fraction;
            after = point + delta * (1 - _fraction);
            return InFrame(before) && InFrame(after);
        }
    }

    internal static Intermediate? Between(Field forward, Field backward, float fraction)
    {
        if (forward.Size != backward.Size || !float.IsFinite(fraction) || fraction <= 0 || fraction >= 1) return null;
        var size = forward.Size;
        int columns = forward.Columns, rows = forward.Rows;
        var offsets = new Vector2[columns * rows];
        var confidence = new float[offsets.Length];
        int valid = 0;
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            var pixel = new Vector2(Margin + (size.X - 1 - 2 * Margin) * x / (columns - 1),
                Margin + (size.Y - 1 - 2 * Margin) * y / (rows - 1));
            var point = (pixel + Vector2.One * .5f) / size;
            bool foundA = Solve(forward, backward, point, fraction, out var first);
            bool foundB = Solve(backward, forward, point, 1 - fraction, out var reversed);
            var second = -reversed;
            if (!foundA && !foundB) continue;
            // Two different surfaces mapping to the same intermediate pixel
            // are ambiguous, not evidence for an averaged displacement.
            if (foundA && foundB && ((first - second) * size).LengthSquared() > 4) continue;
            int slot = y * columns + x;
            offsets[slot] = (foundA ? first : second) * size;
            confidence[slot] = foundA && foundB ? 1 : .8f;
            valid++;
        }
        if (valid < Math.Max(4, offsets.Length / 4)) return null;
        return new Intermediate(new Field((int)size.X, (int)size.Y, columns, rows, offsets, confidence, valid), fraction);
    }

    private static bool Solve(Field forward, Field backward, Vector2 middle, float fraction, out Vector2 delta)
    {
        delta = Vector2.Zero;
        var source = middle;
        var size = forward.Size;
        // Invert the intermediate correspondence on a small proxy grid,
        // rather than running iterations for every output-resolution pixel.
        for (int i = 0; i < 6; i++)
        {
            var other = forward.Map(source);
            if (!other.IsFinite()) return false;
            var next = middle - (other - source) * fraction;
            float change = ((next - source) * size).LengthSquared();
            source = next;
            if (change < .01f) break;
        }
        var end = forward.Map(source);
        if (!end.IsFinite()) return false;
        var roundTrip = backward.Map(end);
        if (!roundTrip.IsFinite() || ((roundTrip - source) * size).LengthSquared() > 2.25f ||
            ((source.Lerp(end, fraction) - middle) * size).LengthSquared() > .5625f) return false;
        delta = end - source;
        return delta.IsFinite();
    }

    internal static Field? Estimate(FootageLumaFrame before, FootageLumaFrame after, double[]? global, int search, bool draft)
    {
        if (!before.IsValid || !after.IsValid || before.Width != after.Width || before.Height != after.Height ||
            Math.Min(before.Width, before.Height) < 20 || Math.Max(before.Width, before.Height) > 320) return null;
        search = Math.Clamp(search, 4, 48);
        int stride = draft ? 16 : 10;
        int width = before.Width, height = before.Height;
        var size = new Vector2(width, height);
        int columns = Math.Clamp((width - 1 - 2 * Margin + stride - 1) / stride + 1, 2, 32);
        int rows = Math.Clamp((height - 1 - 2 * Margin + stride - 1) / stride + 1, 2, 32);
        var offsets = new Vector2[columns * rows];
        var confidence = new float[offsets.Length];
        var coarseBefore = before; var coarseAfter = after;
        int factor = 1;
        while (search / factor > 8 && Math.Min(coarseBefore.Width, coarseBefore.Height) >= 30 && factor < 4)
        {
            coarseBefore = coarseBefore.Downsample();
            coarseAfter = coarseAfter.Downsample();
            factor *= 2;
        }
        int valid = 0;
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < columns; x++)
        {
            var point = new Vector2(Margin + (width - 1 - 2 * Margin) * x / (float)(columns - 1),
                Margin + (height - 1 - 2 * Margin) * y / (float)(rows - 1));
            var uv = (point + Vector2.One * .5f) / size;
            var prediction = global == null ? point : FootagePlanarSolver.Map(global, uv) * size - Vector2.One * .5f;
            if (!prediction.IsFinite()) continue;
            var guess = prediction;
            bool coarseFound = false;
            if (factor > 1)
            {
                Vector2 Reduce(Vector2 p) => (p + Vector2.One * .5f) / factor - Vector2.One * .5f;
                var coarse = FootagePointTracker.Track(coarseBefore, coarseAfter, Reduce(point), Reduce(prediction),
                    3, Math.Clamp((search + factor - 1) / factor, 2, 12), .72);
                if (coarse.Found)
                {
                    guess = (coarse.Position + Vector2.One * .5f) * factor - Vector2.One * .5f;
                    coarseFound = true;
                }
            }
            // Shared half-resolution frames are cached, and the fine searches
            // have fixed small windows. Peak memory is independent of video length.
            var match = FootagePointTracker.Track(before, after, point, guess, 4, coarseFound ? 4 : Math.Min(12, search), .81);
            if (!match.Found && coarseFound)
                match = FootagePointTracker.Track(before, after, point, prediction, 4, Math.Min(12, search), .83);
            int slot = y * columns + x;
            if (match.Found && match.Position.DistanceTo(prediction) <= search + 2 &&
                PatchAgreement(before, after, point, match.Position, out float delta, out _, out _) && delta < .15f)
            {
                offsets[slot] = match.Position - point;
                confidence[slot] = Math.Clamp((float)(match.Quality - .65) / .35f, .3f, 1) *
                    (1 - delta / .25f) * (1 - (float)match.ReprojectionError / 3);
                if (confidence[slot] > 0) valid++;
            }
            else if (PatchAgreement(before, after, point, prediction, out float flatDelta, out float beforeSpread, out float afterSpread)
                && beforeSpread < .035f && afterSpread < .035f && flatDelta < .035f)
            {
                // A featureless but agreeing patch can safely use camera
                // motion (or zero motion when no camera fit exists). Never
                // use this fallback for a textured or disoccluded patch.
                offsets[slot] = prediction - point;
                confidence[slot] = .45f;
                valid++;
            }
        }
        return valid >= Math.Max(4, offsets.Length / 4) ? new Field(width, height, columns, rows, offsets, confidence, valid) : null;
    }

    private static bool PatchAgreement(FootageLumaFrame before, FootageLumaFrame after, Vector2 a, Vector2 b,
        out float difference, out float spreadA, out float spreadB)
    {
        difference = spreadA = spreadB = 0;
        const int radius = 2, count = 25;
        if (!Inside(before, a, radius) || !Inside(after, b, radius)) return false;
        float sumA = 0, sumB = 0, squaresA = 0, squaresB = 0;
        for (int y = -radius; y <= radius; y++)
        for (int x = -radius; x <= radius; x++)
        {
            var offset = new Vector2(x, y);
            float first = Sample(before, a + offset), second = Sample(after, b + offset);
            sumA += first; sumB += second; squaresA += first * first; squaresB += second * second;
            difference += Math.Abs(first - second);
        }
        difference /= count;
        spreadA = MathF.Sqrt(Math.Max(0, squaresA / count - sumA * sumA / (count * count)));
        spreadB = MathF.Sqrt(Math.Max(0, squaresB / count - sumB * sumB / (count * count)));
        return true;
    }

    private static bool Inside(FootageLumaFrame image, Vector2 point, int radius) => point.IsFinite() &&
        point.X >= radius && point.Y >= radius && point.X < image.Width - radius - 1 && point.Y < image.Height - radius - 1;

    private static float Sample(FootageLumaFrame frame, Vector2 point)
    {
        int x = (int)point.X, y = (int)point.Y;
        float top = Mathf.Lerp(frame.Read(x, y), frame.Read(x + 1, y), point.X - x);
        float bottom = Mathf.Lerp(frame.Read(x, y + 1), frame.Read(x + 1, y + 1), point.X - x);
        return Mathf.Lerp(top, bottom, point.Y - y) / 255f;
    }
}
