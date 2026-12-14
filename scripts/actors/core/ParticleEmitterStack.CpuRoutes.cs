using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleEmitterStack
{
    private readonly record struct CpuRoute(string Source, string Target, ParticleCueGraph.NativeLink Link, int Index);
    private const int MaximumCpuRoutes = 24;
    private const double MaximumChainHistory = 60;

    internal static void RetainCpuBirth(PriorityQueue<ParticleCpuMotion.Spawn, (double Time, long Tie)> queue,
        ParticleCpuMotion.Spawn birth)
    {
        if (!double.IsFinite(birth.Time) || birth.Id < 0 || !birth.Position.IsFinite() || !birth.Velocity.IsFinite()) return;
        var priority = (birth.Time, -birth.Id);
        if (queue.Count < ParticleCpuMotion.MaximumEventBirths) queue.Enqueue(birth, priority);
        else if (queue.TryPeek(out _, out var oldest) && priority.CompareTo(oldest) > 0)
            queue.EnqueueDequeue(birth, priority);
    }

    private void SeekCpuLayers(double localTime, bool force, KiwiPhysicsCollisionWorld? world,
        Func<double, Transform3D>? authoredPose, long poseRevision, double sceneTime, Func<string>? dependency,
        bool ignoreBake, ParticleSceneColliders? colliders, Func<string, double, Transform3D>? linkedPose, Settings? historical)
    {
        RenderHistoricalFrames(historical);
        if (_nativeLinks.Length == 0)
        {
            foreach (var layer in _visualLayers.Values)
                if (layer is ParticleCpuLayer { Historical: false } cpu)
                    cpu.Evaluate(world, force, authoredPose, poseRevision, sceneTime, dependency, ignoreBake, colliders, linkedPose);
            return;
        }
        SeekCpuRoutes(localTime, force, world, authoredPose, poseRevision, sceneTime, dependency, ignoreBake, colliders, linkedPose);
    }

    internal void RenderHistoricalFrames(Settings? historical)
    {
        foreach (var (id, layer) in _visualLayers)
        {
            if (layer is not ParticleCpuLayer { Historical: true } cpu) continue;
            if (historical != null && historical.TryGetValue(id, out var raw) && raw.VariantType == Variant.Type.Dictionary)
            {
                using var frame = raw.AsGodotDictionary();
                cpu.RenderHistorical(frame.GetValueOrDefault("frame", Array.Empty<byte>()).AsByteArray());
            }
            else cpu.Hide();
        }
    }

    private void SeekCpuRoutes(double localTime, bool force, KiwiPhysicsCollisionWorld? world,
        Func<double, Transform3D>? authoredPose, long poseRevision, double sceneTime, Func<string>? dependency,
        bool ignoreBake, ParticleSceneColliders? colliders, Func<string, double, Transform3D>? linkedPose)
    {
        var layers = new Dictionary<string, ParticleCpuLayer>(StringComparer.Ordinal);
        foreach (var (id, layer) in _visualLayers)
            if (layer is ParticleCpuLayer { Historical: false } cpu) layers.Add(id, cpu);
        if (layers.Count == 0) return;
        var routes = new List<CpuRoute>();
        bool Reaches(string from, string to, HashSet<string> seen)
        {
            if (from == to) return true;
            if (!seen.Add(from)) return false;
            foreach (var route in routes)
                if (route.Source == from && Reaches(route.Target, to, seen)) return true;
            return false;
        }
        for (int index = 0; index < _nativeLinks.Length && routes.Count < MaximumCpuRoutes; index++)
        {
            var link = _nativeLinks[index];
            if (!layers.ContainsKey(link.Source) || !layers.TryGetValue(link.Target, out var child) || !child.CanReceiveEvents ||
                Reaches(link.Target, link.Source, new HashSet<string>(StringComparer.Ordinal))) continue;
            if (routes.Any(route => route.Link == link)) continue;
            routes.Add(new CpuRoute(link.Source, link.Target, link, index));
        }
        if (routes.Count == 0)
        {
            foreach (var cpu in layers.Values)
                cpu.Evaluate(world, force, authoredPose, poseRevision, sceneTime, dependency, ignoreBake, colliders, linkedPose);
            return;
        }
        var horizons = new Dictionary<string, double>(StringComparer.Ordinal);
        double Horizon(string id)
        {
            if (horizons.TryGetValue(id, out double known)) return known;
            double tail = layers[id].EventRetention;
            foreach (var route in routes)
                if (route.Source == id) tail = Math.Max(tail, layers[id].EventRetention + layers[route.Target].Start + Horizon(route.Target));
            // A terminal GPU burst can outlive the intermediate CPU layer.
            // Retain upstream births long enough to reconstruct mixed routes
            // when seeking directly into the GPU tail.
            foreach (var (link, _) in _cpuGpuRoutes)
                if (link.Source == id && _emitters.TryGetValue(link.Target, out var gpu) && gpu.AuthoredEnabled)
                    tail = Math.Max(tail, layers[id].EventRetention + gpu.Start + GpuBurstRetention(gpu));
            return horizons[id] = Math.Min(MaximumChainHistory, tail);
        }
        foreach (string id in layers.Keys) Horizon(id);
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (done.Count < layers.Count)
        {
            bool advanced = false;
            foreach (var (id, cpu) in layers)
            {
                if (done.Contains(id)) continue;
                var incoming = routes.Where(route => route.Target == id).ToArray();
                if (incoming.Any(route => !done.Contains(route.Source))) continue;
                List<ParticleCpuMotion.Spawn>? births = null;
                if (incoming.Length > 0)
                {
                    var retained = new PriorityQueue<ParticleCpuMotion.Spawn, (double Time, long Tie)>();
                    double latest = localTime - cpu.Start;
                    double earliest = latest - horizons[id];
                    foreach (var route in incoming)
                    {
                        var events = layers[route.Source].CollectRoute(route.Link, earliest, latest);
                        int count = (int)route.Link.Mode == 1 ? 1 : route.Link.Count;
                        foreach (var entry in events)
                        {
                            for (int ordinal = 0; ordinal < count; ordinal++)
                            {
                                long identity = ParticleCpuMotion.EventIdentity(entry.Id, route.Index + 1, ordinal);
                                RetainCpuBirth(retained, new ParticleCpuMotion.Spawn(entry.Time + cpu.Start, identity, entry.Position,
                                    route.Link.InheritVelocity ? entry.Velocity : Vector3.Zero));
                            }
                        }
                    }
                    births = retained.UnorderedItems.Select(item => item.Element).ToList();
                    births.Sort((a, b) => { int order = b.Time.CompareTo(a.Time); return order != 0 ? order : a.Id.CompareTo(b.Id); });
                }
                cpu.Evaluate(world, force, authoredPose, poseRevision, sceneTime, dependency, ignoreBake, colliders, linkedPose, births, localTime);
                done.Add(id);
                advanced = true;
            }
            if (!advanced) break; // defensive; cycles are rejected above
        }
    }
}
