using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

internal sealed class EnvironmentTerrainSampler : IDisposable
{
    private readonly TerrainVolumeMesher _heights=new();
    internal readonly int N;
    internal readonly Vector2 Dimensions;
    internal readonly float[] Temperature,Humidity,Shore,Depths;
    private readonly float[] _levels;
    private readonly byte[] _kinds;
    private readonly Dictionary<string,float[]> _biomes=new(StringComparer.Ordinal);
    private readonly TerrainCaveBiomeSampler _caveBiomes;
    private readonly TerrainCaveWater.Sampler _caveWater;
    private readonly bool _waterEnabled;
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    internal EnvironmentTerrainSampler(Resource terrain)
    {
        N=terrain.Get("resolution").AsInt32();Dimensions=terrain.Get("dimensions").AsVector2();_heights.configure(terrain,new GArray(),new GArray());var biome=terrain.Get("biome_data").AsGodotDictionary();var water=terrain.Get("water_data").AsGodotDictionary();
        Temperature=Get(biome,"temperature",Array.Empty<float>()).AsFloat32Array();Humidity=Get(biome,"humidity",Array.Empty<float>()).AsFloat32Array();Shore=Get(water,"shore_distance",Array.Empty<float>()).AsFloat32Array();Depths=Get(water,"depth",Array.Empty<float>()).AsFloat32Array();_levels=Get(water,"levels",Array.Empty<float>()).AsFloat32Array();_kinds=Get(water,"body_kind",Array.Empty<byte>()).AsByteArray();
        if(terrain.Get("biomes").As<Resource>()!=null)foreach(var pair in Get(biome,"weights",new Settings()).AsGodotDictionary()){var values=pair.Value.AsFloat32Array();if(values.Length==N*N)_biomes[pair.Key.AsString()]=values;}
        var hydrology=terrain.Get("hydrology").As<Resource>();_waterEnabled=hydrology!=null&&hydrology.Get("enabled").AsBool()&&_levels.Length==N*N&&Depths.Length==N*N;_caveBiomes=new TerrainCaveBiomeSampler(terrain);_caveWater=new TerrainCaveWater.Sampler(terrain);
    }
    internal bool Inside(Vector2 point)
    {
        if(!point.IsFinite() || !Dimensions.IsFinite() || Dimensions.X<=0 || Dimensions.Y<=0)return false;
        var uv=point/Dimensions+Vector2.One*.5f;return uv.X>=0&&uv.Y>=0&&uv.X<=1&&uv.Y<=1;
    }
    internal float GroundPaint(float[] mask, Vector2 point)
        => Math.Clamp(ScalarField(mask, point), 0, 1);
    internal float ScalarField(float[] mask, Vector2 point)
    {
        if (mask.Length != N * N || !Inside(point)) return 0;
        var grid = (point / Dimensions + Vector2.One * .5f) * (N - 1);
        var first = (Vector2I)grid.Floor();
        var blend = grid - (Vector2)first;
        int nextX = Math.Min(N - 1, first.X + 1), nextY = Math.Min(N - 1, first.Y + 1);
        float bottom = Mathf.Lerp(mask[first.Y * N + first.X], mask[first.Y * N + nextX], blend.X);
        float top = Mathf.Lerp(mask[nextY * N + first.X], mask[nextY * N + nextX], blend.X);
        float coverage = Mathf.Lerp(bottom, top, blend.Y);
        return float.IsFinite(coverage) ? coverage : 0;
    }
    internal float DirectLight(Vector2 point, double height, Vector3 normal, Vector3 sun)
    {
        float light = Math.Clamp(normal.Dot(sun), 0, 1);
        if (light <= 0 || sun.Y <= 0) return 0;
        var horizontal = new Vector2(sun.X, sun.Z);
        float horizontalSpeed = horizontal.Length();
        if (horizontalSpeed < .001f) return light;
        var toward = horizontal / horizontalSpeed;
        float slope = sun.Y / horizontalSpeed;
        float cell = Math.Min(Dimensions.X, Dimensions.Y) / Math.Max(1, N - 1);
        float distance = cell;
        float step = cell;
        for (int sample = 0; sample < 48; sample++)
        {
            var position = point + toward * distance;
            if (!Inside(position)) break;
            if (Height(position) > height + slope * distance + .01) return 0;
            step = Math.Min(cell * 12, step * 1.15f);
            distance += step;
        }
        return light;
    }
    internal double Height(Vector2 point)=>_heights.height(point);
    internal int Index(Vector2 point)=>Math.Clamp((int)Math.Round((point.X/(double)Dimensions.X+.5)*(N-1),MidpointRounding.AwayFromZero),0,N-1)+Math.Clamp((int)Math.Round((point.Y/(double)Dimensions.Y+.5)*(N-1),MidpointRounding.AwayFromZero),0,N-1)*N;
    internal Vector3 Normal(Vector2 point)
    {
        if(!TerrainSurfaceSampling.Cell(point,Dimensions,N,out var cell,out var f))return Vector3.Up;
        Vector3 At(int x,int z)=>TerrainSurfaceSampling.Normal(_heights.grid_height(x-1,z),_heights.grid_height(x+1,z),_heights.grid_height(x,z-1),_heights.grid_height(x,z+1),x,z,N,Dimensions);
        int x=cell.X,z=cell.Y;return TerrainSurfaceSampling.BlendNormal(At(x,z),At(x+1,z),At(x,z+1),At(x+1,z+1),f);
    }
    // Local normal variation separates smooth steep slopes from rough terrain.
    // Evaluated only for an authored species restriction.
    internal float Roughness(Vector2 point)
    {
        if(!Inside(point)||N<2)return float.NaN;
        var center=Normal(point);
        var cell=Dimensions/Math.Max(1,N-1);
        float roughness=0;
        for(int axis=0;axis<2;axis++)
            for(int direction=-1;direction<=1;direction+=2)
            {
                var sample=point+(axis==0?new Vector2(cell.X*direction,0):new Vector2(0,cell.Y*direction));
                if(!Inside(sample))continue;
                float angle=Mathf.RadToDeg(MathF.Acos(Math.Clamp(center.Dot(Normal(sample)),-1,1)));
                roughness=Math.Max(roughness,angle);
            }
        return roughness;
    }
    internal Dictionary<string,double> Biome(Vector2 point)
    {
        var result=new Dictionary<string,double>(StringComparer.Ordinal);if(!Inside(point))return result;var p=(point/Dimensions+Vector2.One*.5f)*(N-1);var cell=(Vector2I)p.Floor();var f=p-(Vector2)cell;
        foreach(var field in _biomes){double value=0;for(int z=0;z<2;z++)for(int x=0;x<2;x++)value+=field.Value[Math.Min(cell.X+x,N-1)+Math.Min(cell.Y+z,N-1)*N]*(double)(x==1?f.X:1-f.X)*(z==1?f.Y:1-f.Y);result[field.Key]=value;}return result;
    }
    internal Dictionary<string,double> CaveBiome(Vector3 point)=>_caveBiomes.Sample(point);
    internal double WaterDepth(Vector3 point)
    {
        var horizontal=new Vector2(point.X,point.Z);
        if(!_waterEnabled||!TerrainSurfaceSampling.Cell(horizontal,Dimensions,N,out var cell,out var f))return 0;
        double ground=Height(horizontal);
        if(!TerrainSurfaceSampling.Water(cell,f,N,Depths,_levels,_kinds,null,out double level,out _)||point.Y<ground||ground>=level)
        {using var cave=_caveWater.Query(point);return Get(cave,"depth",0.0).AsDouble();}
        return level-ground;
    }
    public void Dispose()=>_heights.Dispose();
}
