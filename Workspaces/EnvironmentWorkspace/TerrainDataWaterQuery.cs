using Godot;
using System;
using System.Runtime.CompilerServices;
using Settings=Godot.Collections.Dictionary;

public partial class TerrainDataOperations
{
    private sealed class WaterSamples
    {
        internal (long Key,long Revision,long Base,int N,ulong Hydro,long Geometry) Version;
        internal bool Valid;
        internal float[] Depth=Array.Empty<float>(),Levels=Array.Empty<float>();
        internal Vector2[] Flow=Array.Empty<Vector2>();
        internal byte[] Kinds=Array.Empty<byte>();
        internal TerrainCaveWater.Sampler? Cave;
    }
    private static readonly ConditionalWeakTable<Resource,WaterSamples> WaterCache=new();
    public Settings water_at(Resource source,Vector3 point)
    {
        if(!point.IsFinite())return new Settings();
        var hydrology=source.Get("hydrology").As<Resource>();if(hydrology==null||!hydrology.Get("enabled").AsBool())return new Settings();
        int n=source.Get("resolution").AsInt32();var horizontal=new Vector2(point.X,point.Z);
        if(!TerrainSurfaceSampling.Cell(horizontal,source.Get("dimensions").AsVector2(),n,out var cell,out var f))return new Settings();
        // Authored edits change revision. Revalidate once, not once per body
        // or water sample; cave occupancy buffers are also reused by queries.
        var version=(source.Get("water_key").AsInt64(),source.Get("revision").AsInt64(),source.Get("_base_key").AsInt64(),n,hydrology.GetInstanceId(),_hydrology.geometry_signature(hydrology));
        var samples=WaterCache.GetValue(source,_=>new WaterSamples());
        if(samples.Version!=version)
        {
            samples.Valid=source.Call("water_valid").AsBool();
            samples.Version=version;
            samples.Depth=Array.Empty<float>();samples.Levels=Array.Empty<float>();samples.Flow=Array.Empty<Vector2>();samples.Kinds=Array.Empty<byte>();samples.Cave=null;
            if(samples.Valid)
            {
                var water=source.Get("water_data").AsGodotDictionary();
                samples.Depth=Get(water,"depth",Array.Empty<float>()).AsFloat32Array();
                samples.Levels=Get(water,"levels",Array.Empty<float>()).AsFloat32Array();
                samples.Flow=Get(water,"flow",Array.Empty<Vector2>()).AsVector2Array();
                samples.Kinds=Get(water,"body_kind",Array.Empty<byte>()).AsByteArray();
                samples.Cave=new TerrainCaveWater.Sampler(source);
            }
        }
        if(!samples.Valid)return new Settings();
        if(!TerrainSurfaceSampling.Water(cell,f,n,samples.Depth,samples.Levels,samples.Kinds,samples.Flow,out double level,out var flow))
            return samples.Cave?.Query(point)??new Settings();
        double ground=ReadSamples(source).Sample(cell,f);
        if(point.Y<ground||ground>=level)return samples.Cave?.Query(point)??new Settings();
        return new Settings {["surface"]=new Vector3(point.X,(float)level,point.Z),["depth"]=level-ground,["flow"]=new Vector3(flow.X,0,flow.Y),["inside"]=point.Y<=level&&point.Y>=ground,["bottom"]=ground};
    }
}
