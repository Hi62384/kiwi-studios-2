using System;
using System.Collections.Generic;
using Godot;
using Settings = Godot.Collections.Dictionary;

// Whole-particle contact sink. The reservoir belongs to the fluid actor and
// is captured with ordinary simulation checkpoints and bake frames.
internal sealed class FluidContactAbsorption
{
    private readonly Settings _state;
    private readonly string _receiver;
    private readonly double _rate, _capacity;
    private readonly HashSet<int> _contacts = new();
    private FluidContactAbsorption(Settings state, string receiver, double rate, double capacity)
    {
        _state = state; _receiver = receiver; _rate = rate; _capacity = capacity;
    }

    private static Variant Get(Settings state, string key, Variant fallback)
        => state.TryGetValue(key, out var value) ? value : fallback;

    internal static FluidContactAbsorption? Create(Settings state, Settings values)
    {
        string receiver = Get(values, "fluid_absorb_actor", "").AsString();
        double rate = Get(values, "fluid_absorption_rate", 0.0).AsDouble();
        double capacity = Get(values, "fluid_absorption_capacity", 0.0).AsDouble();
        return receiver.Length > 0 && double.IsFinite(rate) && rate > 0 &&
            double.IsFinite(capacity) && capacity > 0 ? new(state, receiver, rate, capacity) : null;
    }

    internal void Record(int particle, string actor)
    {
        if (actor == _receiver) _contacts.Add(particle);
    }

    internal void Apply(double dt)
    {
        if (_contacts.Count == 0 || !double.IsFinite(dt) || dt <= 0) return;
        double stored = Get(_state, "fluid_absorbed_mass", 0.0).AsDouble();
        double credit = Get(_state, "fluid_absorb_credit", 0.0).AsDouble();
        if (!double.IsFinite(stored) || stored < 0) stored = 0;
        if (!double.IsFinite(credit) || credit < 0) credit = 0;
        credit = Math.Min(Math.Max(0, _capacity - stored), credit + _rate * dt);
        var ids = _state["fluid_ids"].AsInt32Array();
        var masses = _state["fluid_masses"].AsFloat32Array();
        if (ids.Length != masses.Length) return;
        var removed = new HashSet<int>();
        double absorbed = 0;
        // Existing particle order is stable on both backends. Repeated
        // substep contacts must not charge the same particle twice.
        for (int i = 0; i < ids.Length; i++)
        {
            double mass = masses[i];
            if (!_contacts.Contains(ids[i]) || !double.IsFinite(mass) || mass <= 0 ||
                mass > credit - absorbed || mass > _capacity - stored - absorbed) continue;
            if (removed.Add(ids[i])) absorbed += mass;
        }
        if (removed.Count > 0)
        {
            if (!Compact(_state, removed)) return;
            var ordered = new List<int>(removed.Count);
            foreach (int id in ids) if (removed.Remove(id)) ordered.Add(id);
            _state["fluid_removed_ids"] = ordered.ToArray();
            _state["fluid_removed_time"] = Get(_state, "fluid_time", 0.0);
        }
        _state["fluid_absorbed_mass"] = stored + absorbed;
        _state["fluid_absorb_credit"] = Math.Max(0, credit - absorbed);
    }

    private static T[] Select<T>(T[] data, List<int> keep, T[]? fallback = null)
    {
        var result = new T[keep.Count];
        for (int i = 0; i < keep.Count; i++)
        {
            int at = keep[i];
            result[i] = at < data.Length ? data[at] :
                fallback != null && at < fallback.Length ? fallback[at] : default!;
        }
        return result;
    }

    private static bool Compact(Settings state, HashSet<int> removed)
    {
        var ids = state["fluid_ids"].AsInt32Array();
        var keep = new List<int>(ids.Length);
        for (int i = 0; i < ids.Length; i++) if (!removed.Contains(ids[i])) keep.Add(i);
        if (keep.Count == ids.Length) return true;
        var points = state["points"].AsVector3Array();
        var velocities = state["velocities"].AsVector3Array();
        var masses = state["fluid_masses"].AsFloat32Array();
        var foam = state["fluid_foam"].AsFloat32Array();
        var density = state["fluid_density"].AsFloat32Array();
        if (points.Length != ids.Length || velocities.Length != ids.Length || masses.Length != ids.Length ||
            foam.Length != ids.Length || density.Length != ids.Length) return false;
        var origins = Get(state, "fluid_texture_origins", points).AsVector3Array();
        var births = Get(state, "fluid_birth_times", Array.Empty<double>()).AsFloat64Array();
        var launch = Get(state, "fluid_birth_velocities", velocities).AsVector3Array();
        state["points"] = Select(points, keep);
        state["velocities"] = Select(velocities, keep);
        state["fluid_ids"] = Select(ids, keep);
        state["fluid_masses"] = Select(masses, keep);
        state["fluid_foam"] = Select(foam, keep);
        state["fluid_density"] = Select(density, keep);
        state["fluid_texture_origins"] = Select(origins, keep, points);
        state["fluid_birth_times"] = Select(births, keep);
        state["fluid_birth_velocities"] = Select(launch, keep, velocities);
        return true;
    }

    // Discrete removals are visible at the recorded source-time boundary,
    // not throughout interpolation leading up to it.
    internal static void Sample(Settings result, Settings left, Settings right, double fraction)
    {
        double first = Get(left, "fluid_time", double.NaN).AsDouble();
        double last = Get(right, "fluid_time", double.NaN).AsDouble();
        double eventTime = Get(right, "fluid_removed_time", double.NaN).AsDouble();
        double sample = first + (last - first) * Math.Clamp(fraction, 0, 1);
        bool reached = fraction >= 1 || (double.IsFinite(eventTime) && eventTime > first && eventTime <= sample + 1e-9);
        var source = reached ? right : left;
        foreach (string key in new[] { "fluid_absorbed_mass", "fluid_absorb_credit", "fluid_removed_ids", "fluid_removed_time" })
            if (source.TryGetValue(key, out var value)) result[key] = value; else result.Remove(key);
        if (reached && fraction < 1 && result.ContainsKey("fluid_ids") && right.ContainsKey("fluid_removed_ids"))
        {
            var removed = new HashSet<int>(right["fluid_removed_ids"].AsInt32Array());
            if (removed.Count > 0) Compact(result, removed);
        }
    }
}
