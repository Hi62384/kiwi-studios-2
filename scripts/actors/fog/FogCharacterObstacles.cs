using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class FogMotionBridgeOperations
{
    // Capsule segments give articulated characters continuous coverage between
    // joints, without creating PhysicsServer shapes or rebuilding render meshes.
    // Only active clips are sampled; history is stored in the existing snapshots.
    private HashSet<string> RasterizeCharacters(KiwiTimelinePhysics controller, string id, string boundaryActor,
        double time, Settings values, Vector3 dimensions, int n, Transform3D inverse, Transform3D priorInverse,
        float motion, Vector3[] points, Settings previous, Settings next, byte[] solid, Vector3[] velocity,
        HashSet<string>? excluded = null)
    {
        var handled = new HashSet<string>(StringComparer.Ordinal);
        if (controller._model is not ActorTimeline model) return handled;
        double requestedRadius = N(values, "fog_character_radius", .12);
        float radius = (float)Math.Clamp(double.IsFinite(requestedRadius) ? requestedRadius : .12, .01, 2);
        int remaining = 512;
        string boundaryRig = boundaryActor.Length > 0 ? model.actor_for_id(boundaryActor)?.get_value("model_skeleton_actor", "").AsString() ?? "" : "";
        foreach (var actor in model.actors)
        {
            if (actor.id == id || actor.id == boundaryActor || actor.id == boundaryRig || excluded?.Contains(actor.id) == true) continue;
            var clip = model.clip_for_actor_id(actor.id);
            if (clip == null || time < clip.start_time || time >= clip.start_time + clip.duration) continue;
            using var bones = actor.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray();
            int count = Math.Min(128, bones.Count);
            if (bones.Count > count) controller._warn("Fog character collision uses up to 128 bones per rig.");
            if (count == 0) continue;
            if (count > remaining)
            {
                controller._warn("Fog character collision reached its 512-bone per-domain budget.");
                break;
            }
            remaining -= count;
            var current = new Vector3[count];
            var before = new Vector3[count];
            var valid = new bool[count];
            var parents = new int[count];
            for (int i = 0; i < count; i++)
            {
                using var bone = bones[i].AsGodotDictionary();
                string name = bone.GetValueOrDefault("name", "").AsString();
                parents[i] = bone.GetValueOrDefault("parent", -1).AsInt32();
                if (name.Length == 0) continue;
                var world = controller.bone_world(actor.id, name, time);
                if (!world.Origin.IsFinite()) continue;
                current[i] = inverse * world.Origin;
                if (!current[i].IsFinite()) continue;
                string key = "rig:" + actor.id + ":" + i;
                before[i] = previous.TryGetValue(key, out var old)
                    ? priorInverse * old.AsTransform3D().Origin : current[i];
                if (!before[i].IsFinite()) before[i] = current[i];
                next[key] = new Transform3D(Basis.Identity, world.Origin);
                valid[i] = true;
            }
            if (Array.Exists(valid, value => value)) handled.Add(actor.id);
            for (int i = 0; i < count; i++)
            {
                if (!valid[i]) continue;
                int parent = parents[i];
                if ((uint)parent >= (uint)count || !valid[parent]) parent = i;
                RasterizeCharacterSegment(current[parent], current[i], before[parent], before[i],
                    radius, motion, dimensions, n, points, solid, velocity);
            }
        }
        return handled;
    }

    internal static void RasterizeCharacterSegment(Vector3 a, Vector3 b, Vector3 oldA, Vector3 oldB,
        float radius, float motion, Vector3 dimensions, int n, Vector3[] points, byte[] solid, Vector3[] velocity)
    {
        // Cell-diagonal padding gives conservative coverage even for limbs
        // thinner than a voxel; exact triangle/SDF collision is not needed.
        float padded = radius + (dimensions / n).Length() * .5f;
        var delta = b - a;
        float lengthSquared = delta.LengthSquared();
        if (!float.IsFinite(padded) || !float.IsFinite(lengthSquared)) return;
        var reach = Vector3.One * padded;
        var limit = Vector3.One * (n - 1);
        var low = ((a.Min(b) - reach) / dimensions + Vector3.One * .5f) * n - Vector3.One * .5f;
        var high = ((a.Max(b) + reach) / dimensions + Vector3.One * .5f) * n - Vector3.One * .5f;
        if (!low.IsFinite() || !high.IsFinite() || low.X > limit.X || low.Y > limit.Y || low.Z > limit.Z ||
            high.X < 0 || high.Y < 0 || high.Z < 0) return;
        low = low.Floor().Clamp(Vector3.Zero, limit);
        high = high.Ceil().Clamp(Vector3.Zero, limit);
        for (int z = (int)low.Z; z <= (int)high.Z; z++)
        for (int y = (int)low.Y; y <= (int)high.Y; y++)
        for (int x = (int)low.X; x <= (int)high.X; x++)
        {
            int i = x + n * (y + n * z);
            var point = points[i] * dimensions;
            float t = lengthSquared > 0 ? Math.Clamp((point - a).Dot(delta) / lengthSquared, 0, 1) : 0;
            var nearest = a.Lerp(b, t);
            if (point.DistanceSquaredTo(nearest) > padded * padded) continue;
            solid[i] = 1;
            // Interpolate the two endpoint displacements, preserving both
            // translation and a changing limb pose across a fixed step.
            var speed = (nearest - oldA.Lerp(oldB, t)) * motion;
            if (speed.IsFinite() && speed.LengthSquared() > velocity[i].LengthSquared()) velocity[i] = speed;
        }
    }
}
