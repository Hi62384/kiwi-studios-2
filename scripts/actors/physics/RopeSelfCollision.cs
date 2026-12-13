using Godot;
using System;

internal static class RopeSelfCollision
{
    internal static void Project(Vector3[] points, Vector3[] previous, bool[] pinned, float radius, float linkLength)
    {
        if (points.Length < 4 || previous.Length != points.Length || pinned.Length != points.Length ||
            !float.IsFinite(radius) || !float.IsFinite(linkLength) || linkLength <= 0) return;
        float diameter = Math.Clamp(radius, .002f, 10f) * 2;
        int skip = (int)Math.Clamp(Math.Ceiling(diameter / Math.Max(.0001f, linkLength)), 1, points.Length);
        var extent = Vector3.One * diameter;
        // Native timeline ropes have at most 96 points. Reuse the cloth
        // segment solver and test swept AABBs, not just the final sample.
        // No allocations or substep-sized temporary arrays are required.
        for (int a = 0; a < points.Length - 1; a++)
        {
            int b = a + 1;
            if (!previous[a].IsFinite() || !previous[b].IsFinite()) continue;
            for (int c = b + skip; c < points.Length - 1; c++)
            {
                int d = c + 1;
                if (pinned[a] && pinned[b] && pinned[c] && pinned[d] ||
                    !points[a].IsFinite() || !points[b].IsFinite() ||
                    !points[c].IsFinite() || !points[d].IsFinite() ||
                    !previous[c].IsFinite() || !previous[d].IsFinite())
                    continue;
                var low = points[a].Min(points[b]).Min(previous[a]).Min(previous[b]) - extent;
                var high = points[a].Max(points[b]).Max(previous[a]).Max(previous[b]) + extent;
                var otherLow = points[c].Min(points[d]).Min(previous[c]).Min(previous[d]);
                var otherHigh = points[c].Max(points[d]).Max(previous[c]).Max(previous[d]);
                if (otherHigh.X < low.X || otherHigh.Y < low.Y || otherHigh.Z < low.Z ||
                    otherLow.X > high.X || otherLow.Y > high.Y || otherLow.Z > high.Z)
                    continue;
                ClothEdgeCollision.SolvePair(a, b, c, d, points, previous, pinned, diameter);
            }
        }
    }

    internal static void ClosestParameters(Vector3 offset, Vector3 first, Vector3 second, out float t, out float u)
    {
        const float epsilon = .00000001f;
        float firstSquared = first.LengthSquared(), secondSquared = second.LengthSquared();
        float firstDot = first.Dot(offset), secondDot = second.Dot(offset);
        t = 0;
        u = 0;
        if (firstSquared <= epsilon)
        {
            if (secondSquared > epsilon)
                u = Math.Clamp(secondDot / secondSquared, 0, 1);
            return;
        }
        if (secondSquared <= epsilon)
        {
            t = Math.Clamp(-firstDot / firstSquared, 0, 1);
            return;
        }
        float cross = first.Dot(second);
        float denominator = firstSquared * secondSquared - cross * cross;
        if (denominator > firstSquared * secondSquared * .000001f)
            t = Math.Clamp((cross * secondDot - firstDot * secondSquared) / denominator, 0, 1);
        u = (cross * t + secondDot) / secondSquared;
        if (u < 0 || u > 1)
        {
            u = Math.Clamp(u, 0, 1);
            t = Math.Clamp((cross * u - firstDot) / firstSquared, 0, 1);
        }
    }
}
