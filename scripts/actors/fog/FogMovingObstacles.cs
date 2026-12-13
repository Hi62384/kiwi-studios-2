using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMotionBridgeOperations
{
    // Judge invertibility relative to the basis scale, not world units: a
    // uniformly small collider is still a valid obstacle.
    private static bool FogUsableTransform(Transform3D transform)
    {
        if (!transform.IsFinite()) return false;
        var basis = transform.Basis;
        double scale = (double)basis.X.Length() * basis.Y.Length() * basis.Z.Length();
        double determinant = basis.Determinant();
        return double.IsFinite(scale) && scale > 0 && double.IsFinite(determinant) &&
            Math.Abs(determinant) > scale * 1e-7 && transform.AffineInverse().IsFinite();
    }

    public void obstacles(KiwiTimelinePhysics controller, string id, Settings state, Settings values, double dt) =>
        obstacles(controller, id, state, values, dt, double.IsFinite(controller.requested_time) ? controller.requested_time : 0);

    private void obstacles(KiwiTimelinePhysics controller, string id, Settings state, Settings values, double dt, double time)
    {
        int n = state["fog_n"].AsInt32();
        if (n is < 1 or > 32)
        {
            state["fog_transport_error"] = "Fog obstacle grid resolution is invalid.";
            return;
        }
        var points = FogTransportOperations.Topology(n).Positions;
        var solid = new byte[points.Length];
        var velocities = new Vector3[points.Length];
        using var previous = state["fog_obstacle_previous"].AsGodotDictionary();
        using var next = new Settings();
        var domain = state["fog_pose"].AsTransform3D();
        if (!FogUsableTransform(domain))
        {
            state["fog_transport_error"] = "Fog obstacle update skipped because the fog domain transform is invalid.";
            return;
        }
        var previousDomain = state.GetValueOrDefault("fog_obstacle_domain", domain).AsTransform3D();
        state["fog_obstacle_domain"] = domain;
        if (values.GetValueOrDefault("fog_obstacles", true).AsBool())
        {
            var inverseDomain = domain.AffineInverse();
            // Boundary velocities are in grid coordinates. Compare against
            // the previous domain frame when the fog volume itself moves.
            var previousInverseDomain = !state.GetValueOrDefault("fog_world_window", false).AsBool() && FogUsableTransform(previousDomain)
                ? previousDomain.AffineInverse() : inverseDomain;
            var dimensions = state["fog_size"].AsVector3();
            if (!dimensions.IsFinite() || dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0)
            {
                state["fog_transport_error"] = "Fog obstacle grid dimensions are invalid.";
                return;
            }
            double strength = N(values, "fog_obstacle_motion", 1);
            float motion = dt > 0 && double.IsFinite(dt) && double.IsFinite(strength) ? (float)(strength / dt) : 0;
            if (!float.IsFinite(motion)) motion = 0;
            string boundaryActor = (int)N(values, "shape", 3) == 7
                ? values.GetValueOrDefault("boundary_actor", "").AsString() : "";
            var meshActors = RasterizeLinkedMeshObstacles(controller, id, boundaryActor, time, values,
                domain, previousInverseDomain, dimensions, motion, points, previous, next, solid, velocities);
            bool characterProxies = values.GetValueOrDefault("fog_character_proxies", true).AsBool();
            var handledRigs = characterProxies
                ? RasterizeCharacters(controller, id, boundaryActor, time, values, dimensions, n, inverseDomain, previousInverseDomain,
                    motion, points, previous, next, solid, velocities, meshActors) : null;
            var sets = new List<Settings> { controller.world.bodies };
            if (values.GetValueOrDefault("fog_character_proxies", true).AsBool())
                sets.Add(controller.fluid.proxies.bodies);
            for (int setIndex = 0; setIndex < sets.Count; setIndex++)
            {
                var entries = sets[setIndex];
                foreach (var item in entries)
                {
                    string key = item.Key.AsString();
                    using var entry = item.Value.AsGodotDictionary();
                    // The chosen mesh defines the *inside* of the domain;
                    // treating its actor as an ordinary filled collider too
                    // would incorrectly mark the entire interior solid.
                    if (key == id || meshActors?.Contains(key) == true ||
                        (boundaryActor.Length > 0 && key == boundaryActor) ||
                        key.StartsWith("@probe:", StringComparison.Ordinal) ||
                        !entry.GetValueOrDefault("enabled", false).AsBool()) continue;
                    // Bone segments are sampled directly by fog; do not add
                    // the shared fluid joint spheres a second time. Retain
                    // the shared particle proxies for cloth, rope and soft bodies.
                    if (setIndex == 1 && controller.fluid.proxy_owners.TryGetValue(key, out var ownerId))
                    {
                        string proxyActor = ownerId.AsString();
                        if (proxyActor == boundaryActor || proxyActor == id || meshActors?.Contains(proxyActor) == true) continue;
                        if (handledRigs?.Contains(proxyActor) == true) continue;
                    }
                    var pose = entry.GetValueOrDefault("pose", Transform3D.Identity).AsTransform3D();
                    using var pieces = entry.TryGetValue("compound", out var compound) ? compound.AsGodotArray() :
                        new GArray { new Settings { ["shape"] = entry["shape"], ["offset"] = entry["offset"] } };
                    int pieceIndex = 0;
                    foreach (var element in pieces)
                    {
                        // Bodies and deformable proxies can share an ID, and
                        // compound offsets may themselves change over time.
                        string historyKey = $"{setIndex}:{key}:{pieceIndex++}";
                        using var part = element.AsGodotDictionary();
                        var shape = part["shape"].As<Shape3D>();
                        if (shape == null) continue;
                        var offset = part["offset"].AsTransform3D();
                        var worldPose = pose * offset;
                        var current = inverseDomain * worldPose;
                        if (!FogUsableTransform(current)) continue;
                        next[historyKey] = worldPose;
                        // A newly created or re-enabled part has no motion
                        // history; don't inject an artificial first-frame wake.
                        var prior = previous.TryGetValue(historyKey, out var oldPose)
                            ? previousInverseDomain * oldPose.AsTransform3D() : current;
                        if (!FogUsableTransform(prior)) prior = current;
                        if (shape is ConcavePolygonShape3D mesh)
                        {
                            if (!RasterizeMeshObstacle(mesh, current, prior, dimensions, n, motion, points, solid, velocities))
                                controller._warn("Fog mesh obstacle exceeds the voxelization budget. Split or simplify its collision mesh.");
                            continue;
                        }
                        var box = bounds(shape);
                        if (shape is ConvexPolygonShape3D hull && ConvexPlanes(hull).Length == 0)
                        {
                            controller._warn("Fog cannot voxelize this convex collider: its hull is degenerate or exceeds the geometry budget.");
                            continue;
                        }
                        if (!box.Position.IsFinite() || !box.Size.IsFinite() ||
                            box.Size.X <= 0 || box.Size.Y <= 0 || box.Size.Z <= 0)
                        {
                            controller._warn("Fog obstacles require a supported primitive, convex collider, or triangle mesh.");
                            continue;
                        }
                        RasterizeObstacle(shape, box, current, prior, dimensions, n, motion, points, solid, velocities);
                    }
                }
            }
        }
        // A mesh-defined fog region also bounds the transport grid.  This is
        // independent of the optional scene-collider setting: its exterior is
        // not part of the authored fog volume.
        if ((int)N(values, "shape", 3) == 7)
        {
            string targetId = values.GetValueOrDefault("boundary_actor", "").AsString();
            bool actorBoundary = targetId.Length > 0;
            using var prepared = actorBoundary
                ? FogActorOperations.PrepareActorBoundary(controller._runtime(targetId) as ActorRuntime,
                    controller.animated_world(targetId, time, true), controller, time)
                : _mesh.prepare(values.GetValueOrDefault("boundary_mesh", "").AsString());
            string error = prepared.GetValueOrDefault("error", "").AsString();
            if (error.Length > 0)
            {
                state["fog_transport_error"] = "Fog boundary: " + error;
                return;
            }
            using var slices = prepared.GetValueOrDefault("slices", new GArray()).AsGodotArray();
            var texture = prepared.GetValueOrDefault("texture", default).AsGodotObject() as Texture3D;
            var dimensions = state["fog_size"].AsVector3();
            if (texture == null || slices.Count == 0 || !dimensions.IsFinite() || dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0)
            {
                state["fog_transport_error"] = "Fog mesh boundary data or domain dimensions are invalid.";
                return;
            }
            var voxels = FogExclusionVoxels.Read(texture, slices);
            var map = actorBoundary ? prepared["world_to_unit"].AsTransform3D() : Transform3D.Identity;
            bool hadPrevious = actorBoundary && state.ContainsKey("fog_boundary_to_unit") &&
                FogUsableTransform(state["fog_boundary_to_unit"].AsTransform3D()) && FogUsableTransform(previousDomain);
            var oldToWorld = hadPrevious ? state["fog_boundary_to_unit"].AsTransform3D().AffineInverse() : Transform3D.Identity;
            var oldDomainInverse = hadPrevious ? (state.GetValueOrDefault("fog_world_window", false).AsBool()
                ? domain.AffineInverse() : previousDomain.AffineInverse()) : Transform3D.Identity;
            double boundaryMotion = N(values, "fog_obstacle_motion", 1);
            double inverseStep = hadPrevious && double.IsFinite(dt) && dt > 0 && double.IsFinite(boundaryMotion)
                ? Math.Max(0, boundaryMotion) / dt : 0;
            for (int i = 0; i < points.Length; i++)
            {
                var local = points[i] * dimensions;
                var unit = actorBoundary ? map * (domain * local) : points[i] + Vector3.One * .5f;
                bool inside = unit.IsFinite() && unit.X >= 0 && unit.Y >= 0 && unit.Z >= 0 &&
                    unit.X <= 1 && unit.Y <= 1 && unit.Z <= 1 && voxels.Sample(unit) > .5f;
                if (inside) continue;
                solid[i] = 1;
                if (inverseStep <= 0 || !unit.IsFinite()) continue;
                var oldLocal = oldDomainInverse * (oldToWorld * unit);
                var velocity = (local - oldLocal) * (float)inverseStep;
                if (velocity.IsFinite()) velocities[i] = velocity;
            }
            if (actorBoundary) state["fog_boundary_to_unit"] = map;
            else state.Remove("fog_boundary_to_unit");
        }
        else
        {
            state.Remove("fog_boundary_to_unit");
            // In open mode a primitive is an initial density shape inside
            // the transport window. In sealed mode its actual surface is the
            // physical enclosure, not the surrounding rectangular grid.
            int shape = (int)N(values, "shape", 3);
            if ((int)N(values, "fog_boundaries") == 1 && shape is 0 or 1 or 2 or 5 or 6)
            {
                var dimensions = state["fog_size"].AsVector3();
                if (!dimensions.IsFinite() || dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0)
                {
                    state["fog_transport_error"] = "Fog primitive boundary dimensions are invalid.";
                    return;
                }
                int primitive = shape switch { 0 => 2, 1 => 4, 2 => 3, 5 => 1, 6 => 5, _ => 0 };
                for (int i = 0; i < points.Length; i++)
                {
                    if (_field.shape_distance(points[i] * dimensions, dimensions, primitive) <= 0) continue;
                    solid[i] = 1;
                    // The enclosure is stationary in its own local frame;
                    // scene obstacle velocities must not drive its exterior.
                    velocities[i] = Vector3.Zero;
                }
            }
        }
        state["fog_obstacle_previous"] = next;
        _solver.set_obstacles(state, solid, velocities);
    }

    private void RasterizeObstacle(Shape3D shape, Aabb box, Transform3D current, Transform3D prior,
        Vector3 dimensions, int n, float motion, Vector3[] points, byte[] solid, Vector3[] velocities)
    {
        Vector3 cell = dimensions / n;
        var inverse = current.AffineInverse();
        var padding = (inverse.Basis.X.Abs() * cell.X + inverse.Basis.Y.Abs() * cell.Y +
            inverse.Basis.Z.Abs() * cell.Z) * .5f;
        var region = new Aabb(current * box.Position, Vector3.Zero);
        for (int corner = 1; corner < 8; corner++)
            region = region.Expand(current * box.GetEndpoint(corner));
        var low = ((region.Position / dimensions + Vector3.One * .5f) * n - Vector3.One * .5f).Floor().Max(Vector3.Zero);
        var high = ((region.End / dimensions + Vector3.One * .5f) * n + Vector3.One * .5f).Ceil().Min(Vector3.One * (n - 1));
        // Approximate equality hides real movement at small scales, even
        // when a short timestep makes that movement a significant velocity.
        bool moving = motion != 0 && current != prior;
        for (int z = (int)low.Z; z <= (int)high.Z; z++)
        for (int y = (int)low.Y; y <= (int)high.Y; y++)
        for (int x = (int)low.X; x <= (int)high.X; x++)
        {
            int index = x + n * (y + n * z);
            var point = points[index] * dimensions;
            var local = inverse * point;
            if (!contains(shape, local, padding)) continue;
            solid[index] = 1;
            if (!moving) continue;
            var velocity = (point - prior * local) * motion;
            if (!velocity.IsFinite()) continue;
            if (velocity.LengthSquared() > velocities[index].LengthSquared()) velocities[index] = velocity;
        }
    }
}
