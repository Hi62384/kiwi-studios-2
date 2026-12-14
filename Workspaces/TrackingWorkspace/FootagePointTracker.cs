using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

internal sealed record FootageLumaFrame(int Width, int Height, byte[] Pixels)
{
    private static readonly ConditionalWeakTable<FootageLumaFrame, FootageLumaFrame> HalfResolution = new();

    public bool IsValid => Width > 0 && Height > 0 && Pixels != null &&
        (long)Width * Height == Pixels.LongLength;

    public byte Read(int x, int y) => Pixels[y * Width + x];

    public FootageLumaFrame Downsample() => HalfResolution.GetValue(this, static frame => frame.MakeHalfResolution());

    private FootageLumaFrame MakeHalfResolution()
    {
        int width = Width / 2, height = Height / 2;
        var pixels = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                pixels[y * width + x] = (byte)((Read(x * 2, y * 2) + Read(x * 2 + 1, y * 2)
                    + Read(x * 2, y * 2 + 1) + Read(x * 2 + 1, y * 2 + 1) + 2) / 4);
        return new FootageLumaFrame(width, height, pixels);
    }
}

internal static class FootagePointTracker
{
    internal readonly record struct Match(Vector2 Position, double Quality, double ReprojectionError, bool Found);
    private readonly record struct Template(float[] Centered, int Radius, double InverseEnergy);
    private static readonly float[] RecoveryScales = { .84f, 1.19f, .72f, 1.39f };
    private static readonly float[] RecoveryAngles = { -15, 15, -30, 30, -45, 45 };

    public static Match Track(FootageLumaFrame before, FootageLumaFrame next, Vector2 position, Vector2 prediction,
        int patchRadius, int searchRadius, double minimumQuality, CancellationToken cancellation = default,
        bool adaptScale = false, bool adaptRotation = false, float priorScale = 1, float priorAngle = 0)
    {
        if (!float.IsFinite(priorScale) || priorScale is < .5f or > 2f || !float.IsFinite(priorAngle) ||
            !before.IsValid || !next.IsValid || !position.IsFinite() || !prediction.IsFinite() ||
            !double.IsFinite(minimumQuality) || minimumQuality <= 0 || minimumQuality > 1 ||
            before.Width != next.Width || before.Height != next.Height)
            return new Match(position, 0, double.PositiveInfinity, false);

        int minimumDimension = Math.Min(before.Width, before.Height);
        if (minimumDimension < 11) return new Match(position, 0, double.PositiveInfinity, false);
        patchRadius = Math.Clamp(patchRadius, 3, Math.Min(48, (minimumDimension - 3) / 2));
        searchRadius = Math.Clamp(searchRadius, 2, 192);
        var a = Pyramid(before, patchRadius, searchRadius);
        var b = Pyramid(next, patchRadius, searchRadius);
        Match Verify(float scale, float angle)
        {
            var candidate = Search(a, b, position, prediction, patchRadius, searchRadius, cancellation, scale, angle);
            if (candidate.Quality < minimumQuality)
                return new Match(candidate.Position, candidate.Quality, double.PositiveInfinity, false);
            int reverseRadius = Math.Max(3, Mathf.RoundToInt(patchRadius * scale));
            var reverse = Search(b, a, candidate.Position, position, reverseRadius, Math.Min(searchRadius, 12),
                cancellation, 1 / scale, -angle);
            double error = reverse.Position.DistanceTo(position);
            return new Match(candidate.Position, Math.Min(candidate.Quality, reverse.Quality), error,
                reverse.Quality >= minimumQuality && error <= 1.5);
        }

        var match = Verify(priorScale, priorAngle);
        void TryGeometry(float scale, float angle)
        {
            var alternate = Verify(scale, angle);
            if (alternate.Found && (!match.Found || alternate.Quality > match.Quality + .01))
                match = alternate;
        }

        if (match.Found && match.Quality >= .985) return match;
        if (priorScale != 1 || priorAngle != 0) TryGeometry(1, 0);
        if (adaptScale)
            foreach (float scale in RecoveryScales)
                TryGeometry(Math.Clamp(priorScale * scale, .5f, 2f), priorAngle);
        if (adaptRotation && (!match.Found || match.Quality < .985))
            foreach (float angle in RecoveryAngles)
                TryGeometry(priorScale, priorAngle + Mathf.DegToRad(angle));
        if (adaptScale && adaptRotation && (!match.Found || match.Quality < .94))
        {
            foreach (float angle in RecoveryAngles)
            {
                foreach (float scale in RecoveryScales)
                {
                    TryGeometry(Math.Clamp(priorScale * scale, .5f, 2f), priorAngle + Mathf.DegToRad(angle));
                    if (match.Found && match.Quality >= .97) return match;
                }
            }
        }
        return match;
    }

    private static FootageLumaFrame[] Pyramid(FootageLumaFrame frame, int patchRadius, int searchRadius)
    {
        var levels = new List<FootageLumaFrame> { frame };
        int factor = 1;
        while (searchRadius / factor > 12 && patchRadius / factor >= 6 && levels.Count < 4
            && Math.Min(levels[^1].Width, levels[^1].Height) >= 24)
        {
            levels.Add(levels[^1].Downsample());
            factor *= 2;
        }
        return levels.ToArray();
    }

    private static (Vector2 Position, double Quality) Search(FootageLumaFrame[] references, FootageLumaFrame[] frames,
        Vector2 position, Vector2 prediction, int patchRadius, int searchRadius, CancellationToken cancellation,
        float scale, float angle)
    {
        Vector2 best = prediction;
        double bestScore = -1;
        for (int level = references.Length - 1; level >= 0; level--)
        {
            cancellation.ThrowIfCancellationRequested();
            int factor = 1 << level;
            int radius = Math.Max(3, patchRadius / factor);
            var reference = references[level];
            var frame = frames[level];
            int targetRadius = Math.Max(3, Mathf.RoundToInt(radius * scale));
            var template = MakeTemplate(reference, position / factor, targetRadius, 1 / scale, -angle);
            if (template is not { } pattern)
            {
                if (level == 0) return (prediction, 0);
                continue;
            }

            var center = best / factor;
            int search = level == references.Length - 1 ? Math.Max(2, Mathf.CeilToInt((float)searchRadius / factor)) : 3;
            var middle = new Vector2I(Mathf.RoundToInt(center.X), Mathf.RoundToInt(center.Y));
            int minX = Math.Max(targetRadius + 1, middle.X - search), maxX = Math.Min(frame.Width - targetRadius - 2, middle.X + search);
            int minY = Math.Max(targetRadius + 1, middle.Y - search), maxY = Math.Min(frame.Height - targetRadius - 2, middle.Y + search);
            bestScore = -1;
            double bestRank = double.NegativeInfinity;
            int bestX = middle.X, bestY = middle.Y;
            for (int y = minY; y <= maxY; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = minX; x <= maxX; x++)
                {
                    double score = Correlation(frame, pattern, x, y);
                    double rank = score - new Vector2(x, y).DistanceSquaredTo(center) * .000002;
                    if (rank <= bestRank) continue;
                    bestRank = rank;
                    bestScore = score;
                    bestX = x;
                    bestY = y;
                }
            }
            if (double.IsNegativeInfinity(bestRank)) return (prediction, 0);
            best = new Vector2(bestX, bestY) * factor;
            if (level == 0)
            {
                double left = Correlation(frame, pattern, bestX - 1, bestY);
                double right = Correlation(frame, pattern, bestX + 1, bestY);
                double top = Correlation(frame, pattern, bestX, bestY - 1);
                double bottom = Correlation(frame, pattern, bestX, bestY + 1);
                best += new Vector2(Peak(left, bestScore, right), Peak(top, bestScore, bottom));
            }
        }
        return (best, Math.Clamp(bestScore, 0, 1));
    }

    private static float Peak(double before, double peak, double after)
    {
        double curvature = before - 2 * peak + after;
        return curvature >= -.000001 ? 0 : (float)Math.Clamp(.5 * (before - after) / curvature, -.55, .55);
    }

    private static Template? MakeTemplate(FootageLumaFrame frame, Vector2 center, int radius, float samplingStep, float angle)
    {
        float cosine = Mathf.Cos(angle) * samplingStep, sine = Mathf.Sin(angle) * samplingStep;
        float support = radius * (Math.Abs(cosine) + Math.Abs(sine));
        if (center.X < support || center.Y < support || center.X >= frame.Width - support - 1 || center.Y >= frame.Height - support - 1)
            return null;
        int width = radius * 2 + 1;
        var values = new float[width * width];
        int index = 0;
        double total = 0;
        for (int y = -radius; y <= radius; y++)
            for (int x = -radius; x <= radius; x++)
            {
                float sourceX = center.X + x * cosine - y * sine;
                float sourceY = center.Y + x * sine + y * cosine;
                int left = (int)sourceX, topRow = (int)sourceY;
                float fx = sourceX - left, fy = sourceY - topRow;
                float top = Mathf.Lerp(frame.Read(left, topRow), frame.Read(left + 1, topRow), fx);
                float bottom = Mathf.Lerp(frame.Read(left, topRow + 1), frame.Read(left + 1, topRow + 1), fx);
                float value = Mathf.Lerp(top, bottom, fy);
                values[index++] = value;
                total += value;
            }

        double energy = 0;
        float mean = (float)(total / values.Length);
        for (int i = 0; i < values.Length; i++)
        {
            values[i] -= mean;
            energy += values[i] * values[i];
        }
        return energy > values.Length * 4 ? new Template(values, radius, 1 / Math.Sqrt(energy)) : null;
    }

    private static double Correlation(FootageLumaFrame frame, Template patch, int x, int y)
    {
        int radius = patch.Radius;
        double sum = 0, squares = 0, cross = 0;
        int sample = 0;
        for (int row = y - radius; row <= y + radius; row++)
        {
            int start = row * frame.Width + x - radius;
            for (int i = 0; i <= radius * 2; i++)
            {
                int value = frame.Pixels[start + i];
                sum += value;
                squares += value * value;
                cross += value * patch.Centered[sample++];
            }
        }
        double variance = squares - sum * sum / sample;
        return variance > sample * 4 ? cross * patch.InverseEnergy / Math.Sqrt(variance) : -1;
    }

    public static Vector2[] Detect(FootageLumaFrame frame, int limit, Rect2I? region = null,
        CancellationToken cancellation = default, Func<Vector2, bool>? accept = null)
    {
        if (!frame.IsValid || frame.Width < 11 || frame.Height < 11 || limit <= 0) return Array.Empty<Vector2>();
        var search = (region ?? new Rect2I(0, 0, frame.Width, frame.Height))
            .Intersection(new Rect2I(5, 5, frame.Width - 10, frame.Height - 10));
        if (search.Size.X <= 0 || search.Size.Y <= 0) return Array.Empty<Vector2>();
        float spacing = region.HasValue ? Math.Max(4, Math.Min(search.Size.X, search.Size.Y) / 7f)
            : Math.Max(10, Math.Min(frame.Width, frame.Height) / 12f);
        // Keep the best response in each small cell. Retaining every strong
        // pixel makes high-resolution textured footage allocate millions of
        // candidates even though almost all are rejected by spacing below.
        float cellSize = Math.Max(2, spacing * .5f);
        var cells = new Dictionary<Vector2I, (double Score, Vector2 Point)>();
        for (int y = search.Position.Y; y < search.End.Y; y += 2)
        {
            cancellation.ThrowIfCancellationRequested();
            for (int x = search.Position.X; x < search.End.X; x += 2)
            {
                // Restrict the scan before choosing a cell winner; otherwise
                // a stronger feature outside a mask can hide one inside it.
                if (accept != null && !accept(new Vector2(x, y))) continue;
                double xx = 0, yy = 0, xy = 0;
                for (int j = -2; j <= 2; j++)
                    for (int i = -2; i <= 2; i++)
                    {
                        int gx = frame.Read(x + i + 1, y + j) - frame.Read(x + i - 1, y + j);
                        int gy = frame.Read(x + i, y + j + 1) - frame.Read(x + i, y + j - 1);
                        xx += gx * gx;
                        yy += gy * gy;
                        xy += gx * gy;
                    }
                double score = (xx + yy - Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy)) * .5 / 25;
                if (score <= 50) continue;
                var cell = new Vector2I((int)((x - search.Position.X) / cellSize),
                    (int)((y - search.Position.Y) / cellSize));
                if (!cells.TryGetValue(cell, out var previous) || score > previous.Score)
                    cells[cell] = (score, new Vector2(x, y));
            }
        }
        var candidates = new List<(double Score, Vector2 Point)>(cells.Values);
        candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
        var chosen = new List<Vector2>();
        foreach (var (_, point) in candidates)
        {
            if (chosen.Count >= Math.Clamp(limit, 1, 80)) break;
            if (!chosen.Exists(other => other.DistanceSquaredTo(point) < spacing * spacing)) chosen.Add(point);
        }
        return chosen.ToArray();
    }
}
