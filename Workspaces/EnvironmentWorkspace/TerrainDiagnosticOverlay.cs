using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

// Editor-only, bounded diagnostic textures; never written into a terrain resource.
internal static class TerrainDiagnosticOverlay
{
    internal static readonly string[] Modes={"Off","Chunk boundaries","Vertex normals","Height","Slope","Dominant biome","Material weight","Temperature","Humidity","River flow","Flow accumulation","Erosion","Sediment","Water depth","Shore distance","Cave entrances",TerrainViewportDiagnostics.CollisionMode,TerrainViewportDiagnostics.LodMode,TerrainViewportDiagnostics.FullMode};
    internal static readonly string[] Quality={"Fast Preview","Normal Editing","Detailed Preview","Final Quality"};
    internal const int MaxSide=257;
    internal static float LodFactor(int quality)=>new[]{.25f,1f,2f,4f}[Math.Clamp(quality,0,3)];
    internal static long UploadBudget(int quality)=>new long[]{1000,4000,6000,8000}[Math.Clamp(quality,0,3)];
    private static readonly Color Cold=new(.055f,.09f,.24f), Middle=new(.1f,.75f,.67f), Hot=new(1f,.78f,.25f), Missing=new(.16f,.16f,.18f);
    private static float[] Field(Settings data,string name,int count)
    {
        if(!data.TryGetValue(name,out var v)||v.VariantType!=Variant.Type.PackedFloat32Array)return Array.Empty<float>();
        var values=v.AsFloat32Array();return values.Length==count?values:Array.Empty<float>();
    }
    internal static Image? Create(KiwiEnvironmentTerrain terrain,string mode)
    {
        if(mode=="Off"||mode==TerrainViewportDiagnostics.CollisionMode||TerrainViewportDiagnostics.IsLod(mode)||!Modes.Contains(mode))return null;
        terrain.prepare();
        int n=terrain.resolution;if(n<2)return null;
        int count=n*n,side=Math.Min(n,MaxSide),pixels=side*side;
        int Source(int i)=>(int)Math.Round((i%side)*(n-1.0)/(side-1))+(int)Math.Round((i/side)*(n-1.0)/(side-1))*n;
        var bytes=new byte[pixels*3];
        void Pixel(int i,Color c){bytes[i*3]=(byte)Math.Clamp(Math.Round(c.R*255),0,255);bytes[i*3+1]=(byte)Math.Clamp(Math.Round(c.G*255),0,255);bytes[i*3+2]=(byte)Math.Clamp(Math.Round(c.B*255),0,255);}
        if(mode=="Chunk boundaries")
        {
            for(int i=0;i<pixels;i++){int j=Source(i),x=j%n,z=j/n;Pixel(i,x%32==0||z%32==0||x==n-1||z==n-1?Hot:Cold);}
        }
        else if(mode=="Cave entrances")
        {
            // Mark the actual surface/SDF intersections, not arbitrary path endpoints.
            var caves=new System.Collections.Generic.List<(TerrainCaveField Field,Aabb Bounds)>();
            float lip=Math.Max(terrain.dimensions.X,terrain.dimensions.Y)/Math.Max(1,side-1)*1.5f;
            foreach(var value in terrain.caves)
            {
                if(value.As<Resource>() is not KiwiTerrainCave cave||!cave.enabled)continue;
                cave.prepare();var field=new TerrainCaveField(cave);caves.Add((field,field.Bounds().Grow(lip)));
            }
            if(caves.Count==0)return null;
            for(int i=0;i<pixels;i++)
            {
                int j=Source(i);var point=terrain.position(j%n,j/n);double nearest=double.PositiveInfinity;
                foreach(var cave in caves)if(cave.Bounds.HasPoint(point))nearest=Math.Min(nearest,cave.Field.Distance(point));
                float strength=double.IsFinite(nearest)?(float)Math.Clamp(1-nearest/Math.Max(.001,lip),0,1):0;
                Pixel(i,Cold.Lerp(Hot,strength));
            }
        }
        else if(mode=="Vertex normals")
        {
            for(int i=0;i<pixels;i++){int j=Source(i);var v=terrain.normal(j%n,j/n);Pixel(i,new Color(v.X*.5f+.5f,v.Y*.5f+.5f,v.Z*.5f+.5f));}
        }
        else if(mode=="Dominant biome")
        {
            if(!terrain.biome_data.TryGetValue("weights",out var w)||w.VariantType!=Variant.Type.Dictionary)return null;
            var weights=w.AsGodotDictionary();var best=new float[pixels];var colors=new Color[pixels];Array.Fill(colors,Missing);
            int k=0;foreach(var key in weights.Keys.Select(v=>v.AsString()).OrderBy(v=>v,StringComparer.Ordinal))
            {
                var values=Field(weights,key,count);if(values.Length==0)continue;
                var color=Color.FromHsv((k++*.61803398875f)%1,.7f,.85f);
                for(int i=0;i<pixels;i++){float a=values[Source(i)];if(float.IsFinite(a)&&a>best[i]){best[i]=a;colors[i]=color;}}
            }
            if(k==0)return null;for(int i=0;i<pixels;i++)Pixel(i,colors[i]);
        }
        else if(mode=="River flow")
        {
            if(!terrain.water_data.TryGetValue("flow",out var f)||f.VariantType!=Variant.Type.PackedVector2Array)return null;
            var flow=f.AsVector2Array();if(flow.Length!=count)return null;
            for(int i=0;i<pixels;i++){var v=flow[Source(i)];Pixel(i,!v.IsFinite()||v.LengthSquared()<1e-10f?Missing:Color.FromHsv((Mathf.Atan2(v.Y,v.X)+Mathf.Pi)/Mathf.Tau,.85f,.95f));}
        }
        else
        {
            var values=new float[pixels];bool available=false,unitRange=false;
            if(mode=="Height"||mode=="Slope")
            {
                available=true;for(int i=0;i<pixels;i++){int j=Source(i);values[i]=mode=="Height"?(float)terrain.height(j%n,j/n):Mathf.RadToDeg(Mathf.Acos(Math.Clamp(terrain.normal(j%n,j/n).Y,-1,1)));}
            }
            else if(mode is "Erosion" or "Sediment")
            {
                foreach(var operation in terrain.erosion)
                {
                    var resource=operation.As<Resource>();if(resource==null||!resource.Get("enabled").AsBool()||!terrain.derived_fields.TryGetValue(resource.Get("operation_id"),out var data)||data.VariantType!=Variant.Type.Dictionary)continue;
                    var field=Field(data.AsGodotDictionary(),mode=="Erosion"?"erosion":"sediment",count);if(field.Length==0)continue;
                    available=true;for(int i=0;i<pixels;i++)if(float.IsFinite(field[Source(i)]))values[i]+=field[Source(i)];
                }
            }
            else
            {
                float[] field=mode switch {
                    "Material weight"=>TerrainErosionPaint.Mask(terrain),
                    "Temperature"=>Field(terrain.biome_data,"temperature",count),
                    "Humidity"=>Field(terrain.biome_data,"humidity",count),
                    "Flow accumulation"=>Field(terrain.water_data,"accumulation",count),
                    "Water depth"=>Field(terrain.water_data,"depth",count),
                    "Shore distance"=>Field(terrain.water_data,"shore_distance",count),
                    _=>Array.Empty<float>()
                };
                available=field.Length==count;unitRange=mode is "Material weight" or "Humidity";
                if(available)for(int i=0;i<pixels;i++)values[i]=field[Source(i)];
            }
            if(!available)return null;
            float lo=float.PositiveInfinity,hi=float.NegativeInfinity;
            foreach(float value in values)if(float.IsFinite(value)){lo=Math.Min(lo,value);hi=Math.Max(hi,value);}
            if(unitRange){lo=0;hi=1;}else if(mode=="Slope"){lo=0;hi=90;}
            for(int i=0;i<pixels;i++)
            {
                float value=values[i];if(!float.IsFinite(value)){Pixel(i,Missing);continue;}
                float t=hi>lo?(float)Math.Clamp(((double)value-lo)/((double)hi-lo),0,1):0;
                Pixel(i,t<.5f?Cold.Lerp(Middle,t*2):Middle.Lerp(Hot,t*2-1));
            }
        }
        return Image.CreateFromData(side,side,false,Image.Format.Rgb8,bytes);
    }
}
