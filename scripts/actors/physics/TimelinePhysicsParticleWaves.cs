using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class TimelinePhysicsOperations
{
    internal static bool HasParticleWaveImpact(ActorData actor)
    {
        if (actor.type_id != "particles_3d") return false;
        if (actor.animation_tracks.Any(track => track.path is ["emitter_stack", "rows", _, ("wave_physics" or "bolt_damage_energy")])) return true;
        if (!actor.values.TryGetValue(ParticleEmitterStack.Property, out var raw) ||
            raw.VariantType != Variant.Type.Dictionary) return false;
        using var stack = raw.AsGodotDictionary();
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var entry in rows)
        {
            if (entry.Value.VariantType != Variant.Type.Dictionary) continue;
            using var row = entry.Value.AsGodotDictionary();
            if (row.GetValueOrDefault("wave_physics", false).AsBool() || row.GetValueOrDefault("bolt_damage_energy", 0.0).AsDouble() > 0) return true;
        }
        return false;
    }

    internal static string[] ParticleWaveSceneSources(ActorData actor)
    {
        if (!HasParticleWaveImpact(actor)) return Array.Empty<string>();
        var data = actor.get_value(ParticleEmitterStack.Property);
        if (data.VariantType != Variant.Type.Dictionary) return Array.Empty<string>();
        using var stack = data.AsGodotDictionary();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        var linked = new HashSet<string>(graph.Count == 0 ? Array.Empty<string>() : ParticleCueGraph.Compile(graph).SceneSourceActors(), StringComparer.Ordinal);
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var raw in rows.Values)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            if (row.GetValueOrDefault("render_mode", 0).AsInt32() != ParticleBolt.LayerKind) continue;
            foreach (string field in new[] { "bolt_start_actor", "bolt_end_actor" })
            {
                string id = row.GetValueOrDefault(field, "").AsString();
                if (id.Length > 0) linked.Add(id);
            }
            foreach (string id in row.GetValueOrDefault("bolt_targets", Array.Empty<string>()).AsStringArray().Take(32))
                if (id.Length > 0) linked.Add(id);
        }
        return linked.ToArray();
    }

    private IReadOnlyList<ParticleCueGraph.SceneCue> ParticlePhysicsCues(KiwiTimelinePhysics owner, ActorData actor,
        ActorClip clip, double time, ParticleCueGraph.SceneQuery query)
    {
        if (query.Source.Kind == "timeline_marker")
            return TimelineEditorOperations.TimelineMarkerCue(owner._model as ActorTimeline, clip, query,
                at => owner.animated_world(actor.id, at, true).Origin);
        if (query.Source.Kind is not ("lightning" or "weather_override_key" or "rain_override_key" or "wind_override_key"
            or "clip_start" or "clip_end" or "keyframe_pulse" or "any_keyframe"))
            return TimelineEditorOperations.DestructionCues(owner.states, clip, time, query.Source, query);
        string target = query.Source.Actor;
        if (_stepScene is not { } scene || !scene.Clips.TryGetValue(target, out var sourceClip))
            return [];
        if (query.Source.Kind is "clip_start" or "clip_end" or "keyframe_pulse" or "any_keyframe")
            return TimelineEditorOperations.TimelineCues(scene.Actors.GetValueOrDefault(target), sourceClip, clip, query,
                at => owner.animated_world(target, at, true));
        if (owner._runtime(target) is not EnvironmentActorRuntime source)
            return Array.Empty<ParticleCueGraph.SceneCue>();
        (Transform3D Source, Vector3 Receiver) Poses(double at) =>
            (owner.animated_world(target, at, true), owner.animated_world(actor.id, at, true).Origin);
        return query.Source.Kind == "lightning" ? TimelineEditorOperations.LightningCues(source, sourceClip, clip, query, Poses)
            : TimelineEditorOperations.WeatherKeyCues(source, sourceClip, clip, query, Poses);
    }

    private void ApplyParticleWaveImpacts(KiwiTimelinePhysics owner, Settings configs, Settings preceding,
        double time, double dt)
    {
        foreach (var id in configs.Keys)
        {
            using var config = configs[id].AsGodotDictionary();
            int type = config["type"].AsInt32();
            if (type is not (6 or 7)) continue;
            using var fluid = owner.states[id].AsGodotDictionary();
            string prefix = type == 6 ? "fluid" : "powder";
            fluid[prefix + "_pending_waves"] = new Godot.Collections.Array();
            if (fluid.TryGetValue(prefix + "_wave_hits", out var rawHits) && rawHits.VariantType == Variant.Type.Dictionary)
            {
                using var hits = rawHits.AsGodotDictionary();
                foreach (var key in hits.Keys.ToArray())
                {
                    using var entry = hits[key].AsGodotDictionary();
                    if (entry.GetValueOrDefault("expiry", 0.0).AsDouble() < time - dt) hits.Remove(key);
                }
                fluid[prefix + "_wave_hits"] = hits;
            }
        }
        if (_stepScene is not { } scene || scene.WaveSources.Count == 0 || !double.IsFinite(time) || !double.IsFinite(dt) || dt <= 0) return;
        var windows = new List<ParticleCueGraph.WaveWindow>();
        foreach (var actor in scene.WaveSources)
        {
            if (!scene.Clips.TryGetValue(actor.id, out var clip) || !double.IsFinite(clip.start_time) ||
                !double.IsFinite(clip.duration) || clip.duration <= 0 || !double.IsFinite(clip.start_time + clip.duration) ||
                !double.IsFinite(clip.playback_speed) || !double.IsFinite(clip.source_offset) || clip.playback_speed == 0 ||
                time < clip.start_time || time - dt >= clip.start_time + clip.duration) continue;
            double sampledTime = Math.Min(time, Math.BitDecrement(clip.start_time + clip.duration));
            double localTime = clip.local_time(sampledTime);
            double priorTime = clip.local_time(Math.Max(time - dt, clip.start_time));
            bool reversed = clip.playback_speed < 0;
            double intervalStart = Math.Min(priorTime, localTime), intervalEnd = Math.Max(priorTime, localTime);
            using var values = ActorAnimation.sampled_values(actor, localTime);
            if (!values.GetValueOrDefault("emitting", true).AsBool()) continue;
            using var stack = values.GetValueOrDefault(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
            using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            using var graphData = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            var graph = graphData.Count > 0 ? ParticleCueGraph.Compile(graphData) : null;
            using var ancestry = new Settings();
            var emitterPose = animated_world(owner, actor.id, sampledTime, true, ancestry);
            if (!emitterPose.IsFinite() || Math.Abs(emitterPose.Basis.Determinant()) < 1e-8) continue;
            var inverse = emitterPose.AffineInverse();
            using var previousAncestry = new Settings();
            var previousPose = animated_world(owner, actor.id, Math.Max(time - dt, clip.start_time), true, previousAncestry);
            if (!previousPose.IsFinite() || Math.Abs(previousPose.Basis.Determinant()) < 1e-8) previousPose = emitterPose;
            var previousInverse = previousPose.AffineInverse();
            var order = stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray();
            foreach (string id in order.Take(ParticleEmitterStack.MaximumEmitters).Distinct(StringComparer.Ordinal))
            {
                if (!rows.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
                using var row = raw.AsGodotDictionary();
                if (row.GetValueOrDefault("enabled", true).AsBool() && row.GetValueOrDefault("render_mode", 0).AsInt32() == ParticleBolt.LayerKind)
                {
                    if (!reversed) ApplyBoltStrikeImpacts(owner, actor, clip, row, graph, id, intervalStart, intervalEnd, time, dt);
                    continue;
                }
                if (!row.GetValueOrDefault("enabled", true).AsBool() ||
                    !row.GetValueOrDefault("wave_physics", false).AsBool() ||
                    row.GetValueOrDefault("render_mode", 0).AsInt32() is not (1 or 2)) continue;
                double startOffset = row.GetValueOrDefault("start", 0.0).AsDouble();
                float baseStrength = Mathf.Clamp(row.GetValueOrDefault("wave_impulse", 8f).AsSingle(), 0f, 10000f);
                double baseLifetime = Math.Clamp(row.GetValueOrDefault("lifetime", .7).AsDouble(), .05, 30);
                if (!double.IsFinite(startOffset) || !double.IsFinite(baseLifetime) || !float.IsFinite(baseStrength) ||
                    baseStrength <= 0) continue;
                if (graph == null || !graph.TryWaveWindows(id, intervalStart, intervalEnd, startOffset, baseLifetime,
                    graph.HasSceneSource(id) ? query => ParticlePhysicsCues(owner, actor, clip, time, query) : null,
                    windows))
                {
                    windows.Clear();
                    if (startOffset <= intervalEnd && startOffset + baseLifetime > intervalStart)
                        windows.Add(new ParticleCueGraph.WaveWindow(-1, startOffset, baseLifetime, 1, null, Vector3.Zero, ""));
                }
                if (windows.Count == 0) continue;
                double end = row.GetValueOrDefault("end", -1.0).AsDouble();
                float entryRadius = Mathf.Clamp(row.GetValueOrDefault("radius", .1f).AsSingle(), .001f, 10000f);
                float speed = Mathf.Clamp(row.GetValueOrDefault("velocity", 4f).AsSingle(), 0f, 10000f);
                float falloff = Mathf.Clamp(row.GetValueOrDefault("wave_falloff", 1f).AsSingle(), 0f, 8f);
                float occlusion = Mathf.Clamp(row.GetValueOrDefault("wave_occlusion", 0f).AsSingle(), 0f, 1f);
                bool shapeContact = row.GetValueOrDefault("wave_shape_contact", false).AsBool();
                bool affectFluid = row.GetValueOrDefault("wave_fluid", false).AsBool();
                bool affectPowder = row.GetValueOrDefault("wave_powder", false).AsBool();
                uint mask = unchecked((uint)row.GetValueOrDefault("wave_mask", 1L).AsInt64());
                var baseOffset = row.GetValueOrDefault("offset", Vector3.Zero).AsVector3();
                if (!double.IsFinite(end) || !float.IsFinite(entryRadius) || !float.IsFinite(speed) ||
                    !float.IsFinite(falloff) || !float.IsFinite(occlusion) || !baseOffset.IsFinite()) continue;
                foreach (var window in windows)
                {
                    double start = window.Start;
                    double lifetime = end >= 0 ? Math.Min(window.Lifetime, end - start) : window.Lifetime;
                    if (lifetime <= 0 || intervalStart >= start + lifetime || intervalEnd < start) continue;
                    float before = priorTime <= start ? 0 : entryRadius + speed * (float)Math.Min(lifetime, priorTime - start);
                    float after = localTime < start ? 0 : entryRadius + speed * (float)Math.Min(lifetime, localTime - start);
                    float reach = entryRadius + speed * (float)lifetime;
                    var offset = baseOffset + window.Offset;
                    var previousOffset = offset;
                    if (window.Position is { } point) { offset += inverse * point; previousOffset += previousInverse * point; }
                    if (!offset.IsFinite() || !previousOffset.IsFinite() || !float.IsFinite(before) || !float.IsFinite(after) || !float.IsFinite(reach)) continue;
                    string waveId = FormattableString.Invariant(
                        $"{actor.id}/{id}/{window.Route}/{start:R}/{window.EventId}");
                    double remaining = reversed ? localTime - start : start + lifetime - localTime;
                    double expiry = sampledTime + Math.Max(0, remaining) / Math.Abs(clip.playback_speed);
                    ImpulseAcrossWave(owner, configs, preceding, waveId, time - dt, expiry, emitterPose, inverse, offset,
                        previousPose, previousInverse, previousOffset,
                        before, after, reach, baseStrength * window.Amount, falloff, mask, occlusion, reversed, shapeContact,
                        affectFluid, affectPowder, Math.Max(0, sampledTime - Math.Max(time - dt, clip.start_time)));
                }
            }
        }
    }

    private static void ImpulseAcrossWave(KiwiTimelinePhysics owner, Settings configs, Settings preceding,
        string waveId, double previousTime, double expiry, Transform3D emitter, Transform3D inverse, Vector3 offset,
        Transform3D previousEmitter, Transform3D previousInverse, Vector3 previousOffset,
        float before, float after, float reach, float strength, float falloff, uint mask, float occlusion, bool reversed, bool shapeContact,
        bool affectFluid, bool affectPowder, double sceneStep)
    {
        foreach (var id in configs.Keys)
        {
            using var config = configs[id].AsGodotDictionary();
            if (!config["collision"].AsBool() || (unchecked((uint)config["layer"].AsInt32()) & mask) == 0) continue;
            using var target = owner.states[id].AsGodotDictionary();
            int particleType = config["type"].AsInt32();
            if (affectFluid && particleType == 6 || affectPowder && particleType == 7)
            {
                string pendingKey = particleType == 6 ? "fluid_pending_waves" : "powder_pending_waves";
                using var pending = target.GetValueOrDefault(pendingKey, new Godot.Collections.Array()).AsGodotArray();
                pending.Add(new Settings { ["id"] = waveId, ["previous_time"] = previousTime, ["expiry"] = expiry,
                    ["emitter"] = emitter, ["inverse"] = inverse, ["offset"] = offset,
                    ["previous_emitter"] = previousEmitter, ["previous_inverse"] = previousInverse, ["previous_offset"] = previousOffset,
                    ["before"] = before, ["after"] = after, ["reach"] = reach, ["strength"] = strength, ["falloff"] = falloff,
                    ["mask"] = (long)mask, ["occlusion"] = occlusion, ["reversed"] = reversed, ["scene_step"] = sceneStep,
                    ["shape_contact"] = shapeContact });
                target[pendingKey] = pending;
                continue;
            }
            if (!target["responds"].AsBool()) continue;
            var pose = target["pose"].AsTransform3D();
            if (!pose.IsFinite()) continue;
            var previousBodyPose = preceding.GetValueOrDefault(id, pose).AsTransform3D();
            var previousBody = previousBodyPose.Origin;
            var bodyCenter = pose.Origin;
            var farther = previousInverse * previousBody - previousOffset;
            var local = inverse * bodyCenter - offset;
            float previousExtent = 0, extent = 0;
            if (shapeContact && owner.world.bodies.TryGetValue(id, out var bodyValue) && bodyValue.VariantType == Variant.Type.Dictionary)
            {
                using var body = bodyValue.AsGodotDictionary();
                if (body.TryGetValue("compound", out var compoundValue) && compoundValue.VariantType == Variant.Type.Array)
                {
                    using var parts = compoundValue.AsGodotArray();
                    previousExtent = WaveCompoundExtent(parts, previousBodyPose, previousInverse, farther);
                    extent = WaveCompoundExtent(parts, pose, inverse, local);
                }
                else if (body.GetValueOrDefault("shape").As<Shape3D>() is Shape3D shape)
                {
                    var shapeOffset = body.GetValueOrDefault("offset", Transform3D.Identity).AsTransform3D();
                    var priorShape = previousBodyPose * shapeOffset;
                    var currentShape = pose * shapeOffset;
                    if (priorShape.IsFinite() && currentShape.IsFinite())
                    {
                        previousBody = priorShape.Origin; bodyCenter = currentShape.Origin;
                        farther = previousInverse * previousBody - previousOffset;
                        local = inverse * bodyCenter - offset;
                        previousExtent = WaveShapeExtent(shape, previousInverse.Basis * priorShape.Basis, farther);
                        extent = WaveShapeExtent(shape, inverse.Basis * currentShape.Basis, local);
                    }
                }
            }
            float firstRadius = reversed ? Math.Max(0, before - previousExtent) : before + previousExtent;
            float lastRadius = reversed ? Math.Max(0, after - extent) : after + extent;
            float crossing;
            if (!reversed && before == 0 && previousExtent > 0 && farther.Length() <= previousExtent)
                crossing = 0;
            else if (!WaveCrossing(farther, local, firstRadius, lastRadius, reversed, out crossing)) continue;
            Vector3 impact = farther.Lerp(local, crossing);
            float centerDistance = impact.Length();
            float surfaceExtent = Mathf.Lerp(previousExtent, extent, crossing);
            float distance = reversed ? centerDistance + surfaceExtent : Math.Max(0, centerDistance - surfaceExtent);
            if (!float.IsFinite(distance) || !float.IsFinite(centerDistance) || centerDistance < .0001f) continue;
            using var hits = target.GetValueOrDefault("particle_wave_hits", new Settings()).AsGodotDictionary();
            if (hits.ContainsKey(waveId)) continue;
            float weight = Mathf.Pow(Mathf.Clamp(1 - distance / reach, 0, 1), falloff);
            if (occlusion > 0)
            {
                var waveCenter = (previousEmitter * previousOffset).Lerp(emitter * offset, crossing);
                var bodyContact = previousBody.Lerp(bodyCenter, crossing);
                if (Occluded(owner, id, waveCenter, bodyContact, mask)) weight *= 1 - occlusion;
            }
            if (weight > 0)
            {
                var direction = (emitter.Basis * impact).Normalized() * (reversed ? -1 : 1);
                float mass = config["mass"].AsSingle(); var velocity = target["v"].AsVector3();
                if (!float.IsFinite(mass) || !velocity.IsFinite() || !direction.IsFinite()) continue;
                var updated = velocity + direction * (strength * weight / Mathf.Max(.001f, mass));
                if (!updated.IsFinite()) continue;
                target["v"] = updated;
                target["sleep"] = 0.0;
            }
            foreach (var expired in hits.Keys.Where(key => hits[key].AsDouble() < previousTime).ToArray())
                hits.Remove(expired);
            hits[waveId] = expiry;
            target["particle_wave_hits"] = hits;
        }
    }

    internal static void ApplyPendingFluidWaves(KiwiTimelinePhysics owner, Variant id, Settings state, Settings config, double at, double dt)
        => ApplyPendingParticleWaves(owner, id, state, config, at, dt, false);

    internal static void ApplyPendingPowderWaves(KiwiTimelinePhysics owner, Variant id, Settings state, Settings config, double at, double dt)
        => ApplyPendingParticleWaves(owner, id, state, config, at, dt, true);

    private static void ApplyPendingParticleWaves(KiwiTimelinePhysics owner, Variant id, Settings state, Settings config, double at, double dt, bool powder)
    {
        string prefix = powder ? "powder" : "fluid";
        using var pending = state.GetValueOrDefault(prefix + "_pending_waves", new Godot.Collections.Array()).AsGodotArray();
        if (pending.Count == 0)
        {
            state.Remove(prefix + "_wave_kick_indices"); state.Remove(prefix + "_wave_kick_times"); state.Remove(prefix + "_wave_kick_values");
            return;
        }
        var kicks = new List<(int Index, double Time, Vector3 Delta)>();
        var points = state.GetValueOrDefault("points", Array.Empty<Vector3>()).AsVector3Array();
        var velocities = state.GetValueOrDefault("velocities", Array.Empty<Vector3>()).AsVector3Array();
        var ids = state.GetValueOrDefault(prefix + "_ids", Array.Empty<int>()).AsInt32Array();
        var births = state.GetValueOrDefault(prefix + "_birth_times", Array.Empty<double>()).AsFloat64Array();
        bool needShapes = false;
        if (powder) foreach (var value in pending)
        {
            using var wave = value.AsGodotDictionary();
            if (wave.GetValueOrDefault("shape_contact", false).AsBool()) { needShapes = true; break; }
        }
        var radii = needShapes ? state.GetValueOrDefault("powder_radii", Array.Empty<float>()).AsFloat32Array() : Array.Empty<float>();
        float aspect = 1;
        if (needShapes && owner.prototypes.TryGetValue(id, out var raw))
        {
            using var prototype = raw.AsGodotDictionary();
            if (prototype.GetValueOrDefault("actor").As<ActorData>() is ActorData actor)
            {
                using var values = ActorAnimation.sampled_values(actor, at);
                aspect = PowderGrainContactShape.Aspect(values);
            }
        }
        var orientations = needShapes && aspect > 1 ? PowderAngularMotion.ReadOrientations(state, radii.Length) : Array.Empty<Vector4>();
        foreach (var value in pending)
        {
            using var wave = value.AsGodotDictionary();
            ApplyWaveToFluid(owner, id, state, config, wave["id"].AsString(), wave["previous_time"].AsDouble(), wave["expiry"].AsDouble(),
                wave["emitter"].AsTransform3D(), wave["inverse"].AsTransform3D(), wave["offset"].AsVector3(),
                wave["previous_emitter"].AsTransform3D(), wave["previous_inverse"].AsTransform3D(), wave["previous_offset"].AsVector3(),
                wave["before"].AsSingle(), wave["after"].AsSingle(), wave["reach"].AsSingle(), wave["strength"].AsSingle(),
                wave["falloff"].AsSingle(), unchecked((uint)wave["mask"].AsInt64()), wave["occlusion"].AsSingle(),
                wave["reversed"].AsBool(), wave["scene_step"].AsDouble(), at, dt, kicks, powder,
                wave.GetValueOrDefault("shape_contact", false).AsBool() ? radii : Array.Empty<float>(), orientations, aspect,
                points, velocities, ids, births);
        }
        kicks.Sort((a, b) => { int order = a.Time.CompareTo(b.Time); return order != 0 ? order : a.Index.CompareTo(b.Index); });
        state[prefix + "_wave_kick_indices"] = kicks.Select(kick => kick.Index).ToArray();
        state[prefix + "_wave_kick_times"] = kicks.Select(kick => kick.Time).ToArray();
        state[prefix + "_wave_kick_values"] = kicks.Select(kick => kick.Delta).ToArray();
        state[prefix + "_pending_waves"] = new Godot.Collections.Array();
    }

    private static void ApplyWaveToFluid(KiwiTimelinePhysics owner, Variant id, Settings state, Settings config,
        string waveId, double previousTime, double expiry, Transform3D emitter, Transform3D inverse, Vector3 offset,
        Transform3D previousEmitter, Transform3D previousInverse, Vector3 previousOffset,
        float before, float after, float reach, float strength, float falloff, uint mask, float occlusion, bool reversed, double sceneStep,
        double at, double fluidStep, List<(int Index, double Time, Vector3 Delta)> kicks, bool powder,
        float[] radii, Vector4[] orientations, float aspect, Vector3[] points, Vector3[] velocities, int[] ids, double[] births)
    {
        if (!state.GetValueOrDefault("active", false).AsBool() || config["mode"].AsInt32() is not (1 or 2) ||
            !double.IsFinite(sceneStep) || sceneStep <= 0 || !owner.prototypes.TryGetValue(id, out var rawPrototype)) return;
        using var prototype = rawPrototype.AsGodotDictionary();
        var clip = prototype.GetValueOrDefault("clip").As<ActorClip>();
        if (clip == null || !double.IsFinite(clip.playback_speed) || clip.playback_speed <= 0) return;
        string prefix = powder ? "powder" : "fluid";
        if (points.Length == 0 || velocities.Length != points.Length || ids.Length != points.Length) return;
        using var hits = state.GetValueOrDefault(prefix + "_wave_hits", new Settings()).AsGodotDictionary();
        foreach (var old in hits.Keys.ToArray())
        {
            using var entry = hits[old].AsGodotDictionary();
            if (entry.GetValueOrDefault("expiry", 0.0).AsDouble() < previousTime) hits.Remove(old);
        }
        using var saved = hits.GetValueOrDefault(waveId, new Settings()).AsGodotDictionary();
        var seen = new HashSet<int>(saved.GetValueOrDefault("ids", Array.Empty<int>()).AsInt32Array());
        bool changed = false;
        double advance = sceneStep * clip.playback_speed;
        if (!double.IsFinite(advance) || advance <= 0 || advance > float.MaxValue) return;
        for (int i = 0; i < points.Length; i++)
        {
            if (seen.Contains(ids[i]) || !points[i].IsFinite() || !velocities[i].IsFinite()) continue;
            double birth = i < births.Length && double.IsFinite(births[i]) ? births[i] : at - fluidStep;
            double activeStart = Math.Max(at - advance, birth);
            double birthFraction = Math.Clamp((activeStart - (at - advance)) / advance, 0, 1);
            if (birthFraction >= 1) continue;
            double elapsedBeforeWave = Math.Max(0, activeStart - Math.Max(birth, at - fluidStep));
            Vector3 initial = points[i] + velocities[i] * (float)elapsedBeforeWave;
            Vector3 predicted = initial + velocities[i] * (float)(advance * (1 - birthFraction));
            if (!predicted.IsFinite()) continue;
            var startPose = birthFraction > 0 ? previousEmitter.InterpolateWith(emitter, (float)birthFraction) : previousEmitter;
            if (!startPose.IsFinite() || Math.Abs(startPose.Basis.Determinant()) < 1e-8f) continue;
            var startInverse = birthFraction > 0 ? startPose.AffineInverse() : previousInverse;
            var startOffset = previousOffset.Lerp(offset, (float)birthFraction);
            Vector3 from = startInverse * initial - startOffset;
            Vector3 to = inverse * predicted - offset;
            float startRadius = Mathf.Lerp(before, after, (float)birthFraction);
            float grainRadius = i < radii.Length && float.IsFinite(radii[i]) ? Math.Max(0, radii[i]) : 0;
            Vector3 grainAxis = i < orientations.Length ? new Basis(PowderAngularMotion.Orientation(orientations[i])) * Vector3.Up : Vector3.Up;
            float extentFrom = GrainWaveExtent(grainRadius, aspect, grainAxis, startInverse.Basis, from);
            float extentTo = GrainWaveExtent(grainRadius, aspect, grainAxis, inverse.Basis, to);
            float startFront = reversed ? Math.Max(0, startRadius - extentFrom) : startRadius + extentFrom;
            float endFront = reversed ? Math.Max(0, after - extentTo) : after + extentTo;
            float crossing;
            if (!reversed && startRadius == 0 && extentFrom > 0 && from.Length() <= extentFrom) crossing = 0;
            else if (!WaveCrossing(from, to, startFront, endFront, reversed, out crossing)) continue;
            Vector3 impact = from.Lerp(to, crossing);
            float centerDistance = impact.Length();
            float extent = Mathf.Lerp(extentFrom, extentTo, crossing);
            float distance = reversed ? centerDistance + extent : Math.Max(0, centerDistance - extent);
            if (!float.IsFinite(distance) || !float.IsFinite(centerDistance) || centerDistance < .0001f) continue;
            float weight = Mathf.Pow(Mathf.Clamp(1 - distance / reach, 0, 1), falloff);
            if (occlusion > 0)
            {
                Vector3 center = (startPose * startOffset).Lerp(emitter * offset, crossing);
                if (Occluded(owner, id, center, initial.Lerp(predicted, crossing), mask)) weight *= 1 - occlusion;
            }
            Vector3 direction = (emitter.Basis * impact).Normalized() * (reversed ? -1 : 1);
            Vector3 delta = direction * (strength * weight);
            double impactTime = at - advance + advance * (birthFraction + (1 - birthFraction) * crossing);
            if (!direction.IsFinite() || !delta.IsFinite() || !double.IsFinite(impactTime)) continue;
            kicks.Add((i, impactTime, delta)); seen.Add(ids[i]); changed = true;
        }
        if (changed)
        {
            saved["expiry"] = expiry; saved["ids"] = seen.OrderBy(value => value).ToArray();
            hits[waveId] = saved;
        }
        state[prefix + "_wave_hits"] = hits;
    }

    private static float GrainWaveExtent(float radius, float aspect, Vector3 axis, Basis worldToWave, Vector3 center)
    {
        if (radius <= 0 || !axis.IsFinite() || !worldToWave.IsFinite() || !center.IsFinite() || center.IsZeroApprox()) return 0;
        var direction = worldToWave.Transposed() * center.Normalized();
        if (!direction.IsFinite()) return 0;
        float extent = radius * (direction.Length() + Math.Max(0, aspect - 1) * Math.Abs(direction.Dot(axis)));
        return float.IsFinite(extent) ? extent : 0;
    }

    private static float WaveShapeExtent(Shape3D shape, Basis toWave, Vector3 center)
    {
        if (!center.IsFinite() || center.IsZeroApprox() || !toWave.IsFinite()) return 0;
        var direction = toWave.Transposed() * center.Normalized();
        if (!direction.IsFinite()) return 0;
        float extent = shape switch
        {
            SphereShape3D sphere => direction.Length() * sphere.Radius,
            BoxShape3D box => (Math.Abs(direction.X) * box.Size.X + Math.Abs(direction.Y) * box.Size.Y + Math.Abs(direction.Z) * box.Size.Z) * .5f,
            CapsuleShape3D capsule => direction.Length() * capsule.Radius + Math.Abs(direction.Y) * Math.Max(0, capsule.Height * .5f - capsule.Radius),
            CylinderShape3D cylinder => MathF.Sqrt(direction.X * direction.X + direction.Z * direction.Z) * cylinder.Radius + Math.Abs(direction.Y) * cylinder.Height * .5f,
            ConvexPolygonShape3D convex => WaveConvexExtent(convex, direction),
            _ => 0
        };
        return float.IsFinite(extent) && extent > 0 ? extent : 0;
    }

    private static float WaveConvexExtent(ConvexPolygonShape3D shape, Vector3 direction)
    {
        var points = shape.Points;
        if (points.Length == 0 || points.Length > 1024) return 0;
        float maximum = 0;
        foreach (var point in points)
        {
            if (!point.IsFinite()) continue;
            float projection = Math.Abs(point.Dot(direction));
            if (float.IsFinite(projection)) maximum = Math.Max(maximum, projection);
        }
        return maximum;
    }

    private static float WaveCompoundExtent(Godot.Collections.Array parts, Transform3D body, Transform3D inverse, Vector3 center)
    {
        if (!body.IsFinite() || !center.IsFinite() || center.IsZeroApprox()) return 0;
        var direction = center.Normalized();
        Vector3 origin = (inverse * body).Origin;
        float maximum = 0;
        // Keep this bounded for complex destructible bodies. Unsupported
        // shapes retain the center-based fallback instead of blocking a step.
        for (int index = 0; index < Math.Min(parts.Count, 256); index++)
        {
            if (parts[index].VariantType != Variant.Type.Dictionary) continue;
            using var part = parts[index].AsGodotDictionary();
            if (part.GetValueOrDefault("shape").As<Shape3D>() is not Shape3D shape) continue;
            var offset = part.GetValueOrDefault("offset", Transform3D.Identity).AsTransform3D();
            var transform = inverse * body * offset;
            if (!transform.IsFinite()) continue;
            float extent = WaveShapeExtent(shape, transform.Basis, center);
            if (extent <= 0) continue;
            float displaced = Math.Abs((transform.Origin - origin).Dot(direction)) + extent;
            if (float.IsFinite(displaced)) maximum = Math.Max(maximum, displaced);
        }
        return maximum;
    }

    private static bool WaveCrossing(Vector3 from, Vector3 to, float fromRadius, float toRadius,
        bool reversed, out float crossing)
    {
        crossing = 0;
        if (!from.IsFinite() || !to.IsFinite() || !float.IsFinite(fromRadius) || !float.IsFinite(toRadius) ||
            fromRadius < 0 || toRadius < 0) return false;
        double x = from.X, y = from.Y, z = from.Z;
        double dx = (double)to.X - x, dy = (double)to.Y - y, dz = (double)to.Z - z;
        double dr = (double)toRadius - fromRadius;
        double a = dx*dx + dy*dy + dz*dz - dr*dr;
        double b = 2 * (x*dx + y*dy + z*dz - fromRadius*dr);
        double c = x*x + y*y + z*z - (double)fromRadius*fromRadius;
        // A wave only hits as its front crosses the body in the direction of
        // playback; the hit cache handles subsequent contacts with that wave.
        if (reversed ? c >= 0 : c <= 0) return false;
        double first, second;
        if (Math.Abs(a) <= 1e-15 * Math.Max(1e-30, Math.Abs(b)))
        {
            if (b == 0) return false;
            first = second = -c / b;
        }
        else
        {
            double discriminant = b*b - 4*a*c;
            if (!double.IsFinite(discriminant) || discriminant < 0) return false;
            double root = Math.Sqrt(discriminant);
            // This form avoids losing the near root when b is large.
            double q = -.5 * (b + Math.CopySign(root, b));
            first = q / a;
            second = q == 0 ? first : c / q;
            if (second < first) (first, second) = (second, first);
        }
        bool Accept(double candidate)
        {
            if (!double.IsFinite(candidate) || candidate < 0 || candidate > 1) return false;
            double derivative = 2*a*candidate + b;
            return reversed ? derivative > 0 : derivative < 0;
        }
        if (Accept(first)) { crossing = (float)first; return true; }
        if (Accept(second)) { crossing = (float)second; return true; }
        return false;
    }

    private static bool Occluded(KiwiTimelinePhysics owner, Variant target, Vector3 origin, Vector3 destination, uint mask)
    {
        var excluded = new Godot.Collections.Array<Rid>();
        if (owner.world.bodies.TryGetValue(target, out var raw) && raw.VariantType == Variant.Type.Dictionary)
        {
            using var body = raw.AsGodotDictionary();
            excluded.Add(body["rid"].AsRid());
        }
        using var ray = PhysicsRayQueryParameters3D.Create(origin, destination, mask, excluded);
        using var hit = PhysicsServer3D.SpaceGetDirectState(owner.world.space).IntersectRay(ray);
        return hit.Count > 0;
    }
}
