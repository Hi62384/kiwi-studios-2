using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// Authored material masks are separate from climate, geometry and legacy
// two-channel erosion paint. Only painted layers allocate a sample grid.
internal static class TerrainMaterialLayers
{
    internal const int MaxLayers=4;
    internal static Variant Get(Settings row,string key,Variant fallback=default)=>row.TryGetValue(key,out var value)?value:fallback;
    internal static Settings? Find(KiwiEnvironmentTerrain terrain,string id)
    {
        foreach(var value in terrain.paint_layers)
            if(value.VariantType==Variant.Type.Dictionary&&Get(value.AsGodotDictionary(),"id","").AsString()==id)return value.AsGodotDictionary();
        return null;
    }
    internal static float[] Mask(Settings layer)=>Get(layer,"mask",Array.Empty<float>()).AsFloat32Array();
    internal static string Add(KiwiEnvironmentTerrain terrain,Variant source,string name)
    {
        if(terrain.paint_layers.Count>=MaxLayers)return "";
        string id=Guid.NewGuid().ToString("N");
        terrain.paint_layers.Add(new Settings {["id"]=id,["name"]=name,["source"]=source,["mask"]=Array.Empty<float>()});
        terrain.revision++;
        terrain.EmitChanged();
        return id;
    }
    internal static void Apply(KiwiEnvironmentTerrain terrain,string id,Settings samples)
    {
        if(samples.Count==0)return;
        terrain.prepare();
        using var layer=Find(terrain,id);if(layer==null)return;
        int count=terrain.resolution*terrain.resolution;
        var mask=Mask(layer);if(mask.Length!=count)mask=new float[count];
        bool changed=false;
        foreach(var pair in samples)
        {
            int index=pair.Key.AsInt32();double weight=pair.Value.AsDouble();
            if(index<0||index>=count||!double.IsFinite(weight))continue;
            float next=(float)Math.Clamp(weight,0,1);
            if(mask[index]==next)continue;
            mask[index]=next;changed=true;
        }
        if(!changed)return;
        layer["mask"]=mask;
        // No chunk geometry, collision or climate data needs invalidation.
        terrain.revision++;
        terrain.EmitChanged();
    }
    internal static GArray Resize(GArray layers,int n,Func<float[],int,float[]> resize)
    {
        GArray? result=null;
        for(int i=0;i<Math.Min(MaxLayers,layers.Count);i++)
        {
            if(layers[i].VariantType!=Variant.Type.Dictionary)continue;
            using var layer=layers[i].AsGodotDictionary();
            var old=Mask(layer);if(old.Length==0||old.Length==n*n)continue;
            result??=layers.Duplicate();
            var copy=layer.Duplicate();copy["mask"]=resize(old,n);result[i]=copy;
        }
        return result??layers;
    }
    // Painted-ground scatter and puddle filters use the total visible
    // manual/legacy coverage, not just the historical single paint channel.
    internal static float[] Coverage(Resource source)
    {
        var legacy=TerrainErosionPaint.Mask(source);
        if(source is not KiwiEnvironmentTerrain terrain||terrain.paint_layers.Count==0)return legacy;
        int count=terrain.resolution*terrain.resolution;
        float[]? result=null;
        foreach(var entry in terrain.paint_layers)
        {
            if(entry.VariantType!=Variant.Type.Dictionary)continue;
            using var layer=entry.AsGodotDictionary();
            var mask=Mask(layer);if(mask.Length!=count)continue;
            result??=new float[count];
            for(int i=0;i<count;i++)if(float.IsFinite(mask[i]))result[i]=Math.Min(1,result[i]+Math.Clamp(mask[i],0,1));
        }
        if(result==null)return legacy;
        if(legacy.Length==count)for(int i=0;i<count;i++)result[i]+=(1-result[i])*(float.IsFinite(legacy[i])?Math.Clamp(legacy[i],0,1):0);
        return result;
    }
    internal static IEnumerable<string> Validate(GArray layers)
    {
        if(layers.Count>MaxLayers)yield return "At most four additional manual terrain material layers are supported.";
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var value in layers)
        {
            if(value.VariantType!=Variant.Type.Dictionary){yield return "Invalid terrain material layer.";continue;}
            using var layer=value.AsGodotDictionary();string id=Get(layer,"id","").AsString();
            if(id.Length==0||!ids.Add(id))yield return "Terrain material layers need unique stable IDs.";
            if(Get(layer,"source").VariantType==Variant.Type.Nil)yield return "Terrain material layers need a material source.";
            var mask=Mask(layer);int side=(int)Math.Sqrt(mask.Length);
            if(mask.Length>1025*1025||side*side!=mask.Length){yield return "Invalid terrain material mask dimensions.";continue;}
            foreach(float weight in mask)if(!float.IsFinite(weight)||weight<0||weight>1){yield return "Invalid terrain material weight.";break;}
        }
    }
}
