using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TerrainCaveBiomes : RefCounted
{
    private readonly TerrainBiomeOperations _biomes=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static double Void(Vector3 point,IReadOnlyList<TerrainCaveField> sources){double distance=double.PositiveInfinity;foreach(var source in sources)distance=Math.Min(distance,source.Distance(point));return distance;}
    private static bool Cancelled(Settings state)=>Get(state,"enabled",false).AsBool()&&WorldGenerationCallbacks.Cancelled(state);
    public Settings generate(Resource terrain,Settings cancellation)
    {
        var biomes=terrain.Get("biomes").As<Resource>();if(biomes==null)return new Settings();var errors=_biomes.validate(biomes);if(errors.Length>0)return new Settings {["error"]=string.Join("\n",errors)};var noises=_biomes.noise_fields(biomes,terrain.Get("seed").AsInt64(),"cave");if(noises.Count==0)return new Settings();
        var sources=new List<TerrainCaveField>();var bounds=new Aabb();bool first=true;
        foreach(var value in terrain.Get("caves").AsGodotArray()){var cave=value.As<Resource>();if(cave==null||!cave.Get("enabled").AsBool())continue;cave.Call("prepare");var source=new TerrainCaveField(cave);sources.Add(source);bounds=first?source.Bounds():bounds.Merge(source.Bounds());first=false;}if(first)return new Settings();
        int n=terrain.Get("resolution").AsInt32();var dimensions=terrain.Get("dimensions").AsVector2();double step=Math.Max(.1,terrain.Get("voxel_height").AsDouble());
        if(n<2||(long)n*n>int.MaxValue||!dimensions.IsFinite()||dimensions.X<=0||dimensions.Y<=0||
            !bounds.Position.IsFinite()||!bounds.Size.IsFinite()||!double.IsFinite(step))
            return new Settings { ["error"]="Cave biomes need valid terrain dimensions, cave bounds and voxel size." };
        var begin=((new Vector2(bounds.Position.X,bounds.Position.Z)/dimensions+Vector2.One*.5f)*(n-1)).Floor();var finish=((new Vector2(bounds.End.X,bounds.End.Z)/dimensions+Vector2.One*.5f)*(n-1)).Ceil();
        if(!begin.IsFinite()||!finish.IsFinite())return new Settings { ["error"]="Cave biome bounds exceed the supported terrain range." };
        if(finish.X<0||finish.Y<0||begin.X>n-1||begin.Y>n-1)return new Settings();
        var start=new Vector2I((int)Math.Clamp(begin.X,0,n-1),(int)Math.Clamp(begin.Y,0,n-1));var end=new Vector2I((int)Math.Clamp(finish.X,0,n-1),(int)Math.Clamp(finish.Y,0,n-1));
        var origin=new Vector3((float)((start.X/(double)(n-1)-.5)*dimensions.X),(float)(Math.Floor(bounds.Position.Y/step)*step),(float)((start.Y/(double)(n-1)-.5)*dimensions.Y));var spacing=new Vector3(dimensions.X/(n-1),(float)step,dimensions.Y/(n-1));
        double vertical=Math.Ceiling((bounds.End.Y-origin.Y)/step)+1;
        if(!origin.IsFinite()||!spacing.IsFinite()||spacing.X<=0||spacing.Y<=0||spacing.Z<=0||!double.IsFinite(vertical)||vertical>int.MaxValue)
            return new Settings { ["error"]="Cave biome volume exceeds the supported range." };
        if(end.X<=start.X||end.Y<=start.Y||vertical<2)return new Settings();
        var size=new Vector3I(end.X-start.X+1,(int)vertical,end.Y-start.Y+1);
        long cells=(long)size.X*size.Y*size.Z;
        if(cells>int.MaxValue||cells>terrain.Get("voxel_cell_budget").AsInt64())return new Settings {["error"]="Cave biome field budget exceeded. Reduce cave extent or increase voxel size/budget."};
        // Bound managed biome-weight storage independently of geometric voxel count.
        if(cells*(4L*noises.Count+1)>64L*1024*1024)return new Settings {["error"]="Cave biome fields exceed the 64 MiB weight/presence budget. Reduce active rules or increase voxel size."};
        int count=(int)cells;
        var fields=new Dictionary<string,float[]>();foreach(var id in noises.Keys)fields[id.AsString()]=new float[count];var presence=new byte[count];bool directional=false;
        foreach(var entry in biomes.Get("definitions").AsGodotArray()){var definition=entry.AsGodotDictionary();if(noises.ContainsKey(definition["id"].AsString())&&Get(definition,"surface_type","any").AsString()!="any")directional=true;}
        using var ground=new TerrainVolumeMesher();ground.configure(terrain,new GArray(),new GArray());var biomeData=terrain.Get("biome_data").AsGodotDictionary();var humidity=Get(biomeData,"humidity",Array.Empty<float>()).AsFloat32Array();var temperature=Get(biomeData,"temperature",Array.Empty<float>()).AsFloat32Array();double baseHumidity=biomes.Get("base_humidity").AsDouble(),seaTemperature=biomes.Get("sea_temperature").AsDouble();var waterData=terrain.Get("water_data").AsGodotDictionary();var sampler=new TerrainBiomeSampler(biomes,noises);bool waterVolume=waterData.TryGetValue("cave_volume",out var caveWater)&&caveWater.VariantType==Variant.Type.Dictionary&&caveWater.AsGodotDictionary().Count>0;var water=new TerrainCaveWater.Sampler(terrain,sources);Variant geology=terrain.Get("geology");
        using var context=new Settings { ["domain"]="cave", ["geology"]=geology };
        var sampleWeights=new Dictionary<string,double>(StringComparer.Ordinal);
        for(int z=0;z<size.Z;z++)for(int x=0;x<size.X;x++)
        {
            if((x&31)==0&&Cancelled(cancellation))return new Settings { ["cancelled"]=true };
            int sourceIndex=start.X+x+(start.Y+z)*n;double elevation=ground.grid_height(start.X+x,start.Y+z),moist=humidity.Length>sourceIndex?humidity[sourceIndex]:baseHumidity,heat=temperature.Length>sourceIndex?temperature[sourceIndex]:seaTemperature;
            for(int y=0;y<size.Y;y++)
            {
                int index=x+y*size.X+z*size.X*size.Y;if(index%128==0&&Cancelled(cancellation))return new Settings {["cancelled"]=true};var point=origin+new Vector3(x,y,z)*spacing;
                if(point.Y>elevation+step*.1||Void(point,sources)>Math.Max(Math.Max(spacing.X,spacing.Z),spacing.Y)*.75)continue;
                presence[index]=1;double depth=Math.Max(0,elevation-point.Y);using var directWater=waterVolume?water.Query(point):null;var normal=Vector3.Up;
                if(directional||waterVolume){float h=(float)Math.Min(.2,step*.3);var a=new Vector3(h,0,0);var b=new Vector3(0,h,0);var c=new Vector3(0,0,h);normal=-new Vector3((float)(Void(point+a,sources)-Void(point-a,sources)),(float)(Void(point+b,sources)-Void(point-b,sources)),(float)(Void(point+c,sources)-Void(point-c,sources))).Normalized();}
                using var offsetWater=directWater is { Count:0 }?water.Query(point+normal*(float)step*.4f):null;
                var wet=offsetWater??directWater;
                bool hasWater=wet!=null&&wet.Count>0;
                double submersion=hasWater ? wet!["surface"].AsVector3().Y-point.Y : -10000,moisture=Math.Max(moist,hasWater ? .92 : .55),climate=seaTemperature*.75+heat*.25+depth*.025;
                string surfaceType=normal.Y>.5?"floor":normal.Y<-.5?"ceiling":"wall";
                context["cave_depth"]=depth;context["submersion"]=submersion;context["surface_type"]=surfaceType;context["noise_position"]=point;
                var values=sampler.Sample(new Vector2(point.X,point.Z),point.Y,Mathf.RadToDeg(Math.Acos(Math.Clamp(normal.Y,-1,1))),climate,moisture,0.0,0.0,sourceIndex,n,context,sampleWeights);
                foreach(var value in values)fields[value.Key][index]=(float)value.Value;
            }
        }
        var result=new Settings();foreach(var field in fields)result[field.Key]=field.Value;return new Settings {["origin"]=origin,["spacing"]=spacing,["size"]=size,["weights"]=result,["presence"]=presence,["voxels"]=count};
    }
    public Settings query(Resource terrain,Vector3 point)
    {
        var data=terrain.Get("cave_biome_data").AsGodotDictionary();if(data.Count==0||!point.IsFinite()||!data.ContainsKey("size")||!data.ContainsKey("origin")||!data.ContainsKey("spacing")||!data.ContainsKey("weights"))return new Settings();
        if(data["weights"].VariantType!=Variant.Type.Dictionary)return new Settings();
        var size=data["size"].AsVector3I();var origin=data["origin"].AsVector3();var spacing=data["spacing"].AsVector3();
        if(size.X<2||size.Y<2||size.Z<2||(double)size.X*size.Y*size.Z>int.MaxValue||!origin.IsFinite()||!spacing.IsFinite()||spacing.X<=0||spacing.Y<=0||spacing.Z<=0)return new Settings();
        var p=(point-origin)/spacing;if(!p.IsFinite())return new Settings();
        if(p.X<0||p.Y<0||p.Z<0||p.X>size.X-1||p.Y>size.Y-1||p.Z>size.Z-1)return new Settings();var floor=(Vector3I)p.Floor();var cell=new Vector3I(Math.Min(floor.X,size.X-2),Math.Min(floor.Y,size.Y-2),Math.Min(floor.Z,size.Z-2));var f=p-(Vector3)cell;var result=new Settings();double total=0;
        foreach(var field in data["weights"].AsGodotDictionary())
        {
            if(field.Value.VariantType!=Variant.Type.PackedFloat32Array)continue;
            var values=field.Value.AsFloat32Array();if(values.LongLength!=(long)size.X*size.Y*size.Z)continue;
            double value=0;for(int z=0;z<2;z++)for(int y=0;y<2;y++)for(int x=0;x<2;x++)value+=values[cell.X+x+(cell.Y+y)*size.X+(cell.Z+z)*size.X*size.Y]*(double)(x==1?f.X:1-f.X)*(y==1?f.Y:1-f.Y)*(z==1?f.Z:1-f.Z);if(!double.IsFinite(value)||value<0)continue;result[field.Key]=value;total+=value;
        }
        if(total<=.000001)return new Settings();foreach(var key in result.Keys.ToArray())result[key]=result[key].AsDouble()/total;return result;
    }
    public double void_distance(Vector3 point,GArray sources)=>Void(point,sources.Select(value=>new TerrainCaveField(value.As<Resource>())).ToArray());
}
