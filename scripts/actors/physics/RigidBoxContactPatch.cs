using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

// A native motion query can return just one arbitrary point of a face-to-face
// box contact. Applying the entire normal impulse at that corner invents torque
// even for a centered lift or a box resting squarely on a floor.
// Recover the centroid of the actual overlapping faces. Retain the original
// native point for edge/corner, curved, compound and nonparallel contacts.
internal static class RigidBoxContactPatch
{
    internal static bool TryCenter(KiwiPhysicsCollisionWorld world, string id, Transform3D pose,
        string otherId, Vector3 normal, out Vector3 point)
    {
        point = default;
        if (!world.bodies.TryGetValue(id, out var source) ||
            !world.bodies.TryGetValue(otherId, out var target)) return false;
        using var a = source.AsGodotDictionary();
        using var b = target.AsGodotDictionary();
        if (!b.TryGetValue("pose", out var targetPose) ||
            !TryBox(a, pose, out var aTransform, out var aSize) ||
            !TryBox(b, targetPose.AsTransform3D(), out var bTransform, out var bSize))
            return false;
        return TryCenter(aTransform, aSize, bTransform, bSize, normal, out point);
    }

    private static bool TryBox(Settings body, Transform3D pose, out Transform3D transform, out Vector3 size)
    {
        transform = default;
        size = default;
        if (body.ContainsKey("compound") || body["shape"].As<Shape3D>() is not BoxShape3D box ||
            !pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8f) return false;
        // Match PhysicsCollisionWorldOperations.place: scale the shape offset
        // separately from the orthonormalized body transform.
        var scale = pose.Basis.Scale.Abs().Max(Vector3.One * .0001f);
        transform = new Transform3D(pose.Basis.Orthonormalized(), pose.Origin) *
            new Transform3D(Basis.FromScale(scale), Vector3.Zero) * body["offset"].AsTransform3D();
        size = box.Size;
        return transform.IsFinite() && size.IsFinite();
    }

    private readonly record struct Face(Vector3 Center, Vector3 U, Vector3 V, Vector3 Normal, float HalfU, float HalfV);

    private static bool TryFace(Transform3D box, Vector3 size, Vector3 direction, out Face face)
    {
        face = default;
        if (!box.IsFinite() || !size.IsFinite() || size.X <= 0 || size.Y <= 0 || size.Z <= 0) return false;
        Span<Vector3> axes = stackalloc Vector3[3] { box.Basis.X, box.Basis.Y, box.Basis.Z };
        Span<float> half = stackalloc float[3];
        int best = 0;
        float alignment = 0;
        for (int i = 0; i < 3; i++)
        {
            float length = axes[i].Length();
            if (!float.IsFinite(length) || length <= 1e-6f) return false;
            half[i] = size[i] * length * .5f;
            if (!float.IsFinite(half[i])) return false;
            axes[i] /= length;
            float dot = Math.Abs(axes[i].Dot(direction));
            if (dot > alignment) { alignment = dot; best = i; }
        }
        // A tilted edge or corner is a real off-center contact, not a face patch.
        if (alignment < .99999f || Math.Abs(axes[0].Dot(axes[1])) > 1e-5f ||
            Math.Abs(axes[0].Dot(axes[2])) > 1e-5f || Math.Abs(axes[1].Dot(axes[2])) > 1e-5f)
            return false;
        var outward = axes[best] * (axes[best].Dot(direction) >= 0 ? 1 : -1);
        int u = (best + 1) % 3, v = (best + 2) % 3;
        face = new Face(box.Origin + outward * half[best], axes[u], axes[v], outward, half[u], half[v]);
        return true;
    }

    internal static bool TryCenter(Transform3D a, Vector3 aSize, Transform3D b, Vector3 bSize,
        Vector3 normal, out Vector3 point)
    {
        point = default;
        if (!normal.IsFinite() || normal.IsZeroApprox()) return false;
        normal = normal.Normalized();
        if (!TryFace(a, aSize, -normal, out var source) || !TryFace(b, bSize, normal, out var target) ||
            source.Normal.Dot(target.Normal) > -.99999f) return false;

        // Express the target rectangle in the source face's plane and clip
        // against the four source edges. Two rectangles intersect in at most
        // eight vertices: fixed stack storage, no allocations or extra queries.
        Vector2 Project(Vector3 p)
        {
            var relative = p - source.Center;
            return new Vector2(relative.Dot(source.U), relative.Dot(source.V));
        }
        var u = target.U * target.HalfU;
        var v = target.V * target.HalfV;
        Span<Vector2> polygon = stackalloc Vector2[8];
        Span<Vector2> scratch = stackalloc Vector2[8];
        polygon[0] = Project(target.Center - u - v);
        polygon[1] = Project(target.Center + u - v);
        polygon[2] = Project(target.Center + u + v);
        polygon[3] = Project(target.Center - u + v);
        int count = Clip(polygon[..4], scratch, 0, source.HalfU, true);
        count = Clip(scratch[..count], polygon, 0, -source.HalfU, false);
        count = Clip(polygon[..count], scratch, 1, source.HalfV, true);
        count = Clip(scratch[..count], polygon, 1, -source.HalfV, false);
        if (count < 3) return false;
        double twiceArea = 0, x = 0, y = 0;
        for (int i = 0; i < count; i++)
        {
            var p = polygon[i];
            var q = polygon[(i + 1) % count];
            double cross = (double)p.X * q.Y - (double)p.Y * q.X;
            twiceArea += cross;
            x += (p.X + q.X) * cross;
            y += (p.Y + q.Y) * cross;
        }
        // Degenerate intersections are edge/corner contacts. Leave their
        // authentic lever arms alone.
        if (!double.IsFinite(twiceArea) || Math.Abs(twiceArea) <= 1e-10 ||
            Math.Abs(twiceArea) < 8e-5 * Math.Min((double)source.HalfU * source.HalfV,
                (double)target.HalfU * target.HalfV)) return false;
        var center = source.Center + source.U * (float)(x / (3 * twiceArea)) +
            source.V * (float)(y / (3 * twiceArea));
        // Place the representative contact on the collider face, just as a
        // native contact point is. This preserves the friction lever arm.
        point = center + target.Normal * target.Normal.Dot(target.Center - center);
        return point.IsFinite();
    }

    private static int Clip(ReadOnlySpan<Vector2> input, Span<Vector2> output, int axis, float bound, bool less)
    {
        if (input.Length < 3) return 0;
        float Coordinate(Vector2 p) => axis == 0 ? p.X : p.Y;
        float Distance(Vector2 p) => less ? bound - Coordinate(p) : Coordinate(p) - bound;
        var previous = input[^1];
        float previousDistance = Distance(previous);
        int count = 0;
        foreach (var current in input)
        {
            float distance = Distance(current);
            bool inside = distance >= 0, wasInside = previousDistance >= 0;
            if (inside != wasInside)
            {
                if (count >= output.Length) return 0;
                output[count++] = previous.Lerp(current, previousDistance / (previousDistance - distance));
            }
            if (inside)
            {
                if (count >= output.Length) return 0;
                output[count++] = current;
            }
            previous = current;
            previousDistance = distance;
        }
        return count;
    }
}
