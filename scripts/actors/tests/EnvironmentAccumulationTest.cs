using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentAccumulationTest : Node
{
    private int _failures, _checks;
    private void Check(bool passed, string message)
    {
        _checks++;
        GD.Print((passed ? "PASS " : "FAIL ") + message);
        if (!passed) _failures++;
    }

    public override void _Ready()
    {
        try
        {
            using var climate = new EnvironmentClimate
            {
                ground_wetness_enabled = true, ground_wetting_rate = .5, ground_drying_rate = .25,
                puddles_enabled = true, puddle_fill_rate = .5, puddle_drain_rate = .25
            };
            using var values = new Settings { ["include_atmosphere"] = true, ["climate_weather"] = 1, ["climate_intensity"] = 1.0 };
            using var actor = new ActorData { id = "climate-history", values = values };
            using var track = new ActorAnimationTrack { path = new[] { "climate_weather" } };
            using var clear = new ActorKeyframe { time = 0, value = 1, interpolation = ActorKeyframe.Interpolation.STEP };
            using var rain = new ActorKeyframe { time = 4, value = 3, interpolation = ActorKeyframe.Interpolation.STEP };
            using var stop = new ActorKeyframe { time = 8, value = 1, interpolation = ActorKeyframe.Interpolation.STEP };
            track.keys.Add(clear); track.keys.Add(rain); track.keys.Add(stop); actor.animation_tracks.Add(track);
            using var clip = new ActorClip { actor_id = actor.id, start_time = 2, duration = 20 };
            using var overrides = new Settings();
            var history = new EnvironmentAccumulationHistory();
            Vector3 At(double time, float exposure = 1)
            {
                history.Prepare(climate, time, overrides, actor, clip);
                return history.Sample(climate, Vector3.Zero, exposure);
            }
            float wet = (float)(1 - Math.Exp(-2));
            float dry = wet * (float)Math.Exp(-.5);
            Check(At(6).IsZeroApprox(), "A rain key does not retroactively wet surfaces");
            Check(At(10).DistanceTo(new Vector3(wet, 0, wet)) < .001, "Wetness and puddles integrate the actual rain interval");
            Check(At(12).DistanceTo(new Vector3(dry, 0, dry)) < .001, "Clear weather dries ground and drains puddles after rain");
            Check(At(10).DistanceTo(new Vector3(wet, 0, wet)) < .001, "Rewind recovers exactly the previous surface state");
            Check(At(10, 0).IsZeroApprox() && At(10, .5f).X < wet, "Partial and full shelter reduce historical rainfall");
            int revision = history.Revision;
            rain.time = 5;
            Check(At(10).X < wet && history.Revision != revision, "Earlier key edits invalidate history at an unchanged playhead");
            rain.time = 4;
            clip.source_offset = 8; clip.playback_speed = -1;
            Check(Math.Abs(At(6).X - wet) < .001, "Reversed clip integrates mapped key boundaries");
            clip.source_offset = 0; clip.playback_speed = 2;
            Check(Math.Abs(At(6).X - (1 - Math.Exp(-1))) < .001, "Retimed clip uses scene duration rather than source duration");
            history.Reset();

            using var cold = new EnvironmentClimate
            {
                ground_snow_enabled = true, ground_initial_snow = 1, ground_melt_rate = .5,
                temperature = 0, season = 1, ground_wetness_enabled = true,
                puddles_enabled = true, puddle_fill_rate = .5, puddle_drain_rate = 0
            };
            history.Prepare(cold, 1, overrides);
            var melted = history.Sample(cold, Vector3.Zero, 1);
            Check(melted.Y < .02f && melted.X > .4f && melted.Z > .2f, "Warm snow transfers meltwater to wetness and puddles");
            Check(history.Sample(cold, Vector3.Zero, 0).Y < .02f, "Shelter does not delete authored initial snow before melting");
            cold.puddle_drain_rate = .4;
            history.Prepare(cold, 100, overrides);
            var dried = history.Sample(cold, Vector3.Zero, 1);
            Check(dried.X < .001f && dried.Y < .001f && dried.Z < .001f, "Old meltwater drains and dries during a long warm interval");
            cold.procedural_weather = true; cold.weather_interval = 1; cold.weather_transition = .5;
            history.Prepare(cold, 100000, overrides);
            Check(history.IntervalCount <= EnvironmentAccumulationHistory.MaximumIntervals, "Long procedural history retains a bounded interval budget");
            history.Reset();
        }
        catch (Exception exception) { GD.PushError(exception.ToString()); _failures++; }
        GD.Print($"ENVIRONMENT_ACCUMULATION checks={_checks} failures={_failures}");
        GetTree().Quit(_failures == 0 ? 0 : 1);
    }
}
