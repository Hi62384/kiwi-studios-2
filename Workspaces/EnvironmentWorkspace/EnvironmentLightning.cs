using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentClimateOperations
{
    private static double LightningRandom(ulong input)
    {
        input = (input ^ (input >> 30)) * 0xbf58476d1ce4e5b9UL;
        input = (input ^ (input >> 27)) * 0x94d049bb133111ebUL;
        return ((input ^ (input >> 31)) >> 40) / 16777216.0;
    }

    internal readonly record struct LightningStrike(long Slot, double Time, ulong Seed);

    internal static LightningStrike? RecentStrike(Resource source, double time)
    {
        if (source is not EnvironmentClimate { lightning_enabled: true } climate || !double.IsFinite(time) || time < 0)
            return null;
        double interval = Math.Clamp(climate.lightning_interval, 1, 120);
        if (!double.IsFinite(interval) || time / interval >= long.MaxValue) return null;
        long index = (long)Math.Floor(time / interval);
        var strike = StrikeInSlot(climate, index, interval);
        if (time >= strike.Time) return strike;
        return index == 0 ? null : StrikeInSlot(climate, index - 1, interval);
    }

    internal static LightningStrike? NextStrike(EnvironmentClimate climate, LightningStrike strike) =>
        strike.Slot < long.MaxValue - 1
            ? StrikeInSlot(climate, strike.Slot + 1, Math.Clamp(climate.lightning_interval, 1, 120))
            : null;

    internal static LightningStrike? PreviousStrike(EnvironmentClimate climate, LightningStrike strike) =>
        strike.Slot > 0 ? StrikeInSlot(climate, strike.Slot - 1, Math.Clamp(climate.lightning_interval, 1, 120)) : null;

    private static LightningStrike StrikeInSlot(EnvironmentClimate source, long slot, double interval)
    {
        ulong seed = unchecked((ulong)(slot + 1) * 0x9e3779b97f4a7c15UL + (ulong)source.weather_seed);
        return new LightningStrike(slot, interval * (slot + .15 + .35 * LightningRandom(seed)), seed);
    }

    private static void EvaluateLightning(EnvironmentClimate source, Settings state, double time)
    {
        double storm = Get(state, "storm", 0.0).AsDouble();
        if (storm <= .001 || RecentStrike(source, time) is not { } strike) return;
        var (index, start, seed) = strike;
        double length = Math.Clamp(source.lightning_duration, .06, 1.5);
        double phase = (time - start) / length;
        if (!(phase >= 0 && phase < 1)) return;
        double second = Math.Max(0, phase - .31);
        double pulse = Mathf.SmoothStep(0.0, .045, phase) * Math.Exp(-7 * phase)
            + .35 * Mathf.SmoothStep(0.0, .08, second) * Math.Exp(-9 * second);
        pulse *= 1 - Mathf.SmoothStep(.76, 1.0, phase);
        double energy = pulse * storm * Math.Clamp(source.lightning_intensity, 0, 12);
        if (!double.IsFinite(energy)) return;
        float azimuth = (float)(LightningRandom(seed ^ 0x3861a2a9UL) * Math.Tau);
        state["lightning_event"] = index;
        state["lightning_start"] = start;
        state["lightning_energy"] = energy;
        state["lightning_color"] = source.lightning_color;
        state["lightning_direction"] = new Vector3(Mathf.Cos(azimuth), -1.1f, Mathf.Sin(azimuth)).Normalized();
        if (!source.lightning_bolt) return;
        double height = Math.Clamp(source.lightning_height, 3, 300);
        if (!double.IsFinite(height)) return;
        state["lightning_bolt_seed"] = unchecked((long)seed);
        state["lightning_bolt_height"] = height;
        state["lightning_bolt_origin"] = StrikeOrigin(source, state, strike);
    }

    internal static Vector3 StrikeOrigin(EnvironmentClimate source, Settings state, LightningStrike strike)
    {
        double spread = Math.Clamp(source.lightning_spread, 0, 300);
        var center = Get(state, "storm_center", Vector3.Zero).AsVector3();
        if (!double.IsFinite(spread)) return center;
        float azimuth = (float)(LightningRandom(strike.Seed ^ 0x3861a2a9UL) * Math.Tau);
        float radius = (float)(spread * Math.Sqrt(LightningRandom(strike.Seed ^ 0x7525605dUL)));
        return center + new Vector3(Mathf.Cos(azimuth) * radius, 0, Mathf.Sin(azimuth) * radius);
    }
}
