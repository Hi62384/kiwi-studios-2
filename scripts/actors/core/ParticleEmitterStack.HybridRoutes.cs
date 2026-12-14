using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

internal sealed partial class ParticleEmitterStack
{
    // Only authoritative CPU events can cross into GPU rendering. Native GPU
    // state is not read back or fabricated. A CPU event can start a terminal
    // GPU burst or a supported downstream native GPU chain.
    private readonly HashSet<string> _cpuGpuTargets = new(StringComparer.Ordinal);
    private readonly List<(ParticleCueGraph.NativeLink Link, int Index)> _cpuGpuRoutes = new();

    private void ConfigureCpuGpuRoutes()
    {
        string[] previous = _cpuGpuTargets.Count > 0 ? _cpuGpuTargets.ToArray() : Array.Empty<string>();
        _cpuGpuRoutes.Clear(); _cpuGpuTargets.Clear();
        for (int index = 0; index < _nativeLinks.Length && _cpuGpuRoutes.Count < MaximumCpuRoutes; index++)
        {
            var link = _nativeLinks[index];
            if (!_visualLayers.TryGetValue(link.Source, out var source) || source is not ParticleCpuLayer { Historical: false } ||
                !_emitters.TryGetValue(link.Target, out var target) || target.IsSecondary ||
                !target.Node.Get("one_shot").AsBool() ||
                link.InheritVelocity && !CanInheritFixedVelocity(target) ||
                !SupportedNativeTail(link.Target, target) ||
                _cpuGpuRoutes.Any(existing => existing.Link == link)) continue;
            _cpuGpuRoutes.Add((link, index));
            _cpuGpuTargets.Add(link.Target);
            if (target.Node.Get("local_coords").AsBool()) target.Node.Set("local_coords", false);
        }
        foreach (string id in previous)
            if (!_cpuGpuTargets.Contains(id) && _emitters.TryGetValue(id, out var prior))
            {
                ClearOverlap(id); RestoreBurstSeed(prior);
                if (!prior.IsSecondary && prior.Secondary == null && prior.Node.Get("local_coords").AsBool() != prior.AuthoredLocal)
                    prior.Node.Set("local_coords", prior.AuthoredLocal);
            }
    }

    // Do not turn a mixed cycle, competing native route or a GPU-to-CPU
    // dependency into an independent, apparently valid effect chain.
    private bool SupportedNativeTail(string id, Emitter emitter)
    {
        for (int depth = 0; depth < MaximumEmitters; depth++)
        {
            var outgoing = _nativeLinks.Where(next => next.Source == id).Distinct().ToArray();
            if (outgoing.Length == 0) return emitter.Secondary == null && emitter.Route == null;
            if (outgoing.Length != 1 || !ParticleCueGraph.SupportsSubEmitters ||
                emitter.Secondary == null || emitter.Route != outgoing[0] ||
                !_emitters.TryGetValue(outgoing[0].Target, out var next) || next != emitter.Secondary)
                return false;
            emitter = next; id = outgoing[0].Target;
        }
        return false;
    }

    // With one authored velocity vector, adding the measured CPU velocity
    // is exact for both GPU renderers. A random cone or directed mesh needs
    // per-particle vector addition; use the authoritative CPU route for it.
    private static bool CanInheritFixedVelocity(Emitter emitter) =>
        emitter.Material.EmissionShape != ParticleProcessMaterial.EmissionShapeEnum.DirectedPoints &&
        Math.Abs(emitter.AuthoredSpeedMax - emitter.AuthoredSpeedMin) < .000001f &&
        (emitter.AuthoredSpeedMax < .000001f || emitter.AuthoredSpread < .000001f);

    private void ApplyCpuGpuRoutes(double localTime)
    {
        foreach (string id in _cpuGpuTargets)
        {
            if (!_emitters.TryGetValue(id, out var target)) continue;
            if (!target.AuthoredEnabled || !double.IsFinite(localTime))
            { ApplyBurstWindows(target, id, localTime, []); continue; }
            double retention = GpuBurstRetention(target);
            int capacity = Math.Max(1, target.Node.Get("amount").AsInt32());
            var windows = new List<ParticleCueGraph.WaveWindow>(MaximumBurstInstances);
            static int Order(ParticleCueGraph.WaveWindow a, ParticleCueGraph.WaveWindow b)
            {
                int c = b.Start.CompareTo(a.Start);
                if (c == 0) c = a.Route.CompareTo(b.Route);
                return c != 0 ? c : string.CompareOrdinal(a.EventId, b.EventId);
            }
            foreach (var (link, index) in _cpuGpuRoutes)
            {
                if (link.Target != id || _visualLayers[link.Source] is not ParticleCpuLayer source) continue;
                double latest = localTime - target.Start;
                foreach (var entry in source.CollectRoute(link, latest - retention, latest))
                {
                    double at = entry.Time + target.Start;
                    if (!double.IsFinite(at) || at > localTime || localTime - at >= retention ||
                        target.End >= 0 && at >= target.End || !entry.Position.IsFinite()) continue;
                    string identity = entry.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    float amount = Math.Clamp(((int)link.Mode == 1 ? 1 : link.Count) / (float)capacity, 0, 1);
                    var candidate = new ParticleCueGraph.WaveWindow(index, at, retention, amount, entry.Position,
                        Vector3.Zero, identity, InheritedVelocity: link.InheritVelocity ? entry.Velocity : null);
                    if (windows.Any(existing => existing.Route == index && existing.EventId == identity && existing.Start == at)) continue;
                    if (windows.Count == MaximumBurstInstances && Order(candidate, windows[^1]) >= 0) continue;
                    if (windows.Count == MaximumBurstInstances) windows.RemoveAt(windows.Count - 1);
                    windows.Add(candidate); windows.Sort(Order);
                }
            }
            ApplyBurstWindows(target, id, localTime, windows.ToArray(), _is2D);
        }
    }

    // Editor operation: select an authoritative backend for route-connected
    // components, preserving all non-backend authored settings. A historical
    // component uses the historical backend only when no snapshot member
    // conflicts with it. Existing mixed CPU backends require manual selection.
    internal static int ConvertGraphRoutesToCpu(Settings stack, bool canvas)
    {
        using var rows = stack.GetValueOrDefault("rows", new Settings()).AsGodotDictionary();
        using var graph = stack.GetValueOrDefault("graph", new Settings()).AsGodotDictionary();
        var links = ParticleCueGraph.NativeLinks(graph);
        var eligible = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string id in stack.GetValueOrDefault("order", Array.Empty<string>()).AsStringArray().Take(MaximumEmitters))
        {
            if (!rows.TryGetValue(id, out var raw) || raw.VariantType != Variant.Type.Dictionary) continue;
            using var row = raw.AsGodotDictionary();
            if (row.GetValueOrDefault("render_mode", 0).AsInt32() != 0) continue;
            eligible[id] = row.GetValueOrDefault("backend", 0).AsInt32();
        }
        var pending = new HashSet<string>(links.Where(link => eligible.ContainsKey(link.Source) && eligible.ContainsKey(link.Target))
            .SelectMany(link => new[] { link.Source, link.Target }), StringComparer.Ordinal);
        int count = 0;
        while (pending.Count > 0)
        {
            string first = pending.OrderBy(id => id, StringComparer.Ordinal).First();
            var component = new HashSet<string>(StringComparer.Ordinal) { first };
            var queue = new Queue<string>(); queue.Enqueue(first); pending.Remove(first);
            while (queue.TryDequeue(out string? id))
            {
                foreach (var link in links)
                {
                    string? other = link.Source == id ? link.Target : link.Target == id ? link.Source : null;
                    if (other == null || !eligible.ContainsKey(other) || !component.Add(other)) continue;
                    pending.Remove(other); queue.Enqueue(other);
                }
            }
            bool snapshot = component.Any(id => eligible[id] == 1);
            bool historical = component.Any(id => eligible[id] == 2);
            if (historical && (canvas || snapshot)) continue;
            foreach (string id in component)
            {
                if (eligible[id] != 0) continue;
                using var row = rows[id].AsGodotDictionary();
                row["backend"] = historical ? 2 : 1;
                row.Remove(ParticleCpuBake.Field);
                count++;
            }
        }
        return count;
    }
}
