using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

// Ordered, sparse brush dabs rather than a terrain-resolution texture per species.
// A fixed membership budget limits acceleration memory even for huge brushes.
internal sealed class ScatterDensityField
{
    internal const int MaxStrokes = 4096;
    private const int MaxMemberships = 32768;
    private const double CellSize = 32;
    internal static readonly string[] Modes = {"Add density","Remove density","Set density","Smooth density","Exclude density","Restore density"};
    internal static int Mode(string name) => Array.IndexOf(Modes,name);
    internal static bool IsMode(string name) => Mode(name)>=0;
    internal readonly record struct Stroke(Vector2 Point,float Radius,float Strength,float Falloff,int Mode,int Palette,float Target,bool Square)
    {
        internal bool Valid(int paletteCount) => Point.IsFinite() && float.IsFinite(Radius) && Radius>=.05f && Radius<=1000 &&
            float.IsFinite(Strength) && Strength>=0 && Strength<=1 && float.IsFinite(Falloff) && Falloff>=.01f && Falloff<=8 &&
            Mode>=0 && Mode<6 && Palette>=-1 && Palette<paletteCount && float.IsFinite(Target) && Target>=0 && Target<=1;
        internal static Stroke Read(Settings data) => new(data.GetValueOrDefault("point",Vector2.Zero).AsVector2(),
            data.GetValueOrDefault("radius",0f).AsSingle(),data.GetValueOrDefault("strength",1f).AsSingle(),
            data.GetValueOrDefault("falloff",1f).AsSingle(),data.GetValueOrDefault("mode",-1).AsInt32(),
            data.GetValueOrDefault("palette",-1).AsInt32(),data.GetValueOrDefault("target",.5f).AsSingle(),data.GetValueOrDefault("square",false).AsBool());
        internal Settings Write() => new() {["point"]=Point,["radius"]=Radius,["strength"]=Strength,["falloff"]=Falloff,["mode"]=Mode,["palette"]=Palette,["target"]=Target,["square"]=Square};
        internal float Apply(float previous,Vector2 point,int palette)
        {
            if(Palette>=0&&Palette!=palette)return previous;
            var delta=(point-Point).Abs();
            float distance=Square?Math.Max(delta.X,delta.Y):delta.Length();
            if(distance>Radius)return previous;
            float influence=Strength*(Mode is 4 or 5?1:MathF.Pow(Math.Clamp(1-distance/Radius,0,1),Falloff));
            return Math.Clamp(Mode switch
            {
                0=>previous+influence,1=>previous-influence,2 or 3=>Mathf.Lerp(previous,Target,influence),
                4=>Mathf.Lerp(previous,0,influence),5=>Mathf.Lerp(previous,1,influence),_=>previous
            },0,1);
        }
    }
    private readonly float _base;
    private readonly List<Stroke> _strokes=new();
    private readonly Dictionary<(long,long),List<int>> _cells=new();
    private readonly List<int> _wide=new();
    private int _memberships;
    internal bool Active=>_base!=1||_strokes.Count>0;

    internal ScatterDensityField(KiwiEnvironmentScatter scatter)
    {
        _base=Math.Clamp(scatter.density_base_weight,0,1);
        foreach(var value in scatter.density_strokes)
        {
            if(_strokes.Count>=MaxStrokes)break;
            if(value.VariantType!=Variant.Type.Dictionary)continue;
            using var row=value.AsGodotDictionary();
            var stroke=Stroke.Read(row);
            if(stroke.Valid(scatter.palette.Count))Add(stroke);
        }
    }
    private static bool Cell(double value,out long cell)
    {
        double scaled=Math.Floor(value/CellSize);
        if(!double.IsFinite(scaled)||scaled<=long.MinValue+4096d||scaled>=long.MaxValue-4096d){cell=0;return false;}
        cell=(long)scaled;return true;
    }
    private void Add(Stroke stroke)
    {
        int index=_strokes.Count;_strokes.Add(stroke);
        if(!Cell((double)stroke.Point.X-stroke.Radius,out long x0)||!Cell((double)stroke.Point.X+stroke.Radius,out long x1)||
            !Cell((double)stroke.Point.Y-stroke.Radius,out long y0)||!Cell((double)stroke.Point.Y+stroke.Radius,out long y1)||
            (double)x1-x0>7||(double)y1-y0>7||_memberships+(x1-x0+1)*(y1-y0+1)>MaxMemberships)
        {_wide.Add(index);return;}
        for(long y=y0;y<=y1;y++)for(long x=x0;x<=x1;x++)
        {
            if(!_cells.TryGetValue((x,y),out var list))_cells[(x,y)]=list=new();
            list.Add(index);_memberships++;
        }
    }
    internal float Evaluate(Vector2 point,int palette)
    {
        float weight=_base;
        List<int>? local=null;
        if(Cell(point.X,out long x)&&Cell(point.Y,out long y))_cells.TryGetValue((x,y),out local);
        int a=0,b=0,n=local?.Count??0;
        while(a<n||b<_wide.Count)
        {
            int next=b>=_wide.Count||(a<n&&local![a]<_wide[b])?local![a++]:_wide[b++];
            weight=_strokes[next].Apply(weight,point,palette);
        }
        return weight;
    }
    internal static bool Append(KiwiEnvironmentScatter scatter,Stroke stroke)
    {
        if(scatter.density_strokes.Count>=MaxStrokes||!stroke.Valid(scatter.palette.Count))return false;
        if(stroke.Mode==3)
        {
            var field=new ScatterDensityField(scatter);
            float average=0;
            // Capture the previous neighborhood average, not a mutable reference
            // to later strokes. Undo, reopening and workers get identical results.
            for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)
                average+=field.Evaluate(stroke.Point+new Vector2(x,y)*stroke.Radius*.6f,stroke.Palette);
            stroke=stroke with {Target=average/9};
        }
        using var data=stroke.Write();scatter.density_strokes.Add(data);return true;
    }
    internal static void RemovePalette(KiwiEnvironmentScatter scatter,int slot)
    {
        var next=new GArray();
        foreach(var value in scatter.density_strokes)
        {
            if(value.VariantType!=Variant.Type.Dictionary)continue;
            using var row=value.AsGodotDictionary();
            var stroke=Stroke.Read(row);
            if(stroke.Palette==slot)continue;
            if(stroke.Palette>slot)stroke=stroke with {Palette=stroke.Palette-1};
            using var data=stroke.Write();next.Add(data);
        }
        scatter.density_strokes=next;
    }
}
