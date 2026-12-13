using Godot;
using System;
using System.Collections.Generic;

internal sealed partial class ParticleCueGraph
{
    internal readonly record struct EventStage(double Time, double Interval, int Count)
    {
        internal int Repetition(int repetition) => Count == 1 ? 0 : Math.Clamp(repetition, 0, Count - 1);
        internal double Occurrence(double origin, int repetition) => origin + Time + Interval * Repetition(repetition);
        internal double[] Data() => [Time, Interval, Count];
        internal static EventStage? Read(double[] data)
        {
            if (data.Length != 3 || !double.IsFinite(data[0]) || data[0] < 0 ||
                !double.IsFinite(data[1]) || data[1] < 0 || data[2] < 1 || data[2] > 16384 ||
                data[2] != Math.Truncate(data[2])) return null;
            return new EventStage(data[0], data[1], (int)data[2]);
        }
    }

    internal enum StateMode { Once, Cooldown, Counter, RateLimit }
    internal readonly record struct StateCheck(int Plan, int Route);
    internal sealed record StatePlan(StateMode Mode, double Seconds, int Count, Cue[] Inputs)
    {
        internal bool Valid => Enum.IsDefined(typeof(StateMode), Mode) && double.IsFinite(Seconds) &&
            Seconds >= .016 && Seconds <= 86400 && Count >= 1 && Count <= 4096 &&
            Inputs.Length > 0 && Inputs.Length <= MaximumLinkedNodes;
    }
    private List<StatePlan> _statePlans = new();
    private bool _stateBudgetWarning;
    private readonly record struct StateIdentity(string Actor, string Kind, string Id, double Origin, Vector3 Position, double Energy);
    private readonly record struct StateOccurrence(int Route, double Origin, int Repeat, string Id, Vector3 Position, double Energy);
    private readonly record struct Arrival(double Time, StateIdentity Identity, StateOccurrence Key);

    private static StateOccurrence StateKey(int route, double origin, int repeat, SceneCue? entry)
    {
        string id = entry?.Info?.Id ?? "";
        return new(route, origin, repeat, id, id.Length == 0 ? entry?.Point ?? Vector3.Zero : Vector3.Zero,
            id.Length == 0 ? entry?.Energy ?? 0 : 0);
    }

    // All state is reconstructed in source-time order, so direct seeks and reverse
    // playback do not depend on the previous evaluation. Plans reference only
    // their upstream dependencies, and per-query work and memory are bounded.
    private sealed class StateEvaluation
    {
        private const int PerPlanLimit = 4096;
        private int _remaining = 16384;
        private readonly ParticleCueGraph _graph;
        private readonly Func<SceneQuery, IReadOnlyList<SceneCue>>? _source;
        private readonly double _horizon;
        private readonly Dictionary<int, HashSet<StateOccurrence>> _accepted = new();

        internal StateEvaluation(ParticleCueGraph graph, Func<SceneQuery, IReadOnlyList<SceneCue>>? source, double horizon)
        {
            _graph = graph;
            _source = source;
            _horizon = horizon;
        }

        internal bool Accepts(Cue cue, double origin, int repeat, SceneCue? entry)
        {
            if (cue.StateChecks == null) return true;
            foreach (var check in cue.StateChecks)
            {
                if ((uint)check.Plan >= (uint)_graph._statePlans.Count) return false;
                var plan = _graph._statePlans[check.Plan];
                if ((uint)check.Route >= (uint)plan.Inputs.Length) return false;
                var stage = plan.Inputs[check.Route].Stage;
                if (!Evaluate(check.Plan).Contains(StateKey(check.Route, origin, stage.Repetition(repeat), entry))) return false;
            }
            return true;
        }

        private HashSet<StateOccurrence> Evaluate(int index)
        {
            if (_accepted.TryGetValue(index, out var existing)) return existing;
            var accepted = new HashSet<StateOccurrence>();
            _accepted[index] = accepted;
            var plan = _graph._statePlans[index];
            var arrivals = new List<Arrival>();
            var seen = new HashSet<StateOccurrence>();
            int visits = 0;
            bool exceeded = false;

            void Include(Cue cue, int route, double origin, SceneCue? entry)
            {
                double start = origin + cue.Time;
                if (!double.IsFinite(start) || start > _horizon) return;
                int first = cue.Interval > 0 ? (int)Math.Clamp(Math.Ceiling(-start / cue.Interval), 0, cue.Count) : 0;
                int last = cue.Interval > 0 ? (int)Math.Min(cue.Count - 1, Math.Floor((_horizon - start) / cue.Interval)) : 0;
                for (int rep = first; rep <= last && !exceeded; rep++)
                {
                    if (++visits > PerPlanLimit || --_remaining < 0) { exceeded = true; break; }
                    double time = start + cue.Interval * rep;
                    if (time < 0 || time > _horizon) continue;
                    var key = StateKey(route, origin, rep, entry);
                    if (!seen.Add(key) || !Accepts(cue, origin, rep, entry) ||
                        cue.EventFactor(time, rep, entry, origin) <= 0) continue;
                    var identity = new StateIdentity(entry?.Info?.Actor ?? cue.Trigger?.Actor ?? "",
                        entry?.Info?.Kind ?? cue.Trigger?.Kind ?? "", key.Id, origin, key.Position, key.Energy);
                    arrivals.Add(new Arrival(time, identity, key));
                }
            }

            for (int route = 0; route < plan.Inputs.Length && !exceeded; route++)
            {
                var cue = plan.Inputs[route];
                if (cue.Trigger is not { } trigger) { Include(cue, route, 0, null); continue; }
                if (_source == null) continue;
                double earliest = -cue.Time - cue.Interval * (cue.Count - 1);
                double latest = _horizon - cue.Time;
                if (latest < earliest) continue;
                var records = _source(new SceneQuery(trigger, earliest, latest, false));
                if (records.Count > PerPlanLimit || records.Count > _remaining) { exceeded = true; break; }
                foreach (var entry in records)
                {
                    if (!double.IsFinite(entry.Time) || entry.Time < earliest || entry.Time > latest ||
                        !trigger.Accepts(entry.Energy) || trigger.Speed is { } speed && !speed.Accepts(entry.ImpactSpeed)) continue;
                    Include(cue, route, entry.Time, entry);
                    if (exceeded) break;
                }
            }

            if (exceeded)
            {
                if (!_graph._stateBudgetWarning)
                {
                    _graph._stateBudgetWarning = true;
                    GD.PushWarning("VFX state gate exceeded its deterministic event history budget; output is suppressed.");
                }
                return accepted;
            }

            arrivals.Sort(static (a, b) =>
            {
                int c = a.Time.CompareTo(b.Time);
                if (c == 0) c = string.CompareOrdinal(a.Identity.Actor, b.Identity.Actor);
                if (c == 0) c = string.CompareOrdinal(a.Identity.Kind, b.Identity.Kind);
                if (c == 0) c = string.CompareOrdinal(a.Identity.Id, b.Identity.Id);
                if (c == 0) c = a.Identity.Origin.CompareTo(b.Identity.Origin);
                if (c == 0) c = a.Identity.Position.X.CompareTo(b.Identity.Position.X);
                if (c == 0) c = a.Identity.Position.Y.CompareTo(b.Identity.Position.Y);
                if (c == 0) c = a.Identity.Position.Z.CompareTo(b.Identity.Position.Z);
                if (c == 0) c = a.Identity.Energy.CompareTo(b.Identity.Energy);
                if (c == 0) c = a.Key.Route.CompareTo(b.Key.Route);
                return c != 0 ? c : a.Key.Repeat.CompareTo(b.Key.Repeat);
            });
            double last = double.NegativeInfinity;
            int count = 0;
            var recent = new Queue<double>();
            Arrival? previous = null;
            bool pass = false;
            foreach (var arrival in arrivals)
            {
                if (previous is not { } prior || prior.Time != arrival.Time || prior.Identity != arrival.Identity)
                {
                    switch (plan.Mode)
                    {
                        case StateMode.Once: pass = double.IsNegativeInfinity(last); break;
                        case StateMode.Cooldown: pass = arrival.Time - last + 1e-9 >= plan.Seconds; break;
                        case StateMode.Counter: pass = ++count == plan.Count; if (pass) count = 0; break;
                        case StateMode.RateLimit:
                            while (recent.Count > 0 && arrival.Time - recent.Peek() + 1e-9 >= plan.Seconds) recent.Dequeue();
                            pass = recent.Count < plan.Count;
                            if (pass) recent.Enqueue(arrival.Time);
                            break;
                    }
                    if (pass) last = arrival.Time;
                    previous = arrival;
                }
                if (pass) accepted.Add(arrival.Key);
            }
            return accepted;
        }
    }
}
