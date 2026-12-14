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
        Vector3 dimensions, float motion, Vector3[] points, Settings previous, Settings next,
        byte[] solid, Vector3[] velocities)
    {
        if (controller._model is not ActorTimeline model) return null;
        HashSet<string>? handled = null;
        foreach (string slot in FogMotionDefinition.MeshObstacleSlots)
        {
            string id = values.GetValueOrDefault(slot, "").AsString();
            if (id.Length == 0 || id == fogId || id == boundaryActor || handled?.Contains(id) == true) continue;
            var actor = model.actor_for_id(id);
            var clip = model.clip_for_actor_id(id);
            if (actor == null || clip == null)
            { controller._warn("A linked fog mesh obstacle is missing."); continue; }
            if (time < clip.start_time || time >= clip.start_time + clip.duration) continue;

            var pose = controller.animated_world(id, time, true);
            if (controller.states.TryGetValue(id, out var rawState))
            {
                using var body = rawState.AsGodotDictionary();
                if (body.GetValueOrDefault("active", false).AsBool() &&
                    body.GetValueOrDefault("initialized", false).AsBool() &&
                    (body.GetValueOrDefault("type", -1).AsInt32() is 0 or 2))
                    pose = body.GetValueOrDefault("pose", pose).AsTransform3D();
            }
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
            string historyKey = "mesh-obstacle:" + id;
            var localToUnit = map * domain;
            Transform3D? oldUnitToLocal = null;
            if (previous.TryGetValue(historyKey, out var prior))
            {
                var oldMap = prior.AsTransform3D();
                if (FogUsableTransform(oldMap))
                    oldUnitToLocal = priorInverse * oldMap.AffineInverse();
            }
            next[historyKey] = map;
            RasterizeLinkedOccupancy(voxels, localToUnit, oldUnitToLocal, dimensions,
                motion, points, solid, velocities);
            handled ??= new HashSet<string>(StringComparer.Ordinal);
            handled.Add(id);
            string rig = actor.get_value("model_skeleton_actor", "").AsString();
            if (rig.Length > 0) handled.Add(rig);
        }
        return handled;
    }

    // Occupancy uses the actual posed closed shape. Motion follows its
    // normalized bounds between steps (an approximation for local deformation,
    // not per-vertex surface velocity). Rigid translation/rotation is preserved.
    internal static void RasterizeLinkedOccupancy(FogExclusionVoxels voxels, Transform3D localToUnit,
        Transform3D? oldUnitToLocal, Vector3 dimensions, float motion, Vector3[] points,
        byte[] solid, Vector3[] velocities)
    {
        if (!FogUsableTransform(localToUnit) || !dimensions.IsFinite() ||
            dimensions.X <= 0 || dimensions.Y <= 0 || dimensions.Z <= 0 ||
            points.Length != solid.Length || points.Length != velocities.Length) return;
        bool moving = oldUnitToLocal is { } previous && FogUsableTransform(previous) && float.IsFinite(motion) && motion > 0;
        for (int i = 0; i < points.Length; i++)
        {
            var local = points[i] * dimensions;
            var unit = localToUnit * local;
            if (!unit.IsFinite() || unit.X < 0 || unit.Y < 0 || unit.Z < 0 ||
                unit.X > 1 || unit.Y > 1 || unit.Z > 1 || voxels.Sample(unit) <= .5f) continue;
            solid[i] = 1;
            if (!moving) continue;
            var speed = (local - oldUnitToLocal!.Value * unit) * motion;
            if (speed.IsFinite() && speed.LengthSquared() > velocities[i].LengthSquared()) velocities[i] = speed;
        }
    }
}
