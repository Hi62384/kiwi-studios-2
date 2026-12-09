using Godot;
using System;
using System.Collections.Generic;
using Guide = CompositeShotInspection.Guide;
using Overlay = CompositeShotInspection.Overlay;

internal partial class CompositeSceneRenderHost
{
    private static Overlay CaptureShotOverlay(SubViewport viewport, Camera3D camera, bool fallback)
    {
        var guides = new List<Guide>();
        var extent = (Vector2)viewport.Size;
        var shadowColor = new Color("f8bf71");
        var reflectionColor = new Color("86c7ff");
        var lightColor = new Color("fff0a6");
        var centerColor = new Color("80edcd");
        var proxyColor = new Color("ed95f4");
        int shadowCount = 0, reflectorCount = 0, lightCount = 0, proxyCount = 0;

        var view = camera.GetCameraTransform();
        Vector2 center = camera.UnprojectPosition(view.Origin - view.Basis.Z * Math.Max(1f, camera.Near * 3)) / extent;
        if (center.IsFinite())
        {
            guides.Add(new Guide(center - new Vector2(.014f, 0), center + new Vector2(.014f, 0), centerColor));
            guides.Add(new Guide(center - new Vector2(0, .014f), center + new Vector2(0, .014f), centerColor));
        }

        var meshes = viewport.FindChildren("*", "MeshInstance3D", true, false);
        foreach (var item in meshes)
        {
            if (item is not MeshInstance3D { Mesh: not null } mesh || !mesh.IsVisibleInTree()) continue;
            if (OcclusionRole(mesh).Proxy)
            {
                proxyCount++;
                if (guides.Count <= 180)
                    ProxyBox(mesh.GetAabb(), mesh.GlobalTransform);
            }
            if (mesh.Mesh is not PlaneMesh plane) continue;
            bool reflection = mesh.HasMeta(BasicActorOperations.ReflectionCatcher);
            if (!reflection && !mesh.HasMeta(BasicActorOperations.ShadowCatcher)) continue;
            if (reflection) reflectorCount++; else shadowCount++;
            if (guides.Count >= 192) continue;
            var half = plane.Size / 2;
            var transform = mesh.GlobalTransform;
            var a = transform * new Vector3(-half.X, 0, -half.Y);
            var b = transform * new Vector3(half.X, 0, -half.Y);
            var c = transform * new Vector3(half.X, 0, half.Y);
            var d = transform * new Vector3(-half.X, 0, half.Y);
            var color = reflection ? reflectionColor : shadowColor;
            Segment(a, b, color);
            Segment(b, c, color);
            Segment(c, d, color);
            Segment(d, a, color);
        }

        var lights = viewport.FindChildren("*", "Light3D", true, false);
        foreach (var item in lights)
        {
            if (item is not Light3D light || !light.IsVisibleInTree()) continue;
            int slot = lightCount++;
            if (guides.Count >= 240) continue;
            var transform = light.GlobalTransform;
            if (light is DirectionalLight3D)
            {
                // Directional lights have no meaningful screen-space origin. Show their view-space heading in the corner.
                if (slot >= 8) continue;
                var direction = view.Basis.Inverse() * -transform.Basis.Z.Normalized();
                var vector = new Vector2(direction.X / Math.Max(1f, extent.Aspect()), -direction.Y) * .075f;
                var origin = new Vector2(.075f, .085f + slot * .07f);
                Arrow(origin - vector / 2, origin + vector / 2, lightColor);
            }
            else if (!camera.IsPositionBehind(transform.Origin))
            {
                var origin = camera.UnprojectPosition(transform.Origin) / extent;
                guides.Add(new Guide(origin, origin, lightColor));
                if (light is SpotLight3D)
                {
                    Vector3 target = transform.Origin - transform.Basis.Z.Normalized();
                    if (!camera.IsPositionBehind(target)) Arrow(origin, camera.UnprojectPosition(target) / extent, lightColor);
                }
            }
        }

        string projection = camera.Projection == Camera3D.ProjectionType.Perspective ? $"{camera.Fov:F1}° perspective" :
            $"{camera.Projection} · size {camera.Size:F2}";
        string activeCamera = !fallback && camera.GetParent() is BasicActorRuntime { actor: { } actor }
            ? actor.display_name : fallback ? "Viewport camera" : "Scene camera";
        string note = $"{activeCamera} · {projection} · {lightCount} lights · {shadowCount} shadow catchers · {reflectorCount} reflection catchers";
        return new Overlay(note + $" · {proxyCount} occlusion proxy meshes\nMint: camera center · yellow: lights · amber: shadow planes · blue: reflection planes · pink: proxy bounds", guides.ToArray());

        void ProxyBox(Aabb bounds, Transform3D transform)
        {
            for (int corner = 0; corner < 8; corner++)
                for (int axis = 1; axis <= 4; axis <<= 1)
                    if ((corner & axis) == 0)
                        Segment(transform * bounds.GetEndpoint(corner),
                            transform * bounds.GetEndpoint(corner | axis), proxyColor);
        }

        void Segment(Vector3 from, Vector3 to, Color color)
        {
            // Clip to the near plane before projection so a crossing edge never flips across the image.
            float near = Math.Max(.0001f, camera.Near);
            var forward = -view.Basis.Z;
            float start = forward.Dot(from - view.Origin), end = forward.Dot(to - view.Origin);
            if (start <= near && end <= near) return;
            if (start < near) from = from.Lerp(to, (near - start) / (end - start));
            else if (end < near) to = to.Lerp(from, (near - end) / (start - end));
            guides.Add(new Guide(camera.UnprojectPosition(from) / extent, camera.UnprojectPosition(to) / extent, color));
        }

        void Arrow(Vector2 from, Vector2 to, Color color)
        {
            guides.Add(new Guide(from, to, color));
            var direction = to - from;
            if (direction.LengthSquared() < .00001f) return;
            float head = Math.Min(.013f, direction.Length() * .35f);
            var back = -direction.Normalized() * head;
            guides.Add(new Guide(to, to + back.Rotated(.55f), color));
            guides.Add(new Guide(to, to + back.Rotated(-.55f), color));
        }
    }
}
