using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TerrainGenerationOperations : RefCounted
{
    private readonly EnvironmentDataHash _hash=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static double D(Resource owner,string key)=>owner.Get(key).AsDouble();
    private static double Number(Settings values,string key,double fallback)=>Get(values,key,fallback).AsDouble();
    private static double Smooth(double from,double to,double value)=>Mathf.SmoothStep(from,to,value);
    public string[] validate(Resource owner)
    {
        var errors=new List<string>();
        foreach(string field in new[]{"lacunarity","gain","medium_weight","fine_weight","warp_strength","sharpness","direction","island_radius","transition"})
            if(!double.IsFinite(D(owner,field))) {errors.Add("Terrain generator values must be finite.");break;}
        using var layers = owner.Get("layers").AsGodotArray();
        foreach(var entry in layers)
        {
            using var layer=entry.AsGodotDictionary();
            if(Get(layer,"type", "").AsString()=="Foundation")
            {
                var polygon=Get(layer,"polygon",Array.Empty<Vector2>()).AsVector2Array();var plane=Get(layer,"plane",new Plane(Vector3.Up,0)).AsPlane();double feather=Number(layer,"feather",1);
                if(polygon.Length<3 || Geometry2D.TriangulatePolygon(polygon).Length==0 || !plane.Normal.IsFinite() || !float.IsFinite(plane.D) || Math.Abs(plane.Normal.Y)<.2) errors.Add("Foundation modifiers need a valid footprint and a near-horizontal finite plane.");
                if(!double.IsFinite(feather)||feather<0)errors.Add("Foundation blending distance must be finite and nonnegative.");
            }
            foreach(string field in new[]{"width","length","height","direction","sharpness","ridge_complexity","branching","slope_steepness","foothill_strength","dune_spacing","dune_irregularity"})if(!double.IsFinite(Number(layer,field,1))) {errors.Add("Landform values must be finite.");break;}
            if(!Get(layer,"center",Vector2.Zero).AsVector2().IsFinite())errors.Add("Landform positions must be finite.");
        }
        return errors.ToArray();
    }
    public long signature(Resource owner)
    {
        using var values=new GArray();foreach(string field in new[]{"profile","noise_type","octaves","lacunarity","gain","medium_weight","fine_weight","warp_strength","sharpness","direction","island_radius","transition","layers","foundation_edits"})values.Add(owner.Get(field));return _hash.value(values);
    }
    public void prepare(Resource owner,long seed,double frequency)
    {
        using var inputs = new GArray {signature(owner),seed,frequency};
        long key=unchecked((uint)GD.Hash(inputs));using var noises=owner.Get("_noise").AsGodotArray();if(owner.Get("_key").AsInt64()==key && noises.Count==3)return;
        owner.Set("_key",key);noises.Clear();int type=owner.Get("noise_type").AsInt32();
        for(int scale=0;scale<3;scale++)
        {
            var noise=new FastNoiseLite {Seed=unchecked((int)(seed+scale*173)),Frequency=(float)Math.Max(.000001,frequency*Math.Pow(3,scale)),NoiseType=type==1?FastNoiseLite.NoiseTypeEnum.Perlin:type==3?FastNoiseLite.NoiseTypeEnum.Cellular:FastNoiseLite.NoiseTypeEnum.SimplexSmooth,FractalType=FastNoiseLite.FractalTypeEnum.Fbm,FractalOctaves=Math.Clamp(owner.Get("octaves").AsInt32(),1,10),FractalLacunarity=(float)Math.Clamp(D(owner,"lacunarity"),1,5),FractalGain=(float)Math.Clamp(D(owner,"gain"),.01,1)};
            noises.Add(noise);
        }
        owner.Set("_warp",new FastNoiseLite {Seed=unchecked((int)(seed+971)),Frequency=(float)Math.Max(.000001,frequency*.7)});
    }
    public double value(Resource owner, Vector2 point, Vector2 dimensions, double amplitude, double baseHeight) =>
        PrepareSampler(owner, dimensions, amplitude, baseHeight)(point);

    internal Func<Vector2, double> PrepareSampler(Resource owner, Vector2 dimensions, double amplitude, double baseHeight)
    {
        int type = owner.Get("noise_type").AsInt32(), profile = owner.Get("profile").AsInt32();
        double warpStrength = Math.Max(D(owner, "warp_strength"), type == 4 ? 1 : 0);
        var warp = warpStrength > 0 ? owner.Get("_warp").As<FastNoiseLite>() : null;
        using var noises = owner.Get("_noise").AsGodotArray();
        var macroNoise = noises[0].As<FastNoiseLite>();
        var mediumNoise = noises[1].As<FastNoiseLite>();
        var fineNoise = noises[2].As<FastNoiseLite>();
        double mediumWeight = D(owner, "medium_weight"), fineWeight = D(owner, "fine_weight");
        double sharpness = Math.Max(.1, D(owner, "sharpness")), radius = D(owner, "island_radius");
        double transition = D(owner, "transition");
        float rotation = (float)-Mathf.DegToRad(D(owner, "direction"));
        var landforms = new List<(TerrainLandform Shape, TerrainMask Mask, string Blend)>();
        using var layers = owner.Get("layers").AsGodotArray();
        foreach (var value in layers)
        {
            using var layer = value.AsGodotDictionary();
            if (!Get(layer, "enabled", true).AsBool() || Get(layer, "type", "").AsString() == "Foundation") continue;
            using var filter = layer.TryGetValue("mask", out var maskValue) && maskValue.VariantType == Variant.Type.Dictionary
                ? maskValue.AsGodotDictionary() : null;
            landforms.Add((TerrainLandform.Read(layer), TerrainMask.Read(filter), Get(layer, "blend", "add").AsString()));
        }
        if (profile == 0 || amplitude == 0)
            return landforms.Count == 0 ? _ => baseHeight : point => ApplyLandforms(point, baseHeight);
        return Sample;

        double Sample(Vector2 point)
        {
            var p = point;
            if (warp != null)
                p += new Vector2(warp.GetNoise2Dv(point), warp.GetNoise2Dv(point + new Vector2(74, 193))) * (float)warpStrength;
            double macro = macroNoise.GetNoise2Dv(p);
            double medium = mediumWeight == 0 ? 0 : mediumNoise.GetNoise2Dv(p) * mediumWeight;
            double fine = fineWeight == 0 ? 0 : fineNoise.GetNoise2Dv(p) * fineWeight;
            double result = macro + medium + fine;
            var rotated = p.Rotated(rotation);
            var unit = point / dimensions * 2;
            if (type == 2) result = Math.Pow(Math.Max(0, 1 - Math.Abs(macro)), sharpness) - .5 + medium + fine;
            switch (profile)
            {
                case 2: result = Math.Pow(Math.Max(0, 1 - Math.Abs(macro)), sharpness) - .4 + medium + fine; break;
                case 3: result = (result + .7) * (1 - Smooth(Math.Max(.01, radius - transition), Math.Max(.02, radius), unit.Length())) - .4; break;
                case 4: result = Math.Pow(Math.Clamp(result + .6, 0, 1), 1.8) * 1.8 - .5; break;
                case 5: result = Math.Pow((Math.Sin(rotated.X * .7 + macro * 3) + 1) * .5, 2.5) * .7 + medium * .3 + fine * .2; break;
                case 6: result = .5 + medium - 1.2 * Math.Exp(Math.Pow((rotated.X - Math.Sin(rotated.Y * .12) * dimensions.X * .12) / Math.Max(.1, dimensions.X * .07), 2) * -1); break;
                case 7: result = Mathf.Lerp(result, Math.Floor(result / .25 + .5) * .25, .85); break;
                case 8: result = unit.X * .7 + medium + fine; break;
            }
            return ApplyLandforms(point, baseHeight + result * amplitude);
        }

        double ApplyLandforms(Vector2 point, double elevation)
        {
            foreach (var (shape, filter, blend) in landforms)
            {
                double contribution = shape.Sample(point);
                double weight = filter.Sample(point);
                elevation = blend switch
                {
                    "maximum" => Mathf.Lerp(elevation, Math.Max(elevation, baseHeight + contribution), weight),
                    "minimum" => Mathf.Lerp(elevation, Math.Min(elevation, baseHeight + contribution), weight),
                    "replace" => Mathf.Lerp(elevation, baseHeight + contribution, weight),
                    _ => elevation + contribution * weight
                };
            }
            return elevation;
        }
    }

    public double mask(Vector2 point, Settings settings) => TerrainMask.Read(settings).Sample(point);

    private readonly record struct TerrainMask(bool Enabled, Vector2 Center, double Radius, double Inner, bool Invert)
    {
        internal static TerrainMask Read(Settings? settings) => settings == null || settings.Count == 0
            ? default : new(true, Get(settings, "center", Vector2.Zero).AsVector2(), Math.Max(.001, Number(settings, "radius", 1)),
                Math.Clamp(1 - Number(settings, "falloff", .25), 0, .999), Get(settings, "invert", false).AsBool());

        internal double Sample(Vector2 point)
        {
            if (!Enabled) return 1;
            double weight = 1 - Smooth(Inner, 1, point.DistanceTo(Center) / Radius);
            return Invert ? 1 - weight : weight;
        }
    }

    public double landform(Vector2 point, Settings settings) => TerrainLandform.Read(settings).Sample(point);

    private readonly record struct TerrainLandform(string Type, Vector2 Center, float Rotation,
        double Width, double Length, double Height, double Sharpness, double Complexity, double Branching,
        double Steepness, double Foothills, double Phase, string ValleyProfile, double DuneSpacing, double DuneIrregularity, bool BoundedDunes)
    {
        internal static TerrainLandform Read(Settings settings) => new(
            Get(settings, "type", "Hill").AsString(), Get(settings, "center", Vector2.Zero).AsVector2(),
            (float)-Mathf.DegToRad(Number(settings, "direction", 0)), Math.Max(.01, Number(settings, "width", 5)),
            Math.Max(.01, Number(settings, "length", 20)), Number(settings, "height", 5), Math.Max(.1, Number(settings, "sharpness", 2)),
            Math.Clamp(Number(settings, "ridge_complexity", 0), 0, 1), Math.Clamp(Number(settings, "branching", .6), 0, 1),
            Math.Clamp(Number(settings, "slope_steepness", 1), .25, 4), Math.Clamp(Number(settings, "foothill_strength", 0), 0, 1),
            SeedPhase(Get(settings, "variation_seed", 0).AsInt64()), Get(settings, "valley_profile", "Smooth").AsString(),
            Math.Max(.01, Number(settings, "dune_spacing", Number(settings, "width", 5))), Math.Clamp(Number(settings, "dune_irregularity", 0), 0, 1),
            settings.ContainsKey("dune_spacing"));

        // A small deterministic integer mixer; no mutable random stream, per-sample
        // resource creation, or dependence on the order chunks are generated.
        private static double SeedPhase(long seed)
        {
            if(seed == 0) return 0;
            unchecked
            {
                ulong value=(ulong)seed;
                value=(value^(value>>30))*0xbf58476d1ce4e5b9UL;
                value=(value^(value>>27))*0x94d049bb133111ebUL;
                value^=value>>31;
                return (value>>11)*(Math.Tau/9007199254740992.0);
            }
        }

        internal double Sample(Vector2 point)
        {
            var p = (point - Center).Rotated(Rotation);
            double radial = new Vector2((float)(p.X / Width), (float)(p.Y / Length)).Length();
            double axial = p.X / Width, winding = Math.Sin(p.Y / Math.Max(1, Length) * Math.Tau) * Width * .35;
            switch (Type)
            {
                case "Mountain range":
                    double along = p.Y / Length;
                    if (Math.Abs(along) >= 1) return 0;
                    // A connected main ridge with seeded changes in its centerline
                    // and elevation. The modulation has a positive floor, so it
                    // cannot break the range into disconnected cone-shaped peaks.
                    double center = winding + Width * Complexity * .18 * Math.Sin(along * Math.Tau * 1.5 + Phase);
                    double distance = Math.Abs((p.X - center) / Width);
                    double profile = Sharpness * Steepness;
                    double peaks = 1 - .25 * Complexity * (1 - .65 * Math.Cos(along * Math.Tau * 2.3 + Phase)
                        - .35 * Math.Cos(along * Math.Tau * 4.7 + Phase * .5));
                    double ridge = Math.Pow(Math.Max(0, 1 - distance), profile) * peaks;
                    double fork = Math.Pow(Math.Max(0, 1 - Math.Abs((p.X + p.Y * .4 + center * .5) / (Width * .7))), profile) * Branching;
                    double hills = Foothills * Math.Pow(Math.Max(0, 1 - distance / 1.8), 1.6);
                    return Height * Math.Max(hills, Math.Max(ridge, fork)) * (1 - Smooth(.65, 1, Math.Abs(along)));
                case "Mountain": return Height * Math.Pow(Math.Max(0, 1 - radial), Sharpness);
                case "Ridge": return Height * Math.Pow(Math.Max(0, 1 - Math.Abs(axial)), Sharpness) * (1 - Smooth(.7, 1, Math.Abs(p.Y) / Length));
                case "Valley":
                    double cross = Math.Abs((p.X - winding) / Width);
                    double cut = ValleyProfile switch
                    {
                        "U-shaped" => 1 - Smooth(.35, 1, cross),
                        "V-shaped" => Math.Max(0, 1 - cross),
                        _ => Math.Exp(-cross * cross)
                    };
                    return -Height * cut * (1 - Smooth(.7, 1, Math.Abs(p.Y) / Length));
                case "Canyon": return -Height * (1 - Smooth(.55, 1, Math.Abs((p.X - winding) / Width))) * (1 - Smooth(.7, 1, Math.Abs(p.Y) / Length));
                case "Cliff": return Height * Smooth(-.05, .05, axial) * (1 - Smooth(.7, 1, radial));
                case "Plateau": case "Mesa": return Height * (1 - Smooth(.65, 1, radial));
                case "Basin": return -Height * Math.Pow(Math.Max(0, 1 - radial * radial), 2);
                case "Crater": return Height * (Math.Exp(-Math.Pow((radial - .7) * 8, 2)) * .6 - Math.Exp(-Math.Pow(radial * 2, 2)));
                case "Dunes":
                    double wave = p.X / DuneSpacing * Math.Tau + DuneIrregularity * Math.Sin(p.Y / DuneSpacing * .8 + Phase);
                    double extent = BoundedDunes ? 1 - Smooth(.7, 1, Math.Abs(axial)) : 1;
                    return Height * Math.Pow((Math.Sin(wave) + 1) * .5, Sharpness) * extent * (1 - Smooth(.7, 1, Math.Abs(p.Y) / Length));
                default: return Height * Math.Exp(-radial * radial * 3);
            }
        }
    }
    public Resource preset(int index)
    {
        var result=new KiwiTerrainGenerator();result.Set("profile",Math.Clamp(index,0,9));
        if(index is 2 or 3 or 4)result.Set("warp_strength",2.0);if(index==2){result.Set("noise_type",2);result.Set("sharpness",2.5);}if(index==5){result.Set("direction",30.0);result.Set("fine_weight",.02);}return result;
    }
}
