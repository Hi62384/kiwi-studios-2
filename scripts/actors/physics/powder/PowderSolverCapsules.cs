using Godot;
using System;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class PowderSolverOperations
{
    private const string ProbeOffset = "grain_sample_offset";

    private static Vector3 HalfSpine(Frame frame, int grain)
    {
        var batch = frame.Batches[frame.Owners[grain]];
        if (batch.Aspect <= 1) return Vector3.Zero;
        return PowderAngularMotion.Orientation(batch.Orientations[frame.Slots[grain]]) * Vector3.Up *
            ((batch.Aspect - 1) * frame.Radii[grain]);
    }

    private static Vector3 SpineDelta(Frame frame, int a, int b, Vector3[] centers,
        out Vector3 offsetA, out Vector3 offsetB)
    {
        var halfA = HalfSpine(frame, a);
        var halfB = HalfSpine(frame, b);
        offsetA = offsetB = Vector3.Zero;
        if (halfA != Vector3.Zero || halfB != Vector3.Zero)
            PowderGrainContactShape.ClosestSpines(centers[a], halfA, centers[b], halfB, out offsetA, out offsetB);
        return (centers[a] + offsetA) - (centers[b] + offsetB);
    }

    private static Vector3 ContactNormal(Frame frame, int a, int b, Vector3 delta, double distance)
    {
        if (distance > 1e-8) return delta / (float)distance;
        var first = HalfSpine(frame, a);
        var second = HalfSpine(frame, b);
        var cross = first.Cross(second);
        if (cross.LengthSquared() > 1e-16f) return cross.Normalized();
        var axis = first.LengthSquared() > second.LengthSquared() ? first.Normalized() : second.Normalized();
        var direction = (a + b) % 2 == 0 ? Vector3.Right : Vector3.Up;
        if (Math.Abs(axis.Dot(direction)) > .8f) direction = Vector3.Forward;
        return (direction - axis * axis.Dot(direction)).Normalized();
    }

    private static Vector3 AngularResponse(Frame frame, int grain, Vector3 torquePerMass)
    {
        float radius = frame.Radii[grain];
        var batch = frame.Batches[frame.Owners[grain]];
        if (batch.Aspect <= 1) return torquePerMass * (2.5f / (radius * radius));
        float half = batch.Aspect - 1;
        float cylinder = 2 * half / (4f / 3 + 2 * half), caps = 1 - cylinder;
        float axial = .5f * cylinder + .4f * caps;
        float perpendicular = cylinder * (3 + 4 * half * half) / 12 +
            caps * (.4f + half * half + .75f * half);
        var axis = HalfSpine(frame, grain).Normalized();
        var parallel = axis * axis.Dot(torquePerMass);
        return (parallel / axial + (torquePerMass - parallel) / perpendicular) / (radius * radius);
    }

    private static void ApplyContactRotation(Frame frame, int grain, Vector3 arm, Vector3 normal,
        double correction, double step)
    {
        if (frame.Batches[frame.Owners[grain]].Aspect <= 1 || correction <= 0 || step <= 0 || !Rotates(frame, grain)) return;
        float speed = (float)Math.Min(12, correction * frame.Inverse[grain] / step);
        ApplyTangentialTorque(frame, grain, arm, normal * speed);
    }

    private static Settings SweepGrain(Frame frame, int grain, CollisionQuery query, double step)
    {
        var batch = frame.Batches[frame.Owners[grain]];
        float radius = frame.Radii[grain];
        Vector3 from = frame.Previous[grain], to = frame.Positions[grain];
        if (batch.Aspect <= 1) return query(batch.Id, from, to, radius, step);
        var spine = HalfSpine(frame, grain);
        int intervals = Math.Max(2, 2 * (int)Math.Ceiling(2 * (batch.Aspect - 1)));
        using var contacts = new GArray();
        for (int index = 0; index <= intervals; index++)
        {
            var offset = spine * (2f * index / intervals - 1);
            using var result = query(batch.Id, from + offset, to + offset, radius, step);
            to = result["position"].AsVector3() - offset;
            using var hits = Get(result, "hits", new GArray()).AsGodotArray();
            foreach (var value in hits)
            {
                using var hit = value.AsGodotDictionary();
                var normal = hit["normal"].AsVector3();
                int duplicate = -1;
                for (int n = 0; n < contacts.Count; n++)
                {
                    using var previous = contacts[n].AsGodotDictionary();
                    if (previous["actor"].AsString() != hit["actor"].AsString() ||
                        previous["normal"].AsVector3().Dot(normal) < .985f) continue;
                    duplicate = n;
                    float depth = normal.Dot(hit["point"].AsVector3() - offset);
                    float oldDepth = normal.Dot(previous["point"].AsVector3() - previous[ProbeOffset].AsVector3());
                    if (depth > oldDepth + radius * .01f)
                    {
                        hit[ProbeOffset] = offset;
                        contacts[n] = hit;
                    }
                    else if (Math.Abs(depth - oldDepth) <= radius * .01f)
                    {
                        int samples = Get(previous, "grain_sample_count", 1).AsInt32() + 1;
                        previous[ProbeOffset] = previous[ProbeOffset].AsVector3().Lerp(offset, 1f / samples);
                        previous["point"] = previous["point"].AsVector3().Lerp(hit["point"].AsVector3(), 1f / samples);
                        previous["grain_sample_count"] = samples;
                    }
                    break;
                }
                if (duplicate >= 0) continue;
                hit[ProbeOffset] = offset;
                contacts.Add(hit);
            }
        }
        return new Settings { ["position"] = to, ["hits"] = contacts };
    }
}
