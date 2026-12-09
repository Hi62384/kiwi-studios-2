using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

internal static class CompositeRotoMotion
{
    private readonly record struct Flow(Vector2 Point, Vector2 Offset, float Quality);

    internal static CompositeRoto.PathPose? Follow(FootageLumaFrame before, FootageLumaFrame next,
        CompositeRoto.PathPose shape, int search, CancellationToken cancel = default)
    {
        if (before.Width != next.Width || before.Height != next.Height ||
            shape.Points.Length < (shape.Closed ? 3 : 2) || shape.Points.Length > 64 || shape.Points.Any(point => !point.IsFinite()) ||
            shape.In.Length != shape.Points.Length || shape.Out.Length != shape.Points.Length ||
            !float.IsFinite(shape.StrokeWidth) || !float.IsFinite(shape.Feather) || !float.IsFinite(shape.Offset) ||
            shape.In.Any(point => !point.IsFinite()) || shape.Out.Any(point => !point.IsFinite())) return null;
        search = Math.Clamp(search, 1, 128);
        var extent = new Vector2(before.Width, before.Height);
        var outline = CompositeRoto.Outline(shape).Select(point => point * extent).ToArray();
        var points = shape.Points.Select(point => point * extent).ToArray();
        var low = outline.Aggregate((a, b) => a.Min(b)).Floor();
        var high = outline.Aggregate((a, b) => a.Max(b)).Ceil();
        float strokeSupport = (shape.StrokeWidth / 2 + shape.Feather + Math.Max(0, shape.Offset)) * Math.Min(extent.X, extent.Y);
        var region = new Rect2I((Vector2I)low, (Vector2I)(high - low)).Grow(shape.Closed ? 3 : Math.Max(8, Mathf.CeilToInt(strokeSupport)));
        if (region.Size.X < 8 || region.Size.Y < 8) return null;
        // Filter candidates before nonmaximum spacing: background corners
        // outside a concave shape must not suppress useful interior features.
        var features = FootagePointTracker.Detect(before, 48, region, cancel,
            ScanlineFilter(outline, shape.Closed, Math.Max(6, strokeSupport)));
        var samples = new List<Flow>();
        foreach (var point in features)
        {
            cancel.ThrowIfCancellationRequested();
            var result = FootagePointTracker.Track(before, next, point, point, 6, search, .79, cancel);
            // Track already includes a reverse consistency check.
            if (result.Found && result.Position.IsFinite()) samples.Add(new Flow(point, result.Position - point, (float)result.Quality));
        }
        if (samples.Count < Math.Max(3, features.Length / 3)) return null;

        float support = Math.Max(12, Math.Min(region.Size.X, region.Size.Y) * .65f);
        var anchors = new Vector2[points.Length];
        var incoming = new Vector2[points.Length];
        var outgoing = new Vector2[points.Length];
        for (int i = 0; i < anchors.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var point = points[i];
            var nearby = samples.Where(sample => point.DistanceSquaredTo(sample.Point) <= support * support)
                .OrderBy(sample => point.DistanceSquaredTo(sample.Point)).Take(6).ToArray();
            // Do not extrapolate a contour from unrelated features on the far
            // side of the subject when its own neighborhood is occluded.
            if (nearby.Length == 0) return null;
            float Median(float[] values)
            {
                Array.Sort(values);
                int middle = values.Length / 2;
                return values.Length % 2 == 0 ? (values[middle - 1] + values[middle]) * .5f : values[middle];
            }
            var center = new Vector2(Median(nearby.Select(flow => flow.Offset.X).ToArray()),
                Median(nearby.Select(flow => flow.Offset.Y).ToArray()));
            float deviation = Median(nearby.Select(flow => flow.Offset.DistanceTo(center)).ToArray());
            float outlierLimit = Math.Max(2f, deviation * 2.5f);
            Vector2 mean = Vector2.Zero;
            float weight = 0;
            foreach (var flow in nearby)
            {
                if (flow.Offset.DistanceTo(center) > outlierLimit) continue;
                float proximity = point.DistanceTo(flow.Point);
                float influence = flow.Quality / (9 + proximity * proximity);
                mean += flow.Offset * influence;
                weight += influence;
            }
            if (weight <= 1e-8) return null;
            var estimate = mean / weight;
            var local = FootagePointTracker.Track(before, next, point, point + estimate, 6,
                Math.Min(search, 8), .85, cancel);
            bool agrees = local.Found && (local.Position - point - estimate).Length() <= Math.Max(3, search * .35f);
            anchors[i] = agrees ? local.Position : point + estimate;
        }
        for (int i = 0; i < anchors.Length; i++)
        {
            int prior = shape.Closed ? (i + anchors.Length - 1) % anchors.Length : Math.Max(0, i - 1);
            int nextPoint = shape.Closed ? (i + 1) % anchors.Length : Math.Min(anchors.Length - 1, i + 1);
            incoming[i] = TransformHandle(shape.In[i], points[prior] - points[i], anchors[prior] - anchors[i]);
            outgoing[i] = TransformHandle(shape.Out[i], points[nextPoint] - points[i], anchors[nextPoint] - anchors[i]);
        }
        return shape with { Points = anchors.Select(point => point / extent).ToArray(), In = incoming, Out = outgoing };

        Vector2 TransformHandle(Vector2 handle, Vector2 from, Vector2 to)
        {
            if (from.LengthSquared() < 1e-6 || to.LengthSquared() < 1e-6) return handle;
            float scale = Mathf.Clamp(to.Length() / from.Length(), .5f, 2);
            return (handle * extent).Rotated(from.AngleTo(to)) * scale / extent;
        }
    }

    private static Func<Vector2, bool> ScanlineFilter(Vector2[] path, bool closed, float radius)
    {
        float lastY = float.NaN;
        var intersections = new List<float>();
        var edges = new List<(Vector2 Start, Vector2 Segment)>();
        return point =>
        {
            if (point.Y != lastY)
            {
                lastY = point.Y; intersections.Clear(); edges.Clear();
                int count = closed ? path.Length : path.Length - 1;
                for (int i = 0; i < count; i++)
                {
                    Vector2 start = path[i], end = path[(i + 1) % path.Length];
                    if (closed)
                    {
                        if ((start.Y > point.Y) != (end.Y > point.Y))
                            intersections.Add(start.X + (point.Y - start.Y) * (end.X - start.X) / (end.Y - start.Y));
                    }
                    else if (point.Y >= Math.Min(start.Y, end.Y) - radius && point.Y <= Math.Max(start.Y, end.Y) + radius)
                        edges.Add((start, end - start));
                }
                if (closed) intersections.Sort();
            }
            if (closed)
            {
                int low = 0, high = intersections.Count;
                while (low < high) { int mid = low + (high - low) / 2; if (intersections[mid] <= point.X) low = mid + 1; else high = mid; }
                return ((intersections.Count - low) & 1) != 0;
            }
            float radiusSquared = radius * radius;
            foreach (var edge in edges)
            {
                float endX = edge.Start.X + edge.Segment.X;
                if (point.X < Math.Min(edge.Start.X, endX) - radius || point.X > Math.Max(edge.Start.X, endX) + radius) continue;
                float t = Math.Clamp((point - edge.Start).Dot(edge.Segment) / Math.Max(1e-6f, edge.Segment.LengthSquared()), 0, 1);
                if (point.DistanceSquaredTo(edge.Start + edge.Segment * t) <= radiusSquared) return true;
            }
            return false;
        };
    }

}
