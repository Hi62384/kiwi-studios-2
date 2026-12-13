using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

// Bounded scene-time history shared by snow, ground wetness and puddles.
// Stores only authored climate samples, never per-frame world geometry.
internal sealed class EnvironmentAccumulationHistory
{
    internal const int MaximumIntervals = 256;
    private const int MaximumCachedPositions = 4096;
    private static readonly string[] HistoryProperties =
    {
        "include_atmosphere", "climate_weather", "climate_intensity",
        "climate_temperature_offset", "climate_season", "climate_date", "climate_wind_add", "climate_wind_speed", "climate_gust", "climate_humidity",
        "climate_time", "climate_clouds", "climate_sun_energy", "climate_season_phase", "climate_wind_direction", "climate_fog"
    };

    private readonly record struct Interval(double Time, double Length, Vector4 Precipitation, Vector3 Wind, float Humidity, float Solar, Vector3 Atmosphere, bool Enabled, bool DefaultOverrides);
    private readonly List<EnvironmentPrecipitationField.Region> _regions = new();
    private Vector3 _thermal;
    private float _humidity;
    private readonly List<Interval> _intervals = new();
    private readonly Dictionary<(EnvironmentSurfaceBake.SampleKey Sample, Vector3 Probe), Vector3> _cache = new();
    private EnvironmentAnimatedOcclusion? _animatedOcclusion;
    internal const string SceneBakeProperty = "environment_surface_bake";
    private EnvironmentSurfaceBake? _activeBake;
    private long _activeBakeScope;
    internal int BakedHits { get; private set; }
    internal EnvironmentSurfaceBake.SampleKey[] CaptureKeys() => _animatedOcclusion == null
        ? _cache.Keys.Select(key => key.Sample).Take(EnvironmentSurfaceBake.MaximumPositions).ToArray()
        : Array.Empty<EnvironmentSurfaceBake.SampleKey>();
    private readonly List<EnvironmentPrecipitationShelters.Track> _shelters = new();
    internal int CachedPositionCount => _cache.Count;
    private (long Clock, long Climate, long Authored, ulong Bake, int Geometry)? _sample;
    internal int Revision { get; private set; }
    internal long ClimateSignature => _sample?.Climate ?? 0;
    internal int IntervalCount => _intervals.Count;

    internal void Prepare(EnvironmentClimate climate, double time, Settings current,
        ActorData? actor = null, ActorClip? clip = null, Settings? external = null, EnvironmentAnimatedOcclusion? animatedOcclusion = null, bool useBakes = true)
    {
        long clock = double.IsFinite(time) ? (long)Math.Floor(Math.Clamp(time, 0, 1e7) * 24 + 1e-8) : 0;
        double end = clock / 24.0;
        bool keyed = actor != null && clip != null && clip.actor_id == actor.id &&
            double.IsFinite(clip.start_time) && double.IsFinite(clip.source_offset) &&
            double.IsFinite(clip.playback_speed) && clip.playback_speed != 0;
        long authored = keyed ? AuthoredSignature(actor!, clip!, external) : GD.Hash(current);
        long signature = climate.surface_signature();
        var sceneBake = keyed && useBakes && animatedOcclusion == null && !HasTransientOverrides(actor!, external)
            ? actor!.values.GetValueOrDefault(SceneBakeProperty).AsGodotObject() as EnvironmentSurfaceBake : null;
        long sceneScope = sceneBake != null ? authored : 0;
        if (sceneBake != null && !sceneBake.Valid(signature, sceneScope)) sceneBake = null;
        var candidateBake = useBakes && animatedOcclusion == null ? sceneBake ?? climate.surface_bake : null;
        var sample = (clock, signature, authored, candidateBake?.GetInstanceId() ?? 0UL, animatedOcclusion?.Signature ?? 0);
        if (_sample == sample) return;
        bool reuseRegions=_sample?.Climate==signature;
        Reset(reuseRegions);
        _sample = sample;
        _animatedOcclusion = animatedOcclusion;
        _thermal = EnvironmentPrecipitationField.Thermal(climate);
        _humidity = (float)climate.humidity;
        if(!reuseRegions)
        {
            using var regions = new Godot.Collections.Array();
            foreach (var region in climate.regions) regions.Add(region);
            // Wind/humidity are only used by optional climate-driven evaporation.
            // Compile and retain immutable region tracks across scene-time steps.
            EnvironmentPrecipitationField.ReadRegions(regions, _regions, climate.surface_evaporation_influence>0,
                climate.surface_solar_melt_influence > 0 ? climate : null);
            foreach (var region in climate.regions)
                if (EnvironmentPrecipitationShelters.TryRead(region, out var shelter)) _shelters.Add(shelter);
        }
        double start = keyed ? Math.Clamp(clip!.start_time, 0, end) : 0;
        var boundaries = Boundaries(climate, start, end, keyed ? actor : null, keyed ? clip : null, animatedOcclusion?.Events);
        for (int i = 1; i < boundaries.Length; i++)
        {
            double length = boundaries[i] - boundaries[i - 1];
            if (length <= 0) continue;
            double at = boundaries[i - 1] + length * .5;
            if (keyed)
            {
                using var values = ActorAnimation.sampled_values(actor!, clip!.local_time(at));
                if (external != null) values.Merge(external, true);
                using var overrides = EnvironmentActorOperations.ClimateOverrides(values);
                Add(at, length, overrides, values.GetValueOrDefault("include_atmosphere", false).AsBool());
            }
            else Add(at, length, current, true);
        }
        animatedOcclusion?.Prepare(_intervals.Select(interval => interval.Time).ToArray());
        if (sceneBake != null)
        {
            _activeBake = sceneBake;
            _activeBakeScope = sceneScope;
        }
        else if (candidateBake != null && start == 0 && _intervals.All(interval => interval.Enabled && interval.DefaultOverrides))
        {
            _activeBake = candidateBake;
            _activeBakeScope = 0;
        }

        void Add(double at, double length, Settings overrides, bool enabled)
        {
            // The expensive schedule, calendar, gust and authored-override
            // evaluation is independent of each surface position. Reuse the
            // same pre-region precipitation coefficients as the renderer.
            using var weather = climate.evaluate(Vector3.Zero, at, 0, overrides);
            _intervals.Add(new Interval(at, length, weather["precipitation_base"].AsVector4(),
                weather.GetValueOrDefault("precipitation_global_wind", Vector3.Zero).AsVector3(),
                weather.GetValueOrDefault("precipitation_global_humidity", climate.humidity).AsSingle(),
                weather.GetValueOrDefault("precipitation_global_solar", 0f).AsSingle(),
                weather.GetValueOrDefault("precipitation_global_atmosphere", Vector3.Zero).AsVector3(), enabled, DefaultOverrides(overrides)));
        }
    }

    private static bool DefaultOverrides(Settings values) =>
        values.GetValueOrDefault("climate_weather", 0).AsInt32() == 0 &&
        values.GetValueOrDefault("climate_intensity", -1.0).AsDouble() < 0 &&
        values.GetValueOrDefault("climate_temperature_offset", 0.0).AsDouble() == 0 &&
        values.GetValueOrDefault("climate_season", 0).AsInt32() == 0 &&
        values.GetValueOrDefault("climate_date", 0.0).AsDouble() <= 0 &&
        values.GetValueOrDefault("climate_wind_add", Vector3.Zero).AsVector3() == Vector3.Zero &&
        values.GetValueOrDefault("climate_wind_speed", -1.0).AsDouble() < 0 &&
        values.GetValueOrDefault("climate_gust", -1.0).AsDouble() < 0 &&
        values.GetValueOrDefault("climate_humidity", -1.0).AsDouble() < 0 &&
        values.GetValueOrDefault("climate_time", -1.0).AsDouble() < 0 &&
        values.GetValueOrDefault("climate_clouds", -1.0).AsDouble() < 0 &&
        values.GetValueOrDefault("climate_sun_energy", 1.0).AsDouble() == 1 &&
        values.GetValueOrDefault("climate_season_phase",-1.0).AsDouble()<0 &&
        values.GetValueOrDefault("climate_wind_direction",Vector3.Zero).AsVector3()==Vector3.Zero &&
        values.GetValueOrDefault("climate_fog",-1.0).AsDouble()<0;

    internal static bool HasTransientOverrides(ActorData actor, Settings? external)
    {
        if (actor.animation_previews.Count > 0) return true;
        return external != null && HistoryProperties.Any(property =>
            external.ContainsKey(property) || external.ContainsKey(new StringName(property)));
    }

    // Do not use HashCode or actor.get_value here: HashCode has a process-local
    // salt, and get_value can sample the current playhead. The saved dependency
    // fingerprint must survive seeks, resource reloads and editor restarts.
    internal static long AuthoredSignature(ActorData actor, ActorClip clip, Settings? external)
    {
        ulong hash = 14695981039346656037UL;
        void Mix(Variant value) => hash = unchecked((hash ^ (uint)GD.Hash(value)) * 1099511628211UL);
        Mix(actor.id); Mix(clip.id); Mix(clip.start_time); Mix(clip.duration); Mix(clip.source_offset); Mix(clip.playback_speed);
        foreach (string property in HistoryProperties)
            Mix(actor.values.GetValueOrDefault(new StringName(property)));
        if (actor.animation_previews.Count > 0) Mix(actor.animation_previews);
        if (external != null)
            foreach (string property in HistoryProperties)
                if (external.TryGetValue(new StringName(property), out var value))
                { Mix(property); Mix(value); }
        foreach (var track in actor.animation_tracks)
        {
            if (track.path.Length != 1 || Array.IndexOf(HistoryProperties, track.path[0]) < 0) continue;
            Mix(track.path[0]); Mix(track.component); Mix(track.component_base); Mix(track.keys.Count);
            foreach (var key in track.keys)
            {
                Mix(key.time); Mix(key.value); Mix((int)key.interpolation);
                Mix(key.attenuation); Mix(key.curve_template); Mix(key.curve_adjustment);
                if (key.value_curve is not { } curve) { Mix(-1); continue; }
                Mix(curve.PointCount); Mix(curve.BakeResolution);
                for (int i = 0; i < curve.PointCount; i++)
                {
                    Mix(curve.GetPointPosition(i)); Mix(curve.GetPointLeftTangent(i)); Mix(curve.GetPointRightTangent(i));
                    Mix((int)curve.GetPointLeftMode(i)); Mix((int)curve.GetPointRightMode(i));
                }
            }
        }
        return unchecked((long)(hash == 0 ? 1UL : hash));
    }

    internal static double[] Boundaries(EnvironmentClimate climate, double start, double end,
        ActorData? actor = null, ActorClip? clip = null, IReadOnlyList<double>? geometryEvents = null)
    {
        if (!(end > start)) return new[] { start, end };
        var cuts = new SortedSet<double> { start, end };
        bool animated = climate.calendar_advances_with_time || climate.surface_evaporation_influence>0 && (climate.wind_turbulence>0 || climate.gust_strength>0 || climate.regions.Any(region=>region.GetValueOrDefault("wind_field_mode",0).AsInt32() is 5 or 6));
        animated |= !climate.seasons_follow_calendar && climate.season_year_length_seconds>0 && !climate.time_paused;
        animated |= climate.surface_solar_melt_influence > 0 && climate.time_mode != 0 && !climate.time_paused && !climate.manual_sun_enabled;
        // Reserve space for uniform samples and keep recent event boundaries.
        var events = new SortedSet<double>();
        void Event(double value)
        {
            if (!double.IsFinite(value) || value <= start || value >= end) return;
            events.Add(value);
            if (events.Count > 160) events.Remove(events.Min);
        }
        if (climate.procedural_weather)
        {
            animated = true;
            long last=EnvironmentClimateOperations.ProceduralSlot(climate,end);
            long first=Math.Max(EnvironmentClimateOperations.ProceduralSlot(climate,start),last-31);
            for (long slot = first; slot <= last; slot++)
            {
                double at=EnvironmentClimateOperations.ProceduralBoundary(climate,slot);
                double duration=EnvironmentClimateOperations.ProceduralBoundary(climate,slot+1)-at;
                double transition=Math.Clamp(climate.weather_transition,0,duration);
                Event(at); Event(at + transition * .5); Event(at + transition);
            }
        }
        else if (climate.schedule_enabled)
        {
            foreach (var entry in climate.schedule)
            {
                animated = true;
                double at = entry.GetValueOrDefault("time", 0.0).AsDouble();
                double duration = entry.GetValueOrDefault("duration", 1.0).AsDouble();
                Event(at); Event(at + duration * .25); Event(at + duration * .5);
                Event(at + duration * .75); Event(at + duration);
            }
        }
        foreach (var region in climate.regions)
        {
            if(!region.GetValueOrDefault("enabled",true).AsBool())continue;
            var motion=EnvironmentClimateRegion.Read(region);
            if(motion.Moving)
            {
                animated=true;Event(motion.MotionStart);Event(motion.MotionEnd);
                double firstMotion=Math.Max(start,motion.MotionStart),lastMotion=Math.Min(end,motion.MotionEnd);
                if(lastMotion>firstMotion)
                {
                    float width=Math.Min(motion.Size.X,Math.Min(motion.Size.Y,motion.Size.Z));
                    double travelMotion=motion.Motion.Length()*(lastMotion-firstMotion)/(motion.MotionEnd-motion.MotionStart);
                    int samples=(int)Math.Clamp(Math.Ceiling(travelMotion/Math.Max(.05,width*.25)),1,32);
                    for(int i=1;i<samples;i++)Event(firstMotion+(lastMotion-firstMotion)*i/samples);
                }
            }
            if (!EnvironmentPrecipitationShelters.TryRead(region, out var shelter) || !shelter.Moving) continue;
            animated = true;
            Event(shelter.Start); Event(shelter.End);
            // Thin moving roofs can cross a sample between coarse uniform time steps.
            // Keep a bounded set of motion-specific subdivision boundaries as well.
            double first = Math.Max(start, shelter.Start), last = Math.Min(end, shelter.End);
            if (last > first)
            {
                float minimum = Math.Min(shelter.Initial.Bounds.Size.X, Math.Min(shelter.Initial.Bounds.Size.Y, shelter.Initial.Bounds.Size.Z));
                double travel = shelter.Offset.Length() * (last - first) / (shelter.End - shelter.Start);
                int steps = (int)Math.Clamp(Math.Ceiling(travel / Math.Max(.05, minimum * .25)), 1, 32);
                for (int step = 1; step < steps; step++) Event(first + (last - first) * step / steps);
            }
        }
        if (actor != null && clip != null)
        {
            foreach (var track in actor.animation_tracks)
            {
                if (track.path.Length != 1 || Array.IndexOf(HistoryProperties, track.path[0]) < 0 ||
                    track.keys.Count == 0) continue;
                animated = true;
                foreach (var key in track.keys)
                    Event(clip.start_time + (key.time - clip.source_offset) / clip.playback_speed);
            }
        }
        if (geometryEvents != null)
        {
            animated = true;
            foreach (double at in geometryEvents) Event(at);
        }
        if (animated)
        {
            int count = (int)Math.Clamp(Math.Ceiling((end - start) * 4), 1, MaximumIntervals - 160);
            for (int i = 1; i < count; i++) cuts.Add(start + (end - start) * i / count);
        }
        cuts.UnionWith(events);
        var result = new double[cuts.Count];
        cuts.CopyTo(result);
        return result;
    }

    // X = material wetness, Y = snow coverage, Z = puddle fill fraction.
    internal Vector3 Sample(EnvironmentClimate climate, Vector3 position, float exposure, Vector3? exposurePosition = null, Vector3? collisionProbe = null)
    {
        if (!position.IsFinite()) return Vector3.Zero;
        int exposed = Mathf.RoundToInt((float)Unit(exposure) * 100);
        var shelterPosition = exposurePosition ?? position;
        // Static world-wide weather can share one cache entry even when many
        // meshes have different positions, provided no authored shelters exist.
        var sampleKey = new EnvironmentSurfaceBake.SampleKey(position, _shelters.Count > 0 ? shelterPosition : Vector3.Zero, exposed);
        var probe = collisionProbe ?? shelterPosition;
        var cacheKey = (sampleKey, _animatedOcclusion == null ? Vector3.Zero : probe);
        if (_cache.TryGetValue(cacheKey, out var result)) return result;
        if (_sample is { } sample && _activeBake is { } bake &&
            bake.TrySample(sample.Climate, (int)sample.Clock, sampleKey, out result, _activeBakeScope))
        {
            BakedHits++;
            if (_cache.Count < MaximumCachedPositions) _cache.Add(cacheKey, result);
            return result;
        }
        double geometryExposure = exposed / 100.0;
        double wet = climate.ground_wetness_enabled ? Unit(climate.ground_initial_wetness) : 0;
        double snow = climate.ground_snow_enabled ? Unit(climate.ground_initial_snow) : 0;
        double puddle = 0;
        for (int intervalIndex = 0; intervalIndex < _intervals.Count; intervalIndex++)
        {
            var interval = _intervals[intervalIndex];
            double shelter = _animatedOcclusion?.Covers(intervalIndex, probe) == true ? 0 : geometryExposure;
            foreach (var track in _shelters) shelter = Math.Min(shelter, 1 - track.At(interval.Time).Weight(shelterPosition));
            var wind = climate.surface_evaporation_influence>0 ? interval.Wind + EnvironmentWindField.Turbulence(position, interval.Time, (float)climate.wind_turbulence,
                (float)climate.gust_period, (float)climate.wind_turbulence_scale, climate.weather_seed).Velocity : Vector3.Zero;
            var weather = EnvironmentPrecipitationField.Sample(interval.Precipitation, _thermal, _regions, position, interval.Humidity, wind, interval.Time, interval.Atmosphere);
            double temperature = weather.Temperature;
            double hailMelt = float.IsFinite(weather.Temperature) ? Mathf.SmoothStep(-1f, 2f, weather.Temperature) : 0;
            double rain = interval.Enabled ? Unit(weather.Amount.X + .5 * weather.Amount.Z * hailMelt) * shelter : 0;
            double gain = climate.ground_snow_enabled && interval.Enabled ?
                Unit(weather.Amount.Y + .5 * weather.Amount.Z * (1 - hailMelt)) * shelter * Rate(climate.ground_snowfall_rate) : 0;
            double evaporation = 1;
            if (climate.surface_evaporation_influence > 0)
            {
                double thermal = double.IsFinite(temperature) ? Math.Clamp((temperature + 10) / 30, 0, 2) : 0;
                double airflow = weather.Wind.IsFinite() ? Math.Clamp(weather.Wind.Length() / 12, 0, 2) : 0;
                double drying = Math.Clamp((1 - Unit(weather.Humidity)) * (.35 + thermal + airflow), .05, 3);
                evaporation = Mathf.Lerp(1, drying, Unit(climate.surface_evaporation_influence));
            }
            // Optional solar heating and warm-rain enhancement are evaluated at
            // the historical scene time, with the same regional cloud blending
            // as the atmosphere. Shelter approximates exposure; no per-sample
            // directional shadow rays or new thermal simulation are required.
            double solar = interval.Enabled && climate.surface_solar_melt_influence > 0
                ? 6 * Unit(climate.surface_solar_melt_influence) * shelter * Unit(interval.Solar) *
                    Unit(EnvironmentClimateOperations.DirectTransmission(weather.Atmosphere.X, weather.Atmosphere.Y, weather.Atmosphere.Z)) : 0;
            double rainHeating = 1 + Unit(climate.surface_rain_melt_influence) * rain * Unit(temperature / 5);
            double loss = climate.ground_snow_enabled && double.IsFinite(temperature)
                ? Math.Clamp(temperature + solar, 0, 20) * Rate(climate.ground_melt_rate) * rainHeating : 0;
            double rate = gain + loss;
            // Resolve the transient melt pulse near the start, then integrate
            // the remainder once snow is essentially at equilibrium.
            double transient = rate > 0 && loss > 0 ? Math.Min(interval.Length, 12 / rate) : 0;
            int steps = transient > 0 ? (int)Math.Clamp(Math.Ceiling(transient * rate * 2), 1, 24) : 0;
            for (int step = 0; step < steps; step++) AdvanceSurfaces(transient / steps);
            if (interval.Length > transient) AdvanceSurfaces(interval.Length - transient);

            void AdvanceSurfaces(double length)
            {
                double melt = 0;
                if (rate > 0)
                {
                    double equilibrium = gain / rate;
                    double x = rate * length;
                    double average = x < 1e-5 ? 1 - x * .5 + x * x / 6 : (1 - Math.Exp(-x)) / x;
                    melt = Math.Max(0, loss * (equilibrium + (snow - equilibrium) * average));
                    snow = EnvironmentGroundWetness.Advance(snow, gain, loss, length);
                }
                if (climate.ground_wetness_enabled)
                    wet = EnvironmentGroundWetness.Advance(wet, rain * Rate(climate.ground_wetting_rate) + melt,
                        (1 - rain) * Rate(climate.ground_drying_rate) * evaporation, length);
                if (climate.puddles_enabled)
                    puddle = EnvironmentGroundWetness.Advance(puddle, (rain + melt) * Rate(climate.puddle_fill_rate),
                        (1 - rain) * Rate(climate.puddle_drain_rate) * evaporation, length);
            }
        }
        result = new Vector3((float)Unit(wet), (float)Unit(snow), (float)Unit(puddle));
        if (_cache.Count < MaximumCachedPositions) _cache.Add(cacheKey, result);
        return result;
    }

    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
    private static double Rate(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 5) : 0;

    internal void Reset(bool preserveRegions=false)
    {
        if (_sample == null) return;
        _intervals.Clear();
        if(!preserveRegions){_regions.Clear();_shelters.Clear();}
        _cache.Clear();
        _sample = null;
        _animatedOcclusion = null;
        _activeBake = null;
        _activeBakeScope = 0;
        BakedHits = 0;
        Revision++;
    }
}
