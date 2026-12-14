using Godot;
using System;

internal static class ParticleTimelineReplay
{
    internal const double PreviewSeconds = 15, CaptureSeconds = 60;
    private const double MaximumParticleSteps = 1_000_000;

    // "Limited" denotes deliberate work-budget truncation, not GPU state
    // readback. Renderer step granularity and native sub-emitter dispatch
    // behavior remain renderer dependent even for an untruncated plan.
    internal readonly record struct Plan(double Requested, double Processed, double Budget, bool Limited);

    internal static Plan Schedule(double elapsed, bool oneShot, double lifetime, double trails,
        int rate, int amount, bool capture = false)
    {
        lifetime = double.IsFinite(lifetime) ? Math.Max(.05, lifetime) : .05;
        trails = double.IsFinite(trails) ? Math.Max(0, trails) : 0;
        elapsed = double.IsFinite(elapsed) ? Math.Max(0, elapsed) : 0;
        rate = Math.Clamp(rate, 1, 240);
        amount = Math.Max(1, amount);
        double budget = Math.Min(capture ? CaptureSeconds : PreviewSeconds, MaximumParticleSteps / rate / amount);
        if (elapsed <= budget) return new(elapsed, elapsed, budget, false);
        if (oneShot || capture) return new(elapsed, budget, budget, true);
        // For an interactive long loop, retain its emission phase and as
        // much of the warm-up history as fits. Never publish this as an
        // exact render bake or a recovered native simulation state.
        double phase = elapsed % lifetime;
        double warmup = Math.Max(lifetime * 2, lifetime + trails);
        double desired = Math.Max(0, Math.Ceiling((warmup - phase) / lifetime)) * lifetime + phase;
        double available = Math.Floor((budget - phase) / lifetime) * lifetime + phase;
        double seek = available > 0 ? Math.Min(desired, available) : budget;
        return new(elapsed, seek, budget, true);
    }

    internal static Plan Seek(Node emitter, double elapsed, int chainAmount = 0, bool capture = false)
    {
        bool oneShot = emitter.Get("one_shot").AsBool();
        double lifetime = emitter.Get("lifetime").AsDouble();
        double trails = emitter.Get("trail_enabled").AsBool() ? emitter.Get("trail_lifetime").AsDouble() : 0;
        int fixedRate = emitter.Get("fixed_fps").AsInt32();
        // Godot request_particles_process uses 30 Hz when fixed_fps is zero.
        // Retain a conservative 60 Hz charge for a routed chain because its
        // terminal members may still use fixed 60 Hz simulation.
        int rate = fixedRate > 0 ? fixedRate : 60;
        int amount = Math.Max(chainAmount, emitter.Get("amount").AsInt32());
        var plan = Schedule(elapsed, oneShot, lifetime, trails, rate, amount, capture);
        if (capture && plan.Limited) return plan;
        emitter.Call("restart", true);
        if (emitter.HasMethod("request_particles_process")) emitter.Call("request_particles_process", plan.Processed);
        return plan;
    }
}
