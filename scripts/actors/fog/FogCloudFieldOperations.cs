using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogCloudFieldOperations:RefCounted
{
    private readonly ActorPropertyOperations _properties=new();private readonly ActorDefinitionOperations _definitions=new();
    private static double N(Settings v,string key,double fallback=0)
    { double value=v.GetValueOrDefault(key,fallback).AsDouble();return double.IsFinite(value)?value:fallback; }
    private static double Smooth(double a,double b,double value){double t=Math.Clamp((value-a)/(b-a),0,1);return t*t*(3-2*t);}
    public void extend_definition(Resource d)
    {
        var modeOptions = _definitions.find_property(d, new StringName("mode"))!.Get("options").AsGodotDictionary();
        var modeChoices = modeOptions["choices"].AsGodotArray().Duplicate();
        modeChoices.Add("Cloud / atmospheric structure");
        modeOptions["choices"] = modeChoices;
        var rows=FogCloudField.FIELD_ROWS;foreach(var item in rows){var row=item.AsGodotArray();var p=_properties.create(new StringName(row[0].AsString()),row[1].AsString(),row[2],true);var options=p.Get("options").AsGodotDictionary();options.Merge(row[3].AsGodotDictionary());options["group"]="Cloud shape";options["visible_when"]=new Settings{["property"]="mode",["values"]=new GArray{8}};d.Get("properties").AsGodotArray().Add(p);}foreach(string key in new[]{"seed","contrast","threshold"})_definitions.find_property(d,new StringName(key))!.Get("options").AsGodotDictionary()["visible_when"]=new Settings{["property"]="mode",["values"]=key=="seed"?new GArray{4,8}:new GArray{4,5,7,8}};
    }
    public Settings prepare(Settings v)
    {
        var macro=new FastNoiseLite{Seed=(int)N(v,"seed",1),NoiseType=FastNoiseLite.NoiseTypeEnum.SimplexSmooth,Frequency=(float)(2.4/Math.Clamp(N(v,"cloud_size",1),.05,16)),FractalType=FastNoiseLite.FractalTypeEnum.Fbm,FractalOctaves=3};var detail=new FastNoiseLite{Seed=unchecked(macro.Seed+7919),Frequency=macro.Frequency*3.2f,FractalType=FastNoiseLite.FractalTypeEnum.Fbm,FractalOctaves=2};var fine=new FastNoiseLite{Seed=unchecked(macro.Seed+104729),Frequency=macro.Frequency*9};using var rng=new RandomNumberGenerator{Seed=unchecked((ulong)(long)macro.Seed)};var lobes=new Godot.Collections.Array<Vector4>();for(int i=0;i<10;i++)lobes.Add(new Vector4(.5f+rng.RandfRange(-.23f,.23f),rng.RandfRange(.24f,.68f),.5f+rng.RandfRange(-.23f,.23f),rng.RandfRange(.16f,.27f)));return new Settings{["macro"]=macro,["detail"]=detail,["fine"]=fine,["lobes"]=lobes};
    }
    public double sample_density(Settings v, Settings noise, Vector3 p, Vector3 world) =>
        new CloudSampler(v, noise).Sample(p);

    internal sealed class CloudSampler
    {
        private readonly int _kind;
        private readonly Vector3 _stretch;
        private readonly double _baseHeight, _thickness, _softness, _coverage, _macroAmount, _detailAmount, _erosion, _profile;
        private readonly FastNoiseLite _macro, _detail, _fine;
        private readonly Vector4[] _lobes;

        public CloudSampler(Settings values, Settings noise)
        {
            _kind = Math.Clamp((int)N(values, "cloud_type"),0,5);
            _baseHeight = Math.Clamp(N(values, "cloud_base", .1),0,.95);
            _thickness = Math.Clamp(N(values, "cloud_thickness", .8),.01,1);
            _softness = Math.Clamp(N(values, "cloud_softness", .12), .005, .5);
            _coverage = Math.Clamp(N(values, "cloud_coverage", .55), 0, 1);
            var stretch = values.GetValueOrDefault("cloud_stretch", new Vector3(5, 1, 1)).AsVector3();
            _stretch = (stretch.IsFinite() ? stretch : new Vector3(5,1,1)).Abs().Max(Vector3.One * .05f);
            _macroAmount = Math.Clamp(N(values, "cloud_macro", .65),0,2);
            _detailAmount = Math.Clamp(N(values, "cloud_detail", .35),0,2);
            _erosion = Math.Clamp(N(values, "cloud_erosion", .25),0,1);
            _profile = Math.Clamp(N(values, "cloud_profile", 1),.1,8);
            _macro = noise["macro"].As<FastNoiseLite>();
            _detail = noise["detail"].As<FastNoiseLite>();
            _fine = noise["fine"].As<FastNoiseLite>();
            using var lobes = noise["lobes"].AsGodotArray();
            _lobes = new Vector4[lobes.Count];
            for (int i = 0; i < lobes.Count; i++) _lobes[i] = lobes[i].AsVector4();
        }

        public double Sample(Vector3 point)
        {
            if (!point.IsFinite()) return 0;
            double height = (point.Y - _baseHeight) / _thickness;
            if (height < 0 || height > 1 || _coverage <= 0) return 0;
            var q = _kind == 2 ? point / _stretch : point;
            if (!q.IsFinite()) return 0;
            double vertical = Smooth(0, _softness, height) * (1 - Smooth(1 - _softness, 1, height));
            double shape = _kind switch
            {
                0 => Cumulus(point, height, q),
                1 => Macro(q) - (1 - _coverage) * .8 - Math.Abs(height - .5) * .25 + (Detail(q) - .5) * _detailAmount * .3,
                2 => _coverage * .35 - Math.Abs(_macro.GetNoise3Dv(q * new Vector3(1, 3, 5)))
                    - Math.Abs(height - .5) * .3 + (Detail(q) - .5) * .08,
                3 => Macro(q) + Detail(q) * .3 - (1 - _coverage) * 1.1
                    - new Vector2(point.X - .5f, point.Z - .5f).Length() * 2 * .15 + (1 - height) * .15,
                4 => Macro(q) + _coverage - .7,
                5 => 1,
                _ => 0
            };
            if (_kind == 5) vertical *= Math.Exp(-height * _profile);
            double edge = 1 - Smooth(_softness, _softness * 4, Math.Abs(shape));
            if (edge > 0 && _erosion != 0)
                shape -= (_fine.GetNoise3Dv(q) * .5 + .5) * _erosion * edge * .35;
            double density=Smooth(-_softness, _softness, shape) * Math.Pow(Math.Max(0, vertical), _profile);
            return double.IsFinite(density) ? Math.Clamp(density, 0, 1) : 0;
        }

        private double Macro(Vector3 point) => _macro.GetNoise3Dv(point) * .5 + .5;
        private double Detail(Vector3 point) => _detail.GetNoise3Dv(point) * .5 + .5;

        private double Cumulus(Vector3 point, double height, Vector3 q)
        {
            var p = new Vector3(point.X, (float)height, point.Z);
            double scale = .55 + _coverage * .7;
            double shape = (1 - ((p - new Vector3(.5f, .26f, .5f)) / new Vector3(.38f, .27f, .38f) / (float)scale).Length()) * .25;
            foreach (var lobe in _lobes)
            {
                double distance = lobe.W * scale - (p - new Vector3(lobe.X, lobe.Y, lobe.Z)).Length();
                double blend = Math.Clamp(.5 + .5 * (distance - shape) / .07, 0, 1);
                shape = shape + (distance - shape) * blend + .07 * blend * (1 - blend);
            }
            return shape + ((Macro(q) - .5) * _macroAmount * .18 + (Detail(q) - .5) * _detailAmount * .12);
        }
    }
}
