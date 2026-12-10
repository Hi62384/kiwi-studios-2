using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class FogFieldOperations:RefCounted
{
    internal bool LastPaintChanged { get; private set; }
    private static readonly Vector3I[] PaintNeighbors =
        { Vector3I.Left, Vector3I.Right, Vector3I.Up, Vector3I.Down, Vector3I.Forward, Vector3I.Back };
    private readonly FogGroundSamplerOperations _ground=new();
    private readonly FogCloudFieldOperations _cloud=new();
    private static double N(Settings v,string key,double fallback=0)
    { double value=v.GetValueOrDefault(key,fallback).AsDouble();return double.IsFinite(value)?value:fallback; }
    private static Vector3 V(Settings v,string key,Vector3 fallback)
    { var value=v.GetValueOrDefault(key,fallback).AsVector3();return value.IsFinite()?value:fallback; }
    public double sample_volume(Godot.Collections.Array<Image> images,Vector3 point,bool repeat)
    =>SampleVolume(Variant.From(images).AsGodotArray(),point,repeat);
    internal static double SampleVolume(Godot.Collections.Array images,Vector3 point,bool repeat)
    {
        if (images.Count == 0 || !point.IsFinite() || images[0].AsGodotObject() is not Image first || first.IsEmpty()) return 0;
        int width = first.GetWidth(), height = first.GetHeight(), depth = images.Count;
        if (width <= 0 || height <= 0) return 0;
        // Normalize before converting to integer coordinates; unbounded world
        // coordinates can overflow integer texture indices before wrapping.
        point = repeat ? point - point.Floor() : point.Clamp(Vector3.Zero, Vector3.One);
        var p = point * new Vector3(width, height, depth) - Vector3.One * .5f;
        var floor = p.Floor(); var f = p - floor; double result = 0;
        int Cell(int value, int size) => repeat ? ((value % size) + size) % size : Math.Clamp(value, 0, size - 1);
        for (int z = 0; z < 2; z++)
        {
            int cz = Cell((int)floor.Z + z, depth);
            if (images[cz].AsGodotObject() is not Image slice || slice.IsEmpty() || slice.GetWidth() != width || slice.GetHeight() != height) continue;
            for (int y = 0; y < 2; y++) for (int x = 0; x < 2; x++)
            {
                int cx = Cell((int)floor.X + x, width), cy = Cell((int)floor.Y + y, height);
                float value = slice.GetPixel(cx, cy).R;
                if (float.IsFinite(value)) result += value * (x == 1 ? f.X : 1-f.X) * (y == 1 ? f.Y : 1-f.Y) * (z == 1 ? f.Z : 1-f.Z);
            }
        }
        return result;
    }
    public double shape_distance(Vector3 p,Vector3 dimensions,int shape)
    {
        var e=dimensions.Abs().Max(Vector3.One*.001f)*.5f;float minimum=Math.Min(e.X,Math.Min(e.Y,e.Z));switch(shape){case 1:return p.Length()-minimum;case 2:return ((p/e).Length()-1)*minimum;case 3:return Math.Max(new Vector2(p.X/e.X,p.Z/e.Z).Length()-1,Math.Abs(p.Y)/e.Y-1)*minimum;case 4:return Math.Max(new Vector2(p.X/e.X,p.Z/e.Z).Length()-(.5-p.Y/(e.Y*2)),Math.Abs(p.Y)/e.Y-1)*minimum;case 5:float r=Math.Min(e.X,e.Z);p.Y-=Math.Clamp(p.Y,-Math.Max(0,e.Y-r),Math.Max(0,e.Y-r));return p.Length()-r;}var q=p.Abs()-e;return q.Max(Vector3.Zero).Length()+Math.Min(Math.Max(q.X,Math.Max(q.Y,q.Z)),0);
    }
    private static double Finish(Settings v,int kind,double value,bool clamp)
    {
        if(kind is 1 or 2 or 3)value=Math.Pow(Math.Clamp((value-N(v,"start"))/Math.Max(.0001,N(v,"end",1)-N(v,"start")),0,1),Math.Max(.01,N(v,"falloff",1)));if(kind>=4&&(clamp||kind!=6))value=Math.Pow(Math.Max(0,value-N(v,"threshold")),Math.Max(.01,N(v,"contrast",1)));if(v.GetValueOrDefault("invert",false).AsBool())value=1-value;return clamp?Math.Clamp(value,0,1):Math.Max(0,value);
    }
    private double Shape(Settings v,Vector3 p){double distance=shape_distance(Basis.FromEuler(V(v,"shape_rotation",Vector3.Zero)*(Mathf.Pi/180)).Inverse()*(p-Vector3.One*.5f),V(v,"shape_size",Vector3.One),(int)N(v,"shape"));return Mathf.SmoothStep(0,(float)Math.Max(.0001,N(v,"shape_edge",.05)),(float)-distance);}
    public double sample_prepared(Settings source,Vector3 unit,Vector3 world)
        => sample_prepared(source, unit, world, unit, world);
    internal double sample_prepared(Settings source, Vector3 unit, Vector3 world, Vector3 groundUnit, Vector3 groundWorld)
    {
        // An unavailable texture is not a black texture: inverting it would
        // otherwise turn a missing mask into a fully enabled mask.
        if (source.GetValueOrDefault("error", "").AsString().Length > 0) return 0;
        if (source.GetValueOrDefault("baked_local_mask", false).AsBool())
        {
            using var maskImages = source["images"].AsGodotArray();
            return Math.Clamp(SampleVolume(maskImages, unit, false), 0, 1);
        }
        using var v=source["values"].AsGodotDictionary();int kind=(int)N(v,"mode");var p=(v.GetValueOrDefault("world_space",false).AsBool()?world:unit)*V(v,"scale",Vector3.One)+V(v,"offset",Vector3.Zero);double value=N(v,"value",1);switch(kind){case 1:value=p.Y;break;case 2:value=1-(p-Vector3.One*.5f).Length()*2;break;case 3:value=p.Dot(V(v,"direction",Vector3.Up).Normalized());break;case 4:case 5:case 7:case 8:value=SampleVolume(source["images"].AsGodotArray(),p,kind!=7);if(kind==7&&!new Aabb(Vector3.Zero,Vector3.One).HasPoint(p))value=0;if(kind==8&&(int)N(v,"cloud_type") is 4 or 5){double ground=N(v,"cloud_ground_height");if(source.TryGetValue("ground",out var groundImage)&&groundImage.VariantType==Variant.Type.Object&&groundImage.AsGodotObject() is Image image)ground=_ground.sample_height(image,groundUnit);double height=Math.Max(0,groundWorld.Y-ground),attenuation=Math.Exp(-height/Math.Max(.01,N(v,"cloud_ground_falloff",2)));value=(int)N(v,"cloud_type")==5?attenuation:value*attenuation;}break;case 6:value=Shape(v,p);break;}return Finish(v,kind,value,false);
    }
    public double sample_mask(Settings v,Vector3 point,FastNoiseLite noise,Settings paint,int size,Settings cloud) =>
        SampleMask(v, point, noise, paint, cloud.Count > 0 ? new FogCloudFieldOperations.CloudSampler(v, cloud) : null);

    private double SampleMask(Settings v,Vector3 point,FastNoiseLite noise,Settings paint,FogCloudFieldOperations.CloudSampler? cloud)
    {
        var p=point*V(v,"scale",Vector3.One)+V(v,"offset",Vector3.Zero);int mode=(int)N(v,"mode");double value=N(v,"value",1);switch(mode){case 1:value=p.Y;break;case 2:value=1-(p-Vector3.One*.5f).Length()*2;break;case 3:value=p.Dot(V(v,"direction",Vector3.Up).Normalized());break;case 4:value=Math.Clamp(noise.GetNoise3Dv(p)*.5+.5,0,1);break;case 5:value=SamplePaint(paint,p);break;case 6:value=Shape(v,p);break;case 8:value=cloud?.Sample(p) ?? 0;break;}return Finish(v,mode,value,true);
    }
    internal static readonly Vector3I PaintResolutionKey = new(-1,-1,-1);
    internal static int PaintResolution(Settings paint)=>Math.Clamp(paint.GetValueOrDefault(PaintResolutionKey,32).AsInt32(),8,64);
    private static double SamplePaint(Settings paint, Vector3 point, bool repeat=true)
    {
        if (!point.IsFinite()) return 0;
        int size=PaintResolution(paint);
        var position = (repeat ? point - point.Floor() : point.Clamp(Vector3.Zero,Vector3.One)) * size - Vector3.One * .5f;
        var floor = position.Floor(); var fraction = position - floor;
        double result = 0;
        for (int z=0;z<2;z++) for (int y=0;y<2;y++) for (int x=0;x<2;x++)
        {
            int Wrap(int value) => repeat ? (value + size) % size : Math.Clamp(value,0,size-1);
            var cell = new Vector3I(Wrap((int)floor.X+x),Wrap((int)floor.Y+y),Wrap((int)floor.Z+z));
            double sample = paint.GetValueOrDefault(cell,0.0).AsDouble();
            if (double.IsFinite(sample)) result += sample * (x==1?fraction.X:1-fraction.X) * (y==1?fraction.Y:1-fraction.Y) * (z==1?fraction.Z:1-fraction.Z);
        }
        return result;
    }
    internal static Settings ResizePaint(Settings source,int resolution)
    {
        int size=Math.Clamp(resolution,8,64);
        var result=new Settings { [PaintResolutionKey]=size };
        if(source.Count==0 || (source.Count==1 && source.ContainsKey(PaintResolutionKey)))return result;
        for(int z=0;z<size;z++)for(int y=0;y<size;y++)for(int x=0;x<size;x++)
        {
            // Resolution changes resample a bounded field, not a tiled one:
            // density at one boundary must not leak across to the other.
            double value=SamplePaint(source,(new Vector3(x,y,z)+Vector3.One*.5f)/size,false);
            if(double.IsFinite(value)&&value>0)result[new Vector3I(x,y,z)]=Math.Clamp(value,0,1);
        }
        return result;
    }
    public Settings paint_dab(Settings source,Vector3I center,double radius,double strength,double falloff,int mode,bool inPlace=false,double targetDensity=double.NaN)
    {
        LastPaintChanged=false;
        // Defer smoothing writes until all neighboring samples have been read.
        // This gives each dab a consistent snapshot without cloning the entire
        // sparse field for every dab of a continuous stroke.
        var result=inPlace?source:source.Duplicate();
        List<(Vector3I Position,double Value)>? smoothWrites=mode==3&&inPlace?new():null;
        if (!double.IsFinite(radius) || !double.IsFinite(strength) || !double.IsFinite(falloff) || radius<=0 || mode is < 0 or > 4) return result;
        int size=PaintResolution(source);
        radius=Math.Min(radius,size); strength=Math.Clamp(strength,0,1); falloff=Math.Max(0,falloff);
        // Legacy callers used strength as the Set target; retain that behavior
        // unless an explicit target is supplied by the newer paint interfaces.
        bool explicitTarget=double.IsFinite(targetDensity);
        if (explicitTarget) targetDensity=Math.Clamp(targetDensity,0,1);
        else targetDensity=strength;
        if (strength==0 && (mode!=2 || explicitTarget)) return result;
        int extent=(int)Math.Ceiling(radius);
        // Reject distant centers before integer range arithmetic, which can
        // otherwise overflow for malformed saved coordinates.
        if ((long)center.X+extent<0 || (long)center.Y+extent<0 || (long)center.Z+extent<0 ||
            (long)center.X-extent>=size || (long)center.Y-extent>=size || (long)center.Z-extent>=size) return result;
        double effectiveRadius=Math.Max(.5,radius),radiusSquared=effectiveRadius*effectiveRadius;
        for(int z=Math.Max(0,center.Z-extent);z<Math.Min(size,center.Z+extent+1);z++)
        for(int y=Math.Max(0,center.Y-extent);y<Math.Min(size,center.Y+extent+1);y++)
        for(int x=Math.Max(0,center.X-extent);x<Math.Min(size,center.X+extent+1);x++)
        {
            double dx=x-center.X,dy=y-center.Y,dz=z-center.Z;
            double distanceSquared=dx*dx+dy*dy+dz*dz;
            if(distanceSquared>radiusSquared)continue;
            var p=new Vector3I(x,y,z);double distance=Math.Sqrt(distanceSquared)/effectiveRadius;
            double weight=Math.Pow(1-distance,falloff),value=source.GetValueOrDefault(p,0.0).AsDouble(),target=strength;
            if (!double.IsFinite(value)) value=0;
            switch(mode)
            {
                case 0:target=value+strength*weight;break;
                case 1:target=value-strength*weight;break;
                case 2:target=value+(targetDensity-value)*weight*(explicitTarget?strength:1);break;
                case 3:
                    double average=value;int count=1;
                    foreach(var delta in PaintNeighbors)
                    {
                        var neighbor=p+delta;
                        if(neighbor.X<0||neighbor.Y<0||neighbor.Z<0||neighbor.X>=size||neighbor.Y>=size||neighbor.Z>=size)continue;
                        double sample=source.GetValueOrDefault(neighbor,0.0).AsDouble();
                        if(double.IsFinite(sample)){average+=sample;count++;}
                    }
                    target=value+(average/count-value)*strength*weight;break;
                case 4:target=value*(1-strength*weight);break;
            }
            // Avoid allocating entries for unchanged empty regions, which is
            // especially important for a large smoothing or reset brush.
            target=Math.Clamp(target,0,1);
            if(target==value)continue;
            LastPaintChanged=true;
            // Preserve small positive authored densities instead of silently
            // dropping them at a fixed threshold.
            if(smoothWrites!=null)smoothWrites.Add((p,target));
            else if(target<=0)result.Remove(p);else result[p]=Math.Clamp(target,0,1);
        }
        if(smoothWrites!=null)foreach(var write in smoothWrites)
            if(write.Value<=0)result.Remove(write.Position);else result[write.Position]=Math.Clamp(write.Value,0,1);
        return result;
    }
    public double combine(double a,double b,int mode,double strength){double weight=Math.Clamp(strength,0,1);return mode switch{0=>Math.Max(0,a+b*strength),1=>Math.Max(0,a*(1+(b-1)*weight)),2=>a+(Math.Max(a,b)-a)*weight,3=>a+(Math.Min(a,b)-a)*weight,4=>Math.Max(0,a-b*strength),_=>Math.Max(0,a+(b-a)*weight)};}
}
