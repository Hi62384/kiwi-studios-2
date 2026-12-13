using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using Regions = Godot.Collections.Array;

internal enum EnvironmentPrecipitationKind { Rain, Snow, Hail, Dust }

internal sealed class EnvironmentPrecipitationField
{
    internal readonly record struct Region(EnvironmentClimateRegion Shape, int Priority, string Id,
        Vector3? Amount, float? Temperature, float? Humidity, Vector3? Wind, EnvironmentWindField Field,
        float? CloudOverride, Vector3? WeatherAtmosphere, float? IntensityMultiplier, float? DustAmount,
        float TemperatureOffset,float HumidityOffset,Vector3? ExplicitAmount,float? FogOverride,float? ExplicitDust);
    internal readonly record struct SurfaceSample(Vector3 Amount, float Temperature, float Humidity, Vector3 Wind, Vector3 Atmosphere);
    private readonly List<Region> _regions = new();
    private readonly List<Region> _near = new();
    private readonly List<Region> _nearPrecipitation = new();
    private readonly List<Region> _nearDust = new();
    private int? _regionsHash;
    private (Vector4 Base, Vector3 Thermal, Aabb Bounds, double Time, float Dust)? _sample;
    private bool _moving;
    private Vector3 _maximum;
    private float _maximumDust;
    internal int Revision { get; private set; }
    internal bool Spatial => _sample is { } sample && (sample.Thermal.Z > 0 || _nearPrecipitation.Count > 0 || _nearDust.Count > 0);
    internal bool SpatialFor(EnvironmentPrecipitationKind kind) => _sample is { } sample &&
        (kind == EnvironmentPrecipitationKind.Dust ? _nearDust.Count > 0 :
         _nearPrecipitation.Count > 0 || kind != EnvironmentPrecipitationKind.Hail && sample.Thermal.Z > 0);

    internal static void ReadRegions(Regions regions, List<Region> output, bool surface = false, EnvironmentClimate? solarClimate = null)
    {
        output.Clear();
        foreach (var value in regions)
        {
            using var region = value.AsGodotDictionary();
            if (!region.GetValueOrDefault("enabled", true).AsBool()) continue;
            using var local = region.TryGetValue("overrides", out var options) ? options.AsGodotDictionary() : new Settings();
            Vector3? amount = null;
            float? dustAmount=null;
            float? cloudOverride = solarClimate != null && local.TryGetValue("cloud_coverage", out var clouds) ? clouds.AsSingle() : null;
            Vector3? weatherAtmosphere = null;
            if (local.TryGetValue("weather", out var kind))
            {
                float strength = Math.Clamp(local.GetValueOrDefault("weather_intensity", 1f).AsSingle(), 0, 1);
                if (solarClimate != null)
                {
                    int weatherIndex = Array.IndexOf(EnvironmentClimate.weather_options(), kind.AsString());
                    if (weatherIndex >= 0)
                    {
                        using var target = solarClimate._scaled_weather(weatherIndex, strength);
                        weatherAtmosphere = new Vector3(target["cloud_coverage"].AsSingle(), target["fog"].AsSingle(), target["dust"].AsSingle());
                    }
                }
                amount = kind.AsString() switch
                {
                    "Rain" or "Storm" => new Vector3(strength, 0, 0),
                    "Snow" => new Vector3(0, strength, 0),
                    "Hail" => new Vector3(0, 0, strength),
                    "Clear" or "Cloudy" or "Fog" or "Dust" => Vector3.Zero,
                    _ => null
                };
                if(amount.HasValue)dustAmount=kind.AsString()=="Dust"?strength:0;
            }
            float? multiplier = amount == null && local.TryGetValue("weather_intensity", out var inherited)
                ? Math.Clamp(inherited.AsSingle(), 0, 1) : null;
            float? temperature = local.TryGetValue("temperature", out var configured) ? configured.AsSingle() : null;
            float? humidity = surface && local.TryGetValue("humidity", out var wet) ? wet.AsSingle() : null;
            Vector3? wind = surface && local.TryGetValue("wind_velocity", out var velocity) ? velocity.AsVector3() : null;
            var field = surface ? EnvironmentWindField.Read(region) : default;
            float temperatureOffset=local.GetValueOrDefault("temperature_offset",0f).AsSingle();
            float humidityOffset=surface?local.GetValueOrDefault("humidity_offset",0f).AsSingle():0;
            Vector3? explicitAmount=local.TryGetValue("precipitation",out var explicitValue)&&explicitValue.VariantType==Variant.Type.Vector3
                ?explicitValue.AsVector3().Clamp(Vector3.Zero,Vector3.One):null;
            float? fogOverride=solarClimate!=null&&local.TryGetValue("fog",out var fog)?Math.Clamp(fog.AsSingle(),0,1):null;
            float? explicitDust=local.TryGetValue("dust",out var dust)?Math.Clamp(dust.AsSingle(),0,1):null;
            if (amount != null || multiplier != null || temperature != null || humidity != null || wind != null || field.Mode > 0 || cloudOverride != null || weatherAtmosphere != null || temperatureOffset!=0 || humidityOffset!=0 || explicitAmount!=null || fogOverride!=null || explicitDust!=null)
                output.Add(new Region(EnvironmentClimateRegion.Read(region), region.GetValueOrDefault("priority", 0).AsInt32(),
                    region.GetValueOrDefault("id", "").AsString(), amount, temperature, humidity, wind, field, cloudOverride, weatherAtmosphere, multiplier, dustAmount,temperatureOffset,humidityOffset,explicitAmount,fogOverride,explicitDust));
        }
        output.Sort((left, right) => left.Priority != right.Priority
            ? left.Priority.CompareTo(right.Priority) : string.CompareOrdinal(left.Id, right.Id));
    }

    internal static Vector3 Thermal(EnvironmentClimate climate) => new((float)climate.altitude_temperature_lapse,
        (float)climate.snow_line_temperature, climate.temperature_precipitation ? Math.Max(.05f, (float)climate.sleet_range / 2) : 0);

    internal void Prepare(Regions regions, Aabb bounds, Vector4 global, EnvironmentClimate climate,double time=0,float dust=0)
    {
        int regionHash = GD.Hash(regions);
        bool changed = regionHash != _regionsHash;
        if (changed)
        {
            _regionsHash = regionHash;
            ReadRegions(regions, _regions);
            _moving=_regions.Exists(region=>region.Shape.Moving);
        }
        var thermal = Thermal(climate);
        double sampleTime=_moving?time:0;
        dust=float.IsFinite(dust)?Math.Clamp(dust,0,1):0;
        var input = (global, thermal, bounds,sampleTime,dust);
        if (!changed && _sample == input) return;
        _sample = input;
        Revision++;
        if (changed || bounds != _lastBounds || _moving)
        {
            _lastBounds = bounds;
            _near.Clear();
            foreach (var region in _regions)
                if (region.Shape.Intersects(bounds,sampleTime)) _near.Add(region);
            _nearPrecipitation.Clear();
            _nearDust.Clear();
            foreach (var region in _near)
            {
                if (region.Amount.HasValue || region.IntensityMultiplier.HasValue || region.ExplicitAmount.HasValue ||
                    region.Temperature.HasValue || region.TemperatureOffset != 0) _nearPrecipitation.Add(region);
                if (region.DustAmount.HasValue || region.IntensityMultiplier.HasValue || region.ExplicitDust.HasValue)
                    _nearDust.Add(region);
            }
        }
        _maximum = new Vector3(global.X, global.Y, global.Z);
        _maximumDust=dust;
        float total = _maximum.X + _maximum.Y;
        foreach (var region in _near)
        {
            if(region.DustAmount is { } localDust)_maximumDust=Math.Max(_maximumDust,localDust);
            if(region.ExplicitDust is { } directDust)_maximumDust=Math.Max(_maximumDust,directDust);
            if(region.Amount is { } amount)
            {
                _maximum=_maximum.Max(amount);
                total=Math.Max(total,amount.X+amount.Y);
            }
            if(region.ExplicitAmount is { } direct)
            {
                _maximum=_maximum.Max(direct);
                total=Math.Max(total,direct.X+direct.Y);
            }
        }
        if (thermal.Z > 0) _maximum = new Vector3(total, total, _maximum.Z);
    }

    private Aabb _lastBounds;
    internal float Maximum(EnvironmentPrecipitationKind kind) => kind==EnvironmentPrecipitationKind.Dust?_maximumDust:_maximum[(int)kind];

    internal static SurfaceSample Sample(Vector4 global, Vector3 thermal, IReadOnlyList<Region> regions, Vector3 point,
        float humidity = 0, Vector3 wind = default, double time = 0, Vector3 atmosphere = default)
    {
        var amount = new Vector3(global.X, global.Y, global.Z);
        float temperature = global.W - thermal.X * point.Y;
        for (int i = 0; i < regions.Count; i++)
        {
            var region = regions[i];
            float strength = region.Shape.Weight(point,time);
            if (strength <= 0) continue;
            if (region.Amount is { } overrideAmount) amount = amount.Lerp(overrideAmount, strength);
            if (region.IntensityMultiplier is { } multiplier)
            {
                float factor = Mathf.Lerp(1, multiplier, strength);
                amount *= factor;
                atmosphere.Y *= factor; atmosphere.Z *= factor;
            }
            if (region.Temperature is { } overrideTemperature) temperature = Mathf.Lerp(temperature, overrideTemperature, strength);
            if (region.Humidity is { } overrideHumidity) humidity = Mathf.Lerp(humidity, overrideHumidity, strength);
            if (region.Wind is { } overrideWind) wind = wind.Lerp(overrideWind, strength);
            if (region.Field.Mode > 0) wind += region.Field.At(point, time).Velocity * strength;
            if (region.WeatherAtmosphere is { } weatherAtmosphere) atmosphere = atmosphere.Lerp(weatherAtmosphere, strength);
            if (region.CloudOverride is { } cloud) atmosphere.X = Mathf.Lerp(atmosphere.X, cloud, strength);
            temperature+=region.TemperatureOffset*strength;
            humidity=Math.Clamp(humidity+region.HumidityOffset*strength,0,1);
            if(region.FogOverride is { } fog)atmosphere.Y=Mathf.Lerp(atmosphere.Y,fog,strength);
            if(region.ExplicitDust is { } directDust)atmosphere.Z=Mathf.Lerp(atmosphere.Z,directDust,strength);
            if(region.ExplicitAmount is { } direct)amount=amount.Lerp(direct,strength);
        }
        if (thermal.Z > 0)
        {
            float total = amount.X + amount.Y;
            float liquid = Mathf.SmoothStep(thermal.Y - thermal.Z, thermal.Y + thermal.Z, temperature);
            amount.X = total * liquid;
            amount.Y = total * (1 - liquid);
        }
        return new SurfaceSample(amount, temperature, humidity, wind, atmosphere);
    }

    internal float Amount(Vector3 point, EnvironmentPrecipitationKind kind)
    {
        if(_sample is not { } sample)return 0;
        // The particle renderer needs only the selected scalar channel. Keep
        // the full shared evaluator for temperature-driven rain/snow partitioning.
        if(kind!=EnvironmentPrecipitationKind.Dust)
        {
            if(sample.Thermal.Z>0 && kind!=EnvironmentPrecipitationKind.Hail)
                return Sample(sample.Base,sample.Thermal,_nearPrecipitation,point,time:sample.Time).Amount[(int)kind];
            int axis=(int)kind;
            float value=sample.Base[axis];
            foreach(var region in _nearPrecipitation)
            {
                if(!region.Amount.HasValue&&!region.IntensityMultiplier.HasValue&&!region.ExplicitAmount.HasValue)continue;
                float strength=region.Shape.Weight(point,sample.Time);
                if(strength<=0)continue;
                if(region.Amount is { } local)value=Mathf.Lerp(value,local[axis],strength);
                if(region.IntensityMultiplier is { } multiplier)value*=Mathf.Lerp(1,multiplier,strength);
                if(region.ExplicitAmount is { } direct)value=Mathf.Lerp(value,direct[axis],strength);
            }
            return value;
        }
        float amount=sample.Dust;
        foreach(var region in _nearDust)
        {
            float weight=region.Shape.Weight(point,sample.Time);
            if(weight<=0)continue;
            if(region.DustAmount is { } local)amount=Mathf.Lerp(amount,local,weight);
            if(region.IntensityMultiplier is { } multiplier)amount*=Mathf.Lerp(1,multiplier,weight);
            if(region.ExplicitDust is { } direct)amount=Mathf.Lerp(amount,direct,weight);
        }
        return Math.Clamp(amount,0,1);
    }
}
