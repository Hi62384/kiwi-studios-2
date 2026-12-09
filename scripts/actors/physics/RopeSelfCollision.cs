using Godot;
using System;

internal static class RopeSelfCollision
{
    internal static void Project(Vector3[] points, Vector3[] previous, bool[] pinned, float radius, float linkLength)
    {
        float diameter = Math.Clamp(radius, .002f, 10f) * 2;
        float diameterSquared = diameter * diameter;
        int skip = (int)Math.Clamp(Math.Ceiling(diameter / Math.Max(.0001f, linkLength)), 1, points.Length);
        for (int a = 0; a < points.Length - 1; a++)
        {
            int b = a + 1;
            for (int c = b + skip; c < points.Length - 1; c++)
            {
                int d = c + 1;
                if (pinned[a] && pinned[b] && pinned[c] && pinned[d])
                    continue;
                var start = points[a];
                var end = points[b];
                var otherStart = points[c];
                var otherEnd = points[d];
                var extent = Vector3.One * diameter;
                var low = start.Min(end) - extent;
                var high = start.Max(end) + extent;
                var otherLow = otherStart.Min(otherEnd);
                var otherHigh = otherStart.Max(otherEnd);
                if (otherHigh.X < low.X || otherHigh.Y < low.Y || otherHigh.Z < low.Z ||
                    otherLow.X > high.X || otherLow.Y > high.Y || otherLow.Z > high.Z)
                    continue;

                var firstEdge = end - start;
                var secondEdge = otherEnd - otherStart;
                ClosestParameters(start - otherStart, firstEdge, secondEdge, out float t, out float u);
                Vector3 delta = start.Lerp(end, t) - otherStart.Lerp(otherEnd, u);
                float distanceSquared = delta.LengthSquared();
                if (distanceSquared >= diameterSquared)
                    continue;
                float distance = Mathf.Sqrt(distanceSquared);
                Vector3 normal = distance > .000001f ? delta / distance
                    : (previous[a].Lerp(previous[b], t) - previous[c].Lerp(previous[d], u)).Normalized();
                if (normal.IsZeroApprox())
                    normal = firstEdge.Cross(secondEdge).Normalized();
                if (normal.IsZeroApprox())
                    normal = firstEdge.Cross(Math.Abs(firstEdge.Normalized().Dot(Vector3.Up)) < .9f
                        ? Vector3.Up : Vector3.Right).Normalized();
                if (normal.IsZeroApprox())
                    normal = Vector3.Right;

                float wa = pinned[a] ? 0 : 1 - t, wb = pinned[b] ? 0 : t;
                float wc = pinned[c] ? 0 : 1 - u, wd = pinned[d] ? 0 : u;
                float denominator = wa * wa + wb * wb + wc * wc + wd * wd;
                if (denominator <= 0)
                    continue;
                var correction = normal * ((diameter - distance) / denominator);
                points[a] += correction * wa;
                points[b] += correction * wb;
                points[c] -= correction * wc;
                points[d] -= correction * wd;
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
