using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class EnvironmentClimateOperations
{
    private static void ApplyTemperaturePrecipitation(EnvironmentClimate source, Settings state)
    {
        if (!source.temperature_precipitation) return;
        double amount = Get(state, "rain", 0.0).AsDouble() + Get(state, "snow", 0.0).AsDouble();
        if (!(amount > 0)) return;
        double midpoint = source.snow_line_temperature;
        double halfWidth = Math.Max(.05, source.sleet_range * .5);
        double temperature = Get(state, "temperature", midpoint).AsDouble();
        if (!double.IsFinite(midpoint) || !double.IsFinite(halfWidth) || !double.IsFinite(temperature)) return;
        double liquid = Mathf.SmoothStep(midpoint - halfWidth, midpoint + halfWidth, temperature);
        state["rain"] = amount * liquid;
        state["snow"] = amount * (1 - liquid);
        if (state["weather"].AsString() is "Rain" or "Snow")
            state["weather"] = liquid > .98 ? "Rain" : liquid < .02 ? "Snow" : "Sleet";
    }

    public Settings procedural_state(Resource source,double sceneTime) =>
        source is EnvironmentClimate climate ? ProceduralState(climate, sceneTime) : new Settings();
    public Settings procedural_pick(Resource source,long slot) =>
        source is EnvironmentClimate climate ? ProceduralPick(climate, slot) : new Settings();
    public Settings scheduled_state(Resource source,double sceneTime) =>
        source is EnvironmentClimate climate ? ScheduledState(climate, sceneTime) : new Settings();
    public Settings weather_value(Resource source,int index) =>
        source is EnvironmentClimate climate ? WeatherValue(climate, index) : new Settings();
    public Settings scaled_weather(Resource source,int index,double intensity) =>
        source is EnvironmentClimate climate ? ScaledWeather(climate, index, intensity) : new Settings();

    internal static double ProceduralNominalInterval(EnvironmentClimate climate)
    {
        double minimum=Math.Clamp(double.IsFinite(climate.weather_interval)?climate.weather_interval:900,1,86400);
        double maximum=double.IsFinite(climate.weather_max_interval)&&climate.weather_max_interval>minimum
            ?Math.Min(86400,climate.weather_max_interval):minimum;
        return (minimum+maximum)*.5;
    }

    internal static double ProceduralBoundary(EnvironmentClimate climate,long slot)
    {
        double nominal=ProceduralNominalInterval(climate);
        double minimum=Math.Clamp(double.IsFinite(climate.weather_interval)?climate.weather_interval:900,1,86400);
        if(nominal<=minimum||slot==0)return slot*nominal;
        // Boundary jitter is independent of playback order and has bounded
        // magnitude. Adjacent differences lie inside [minimum, maximum].
        // Stateless SplitMix64, no RNG resource or growing schedule cache.
        ulong bits=unchecked((ulong)slot+((ulong)(uint)climate.weather_seed<<32)+0x9E3779B97F4A7C15UL);
        bits=unchecked((bits^(bits>>30))*0xBF58476D1CE4E5B9UL);
        bits=unchecked((bits^(bits>>27))*0x94D049BB133111EBUL);
        bits^=bits>>31;
        double sample=(bits>>11)*(1.0/9007199254740992.0);
        return slot*nominal+(sample-.5)*(nominal-minimum);
    }

    internal static long ProceduralSlot(EnvironmentClimate climate,double time)
    {
        if(!double.IsFinite(time))return 0;
        long slot=(long)Math.Floor(Math.Clamp(time,-1e12,1e12)/ProceduralNominalInterval(climate));
        if(time<ProceduralBoundary(climate,slot))slot--;
        else if(time>=ProceduralBoundary(climate,slot+1))slot++;
        return slot;
    }

    internal static double TransitionWeight(double progress,int curve)
    {
        double t=Math.Clamp(progress,0,1);
        return curve switch { 1=>t, 2=>t*t, 3=>1-(1-t)*(1-t), _=>t*t*(3-2*t) };
    }

    private Settings ProceduralState(EnvironmentClimate climate, double time)
    {
        long slot=ProceduralSlot(climate,time);
        double start=ProceduralBoundary(climate,slot);
        double duration=ProceduralBoundary(climate,slot+1)-start;
        double transition=Math.Clamp(climate.weather_transition,0,duration);
        double blend=transition<=0?1:TransitionWeight((time-start)/transition,climate.weather_transition_curve);
        var previous = ProceduralPick(climate, slot - 1);
        using var target = ProceduralPick(climate, slot);
        BlendAtmosphere(previous, target, blend);
        return previous;
    }

    private static Settings ProceduralPick(EnvironmentClimate climate, long slot)
    {
        using var values = new GArray { climate.weather_seed, slot };
        using var random = new RandomNumberGenerator { Seed = unchecked((uint)GD.Hash(values)) };
        double roll = random.Randf();
        double storm = climate.storm_probability;
        double rain = storm + climate.rain_probability;
        double snow = rain + climate.snow_probability;
        double hail = snow + climate.hail_probability;
        int selected = roll < storm ? 3 : roll < rain ? 2 : roll < snow ? 4 : roll < hail ? 7 : roll < .65 ? 1 : 0;
        return ScaledWeather(climate, selected, .6 + random.Randf() * .4);
    }

    private Settings ScheduledState(EnvironmentClimate climate, double time)
    {
        var weather = BaseWeather(climate, climate.weather_intensity);
        Settings? target=null;
        double activeStart=0,activeDuration=1;
        int activeCurve=climate.weather_transition_curve;
        try
        {
            foreach (var entry in climate.schedule.OrderBy(item => Get(item, "time", 0.0).AsDouble()))
            {
                double start = Get(entry,"time",0.0).AsDouble();
                if (time < start) break;
                int index = Array.IndexOf(Weather, Get(entry, "weather", "Clear").AsString());
                if (index < 0 || !double.IsFinite(start)) continue;
                if(target!=null)
                {
                    BlendAtmosphere(weather,target,TransitionWeight((start-activeStart)/activeDuration,activeCurve));
                    target.Dispose();
                }
                activeStart=start;activeDuration=Math.Max(.001,Get(entry,"duration",1.0).AsDouble());
                if(!double.IsFinite(activeDuration))activeDuration=1;
                activeCurve=Get(entry,"curve",climate.weather_transition_curve).AsInt32();
                target=ScaledWeather(climate,index,Get(entry,"intensity",1.0).AsDouble());
            }
            if(target!=null)BlendAtmosphere(weather,target,TransitionWeight((time-activeStart)/activeDuration,activeCurve));
            return weather;
        }
        finally {target?.Dispose();}
    }

    private static Settings BaseWeather(EnvironmentClimate climate, double intensity)
    {
        if (!climate.custom_weather_enabled) return ScaledWeather(climate, climate.weather, intensity);
        var amount=climate.custom_precipitation.Clamp(Vector3.Zero,Vector3.One)*(float)Math.Clamp(intensity,0,1);
        return new Settings { ["weather"]="Custom", ["weather_intensity"]=intensity,
            ["rain"]=amount.X,["snow"]=amount.Y,["hail"]=amount.Z,
            ["precipitation"]=Math.Clamp(amount.X+amount.Y+amount.Z,0,1),
            ["storm"]=Math.Clamp(climate.custom_storm*intensity,0,1),["fog"]=Math.Clamp(climate.custom_fog*intensity,0,1),
            ["dust"]=Math.Clamp(climate.custom_dust*intensity,0,1),["cloud_coverage"]=climate.cloud_coverage };
    }

    private static readonly string[] WeatherAmounts = { "precipitation", "rain", "snow", "hail", "storm", "fog", "dust" };

    private static Settings WeatherValue(EnvironmentClimate climate, int index)
    {
        index = Math.Clamp(index, 0, Weather.Length - 1);
        var result = new Settings
        {
            ["weather"] = Weather[index], ["precipitation"] = 0.0, ["rain"] = 0.0, ["snow"] = 0.0,
            ["hail"] = 0.0, ["storm"] = 0.0, ["fog"] = 0.0, ["dust"] = 0.0,
            ["cloud_coverage"] = climate.cloud_coverage, ["weather_intensity"] = climate.weather_intensity
        };
        switch (index)
        {
            case 1: result["cloud_coverage"] = .65; break;
            case 2: result["precipitation"] = result["rain"] = 1.0; result["cloud_coverage"] = .8; break;
            case 3:
                result["precipitation"] = result["rain"] = result["storm"] = result["cloud_coverage"] = 1.0;
                result["fog"] = .2;
                break;
            case 4: result["precipitation"] = result["snow"] = 1.0; result["cloud_coverage"] = .82; break;
            case 5: result["fog"] = 1.0; result["cloud_coverage"] = .9; break;
            case 6: result["dust"] = 1.0; result["cloud_coverage"] = .55; break;
            case 7: result["precipitation"] = result["hail"] = 1.0; result["cloud_coverage"] = .92; break;
        }
        return result;
    }

    private static Settings ScaledWeather(EnvironmentClimate climate, int index, double intensity)
    {
        var result = WeatherValue(climate, index);
        intensity = Math.Clamp(intensity, 0, 1);
        result["weather_intensity"] = intensity;
        result["cloud_coverage"] = Math.Max(climate.cloud_coverage, Mathf.Lerp(climate.cloud_coverage, result["cloud_coverage"].AsDouble(), intensity));
        foreach (string key in WeatherAmounts) result[key] = result[key].AsDouble() * intensity;
        return result;
    }
    public Settings blend_weather(Settings from,Settings to,double weight)
    {
        var result = from.Duplicate(true);
        BlendAtmosphere(result, to, weight);
        return result;
    }

    private static readonly string[] BlendedWeatherFields =
        { "precipitation", "rain", "snow", "hail", "storm", "fog", "dust", "weather_intensity", "cloud_coverage" };

    private static void BlendAtmosphere(Settings result, Settings target, double weight)
    {
        weight = Math.Clamp(weight, 0, 1);
        foreach (string key in BlendedWeatherFields)
            if (target.TryGetValue(key, out var value))
                result[key] = Mathf.Lerp(Get(result, key, 0.0).AsDouble(), value.AsDouble(), weight);
        if (weight < .5) return;
        if (target.TryGetValue("weather", out var weather)) result["weather"] = weather;
        if (target.TryGetValue("season", out var season)) result["season"] = season;
    }
    public double point_to_segment(Vector2 point,Vector2 a,Vector2 b)=>point.DistanceTo(Geometry2D.GetClosestPointToSegment(point,a,b));
    public double region_weight(Settings region, Vector3 point) =>
        Get(region, "enabled", true).AsBool() ? EnvironmentClimateRegion.Read(region).Weight(point) : 0;
}
