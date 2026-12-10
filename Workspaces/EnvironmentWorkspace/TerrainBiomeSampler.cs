using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

internal sealed class TerrainBiomeSampler
{
    private static readonly string[] ExtraRanges={"cave_depth","submersion","water_depth"};
    internal bool UsesWaterDepth=>_usesWaterDepth;
    private readonly bool _usesWaterDepth;
    internal const int MaxCaveRegions=32;
    private readonly record struct CaveRegion(Vector3 Center,double Radius,double Feather,double Weight)
    {
        internal double Coverage(Vector3 point)
        {
            double distance=Center.DistanceTo(point);
            if(distance>=Radius)return 0;
            double fade=Radius*Feather;
            return Weight*(fade<=0?1:1-Mathf.SmoothStep(Radius-fade,Radius,distance));
        }
    }
    private sealed record Rule(string Id,Settings Values,FastNoiseLite Noise,float[] Mask,CaveRegion[] Regions,TerrainCavePaintStroke[] Strokes);
    private readonly bool _hasCaveRegions;
    private static CaveRegion[] ReadRegions(Settings definition)
    {
        if(!definition.TryGetValue("cave_regions",out var value)||value.VariantType!=Variant.Type.Array)return Array.Empty<CaveRegion>();
        var regions=new List<CaveRegion>();
        foreach(var entry in value.AsGodotArray())
        {
            if(regions.Count>=MaxCaveRegions)break;
            if(entry.VariantType!=Variant.Type.Dictionary)continue;
            var region=entry.AsGodotDictionary();
            var center=Get(region,"center",Vector3.Zero).AsVector3();
            double radius=Get(region,"radius",3.0).AsDouble(),feather=Get(region,"feather",.25).AsDouble(),weight=Get(region,"weight",1.0).AsDouble();
            if(center.IsFinite()&&double.IsFinite(radius)&&radius>0&&double.IsFinite(feather)&&double.IsFinite(weight))
                regions.Add(new CaveRegion(center,radius,Math.Clamp(feather,0,1),Math.Clamp(weight,0,1)));
        }
        return regions.ToArray();
    }
    private static double RegionWeight(Rule rule,Vector3 point)
    {
        double coverage=0;
        foreach(var region in rule.Regions)coverage=Math.Max(coverage,region.Coverage(point));
        foreach(var stroke in rule.Strokes)coverage=stroke.Apply(point,coverage);
        return coverage;
    }
    private readonly Rule[] _rules;
    private readonly string[] _ruleIds;
    private readonly string _fallback,_caveFallback;
    internal static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    internal TerrainBiomeSampler(Resource owner,Settings noises)
    {
        var masks=owner.Get("paint_masks").AsGodotDictionary();_fallback=owner.Get("fallback_id").AsString();_caveFallback=owner.Get("cave_fallback_id").AsString();var rules=new List<Rule>();
        foreach(var entry in owner.Get("definitions").AsGodotArray()){var values=entry.AsGodotDictionary();string id=values["id"].AsString();if(noises.TryGetValue(id,out var noise))rules.Add(new Rule(id,values,noise.As<FastNoiseLite>(),Get(masks,id,Array.Empty<float>()).AsFloat32Array(),ReadRegions(values),TerrainCavePaintStroke.Read(values)));}_rules=rules.ToArray();_hasCaveRegions=_rules.Any(rule=>rule.Regions.Length>0||rule.Strokes.Length>0);_usesWaterDepth=_rules.Any(rule=>rule.Values.ContainsKey("water_depth"));_ruleIds=_rules.Select(rule=>rule.Id).Distinct(StringComparer.Ordinal).ToArray();
    }
    internal static double Range(double value,Vector2 limits,double transition)
    {double fade=Math.Max(.0001,((double)limits.Y-limits.X)*transition);return Mathf.SmoothStep(limits.X-fade,limits.X,value)*(1-Mathf.SmoothStep(limits.Y,limits.Y+fade,value));}
    private static bool ShoreRestricted(Vector2 limits)=>limits.X>-10000||limits.Y<10000;
    internal static double ShoreRange(double distance,Vector2 limits,double transition,double explicitFade,bool waterAvailable)
    {
        bool openLow=limits.X<=-10000,openHigh=limits.Y>=10000;
        if(openLow&&openHigh)return 1;
        if(!waterAvailable||!double.IsFinite(distance))return 0;
        // A legacy (-10000,8) one-sided range must not acquire a 2 km
        // transition just because its unused lower endpoint is a sentinel.
        double width=openLow?Math.Max(1,Math.Abs(limits.Y)):openHigh?Math.Max(1,Math.Abs(limits.X)):Math.Max(.01,(double)limits.Y-limits.X);
        double fade=explicitFade>0?explicitFade:Math.Clamp(width*transition,.01,100);
        return (openLow?1:Mathf.SmoothStep(limits.X-fade,limits.X,distance))*
            (openHigh?1:1-Mathf.SmoothStep(limits.Y,limits.Y+fade,distance));
    }
    internal static double MaskAt(float[] mask,int x,int z,int n)
    {
        if(mask.Length==n*n)return mask[x+z*n];int old=(int)Math.Round(Math.Sqrt(mask.Length),MidpointRounding.AwayFromZero);if(old<2||old*old!=mask.Length)return 0;
        var p=new Vector2(x,z)/Math.Max(1,n-1)*(old-1);var cell=new Vector2I(Math.Min((int)Math.Floor(p.X),old-2),Math.Min((int)Math.Floor(p.Y),old-2));var f=p-(Vector2)cell;
        return Mathf.Lerp(Mathf.Lerp(mask[cell.X+cell.Y*old],mask[cell.X+1+cell.Y*old],f.X),Mathf.Lerp(mask[cell.X+(cell.Y+1)*old],mask[cell.X+1+(cell.Y+1)*old],f.X),f.Y);
    }
    internal Dictionary<string,double> Sample(Vector2 point,double elevation,double slope,double temperature,double humidity,double shore,double roughness,int index,int n,Settings features,Dictionary<string,double>? reuse=null)
    {
        var result=reuse??new Dictionary<string,double>(StringComparer.Ordinal);result.Clear();double total=0;string fallback="";bool cave=Get(features,"domain","surface").AsString()=="cave";
        foreach(var rule in _rules)
        {
            string id=rule.Id;var definition=rule.Values;var shoreLimits=Get(definition,"shore_distance",new Vector2(-100000,100000)).AsVector2();
            if(cave){if(fallback.Length==0||id==_caveFallback)fallback=id;}
            else if(id==_fallback||(fallback.Length==0&&!ShoreRestricted(shoreLimits)&&!definition.ContainsKey("water_depth")))fallback=id;
            double transition=Math.Clamp(Get(definition,"transition",.2).AsDouble(),.001,1),suitability=Math.Max(0,Get(definition,"weight",1.0).AsDouble());
            suitability*=Range(temperature,Get(definition,"temperature",new Vector2(-100000,100000)).AsVector2(),transition);
            suitability*=Range(humidity,Get(definition,"humidity",new Vector2(-100000,100000)).AsVector2(),transition);
            suitability*=Range(elevation,Get(definition,"altitude",new Vector2(-100000,100000)).AsVector2(),transition);
            suitability*=Range(slope,Get(definition,"slope",new Vector2(-100000,100000)).AsVector2(),transition);
            suitability*=ShoreRange(shore,shoreLimits,transition,Get(definition,"shore_transition",0.0).AsDouble(),Get(features,"water_available",true).AsBool());
            suitability*=Range(roughness,Get(definition,"roughness",new Vector2(-100000,100000)).AsVector2(),transition);
            foreach(string key in ExtraRanges)if(definition.TryGetValue(key,out var limits)&&features.TryGetValue(key,out var sample))suitability*=Range(sample.AsDouble(),limits.AsVector2(),transition);
            if(!cave&&definition.ContainsKey("water_depth")&&!Get(features,"water_available",true).AsBool())suitability=0;
            if(definition.TryGetValue("geology",out var allowed)&&features.TryGetValue("geology",out var geology)&&!allowed.AsGodotArray().Any(value=>value.AsInt64()==geology.AsInt64()))suitability=0;
            if(definition.TryGetValue("surface_type",out var surface)&&surface.AsString()!="any"&&surface.AsString()!=Get(features,"surface_type","any").AsString())suitability=0;
            double frequency=Math.Clamp(Get(definition,"frequency",1.0).AsDouble(),0,1),sampled=features.TryGetValue("noise_position",out var position)?rule.Noise.GetNoise3Dv(position.AsVector3()):rule.Noise.GetNoise2Dv(point),region=Math.Clamp(.5+sampled*.75,0,1);
            if(frequency<1)suitability*=frequency>0?Mathf.SmoothStep(1-frequency-transition*.25,1-frequency+transition*.25,region):0;
            if(rule.Mask.Length>0)suitability=Mathf.Lerp(suitability,1,Math.Clamp(MaskAt(rule.Mask,index%n,index/n,n),0,1));result[id]=suitability;total+=suitability;
        }
        if(total<=.000001&&fallback.Length>0){result[fallback]=1;total=1;}
        if(total>0)foreach(string id in _ruleIds)if(result.ContainsKey(id))result[id]/=total;
        // Explicit volumetric overrides are applied after procedural normalization.
        // Overlapping authored regions share at most full coverage; no extra voxel grids.
        if(cave&&_hasCaveRegions&&features.TryGetValue("noise_position",out var volumePosition))
        {
            Vector3 local=volumePosition.AsVector3();
            if(local.IsFinite())
            {
                double authored=0;
                foreach(var rule in _rules)authored+=RegionWeight(rule,local);
                if(authored>0)
                {
                    double coverage=Math.Min(1,authored);
                    foreach(var rule in _rules)
                        result[rule.Id]=result[rule.Id]*(1-coverage)+RegionWeight(rule,local)*coverage/authored;
                }
            }
        }
        return result;
    }
}
