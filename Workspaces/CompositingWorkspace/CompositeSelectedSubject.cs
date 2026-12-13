using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

// Optional single-subject association on learned foreground scores. The
// initial appearance is never replaced by a later guessed identity.
internal sealed class CompositeSelectedSubject
{
    internal const string ModeId = "@selected_subject";
    internal sealed record Selection(Vector2 Seed, float Threshold, double[] Cuts);
    private sealed class Component
    {
        internal int Id, Count;
        internal Vector2 Center;
        internal Vector2 Extent;
        internal readonly float[] Histogram = new float[64];
        internal float Area;
    }
    private readonly Vector2 _seed;
    private readonly float _threshold;
    private readonly double[] _cuts;
    private Component? _reference, _previous;
    private Component[] _previousOthers = Array.Empty<Component>();
    private Vector2 _velocity;
    private double _initialTime, _previousTime;
    private int _lost;
    private double _lastTime = double.NegativeInfinity;

    internal CompositeSelectedSubject(Selection selection)
    {
        if (!selection.Seed.IsFinite() || selection.Seed.X < 0 || selection.Seed.X >= 1 ||
            selection.Seed.Y < 0 || selection.Seed.Y >= 1 ||
            !float.IsFinite(selection.Threshold) || selection.Threshold < .2f || selection.Threshold > .85f)
            throw new ArgumentException("Choose a foreground seed inside the first source frame and a valid threshold.");
        _seed = selection.Seed;
        _threshold = selection.Threshold;
        _cuts = selection.Cuts.Where(c => double.IsFinite(c) && c > 0).Distinct().OrderBy(c => c).ToArray();
    }

    internal CompositeSubjectMatte.Result? Select(CompositeSubjectMatte.Result result, byte[] rgba,
        Vector2I raster, double time, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        int width = result.Width, height = result.Height;
        if (width <= 0 || height <= 0 || width > 640 || height > 640 ||
            result.Scores.LongLength != (long)width * height || raster.X <= 0 || raster.Y <= 0 ||
            rgba.LongLength != (long)raster.X * raster.Y * 4 ||
            !double.IsFinite(time) || time <= _lastTime)
            throw new ArgumentException("The selected subject requires ordered, valid source observations.");
        _lastTime = time;
        if (_reference != null && !FootageShotCuts.SameShot(_cuts, _initialTime, time)) return Lost();
        int count = checked(width * height);
        var labels = new int[count];
        var queue = new int[count];
        var candidates = new List<Component>();
        int[]? partitionQueue = null;
        int nextId = 0, minimum = Math.Max(4, count / 10000);
        for (int start = 0; start < count; start++)
        {
            if ((start & 4095) == 0) cancel.ThrowIfCancellationRequested();
            if (labels[start] != 0 || !Core(start)) continue;
            int id = ++nextId, head = 0, tail = 0;
            labels[start] = id; queue[tail++] = start;
            while (head < tail)
            {
                if ((head & 4095) == 0) cancel.ThrowIfCancellationRequested();
                int p = queue[head++], x = p % width, y = p / width;
                if (x > 0) Visit(p - 1);
                if (x + 1 < width) Visit(p + 1);
                if (y > 0) Visit(p - width);
                if (y + 1 < height) Visit(p + width);
            }
            if (tail < minimum) continue;
            // Bounded even when noisy inference produces hundreds of regions.
            if (candidates.Count >= 256)
                return _reference == null ? throw new InvalidOperationException("Too many foreground regions; raise the subject threshold.") : Lost();
            var c = Describe(id, queue, tail);
            if (c == null) continue;
            if (!SeparateContact(c, tail)) candidates.Add(c);

            void Visit(int p)
            {
                if (labels[p] != 0 || !Core(p)) return;
                labels[p] = id;
                queue[tail++] = p;
            }
        }

        Component? chosen = null;
        if (_reference == null)
        {
            int x = Math.Min(width - 1, (int)(_seed.X * width));
            int y = Math.Min(height - 1, (int)(_seed.Y * height));
            int id = labels[y * width + x];
            chosen = candidates.Find(c => c.Id == id);
            if (chosen == null)
                throw new InvalidOperationException("The first-frame seed is not inside a reliable foreground region. Choose another point or threshold.");
            _reference = chosen;
            _initialTime = time;
        }
        else
        {
            var last = _previous!;
            double elapsed = Math.Clamp(time - _previousTime, 0, .75);
            var predicted = last.Center + _velocity * (float)elapsed;
            float gate = Math.Clamp(.10f + last.Extent.Length() * .55f + .065f * _lost, .12f, .65f);
            float best = float.NegativeInfinity, runner = float.NegativeInfinity;
            foreach (var c in candidates)
            {
                float identity = Intersection(_reference, c), recent = Intersection(last, c);
                float ratio = c.Area / _reference.Area;
                if (identity < .58f || recent < .48f || ratio < .25f || ratio > 4f) continue;
                float aspect = c.Extent.X / c.Extent.Y;
                float referenceAspect = _reference.Extent.X / _reference.Extent.Y;
                if (aspect / referenceAspect is < .25f or > 4f) continue;
                float distance = predicted.DistanceTo(c.Center);
                if (distance > gate || _lost >= 2 && identity < .75f) continue;
                float shape = MathF.Exp(-Math.Abs(MathF.Log(ratio)));
                float score = .58f * identity + .20f * recent + .12f * shape + .10f * (1 - distance / gate);
                if (score > best) { runner = best; best = score; chosen = c; }
                else runner = Math.Max(runner, score);
            }
            // Do not pick between similar subjects using incidental label order.
            if (chosen == null || best < .60f || best - runner < .075f) return Lost();
        }

        if (_previous != null)
        {
            double elapsed = time - _previousTime;
            if (_lost == 0 && elapsed > .000001 && elapsed < .5)
            {
                var measured = (chosen.Center - _previous.Center) / (float)elapsed;
                if (measured.Length() > 3) measured = measured.Normalized() * 3;
                _velocity = _velocity.Lerp(measured, .65f);
            }
            else _velocity = Vector2.Zero;
        }
        _previousOthers = candidates.Where(c => c != chosen).ToArray();
        _previous = chosen;
        _previousTime = time;
        _lost = 0;

        // Keep fractional alpha near the selected region without admitting
        // disconnected objects or assigning contested soft edges to it.
        var distanceMap = new byte[count];
        int read = 0, write = 0;
        for (int p = 0; p < count; p++)
        {
            if (labels[p] <= 0) continue;
            distanceMap[p] = 1;
            queue[write++] = p;
        }
        int radius = Math.Clamp(Math.Max(width, height) / 60, 3, 12);
        while (read < write)
        {
            if ((read & 4095) == 0) cancel.ThrowIfCancellationRequested();
            int p = queue[read++], x = p % width, y = p / width, id = labels[p];
            int d = distanceMap[p];
            if (id <= 0 || d > radius) continue;
            if (x > 0) Spread(p - 1);
            if (x + 1 < width) Spread(p + 1);
            if (y > 0) Spread(p - width);
            if (y + 1 < height) Spread(p + width);
            void Spread(int n)
            {
                if (!float.IsFinite(result.Scores[n]) || result.Scores[n] < .025f) return;
                if (distanceMap[n] == 0)
                {
                    distanceMap[n] = (byte)(d + 1);
                    labels[n] = id;
                    queue[write++] = n;
                }
                else if (distanceMap[n] == d + 1 && labels[n] != id) labels[n] = -1;
            }
        }
        var scores = new float[count];
        float peak = 0;
        for (int p = 0; p < count; p++)
        {
            if (labels[p] != chosen.Id) continue;
            scores[p] = Math.Clamp(result.Scores[p], 0, 1);
            peak = Math.Max(peak, scores[p]);
        }
        return new CompositeSubjectMatte.Result(scores, width, height, peak);

        // Use the same bounded appearance representation for ordinary and split cores.
        int ColorBin(int p, out int alpha)
        {
            int x = p % width, y = p / width;
            int sx = Math.Min(raster.X - 1, (int)((x + .5) * raster.X / width));
            int sy = Math.Min(raster.Y - 1, (int)((y + .5) * raster.Y / height));
            int at = (sy * raster.X + sx) * 4;
            alpha = rgba[at + 3];
            return (rgba[at] >> 6) * 16 + (rgba[at + 1] >> 6) * 4 + (rgba[at + 2] >> 6);
        }

        Component? Describe(int id, int[] members, int length)
        {
            var c = new Component { Id = id, Count = length, Area = length / (float)count };
            double sumX = 0, sumY = 0;
            int minX = width, minY = height, maxX = 0, maxY = 0;
            float weight = 0;
            for (int i = 0; i < length; i++)
            {
                if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                int p = members[i], x = p % width, y = p / width;
                sumX += x + .5; sumY += y + .5;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
                int bin = ColorBin(p, out int alpha);
                float w = Math.Clamp(result.Scores[p], 0, 1) * alpha / 255f;
                c.Histogram[bin] += w; weight += w;
            }
            if (weight <= .0001f) return null;
            c.Center = new Vector2((float)(sumX / length / width), (float)(sumY / length / height));
            c.Extent = new Vector2((maxX - minX + 1f) / width, (maxY - minY + 1f) / height);
            for (int i = 0; i < c.Histogram.Length; i++) c.Histogram[i] /= weight;
            return c;
        }

        // A connected foreground core can contain two touching objects. A
        // plausible color intersection alone is not evidence that all its
        // pixels belong to the selected identity. Recover a coherent, similarly
        // sized core only when both anchored and recent appearances agree.
        bool SeparateContact(Component merged, int length)
        {
            var reference = _reference;
            var previous = _previous;
            if (reference == null || previous == null ||
                length < 1.18f * Math.Max(reference.Count, previous.Count)) return false;

            bool Foreign(int p)
            {
                int bin = ColorBin(p, out int alpha);
                return alpha > 0 && reference.Histogram[bin] < .003f && previous.Histogram[bin] < .003f;
            }

            int foreign = 0, supported = 0;
            for (int i = 0; i < length; i++)
            {
                if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                int p = queue[i], bin = ColorBin(p, out int alpha);
                if (alpha == 0) continue;
                if (reference.Histogram[bin] < .003f && previous.Histogram[bin] < .003f) foreign++;
                if (reference.Histogram[bin] >= .01f && previous.Histogram[bin] >= .01f) supported++;
            }
            if (foreign < Math.Max(4, length * .15f) || supported < previous.Count * .5f)
            {
                // Same-appearance objects cannot be split by color. If an
                // independently observed competitor and the target plausibly
                // account for this enlarged core, decline the ambiguous mask.
                foreach (var other in _previousOthers)
                {
                    if (Intersection(reference, other) < .58f) continue;
                    float combined = previous.Count + other.Count;
                    if (length < combined * .8f || length > combined * 1.25f) continue;
                    var margin = (merged.Extent + other.Extent) * .5f + new Vector2(.04f, .04f);
                    var delta = merged.Center - other.Center;
                    if (Math.Abs(delta.X) <= margin.X && Math.Abs(delta.Y) <= margin.Y) return true;
                }
                return false;
            }

            // Preserve foreign core labels so the existing multi-source soft
            // edge expansion cannot grow selected alpha through a distractor.
            // One additional queue, allocated only on contact, is bounded by
            // the same 640x640 analysis raster and reused across components.
            partitionQueue ??= new int[count];
            int[] members = partitionQueue;
            for (int i = 0; i < length; i++)
            {
                if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                int p = queue[i];
                if (!Foreign(p)) labels[p] = -2;
            }

            Component? recovered = null;
            bool ambiguous = false;
            for (int i = 0; i < length; i++)
            {
                if ((i & 4095) == 0) cancel.ThrowIfCancellationRequested();
                int start = queue[i];
                if (labels[start] != -2) continue;
                int id = ++nextId, read = 0, write = 0;
                labels[start] = id;
                members[write++] = start;
                while (read < write)
                {
                    if ((read & 4095) == 0) cancel.ThrowIfCancellationRequested();
                    int p = members[read++], x = p % width, y = p / width;
                    if (x > 0) VisitPart(p - 1);
                    if (x + 1 < width) VisitPart(p + 1);
                    if (y > 0) VisitPart(p - width);
                    if (y + 1 < height) VisitPart(p + width);
                }
                if (write < Math.Max(minimum, supported * .65f) ||
                    write < previous.Count * .65f || write > previous.Count * 1.45f ||
                    write < reference.Count * .65f || write > reference.Count * 1.45f) continue;
                var part = Describe(id, members, write);
                if (part != null && Intersection(reference, part) >= .8f &&
                    Intersection(previous, part) >= .8f)
                {
                    // Multiple credible pieces are uncertain, not an excuse
                    // to silently choose a different subject or join pieces.
                    if (recovered != null) ambiguous = true;
                    else recovered = part;
                }

                void VisitPart(int p)
                {
                    if (labels[p] != -2) return;
                    labels[p] = id;
                    members[write++] = p;
                }
            }
            if (!ambiguous && recovered != null) candidates.Add(recovered);
            // Do not fall back to the contaminated connected core on failure.
            return true;
        }

        bool Core(int p) => float.IsFinite(result.Scores[p]) && result.Scores[p] >= _threshold;
        CompositeSubjectMatte.Result? Lost()
        {
            _lost = Math.Min(1000, _lost + 1);
            return null;
        }
    }

    private static float Intersection(Component a, Component b)
    {
        float score = 0;
        for (int i = 0; i < a.Histogram.Length; i++) score += Math.Min(a.Histogram[i], b.Histogram[i]);
        return Math.Clamp(score, 0, 1);
    }
}
