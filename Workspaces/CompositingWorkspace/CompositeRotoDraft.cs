using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal static class CompositeRotoDraft
{
    private const int MaximumPoints = 64;

    internal static Vector2[] Simplify(IReadOnlyList<Vector2> points, bool closed)
    {
        if (points.Count <= 3) return points.ToArray();
        var contour = points.ToList();
        int split = -1;
        int third = -1;
        if (closed)
        {
            // Split a loop into two arcs so its coincident endpoints are never simplified as a single line.
            split = Farthest(contour, 0, contour.Count - 1, contour[0], contour[0]).Index;
            third = Farthest(contour, 0, contour.Count - 1, contour[0], contour[split]).Index;
            contour.Add(contour[0]);
        }

        for (float tolerance = 1.5f; ; tolerance *= 1.5f)
        {
            var kept = new bool[contour.Count];
            kept[0] = kept[^1] = true;
            var pending = new Stack<(int First, int Last)>();
            if (closed)
            {
                kept[split] = kept[third] = true;
                int first = Math.Min(split, third), second = Math.Max(split, third);
                pending.Push((0, first));
                pending.Push((first, second));
                pending.Push((second, contour.Count - 1));
            }
            else pending.Push((0, contour.Count - 1));

            while (pending.TryPop(out var arc))
            {
                if (arc.Last - arc.First < 2) continue;
                var farthest = Farthest(contour, arc.First + 1, arc.Last - 1, contour[arc.First], contour[arc.Last]);
                if (farthest.Distance <= tolerance * tolerance) continue;
                kept[farthest.Index] = true;
                pending.Push((arc.First, farthest.Index));
                pending.Push((farthest.Index, arc.Last));
            }
            var result = points.Where((_, index) => kept[index]).ToArray();
            if (result.Length <= MaximumPoints) return result;
        }
    }

    private static (int Index, float Distance) Farthest(IReadOnlyList<Vector2> points, int first, int last, Vector2 a, Vector2 b)
    {
        var axis = b - a;
        float extent = axis.LengthSquared();
        int index = first;
        float distance = -1;
        for (int i = first; i <= last; i++)
        {
            var offset = points[i] - a;
            float position = extent > 0 ? Math.Clamp(offset.Dot(axis) / extent, 0, 1) : 0;
            float candidate = (offset - axis * position).LengthSquared();
            if (candidate <= distance) continue;
            index = i;
            distance = candidate;
        }
        return (index, distance);
    }

    internal static CompositeRoto.PathPose Smooth(CompositeRoto.PathPose pose, Vector2 extent)
    {
        if (extent.X <= 0 || extent.Y <= 0) return pose;
        int count = pose.Points.Length;
        var modes = new int[count];
        var incoming = new Vector2[count];
        var outgoing = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            var point = pose.Points[i];
            var prior = (point - pose.Points[(i + count - 1) % count]) * extent;
            var next = (pose.Points[(i + 1) % count] - point) * extent;
            if (prior.IsZeroApprox() || next.IsZeroApprox() || prior.Normalized().Dot(next.Normalized()) < .72f) continue;
            var direction = (prior.Normalized() + next.Normalized()).Normalized() / extent;
            float magnitude = Math.Min(prior.Length(), next.Length()) / 3;
            incoming[i] = -direction * magnitude;
            outgoing[i] = direction * magnitude;
            modes[i] = (int)CompositeRoto.Tangents.Smooth;
        }
        return pose with { In = incoming, Out = outgoing, PointModes = modes };
    }
}
