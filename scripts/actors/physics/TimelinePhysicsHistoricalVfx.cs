using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal static class ParticleHistoricalSimulation
{
    internal const int PhysicsType = 10;
    internal const string StateKey = "historical_vfx";
    internal const int SceneCapacity = 512;

    internal static bool HasHistorical(ActorData actor)
    {
        if (actor.type_id.ToString() != "particles_3d") return false;
        if (actor.animation_tracks.Any(track => track.path is ["emitter_stack", "rows", _, "backend"] &&
            track.keys.Any(key => key.value.AsInt32() == 2))) return true;
        var raw = actor.get_value(ParticleEmitterStack.Property);
        if (raw.VariantType != Variant.Type.Dictionary) return false;
        using var stack = raw.AsGodotDictionary();
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var value in rows.Values)
        {
            if (value.VariantType != Variant.Type.Dictionary) continue;
            using var row = value.AsGodotDictionary();
            if (row.GetValueOrDefault("backend", 0).AsInt32() == 2 && row.GetValueOrDefault("render_mode", 0).AsInt32() == 0) return true;
        }
        return false;
    }

    internal static string[] SceneSources(ActorData actor)
    {
        if (!HasHistorical(actor)) return Array.Empty<string>();
        using var stack = actor.get_value(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        var linked = new HashSet<string>(graph.Count == 0 ? Array.Empty<string>() : ParticleCueGraph.Compile(graph).SceneSourceActors(), StringComparer.Ordinal);
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        foreach (var raw in rows.Values)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            if (row.GetValueOrDefault("backend", 0).AsInt32() != 2) continue;
            foreach (string field in new[] { "cpu_fog_actor", "cpu_fluid_actor", "cpu_powder_actor", "cpu_deformable_actor" })
            {
                string target = row.GetValueOrDefault(field, "").AsString();
                if (target.Length > 0) linked.Add(target);
            }
        }
        foreach (var track in actor.animation_tracks)
            if (track.path is ["emitter_stack", "rows", _, "cpu_fog_actor" or "cpu_fluid_actor" or "cpu_powder_actor" or "cpu_deformable_actor"])
                foreach (var key in track.keys)
                {
                    string target = key.value.AsString();
                    if (target.Length > 0) linked.Add(target);
                }
        return linked.ToArray();
    }

    internal static long StateBytes(Settings state)
    {
        if (!state.TryGetValue(StateKey, out var raw) || raw.VariantType != Variant.Type.Dictionary) return 0;
        using var rows = raw.AsGodotDictionary();
        long bytes = 0;
        foreach (var entry in rows.Values)
        {
            using var row = entry.AsGodotDictionary();
            bytes += 256 + row.GetValueOrDefault("frame", Array.Empty<byte>()).AsByteArray().LongLength;
            bytes += row.GetValueOrDefault("contact_ids", Array.Empty<long>()).AsInt64Array().LongLength * 8;
            using var pending = row.GetValueOrDefault("route_pending", new GArray()).AsGodotArray();
            bytes += pending.Count * 192L;
        }
        return bytes;
    }

    internal readonly record struct ContactLayer(ParticleCpuMotion Motion, float Mass, float PlaybackSpeed);
    private readonly record struct ContactParticle(int Layer, int Slot, ParticleCpuMotion.Particle Particle,
        float Radius, float Minimum, float Maximum);

    // Cross-emitter contact broad phase: one bounded sweep along X over at most
    // SceneCapacity particles. Layers opt in independently; stable order and
    // scene-time velocities keep the exchange deterministic across clip speeds.
    internal static void ResolveLayerContacts(IReadOnlyList<ContactLayer> layers)
    {
        if (layers.Count < 2) return;
        var particles = new List<ContactParticle>(SceneCapacity);
        for (int layer = 0; layer < layers.Count && particles.Count < SceneCapacity; layer++)
        {
            var source = layers[layer];
            if (!float.IsFinite(source.Mass) || source.Mass <= 0 ||
                !float.IsFinite(source.PlaybackSpeed) || source.PlaybackSpeed <= 0) continue;
            for (int slot = 0; slot < source.Motion.Particles.Length && particles.Count < SceneCapacity; slot++)
            {
                var p = source.Motion.Particles[slot];
                float radius = Math.Max(.00005f, p.Size * source.Motion.Config.CollisionSize);
                if (!p.Visible || !p.Position.IsFinite() || !p.Velocity.IsFinite() || !float.IsFinite(radius)) continue;
                float minimum = p.Position.X - radius, maximum = p.Position.X + radius;
                if (!float.IsFinite(minimum) || !float.IsFinite(maximum)) continue;
                particles.Add(new(layer, slot, p, radius, minimum, maximum));
            }
        }
        particles.Sort((a, b) =>
        {
            int compare = a.Minimum.CompareTo(b.Minimum);
            if (compare != 0) return compare;
            compare = a.Layer.CompareTo(b.Layer);
            return compare != 0 ? compare : a.Slot.CompareTo(b.Slot);
        });
        for (int a = 0; a < particles.Count; a++)
        {
            var left = particles[a];
            var p = left.Particle;
            var lp = layers[left.Layer];
            for (int b = a + 1; b < particles.Count; b++)
            {
                var right = particles[b];
                if (right.Minimum > left.Maximum) break;
                if (left.Layer == right.Layer) continue; // Same-emitter contacts are stepped by its own solver.
                var q = right.Particle;
                if (p.Stuck && q.Stuck) continue;
                float radius = left.Radius + right.Radius;
                Vector3 difference = q.Position - p.Position;
                float squared = difference.LengthSquared();
                if (!float.IsFinite(squared) || squared >= radius * radius) continue;
                var lq = layers[right.Layer];
                float wp = p.Stuck ? 0 : 1 / lp.Mass, wq = q.Stuck ? 0 : 1 / lq.Mass, total = wp + wq;
                if (!float.IsFinite(total) || total <= 0) continue;
                float length = Mathf.Sqrt(squared);
                Vector3 n = length > 1e-6f ? difference / length :
                    ((left.Slot + right.Slot + left.Layer + right.Layer) % 3 == 0 ? Vector3.Right :
                    (left.Slot + right.Slot + left.Layer + right.Layer) % 3 == 1 ? Vector3.Up : Vector3.Back);
                Vector3 separation = n * ((radius - length) / total);
                Vector3 pp = p.Position - separation * wp, qp = q.Position + separation * wq;
                if (!pp.IsFinite() || !qp.IsFinite()) continue;
                p.Position = pp; q.Position = qp;
                Vector3 relative = q.Velocity * lq.PlaybackSpeed - p.Velocity * lp.PlaybackSpeed;
                float normalSpeed = relative.Dot(n);
                if (!float.IsFinite(normalSpeed) || normalSpeed >= 0) continue;
                float magnitude = -(1 + Math.Min(lp.Motion.Config.Bounce, lq.Motion.Config.Bounce)) * normalSpeed / total;
                Vector3 impulse = n * magnitude;
                Vector3 tangent = relative - n * normalSpeed;
                if (!tangent.IsZeroApprox()) impulse -= tangent.Normalized() *
                    Math.Min(tangent.Length() / total, magnitude * Math.Min(lp.Motion.Config.Friction, lq.Motion.Config.Friction));
                Vector3 pv = p.Velocity - impulse * (wp / lp.PlaybackSpeed);
                Vector3 qv = q.Velocity + impulse * (wq / lq.PlaybackSpeed);
                if (pv.IsFinite() && qv.IsFinite()) { p.Velocity = pv; q.Velocity = qv; }
            }
        }
    }

    internal sealed class Layer
    {
        internal ParticleCpuMotion? Motion;
        internal int Capacity, TrailSections;
        internal Mesh? Source;
        internal uint SourceSeed;
        internal int Shape = -1;
        internal ParticleMeshEmission.Samples Samples;
        internal void Configure(Settings row, int capacity, uint seed)
        {
            int trail = Math.Clamp(row.GetValueOrDefault("trail", 0).AsInt32(), 0, 2);
            var config = ParticleCpuLayer.OptionsFor(row, false, seed, capacity, trail);
            if (Motion == null || Capacity != capacity || TrailSections != config.TrailSections)
            {
                Motion = new ParticleCpuMotion(config);
                Capacity = capacity; TrailSections = config.TrailSections;
            }
            else Motion.Reconfigure(config);
            var raw = row.GetValueOrDefault("emission_mesh", default(Variant));
            var source = config.Shape is 4 or 6 && raw.VariantType == Variant.Type.Object ? raw.AsGodotObject() as Mesh : null;
            if (source != Source || config.Seed != SourceSeed || config.Shape != Shape)
            {
                Source = source; SourceSeed = config.Seed; Shape = config.Shape;
                Samples = source != null ? ParticleMeshEmission.ReadSamples(source, config.Seed, config.Shape == 6) :
                    new ParticleMeshEmission.Samples(Array.Empty<Vector3>(), Array.Empty<Vector3>(), "");
            }
            if (source != null) { config.Points = Samples.Points; config.Normals = Samples.Normals; }
        }
    }
}

public partial class TimelinePhysicsOperations
{
    private readonly Dictionary<(string Actor, string Emitter), ParticleHistoricalSimulation.Layer> _historicalVfx = new();
    private readonly Dictionary<string, List<ParticleFogInjection.Sample>> _historicalFog = new(StringComparer.Ordinal);
    private readonly record struct HistoricalLayerStep(string Actor, string Emitter, ParticleCpuMotion Motion,
        float Mass, float PlaybackSpeed, bool Contacts, string FogTarget, float FogMassRate, float FogVelocity, float FogTemperature, double LocalDelta);

    private void InitializeHistoricalVfx(KiwiTimelinePhysics owner, double at)
    {
        if (!owner.world.space.IsValid) return;
        using var configs = new Settings();
        using var targets = new Settings();
        foreach (var id in owner.prototypes.Keys)
        {
            using var prototype = owner.prototypes[id].AsGodotDictionary();
            var actor = prototype["actor"].As<Resource>();
            using var config = _settings.sample(actor, local(owner, actor, at));
            if (config["type"].AsInt32() != ParticleHistoricalSimulation.PhysicsType) continue;
            config["environment_wind"] = environment_wind(owner, actor, at);
            configs[id] = config;
            targets[id] = animated_world(owner, id.AsString(), at, true, new Settings());
        }
        var previous = _stepScene;
        _stepScene = Model(owner) is ActorTimeline timeline ? new StepSceneIndex(owner, timeline) : null;
        try { StepHistoricalVfx(owner, configs, targets, at, 0); }
        finally { _stepScene = previous; }
    }

    private void StepHistoricalVfx(KiwiTimelinePhysics owner, Settings configs, Settings targets, double time, double dt)
    {
        _historicalFog.Clear();
        var activeLayers = new HashSet<(string Actor, string Emitter)>();
        int sceneBudget = ParticleHistoricalSimulation.SceneCapacity;
        var completed = new List<HistoricalLayerStep>();
        Dictionary<string, ParticleFluidInfluence?>? liquids = null;
        Dictionary<string, ParticlePointContacts?>? pointTargets = null;
        int pointBudget = ParticlePointContacts.ScenePointBudget;

        ParticlePointContacts? PointTarget(string target, bool powder)
        {
            if (target.Length == 0) return null;
            pointTargets ??= new Dictionary<string, ParticlePointContacts?>(StringComparer.Ordinal);
            if (pointTargets.TryGetValue(target, out var cached))
                return cached;
            pointTargets[target] = null;
            if (!configs.TryGetValue(target, out var rawConfig) || !owner.states.TryGetValue(target, out var rawState) ||
                !owner.prototypes.TryGetValue(target, out var rawPrototype)) return null;
            using var physical = rawConfig.AsGodotDictionary();
            using var state = rawState.AsGodotDictionary();
            using var prototype = rawPrototype.AsGodotDictionary();
            int type = physical["type"].AsInt32();
            if ((powder ? type != 7 : type is not (1 or 4 or 5)) || !physical["collision"].AsBool() ||
                !state["active"].AsBool() || !state["initialized"].AsBool() ||
                prototype["clip"].AsGodotObject() is not ActorClip targetClip) return null;
            var points = state["points"].AsVector3Array();
            if (points.Length == 0) return null;
            if (points.Length > Math.Min(pointBudget, ParticlePointContacts.MaximumPoints))
            { warn(owner, "VFX point contact budget exceeded: use a lower-resolution powder or deformable target."); return null; }
            var velocities = state["velocities"].AsVector3Array();
            bool live = physical["mode"].AsInt32() is 1 or 2 &&
                (physical["end"].AsDouble() < 0 || targetClip.local_time(time) < physical["end"].AsDouble()) &&
                time > state["initial_time"].AsDouble();
            float speed = (float)targetClip.playback_speed;
            int layer = physical["layer"].AsInt32();
            ParticlePointContacts? result;
            if (powder)
            {
                using var values = KiwiPowderBridge.values(owner, target, time);
                using var effective = KiwiPowderSettings.effective(values);
                var radii = state.GetValueOrDefault("powder_radii", Array.Empty<float>()).AsFloat32Array();
                // A conservative bounding sphere supports elongated grains without
                // introducing a second capsule solver into the VFX backend.
                float aspect = PowderGrainContactShape.Aspect(values);
                if (aspect > 1) for (int n = 0; n < radii.Length; n++) radii[n] *= aspect;
                result = ParticlePointContacts.Create(points, velocities, radii,
                    state.GetValueOrDefault("powder_masses", Array.Empty<float>()).AsFloat32Array(),
                    speed, effective["max_speed"].AsSingle(), layer,
                    live && values.GetValueOrDefault("powder_simulate", true).AsBool(),
                    phase: state.GetValueOrDefault("powder_phase", Array.Empty<byte>()).AsByteArray(),
                    compaction: state.GetValueOrDefault("powder_compaction", Array.Empty<float>()).AsFloat32Array(),
                    displacement: values.GetValueOrDefault("powder_displacement", true).AsBool(),
                    resistance: Math.Max(0, values.GetValueOrDefault("powder_displacement_resistance", .2f).AsSingle()),
                    adhesion: Math.Max(0, values.GetValueOrDefault("powder_adhesion", 0f).AsSingle()));
            }
            else
            {
                float radius = type == 4 ? physical.GetValueOrDefault("cloth_thickness", .06f).AsSingle() :
                    type == 5 ? physical.GetValueOrDefault("rope_radius", .06f).AsSingle() : .06f;
                var radii = new float[points.Length]; Array.Fill(radii, Math.Max(.0001f, radius));
                var masses = new float[points.Length]; Array.Fill(masses, physical["mass"].AsSingle() / points.Length);
                using var pins = owner._pin_positions(target, state, physical, time);
                var fixedPoints = new HashSet<int>();
                foreach (var key in pins.Keys) fixedPoints.Add(key.AsInt32());
                result = ParticlePointContacts.Create(points, velocities, radii, masses, speed, 100, layer, live, fixedPoints);
            }
            if (result != null) pointBudget -= result.Count;
            return pointTargets[target] = result;
        }

        ParticleFluidInfluence? Liquid(string target)
        {
            if (target.Length == 0) return null;
            liquids ??= new Dictionary<string, ParticleFluidInfluence?>(StringComparer.Ordinal);
            if (liquids.TryGetValue(target, out var cached)) return cached;
            liquids[target] = null;
            if (!configs.TryGetValue(target, out var rawConfig) || !owner.states.TryGetValue(target, out var rawState) ||
                !owner.prototypes.TryGetValue(target, out var rawPrototype)) return null;
            using var physical = rawConfig.AsGodotDictionary();
            using var state = rawState.AsGodotDictionary();
            using var prototype = rawPrototype.AsGodotDictionary();
            if (physical["type"].AsInt32() != 6 || !physical["enabled"].AsBool() ||
                !state["active"].AsBool() || !state["initialized"].AsBool() ||
                prototype["clip"].AsGodotObject() is not ActorClip fluidClip) return null;
            using var values = KiwiFluidBridge.values(owner, target, time);
            var result = ParticleFluidInfluence.Create(
                state.GetValueOrDefault("points", Array.Empty<Vector3>()).AsVector3Array(),
                state.GetValueOrDefault("velocities", Array.Empty<Vector3>()).AsVector3Array(),
                state.GetValueOrDefault("fluid_masses", Array.Empty<float>()).AsFloat32Array(),
                values.GetValueOrDefault("spacing", .22f).AsSingle(),
                values.GetValueOrDefault("fluid_density", 1000f).AsSingle(),
                (float)fluidClip.playback_speed, owner._gravity(physical),
                reacts: physical["mode"].AsInt32() is 1 or 2 &&
                    (physical["end"].AsDouble() < 0 || fluidClip.local_time(time) < physical["end"].AsDouble()) &&
                    time > state["initial_time"].AsDouble(),
                maximumSpeed: values.GetValueOrDefault("fluid_max_speed", 100f).AsSingle());
            return liquids[target] = result;
        }
        foreach (var id in configs.Keys)
        {
            using var physical = configs[id].AsGodotDictionary();
            if (physical["type"].AsInt32() != ParticleHistoricalSimulation.PhysicsType) continue;
            using var state = owner.states[id].AsGodotDictionary();
            if (!state["active"].AsBool() || !state["initialized"].AsBool())
            { state.Remove(ParticleHistoricalSimulation.StateKey); continue; }
            int mode = physical["mode"].AsInt32();
            if (mode is 0 or 3) continue;
            if (mode == 4 && !is_baking(owner, id.AsString()))
            {
                using var bake = physical["bake"].AsGodotDictionary();
                using var bakedFrame = baked(owner, bake, time);
                if (bakedFrame.Count > 0) continue;
            }
            using var prototype = owner.prototypes[id].AsGodotDictionary();
            if (prototype["actor"].AsGodotObject() is not ActorData actor || prototype["clip"].AsGodotObject() is not ActorClip clip ||
                !double.IsFinite(clip.playback_speed) || clip.playback_speed <= 0 || clip.playback_speed > 8)
            {
                state.Remove(ParticleHistoricalSimulation.StateKey);
                warn(owner, "CPU timeline particles require a positive clip playback speed up to 8x.");
                continue;
            }
            double to = clip.local_time(time), from = Math.Max(0, clip.local_time(time - dt));
            if (!double.IsFinite(to) || to < 0 || !double.IsFinite(from) || to < from) continue;
            Transform3D pose = targets[id].AsTransform3D();
            state["pose"] = pose;
            using var values = ActorAnimation.sampled_values(actor, to);
            using var stack = values.GetValueOrDefault(ParticleEmitterStack.Property, new Settings()).AsGodotDictionary();
            using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
            using var graphData = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
            var graph = graphData.Count == 0 ? null : ParticleCueGraph.Compile(graphData);
            using var previous = state.GetValueOrDefault(ParticleHistoricalSimulation.StateKey, new Settings()).AsGodotDictionary();
            using var next = new Settings();
            int actorBudget = 512, layers = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            bool global = values.GetValueOrDefault("emitting", true).AsBool();
            var feedback = new RigidContactFeedback(owner, time, clip.playback_speed);
            var capacities = new Dictionary<string, int>(StringComparer.Ordinal);
            var authoredOrder = new List<string>();
            foreach (string emitter in stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray())
            {
                if (layers >= ParticleEmitterStack.MaximumEmitters || actorBudget <= 0 || !seen.Add(emitter)) continue;
                if (!rows.TryGetValue(emitter, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
                layers++;
                using var row = raw.AsGodotDictionary();
                int backend = row.GetValueOrDefault("backend", 0).AsInt32();
                if (row.GetValueOrDefault("render_mode", 0).AsInt32() != 0 || backend is not (1 or 2)) continue;
                int capacity = Math.Clamp(row.GetValueOrDefault("amount", 64).AsInt32(), 1, Math.Min(actorBudget, ParticleCpuMotion.MaximumParticles));
                actorBudget -= capacity;
                if (backend != 2 || sceneBudget <= 0) continue;
                capacity = Math.Min(capacity, sceneBudget);
                sceneBudget -= capacity;
                capacities[emitter] = capacity; authoredOrder.Add(emitter);
            }
            var routes = new ParticleHistoricalRoutes(authoredOrder.ToArray(), rows, graphData, previous);
            foreach (string emitter in routes.Order)
            {
                using var row = rows[emitter].AsGodotDictionary();
                int capacity = capacities[emitter];
                var key = (actor.id, emitter);
                activeLayers.Add(key);
                if (!_historicalVfx.TryGetValue(key, out var layer))
                    _historicalVfx[key] = layer = new ParticleHistoricalSimulation.Layer();
                layer.Configure(row, capacity, unchecked((uint)GD.Hash(emitter)));
                var motion = layer.Motion!;
                using var saved = previous.GetValueOrDefault(emitter, new Settings()).AsGodotDictionary();
                long serial = saved.GetValueOrDefault("serial", 0L).AsInt64();
                double carry = saved.GetValueOrDefault("carry", 0.0).AsDouble();
                bool emitting = saved.GetValueOrDefault("emitting", false).AsBool();
                bool hadFrame = motion.LoadMotion(saved.GetValueOrDefault("frame", Array.Empty<byte>()).AsByteArray());
                if (!hadFrame) { serial = 0; carry = 0; emitting = false; }
                else
                {
                    var contacts = saved.GetValueOrDefault("contact_ids", Array.Empty<long>()).AsInt64Array().ToHashSet();
                    foreach (var particle in motion.Particles)
                        particle.InContact = particle.Generation != long.MinValue && contacts.Contains(particle.Generation);
                }
                Action<ParticleCpuMotion.HistoricalTrace>? observe = routes.HasOutgoing(emitter) ?
                    trace => routes.Observe(emitter, trace) : null;
                var config = motion.Config;
                config.Gravity += physical.GetValueOrDefault("environment_wind", Vector3.Zero).AsVector3() *
                    ParticleEmitterStack.Number(row, "wind_influence", 0, 0, 20);
                int mask = row.GetValueOrDefault("cpu_collision_mask", 1).AsInt32();
                float mass = ParticleEmitterStack.Number(row, "mass", 1, .001f, 10000);
                bool push = row.GetValueOrDefault("cpu_rigid_feedback", false).AsBool();
                bool self = row.GetValueOrDefault("cpu_self_collision", false).AsBool();
                var powderTarget = config.Collision > 0 && mask != 0 ? PointTarget(row.GetValueOrDefault("cpu_powder_actor", "").AsString(), true) : null;
                var deformableTarget = config.Collision > 0 && mask != 0 ? PointTarget(row.GetValueOrDefault("cpu_deformable_actor", "").AsString(), false) : null;
                bool powderFeedback = row.GetValueOrDefault("cpu_powder_feedback", false).AsBool();
                bool deformableFeedback = row.GetValueOrDefault("cpu_deformable_feedback", false).AsBool();
                bool Sweep(Vector3 a, Vector3 b, float radius, Vector3 velocity, out ParticleCpuMotion.HistoricalContact hit)
                {
                    hit = default;
                    using var exclude = new GArray { actor.parent_id };
                    using var result = owner.world.point_motion(actor.id, a, b, radius, 0, mask, exclude);
                    using var hits = result["hits"].AsGodotArray();
                    Vector3 span = b - a;
                    float fraction = hits.Count == 0 ? 2 : span.LengthSquared() > 1e-12f ?
                        Math.Clamp((result["position"].AsVector3() - a).Dot(span) / span.LengthSquared(), 0, 1) : 0;
                    ParticlePointContacts? selected = null;
                    ParticlePointContacts.Hit pointHit = default;
                    bool transfer = false;
                    void Select(ParticlePointContacts? candidate, bool enabled)
                    {
                        if (candidate == null || (mask & candidate.Layer) == 0 ||
                            !candidate.Sweep(a, b, radius, out var contact) || contact.Fraction >= fraction) return;
                        fraction = contact.Fraction; selected = candidate; pointHit = contact; transfer = enabled;
                    }
                    Select(powderTarget, powderFeedback);
                    Select(deformableTarget, deformableFeedback);
                    if (selected != null)
                    {
                        Vector3 response = config.Collision == 1 ? selected.Resolve(pointHit, velocity, mass,
                            (float)clip.playback_speed, config.Bounce, config.Friction, transfer, (float)dt) : velocity;
                        hit = new(pointHit.Position, pointHit.Normal, response);
                        return true;
                    }
                    if (hits.Count == 0) return false;
                    using var entry = hits[0].AsGodotDictionary();
                    Vector3 normal = entry["normal"].AsVector3().Normalized(), point = entry["point"].AsVector3();
                    string other = entry["actor"].AsString();
                    Vector3 position = result["position"].AsVector3();
                    if (normal.IsZeroApprox() || !normal.IsFinite() || !position.IsFinite()) return false;
                    Vector3 bodyVelocity = Vector3.Zero;
                    bool dynamic = feedback.TryContact(other, point, out var contact);
                    if (dynamic) bodyVelocity = contact.Velocity;
                    else if (owner.states.TryGetValue(other, out var bodyRaw))
                    {
                        using var body = bodyRaw.AsGodotDictionary();
                        double ratio = 1;
                        if (owner.prototypes.TryGetValue(other, out var bodyPrototype))
                        {
                            using var bp = bodyPrototype.AsGodotDictionary();
                            ratio = bp["clip"].As<ActorClip>().playback_speed / clip.playback_speed;
                        }
                        if (double.IsFinite(ratio))
                            bodyVelocity = (body["v"].AsVector3() + body["w"].AsVector3().Cross(point - body["pose"].AsTransform3D().Origin)) * (float)ratio;
                    }
                    if (!bodyVelocity.IsFinite()) bodyVelocity = Vector3.Zero;
                    Vector3 relative = velocity - bodyVelocity;
                    float normalSpeed = relative.Dot(normal);
                    if (config.Collision == 1 && normalSpeed < 0)
                    {
                        float inverse = 1 / mass + (push && dynamic ? contact.EffectiveInverseMass(normal) : 0);
                        float magnitude = -(1 + config.Bounce) * normalSpeed / Math.Max(1e-8f, inverse);
                        Vector3 impulse = normal * magnitude;
                        Vector3 tangent = relative - normal * normalSpeed;
                        if (!tangent.IsZeroApprox())
                        {
                            Vector3 direction = tangent.Normalized();
                            float tangentInverse = 1 / mass + (push && dynamic ? contact.EffectiveInverseMass(direction) : 0);
                            impulse -= direction * Math.Min(tangent.Length() / Math.Max(1e-8f, tangentInverse), magnitude * config.Friction);
                        }
                        if (impulse.IsFinite()) { velocity += impulse / mass; if (push && dynamic) feedback.Apply(other, point, -impulse); }
                    }
                    hit = new(position + normal * .0001f, normal, velocity);
                    return true;
                }
                ParticleCpuMotion.HistoricalSweep? sweep = config.Collision > 0 && mask != 0 ? Sweep : null;
                float drag = ParticleEmitterStack.Number(row, "cpu_fluid_drag", 0, 0, 100);
                float buoyancy = ParticleEmitterStack.Number(row, "cpu_fluid_buoyancy", 0, 0, 10);
                ParticleCpuMotion.HistoricalMedium? medium = null;
                if ((drag > 0 || buoyancy > 0) &&
                    Liquid(row.GetValueOrDefault("cpu_fluid_actor", "").AsString()) is { } liquid)
                {
                    float playback = (float)clip.playback_speed;
                    bool exchange = row.GetValueOrDefault("cpu_fluid_feedback", false).AsBool();
                    medium = (position, velocity, delta) => liquid.Advance(position, velocity, delta, playback, drag, buoyancy, mass, exchange);
                }
                if (to > from) motion.TickHistorical((float)(to - from), sweep, self, medium, observe);
                bool enabled = global && row.GetValueOrDefault("enabled", true).AsBool();
                double start = ParticleEmitterStack.Number(row, "start", 0, 0, 86400);
                double stop = ParticleEmitterStack.Number(row, "end", -1, -1, 86400);
                Vector3 offset = ParticleEmitterStack.Vector(row, "offset", Vector3.Zero);
                Func<ParticleCueGraph.SceneQuery, IReadOnlyList<ParticleCueGraph.SceneCue>>? cues =
                    graph?.HasSceneSource(emitter) == true ? q => ParticlePhysicsCues(owner, actor, clip, time, q) : null;
                Transform3D BirthPose(double at, Vector3? position)
                {
                    double sceneAt = clip.start_time + (at - clip.source_offset) / clip.playback_speed;
                    var birthPose = animated_world(owner, actor.id, sceneAt, true, new Settings());
                    if (position is { } point && point.IsFinite()) birthPose.Origin = point;
                    return birthPose;
                }
                void Birth(double at, Vector3 localOffset, Vector3? point, Vector3? direction)
                {
                    if (serial == long.MaxValue) return;
                    float speed = direction is { } heading && heading.IsFinite() ? Math.Clamp(heading.Length(), 0, 1000) : 1;
                    motion.BirthHistorical(serial++, at, offset + localOffset, config.Direction, BirthPose(at, point),
                        direction, speed, (float)Math.Max(0, to - at), sweep, medium, observe);
                }
                if (routes.HasIncoming(emitter))
                {
                    foreach (var birth in routes.Take(emitter, from, to))
                    {
                        if (!enabled || stop >= 0 && birth.Time >= stop) continue;
                        motion.BirthHistorical(birth.Id, birth.Time, offset, config.Direction, BirthPose(birth.Time, birth.Position),
                            null, 1, (float)Math.Max(0, to - birth.Time), sweep, medium, observe, birth.Velocity);
                    }
                    emitting = false; carry = 0;
                }
                else if (enabled && config.Burst)
                {
                    var windows = new List<ParticleCueGraph.WaveWindow>();
                    bool connected = graph != null && graph.TryWaveWindows(emitter, from - 1e-8, to, start,
                        Math.Max(.05, config.Lifetime), cues, windows);
                    if (!connected && start >= from - 1e-8 && start <= to + 1e-8)
                        windows.Add(new ParticleCueGraph.WaveWindow(-1, start, config.Lifetime, 1, null, Vector3.Zero, ""));
                    foreach (var window in windows)
                    {
                        // Initial zero-duration sample owns an event exactly at the origin.
                        if (window.Start < from - 1e-8 || hadFrame && dt > 0 && window.Start <= from + 1e-8 ||
                            window.Start > to + 1e-8 || stop >= 0 && window.Start >= stop) continue;
                        int count = Math.Clamp((int)Math.Round(capacity * window.Amount), 0, capacity);
                        for (int n = 0; n < count; n++) Birth(window.Start, window.Offset, window.Position, window.Direction);
                    }
                    emitting = false; carry = 0;
                }
                else if (enabled)
                {
                    double eventStart = start, duration = -1;
                    float amount = 1;
                    Vector3? point = null, localOffset = null, heading = null;
                    if (graph != null && graph.TryWindow(emitter, to, start, cues, out var cueStart, out var cueDuration,
                        out point, out amount, out localOffset, out _, out heading))
                    { eventStart = cueStart; duration = cueDuration; }
                    double end = stop < 0 ? double.PositiveInfinity : stop;
                    if (duration >= 0) end = Math.Min(end, eventStart + duration);
                    double left = Math.Max(from, eventStart), right = Math.Min(to, end);
                    double maxRate = capacity / Math.Max(.05, config.Lifetime + config.TrailDuration);
                    double rate = Math.Min(maxRate, config.Rate < 0 ? maxRate : config.Rate) * Math.Clamp(amount, 0, 1);
                    if (double.IsFinite(left) && right >= left && left < end && rate > 0 && double.IsFinite(rate))
                    {
                        if (!emitting) { Birth(left, localOffset ?? Vector3.Zero, point, heading); carry = 0; }
                        double progress = carry + (right - left) * rate;
                        int count = Math.Clamp((int)Math.Floor(progress + 1e-9), 0, capacity);
                        for (int n = 1; n <= count; n++)
                            Birth(Math.Clamp(left + (n - carry) / rate, left, right), localOffset ?? Vector3.Zero, point, heading);
                        carry = progress - Math.Floor(progress); emitting = true;
                    }
                    else { carry = 0; emitting = false; }
                }
                else { carry = 0; emitting = false; }
                completed.Add(new HistoricalLayerStep(actor.id, emitter, motion, mass, (float)clip.playback_speed, self,
                    row.GetValueOrDefault("cpu_fog_actor", "").AsString(),
                    ParticleEmitterStack.Number(row, "cpu_fog_mass_rate", 0, 0, 10),
                    ParticleEmitterStack.Number(row, "cpu_fog_velocity", 1, 0, 4), ParticleEmitterStack.Number(row, "cpu_fog_temperature", 0, 0, 1), Math.Max(0, to - from)));
                using var frame = new Settings { ["serial"] = serial, ["carry"] = carry, ["emitting"] = emitting };
                if (routes.HasIncoming(emitter))
                {
                    using var pending = routes.Save(emitter);
                    frame["route_pending"] = pending;
                }
                if (observe != null)
                    frame["contact_ids"] = motion.Particles.Where(p => p.Generation != long.MinValue && p.InContact)
                        .Select(p => p.Generation).ToArray();
                next[emitter] = frame;
            }
            state[ParticleHistoricalSimulation.StateKey] = next;
        }
        if (dt > 0)
            ParticleHistoricalSimulation.ResolveLayerContacts(completed.Where(step => step.Contacts)
                .OrderBy(step => step.Actor, StringComparer.Ordinal).ThenBy(step => step.Emitter, StringComparer.Ordinal)
                .Select(step => new ParticleHistoricalSimulation.ContactLayer(step.Motion, step.Mass, step.PlaybackSpeed)).ToArray());

        // Commit the post-contact state once, including the corrected positions
        // and velocities in physics checkpoints, bakes and downstream fog packets.
        foreach (var step in completed)
        {
            using var state = owner.states[step.Actor].AsGodotDictionary();
            using var frames = state[ParticleHistoricalSimulation.StateKey].AsGodotDictionary();
            using var frame = frames[step.Emitter].AsGodotDictionary();
            frame["frame"] = step.Motion.SaveMotion();
            frames[step.Emitter] = frame;
            state[ParticleHistoricalSimulation.StateKey] = frames;
            if (step.FogMassRate <= 0 || dt <= 0 || step.FogTarget.Length == 0 ||
                !configs.TryGetValue(step.FogTarget, out var rawFog)) continue;
            using var fogConfig = rawFog.AsGodotDictionary();
            if (fogConfig["type"].AsInt32() != 9 || !fogConfig["enabled"].AsBool() ||
                fogConfig["mode"].AsInt32() is not (1 or 2)) continue;
            if (!_historicalFog.TryGetValue(step.FogTarget, out var samples))
                _historicalFog[step.FogTarget] = samples = new List<ParticleFogInjection.Sample>();
            foreach (var p in step.Motion.Particles)
            {
                if (!p.Visible || !p.Position.IsFinite() || !p.Velocity.IsFinite() || samples.Count >= ParticleHistoricalSimulation.SceneCapacity) continue;
                double alive = Math.Min(step.LocalDelta, p.Age);
                if (alive <= 0) continue;
                samples.Add(new ParticleFogInjection.Sample(p.Position,
                    p.Velocity * (step.FogVelocity * step.PlaybackSpeed), step.FogMassRate * alive, step.FogTemperature));
            }
        }
        if (pointTargets != null)
            foreach (var (target, points) in pointTargets)
            {
                if (points is not { Changed: true }) continue;
                using var state = owner.states[target].AsGodotDictionary();
                points.Commit(state);
            }
        if (liquids != null)
            foreach (var (target, liquid) in liquids)
            {
                if (liquid is not { Changed: true }) continue;
                using var state = owner.states[target].AsGodotDictionary();
                state["velocities"] = liquid.Velocities;
            }
        foreach (var key in _historicalVfx.Keys.Where(key => !activeLayers.Contains(key)).ToArray()) _historicalVfx.Remove(key);
    }
}
