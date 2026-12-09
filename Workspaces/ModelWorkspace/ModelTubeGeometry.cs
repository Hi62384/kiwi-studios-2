using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal static class ModelTubeGeometry
{
    internal static readonly Vector3[] DefaultPath =
        { Vector3.Zero, Vector3.Up * .8f, new Vector3(.4f, 1.5f, 0), new Vector3(1, 1.7f, 0) };

    internal static Resource Build(Vector3[] path, float radius, int sides, int samplesPerSpan)
    {
        var control = new List<Vector3>();
        foreach (Vector3 point in path.Take(128))
        {
            if (point.IsFinite() && (control.Count == 0 || control[^1].DistanceSquaredTo(point) > .000001f))
                control.Add(point);
        }
        if (control.Count < 2)
            control = DefaultPath.ToList();

        sides = Math.Clamp(sides, 3, 128);
        samplesPerSpan = Math.Clamp(samplesPerSpan, 1, 12);
        radius = Mathf.Clamp(radius, .001f, 100);
        var samples = new List<Vector3> { control[0] };
        for (int span = 0; span < control.Count - 1; span++)
        {
            Vector3 a = control[span], b = control[span + 1];
            Vector3 previous = span == 0 ? a + (a - b) : control[span - 1];
            Vector3 following = span + 2 == control.Count ? b + (b - a) : control[span + 2];
            for (int step = 1; step <= samplesPerSpan; step++)
            {
                Vector3 point = a.CubicInterpolate(b, previous, following, step / (float)samplesPerSpan);
                if (samples[^1].DistanceSquaredTo(point) > .00000001f)
                    samples.Add(point);
            }
        }

        var lengths = new float[samples.Count];
        for (int i = 1; i < samples.Count; i++)
            lengths[i] = lengths[i - 1] + samples[i].DistanceTo(samples[i - 1]);

        var topology = new ModelGeometryOperations.Topology { Smooth = true };
        Vector3 previousTangent = Vector3.Zero, axis = Vector3.Zero;
        for (int i = 0; i < samples.Count; i++)
        {
            Vector3 tangent = (samples[Math.Min(i + 1, samples.Count - 1)] - samples[Math.Max(i - 1, 0)]).Normalized();
            if (tangent.IsZeroApprox())
                tangent = (samples[i] - samples[i - 1]).Normalized();
            if (i == 0)
                axis = tangent.Cross(Mathf.Abs(tangent.Dot(Vector3.Up)) > .9f ? Vector3.Right : Vector3.Up).Normalized();
            else if (previousTangent.Dot(tangent) > -.9999f)
                axis = new Quaternion(previousTangent, tangent) * axis;
            axis = (axis - tangent * tangent.Dot(axis)).Normalized();
            Vector3 across = tangent.Cross(axis);
            previousTangent = tangent;

            int ring = i * sides;
            for (int side = 0; side < sides; side++)
            {
                float angle = Mathf.Tau * side / sides;
                topology.Points.Add(samples[i] + radius * (axis * Mathf.Cos(angle) + across * Mathf.Sin(angle)));
            }
            if (i == 0)
                continue;

            int oldRing = ring - sides;
            float from = lengths[i - 1] / lengths[^1], to = lengths[i] / lengths[^1];
            for (int side = 0; side < sides; side++)
            {
                int next = (side + 1) % sides;
                float u = side / (float)sides, v = (side + 1f) / sides;
                topology.AddFace(new[] { oldRing + side, ring + side, ring + next, oldRing + next },
                    new[] { new Vector2(u, from), new Vector2(u, to), new Vector2(v, to), new Vector2(v, from) });
            }
        }
        topology.AddFace(Enumerable.Range(0, sides).ToArray());
        topology.AddFace(Enumerable.Range((samples.Count - 1) * sides, sides).Reverse().ToArray());
        return topology.Build();
    }
}
