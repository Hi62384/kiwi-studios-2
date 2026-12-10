using Godot;
using System;

internal static class GrowthSourceCollision
{
    // The native triangle tree is built from a compact bounded snapshot.
    internal static TriangleMesh? Build(Vector3[] positions, int[] indices)
    {
        if (indices.Length < 3 || indices.Length > 300000) return null;
        var faces = new Vector3[indices.Length - indices.Length % 3];
        int written = 0;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i+1], c = indices[i+2];
            if ((uint)a >= (uint)positions.Length || (uint)b >= (uint)positions.Length ||
                (uint)c >= (uint)positions.Length) continue;
            Vector3 first = positions[a], second = positions[b], third = positions[c];
            if (!first.IsFinite() || !second.IsFinite() || !third.IsFinite() ||
                first == second || second == third || first == third ||
                (second-first).Cross(third-first).LengthSquared() <= 0) continue;
            faces[written++] = first; faces[written++] = second; faces[written++] = third;
        }
        if (written == 0) return null;
        if (written != faces.Length) Array.Resize(ref faces, written);
        var mesh = new TriangleMesh(); mesh.CreateFromFaces(faces); return mesh;
    }

    internal static void Project(TriangleMesh mesh, Transform3D world, Vector3[] points, Vector3[] previous,
        bool[] pinned, int[] groups, Vector3[] rootNormals, float radius)
    {
        if (!world.IsFinite() || !float.IsFinite(world.Basis.Determinant()) || world.Basis.Determinant() == 0 ||
            points.Length != previous.Length || points.Length != pinned.Length || points.Length != groups.Length ||
            !float.IsFinite(radius) || radius <= 0) return;
        radius = Math.Clamp(radius, .002f, 10f);
        var inverse = world.AffineInverse();
        var normalBasis = inverse.Basis.Transposed();
        int root = 0;
        for (int i = 0; i < points.Length; i++)
        {
            if (i == 0 || groups[i] != groups[i-1]) root = i;
            if (pinned[i] || !points[i].IsFinite() || !previous[i].IsFinite()) continue;
            int group = groups[i];
            Vector3 outward = (uint)group < (uint)rootNormals.Length
                ? (normalBasis * rootNormals[group]).Normalized() : Vector3.Zero;
            // Approximate moving-surface sweep in the attached root's
            // current frame. This avoids stale static collider positions
            // when a rig or its parent moves quickly.
            var before = previous[i] + (points[root] - previous[root]);
            var after = points[i];
            if (Sweep(before, after, out Vector3 hit, out Vector3 normal))
                after += normal * Math.Max(0, radius - (after-hit).Dot(normal));
            // Also catch crossings of a chain's interior. Start just
            // outside a pinned surface root, otherwise a contact at the
            // exact attachment would incorrectly reject outward movement.
            if (i > root && groups[i] == groups[i-1])
            {
                var start = points[i-1];
                if (pinned[i-1] && !outward.IsZeroApprox())
                    start += outward * Math.Max(radius * .25f, 1e-6f);
                if (Sweep(start, after, out hit, out normal))
                    after += normal * Math.Max(0, radius - (after-hit).Dot(normal));
                if (pinned[i-1] && !outward.IsZeroApprox())
                {
                    // A pinned root may lie exactly on a shared edge;
                    // a small tangent-plane guard avoids a degenerate ray
                    // leaving its first link inside the source.
                    float separation = (after - points[i-1]).Dot(outward);
                    if (separation < 0) after -= outward * separation;
                }
            }
            if (after.IsFinite()) points[i] = after;
        }

        bool Sweep(Vector3 from, Vector3 to, out Vector3 contact, out Vector3 normal)
        {
            contact = Vector3.Zero; normal = Vector3.Zero;
            Vector3 a = inverse * from, b = inverse * to, delta = b - a;
            float length = delta.Length();
            if (!a.IsFinite() || !b.IsFinite() || !float.IsFinite(length) || length <= 1e-7f) return false;
            using var hit = mesh.IntersectRay(a, delta / length);
            if (hit.Count == 0) return false;
            var local = hit["position"].AsVector3();
            if (!local.IsFinite() || a.DistanceTo(local) > length + Math.Max(1e-6f, length * 1e-5f)) return false;
            normal = (normalBasis * hit["normal"].AsVector3()).Normalized();
            if (!normal.IsFinite() || normal.IsZeroApprox()) return false;
            if (normal.Dot(to-from) > 0) normal = -normal;
            contact = world * local;
            return contact.IsFinite();
        }
    }
}
