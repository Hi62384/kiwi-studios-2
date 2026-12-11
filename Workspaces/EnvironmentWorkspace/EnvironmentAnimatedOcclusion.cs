using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed class EnvironmentAnimatedOcclusion
{
    internal const int MaximumBoxes = 16;
    internal readonly record struct BoxFrame(Transform3D EnvironmentToBox, Vector3 Up, Vector3 Half)
    {
        internal bool Covers(Vector3 probe)
        {
            var origin = EnvironmentToBox * probe;
            double start = .0001, end = 4096;
            for (int axis = 0; axis < 3; axis++)
            {
                double position = origin[axis], direction = Up[axis], extent = Half[axis];
                if (Math.Abs(direction) < 1e-9)
                {
                    if (position < -extent || position > extent) return false;
                    continue;
                }
                double a = (-extent - position) / direction, b = (extent - position) / direction;
                start = Math.Max(start, Math.Min(a, b));
                end = Math.Min(end, Math.Max(a, b));
                if (end < start) return false;
            }
            return true;
        }
    }

    private readonly record struct Source(string ActorId, ActorClip Clip, Transform3D Relative, Vector3 Half);
    private readonly Func<double, BoxFrame[]> _sample;
    private BoxFrame[][] _frames = Array.Empty<BoxFrame[]>();
    internal int Signature { get; }
    internal double[] Events { get; }
    internal Rid[] Exclusions { get; }

    internal EnvironmentAnimatedOcclusion(int signature, double[] events, Func<double, BoxFrame[]> sample, Rid[] exclusions)
    { Signature = signature; Events = events; _sample = sample; Exclusions = exclusions; }

    internal void Prepare(IReadOnlyList<double> times)
    {
        _frames = new BoxFrame[times.Count][];
        for (int i = 0; i < times.Count; i++) _frames[i] = _sample(times[i]);
    }

    internal bool Covers(int interval, Vector3 point)
    {
        if ((uint)interval >= (uint)_frames.Length || !point.IsFinite()) return false;
        foreach (var box in _frames[interval]) if (box.Covers(point)) return true;
        return false;
    }

    internal static EnvironmentAnimatedOcclusion? Capture(KiwiEnvironmentRuntime environment, IEnumerable<PhysicsBody3D> bodies)
    {
        if (environment.GetParent() is not EnvironmentActorRuntime { actor: { } environmentActor } owner) return null;
        var viewport = environment.GetViewport();
        var editor = environment.GetTree().GetNodesInGroup("actor_timeline_editors").OfType<ActorTimelineEditor>()
            .FirstOrDefault(candidate => candidate.runtime_holder?.GetViewport() == viewport && candidate.physics._model != null);
        if (editor == null || editor.runtime_holder is not { } holder || !Valid(owner.GlobalTransform)) return null;
        var sources = new List<Source>(MaximumBoxes);
        var exclusions = new List<Rid>(MaximumBoxes);
        var relativeEnvironment = owner.GlobalTransform.AffineInverse() * environment.GlobalTransform;
        var hash = new HashCode();
        hash.Add(relativeEnvironment); hash.Add(holder.GlobalTransform);
        hash.Add(editor.physics.signature);
        // Do not allocate/sort thousands of generated terrain body paths.
        // Only scene-actor collider candidates can supply authored history.
        var authoredBodies = bodies.Where(body => GodotObject.IsInstanceValid(body) && body.IsInsideTree() &&
                body is StaticBody3D && (body.CollisionLayer & EnvironmentPrecipitationSurfaces.CollisionMask) != 0)
            .Select(body => (Body: body, Actor: FindActor(body)))
            .Where(candidate => candidate.Actor != null && candidate.Actor is not EnvironmentActorRuntime)
            .OrderBy(candidate => candidate.Body.GetPath().ToString(), StringComparer.Ordinal);
        foreach (var candidateBody in authoredBodies)
        {
            // A supported collider is an authored rigid box (or several
            // boxes) on a scene actor. Do not reinterpret simulated rigid
            // bodies, arbitrary meshes, deformers, or mixed shape owners.
            var body = candidateBody.Body;
            if (body.ProcessMode == Node.ProcessModeEnum.Disabled || !body.CanProcess()) continue;
            var actor = candidateBody.Actor;
            if (actor is null || actor is EnvironmentActorRuntime || actor.actor is not { } data ||
                !Valid(actor.GlobalTransform) || editor.model.clip_for_actor_id(data.id) is not { } clip ||
                !double.IsFinite(clip.start_time) || !double.IsFinite(clip.duration) || clip.duration <= 0) continue;
            using var physics = data.get_value("physics", new Godot.Collections.Dictionary()).AsGodotDictionary();
            if (physics.GetValueOrDefault("enabled", false).AsBool()) continue;
            var candidates = new List<Source>();
            bool unsupported = false;
            foreach (var child in body.GetChildren())
            {
                if (child is CollisionPolygon3D) { unsupported = true; break; }
                if (child is not CollisionShape3D shape || shape.Disabled) continue;
                if (shape.Shape is not BoxShape3D box || !box.Size.IsFinite() || box.Size.X <= 0 ||
                    box.Size.Y <= 0 || box.Size.Z <= 0 || !Valid(shape.GlobalTransform))
                { unsupported = true; break; }
                var relative = actor.GlobalTransform.AffineInverse() * shape.GlobalTransform;
                candidates.Add(new Source(data.id, clip, relative, box.Size * .5f));
                if (sources.Count + candidates.Count > MaximumBoxes) { unsupported = true; break; }
            }
            if (unsupported || candidates.Count == 0) continue;
            sources.AddRange(candidates); exclusions.Add(body.GetRid());
            hash.Add(body.GetInstanceId());
            foreach (var candidate in candidates)
            { hash.Add(candidate.ActorId); hash.Add(candidate.Relative); hash.Add(candidate.Half); }
            if (sources.Count >= MaximumBoxes) break;
        }
        if (sources.Count == 0) return null;

        // Include every transform/remote-driver track that can change the
        // captured actors' authored poses (including parents). No live
        // simulation state is read for historical timestamps.
        var events = new SortedSet<double>();
        void Event(double at)
        {
            if (!double.IsFinite(at) || at < 0) return;
            events.Add(at);
            if (events.Count > 160) events.Remove(events.Min);
        }
        foreach (var data in editor.model.actors)
        {
            if (editor.model.clip_for_actor_id(data.id) is not { } clip ||
                !double.IsFinite(clip.playback_speed) || clip.playback_speed == 0) continue;
            hash.Add(data.id); hash.Add(data.parent_id); hash.Add(clip.start_time); hash.Add(clip.duration);
            hash.Add(clip.source_offset); hash.Add(clip.playback_speed);
            Event(clip.start_time); Event(clip.start_time + clip.duration);
            foreach (string property in new[] { "position", "rotation", "scale", "remote_actor", "set_position", "set_rotation", "set_scale", "model_basis_residual" })
                hash.Add(GD.Hash(data.get_value(new StringName(property))));
            foreach (var track in data.animation_tracks)
            {
                if (track.path.Length != 1 || track.path[0] is not ("position" or "rotation" or "scale" or "remote_actor" or "set_position" or "set_rotation" or "set_scale")) continue;
                hash.Add(track.path[0]); hash.Add(track.component); hash.Add(GD.Hash(track.component_base));
                foreach (var key in track.keys)
                {
                    hash.Add(key.time); hash.Add(GD.Hash(key.value)); hash.Add(key.interpolation); hash.Add(key.attenuation);
                    hash.Add(key.curve_template); hash.Add(key.curve_adjustment);
                    if (key.value_curve is { } curve)
                        for (int p = 0; p < curve.PointCount; p++)
                        { hash.Add(curve.GetPointPosition(p)); hash.Add(curve.GetPointLeftTangent(p)); hash.Add(curve.GetPointRightTangent(p)); }
                    Event(clip.start_time + (key.time - clip.source_offset) / clip.playback_speed);
                }
            }
        }

        return new EnvironmentAnimatedOcclusion(hash.ToHashCode(), events.ToArray(), At, exclusions.ToArray());

        BoxFrame[] At(double time)
        {
            var environmentPose = holder.GlobalTransform * editor.physics.animated_world(environmentActor.id, time, false) * relativeEnvironment;
            if (!Valid(environmentPose)) return Array.Empty<BoxFrame>();
            var boxes = new List<BoxFrame>(sources.Count);
            var poses = new Dictionary<string, Transform3D>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                if (!source.Clip.contains_time(time)) continue;
                if (!poses.TryGetValue(source.ActorId, out var actorPose))
                {
                    actorPose = holder.GlobalTransform * editor.physics.animated_world(source.ActorId, time, false);
                    poses[source.ActorId] = actorPose;
                }
                var pose = actorPose * source.Relative;
                if (!Valid(pose)) continue;
                var inverse = pose.AffineInverse();
                boxes.Add(new BoxFrame(inverse * environmentPose, inverse.Basis * Vector3.Up, source.Half));
            }
            return boxes.ToArray();
        }
    }

    private static ActorRuntime? FindActor(PhysicsBody3D body)
    {
        for (Node? parent = body.GetParent(); parent != null; parent = parent.GetParent())
            if (parent is ActorRuntime actor) return actor;
        return null;
    }

    private static bool Valid(Transform3D pose) => pose.IsFinite() && Math.Abs(pose.Basis.Determinant()) > 1e-8f;
}
