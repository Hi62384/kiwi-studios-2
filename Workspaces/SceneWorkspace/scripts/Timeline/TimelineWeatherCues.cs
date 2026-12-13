using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class TimelineEditorOperations
{
    private static bool ValidWeatherCueClip(ActorClip clip) => double.IsFinite(clip.start_time) &&
        double.IsFinite(clip.duration) && clip.duration > 0 && double.IsFinite(clip.start_time + clip.duration) &&
        double.IsFinite(clip.source_offset) && double.IsFinite(clip.playback_speed) && clip.playback_speed != 0;

    private static IReadOnlyList<ParticleCueGraph.SceneCue> EnvironmentCues(ActorTimelineEditor? editor,
        ActorRuntime receiver, ActorClip clip, ParticleCueGraph.SceneQuery query)
    {
        if (editor == null || !ValidWeatherCueClip(clip) || query.Source.Actor.Length == 0)
            return Array.Empty<ParticleCueGraph.SceneCue>();
        var sourceClip = editor.model.clip_for_actor_id(query.Source.Actor);
        if (sourceClip == null || editor._runtime_for_clip(sourceClip.id) is not EnvironmentActorRuntime source)
            return Array.Empty<ParticleCueGraph.SceneCue>();
        (Transform3D Source, Vector3 Receiver) Poses(double at)
        {
            var sourcePose = editor.physics.animated_world(sourceClip.actor_id, at, true);
            var receiverPose = editor.physics.animated_world(clip.actor_id, at, true);
            return (sourcePose, receiver is ActorUIRuntime ? receiver.GlobalPosition : receiverPose.Origin);
        }
        return query.Source.Kind == "lightning" ? LightningCues(source, sourceClip, clip, query, Poses)
            : WeatherKeyCues(source, sourceClip, clip, query, Poses);
    }

    internal static IReadOnlyList<ParticleCueGraph.SceneCue> LightningCues(EnvironmentActorRuntime source,
        ActorClip sourceClip, ActorClip clip, ParticleCueGraph.SceneQuery query,
        Func<double, (Transform3D Source, Vector3 Receiver)> poses)
    {
        // Lightning has no measured impact velocity. A speed-filtered query
        // cannot match it, so avoid traversing every strike in the clip.
        if (!ValidWeatherCueClip(clip) || !ValidWeatherCueClip(sourceClip) || double.IsNaN(query.Earliest) ||
            double.IsNaN(query.Latest) || query.Earliest > query.Latest || query.Source.Speed.HasValue || source is not
            { source_document.climate: { lightning_enabled: true } climate, content: { } content, actor: { } actor })
            return Array.Empty<ParticleCueGraph.SceneCue>();
        double ToTimeline(double localTime) => clip.start_time + (localTime - clip.source_offset) / clip.playback_speed;
        double first = Math.Max(Math.Max(clip.start_time, sourceClip.start_time), Math.Min(ToTimeline(query.Earliest), ToTimeline(query.Latest)));
        double last = Math.Min(Math.Min(Math.BitDecrement(clip.start_time + clip.duration),
            Math.BitDecrement(sourceClip.start_time + sourceClip.duration)), Math.Max(ToTimeline(query.Earliest), ToTimeline(query.Latest)));
        if (last < first) return Array.Empty<ParticleCueGraph.SceneCue>();
        bool ascendingScene = query.LatestOnly && clip.playback_speed < 0;
        EnvironmentClimateOperations.LightningStrike? strike;
        if (ascendingScene)
        {
            strike = EnvironmentClimateOperations.RecentStrike(climate, Math.Max(0, first));
            if (!strike.HasValue)
                strike = EnvironmentClimateOperations.RecentStrike(climate, Math.Clamp(climate.lightning_interval, 1, 120));
            if (strike is { } before && before.Time < first) strike = EnvironmentClimateOperations.NextStrike(climate, before);
        }
        else strike = EnvironmentClimateOperations.RecentStrike(climate, last);
        if (!strike.HasValue) return Array.Empty<ParticleCueGraph.SceneCue>();

        var result = new List<ParticleCueGraph.SceneCue>();
        if(!source.GlobalTransform.IsFinite() || Math.Abs(source.GlobalTransform.Basis.Determinant())<1e-7f || !content.GlobalTransform.IsFinite())
            return result;
        var relative = source.GlobalTransform.AffineInverse() * content.GlobalTransform;
        while (strike is { } current && current.Time >= first && current.Time <= last)
        {
            using var values = ActorAnimation.sampled_values(actor, sourceClip.local_time(current.Time));
            var (sourcePose, receiverPosition) = poses(current.Time);
            var transform = sourcePose * relative;
            if (values.GetValueOrDefault("include_atmosphere", false).AsBool() && receiverPosition.IsFinite() && transform.IsFinite() &&
                Math.Abs(transform.Basis.Determinant()) > .000001f)
            {
                var local = transform.AffineInverse() * receiverPosition;
                using var overrides = EnvironmentActorOperations.ClimateOverrides(values);
                using var weather = climate.evaluate(local, current.Time, double.NaN, overrides);
                double storm = weather.GetValueOrDefault("storm", 0.0).AsDouble();
                double energy = storm * climate.lightning_intensity;
                if (storm > .001 && query.Source.Accepts(energy))
                {
                    var point = transform * EnvironmentClimateOperations.StrikeOrigin(climate, weather, current);
                    if (point.IsFinite())
                    {
                        // Distinguish strikes when overlapping physical waves or
                        // seeded event variations are active at the same time.
                        var info=new ParticleCueGraph.SceneEventInfo(actor.id+":lightning:"+current.Slot.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            actor.id,"","lightning",unchecked((long)current.Seed));
                        var cue = new ParticleCueGraph.SceneCue(clip.local_time(current.Time),point,energy,Info:info);
                        if (query.LatestOnly && result.Count > 0) { if (cue.Time > result[0].Time) result[0] = cue; }
                        else result.Add(cue);
                    }
                    if (query.LatestOnly && result.Count > 0) break;
                }
            }
            strike = ascendingScene ? EnvironmentClimateOperations.NextStrike(climate, current)
                : EnvironmentClimateOperations.PreviousStrike(climate, current);
        }
        return result;
    }

    internal static IReadOnlyList<ParticleCueGraph.SceneCue> WeatherKeyCues(EnvironmentActorRuntime source,
        ActorClip sourceClip, ActorClip clip, ParticleCueGraph.SceneQuery query,
        Func<double, (Transform3D Source, Vector3 Receiver)> poses)
    {
        if (!ValidWeatherCueClip(clip) || !ValidWeatherCueClip(sourceClip) || double.IsNaN(query.Earliest) ||
            double.IsNaN(query.Latest) || query.Earliest > query.Latest || source is not
            { source_document.climate: { } climate, content: { } content, actor: { } actor }) return [];
        bool wind = query.Source.Kind == "wind_override_key";
        if (!wind && query.Source.Speed.HasValue) return [];
        string property = wind ? "climate_wind_add" : "climate_weather";
        if (actor.animation_track([property]) is not { keys.Count: > 1 } track) return [];

        double ToTimeline(double local) => clip.start_time + (local - clip.source_offset) / clip.playback_speed;
        double first = Math.Max(Math.Max(clip.start_time, sourceClip.start_time), Math.Min(ToTimeline(query.Earliest), ToTimeline(query.Latest)));
        double last = Math.Min(Math.Min(Math.BitDecrement(clip.start_time + clip.duration),
            Math.BitDecrement(sourceClip.start_time + sourceClip.duration)), Math.Max(ToTimeline(query.Earliest), ToTimeline(query.Latest)));
        if (last < first || !source.GlobalTransform.IsFinite() ||
            Math.Abs(source.GlobalTransform.Basis.Determinant()) < 1e-7f) return [];
        var relative = source.GlobalTransform.AffineInverse() * content.GlobalTransform;
        var result = new List<ParticleCueGraph.SceneCue>();
        // Latest effect-local time is earliest scene time when the effect is reversed.
        bool ascendingScene = query.LatestOnly && clip.playback_speed < 0;
        bool forwardSource = sourceClip.playback_speed > 0;
        bool ascendingLocal = ascendingScene == forwardSource;
        double edgeLocal = sourceClip.local_time(ascendingScene ? first - 1e-9 : last + 1e-9);
        int low = 0, high = track.keys.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            bool beforeEdge = ascendingLocal ? track.keys[mid].time < edgeLocal : track.keys[mid].time <= edgeLocal;
            if (beforeEdge) low = mid + 1;
            else high = mid;
        }
        int start = ascendingLocal ? Math.Max(1, low) : low - 1;
        for (int i = start; i > 0 && i < track.keys.Count; i += ascendingLocal ? 1 : -1)
        {
            var key = track.keys[i];
            double at = sourceClip.start_time + (key.time - sourceClip.source_offset) / sourceClip.playback_speed;
            if (!double.IsFinite(at)) continue;
            if (ascendingScene ? at > last + 1e-9 : at < first - 1e-9) break;
            if (at < first - 1e-9 || at > last + 1e-9) continue;
            var previous = track.keys[i - 1].value;
            if (previous.Equals(key.value)) continue;
            using var values = ActorAnimation.sampled_values(actor, key.time);
            if (!values.GetValueOrDefault("include_atmosphere", false).AsBool()) continue;
            var (sourcePose, receiver) = poses(at);
            var environment = sourcePose * relative;
            if (!receiver.IsFinite() || !environment.IsFinite() || Math.Abs(environment.Basis.Determinant()) < 1e-7f) continue;
            var point = environment.AffineInverse() * receiver;
            using var current = EnvironmentActorOperations.ClimateOverrides(values);
            using var before = current.Duplicate(false);
            current[property] = sourceClip.playback_speed > 0 ? key.value : previous;
            before[property] = sourceClip.playback_speed > 0 ? previous : key.value;
            using var prior = climate.evaluate(point, at, double.NaN, before);
            using var after = climate.evaluate(point, at, double.NaN, current);
            double strength;
            Vector3? velocity = null;
            if (wind)
            {
                var local = after.GetValueOrDefault("wind_velocity", Vector3.Zero).AsVector3();
                strength = local.Length();
                double threshold = Math.Max(.01, query.Source.MinimumEnergy);
                if (prior.GetValueOrDefault("wind_velocity", Vector3.Zero).AsVector3().Length() >= threshold ||
                    strength < threshold) continue;
                velocity = environment.Basis.Orthonormalized() * local;
                if (!velocity.Value.IsFinite() || query.Source.Speed is { } speed && !speed.Accepts(strength)) continue;
            }
            else if (query.Source.Kind == "rain_override_key")
            {
                strength = after.GetValueOrDefault("rain", 0d).AsDouble();
                if (strength <= .001 || prior.GetValueOrDefault("rain", 0d).AsDouble() > .001) continue;
            }
            else
            {
                if (prior.GetValueOrDefault("weather", "").AsString() == after.GetValueOrDefault("weather", "").AsString())
                    continue;
                strength = after.GetValueOrDefault("weather_intensity", 0d).AsDouble();
            }
            if (!query.Source.Accepts(strength)) continue;
            var info = new ParticleCueGraph.SceneEventInfo(actor.id + ":" + key.id + ":" + query.Source.Kind,
                actor.id, "", query.Source.Kind, null);
            var cue = new ParticleCueGraph.SceneCue(clip.local_time(at), receiver, strength,
                Velocity: velocity?.Normalized(), Speed: wind ? strength : null, ImpactVelocity: velocity, Info: info,
                Payload: ParticleCueGraph.SceneEventPayload.From(current[property]));
            if (query.LatestOnly && result.Count > 0) { if (cue.Time > result[0].Time) result[0] = cue; }
            else result.Add(cue);
            if (query.LatestOnly || result.Count >= ParticleCueGraph.MaximumLinkedNodes) break;
        }
        return result;
    }
}
