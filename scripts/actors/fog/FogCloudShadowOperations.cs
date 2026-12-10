using Godot;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogCloudShadowOperations:RefCounted
{
    private readonly ActorAnimationOperations _animation=new();private readonly FogActorOperations _actor=new();private readonly FogFieldOperations _field=new();private readonly FogMotionDefinitionOperations _motion=new();private readonly FogMeshOperations _mesh=new();
    private sealed class TextureRevision { internal long Value; internal void Changed() => Value++; }
    private static readonly ConditionalWeakTable<Resource, TextureRevision> TextureRevisions = new();
    private static long TextureKey(Resource? texture)
    {
        if (!GodotObject.IsInstanceValid(texture)) return 0;
        var revision = TextureRevisions.GetValue(texture!, source =>
        {
            var tracker = new TextureRevision(); source.Changed += tracker.Changed; return tracker;
        });
        using var key = new GArray { unchecked((long)texture!.GetInstanceId()), revision.Value };
        return GD.Hash(key);
    }
    private static Image? ShadowImage(Texture2D? texture)
    {
        if (!GodotObject.IsInstanceValid(texture)) return null;
        // Avoid an unexpectedly large GPU readback in the interactive preview.
        if ((long)texture!.GetWidth() * texture.GetHeight() > 4194304) return null;
        var image = texture.GetImage();
        if (image == null || image.IsEmpty()) { image?.Dispose(); return null; }
        if (image.IsCompressed() && image.Decompress() != Error.Ok) { image.Dispose(); return null; }
        return image;
    }
    private static float ShadowTexture(Image? image, Vector2 uv, bool tile)
    {
        if (image == null || image.IsEmpty() || !uv.IsFinite()) return 1;
        int width = image.GetWidth(), height = image.GetHeight();
        if (width <= 0 || height <= 0) return 1;
        float x = (tile ? uv.X - MathF.Floor(uv.X) : Math.Clamp(uv.X, 0, 1)) * width - .5f;
        float y = (tile ? uv.Y - MathF.Floor(uv.Y) : Math.Clamp(uv.Y, 0, 1)) * height - .5f;
        int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
        int Index(int coordinate, int size) => tile ? (coordinate % size + size) % size : Math.Clamp(coordinate, 0, size - 1);
        float a = image.GetPixel(Index(x0, width), Index(y0, height)).R;
        float b = image.GetPixel(Index(x0 + 1, width), Index(y0, height)).R;
        float c = image.GetPixel(Index(x0, width), Index(y0 + 1, height)).R;
        float d = image.GetPixel(Index(x0 + 1, width), Index(y0 + 1, height)).R;
        float result = Mathf.Lerp(Mathf.Lerp(a, b, x - x0), Mathf.Lerp(c, d, x - x0), y - y0);
        return float.IsFinite(result) ? Math.Max(0, result) : 1;
    }
    private static float MappedShadowTexture(Image? image, Vector3 uv, bool triplanar, bool tile)
    {
        if (image == null) return 1;
        float xy = ShadowTexture(image, new Vector2(uv.X, uv.Y), tile);
        return triplanar ? (xy + ShadowTexture(image, new Vector2(uv.Y, uv.Z), tile) + ShadowTexture(image, new Vector2(uv.Z, uv.X), tile)) / 3 : xy;
    }
    private static bool PrepareShadowVolume(Godot.Collections.Array<Image>? slices)
    {
        if (slices == null || slices.Count == 0) return false;
        int width = 0, height = 0;
        foreach (var image in slices)
        {
            if (image == null || image.IsEmpty()) return false;
            if (image.IsCompressed() && image.Decompress() != Error.Ok) return false;
            if (width == 0) { width = image.GetWidth(); height = image.GetHeight(); }
            if (width <= 0 || height <= 0 || image.GetWidth() != width || image.GetHeight() != height) return false;
        }
        return true;
    }
    private readonly record struct ShadowMotion(bool Enabled, Basis Rotation, Vector3 UnitOffset, Vector3 WorldOffset,
        float Turbulence, float Scale, double Phase, double Seed);
    private static ShadowMotion PrepareMotion(Settings values, double time, Transform3D inverse, Vector3 size)
    {
        if ((int)N(values, "fog_motion_mode") is not (1 or 3)) return default;
        var wind = V(values, "fog_wind", Vector3.Zero) * (float)N(values, "fog_wind_influence", 1);
        double frequency = N(values, "fog_gust_frequency", 1);
        double gust = N(values, "fog_gust_strength");
        if (!double.IsFinite(time) || !double.IsFinite(frequency) || !double.IsFinite(gust) || !wind.IsFinite()) return default;
        double elapsed = frequency != 0 ? time + gust * 2 * Math.Pow(Math.Sin(time * frequency * .5), 2) / frequency : time;
        var angles = V(values, "fog_procedural_rotation", Vector3.Zero) * (float)(time * Math.PI / 180);
        var offset = wind * (float)elapsed;
        double seed = N(values, "fog_seed", 1) * 1.732;
        double phase = time * N(values, "fog_turbulence_frequency", 1) + seed;
        if (!angles.IsFinite() || !offset.IsFinite() || !double.IsFinite(seed) || !double.IsFinite(phase)) return default;
        return new ShadowMotion(true, Basis.FromEuler(angles), inverse.Basis * offset / size.Max(Vector3.One * .001f),
            offset, (float)N(values, "fog_turbulence"), (float)Math.Max(.001, N(values, "fog_turbulence_scale", 1)), phase, seed);
    }
    private static (Vector3 Unit, Vector3 World) MotionCoordinates(Vector3 world, Transform3D pose, Transform3D inverse, Vector3 size, ShadowMotion motion)
    {
        var local = inverse * world;
        var unit = local / size + Vector3.One * .5f;
        if (!motion.Enabled) return (unit, world);
        var movedUnit = motion.Rotation * (unit - Vector3.One * .5f) + Vector3.One * .5f - motion.UnitOffset;
        var movedWorld = motion.Rotation * (world - pose.Origin) + pose.Origin - motion.WorldOffset;
        if (motion.Turbulence != 0)
        {
            var q = local / motion.Scale;
            var displacement = new Vector3((float)(Math.Sin(q.Z + motion.Phase) - Math.Sin(q.Z + motion.Seed)),
                (float)(Math.Sin(q.X + motion.Phase) - Math.Sin(q.X + motion.Seed)),
                (float)(Math.Sin(q.Y + motion.Phase) - Math.Sin(q.Y + motion.Seed))) * motion.Turbulence;
            movedUnit += displacement / size; movedWorld += displacement;
        }
        return (movedUnit, movedWorld);
    }
    private static double N(Settings v,string key,double fallback=0){double value=v.GetValueOrDefault(key,fallback).AsDouble();return double.IsFinite(value)?value:fallback;}private static Vector3 V(Settings v,string key,Vector3 fallback)=>v.GetValueOrDefault(key,fallback).AsVector3();
    private static double GridSample(int n,float[] rho,Vector3 unit){if(n<=0||!unit.IsFinite()||(long)n*n>rho.Length/(long)n)return 0;unit=unit.Clamp(Vector3.Zero,Vector3.One);var p=unit*n-Vector3.One*.5f;var floor=p.Floor();var f=p-floor;double value=0;for(int z=0;z<2;z++)for(int y=0;y<2;y++)for(int x=0;x<2;x++){int cx=Math.Clamp((int)floor.X+x,0,n-1),cy=Math.Clamp((int)floor.Y+y,0,n-1),cz=Math.Clamp((int)floor.Z+z,0,n-1);float sample=rho[cx+n*(cy+n*cz)];if(!float.IsFinite(sample))continue;value+=sample*(x==1?f.X:1-f.X)*(y==1?f.Y:1-f.Y)*(z==1?f.Z:1-f.Z);}return value;}
    internal static float OpenSample(int n, byte[] solid, Vector3 unit)
    {
        if (n is < 1 or > 32 || solid.Length != n*n*n || !unit.IsFinite()) return 0;
        var p=unit.Clamp(Vector3.Zero,Vector3.One)*n-Vector3.One*.5f;
        var floor=p.Floor();var f=p-floor;float result=0;
        for(int z=0;z<2;z++)for(int y=0;y<2;y++)for(int x=0;x<2;x++)
        {
            int cx=Math.Clamp((int)floor.X+x,0,n-1),cy=Math.Clamp((int)floor.Y+y,0,n-1),cz=Math.Clamp((int)floor.Z+z,0,n-1);
            if(solid[cx+n*(cy+n*cz)]==0)result+=(x==1?f.X:1-f.X)*(y==1?f.Y:1-f.Y)*(z==1?f.Z:1-f.Z);
        }
        return result;
    }
    public double grid_sample(Settings grid,Vector3 unit)=>GridSample(grid["n"].AsInt32(),grid["density"].AsFloat32Array(),unit);
    public double sample_density(Vector3 world,Transform3D pose,Vector3 size,Settings source,Settings grid)=>Density(world,pose,size,source,grid.Count>0?grid["n"].AsInt32():0,grid.Count>0?grid["density"].AsFloat32Array():System.Array.Empty<float>());
    private double Density(Vector3 world,Transform3D pose,Vector3 size,Settings source,int n,float[] rho,Transform3D? cachedInverse = null,double baseDensity = 1, Vector3? movedUnit = null, Vector3? movedWorld = null)
    {
        var inverse=cachedInverse??pose.AffineInverse();var unit=(inverse*world)/size+Vector3.One*.5f;if(!new Aabb(Vector3.Zero,Vector3.One).HasPoint(unit))return 0;if(n>0)return baseDensity*GridSample(n,rho,unit);if(source.Count==0||source.GetValueOrDefault("error","").AsString().Length>0)return baseDensity;using var v=source["values"].AsGodotDictionary();var sampledWorld=movedWorld??world;var sampledUnit=movedUnit??unit;if(!movedUnit.HasValue&&source.TryGetValue("motion",out var rawMotion)&&rawMotion.VariantType==Variant.Type.Dictionary){using var motion=rawMotion.AsGodotDictionary();if((int)N(motion,"fog_motion_mode") is 1 or 3){var coordinates=MotionCoordinates(world,pose,inverse,size,PrepareMotion(motion,N(source,"time"),inverse,size));sampledUnit=coordinates.Unit;sampledWorld=coordinates.World;}}if(!v.GetValueOrDefault("enabled",true).AsBool()||(int)N(v,"target")!=0)return baseDensity;int fieldMode=(int)N(v,"mode");if((fieldMode is 4 or 5 or 7 or 8)&&source["images"].AsGodotArray().Count==0)return baseDensity;double strength=N(v,"strength",1);using var mask=source["mask"].AsGodotDictionary();if(mask.Count>0)strength*=_field.sample_prepared(mask,unit,world);return _field.combine(baseDensity,_field.sample_prepared(source,sampledUnit,sampledWorld,unit,world),(int)N(v,"combine",1),strength);
    }
    public Vector2 interval(Vector3 origin,Vector3 direction,Transform3D pose,Vector3 size)
    {
        return IntervalWithInverse(origin,direction,pose.AffineInverse(),size);
    }
    private static Vector2 IntervalWithInverse(Vector3 origin,Vector3 direction,Transform3D inverse,Vector3 size)
    {
        if (!origin.IsFinite() || !direction.IsFinite() || !inverse.IsFinite() || !size.IsFinite() ||
            size.X <= 0 || size.Y <= 0 || size.Z <= 0) return new Vector2(-1, -1);
        var p = inverse * origin; var ray = inverse.Basis * direction;
        if (!p.IsFinite() || !ray.IsFinite()) return new Vector2(-1, -1);
        double near = 0, far = double.PositiveInfinity;
        for (int axis = 0; axis < 3; axis++)
        {
            if (ray[axis] == 0)
            {
                if (Math.Abs(p[axis]) > size[axis] * .5) return new Vector2(-1, -1);
                continue;
            }
            double a = (-size[axis] * .5 - p[axis]) / ray[axis];
            double b = (size[axis] * .5 - p[axis]) / ray[axis];
            near = Math.Max(near, Math.Min(a, b)); far = Math.Min(far, Math.Max(a, b));
            if (far <= near) return new Vector2(-1, -1);
        }
        return double.IsFinite(near) && double.IsFinite(far) && far <= float.MaxValue && far > near
            ? new Vector2((float)near, (float)far) : new Vector2(-1, -1);
    }
    private float ShadowBoundary(Vector3 local, Vector3 size, int kind, float edgeFade, FogExclusionVoxels? mesh)
    {
        if (!local.IsFinite()) return 0;
        // Native world volumes have no local boundary. Mesh occupancy is
        // sampled in the same normalized volume coordinates as the shader.
        if (kind == 4) return 1;
        int shape = kind switch { 0 => 2, 1 => 4, 2 => 3, 5 => 1, 6 => 5, _ => 0 };
        double inside = -_field.shape_distance(local, size, shape);
        float boundary = double.IsFinite(inside) ? Mathf.SmoothStep(0, edgeFade, (float)inside) : 0;
        if (kind == 7) boundary *= mesh?.Sample(local / size + Vector3.One * .5f) ?? 0;
        return boundary;
    }
    public void sync(Node runtime,DirectionalLight3D? sun,double sceneTime,bool exact)
    {
        var fog=runtime.Get("content").As<FogVolume>();var decal=fog.GetNodeOrNull<Decal>("KiwiCloudShadow");var actor=runtime.Get("actor").As<Resource>();double animationTime=actor.Get("animation_time").AsDouble();double motionTime=double.IsFinite(animationTime)?animationTime:sceneTime;var values=_animation.sampled_values(actor,motionTime);var appearance=_actor.resolve(values.GetValueOrDefault("appearance",default(Variant)));var v=appearance?.Get("values").AsGodotDictionary()??new Settings();bool enabled=runtime.Get("active").AsBool()&&v.GetValueOrDefault("projected_shadow",false).AsBool()&&sun!=null&&fog.Material is ShaderMaterial material&&material.Shader==GD.Load<Shader>("res://scripts/actors/fog/fog_surface.gdshader")&&actor.Get("type_id").AsString()!="global_fog";var direction=sun!=null?sun.GlobalBasis.Z.Normalized():Vector3.Up;if(!enabled||!double.IsFinite(motionTime)||!direction.IsFinite()||direction.Y<.03){decal?.Hide();fog.SetMeta("fog_shadow_warning","");return;}if(decal==null){decal=new Decal{Name="KiwiCloudShadow",AlbedoMix=1,NormalFade=0,UpperFade=.05f,LowerFade=.05f};fog.AddChild(decal);}decal.Show();var pose=fog.GlobalTransform;var size=fog.Size;double transformScale=(double)pose.Basis.X.Length()*pose.Basis.Y.Length()*pose.Basis.Z.Length();double determinant=pose.Basis.Determinant();if(!pose.IsFinite()||!size.IsFinite()||size.X<=0||size.Y<=0||size.Z<=0||!double.IsFinite(transformScale)||transformScale<=0||!double.IsFinite(determinant)||Math.Abs(determinant)<=transformScale*1e-7){decal.Hide();fog.SetMeta("fog_shadow_warning","Projected shadow needs a valid fog transform.");return;}var inverse=pose.AffineInverse();if(!inverse.IsFinite()){decal.Hide();fog.SetMeta("fog_shadow_warning","Projected shadow needs an invertible fog transform.");return;}var grid=fog.GetMeta("kiwi_fog_shadow_grid",new Settings()).AsGodotDictionary();var shadowMaterial=(ShaderMaterial)fog.Material;bool simulated=shadowMaterial.GetShaderParameter("has_simulation").AsBool()&&!shadowMaterial.GetShaderParameter("editor_paint_preview").AsBool()&&grid.Count>0;double detailTime=simulated?grid.GetValueOrDefault("time",motionTime).AsDouble():motionTime;if(!simulated)grid=new Settings();var field=_actor.resolve(values.GetValueOrDefault("field",default(Variant)));var layers=new List<Resource>();using var layerKeys=new GArray();for(int i=0;i<4;i++){var layer=_actor.resolve(v.GetValueOrDefault("layer_"+i,default(Variant)));if(layer==null)continue;layers.Add(layer);layerKeys.Add(_motion.content(Variant.From(layer),0));}double elevation=N(v,"shadow_ground");if(!double.IsFinite(elevation)||(float)elevation==float.PositiveInfinity||(float)elevation==float.NegativeInfinity){decal.Hide();fog.SetMeta("fog_shadow_warning","Projected shadow ground height is invalid.");return;}int volumeShape=simulated?3:shadowMaterial.GetShaderParameter("shape_kind").AsInt32();float edgeFade=(float)Math.Max(.0001,N(values,"edge_fade",.1));var fogMaterial=(ShaderMaterial)fog.Material;bool actorBoundary=!simulated&&fogMaterial.GetShaderParameter("boundary_actor").AsBool();var boundaryData=volumeShape==7&&!actorBoundary?_mesh.prepare(values.GetValueOrDefault("boundary_mesh","").AsString()):new Settings();var boundaryTexture=actorBoundary?(fogMaterial.GetShaderParameter("has_boundary").AsBool()?fogMaterial.GetShaderParameter("boundary_map").AsGodotObject() as Texture3D:null):boundaryData.GetValueOrDefault("texture").AsGodotObject() as Texture3D;var boundaryTransform=actorBoundary?fogMaterial.GetShaderParameter("boundary_world_to_unit").AsTransform3D():Transform3D.Identity;using var fieldTextureKeys=new GArray();for(int i=0;i<5;i++){fieldTextureKeys.Add(TextureKey(fogMaterial.GetShaderParameter("field_"+i).AsGodotObject() as Resource));fieldTextureKeys.Add(TextureKey(fogMaterial.GetShaderParameter("mask_"+i).AsGodotObject() as Resource));}Texture2D? DensityTexture(string role)=>fogMaterial.GetShaderParameter("has_"+role).AsBool()?fogMaterial.GetShaderParameter(role+"_map").AsGodotObject() as Texture2D:null;var densityTexture=DensityTexture("density");var detailTexture=DensityTexture("detail");var maskTexture=DensityTexture("mask");var volumeTexture=fogMaterial.GetShaderParameter("has_density_volume").AsBool()?fogMaterial.GetShaderParameter("density_volume").AsGodotObject() as Texture3D:null;int resolution=new[]{16,32,64}[Math.Clamp((int)N(v,"shadow_resolution"),0,2)];int shadowSamples=Math.Clamp((int)N(v,"shadow_samples",16),4,64);bool moving=grid.Count>0||(int)N(values,"fog_motion_mode") is 1 or 3;Variant tick=moving&&!exact?Variant.From(Math.Floor(detailTime*8)):Variant.From(new GArray{grid.GetValueOrDefault("key",0),grid.GetValueOrDefault("solid_key",0),moving?detailTime:0});var exclusion=(runtime as BasicActorRuntime)?.FogProjection;long key=GD.Hash(new GArray{exclusion?.Signature()??0L,pose,size,direction,elevation,resolution,v,N(values,"density",1),volumeShape,edgeFade,actorBoundary,boundaryTransform,unchecked((long)(boundaryTexture?.GetInstanceId()??0)),TextureKey(densityTexture),TextureKey(detailTexture),TextureKey(maskTexture),TextureKey(volumeTexture),fieldTextureKeys,_motion.content(field!=null?Variant.From(field):default,0),layerKeys,fog.GetMeta("kiwi_fog_ground_key",0L),grid.Count>0,tick,values.GetValueOrDefault("fog_motion_mode"),values.GetValueOrDefault("fog_wind"),values.GetValueOrDefault("fog_wind_influence"),values.GetValueOrDefault("fog_gust_frequency"),values.GetValueOrDefault("fog_gust_strength"),values.GetValueOrDefault("fog_procedural_rotation"),values.GetValueOrDefault("fog_turbulence"),values.GetValueOrDefault("fog_turbulence_scale"),values.GetValueOrDefault("fog_turbulence_frequency"),values.GetValueOrDefault("fog_seed")});if(fog.HasMeta("cloud_shadow_key")&&fog.GetMeta("cloud_shadow_key").AsInt64()==key&&decal.TextureAlbedo is ImageTexture cached&&GodotObject.IsInstanceValid(cached)&&cached.GetWidth()==resolution&&cached.GetHeight()==resolution&&Time.GetTicksMsec()<(ulong)fog.GetMeta("cloud_shadow_retry_at",long.MaxValue).AsInt64())return;using var densityImage=ShadowImage(densityTexture);using var detailImage=ShadowImage(detailTexture);using var maskImage=ShadowImage(maskTexture);long volumeVoxels=volumeTexture!=null?(long)volumeTexture.GetWidth()*volumeTexture.GetHeight()*volumeTexture.GetDepth():0;var volumeSlices=volumeTexture!=null&&volumeVoxels>0&&volumeVoxels<=4194304?volumeTexture.GetData():null;bool volumeReady=PrepareShadowVolume(volumeSlices);bool missingTexture=densityTexture!=null&&densityImage==null||detailTexture!=null&&detailImage==null||maskTexture!=null&&maskImage==null||volumeTexture!=null&&!volumeReady;bool retryable=(densityTexture!=null&&densityImage==null&&(long)densityTexture.GetWidth()*densityTexture.GetHeight()<=4194304)||(detailTexture!=null&&detailImage==null&&(long)detailTexture.GetWidth()*detailTexture.GetHeight()<=4194304)||(maskTexture!=null&&maskImage==null&&(long)maskTexture.GetWidth()*maskTexture.GetHeight()<=4194304)||(volumeTexture!=null&&!volumeReady&&volumeVoxels<=4194304);fog.SetMeta("cloud_shadow_retry_at",retryable?(long)Time.GetTicksMsec()+2000:long.MaxValue);fog.SetMeta("fog_shadow_warning",missingTexture?"Projected shadow approximates textures that are unavailable or exceed the readback budget.":"");bool tile=v.GetValueOrDefault("texture_tiling",true).AsBool();bool worldMapping=v.GetValueOrDefault("world_space",false).AsBool();bool triplanar=(int)N(v,"texture_mapping")!=0;var textureScale=V(v,"texture_scale",Vector3.One);var textureOffset=V(v,"texture_offset",Vector3.Zero);var textureRotation=Basis.FromEuler(V(v,"texture_rotation",Vector3.Zero)*(Mathf.Pi/180));float textureStrength=(float)N(v,"texture_strength",1);double textureContrast=Math.Max(.01,N(v,"texture_contrast",1));FogExclusionVoxels? boundaryVoxels=null;if(boundaryTexture!=null){using var boundarySlices=(actorBoundary?fog.GetMeta("kiwi_actor_boundary_slices",new GArray()):boundaryData["slices"]).AsGodotArray();if(boundarySlices.Count>0)boundaryVoxels=FogExclusionVoxels.Read(boundaryTexture,boundarySlices);}var source=field!=null&&grid.Count==0?_field.prepare_cpu(field.Get("values").AsGodotDictionary(),0):new Settings();using var groundImages=fog.GetMeta("kiwi_fog_ground_images",new GArray()).AsGodotArray();
        void AttachGround(Settings prepared,int slot)
        {
            if(slot<groundImages.Count&&groundImages[slot].AsGodotObject() is Image ground)
                prepared["ground"]=ground;
        }
        if(source.Count>0){source["motion"]=values;source["time"]=detailTime;AttachGround(source,0);}
        var preparedLayers=new List<Settings>();int layerIndex=field!=null?1:0;
        foreach(var layer in layers)
        {
            var prepared=_field.prepare_cpu(layer.Get("values").AsGodotDictionary(),0);
            prepared["motion"]=values;prepared["time"]=detailTime;AttachGround(prepared,layerIndex++);preparedLayers.Add(prepared);
        }var shadowMotion=PrepareMotion(values,detailTime,inverse,size);ulong started=Time.GetTicksUsec();var region=new Rect2();for(int corner=0;corner<8;corner++){var point=pose*(size*(new Vector3(corner&1,(corner>>1)&1,(corner>>2)&1)-Vector3.One*.5f));float distance=(point.Y-(float)elevation)/direction.Y;var ground=point-direction*distance;var horizontal=new Vector2(ground.X,ground.Z);region=corner==0?new Rect2(horizontal,Vector2.Zero):region.Expand(horizontal);}region.Size=region.Size.Max(Vector2.One*.01f);var image=Image.CreateEmpty(resolution,resolution,false,Image.Format.Rgba8);double strength=Math.Clamp(N(v,"shadow_strength",.7),0,1)*Mathf.SmoothStep(.03f,.12f,direction.Y),baseDensity=Math.Max(0,N(values,"density",1));int n=grid.Count>0?grid["n"].AsInt32():0;var rho=n>0?grid["density"].AsFloat32Array():System.Array.Empty<float>();var solid=n>0?grid.GetValueOrDefault("solid",Array.Empty<byte>()).AsByteArray():Array.Empty<byte>();for(int y=0;y<resolution;y++)for(int x=0;x<resolution;x++){var point=region.Position+(new Vector2(x,y)+Vector2.One*.5f)/resolution*region.Size;var world=new Vector3(point.X,(float)elevation,point.Y);var segment=IntervalWithInverse(world,direction,inverse,size);double optical=0;if(segment.X>=0){float step=(segment.Y-segment.X)/shadowSamples;for(int sample=0;sample<shadowSamples;sample++){var samplePoint=world+direction*(segment.X+(sample+.5f)*step);float transmission=exclusion?.Transmission(_field,samplePoint)??1f;float boundary=ShadowBoundary(inverse*samplePoint,size,actorBoundary?3:volumeShape,edgeFade,actorBoundary?null:boundaryVoxels);if(actorBoundary){var boundaryPoint=boundaryTransform*samplePoint;bool inside=boundaryPoint.IsFinite()&&boundaryPoint.X>=0&&boundaryPoint.Y>=0&&boundaryPoint.Z>=0&&boundaryPoint.X<=1&&boundaryPoint.Y<=1&&boundaryPoint.Z<=1;boundary*=inside&&boundaryVoxels!=null?boundaryVoxels.Sample(boundaryPoint):0;}if(solid.Length==rho.Length&&n>0)boundary*=OpenSample(n,solid,(inverse*samplePoint)/size+Vector3.One*.5f);if(transmission>0&&boundary>0){var moved=MotionCoordinates(samplePoint,pose,inverse,size,shadowMotion);double density=Density(samplePoint,pose,size,source,n,rho,inverse,baseDensity,moved.Unit,moved.World);foreach(var layer in preparedLayers)density=Density(samplePoint,pose,size,layer,0,Array.Empty<float>(),inverse,density,moved.Unit,moved.World);var texturePosition=worldMapping?samplePoint:(inverse*samplePoint)/size+Vector3.One*.5f;var uv=textureRotation*(texturePosition*textureScale)+textureOffset;if(!tile)uv=uv.Clamp(Vector3.One*.001f,Vector3.One*.999f);if(densityImage!=null)density*=Mathf.Lerp(1,(float)Math.Pow(MappedShadowTexture(densityImage,uv,triplanar,tile),textureContrast),textureStrength);if(detailImage!=null)density*=Mathf.Lerp(1,(float)Math.Pow(MappedShadowTexture(detailImage,uv,triplanar,tile),textureContrast),textureStrength);if(maskImage!=null)density*=MappedShadowTexture(maskImage,uv,triplanar,tile);if(volumeReady&&volumeSlices!=null&&uv.IsFinite())density*=_field.sample_volume(volumeSlices,uv,tile);density=Math.Pow(Math.Max(0,density+N(v,"offset")-N(v,"threshold")),Math.Max(.0001,N(v,"contrast",1)))*Math.Max(0,N(v,"density_multiplier",1));density=Math.Clamp(density*Math.Max(0,N(v,"opacity",1))*(1+Math.Max(0,N(v,"absorption"))),0,Math.Max(0,N(v,"maximum",64)));if(double.IsFinite(density))optical+=transmission*boundary*density*step;if(optical>=12)break;}}}image.SetPixel(x,y,new Color(0,0,0,(float)Math.Clamp((1-Math.Exp(-optical))*strength,0,1)));}var texture=decal.TextureAlbedo as ImageTexture;if(texture==null||texture.GetWidth()!=resolution){texture=ImageTexture.CreateFromImage(image);decal.TextureAlbedo=texture;}else texture.Update(image);decal.GlobalTransform=new Transform3D(Basis.Identity,new Vector3(region.GetCenter().X,(float)elevation,region.GetCenter().Y));decal.Size=new Vector3(region.Size.X,(float)Math.Max(.05,N(v,"shadow_depth",2)),region.Size.Y);decal.CullMask=unchecked((uint)(long)N(v,"shadow_cull_mask",1048575));decal.DistanceFadeEnabled=true;decal.DistanceFadeBegin=(float)N(v,"shadow_distance",100);decal.DistanceFadeLength=20;fog.SetMeta("cloud_shadow_key",key);fog.SetMeta("cloud_shadow_ms",(Time.GetTicksUsec()-started)/1000.0);
    }
}
