using Godot;
using System;

public partial class ActorSpatialGizmoOperations
{
    // Editor overlay only: native fog volumes do not draw their own shape.
    private void DrawFogVolumeShape(Node owner, Camera3D camera, Node runtime)
    {
        if (runtime.Get("content").AsGodotObject() is not FogVolume fog || !fog.IsInsideTree()) return;
        int kind = fog.Material is ShaderMaterial material ? material.GetShaderParameter("shape_kind").AsInt32() : 3;
        if (kind is 3 or 4 or 7) return; // The selection bounding box already represents these shapes.
        var half = fog.Size.Abs() * .5f;
        if (!half.IsFinite() || half.X <= 0 || half.Y <= 0 || half.Z <= 0) return;
        var canvas = Gizmo(owner);
        var color = new Color("70d8d2");
        var screen = canvas.Call("display_transform").AsTransform2D();
        var cameraSpace = camera.GlobalTransform.AffineInverse();
        float near = camera.Near + .001f;
        void Segment(Vector3 a, Vector3 b)
        {
            a = fog.GlobalTransform * a; b = fog.GlobalTransform * b;
            float da = -(cameraSpace * a).Z, db = -(cameraSpace * b).Z;
            if (da < near && db < near) return;
            if (da < near) a = a.Lerp(b, (near-da)/(db-da));
            else if (db < near) b = b.Lerp(a, (near-db)/(da-db));
            canvas.DrawLine(screen * camera.UnprojectPosition(a), screen * camera.UnprojectPosition(b), color, 1.4f, true);
        }
        void Circle(Vector3 center, Vector3 a, Vector3 b)
        {
            var previous = center + a;
            for (int i = 1; i <= 48; i++)
            {
                float angle = Mathf.Tau * i / 48;
                var next = center + a * Mathf.Cos(angle) + b * Mathf.Sin(angle);
                Segment(previous, next); previous = next;
            }
        }
        if (kind is 0 or 5)
        {
            if (kind == 5) half = Vector3.One * Math.Min(half.X, Math.Min(half.Y, half.Z));
            Circle(Vector3.Zero, Vector3.Right * half.X, Vector3.Up * half.Y);
            Circle(Vector3.Zero, Vector3.Right * half.X, Vector3.Back * half.Z);
            Circle(Vector3.Zero, Vector3.Up * half.Y, Vector3.Back * half.Z);
        }
        else if (kind is 1 or 2)
        {
            var bottom = Vector3.Down * half.Y;
            Circle(bottom, Vector3.Right * half.X, Vector3.Back * half.Z);
            if (kind == 2) Circle(Vector3.Up * half.Y, Vector3.Right * half.X, Vector3.Back * half.Z);
            foreach (var side in new[] { Vector3.Right, Vector3.Left, Vector3.Back, Vector3.Forward })
                Segment(bottom + side * half, kind == 1 ? Vector3.Up * half.Y : Vector3.Up * half.Y + side * half);
        }
        else if (kind == 6)
        {
            float radius = Math.Min(half.X, half.Z), y = Math.Max(0, half.Y - radius);
            Circle(Vector3.Up * y, Vector3.Right * radius, Vector3.Back * radius);
            Circle(Vector3.Down * y, Vector3.Right * radius, Vector3.Back * radius);
            foreach (var side in new[] { Vector3.Right, Vector3.Left, Vector3.Back, Vector3.Forward })
                Segment(Vector3.Down * y + side * radius, Vector3.Up * y + side * radius);
            for (int i = 0; i < 24; i++)
            {
                float a = Mathf.Pi * i / 24, b = Mathf.Pi * (i + 1) / 24;
                foreach (var side in new[] { Vector3.Right, Vector3.Back })
                {
                    Segment(Vector3.Up*y + (side*Mathf.Cos(a)+Vector3.Up*Mathf.Sin(a))*radius,
                        Vector3.Up*y + (side*Mathf.Cos(b)+Vector3.Up*Mathf.Sin(b))*radius);
                    Segment(Vector3.Down*y + (side*Mathf.Cos(a)-Vector3.Up*Mathf.Sin(a))*radius,
                        Vector3.Down*y + (side*Mathf.Cos(b)-Vector3.Up*Mathf.Sin(b))*radius);
                }
            }
        }
    }

    private void DrawFogGuides(Node owner, Camera3D camera, ActorData actor)
    {
        if (Editor(owner) is not ActorTimelineEditor editor || editor.playing ||
            !editor.physics.prototypes.ContainsKey(actor.id)) return;
        var physics = editor.physics;
        double time = editor.model.playhead_time;
        using var values = FogMotionBridge.values(physics, actor.id, time);
        if (values.GetValueOrDefault("fog_motion_mode", 0).AsInt32() < 2) return;
        var canvas = Gizmo(owner);
        var screen = canvas.Call("display_transform").AsTransform2D();
        var cameraSpace = camera.GlobalTransform.AffineInverse();
        float near = camera.Near + .001f;
        var boundsColor = new Color("70d8d2");
        var emitterColor = new Color("f5c476");
        var velocityColor = new Color("9faaff");
        var world = physics.animated_world(actor.id, time, true);
        var domain = new Transform3D(world.Basis.Orthonormalized(), world.Origin);
        var size = (world.Basis.Scale.Abs() * values.GetValueOrDefault("volume_size", new Vector3(4, 2, 4)).AsVector3().Abs()).Max(Vector3.One * .01f);
        var wind = values.GetValueOrDefault("fog_wind", Vector3.Zero).AsVector3() *
            values.GetValueOrDefault("fog_wind_influence", 1).AsSingle();
        if (physics.display_states.TryGetValue(actor.id, out var entry) && entry.VariantType == Variant.Type.Dictionary)
        {
            using var state = entry.AsGodotDictionary();
            domain = state.GetValueOrDefault("fog_pose", domain).AsTransform3D();
            size = state.GetValueOrDefault("fog_size", size).AsVector3();
            wind = state.GetValueOrDefault("fog_debug_wind", wind).AsVector3();
        }
        Box(domain, size, boundsColor);
        if (wind.IsFinite() && !wind.IsZeroApprox())
        {
            var tip = domain.Origin + wind.Normalized() * (Math.Max(size.X, Math.Max(size.Y, size.Z)) * .3f);
            Segment(domain.Origin, tip, boundsColor);
            Caption(tip, $"Wind {wind.Length():0.##} m/s", boundsColor);
        }

        DrawStack(FogMotionDefinition.SourceSlots, true);
        DrawStack(FogMotionDefinition.VelocitySlots, false);

        void DrawStack(string[] slots, bool emission)
        {
            var color = emission ? emitterColor : velocityColor;
            for (int index = 0; index < slots.Length; index++)
            {
                var value = values.GetValueOrDefault(slots[index], default(Variant));
                if (value.VariantType != Variant.Type.Object) continue;
                var source = value.AsGodotObject() switch
                {
                    ActorObjectData embedded => embedded,
                    ActorObjectReference reference => ActorAnimation.resolve_reference(reference),
                    _ => null
                };
                if (source == null || !source.values.GetValueOrDefault("enabled", true).AsBool()) continue;
                var pose = FogMotionBridge.source_pose(physics, actor.id, source.values, time);
                var direction = source.values.GetValueOrDefault("direction", Vector3.Up).AsVector3().Normalized();
                int shape = emission ? source.values.GetValueOrDefault("shape", 1).AsInt32() : 1;
                Vector3 dimensions = emission ? source.values.GetValueOrDefault("size", Vector3.One * .5f).AsVector3().Abs()
                    : Vector3.One * (2 * Math.Max(.01f, source.values.GetValueOrDefault("radius", 2).AsSingle()));
                if (shape is 3 or 4 && !direction.IsZeroApprox())
                    pose *= new Transform3D(new Basis(new Quaternion(Vector3.Up, direction)), Vector3.Zero);
                Vector3 half = dimensions * .5f;
                if (shape == 0)
                {
                    if (pose.Origin.IsFinite() && -(cameraSpace * pose.Origin).Z >= near)
                        canvas.DrawCircle(Project(pose.Origin), 3, color);
                }
                else if (shape is 2 or 5) Box(pose, dimensions, color);
                else
                {
                    var basePosition = shape == 4 ? new Vector3(0, -half.Y, 0) : Vector3.Zero;
                    Circle(pose, basePosition, Vector3.Right * half.X, Vector3.Back * half.Z, color);
                    if (shape == 1)
                    {
                        Circle(pose, Vector3.Zero, Vector3.Right * half.X, Vector3.Up * half.Y, color);
                        Circle(pose, Vector3.Zero, Vector3.Back * half.Z, Vector3.Up * half.Y, color);
                    }
                    else if (shape == 4)
                    {
                        var tip = pose * (Vector3.Up * half.Y);
                        foreach (var side in new[] { Vector3.Right, Vector3.Left, Vector3.Back, Vector3.Forward })
                            Segment(tip, pose * (basePosition + side * half), color);
                    }
                }
                Caption(pose.Origin, emission ? $"Emitter {index + 1}" : $"Velocity {index + 1}", color);
            }
        }

        Vector2 Project(Vector3 worldPoint) => screen * camera.UnprojectPosition(worldPoint);

        void Caption(Vector3 point, string text, Color color)
        {
            if (point.IsFinite() && -(cameraSpace * point).Z >= near)
                canvas.DrawString(ThemeDB.FallbackFont, Project(point) + new Vector2(5, -5), text, HorizontalAlignment.Left, -1, 12, color);
        }

        void Segment(Vector3 from, Vector3 to, Color color)
        {
            if (!from.IsFinite() || !to.IsFinite()) return;
            float a = -(cameraSpace * from).Z, b = -(cameraSpace * to).Z;
            if (a < near && b < near) return;
            if (a < near) from = from.Lerp(to, (near - a) / (b - a));
            else if (b < near) to = to.Lerp(from, (near - b) / (a - b));
            canvas.DrawLine(Project(from), Project(to), color, 1.3f, true);
        }

        void Box(Transform3D pose, Vector3 dimensions, Color color)
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < corners.Length; i++)
                corners[i] = pose * ((new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1) - Vector3.One * .5f) * dimensions);
            foreach (var edge in Edges) Segment(corners[edge[0]], corners[edge[1]], color);
        }

        void Circle(Transform3D pose, Vector3 center, Vector3 u, Vector3 v, Color color)
        {
            var previous = pose * (center + u);
            for (int i = 1; i <= 16; i++)
            {
                float at = i * Mathf.Tau / 16;
                var point = pose * (center + u * Mathf.Cos(at) + v * Mathf.Sin(at));
                Segment(previous, point, color);
                previous = point;
            }
        }
    }
}
