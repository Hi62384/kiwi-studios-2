using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

// Stateful, bounded routing from actual historical solver motion. Queue
// entries live in the checkpointed emitter row; no hidden global replay cache.
internal sealed class ParticleHistoricalRoutes
{
    private readonly record struct Route(ParticleCueGraph.NativeLink Link, int Index, double Delay);
    private readonly List<Route> _routes = new();
    private readonly Dictionary<string, List<ParticleCpuMotion.Spawn>> _pending = new(StringComparer.Ordinal);
    private int _queued, _generated;
    internal readonly string[] Order;
    internal bool HasIncoming(string id) => _pending.ContainsKey(id);
    internal bool HasOutgoing(string id) => _routes.Any(route => route.Link.Source == id);
    internal const int MaximumRoutes = 24;
    internal const int MaximumPending = 512;

    internal ParticleHistoricalRoutes(string[] selected, Settings rows, Settings graph, Settings previous)
    {
        var available = new HashSet<string>(selected, StringComparer.Ordinal);
        bool Reaches(string from, string to, HashSet<string> seen)
        {
            if (from == to) return true;
            if (!seen.Add(from)) return false;
            return _routes.Any(r => r.Link.Source == from && Reaches(r.Link.Target, to, seen));
        }
        var links = ParticleCueGraph.NativeLinks(graph);
        for (int n = 0; n < links.Length && _routes.Count < MaximumRoutes; n++)
        {
            var link = links[n];
            if (!available.Contains(link.Source) || !available.Contains(link.Target) ||
                _routes.Any(r => r.Link == link) || Reaches(link.Target, link.Source, new HashSet<string>(StringComparer.Ordinal))) continue;
            using var child = rows[link.Target].AsGodotDictionary();
            if (child.GetValueOrDefault("emission_actor", "").AsString().Length > 0) continue;
            _routes.Add(new Route(link, n + 1, ParticleEmitterStack.Number(child, "start", 0, 0, 86400)));
            _pending.TryAdd(link.Target, new List<ParticleCpuMotion.Spawn>());
        }
        // Stable Kahn ordering. Preserve authored order among independent
        // emitters while guaranteeing that every parent advances before a child.
        var order = new List<string>();
        var done = new HashSet<string>(StringComparer.Ordinal);
        while (order.Count < selected.Length)
        {
            bool advanced = false;
            foreach (string id in selected)
            {
                if (done.Contains(id) || _routes.Any(r => r.Link.Target == id && !done.Contains(r.Link.Source))) continue;
                order.Add(id); done.Add(id); advanced = true;
            }
            if (!advanced) break;
        }
        Order = order.ToArray();
        foreach (string id in Order)
        {
            if (!_pending.TryGetValue(id, out var pending)) continue;
            using var row = previous.GetValueOrDefault(id, new Settings()).AsGodotDictionary();
            using var entries = row.GetValueOrDefault("route_pending", new GArray()).AsGodotArray();
            foreach (var raw in entries)
            {
                if (_queued >= MaximumPending) break;
                if (raw.VariantType != Variant.Type.Dictionary) continue;
                using var entry = raw.AsGodotDictionary();
                double time = entry.GetValueOrDefault("time", double.NaN).AsDouble();
                long identity = entry.GetValueOrDefault("id", -1L).AsInt64();
                Vector3 position = entry.GetValueOrDefault("position", Vector3.Zero).AsVector3();
                Vector3 velocity = entry.GetValueOrDefault("velocity", Vector3.Zero).AsVector3();
                if (!double.IsFinite(time) || identity < 0 || !position.IsFinite() || !velocity.IsFinite()) continue;
                pending.Add(new(time, identity, position, velocity)); _queued++;
            }
        }
    }

    internal void Observe(string source, ParticleCpuMotion.HistoricalTrace trace)
    {
        if (_generated >= MaximumPending || _queued >= MaximumPending) return;
        foreach (var route in _routes)
        {
            if (route.Link.Source != source) continue;
            int mode = (int)route.Link.Mode;
            if (mode == 4 && trace.Born) Emit(route, trace, 0, 0, trace.To);
            else if (mode == 2 && trace.Died) Emit(route, trace, trace.Age1, 0, trace.To);
            else if (mode == 3 && trace.Contact)
                Emit(route, trace, trace.Age1, (int)Math.Round(trace.Age1 * 1000000), trace.To);
            else if (mode == 1 && !trace.Born && trace.Age1 > trace.Age0)
            {
                double interval = route.Link.Interval;
                int first = Math.Max(1, (int)Math.Floor((trace.Age0 + 1e-7) / interval) + 1);
                int last = (int)Math.Floor((trace.Age1 + 1e-7) / interval);
                for (int n = first; n <= last && _generated < MaximumPending && _queued < MaximumPending; n++)
                {
                    double age = n * interval;
                    float amount = (float)Math.Clamp((age - trace.Age0) / (trace.Age1 - trace.Age0), 0, 1);
                    Emit(route, trace, age, n, trace.From.Lerp(trace.To, amount));
                }
            }
        }
    }

    private void Emit(Route route, ParticleCpuMotion.HistoricalTrace trace, double age, int ordinal, Vector3 position)
    {
        double at = trace.Birth + age + route.Delay;
        if (!double.IsFinite(at) || !position.IsFinite() || !trace.Velocity.IsFinite()) return;
        var pending = _pending[route.Link.Target];
        int count = (int)route.Link.Mode == 1 ? 1 : route.Link.Count;
        long cause = ParticleCpuMotion.EventIdentity(trace.Identity, route.Index, ordinal);
        for (int n = 0; n < count && _queued < MaximumPending && _generated < MaximumPending; n++)
        {
            long identity = ParticleCpuMotion.EventIdentity(cause, (int)route.Link.Mode, n);
            if (pending.Any(b => b.Id == identity)) continue;
            pending.Add(new(at, identity, position, route.Link.InheritVelocity ? trace.Velocity : Vector3.Zero));
            _queued++; _generated++;
        }
    }

    internal List<ParticleCpuMotion.Spawn> Take(string id, double from, double to)
    {
        var ready = new List<ParticleCpuMotion.Spawn>();
        if (!_pending.TryGetValue(id, out var pending)) return ready;
        pending.Sort((a, b) => { int c = a.Time.CompareTo(b.Time); return c != 0 ? c : a.Id.CompareTo(b.Id); });
        int consumed = 0;
        foreach (var item in pending)
        {
            if (item.Time > to + 1e-7) break;
            consumed++;
            if (item.Time >= from - 1e-7) ready.Add(item);
        }
        pending.RemoveRange(0, consumed); _queued -= consumed;
        return ready;
    }

    internal GArray Save(string id)
    {
        var result = new GArray();
        if (!_pending.TryGetValue(id, out var pending)) return result;
        foreach (var item in pending)
            result.Add(new Settings { ["time"] = item.Time, ["id"] = item.Id,
                ["position"] = item.Position, ["velocity"] = item.Velocity });
        return result;
    }
}
