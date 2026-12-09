using Godot;
using System;
using System.Runtime.CompilerServices;

// Combines authored paint with the erosion history without changing the painted mask.
internal static class TerrainErosionPaint
{
    private sealed class Cache { public Cache() {} internal long Key; internal float[] Values=Array.Empty<float>(); }
    private static readonly ConditionalWeakTable<KiwiEnvironmentTerrain,Cache> Cached=new();
    internal static float[] Mask(Resource terrain)
    {
        if(terrain is not KiwiEnvironmentTerrain native)return terrain.Get("material_mask").AsFloat32Array();
        var manual=native.material_mask;
        if(native.erosion_paint_field is < 1 or > 3 || native.erosion_paint_strength<=0) return manual;
        int n=native.resolution, count=n*n;
        if(manual.Length!=count || !native.erosion_paint_range.IsFinite() || !float.IsFinite(native.erosion_paint_strength))return manual;
        using var parts=new Godot.Collections.Array {native._base_key,native.Get("material_mask"),native.erosion_paint_field,native.erosion_paint_range,native.erosion_paint_strength,native.erosion_paint_blend,native.erosion_paint_invert};
        long key=unchecked((uint)GD.Hash(parts));
        var cache=Cached.GetOrCreateValue(native);
        lock(cache)
        {
        if(cache.Key==key && cache.Values.Length==count)return cache.Values;
        string name=native.erosion_paint_field==1?"erosion":native.erosion_paint_field==2?"deposition":"accumulation";
        var sums=new float[count];var derived=native.derived_fields;
        foreach(var entry in native.erosion)
        {
            var operation=entry.As<Resource>();
            if(operation==null||!operation.Get("enabled").AsBool()||!derived.TryGetValue(operation.Get("operation_id"),out var result)||result.VariantType!=Variant.Type.Dictionary)continue;
            var fields=result.AsGodotDictionary();
            if(!fields.TryGetValue(name,out var field)||field.VariantType!=Variant.Type.PackedFloat32Array)continue;
            var values=field.AsFloat32Array();if(values.Length!=count)continue;
            for(int i=0;i<count;i++)if(float.IsFinite(values[i]))sums[i]+=Math.Max(0,values[i]);
        }
        float low=native.erosion_paint_range.X,high=Math.Max(low+.000001f,native.erosion_paint_range.Y),strength=Math.Clamp(native.erosion_paint_strength,0,1);
        for(int i=0;i<count;i++)
        {
            float t=Math.Clamp((sums[i]-low)/(high-low),0,1);t=t*t*(3-2*t);if(native.erosion_paint_invert)t=1-t;
            float original=float.IsFinite(manual[i])?Math.Clamp(manual[i],0,1):0;
            sums[i]=native.erosion_paint_blend switch
            {
                1 => Math.Clamp(original+t*strength,0,1),
                2 => original*(1-t*strength),
                3 => original*Mathf.Lerp(1,t,strength),
                4 => Mathf.Lerp(original,t,strength),
                _ => Math.Max(original,t*strength)
            };
        }
        cache.Key=key;cache.Values=sums;return sums;
        }
    }
}
