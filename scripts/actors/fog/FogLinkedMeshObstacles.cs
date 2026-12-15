using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMotionBridgeOperations
{
    // The explicitly linked closed meshes use the same bounded posed geometry
    // snapshots and occupancy cache as mesh-defined fog volumes. No authored
    // scene collider or mesh resource is changed.
    private HashSet<string>? RasterizeLinkedMeshObstacles(KiwiTimelinePhysics controller, string fogId,
        string boundaryActor, double time, Settings values, Transform3D domain, Transform3D priorInverse,
        Vector3 dimensions, float motion, Vector3[] points, int[] neighbors, Settings previous, Settings next,
        byte[] solid, Vector3[] velocities)
    {
        if (controller._model is not ActorTimeline model) return null;
        HashSet<string>? handled = null;
        var candidates = new List<ActorData>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool Active(ActorData actor)
        {
            var clip = model.clip_for_actor_id(actor.id);
            return clip != null && time >= clip.start_time && time < clip.start_time + clip.duration;
        }
        foreach (string slot in FogMotionDefinition.MeshObstacleSlots)
        {
            string targetId = values.GetValueOrDefault(slot, "").AsString();
            if (targetId.Length == 0 || targetId == fogId || targetId == boundaryActor) continue;
            var target = model.actor_for_id(targetId);
            if (target == null)
            { controller._warn("A linked fog mesh obstacle is missing."); continue; }
            if (!Active(target)) continue;

            // Imported models expose a Point3D root and separate mesh
            // actors. Resolve the hierarchy at the historical time rather
            // than attempting to voxelize the root's empty display node.
            if (target.scene_instance_root || target.type_id.ToString() == "point_3d")
            {
                var descendants = new HashSet<string>(StringComparer.Ordinal) { target.id };
                var frontier = new Queue<string>();
                frontier.Enqueue(target.id);
                var parts = new List<ActorData>();
                bool overBudget = false;
                while (frontier.Count > 0 && !overBudget)
                {
                    string parent = frontier.Dequeue();
                    foreach (var child in model.actors)
                    {
                        if (child.parent_id != parent || !descendants.Add(child.id)) continue;
                        if (descendants.Count > 256) { overBudget = true; break; }
                        if (!Active(child)) continue;
                        if (child.type_id.ToString() is "basic_mesh" or "basic_shape")
                        {
                            parts.Add(child);
                            if (parts.Count > 16) { overBudget = true; break; }
                        }
                        frontier.Enqueue(child.id);
                    }
                }
                if (overBudget)
                {
                    controller._warn("Fog obstacle groups support up to 16 active meshes and 256 hierarchy nodes; select smaller subgroups.");
                    continue;
                }
                if (parts.Count == 0)
                { controller._warn("The linked fog obstacle group has no active mesh children."); continue; }
                foreach (var part in parts)
                    if (part.id != fogId && part.id != boundaryActor && seen.Add(part.id))
                        candidates.Add(part);
                continue;
            }
            if (seen.Add(target.id)) candidates.Add(target);
        }
        foreach (var actor in candidates)
        {
            string id = actor.id;

            var pose = controller.animated_world(id, time, true);
            if (controller.states.TryGetValue(id, out var rawState))
            {
                using var body = rawState.AsGodotDictionary();
                if (body.GetValueOrDefault("active", false).AsBool() &&
                    body.GetValueOrDefault("initialized", false).AsBool() &&
                    (body.GetValueOrDefault("type", -1).AsInt32() is 0 or 2))
                    pose = body.GetValueOrDefault("pose", pose).AsTransform3D();
            }
            string historyKey = "mesh-obstacle:" + id;
            // At forward steps the previous pose is usually still in the
            // bounded deformation cache. Sample it before the current pose.
            using var priorGeometry = motion > 0 &&
                previous.TryGetValue(historyKey + ":time", out var oldTime) &&
                previous.TryGetValue(historyKey + ":pose", out var oldPose) &&
                double.IsFinite(oldTime.AsDouble()) && oldTime.AsDouble() < time
                ? FogActorOperations.PrepareHistoricalActorBoundary(actor, controller._runtime(id) as ActorRuntime,
                    oldPose.AsTransform3D(), controller, oldTime.AsDouble(), true) : null;
            using var prepared = FogActorOperations.PrepareHistoricalActorBoundary(
                actor, controller._runtime(id) as ActorRuntime, pose, controller, time);
            string error = prepared.GetValueOrDefault("error", "").AsString();
            var texture = prepared.GetValueOrDefault("texture", default).AsGodotObject() as Texture3D;
            if (error.Length > 0 || texture == null)
            {
                controller._warn("Posed fog obstacle: " + (error.Length > 0 ? error : "No closed occupancy."));
                // Keep ordinary primitive or rig proxies when the chosen
                // geometry cannot be represented, rather than dropping them.
                continue;
            }
            var map = prepared["world_to_unit"].AsTransform3D();
            if (!FogUsableTransform(map)) { controller._warn("Invalid posed fog obstacle transform."); continue; }
            using var slices = prepared["slices"].AsGodotArray();
            // CPU simulation must not query GPU texture dimensions: some
            // render backends cannot create native fog textures.
            if (!FogExclusionVoxels.ValidSlices(slices))
            { controller._warn("Invalid posed fog obstacle voxel data."); continue; }
            var voxels = FogExclusionVoxels.Read(texture, slices);
            var localToUnit = map * domain;
            Transform3D? oldUnitToLocal = null;
            if (previous.TryGetValue(historyKey, out var prior))
            {
                var oldMap = prior.AsTransform3D();
                if (FogUsableTransform(oldMap))
                    oldUnitToLocal = priorInverse * oldMap.AffineInverse();
            }
            next[historyKey] = map;
            FogMeshSurfaceMotion? surfaceMotion = null;
            if (prepared.GetValueOrDefault("motion_mesh", default).AsGodotObject() is ArrayMesh currentMesh)
            {
                next[historyKey + ":time"] = time;
                next[historyKey + ":pose"] = pose;
                if (oldUnitToLocal.HasValue && priorGeometry != null &&
                    priorGeometry.GetValueOrDefault("motion_mesh", default).AsGodotObject() is ArrayMesh priorMesh)
                {
                    if (prepared["motion_source"].AsInt64() != priorGeometry["motion_source"].AsInt64())
                    {
                        // A switched source is not a deformation of the
                        // preceding surface; do not invent correspondence.
                        oldUnitToLocal = null;
                    }
                    else if (currentMesh != priorMesh)
                    {
                        surfaceMotion = FogMeshSurfaceMotion.Create(currentMesh, domain.AffineInverse() *
                            prepared["motion_pose"].AsTransform3D(), priorMesh,
                            priorInverse * priorGeometry["motion_pose"].AsTransform3D());
                    }
                }
            }
            RasterizeLinkedOccupancy(voxels, localToUnit, oldUnitToLocal, dimensions,
                motion, points, solid, velocities, surfaceMotion, neighbors);
            handled ??= new HashSet<string>(StringComparer.Ordinal);
            handled.Add(id);
            var rigValue = actor.values.GetValueOrDefault("model_skeleton_actor", default(Variant));
            string rig = rigValue.VariantType is Variant.Type.String or Variant.Type.StringName ? rigValue.AsString() : "";
            if (rig.Length > 0) handled.Add(rig);
        }
        return handled;
    }

    // Rigid motion retains the existing normalized transform. For a
    // deforming mesh, boundary cells use matching triangle surface motion.
    // Interior cells and exhausted/unsupported queries retain the bounded
    // affine fallback; the pressure solver only uses exposed solid faces.
    internal static void RasterizeLinkedOccupancy(FogExclusionVoxels voxels, Transform3D localToUnit,
        Transform3D? oldUnitToLocal, Vector3 dimensions, float motion, Vector3[] points,
        byte[] solid, Vector3[] velocities, FogMeshSurfaceMotion? surfaceMotion = null, int[]? neighbors = null)
    {
        if (!FogUsableTransform(localToUnit) || !dimensions.IsFinite() ||
            dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0 ||
            points.Length != solid.Length || points.Length != velocities.Length) return;
        bool moving = oldUnitToLocal is { } previous && FogUsableTransform(previous) && float.IsFinite(motion) && motion > 0;
        var localSolid = moving && surfaceMotion != null && neighbors?.Length == points.Length * 6
            ? new byte[points.Length] : null;
        for (int i = 0; i < points.Length; i++)
        {
            var local = points[i] * dimensions;
            var unit = localToUnit * local;
            if (!unit.IsFinite() || unit.X < 0 || unit.Y < 0 || unit.Z < 0 ||
                unit.X > 1 || unit.Y > 1 || unit.Z > 1 || voxels.Sample(unit) <= .5f) continue;
            solid[i] = 1;
            if (!moving) continue;
            if (localSolid != null) { localSolid[i] = 1; continue; }
            var speed = (local - oldUnitToLocal!.Value * unit) * motion;
            if (speed.IsFinite() && speed.LengthSquared() > velocities[i].LengthSquared()) velocities[i] = speed;
        }
        if (localSolid == null) return;
        int remaining = FogMeshSurfaceMotion.MaximumCellQueries;
        for (int i = 0; i < localSolid.Length; i++)
        {
            if (localSolid[i] == 0) continue;
            var local = points[i] * dimensions;
            var speed = (local - oldUnitToLocal!.Value * (localToUnit * local)) * motion;
            bool exposed = false;
            for (int side = 0; side < 6; side++)
            {
                int neighbor = neighbors![i * 6 + side];
                if (neighbor < 0 || localSolid[neighbor] == 0) { exposed = true; break; }
            }
            if (exposed && remaining > 0)
            {
                remaining--;
                if (surfaceMotion!.TryVelocity(local, motion, out var actual)) speed = actual;
            }
            if (speed.IsFinite() && speed.LengthSquared() > velocities[i].LengthSquared()) velocities[i] = speed;
        }
    }
}
