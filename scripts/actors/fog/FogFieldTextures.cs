using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogFieldOperations
{
    private sealed class VolumeRevision { internal long Value; internal void Changed() => Value++; }
    private static readonly ConditionalWeakTable<Texture3D, VolumeRevision> VolumeRevisions = new();
    private static readonly Dictionary<string, long> CachedImageIds = new();
    private sealed class VolumeFile { internal ulong CheckedAt; internal ulong Modified; internal ulong Length; internal Texture3D? Texture; }
    private static readonly Dictionary<string, VolumeFile> VolumeFiles = new();
    internal static Texture3D? LoadVolume(string path)
    {
        ulong now=Time.GetTicksMsec();
        if (VolumeFiles.TryGetValue(path, out var entry) && now-entry.CheckedAt<1000 &&
            (entry.Texture==null || GodotObject.IsInstanceValid(entry.Texture))) return entry.Texture;
        if (!ResourceLoader.Exists(path))
        {
            if (VolumeFiles.Count>=64 && entry==null) VolumeFiles.Remove(VolumeFiles.Keys.First());
            VolumeFiles[path]=new VolumeFile { CheckedAt=now };
            return null;
        }
        ulong modified=Godot.FileAccess.GetModifiedTime(path);
        ulong length=0;
        using (var file=Godot.FileAccess.Open(path,Godot.FileAccess.ModeFlags.Read))
            if (file!=null) length=file.GetLength();
        bool changed=entry!=null && (entry.Modified!=modified || entry.Length!=length);
        var texture=entry?.Texture;
        if (!GodotObject.IsInstanceValid(texture) || changed)
        {
            // A failed reload can occur while another process replaces the
            // file. Retry without the old ResourceLoader cache on later
            // checks too, even if the file stamp has not changed again.
            bool fresh=changed || entry!=null;
            texture=ResourceLoader.Load(path,"",fresh?ResourceLoader.CacheMode.Ignore:ResourceLoader.CacheMode.Reuse) as Texture3D;
            if (texture!=null && fresh) texture.TakeOverPath(path);
        }
        if (VolumeFiles.Count>=64 && entry==null) VolumeFiles.Remove(VolumeFiles.Keys.First());
        VolumeFiles[path]=new VolumeFile { CheckedAt=now, Modified=modified, Length=length, Texture=texture };
        return texture;
    }
    internal static Settings? VolumeToPaint(string path,int resolution,out string error)
    {
        error="";
        var texture=LoadVolume(path);
        if(texture==null){error="The selected 3D texture could not be loaded.";return null;}
        int width=texture.GetWidth(),height=texture.GetHeight(),depth=texture.GetDepth();
        if(width<=0||height<=0||depth<=0||(long)width*height*depth>4194304)
        {error="The 3D texture is unavailable or exceeds the conversion size limit.";return null;}
        var slices=texture.GetData();
        if(slices==null||slices.Count!=depth){error="The 3D texture has incomplete image data.";return null;}
        using var images=new GArray();
        foreach(var image in slices)
        {
            if(image==null||image.IsEmpty()||image.GetWidth()!=width||image.GetHeight()!=height||
                image.IsCompressed()&&image.Decompress()!=Error.Ok)
            {error="The 3D texture contains unreadable image slices.";return null;}
            images.Add(image);
        }
        int size=Math.Clamp(resolution,8,64);
        var result=new Settings { [PaintResolutionKey]=size };
        for(int z=0;z<size;z++)for(int y=0;y<size;y++)for(int x=0;x<size;x++)
        {
            double value=SampleVolume(images,(new Vector3(x,y,z)+Vector3.One*.5f)/size,true);
            if(double.IsFinite(value)&&value>0)result[new Vector3I(x,y,z)]=Math.Clamp(value,0,1);
        }
        return result;
    }
    private readonly ActorAnimationOperations _animation=new();private readonly FogMeshOperations _mesh=new();
    public FastNoiseLite noise_for(Settings v)
    {
        int kind=(int)N(v,"noise_type");var noise=new FastNoiseLite{Seed=(int)N(v,"seed",1),Frequency=(float)Math.Max(.01,N(v,"frequency",3)),NoiseType=kind==1?FastNoiseLite.NoiseTypeEnum.Perlin:kind==4?FastNoiseLite.NoiseTypeEnum.Cellular:FastNoiseLite.NoiseTypeEnum.SimplexSmooth,FractalType=kind==3?FastNoiseLite.FractalTypeEnum.Ridged:kind is 2 or 5?FastNoiseLite.FractalTypeEnum.Fbm:FastNoiseLite.FractalTypeEnum.None,FractalOctaves=Math.Clamp((int)N(v,"octaves",3),1,8),FractalLacunarity=(float)Math.Clamp(N(v,"lacunarity",2),1,4),FractalGain=(float)Math.Clamp(N(v,"gain",.5),0,1),DomainWarpEnabled=kind==5,DomainWarpAmplitude=.25f};noise.DomainWarpFrequency=noise.Frequency;return noise;
    }
    public long mask_signature(Settings v)=>GD.Hash(new GArray{v.GetValueOrDefault("scale",Vector3.One),v.GetValueOrDefault("offset",Vector3.Zero),v.GetValueOrDefault("direction",Vector3.Up),v.GetValueOrDefault("start",0.0),v.GetValueOrDefault("end",1.0),v.GetValueOrDefault("falloff",1.0),v.GetValueOrDefault("invert",false),v.GetValueOrDefault("contrast",1.0),v.GetValueOrDefault("threshold",0.0),v.GetValueOrDefault("value",1.0),v.GetValueOrDefault("shape",0),v.GetValueOrDefault("shape_size",Vector3.One),v.GetValueOrDefault("shape_rotation",Vector3.Zero),v.GetValueOrDefault("shape_edge",.05)});
    public Texture3D? texture(Settings v, bool asMask) => Texture(v, asMask, 0);

    internal Resource? ResolveMask(Settings values, out bool invalid)
    {
        invalid = false;
        var candidate = values.GetValueOrDefault("mask", default(Variant));
        if (candidate.VariantType == Variant.Type.Nil) return null;
        if (candidate.AsGodotObject() is not Resource resource)
        { invalid = true; return null; }
        var mask = resource is ActorObjectData ? resource : resource is ActorObjectReference
            ? _animation.resolve_reference(resource) : null;
        if (mask == null) { invalid = true; return null; }
        using var settings = mask.Get("values").AsGodotDictionary();
        return settings.GetValueOrDefault("enabled", true).AsBool() ? mask : null;
    }

    // Collapse the bounded local mask graph into one reusable texture. The
    // same texture is sampled by the renderer, simulation and shadow path.
    private Texture3D? Texture(Settings v, bool asMask, int depth)
    {
        using var nestedImages = new GArray();
        long nestedIdentity = 0;
        if (asMask)
        {
            var nested = ResolveMask(v, out bool invalid);
            if (invalid || nested != null && depth >= 2) return null;
            if (nested != null)
            {
                using var nestedValues = nested.Get("values").AsGodotDictionary();
                var nestedTexture = Texture(nestedValues, true, depth + 1);
                if (nestedTexture == null) return null;
                nestedIdentity = unchecked((long)nestedTexture.GetInstanceId());
                if (!FogField.texture_images.TryGetValue(nestedIdentity, out var rawSlices)) return null;
                using var nestedSlices = rawSlices.AsGodotArray();
                foreach (var item in nestedSlices) nestedImages.Add(item);
            }
        }
        int mode = (int)N(v, "mode");
        Texture3D? meshVolume = null;
        if (mode == 7)
        {
            using var prepared = _mesh.prepare(v.GetValueOrDefault("boundary_mesh", "").AsString());
            meshVolume = prepared.TryGetValue("texture", out var meshTexture) ? meshTexture.As<Texture3D>() : null;
            if (!asMask || meshVolume == null) return meshVolume;
        }

        string path = v.GetValueOrDefault("volume", "").AsString();
        // A previously chosen volume belongs to the painted/volume mode;
        // it must not silently replace noise or procedural cloud fields when
        // the user switches modes while retaining that asset selection.
        Texture3D? sourceVolume = mode == 7 ? meshVolume : mode == 5 && path.Length > 0 ? LoadVolume(path) : null;
        if (mode == 5 && path.Length > 0 && sourceVolume == null) return null;
        if (sourceVolume != null && !asMask) return sourceVolume;
        long sourceRevision = sourceVolume == null ? 0 : VolumeRevisions.GetValue(sourceVolume, volume =>
        {
            var tracker = new VolumeRevision(); volume.Changed += tracker.Changed; return tracker;
        }).Value;

        using var cloudSettings = new Settings();
        foreach (var entry in v)
            if (entry.Key.AsString().StartsWith("cloud_", StringComparison.Ordinal))
                cloudSettings[entry.Key] = entry.Value;
        using var paint = v.GetValueOrDefault("paint", new Settings()).AsGodotDictionary();
        using var cacheParameters = new GArray
        {
            v.GetValueOrDefault("noise_type", 0), v.GetValueOrDefault("seed", 1),
            v.GetValueOrDefault("frequency", 3.0), v.GetValueOrDefault("octaves", 3),
            v.GetValueOrDefault("lacunarity", 2.0), v.GetValueOrDefault("gain", .5),
            v.GetValueOrDefault("resolution", 1), v.GetValueOrDefault("custom_resolution", 32),
            mode == 5 ? Variant.From(paint) : default, mode, cloudSettings, asMask, asMask ? mask_signature(v) : 0,
            sourceVolume == null ? 0L : unchecked((long)sourceVolume.GetInstanceId()), sourceRevision, nestedIdentity
        };
        string key = GD.Hash(cacheParameters).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var textures = FogField.textures;
        if (textures.TryGetValue(key, out var cached))
        {
            var cachedTexture = cached.AsGodotObject() as Texture3D;
            if (GodotObject.IsInstanceValid(cachedTexture))
            {
                // Keep frequently used fields in the bounded cache when
                // other fields are being edited repeatedly.
                textures.Remove(key);
                textures[key] = cachedTexture!;
                return cachedTexture;
            }
            textures.Remove(key);
            if (CachedImageIds.Remove(key, out long staleId)) FogField.texture_images.Remove(staleId);
        }

        int quality = Math.Clamp((int)N(v, "resolution", 1), 0, 3);
        int size = quality == 3 ? Math.Clamp((int)N(v, "custom_resolution", 32), 8, 64) : 16 << quality;
        // Do not discard editable voxel detail simply because the general
        // procedural-field quality is lower than the paint grid resolution.
        if (mode == 5 && sourceVolume == null) size=Math.Max(size,PaintResolution(paint));
        var slices = new Godot.Collections.Array<Image>();
        using var noise = noise_for(v);
        bool sourceWithinBudget = sourceVolume != null &&
            (long)sourceVolume.GetWidth() * sourceVolume.GetHeight() * sourceVolume.GetDepth() <= 4194304;
        var sourceSlices = sourceWithinBudget ? sourceVolume!.GetData() : null;
        bool validSource = sourceSlices != null && sourceSlices.Count > 0;
        if (validSource)
        {
            int width=sourceVolume!.GetWidth(), height=sourceVolume.GetHeight();
            validSource=width>0 && height>0 && sourceSlices!.Count==sourceVolume.GetDepth();
            foreach (var slice in sourceSlices!)
                if (slice == null || slice.IsEmpty() || slice.GetWidth()!=width || slice.GetHeight()!=height ||
                    slice.IsCompressed() && slice.Decompress() != Error.Ok)
                { validSource = false; break; }
        }
        // Never cache a fabricated empty mask while an external texture is
        // unavailable; a later request can recover when the data is ready.
        if (sourceVolume != null && !validSource) return null;
        // Convert the slice array once, rather than wrapping it in a Variant
        // for each voxel in the generated mask.
        using var sourceImages = new GArray();
        if (sourceSlices != null) foreach (var slice in sourceSlices) sourceImages.Add(slice);
        using var cloudNoise = mode == 8 ? _cloud.prepare(v) : null;
        var cloud = cloudNoise != null ? new FogCloudFieldOperations.CloudSampler(v, cloudNoise) : null;
        var maskScale = V(v, "scale", Vector3.One);
        var maskOffset = V(v, "offset", Vector3.Zero);
        double cloudThreshold = N(v, "threshold"), cloudContrast = Math.Max(.01, N(v, "contrast", 1));
        bool invertMask = v.GetValueOrDefault("invert", false).AsBool();
        var pixels = new float[size * size];
        var bytes = new byte[pixels.Length * sizeof(float)];
        // Sparse edits are usually much smaller than the full volume. Populate
        // a bounded dense buffer once instead of doing a dictionary lookup for
        // every voxel on every interactive update.
        float[]? paintedVolume = null;
        if (mode == 5 && !asMask && sourceVolume == null && size == PaintResolution(paint))
        {
            paintedVolume = new float[size * size * size];
            foreach (var entry in paint)
            {
                if (entry.Key.VariantType != Variant.Type.Vector3I) continue;
                var coordinate = entry.Key.AsVector3I();
                if (coordinate.X < 0 || coordinate.Y < 0 || coordinate.Z < 0 ||
                    coordinate.X >= size || coordinate.Y >= size || coordinate.Z >= size) continue;
                double value = entry.Value.AsDouble();
                if (double.IsFinite(value)) paintedVolume[(coordinate.Z * size + coordinate.Y) * size + coordinate.X] = (float)Math.Clamp(value, 0, 1);
            }
        }
        for (int z = 0; z < size; z++)
        {
            if (paintedVolume != null)
            {
                Buffer.BlockCopy(paintedVolume, z * bytes.Length, bytes, 0, bytes.Length);
                slices.Add(Image.CreateFromData(size, size, false, Image.Format.Rf, bytes));
                continue;
            }
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    var point = (new Vector3(x, y, z) + Vector3.One * .5f) / size;
                    double value;
                    if (cloud != null)
                    {
                        value = cloud.Sample(asMask ? point * maskScale + maskOffset : point);
                        if (asMask)
                        {
                            value = Math.Pow(Math.Max(0, value - cloudThreshold), cloudContrast);
                            value = Math.Clamp(invertMask ? 1 - value : value, 0, 1);
                        }
                    }
                    else if (asMask && sourceVolume != null)
                    {
                        var mapped = point * maskScale + maskOffset;
                        double sampled = mode == 7 && !new Aabb(Vector3.Zero, Vector3.One).HasPoint(mapped)
                            ? 0 : SampleVolume(sourceImages, mapped, mode != 7);
                        value = Finish(v, mode, sampled, true);
                    }
                    else if (asMask && mode == 5 && size == PaintResolution(paint) &&
                        maskScale == Vector3.One && maskOffset == Vector3.Zero)
                        value = Finish(v,mode,paint.GetValueOrDefault(new Vector3I(x,y,z),0.0).AsDouble(),true);
                    else if (asMask)
                        value = SampleMask(v, point, noise, paint, null);
                    else if (mode == 4)
                        value = Math.Clamp(noise.GetNoise3Dv(point) * .5 + .5, 0, 1);
                    else if (mode == 5 && size == PaintResolution(paint))
                        value = paint.GetValueOrDefault(new Vector3I(x,y,z),0.0).AsDouble();
                    else
                        value = SamplePaint(paint, point, false);
                    if (nestedImages.Count > 0)
                        value *= Math.Clamp(SampleVolume(nestedImages, point, false), 0, 1);
                    pixels[y * size + x] = double.IsFinite(value) && float.IsFinite((float)value) ? (float)value : 0;
                }
            }
            Buffer.BlockCopy(pixels, 0, bytes, 0, bytes.Length);
            slices.Add(Image.CreateFromData(size, size, false, Image.Format.Rf, bytes));
        }

        var result = new ImageTexture3D();
        if (result.Create(Image.Format.Rf, size, size, size, false, slices) != Error.Ok)
        {
            result.Dispose();
            return null;
        }
        FogField.builds++;
        var images = FogField.texture_images;
        // Account for both the retained float slices and the GPU texture.
        // A count-only cache can retain dozens of full-size painting previews.
        const long cacheBudgetBytes = 16L * 1024 * 1024;
        long retainedBytes = 0;
        foreach (var entry in textures)
            if (entry.Value.AsGodotObject() is Texture3D cachedVolume && GodotObject.IsInstanceValid(cachedVolume))
                retainedBytes += (long)cachedVolume.GetWidth() * cachedVolume.GetHeight() * cachedVolume.GetDepth() * sizeof(float) * 2;
        long incomingBytes = (long)size * size * size * sizeof(float) * 2;
        while (textures.Count > 0 && (textures.Count >= FogField.MAX_CACHE || retainedBytes + incomingBytes > cacheBudgetBytes))
        {
            var first = textures.Keys.First();
            string firstKey = first.AsString();
            if (textures[first].AsGodotObject() is Texture3D oldest && GodotObject.IsInstanceValid(oldest))
            {
                retainedBytes -= (long)oldest.GetWidth() * oldest.GetHeight() * oldest.GetDepth() * sizeof(float) * 2;
                images.Remove(unchecked((long)oldest.GetInstanceId()));
            }
            if (CachedImageIds.Remove(firstKey, out long imageId)) images.Remove(imageId);
            textures.Remove(first);
        }
        long resultId = unchecked((long)result.GetInstanceId());
        images[resultId] = slices;
        CachedImageIds[key] = resultId;
        textures[key] = result;
        return result;
    }
    internal Settings PrepareMaskCpu(Settings values)
    {
        var texture = Texture(values, true, 0);
        var images = new GArray();
        if (texture != null && FogField.texture_images.TryGetValue(unchecked((long)texture.GetInstanceId()), out var raw))
        {
            using var slices = raw.AsGodotArray();
            foreach (var image in slices) images.Add(image);
        }
        return new Settings { ["values"] = values, ["images"] = images, ["mask"] = new Settings(),
            ["baked_local_mask"] = true, ["error"] = images.Count == 0 ?
                "Local mask is unavailable, cyclic, or exceeds three nested mask levels." : "" };
    }

    public Settings prepare_cpu(Settings v,int depth)
    {
        var images = new GArray();
        int kind = (int)N(v, "mode");
        if (kind == 7)
        {
            using var prepared = _mesh.prepare(v.GetValueOrDefault("boundary_mesh", "").AsString());
            using var slices = prepared.GetValueOrDefault("slices", new GArray()).AsGodotArray();
            foreach (var image in slices) images.Add(image);
        }
        else if (kind is 4 or 5 or 8)
        {
            var volume = texture(v, false);
            if (volume != null)
            {
                if (FogField.texture_images.TryGetValue(unchecked((long)volume.GetInstanceId()), out var cached))
                {
                    using var slices = cached.AsGodotArray();
                    foreach (var image in slices) images.Add(image);
                }
                else if ((long)volume.GetWidth()*volume.GetHeight()*volume.GetDepth() <= 4194304)
                {
                    var data = volume.GetData();
                    if (data != null)
                    {
                        bool valid = data.Count == volume.GetDepth() && volume.GetWidth() > 0 && volume.GetHeight() > 0;
                        foreach (var image in data)
                            if (image == null || image.IsEmpty() || image.GetWidth() != volume.GetWidth() ||
                                image.GetHeight() != volume.GetHeight() || image.IsCompressed() && image.Decompress() != Error.Ok)
                            { valid = false; break; }
                        if (valid) foreach (var image in data) images.Add(image);
                    }
                }
            }
        }
        var mask = new Settings();
        var resolved = ResolveMask(v, out bool invalid);
        if (resolved != null)
        {
            using var settings = resolved.Get("values").AsGodotDictionary();
            mask = PrepareMaskCpu(settings);
        }
        string error = (kind is 4 or 5 or 7 or 8) && images.Count == 0 ?
            "Field volume is unavailable or exceeds the CPU readback budget." :
            invalid ? "Local mask reference is unavailable." : mask.GetValueOrDefault("error", "").AsString();
        return new Settings { ["values"] = v, ["images"] = images, ["mask"] = mask, ["error"] = error };
    }
}
