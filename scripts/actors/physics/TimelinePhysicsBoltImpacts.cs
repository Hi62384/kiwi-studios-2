using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class TimelinePhysicsOperations
{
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
                origin = Endpoint(startActor) ?? origin; destination = Endpoint(endActor) ?? destination;
                float nearest = radius * radius;
                string selected = "";
                foreach (string id in candidates.Take(32))
                {
                    if (id == startActor || Endpoint(id) is not { } point) continue;
                    float distance = point.DistanceSquaredTo(origin);
                    if (distance <= .000001f || distance > nearest ||
                        distance == nearest && selected.Length > 0 && StringComparer.Ordinal.Compare(id, selected) >= 0) continue;
                    nearest = distance; selected = id; destination = point;
                }
                Vector3 from = pose * origin, to = pose * destination, direction = (to - from).Normalized();
                if (!from.IsFinite() || !to.IsFinite() || direction.IsZeroApprox()) continue;
                using var excluded = new Godot.Collections.Array<Rid>();
                foreach (string id in new[] { actor.id, actor.parent_id, startActor }.Distinct(StringComparer.Ordinal))
                {
                    if (owner.world.bodies.TryGetValue(id, out var raw) && raw.VariantType == Variant.Type.Dictionary)
                    { using var body = raw.AsGodotDictionary(); excluded.Add(body["rid"].AsRid()); }
                }
                using var ray = PhysicsRayQueryParameters3D.Create(from, to + direction * .001f, mask, excluded);
                using var hit = PhysicsServer3D.SpaceGetDirectState(owner.world.space).IntersectRay(ray);
                strikes++;
                if (hit.Count == 0) continue;
                Rid rid = hit["rid"].AsRid();
                foreach (var entry in owner.world.bodies)
                {
                    using var body = entry.Value.AsGodotDictionary();
                    if (body["rid"].AsRid() != rid) continue;
                    if (!owner.states.TryGetValue(entry.Key, out var rawState)) break;
                    using var target = rawState.AsGodotDictionary();
                    if (!target["active"].AsBool()) break;
                    using var impacts = target.GetValueOrDefault("destruction_impacts", new GArray()).AsGodotArray();
                    if (impacts.Count < 16)
                        impacts.Add(new Settings { ["point"] = hit["position"], ["normal"] = hit["normal"], ["energy"] = energy * window.Amount });
                    target["destruction_impacts"] = impacts;
                    break;
                }
            }
        }
    }
}
