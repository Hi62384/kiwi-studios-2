using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Model = FootageObjectMotion.Model;
using ObjectSample = MotionTrackingWorkspace.ObjectSample;

// Local inference adapter for the Apache-2.0 OpenCV Zoo ViTTrack 2023sep model.
// Model interface reference: https://github.com/opencv/opencv/tree/4.x/modules/video/src/tracking
// The target is an authored object region, not a person identity classifier.
internal sealed class FootageLearnedObject : IDisposable
{
    internal const string Method = "learned_vittrack";
    internal const string GeometryMethod = "learned_vittrack_geometry";
    private const int TemplateSize = 128, SearchSize = 256, Grid = 16, Cells = Grid * Grid;
    private static readonly float[] Mean = { .485f, .456f, .406f }, Std = { .229f, .224f, .225f };
    private readonly LocalOnnxSession _session;
    private readonly float[] _template = new float[3 * TemplateSize * TemplateSize];
    private readonly float[] _search = new float[3 * SearchSize * SearchSize];
    private readonly float[][] _inputs;
    private readonly long[][] _shapes;
    private readonly Vector2I _size;
    private readonly Rect2 _anchor;
    internal readonly record struct Candidate(Rect2 Bounds, float Score, float Rank);

    private FootageLearnedObject(string model, byte[] reference, Vector2I size, Rect2 anchor, CancellationToken token)
    {
        _size = size; _anchor = anchor;
        if (!ValidFrame(reference, size) || !anchor.Position.IsFinite() || !anchor.Size.IsFinite() ||
            anchor.Size.X < 6 || anchor.Size.Y < 6 || !new Rect2(Vector2.Zero, size).Encloses(anchor))
            throw new InvalidDataException("The learned object template must be a visible region of at least 6 × 6 pixels.");
        _session = new LocalOnnxSession(model, 2, "output1", "output2", "output3");
        try
        {
            int template = Array.FindIndex(_session.Inputs, input => input.Type == LocalOnnxSession.Float32 &&
                input.Dimensions is [1,3,128,128]);
            int search = Array.FindIndex(_session.Inputs, input => input.Type == LocalOnnxSession.Float32 &&
                input.Dimensions is [1,3,256,256]);
            if (template < 0 || search < 0 || template == search)
                throw new InvalidDataException("Use ViTTrack 2023sep with float32 template [1,3,128,128] and search [1,3,256,256].");
            _inputs = new float[2][]; _inputs[template] = _template; _inputs[search] = _search;
            _shapes = _session.Inputs.Select(input => input.Dimensions).ToArray();
            var crop = Crop(anchor.GetCenter(), 2 * MathF.Sqrt(anchor.Size.X * anchor.Size.Y));
            if (!Prepare(reference, size, crop, _template, TemplateSize, token))
                throw new InvalidDataException("The selected object template has no usable image variation.");
        }
        catch { _session.Dispose(); throw; }
    }

    private static bool ValidFrame(byte[] pixels, Vector2I size) =>
        size.X > 0 && size.Y > 0 && pixels.LongLength == (long)size.X * size.Y * 3;
    private static Rect2 Crop(Vector2 center, float side) =>
        new(center - Vector2.One * (side / 2), Vector2.One * side);

    // Bilinear resampling into two fixed CHW tensors. Zero-pad beyond
    // the footage without stretching the edge or allocating resized images.
    private static bool Prepare(byte[] pixels, Vector2I size, Rect2 crop, float[] output, int side, CancellationToken token)
    {
        int plane = side * side;
        double total = 0, square = 0; int visible = 0;
        for (int y = 0; y < side; y++)
        {
            if ((y & 15) == 0) token.ThrowIfCancellationRequested();
            for (int x = 0; x < side; x++)
            {
                var p = crop.Position + new Vector2((x + .5f) / side, (y + .5f) / side) * crop.Size - Vector2.One * .5f;
                bool inside = p.X >= -.5f && p.Y >= -.5f && p.X < size.X - .5f && p.Y < size.Y - .5f;
                int at = y * side + x;
                float luma = 0;
                p = p.Clamp(Vector2.Zero, (Vector2)size - Vector2.One);
                int sx = (int)p.X, sy = (int)p.Y, ex = Math.Min(size.X - 1, sx + 1), ey = Math.Min(size.Y - 1, sy + 1);
                for (int c = 0; c < 3; c++)
                {
                    // Match OpenCV Zoo's BGR blob preprocessing.
                    int channel = 2 - c;
                    float value = inside ? Mathf.Lerp(
                        Mathf.Lerp(pixels[(sy * size.X + sx) * 3 + channel], pixels[(sy * size.X + ex) * 3 + channel], p.X - sx),
                        Mathf.Lerp(pixels[(ey * size.X + sx) * 3 + channel], pixels[(ey * size.X + ex) * 3 + channel], p.X - sx),
                        p.Y - sy) / 255f : 0;
                    output[c * plane + at] = (value - Mean[c]) / Std[c];
                    luma += value / 3;
                }
                if (inside) { total += luma; square += luma * luma; visible++; }
            }
        }
        return visible >= plane / 16 && square / visible - Math.Pow(total / visible, 2) > .000025;
    }

    private static float Area(Rect2 bounds) => bounds.Size.X * bounds.Size.Y;
    internal static float IntersectionOverUnion(Rect2 a, Rect2 b)
    {
        var overlap = a.Intersection(b);
        float shared = overlap.HasArea() ? Area(overlap) : 0;
        return shared / Math.Max(.0001f, Area(a) + Area(b) - shared);
    }

    // Model outputs are score, size and center-offset maps on a 16x16
    // grid. Retain distinct peaks so an ambiguous second target cannot
    // disappear behind the first maximum.
    internal static Candidate[] Decode(float[] scores, float[] sizes, float[] offsets, Rect2 crop,
        Vector2I frameSize, Rect2 anchor, float minimum, bool wide)
    {
        if (scores.Length != Cells || sizes.Length != 2 * Cells || offsets.Length != 2 * Cells ||
            !crop.HasArea() || !crop.Position.IsFinite() || !crop.Size.IsFinite() ||
            !float.IsFinite(minimum) || minimum is <= 0 or > 1) return Array.Empty<Candidate>();
        var candidates = new List<Candidate>();
        var visibleFrame = new Rect2(Vector2.Zero, frameSize);
        for (int i = 0; i < Cells; i++)
        {
            float score = scores[i];
            if (!float.IsFinite(score) || score < minimum || score > 1) continue;
            int x = i % Grid, y = i / Grid;
            bool peak = true;
            for (int dy = -1; dy <= 1 && peak; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (x + dx < 0 || x + dx >= Grid || y + dy < 0 || y + dy >= Grid) continue;
                int j = (y + dy) * Grid + x + dx;
                if (scores[j] > score || scores[j] == score && j < i) { peak = false; break; }
            }
            if (!peak) continue;
            var offset = new Vector2(offsets[i], offsets[Cells + i]);
            var scale = new Vector2(sizes[i], sizes[Cells + i]);
            if (!offset.IsFinite() || !scale.IsFinite() || Math.Abs(offset.X) > 2 || Math.Abs(offset.Y) > 2 ||
                scale.X <= 0 || scale.Y <= 0 || scale.X > 1.25f || scale.Y > 1.25f) continue;
            var center = crop.Position + (new Vector2(x, y) + offset) / Grid * crop.Size;
            var extent = scale * crop.Size;
            var bounds = new Rect2(center - extent * .5f, extent);
            if (extent.X < 4 || extent.Y < 4 || !visibleFrame.HasPoint(center) ||
                Area(bounds.Intersection(visibleFrame)) < Area(bounds) * .60f) continue;
            float ratio = MathF.Sqrt(Area(bounds) / Math.Max(1, Area(anchor)));
            float aspect = (extent.X / extent.Y) / (anchor.Size.X / anchor.Size.Y);
            if (!float.IsFinite(ratio) || ratio is < .28f or > 3.5f || aspect is < .38f or > 2.65f) continue;
            // A mild center prior is useful locally; wide search compares
            // the raw response so tile boundaries do not bias identity.
            float hx = MathF.Sin(MathF.PI * (x + 1) / (Grid + 1));
            float hy = MathF.Sin(MathF.PI * (y + 1) / (Grid + 1));
            float rank = wide ? score : score * (.55f + .45f * hx * hx * hy * hy);
            candidates.Add(new Candidate(bounds, score, rank));
        }
        return candidates.OrderByDescending(c => c.Rank).Take(12).ToArray();
    }

    internal static Candidate? Select(IEnumerable<Candidate> source, float margin, out bool ambiguous)
    {
        ambiguous = false;
        var ordered = source.Where(c => c.Bounds.HasArea() && c.Bounds.Position.IsFinite() && c.Bounds.Size.IsFinite() &&
            float.IsFinite(c.Score) && float.IsFinite(c.Rank)).OrderByDescending(c => c.Rank).ToArray();
        if (ordered.Length == 0) return null;
        var best = ordered[0];
        foreach (var candidate in ordered.Skip(1))
        {
            if (IntersectionOverUnion(best.Bounds, candidate.Bounds) >= .35f) continue;
            float separation = Math.Min(best.Bounds.Size.X, best.Bounds.Size.Y) * .65f;
            if (best.Bounds.GetCenter().DistanceTo(candidate.Bounds.GetCenter()) < separation) continue;
            if (best.Rank - candidate.Rank <= margin || best.Score - candidate.Score <= margin)
            { ambiguous = true; return null; }
        }
        return best;
    }

    private Candidate[] Infer(byte[] pixels, Rect2 crop, float minimum, bool wide, CancellationToken token)
    {
        if (!Prepare(pixels, _size, crop, _search, SearchSize, token)) return Array.Empty<Candidate>();
        var outputs = _session.PredictInputOutputs(_inputs, _shapes, token);
        if (outputs.Length != 3 || outputs[0].Values.Length != Cells ||
            outputs[1].Values.Length != 2 * Cells || outputs[2].Values.Length != 2 * Cells ||
            outputs.Any(o => o.Dimensions.Length < 2 || o.Dimensions[^1] != Grid || o.Dimensions[^2] != Grid))
            throw new InvalidDataException("ViTTrack must return 16×16 score, size and offset maps.");
        return Decode(outputs[0].Values, outputs[1].Values, outputs[2].Values, crop, _size, _anchor, minimum, wide);
    }

    // At most sixteen additional inferences per sparse retry. The tile
    // count is bounded even for a tiny target in a high-resolution image.
    // If the budget cannot cover every region, rotate through tiles on
    // successive retries rather than silently claiming exhaustive search.
    private IEnumerable<Rect2> Tiles(float side, int retry)
    {
        int cols = Math.Clamp((int)Math.Ceiling(_size.X / (side * .65f)), 1, 32);
        int rows = Math.Clamp((int)Math.Ceiling(_size.Y / (side * .65f)), 1, 32);
        int count = cols * rows;
        int offset = (retry * 16) % count;
        for (int j = 0; j < Math.Min(count,16); j++)
        {
            int i = (offset + j) % count;
            var center = new Vector2((i % cols + .5f) * _size.X / cols, (i / cols + .5f) * _size.Y / rows);
            yield return Crop(center, side);
        }
    }

    internal static ObjectSample[] Track(string modelPath, IReadOnlyList<FootageTrackingDecode.TimedPixels> frames, int first,
        int direction, Rect2 region, Vector2I size, Model motion, double confidence, bool recover,
        CancellationToken token, double[] cuts)
    {
        if (first < 0 || first >= frames.Count || direction is not (1 or -1) ||
            !Enum.IsDefined(typeof(Model), motion) || !double.IsFinite(confidence))
            throw new ArgumentException("Choose a valid learned object tracking range and motion model.");
        token.ThrowIfCancellationRequested();
        var anchor = new Rect2(region.Position * (Vector2)size, region.Size * (Vector2)size);
        using var engine = new FootageLearnedObject(modelPath, frames[first].Pixels, size, anchor, token);
        var geometry = motion > Model.Scale ? new FootageLearnedGeometry(frames[first].Pixels, size, anchor, motion, token) : null;
        string method = geometry == null ? Method : GeometryMethod;
        double[] prior = {1,0,0,0,1,0,0,0,1};
        var last = anchor;
        double lastTime = frames[first].Seconds;
        Vector2 velocity = Vector2.Zero;
        int lost = 0, retry = 0;
        Rect2? pending = null;
        float minimum = Math.Clamp((float)confidence * .45f, .25f, .45f);
        var rows = new List<ObjectSample>
        {
            new(lastTime, new FootagePlanarSolver.Result(prior,geometry?.FeatureCount ?? 0,0),1,false,method)
        };
        for (int i = first + direction; i >= 0 && i < frames.Count; i += direction)
        {
            token.ThrowIfCancellationRequested();
            var frame = frames[i];
            if (!FootageShotCuts.SameShot(cuts, frames[first].Seconds, frame.Seconds)) break;
            if (!ValidFrame(frame.Pixels, size)) throw new InvalidDataException("Malformed RGB tracking frame.");
            if (lost > 0 && !recover) break;
            double dt = frame.Seconds - lastTime;
            float side = Math.Max(16, 4 * MathF.Sqrt(Area(last)));
            var predicted = last.GetCenter() + (velocity * (float)dt).LimitLength(side * .30f);
            predicted = predicted.Clamp(Vector2.Zero, (Vector2)size - Vector2.One);
            // Recheck the previous tentative wide match first, otherwise a
            // rotating tile search could lose a genuine return on the next frame.
            if (pending is { } tentative) predicted = tentative.GetCenter();
            var matches = engine.Infer(frame.Pixels, Crop(predicted, side), minimum, lost > 1, token).ToList();
            var accepted = Select(matches, lost > 1 ? .08f : .045f, out bool ambiguous);
            if (recover && lost >= 3 && lost % 4 == 3 && (accepted == null || ambiguous))
            {
                foreach (var tile in engine.Tiles(side, retry++))
                    matches.AddRange(engine.Infer(frame.Pixels, tile, Math.Max(.48f, minimum), true, token));
                // Compare like-for-like raw responses once wide search is used.
                accepted = Select(matches.Select(c => c with { Rank = c.Score }), .09f, out ambiguous);
            }
            bool newTentative = false;
            if (accepted is { } found && lost >= 2)
            {
                // A distant return needs two consecutive compatible
                // observations; the first remains explicitly unmeasured.
                if (pending is not { } previous || IntersectionOverUnion(previous, found.Bounds) < .25f)
                { pending = found.Bounds; accepted = null; ambiguous = true; newTentative = true; }
            }
            if (accepted is not { } candidate || ambiguous)
            {
                if (!newTentative) pending = null;
                lost++;
                rows.Add(new(frame.Seconds, null, 0, ambiguous, method));
                continue;
            }
            var center = candidate.Bounds.GetCenter();
            double factor = motion == Model.Scale ? Math.Sqrt(Area(candidate.Bounds) / Area(anchor)) : 1;
            if (!double.IsFinite(factor) || factor <= 0) { lost++; pending=null; rows.Add(new(frame.Seconds,null,0,true,method)); continue; }
            var original = anchor.GetCenter();
            double[] projection = { factor,0,center.X-factor*original.X,0,factor,center.Y-factor*original.Y,0,0,1 };
            FootagePlanarSolver.Result? measured = geometry == null
                ? new FootagePlanarSolver.Result(projection,0,0)
                : geometry.Estimate(frame.Pixels,candidate.Bounds,prior,confidence,token);
            // Detector boxes are location evidence, not measured rotation,
            // affine deformation or perspective. Never fabricate these terms.
            if (measured is not { } fit || FootagePlanarSolver.ProjectRegion(anchor, fit.Matrix).Length != 4)
            { lost++; pending=null; rows.Add(new(frame.Seconds,null,0,true,method)); continue; }
            prior = fit.Matrix;
            velocity = lost > 0 || Math.Abs(dt) <= 1e-6 ? Vector2.Zero :
                velocity.Lerp(((center - last.GetCenter()) / (float)dt).LimitLength(side * 10), .5f);
            last = candidate.Bounds; lastTime = frame.Seconds; lost = 0; pending = null;
            double quality = geometry == null ? candidate.Score : Math.Min(candidate.Score, (double)fit.Inliers / geometry.FeatureCount);
            rows.Add(new(frame.Seconds, fit, quality,false,method));
        }
        return rows.ToArray();
    }

    public void Dispose() => _session.Dispose();
}
