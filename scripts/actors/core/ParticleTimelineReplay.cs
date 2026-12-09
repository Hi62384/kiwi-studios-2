using Godot;
using System;

internal static class ParticleTimelineReplay
{
    private const double MaximumReplaySeconds = 15;
    private const double MaximumParticleSteps = 1_000_000;

    internal static void Seek(Node emitter, double elapsed)
    {
        bool oneShot = emitter.Get("one_shot").AsBool();
        double lifetime = emitter.Get("lifetime").AsDouble();
        if (!double.IsFinite(lifetime) || lifetime < .05) lifetime = .05;
        double trails = emitter.Get("trail_enabled").AsBool() ? emitter.Get("trail_lifetime").AsDouble() : 0;
        if (!double.IsFinite(trails) || trails < 0) trails = 0;
        emitter.Call("restart", true);
        if (!emitter.HasMethod("request_particles_process")) return;
        if (!double.IsFinite(elapsed) || elapsed < 0) elapsed = 0;

        int fixedRate = emitter.Get("fixed_fps").AsInt32();
        int rate = fixedRate > 0 ? fixedRate : 60;
        int amount = Math.Max(1, emitter.Get("amount").AsInt32());
        double bounded = Math.Min(MaximumReplaySeconds, MaximumParticleSteps / rate / amount);
        double warmup = Math.Max(lifetime * 2, lifetime + trails);
        // Replay the actual emission sequence whenever it fits the work budget.
        // For longer loops, retain the phase of the emission period while
        // warming up enough complete cycles to populate surviving particles.
        // Random sequences beyond the replay budget remain approximate.
        double seek;
        if (elapsed <= bounded) seek = elapsed;
        else if (oneShot) seek = bounded;
        else
        {
            double phase = elapsed % lifetime;
            double desired = Math.Max(0, Math.Ceiling((warmup - phase) / lifetime)) * lifetime + phase;
            double available = Math.Floor((bounded - phase) / lifetime) * lifetime + phase;
            seek = available > 0 ? Math.Min(desired, available) : bounded;
        }
        emitter.Call("request_particles_process", seek);
    }
}
