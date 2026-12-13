using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Immutable managed snapshot of a single explicitly selected object track.
// Workers never access live tracking Resources or silently change subjects.
internal sealed class CompositeSubjectTrackGuide
{
    internal const string LegacyId = "@legacy";
    internal const string TrackIdProperty = "painted_matte_subject_track";
    internal const string MissingProperty = "painted_matte_missing_track_frames";
    private readonly record struct Observation(double Time, Rect2 Region);
    private readonly Observation[] _observations;
    private readonly double[] _cuts;
    private readonly double _tolerance;
    private readonly float _padding;
    internal string Id { get; }
    internal string Name { get; }

    private CompositeSubjectTrackGuide(string id, string name, Observation[] observations,
        double[] cuts, double tolerance, float padding)
    {
        Id = id; Name = name; _observations = observations; _cuts = cuts;
        _tolerance = tolerance; _padding = padding;
    }

    internal static CompositeSubjectTrackGuide Capture(MotionTrackingDocument tracking, string id,
        string source, double fps, float padding, double[] extraCuts)
    {
        if (!CompositeFootageRelink.SameSource(tracking.footage, source))
            throw new InvalidOperationException("The subject track belongs to different footage.");
        if (string.IsNullOrEmpty(id) || !double.IsFinite(fps) || fps <= 0 || !float.IsFinite(padding))
            throw new ArgumentException("Choose a valid subject track and analysis margin.");
        var selected = id == LegacyId ? null : tracking.ObjectTrack(id);
        if (selected == null && (id != LegacyId || tracking.object_tracks.Count != 0))
            throw new InvalidOperationException("The chosen object track no longer exists.");
        var region = selected?.region ?? tracking.object_region;
        var samples = selected?.samples ?? tracking.object_samples;
        if (!region.HasArea() || samples.Count == 0)
            throw new InvalidOperationException("Track the subject before generating its matte.");
        if (samples.Count > 65536)
            throw new InvalidOperationException("This subject track exceeds the bounded analysis index. Split it into shorter tracks.");
        var observations = new List<Observation>(samples.Count);
        foreach (var row in samples)
        {
            double at = row.GetValueOrDefault("time", double.NaN).AsDouble();
            if (!double.IsFinite(at) || at < 0) continue;
            Rect2 bounds = default;
            if (row.GetValueOrDefault("valid", false).AsBool() &&
                !row.GetValueOrDefault("identity_uncertain", false).AsBool())
            {
                var matrix = row.GetValueOrDefault("matrix", Array.Empty<double>()).AsFloat64Array();
                var corners = FootagePlanarSolver.ProjectRegion(region, matrix);
                if (corners.Length == 4)
                {
                    var min = corners[0]; var max = min;
                    foreach (var corner in corners) { min = min.Min(corner); max = max.Max(corner); }
                    var extent = max - min;
                    if (extent.IsFinite() && extent.X > 0 && extent.Y > 0)
                        bounds = new Rect2(min, extent);
                }
            }
            observations.Add(new Observation(at, bounds));
        }
        observations.Sort((a, b) => a.Time.CompareTo(b.Time));
        // Duplicate observations are ambiguous. Do not choose one by sort order.
        for (int i = 1; i < observations.Count; i++)
            if (Math.Abs(observations[i].Time - observations[i - 1].Time) <= .000001)
                throw new InvalidOperationException("The subject track contains duplicate observation times.");
        if (!observations.Any(o => o.Region.HasArea()))
            throw new InvalidOperationException("The chosen object track has no reliable observations.");
        var cuts = tracking.shot_cuts.Concat(extraCuts).Where(c => double.IsFinite(c) && c > 0)
            .Distinct().OrderBy(c => c).ToArray();
        return new CompositeSubjectTrackGuide(id, selected?.title ?? "Legacy object", observations.ToArray(), cuts,
            1.1 / Math.Clamp(fps, 1, 240), Math.Clamp(padding, 0, .5f));
    }

    internal bool Matches(CompositeSubjectTrackGuide other) =>
        Id == other.Id && Name == other.Name && _padding == other._padding && _tolerance == other._tolerance &&
        _observations.SequenceEqual(other._observations) && _cuts.SequenceEqual(other._cuts);

    internal Rect2I RegionAt(double at, Vector2I size)
    {
        if (!double.IsFinite(at) || size.X < 2 || size.Y < 2) return default;
        int lo = 0, hi = _observations.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_observations[mid].Time <= at + .000001) lo = mid + 1; else hi = mid;
        }
        if (lo == 0) return default;
        var observation = _observations[lo - 1];
        if (!observation.Region.HasArea() || at - observation.Time > _tolerance + .000001 ||
            !FootageShotCuts.SameShot(_cuts, observation.Time, at)) return default;
        var bounds = observation.Region;
        // Pad by a fraction of the tracked bounds, not the entire screen.
        var margin = bounds.Size * _padding;
        var minimum = (bounds.Position - margin).Clamp(Vector2.Zero, Vector2.One);
        var maximum = (bounds.End + margin).Clamp(Vector2.Zero, Vector2.One);
        if (!minimum.IsFinite() || !maximum.IsFinite()) return default;
        var first = new Vector2I((int)Math.Floor(minimum.X * size.X), (int)Math.Floor(minimum.Y * size.Y));
        var last = new Vector2I((int)Math.Ceiling(maximum.X * size.X), (int)Math.Ceiling(maximum.Y * size.Y));
        var result = new Rect2I(first, last - first);
        return result.Size.X >= 2 && result.Size.Y >= 2 ? result : default;
    }

    internal static byte[] Crop(byte[] rgba, Vector2I size, Rect2I region)
    {
        if ((long)size.X * size.Y * 4 != rgba.LongLength || !region.HasArea() ||
            region.Position.X < 0 || region.Position.Y < 0 || region.End.X > size.X || region.End.Y > size.Y)
            throw new ArgumentException("Invalid subject analysis crop.");
        if (region.Position == Vector2I.Zero && region.Size == size) return rgba;
        var crop = new byte[checked(region.Size.X * region.Size.Y * 4)];
        for (int y = 0; y < region.Size.Y; y++)
            System.Buffer.BlockCopy(rgba, ((region.Position.Y + y) * size.X + region.Position.X) * 4,
                crop, y * region.Size.X * 4, region.Size.X * 4);
        return crop;
    }
}
