using System;
using Godot;
using Settings = Godot.Collections.Dictionary;

internal static class PowderGrainContactShape
{
    internal const string AspectProperty = "powder_grain_aspect";

    internal static float Aspect(Settings values)
    {
        float value = values.TryGetValue(AspectProperty, out var authored) ? authored.AsSingle() : 1;
        return float.IsFinite(value) ? Math.Clamp(value, 1, 3) : 1;
    }

    internal static double Volume(double radius, float aspect) =>
        Math.PI * radius * radius * radius * (4.0 / 3 + 2 * (aspect - 1));

    // A capsule is a sphere swept along its spine. Its projected area is
    // a circle plus the projected rectangular section, not a larger sphere.
    internal static double ProjectedArea(double radius, float aspect, Vector3 axis, Vector3 flow)
    {
        double area = Math.PI * radius * radius;
        if (aspect <= 1 || flow.IsZeroApprox() || !flow.IsFinite() || !axis.IsFinite()) return area;
        double cosine = Math.Clamp(axis.Normalized().Dot(flow.Normalized()), -1, 1);
        return area + 4 * radius * radius * (aspect - 1) * Math.Sqrt(Math.Max(0, 1 - cosine * cosine));
    }

    internal static Vector3 ClosestPoint(Vector3 center, Vector3 halfSpine, Vector3 point)
    {
        float lengthSquared = halfSpine.LengthSquared();
        if (lengthSquared <= 1e-14f) return center;
        return center + halfSpine * Math.Clamp((point - center).Dot(halfSpine) / lengthSquared, -1, 1);
    }

    // Principal moments of a uniform solid capsule, divided by mass.
    internal static Vector3 AngularResponse(float radius, float aspect, Vector3 axis, Vector3 torquePerMass)
    {
        if (aspect <= 1) return torquePerMass * (2.5f / (radius * radius));
        float half = aspect - 1;
        float cylinder = 2 * half / (4f / 3 + 2 * half), caps = 1 - cylinder;
        float axial = .5f * cylinder + .4f * caps;
        float perpendicular = cylinder * (3 + 4 * half * half) / 12 +
            caps * (.4f + half * half + .75f * half);
        axis = axis.Normalized();
        var parallel = axis * axis.Dot(torquePerMass);
        return (parallel / axial + (torquePerMass - parallel) / perpendicular) / (radius * radius);
    }

    internal static void ClosestSpines(Vector3 centerA, Vector3 halfA, Vector3 centerB, Vector3 halfB,
        out Vector3 offsetA, out Vector3 offsetB)
    {
        var directionA = halfA * 2;
        var directionB = halfB * 2;
        var difference = centerA - halfA - (centerB - halfB);
        float lengthA = directionA.LengthSquared(), lengthB = directionB.LengthSquared();
        float first = 0, second = 0;
        float projectionB = directionB.Dot(difference);
        if (lengthA < 1e-14f)
        {
            if (lengthB >= 1e-14f) second = Math.Clamp(projectionB / lengthB, 0, 1);
        }
        else
        {
            float projectionA = directionA.Dot(difference);
            if (lengthB < 1e-14f) first = Math.Clamp(-projectionA / lengthA, 0, 1);
            else
            {
                float cross = directionA.Dot(directionB);
                float determinant = lengthA * lengthB - cross * cross;
                if (determinant > lengthA * lengthB * 1e-6f)
                    first = Math.Clamp((cross * projectionB - projectionA * lengthB) / determinant, 0, 1);
                else
                {
                    // Choose the center of an overlap between nearly parallel spines.
                    float projectionStart = -projectionA / lengthA;
                    float projectionEnd = projectionStart + cross / lengthA;
                    float low = Math.Clamp(Math.Min(projectionStart, projectionEnd), 0, 1);
                    float high = Math.Clamp(Math.Max(projectionStart, projectionEnd), 0, 1);
                    first = (low + high) * .5f;
                }
                second = (cross * first + projectionB) / lengthB;
                if (second is < 0 or > 1)
                {
                    second = Math.Clamp(second, 0, 1);
                    first = Math.Clamp((cross * second - projectionA) / lengthA, 0, 1);
                }
            }
        }
        offsetA = directionA * first - halfA;
        offsetB = directionB * second - halfB;
    }
}
