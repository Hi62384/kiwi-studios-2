using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

internal readonly record struct ScatterHabitatSample(float Temperature,float Humidity,float Shore,float Water,float Elevation,float Slope,
    IReadOnlyDictionary<string,double>? Biomes,float GroundCoverage=float.NaN,float Light=float.NaN,float Roughness=float.NaN);

internal sealed class ScatterSpeciesHabitat
{
    internal static readonly (string Key,string Label,Vector2 Full,float Step,float FadeScale)[] Fields =
    {
        ("temperature","Temperature (°C)",new Vector2(-100,100),.5f,10),
        ("humidity","Humidity",new Vector2(0,1),.01f,.25f),
        ("shore","Shore distance (m)",new Vector2(0,1000000),1,20),
        ("water","Water depth (m)",new Vector2(0,1000000),.1f,2),
        ("elevation","Elevation (m)",new Vector2(-10000,10000),1,50),
        ("slope","Slope (°)",new Vector2(0,90),1,20),
        ("ground_coverage","Painted ground coverage",new Vector2(0,1),.01f,.25f),
        ("sunlight","Direct sunlight",new Vector2(0,1),.01f,.25f),
        ("roughness","Ground normal variation (°)",new Vector2(0,180),1,30)
    };
    private readonly Vector2[] _ranges;
    internal readonly string[] Biomes;
    internal readonly float Feather,Growth,Offset,Alignment;
    internal bool NeedsWater=>_ranges[3]!=Fields[3].Full;
    internal bool NeedsGround=>_ranges[6]!=Fields[6].Full;
    internal bool NeedsLight=>_ranges[7]!=Fields[7].Full;
    internal bool NeedsRoughness=>_ranges[8]!=Fields[8].Full;
    internal bool NeedsClimate=>Growth>0||_ranges[0]!=Fields[0].Full||_ranges[1]!=Fields[1].Full||_ranges[2]!=Fields[2].Full;
    internal bool Valid=>_ranges.Select((range,index)=>range.IsFinite()&&range.X<=range.Y&&range.X>=Fields[index].Full.X&&range.Y<=Fields[index].Full.Y).All(x=>x)
        &&Biomes.Length<=64&&Biomes.All(id=>!string.IsNullOrWhiteSpace(id))
        &&float.IsFinite(Feather)&&Feather is >=0 and <=1&&float.IsFinite(Growth)&&Growth is >=0 and <=1
        &&float.IsFinite(Offset)&&Offset is >=-100 and <=100&&float.IsFinite(Alignment)&&Alignment is >=-1 and <=1;
    internal ScatterSpeciesHabitat(Settings settings)
    {
        _ranges=Fields.Select(field=>settings.GetValueOrDefault(field.Key,field.Full).AsVector2()).ToArray();
        Biomes=settings.GetValueOrDefault("biome_ids",Array.Empty<string>()).AsStringArray().Distinct(StringComparer.Ordinal).ToArray();
        Feather=settings.GetValueOrDefault("feather",0f).AsSingle();Growth=settings.GetValueOrDefault("growth",0f).AsSingle();
        Offset=settings.GetValueOrDefault("offset",0f).AsSingle();Alignment=settings.GetValueOrDefault("alignment",-1f).AsSingle();
    }
    internal static ScatterSpeciesHabitat? Read(Settings entry)
    {
        if(!entry.TryGetValue("habitat",out var raw)||raw.VariantType!=Variant.Type.Dictionary)return null;
        using var data=raw.AsGodotDictionary();
        return data.GetValueOrDefault("enabled",true).AsBool()?new ScatterSpeciesHabitat(data):null;
    }
    private float Range(int index,float value)
    {
        var range=_ranges[index];
        if(range==Fields[index].Full)return 1;
        if(!float.IsFinite(value))return 0;
        // Unrestricted endpoints remain unrestricted. The feather is in
        // field-appropriate units, not a percentage of an infinite sentinel.
        float distance=value<range.X&&range.X>Fields[index].Full.X?range.X-value:
            value>range.Y&&range.Y<Fields[index].Full.Y?value-range.Y:0;
        if(distance==0)return 1;
        float fade=Feather*Fields[index].FadeScale;
        if(fade<=0||distance>=fade)return 0;
        float t=1-distance/fade;return t*t*(3-2*t);
    }
    internal double Score(ScatterHabitatSample sample)
    {
        double score=Range(0,sample.Temperature)*Range(1,sample.Humidity)*Range(2,sample.Shore)*
            Range(3,sample.Water)*Range(4,sample.Elevation)*Range(5,sample.Slope)*
            Range(6,sample.GroundCoverage)*Range(7,sample.Light)*Range(8,sample.Roughness);
        if(score<=0||Biomes.Length==0)return score;
        if(sample.Biomes==null)return 0;
        double biome=0;
        foreach(string id in Biomes)if(sample.Biomes.TryGetValue(id,out double weight)&&double.IsFinite(weight))biome+=weight;
        return score*Math.Clamp(biome,0,1);
    }
    internal Vector3 GrowthScale(ScatterHabitatSample sample)
    {
        if(Growth<=0)return Vector3.One;
        // Artistic environmental response, not a physical growth solver.
        float moisture=float.IsFinite(sample.Humidity)?Math.Clamp(sample.Humidity,0,1):.5f;
        float steep=Math.Clamp(sample.Slope/90,0,1);
        float vertical=1+Growth*((moisture-.5f)*.6f-steep*.2f);
        float horizontal=1+Growth*((moisture-.5f)*.2f+steep*.1f);
        return new Vector3(horizontal,vertical,horizontal);
    }
}
