using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TimelinePhysicsOperations
{
    // A linked target's authored pivot can lie outside its current collision
    // surface after a dent or carve. Only extend a missed ray through the
    // bounds of that target's actual attached damage geometry, never beyond
    // a free endpoint and never synthesize an impact at the pivot.
    private static float BoltDamagedTargetReach(KiwiTimelinePhysics owner, string id, Vector3 endpoint, Vector3 direction)
    {
        if (id.Length == 0 || !owner.states.TryGetValue(id, out var raw)) return 0;
        using var state = raw.AsGodotDictionary();
        if (!state.GetValueOrDefault("active", false).AsBool() ||
            state.GetValueOrDefault("destruction_detached", false).AsBool() ||
            !state.TryGetValue("destruction_geometry", out var damage) ||
            damage.VariantType != Variant.Type.Dictionary) return 0;
        using var geometry = damage.AsGodotDictionary();
        using var rows = geometry.GetValueOrDefault("rows", new GArray()).AsGodotArray();
        if (rows.Count == 0 || rows.Count > 96) return 0;
        Transform3D pose = state["pose"].AsTransform3D();
        if (!pose.IsFinite()) return 0;
        float reach = 0;
        int vertices = 0;
        foreach (var value in rows)
        {
            using var piece = value.AsGodotDictionary();
            if (piece.GetValueOrDefault("mesh").AsGodotObject() is not Resource mesh) continue;
            Vector3 center = piece.GetValueOrDefault("center", Vector3.Zero).AsVector3();
            if (!center.IsFinite()) continue;
            var points = mesh.Get("vertices").AsVector3Array();
            if (points.Length > 65536 - vertices) return 0;
            vertices += points.Length;
            foreach (Vector3 point in points)
            {
                if (!point.IsFinite()) continue;
                float distance = (pose * (point + center) - endpoint).Dot(direction);
                if (float.IsFinite(distance)) reach = Math.Max(reach, distance);
            }
        }
        return reach > 0 ? reach + .002f : 0;
    }

    private void ApplyBoltStrikeImpacts(KiwiTimelinePhysics owner, ActorData actor, ActorClip clip, Settings row,
        ParticleCueGraph? graph, string emitter, double before, double after, double time, double dt)
    {
        float energy = ParticleEmitterStack.Number(row, "bolt_damage_energy", 0, 0, 100000);
        uint mask = unchecked((uint)row.GetValueOrDefault("bolt_damage_mask", 1L).AsInt64());
        if (energy <= 0 || mask == 0 || _stepScene is not { } scene || !owner.world.space.IsValid) return;
        double start = ParticleEmitterStack.Number(row, "start", 0, 0, 86400);
        double end = ParticleEmitterStack.Number(row, "end", -1, -1, 86400);
        double repeat = ParticleEmitterStack.Number(row, "bolt_repeat", 0, 0, 120);
        if (repeat < .05 || row.GetValueOrDefault("bolt_continuous", false).AsBool()) repeat = 0;
        var windows = new List<ParticleCueGraph.WaveWindow>();
        Func<ParticleCueGraph.SceneQuery, IReadOnlyList<ParticleCueGraph.SceneCue>>? cues =
            graph?.HasSceneSource(emitter) == true ? q => ParticlePhysicsCues(owner, actor, clip, time, q) : null;
        bool connected = graph != null && graph.TryWaveWindows(emitter, before - 1e-8, after, start, 86400, cues, windows);
        if (!connected) windows.Add(new ParticleCueGraph.WaveWindow(-1, start, 86400, 1, null, Vector3.Zero, ""));
        bool ownsInitial = time - dt < clip.start_time - 1e-8 || Math.Abs(time - dt - owner.origin) <= 1e-8;
        string startActor = row.GetValueOrDefault("bolt_start_actor", "").AsString();
        string endActor = row.GetValueOrDefault("bolt_end_actor", "").AsString();
        var candidates = row.GetValueOrDefault("bolt_targets", Array.Empty<string>()).AsStringArray();
        float radius = ParticleEmitterStack.Number(row, "bolt_target_radius", 10, .01f, 10000);
        var baseStart = ParticleEmitterStack.Vector(row, "offset", Vector3.Zero);
        var baseEnd = ParticleEmitterStack.Vector(row, "bolt_end", new Vector3(2, 1, 0));
        int strikes = 0;
        foreach (var window in windows.OrderBy(w => w.Start))
        {
            if (window.Start > after + 1e-8 || window.Amount <= 0) continue;
            double first = repeat > 0 ? Math.Max(0, Math.Ceiling((before - window.Start - 1e-8) / repeat)) : 0;
            double last = repeat > 0 ? Math.Floor((after - window.Start + 1e-8) / repeat) : 0;
            for (double pulse = first; pulse <= last && strikes < 16; pulse++)
            {
                double strike = window.Start + pulse * repeat;
                if (strike < before - 1e-8 || strike <= before + 1e-8 && !ownsInitial ||
                    strike > after + 1e-8 || strike >= window.Start + window.Lifetime ||
                    end >= 0 && strike >= end) continue;
                if (connected && graph!.TryWindow(emitter, strike, start, cues, out var visibleStart, out _, out _, out var amount,
                    out _, out _, out _) && (!double.IsFinite(visibleStart) || Math.Abs(visibleStart - window.Start) > 1e-6 || amount <= 0)) continue;
                double sceneAt = clip.start_time + (strike - clip.source_offset) / clip.playback_speed;
                if (!double.IsFinite(sceneAt)) continue;
                using var ancestry = new Settings();
                var pose = animated_world(owner, actor.id, sceneAt, true, ancestry);
                if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8) continue;
                var inverse = pose.AffineInverse();
                Vector3 origin = baseStart + window.Offset, destination = baseEnd + window.Offset;
                if (window.Position is { } position) { Vector3 local = inverse * position; origin += local; destination += local; }
                Vector3? Endpoint(string id)
                {
                    if (id.Length == 0 || !scene.Clips.TryGetValue(id, out var endpointClip) ||
                        sceneAt < endpointClip.start_time - 1e-8 || sceneAt >= endpointClip.start_time + endpointClip.duration ||
                        !scene.Actors.TryGetValue(id, out var endpointActor) || endpointActor.type_id.ToString().EndsWith("_2d", StringComparison.Ordinal)) return null;
                    using var parent = new Settings();
                    var point = inverse * animated_world(owner, id, sceneAt, true, parent).Origin;
                    return point.IsFinite() ? point : null;
                }
                origin = Endpoint(startActor) ?? origin;
                string linkedTarget = "";
                if (Endpoint(endActor) is { } linkedEnd) { destination = linkedEnd; linkedTarget = endActor; }
                float nearest = radius * radius;
                string selected = "";
                foreach (string id in candidates.Take(32))
                {
                    if (id == startActor || Endpoint(id) is not { } point) continue;
                    float distance = point.DistanceSquaredTo(origin);
                    if (distance <= .000001f || distance > nearest ||
                        distance == nearest && selected.Length > 0 && StringComparer.Ordinal.Compare(id, selected) >= 0) continue;
                    nearest = distance; selected = id; destination = point; linkedTarget = id;
                }
                Vector3 from = pose * origin, to = pose * destination, direction = (to - from).Normalized();
                if (!from.IsFinite() || !to.IsFinite() || direction.IsZeroApprox()) continue;
                var excluded = new Godot.Collections.Array<Rid>();
                foreach (string id in new[] { actor.id, actor.parent_id, startActor }.Distinct(StringComparer.Ordinal))
                {
                    if (owner.world.bodies.TryGetValue(id, out var raw) && raw.VariantType == Variant.Type.Dictionary)
                    { using var body = raw.AsGodotDictionary(); excluded.Add(body["rid"].AsRid()); }
                }
                var space = PhysicsServer3D.SpaceGetDirectState(owner.world.space);
                using var ray = PhysicsRayQueryParameters3D.Create(from, to + direction * .001f, mask, excluded);
                using var hit = space.IntersectRay(ray);
                strikes++;
                void Deposit(Settings contact, string requiredTarget = "")
                {
                    if (contact.Count == 0 ||
                        !owner.world.owners.TryGetValue(contact["rid"].AsRid(), out var ownerId)) return;
                    string id = ownerId.AsString();
                    if (requiredTarget.Length > 0 && id != requiredTarget) return;
                    if (!owner.states.TryGetValue(id, out var rawState)) return;
                    using var target = rawState.AsGodotDictionary();
                    if (!target["active"].AsBool()) return;
                    using var impacts = target.GetValueOrDefault("destruction_impacts", new GArray()).AsGodotArray();
                    if (impacts.Count < 16)
                        impacts.Add(new Settings { ["point"] = contact["position"], ["normal"] = contact["normal"], ["energy"] = energy * window.Amount });
                    target["destruction_impacts"] = impacts;
                }
                if (hit.Count > 0) { Deposit(hit); continue; }
                float extension = BoltDamagedTargetReach(owner, linkedTarget, to, direction);
                if (extension <= 0) continue;
                Vector3 extendedEnd = to + direction * extension;
                if (!extendedEnd.IsFinite()) continue;
                using var extendedRay = PhysicsRayQueryParameters3D.Create(from, extendedEnd, mask, excluded);
                using var extendedHit = space.IntersectRay(extendedRay);
                // A miss through a hole or an unrelated collider behind the
                // authored endpoint must not become fabricated target damage.
                Deposit(extendedHit, linkedTarget);
            }
        }
    }
}
