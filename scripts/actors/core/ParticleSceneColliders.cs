using Godot;
using System;
using System.Collections.Generic;

// Native GPU collider actors do not create PhysicsBody nodes. Share their
// authored shape with the CPU backend without altering the physics scene.
internal sealed class ParticleSceneColliders
{
    private const int MaximumShapes = 256;
    private readonly List<Polygon> _canvas = new();
    private readonly List<Box> _boxes = new();
    internal int Signature { get; private set; }
    private readonly record struct Polygon(Vector2[] Points, Rect2 Bounds, float Orientation);
    private readonly record struct Box(Transform3D Pose, Transform3D Inverse, Vector3 Half, Aabb Bounds);
    internal static ParticleSceneColliders Capture(ActorTimelineEditor editor)
    {
        var result = new ParticleSceneColliders();
        var hash = new HashCode();
        foreach (var clip in editor.model.clips)
        {
            if (result._canvas.Count + result._boxes.Count >= MaximumShapes) break;
            if (editor._runtime_for_clip(clip.id) is ActorUIRuntime { active: true } ui &&
                ui.actor?.type_id.ToString() == "basic_shape_2d" &&
                ui._values.GetValueOrDefault("particle_collider", false).AsBool())
            {
                Vector2[] points = UiActorOperations.ShapePolygon((int)ui.visual.shape, ui.visual.dimensions);
                for (int i = 0; i < points.Length; i++) points[i] = ui.visual.GlobalTransform * points[i];
                if (result.AddPolygon(points))
                {
                    hash.Add(clip.actor_id);
                    foreach (var point in points) hash.Add(point);
                }
            }
            else if (editor._runtime_for_clip(clip.id) is BasicActorRuntime { active: true, content: MeshInstance3D mesh } &&
                mesh.GetNodeOrNull<GpuParticlesCollisionBox3D>("ParticleBoundsCollider") is { } collider)
            {
                if (result.AddBox(collider.GlobalTransform, collider.Size))
                {
                    hash.Add(clip.actor_id); hash.Add(collider.GlobalTransform); hash.Add(collider.Size);
                }
            }
        }
        result.Signature = hash.ToHashCode();
        return result;
    }

    internal bool AddPolygon(Vector2[] points)
    {
        if (points.Length < 3 || points.Length > 128 || _canvas.Count + _boxes.Count >= MaximumShapes) return false;
        float area = 0;
        Rect2 bounds = new(points[0], Vector2.Zero);
        for (int i = 0; i < points.Length; i++)
        {
            if (!points[i].IsFinite()) return false;
            area += points[i].Cross(points[(i + 1) % points.Length]);
            bounds = bounds.Expand(points[i]);
        }
        if (!float.IsFinite(area) || Math.Abs(area) < .00001f) return false;
        _canvas.Add(new Polygon(points, bounds, Math.Sign(area)));
        return true;
    }

    internal bool AddBox(Transform3D pose, Vector3 size)
    {
        if (_canvas.Count + _boxes.Count >= MaximumShapes || !pose.IsFinite() || !size.IsFinite() ||
            Math.Abs(pose.Basis.Determinant()) < 1e-8f) return false;
        Vector3 half = size.Abs().Max(Vector3.One * .005f) * .5f;
        _boxes.Add(new Box(pose, pose.AffineInverse(), half, pose * new Aabb(-half, half * 2)));
        return true;
    }

    internal bool Sweep(bool canvas, Vector3 from, Vector3 to, float radius, uint mask, out ParticleCpuMotion.Contact contact)
    {
        contact = default;
        if ((mask & 1) == 0 || !from.IsFinite() || !to.IsFinite() || !float.IsFinite(radius) || radius <= 0) return false;
        float nearest = float.PositiveInfinity;
        ParticleCpuMotion.Contact best = default;
        if (canvas)
        {
            Vector2 a = new(from.X, from.Y), b = new(to.X, to.Y);
            Rect2 motion = new Rect2(a.Min(b), (a - b).Abs()).Grow(radius + .001f);
            foreach (var polygon in _canvas)
            {
                if (!motion.Intersects(polygon.Bounds, true)) continue;
                if (SweepPolygon(polygon, a, b, radius, out var t, out var point, out var normal) && t < nearest)
                {
                    nearest = t;
                    best = new(new Vector3(point.X, point.Y, 0), new Vector3(normal.X, normal.Y, 0));
                }
            }
        }
        else
        {
            Vector3 low = from.Min(to), high = from.Max(to);
            Aabb motion = new Aabb(low, high - low).Grow(radius + .001f);
            foreach (var box in _boxes)
            {
                if (!motion.Intersects(box.Bounds)) continue;
                if (SweepBox(box, from, to, radius, out float t, out var point, out var normal) && t < nearest)
                { nearest = t; best = new(point, normal); }
            }
        }
        contact = best;
        return float.IsFinite(nearest);
    }

    private static bool SweepPolygon(Polygon polygon, Vector2 from, Vector2 to, float radius, out float time, out Vector2 point, out Vector2 normal)
    {
        time = float.PositiveInfinity; point = normal = Vector2.Zero;
        Vector2 movement = to - from, bestNormal = Vector2.Zero;
        float best = float.PositiveInfinity, distance = float.PositiveInfinity;
        Vector2 closest = Vector2.Zero, closestOutward = Vector2.Zero;
        bool inside = false;
        var points = polygon.Points;
        for (int i = 0; i < points.Length; i++)
        {
            Vector2 a = points[i], b = points[(i + 1) % points.Length], edge = b - a;
            float length = edge.Length();
            if (length < .00001f) continue;
            Vector2 tangent = edge / length;
            Vector2 outward = new Vector2(tangent.Y, -tangent.X) * polygon.Orientation;
            if ((a.Y > from.Y) != (b.Y > from.Y) &&
                from.X < (b.X - a.X) * (from.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            Vector2 candidate = a + tangent * Math.Clamp((from - a).Dot(tangent), 0, length);
            float d = from.DistanceSquaredTo(candidate);
            if (d < distance) { distance = d; closest = candidate; closestOutward = outward; }
            // Sweep against the offset edge, then against the endpoint disk.
            float speed = movement.Dot(outward);
            if (speed < -1e-7f)
            {
                float t = (radius - (from - a).Dot(outward)) / speed;
                if (t >= 0 && t <= 1 && t < best)
                {
                    float u = (from + movement * t - a).Dot(tangent);
                    if (u >= 0 && u <= length) { best = t; bestNormal = outward; }
                }
            }
            float quadratic = movement.LengthSquared();
            if (quadratic <= 1e-10f) continue;
            Vector2 relative = from - a;
            float linear = relative.Dot(movement);
            float discriminant = linear * linear - quadratic * (relative.LengthSquared() - radius * radius);
            if (discriminant < 0 || linear >= 0) continue;
            float vertexTime = (-linear - Mathf.Sqrt(discriminant)) / quadratic;
            if (vertexTime >= 0 && vertexTime <= 1 && vertexTime < best)
            {
                Vector2 n = (from + movement * vertexTime - a).Normalized();
                if (!n.IsZeroApprox()) { best = vertexTime; bestNormal = n; }
            }
        }
        if (inside || distance < radius * radius - .000001f)
        {
            Vector2 n = inside || distance < 1e-10f ? closestOutward : (from - closest).Normalized();
            if (!n.IsZeroApprox())
            {
                time = 0; normal = n; point = closest + n * (radius + .0001f); return true;
            }
        }
        if (!float.IsFinite(best)) return false;
        time = best; normal = bestNormal; point = from + movement * best + normal * .0001f;
        return true;
    }

    private static bool SweepBox(Box box, Vector3 from, Vector3 to, float radius, out float time, out Vector3 point, out Vector3 normal)
    {
        time = 0; point = normal = Vector3.Zero;
        Vector3 a = box.Inverse * from, b = box.Inverse * to, delta = b - a;
        Basis transposed = box.Inverse.Basis.Transposed();
        Vector3 expansion = new(transposed.X.Length(), transposed.Y.Length(), transposed.Z.Length());
        Vector3 half = box.Half + expansion * radius;
        float enter = 0, exit = 1;
        Vector3 n = Vector3.Zero;
        bool inside = Math.Abs(a.X) <= half.X && Math.Abs(a.Y) <= half.Y && Math.Abs(a.Z) <= half.Z;
        if (inside)
        {
            int axis = 0;
            float gap = half.X - Math.Abs(a.X);
            for (int i = 1; i < 3; i++)
                if (half[i] - Math.Abs(a[i]) < gap) { axis = i; gap = half[i] - Math.Abs(a[i]); }
            n[axis] = a[axis] < 0 ? -1 : 1;
            if (gap < .0001f && delta.Dot(n) >= 0) return false;
            a[axis] = n[axis] * (half[axis] + .0001f);
            point = box.Pose * a;
        }
        else
        {
            for (int axis = 0; axis < 3; axis++)
            {
                if (Math.Abs(delta[axis]) < 1e-9f)
                { if (Math.Abs(a[axis]) > half[axis]) return false; continue; }
                float first = (-half[axis] - a[axis]) / delta[axis], last = (half[axis] - a[axis]) / delta[axis];
                float sign = -1;
                if (first > last) { (first, last) = (last, first); sign = 1; }
                if (first >= enter) { enter = first; n = Vector3.Zero; n[axis] = sign; }
                exit = Math.Min(exit, last);
                if (enter > exit) return false;
            }
            if (enter < 0 || enter > 1 || n.IsZeroApprox()) return false;
            time = enter; point = from.Lerp(to, enter);
        }
        normal = (transposed * n).Normalized();
        point += normal * .0001f;
        return point.IsFinite() && normal.IsFinite() && !normal.IsZeroApprox();
    }
}
