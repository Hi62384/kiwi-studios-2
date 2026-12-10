using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// An authored stroke occupies O(number of dabs) memory, irrespective of the
// terrain voxel resolution. Radius-sized buckets avoid scanning distant dabs.
internal sealed class TerrainCavePaintStroke
{
    internal const int MaxStrokes=64, MaxDabs=4096, MaxStrokeDabs=512;
    internal const double MinRadius=.05, MaxRadius=1000;
    private readonly Dictionary<Vector3I,List<Vector3>> _buckets=new();
    private readonly Aabb _bounds;
    private readonly double _radius,_strength,_falloff;
    private readonly bool _erase;
    private readonly Vector3 _origin;
    private Vector3I Bucket(Vector3 p)=>(Vector3I)(((p-_origin)/(float)_radius).Floor());
    private static Variant Get(Settings d,string key,Variant fallback=default)=>d.TryGetValue(key,out var value)?value:fallback;
    private TerrainCavePaintStroke(Settings data,Vector3[] points)
    {
        _radius=data["radius"].AsDouble();_strength=data["strength"].AsDouble();_falloff=data["falloff"].AsDouble();
        _erase=Get(data,"erase",false).AsBool();_origin=points[0];
        var bounds=new Aabb(_origin,Vector3.Zero);
        foreach(var point in points)
        {
            bounds=bounds.Expand(point);var key=Bucket(point);
            if(!_buckets.TryGetValue(key,out var values))_buckets[key]=values=new List<Vector3>();
            values.Add(point);
        }
        _bounds=bounds.Grow((float)_radius);
    }
    internal static string? Validate(Settings definition)
    {
        if(!definition.TryGetValue("cave_strokes",out var value))return null;
        if(value.VariantType!=Variant.Type.Array)return "Cave paint strokes must be an array.";
        var list=value.AsGodotArray();if(list.Count>MaxStrokes)return "Cave paint has reached its 64-stroke limit per biome.";
        int count=0;
        foreach(var entry in list)
        {
            if(entry.VariantType!=Variant.Type.Dictionary)return "Invalid cave paint stroke.";
            var stroke=entry.AsGodotDictionary();
            if(!stroke.TryGetValue("points",out var data)||data.VariantType!=Variant.Type.PackedVector3Array)return "Cave paint strokes need 3D points.";
            var points=data.AsVector3Array();
            if(points.Length==0||points.Length>MaxStrokeDabs||(count+=points.Length)>MaxDabs)return "Cave paint dab budget exceeded.";
            foreach(var point in points)if(!point.IsFinite()||Math.Abs(point.X)>1000000||Math.Abs(point.Y)>1000000||Math.Abs(point.Z)>1000000)return "Cave paint points must be finite and within supported terrain bounds.";
            double radius=Get(stroke,"radius",0).AsDouble(),strength=Get(stroke,"strength",0).AsDouble(),falloff=Get(stroke,"falloff",0).AsDouble();
            if(!double.IsFinite(radius)||radius<MinRadius||radius>MaxRadius||!double.IsFinite(strength)||strength<=0||strength>1||!double.IsFinite(falloff)||falloff<.01||falloff>8)return "Invalid cave paint radius, strength or falloff.";
        }
        return null;
    }
    internal static TerrainCavePaintStroke[] Read(Settings definition)
    {
        if(!definition.TryGetValue("cave_strokes",out var value)||Validate(definition)!=null)return Array.Empty<TerrainCavePaintStroke>();
        var result=new List<TerrainCavePaintStroke>();
        foreach(var entry in value.AsGodotArray())
        {
            var data=entry.AsGodotDictionary();result.Add(new TerrainCavePaintStroke(data,data["points"].AsVector3Array()));
        }
        return result.ToArray();
    }
    internal double Apply(Vector3 point,double coverage)
    {
        if(!_bounds.HasPoint(point))return coverage;
        var cell=Bucket(point);float nearest=(float)(_radius*_radius);
        for(int z=-1;z<=1;z++)for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++)
        {
            if(!_buckets.TryGetValue(cell+new Vector3I(x,y,z),out var candidates))continue;
            foreach(var candidate in candidates)nearest=Math.Min(nearest,candidate.DistanceSquaredTo(point));
        }
        double influence=_strength*Math.Pow(Math.Max(0,1-Math.Sqrt(nearest)/_radius),_falloff);
        return _erase?coverage*(1-influence):coverage+(1-coverage)*influence;
    }
    // The input tool stores one bounded command per drag, not one undo item per dab.
    internal static bool Append(Settings definition,Settings stroke)
    {
        var list=Get(definition,"cave_strokes",new GArray()).AsGodotArray().Duplicate();
        list.Add(stroke);
        var candidate=new Settings {["cave_strokes"]=list};
        if(Validate(candidate)!=null)return false;
        definition["cave_strokes"]=list;return true;
    }
}
