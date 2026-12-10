using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

internal sealed partial class ParticleCpuMotion
{
    internal const int MaximumEventBirths = 512;
    internal const int MaximumRouteEvents = 256;
    private const int MaximumEventSteps = 16384;
    private bool _lastExternal;
    internal readonly record struct Spawn(double Time, long Id, Vector3 Position, Vector3 Velocity);
    internal readonly record struct Event(double Time, long Id, Vector3 Position, Vector3 Velocity, Vector3 Normal);
    internal sealed record Query(double Stop, float Amount, Vector3 Origin, Vector3 Direction, Sweep? Sweep,
        Func<double, Transform3D>? PoseAtBirth, Vector3? WorldDirection, float SpeedScale, IReadOnlyList<Spawn>? External = null);
    private readonly record struct Candidate(int Slot, long Generation, double Birth, Spawn? Spawn = null);

    internal static long EventIdentity(long parent, long discriminator, int ordinal)
    {
        unchecked
        {
            ulong x = (ulong)parent ^ ((ulong)discriminator * 0x9e3779b97f4a7c15UL) ^ ((ulong)(uint)ordinal * 0xbf58476d1ce4e5b9UL);
            x = (x ^ (x >> 30)) * 0xbf58476d1ce4e5b9UL;
            x = (x ^ (x >> 27)) * 0x94d049bb133111ebUL;
            return (long)((x ^ (x >> 31)) & 0x7fffffffffffffffUL);
        }
    }

    private void BeginCandidate(Particle particle, Candidate candidate, Query query)
    {
        if (candidate.Spawn is not { } spawn)
        {
            Begin(particle, candidate.Slot, candidate.Generation, candidate.Birth, query.Origin, query.Direction,
                query.PoseAtBirth, query.WorldDirection, query.SpeedScale);
            return;
        }
        Vector3 origin = query.Origin;
        Func<double, Transform3D>? pose = null;
        if (query.PoseAtBirth != null)
        {
            pose = at =>
            {
                Transform3D result = query.PoseAtBirth(at);
                if (!result.IsFinite() || Math.Abs(result.Basis.Determinant()) < 1e-8f) result = Transform3D.Identity;
                result.Origin = spawn.Position;
                return result;
            };
        }
        else origin += spawn.Position;
        Begin(particle, candidate.Slot, candidate.Generation, candidate.Birth, origin, query.Direction,
            pose, query.WorldDirection, query.SpeedScale);
        particle.Velocity += spawn.Velocity;
        particle.ExternalPosition = spawn.Position;
        particle.ExternalVelocity = spawn.Velocity;
    }

    // Enumerate only the newest bounded set of births that could contribute
    // to this event window. A heap avoids scanning an entire long timeline.
    private List<Candidate> Candidates(Query query, double earliest, double latest)
    {
        var result = new List<Candidate>();
        if (!double.IsFinite(earliest) || !double.IsFinite(latest) || latest < earliest || latest < 0 ||
            !float.IsFinite(query.Amount) || query.Amount <= 0 || query.Stop <= 0) return result;
        double final = Math.Min(latest, query.Stop - 1e-9);
        if (final < earliest) return result;
        float amount = Math.Clamp(query.Amount, 0, 1);
        if (query.External is { } external)
        {
            foreach (var birth in external.OrderByDescending(item => item.Time).ThenBy(item => item.Id).Take(MaximumEventBirths))
            {
                if (!double.IsFinite(birth.Time) || birth.Time < earliest || birth.Time > final || birth.Id < 0 ||
                    !birth.Position.IsFinite() || !birth.Velocity.IsFinite()) continue;
                result.Add(new Candidate((int)(birth.Id & int.MaxValue), birth.Id, birth.Time, birth));
            }
            return result;
        }
        bool progressive = Config.BurstSpan > 0 && Config.BirthFractions.Length > 0;
        if (Config.Burst || progressive)
        {
            int count = Math.Clamp((int)Math.Round(Particles.Length * amount), 0, Particles.Length);
            for (int slot = 0; slot < count; slot++)
            {
                double birth = progressive ? Math.Clamp(Config.BirthFractions[slot % Config.BirthFractions.Length], 0, 1) * (double)Config.BurstSpan : 0;
                if (birth >= earliest && birth <= final) result.Add(new Candidate(slot, 0, birth));
            }
            result.Sort((a, b) => { int order = b.Birth.CompareTo(a.Birth); return order != 0 ? order : a.Slot.CompareTo(b.Slot); });
            return result;
        }
        double maximumRate = Particles.Length / Math.Max(.05, Config.Lifetime + Config.TrailDuration);
        double rate = Math.Min(maximumRate, Config.Rate < 0 ? maximumRate : Config.Rate) * amount;
        if (rate <= 0 || !double.IsFinite(rate)) return result;
        double period = Particles.Length / rate;
        var queue = new PriorityQueue<Candidate, (double Time, int Slot)>();
        for (int slot = 0; slot < Particles.Length; slot++)
        {
            if (final < slot / rate) continue;
            double cycle = Math.Floor((final - slot / rate) / period);
            if (!double.IsFinite(cycle) || cycle < 0 || cycle > long.MaxValue / 2) continue;
            long generation = (long)cycle;
            double birth = Birth(slot, generation, rate, period);
            if (birth > final && generation > 0) birth = Birth(slot, --generation, rate, period);
            if (birth < earliest || birth > final) continue;
            queue.Enqueue(new Candidate(slot, generation, birth), (-birth, slot));
        }
        while (result.Count < MaximumEventBirths && queue.TryDequeue(out var candidate, out _))
        {
            result.Add(candidate);
            if (candidate.Generation <= 0) continue;
            long generation = candidate.Generation - 1;
            double birth = Birth(candidate.Slot, generation, rate, period);
            if (birth >= earliest)
                queue.Enqueue(new Candidate(candidate.Slot, generation, birth), (-birth, candidate.Slot));
        }
        return result;
    }

    internal void SampleExternal(double time, Query query)
    {
        if (!double.IsFinite(time) || time < 0 || query.External == null)
        { Reset(); return; }
        if (!_lastExternal || _lastOrigin != query.Origin || _lastDirection != query.Direction ||
            _lastSpeedScale != query.SpeedScale || _lastWorldDirection != query.WorldDirection ||
            _lastWorldSpace != (query.PoseAtBirth != null))
        {
            Reset();
            _lastExternal = true; _lastAmount = query.Amount; _lastOrigin = query.Origin; _lastDirection = query.Direction;
            _lastSpeedScale = query.SpeedScale; _lastWorldDirection = query.WorldDirection; _lastWorldSpace = query.PoseAtBirth != null;
        }
        float retention = Config.Lifetime + Config.TrailDuration;
        var candidates = Candidates(query, Math.Max(0, time - retention - StepSeconds), time);
        int used = 0;
        foreach (var candidate in candidates)
        {
            if (used >= Particles.Length) break;
            if (candidate.Spawn is not { } spawn) continue;
            var p = Particles[used];
            double age = time - candidate.Birth;
            if (age < 0 || age > retention + StepSeconds) continue;
            int target = (int)Math.Floor(age * FixedRate + 1e-7);
            if (p.Generation != candidate.Generation || p.Birth != candidate.Birth || p.Steps > target ||
                p.ExternalPosition != spawn.Position || p.ExternalVelocity != spawn.Velocity)
                BeginCandidate(p, candidate, query);
            while (p.Steps < target && p.Steps / (double)FixedRate < p.Death) Advance(p, query.Sweep);
            p.Age = (float)age;
            p.Visible = p.Age < p.Death;
            if (!p.Visible && p.Age > p.Death + Config.TrailDuration) { Clear(p); continue; }
            used++;
        }
        for (int slot = used; slot < Particles.Length; slot++) Clear(Particles[slot]);
    }

    // Reconstruct spawn, death, first-contact and interval events using the
    // same seeded birth state and fixed-step motion as live rendering.
    // This operates on one scratch particle and bounded event/candidate lists.
    internal List<Event> CollectEvents(Query query, int mode, float interval, double earliest, double latest)
    {
        var output = new List<Event>();
        if (mode is < 1 or > 4 || !double.IsFinite(earliest) || !double.IsFinite(latest) || latest < earliest ||
            latest < 0 || !float.IsFinite(interval)) return output;
        interval = Math.Clamp(interval, .0167f, 60);
        var candidates = Candidates(query, Math.Max(0, earliest - (mode == 4 ? 0 : Config.Lifetime)), latest);
        var scratch = new Particle(2);
        int work = MaximumEventSteps;

        void Include(Candidate birth, double at, int ordinal, Vector3 position, Vector3 velocity, Vector3 normal)
        {
            if (at < earliest - 1e-8 || at > latest + 1e-8 || !double.IsFinite(at) ||
                !position.IsFinite() || !velocity.IsFinite() || !normal.IsFinite()) return;
            long identity = EventIdentity(EventIdentity(birth.Generation, birth.Slot, mode), mode, ordinal);
            var entry = new Event(at, identity, position, velocity, normal);
            if (output.Count < MaximumRouteEvents) output.Add(entry);
            else
            {
                int oldest = 0;
                for (int i = 1; i < output.Count; i++)
                    if (output[i].Time < output[oldest].Time || output[i].Time == output[oldest].Time && output[i].Id < output[oldest].Id) oldest = i;
                if (at > output[oldest].Time || at == output[oldest].Time && identity > output[oldest].Id) output[oldest] = entry;
            }
        }

        foreach (var candidate in candidates)
        {
            BeginCandidate(scratch, candidate, query);
            if (mode == 4)
            {
                Include(candidate, candidate.Birth, 0, scratch.Position, scratch.Velocity, Vector3.Zero);
                continue;
            }
            if (work <= 0) break;
            double nextInterval = interval;
            int ordinal = 1;
            double elapsed = 0;
            while (elapsed < scratch.Death - 1e-8 && candidate.Birth + elapsed < latest - 1e-8 && work > 0)
            {
                work--;
                var previous = scratch.Position;
                double before = elapsed;
                Contact? contact = Advance(scratch, query.Sweep);
                elapsed = Math.Min(scratch.Death, scratch.Steps / (double)FixedRate);
                if (mode == 3 && contact is { } hit)
                    Include(candidate, candidate.Birth + elapsed, scratch.Steps, hit.Position, scratch.Velocity, hit.Normal.Normalized());
                if (mode == 1)
                {
                    while (nextInterval <= elapsed + 1e-8)
                    {
                        float t = (float)Math.Clamp((nextInterval - before) / Math.Max(1e-8, elapsed - before), 0, 1);
                        Include(candidate, candidate.Birth + nextInterval, ordinal, previous.Lerp(scratch.Position, t), scratch.Velocity, Vector3.Zero);
                        nextInterval = ++ordinal * (double)interval;
                    }
                }
                if (elapsed <= before) break;
            }
            if (mode == 2 && elapsed >= scratch.Death - 1e-7)
                Include(candidate, candidate.Birth + scratch.Death, 0, scratch.Position, scratch.Velocity, Vector3.Zero);
        }
        output.Sort((a, b) => { int order = b.Time.CompareTo(a.Time); return order != 0 ? order : a.Id.CompareTo(b.Id); });
        return output;
    }
}
