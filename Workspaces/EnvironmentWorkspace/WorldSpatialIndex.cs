using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class WorldSpatialIndex : RefCounted
{
    private double _cellSize=64;
    public double cell_size
    {
        get => _cellSize;
        set
        {
            double next=double.IsFinite(value)&&value>0?value:64;
            if(_cellSize==next)return;
            _cellSize=next;
            bins.Clear();large.Clear();
            for(int i=0;i<entries.Count;i++)IndexBounds(i,entries[i]["bounds"].AsRect2());
        }
    }
    public Godot.Collections.Array<Settings> entries {get;set;}=new();
    public Settings bins {get;set;}=new();
    public Godot.Collections.Array<int> large {get;set;}=new();
    private Vector2I Cell(Vector2 point)
    {
        int Axis(float value)=>(int)Math.Clamp(Math.Floor(value/_cellSize),int.MinValue,int.MaxValue);
        return new Vector2I(Axis(point.X),Axis(point.Y));
    }
    public void add(Rect2 bounds,Variant value)
    {
        bounds=bounds.Abs();if(!bounds.Position.IsFinite()||!bounds.Size.IsFinite()||!bounds.End.IsFinite())return;
        int index=entries.Count;entries.Add(new Settings {["bounds"]=bounds,["value"]=value});
        IndexBounds(index,bounds);
    }
    private void IndexBounds(int index,Rect2 bounds)
    {
        var low=Cell(bounds.Position);var high=Cell(bounds.End);
        if(((double)high.X-low.X+1)*((double)high.Y-low.Y+1)>256){large.Add(index);return;}
        for(long z=low.Y;z<=high.Y;z++)for(long x=low.X;x<=high.X;x++){var cell=new Vector2I((int)x,(int)z);if(!bins.ContainsKey(cell))bins[cell]=new GArray();bins[cell].AsGodotArray().Add(index);}
    }
    public GArray query(Rect2 bounds)
    {
        bounds=bounds.Abs();var found=new HashSet<int>();var result=new GArray();
        if(!bounds.Position.IsFinite()||!bounds.Size.IsFinite()||!bounds.End.IsFinite())return result;
        var low=Cell(bounds.Position);var high=Cell(bounds.End);
        void Consider(int index)
        {
            if(!found.Add(index))return;
            var entry=entries[index];
            if(entry["bounds"].AsRect2().Intersects(bounds,true))result.Add(entry["value"]);
        }
        foreach(int index in large)Consider(index);
        if(((double)high.X-low.X+1)*((double)high.Y-low.Y+1)>Math.Max(256,bins.Count*2))
        {
            for(int index=0;index<entries.Count;index++)Consider(index);
        }
        else
        {
            for(long z=low.Y;z<=high.Y;z++)for(long x=low.X;x<=high.X;x++)
                if(bins.TryGetValue(new Vector2I((int)x,(int)z),out var values))
                    foreach(var value in values.AsGodotArray())Consider(value.AsInt32());
        }
        return result;
    }
    public Rect2 polygon_bounds(Vector2[] polygon)
    {if(polygon.Length==0)return new Rect2();var bounds=new Rect2(polygon[0],Vector2.Zero);foreach(var point in polygon)bounds=bounds.Expand(point);return bounds;}
}
