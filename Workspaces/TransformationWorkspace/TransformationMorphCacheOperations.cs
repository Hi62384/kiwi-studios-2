using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Text;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

public partial class TransformationMorphCacheOperations : RefCounted
{
    internal const int PendingPairLimit = 8;
    private const int BasisCacheLimit = 4;
    private const int PreparedPairLimit = 16;
    private sealed class TextureVersion
    {
        internal readonly WeakReference<Texture2D> Texture;
        internal readonly Action Changed;
        internal readonly long Generation;
        internal long LastUsed;
        internal long Revision;
        internal TextureVersion(Texture2D texture, Action changed,long generation,long lastUsed)
        { Texture = new(texture); Changed = changed; Generation=generation; LastUsed=lastUsed; }
    }
    private readonly Dictionary<ulong,TextureVersion> _textureVersions=new();
    internal event Action? TextureChanged;
    private readonly HashSet<ulong> _frameTextures=new();
    private bool _collectingTextureFrame;
    private long _textureGeneration,_textureClock;
    internal void BeginTextureFrame() { _frameTextures.Clear(); _collectingTextureFrame = true; }
    internal void EndTextureFrame()
    {
        _collectingTextureFrame = false;
        int capacity = Math.Max(64, _frameTextures.Count);
        while (_textureVersions.Count > capacity && EvictOldestTextureVersion()) { }
    }
    private static Texture2D? Artwork(Resource state)=>state.Get("artwork").AsGodotObject() is { } artwork
        ? artwork.Get("texture").As<Texture2D>() : null;
    private string TextureStamp(Texture2D? texture)
    {
        if(texture==null || !GodotObject.IsInstanceValid(texture))return "0:0";
        ulong id=texture.GetInstanceId();
        if (_collectingTextureFrame) _frameTextures.Add(id);
        if(_textureVersions.TryGetValue(id,out var version))
        {
            if(version.Texture.TryGetTarget(out var tracked)&&GodotObject.IsInstanceValid(tracked)&&tracked==texture)
            {
                version.LastUsed=++_textureClock;
                return id+":"+version.Generation+":"+version.Revision;
            }
            if(version.Texture.TryGetTarget(out tracked)&&GodotObject.IsInstanceValid(tracked))tracked.Changed-=version.Changed;
            _textureVersions.Remove(id);
        }
        long generation=++_textureGeneration;
        Action changed=()=>
        {
            if(_textureVersions.TryGetValue(id,out var current)&&current.Generation==generation)
            {current.Revision++;TextureChanged?.Invoke();}
        };
        version=new TextureVersion(texture,changed,generation,++_textureClock);
        _textureVersions[id]=version;texture.Changed+=changed;
        if (!_collectingTextureFrame) EndTextureFrame();
        return id+":"+version.Generation+":"+version.Revision;
    }
    // Transfer-mask arrays are GPU copies. A texture can be edited in place
    // without changing its identity or dimensions, so they need the same
    // revision tracking as morph analysis to avoid displaying stale masks.
    internal string TextureRevision(Texture2D? texture)=>TextureStamp(texture);
    private bool EvictOldestTextureVersion()
    {
        var candidates = _textureVersions.Where(entry => !_frameTextures.Contains(entry.Key));
        if (!candidates.Any()) return false;
        var oldest=candidates.OrderBy(entry=>entry.Value.LastUsed).First();
        if(oldest.Value.Texture.TryGetTarget(out var texture)&&GodotObject.IsInstanceValid(texture))
            texture.Changed-=oldest.Value.Changed;
        _textureVersions.Remove(oldest.Key);
        return true;
    }
    private string StateStamp(Resource state) =>
        state.Get("id").AsString() + ":" + state.Get("revision").AsInt64() + ":" + TextureStamp(Artwork(state));

    private static string PointStamp(Variant raw)
    {
        Vector2[] points = raw.VariantType == Variant.Type.PackedVector2Array
            ? raw.AsVector2Array() : Array.Empty<Vector2>();
        var stamp = new StringBuilder(points.Length * 18 + 12);
        stamp.Append(points.Length).Append('[');
        foreach (Vector2 point in points)
        {
            stamp.Append(BitConverter.SingleToInt32Bits(point.X).ToString("X8", CultureInfo.InvariantCulture));
            stamp.Append(BitConverter.SingleToInt32Bits(point.Y).ToString("X8", CultureInfo.InvariantCulture));
        }
        return stamp.Append(']').ToString();
    }

    private static string SettingsStamp(Variant raw)
    {
        if (raw.VariantType != Variant.Type.Dictionary) return "settings:none";
        var settings = raw.AsGodotDictionary();
        static string Field(Godot.Collections.Dictionary source, string key)
        {
            Variant value = source.TryGetValue(key, out var found) ? found : default;
            string body = value.VariantType switch
            {
                Variant.Type.Float => value.AsDouble().ToString("R", CultureInfo.InvariantCulture),
                Variant.Type.Int => value.AsInt64().ToString(CultureInfo.InvariantCulture),
                Variant.Type.String => value.AsString().Length + ":" + value.AsString(),
                _ => value.ToString()
            };
            return ((int)value.VariantType).ToString(CultureInfo.InvariantCulture) + ":" + body;
        }
        return "settings:" + Field(settings, "alignment") + ":" + Field(settings, "preservation") + ":" +
            Field(settings, "guide_radius") + ":" + Field(settings, "quality") + ":" + Field(settings, "strategy");
    }

    public string signature(Resource first,Resource last,Resource? key)
    {
        Variant pointsA = key != null ? key.Call("paired_points_a") : default;
        Variant pointsB = key != null ? key.Call("paired_points_b") : default;
        Variant settings = key != null ? key.Call("settings") : default;
        return StateStamp(first) + "/" + StateStamp(last) + "/" +
            PointStamp(pointsA) + "/" + PointStamp(pointsB) + "/" + SettingsStamp(settings);
    }
    public Image? analysis_image(Texture2D? texture,int limit,out Vector2[] sampleCoordinates)
    {
        sampleCoordinates=Array.Empty<Vector2>();
        if(texture==null||!GodotObject.IsInstanceValid(texture))return null;
        try
        {
            using var source=texture.GetImage();
            return analysis_image(source,limit,out sampleCoordinates);
        }
        catch(Exception)
        {
            sampleCoordinates=Array.Empty<Vector2>();
            return null;
        }
    }
    /// <summary>
    /// Converts and downsamples an already-read image for morph analysis.
    /// Kept separate from Texture2D readback so callers can perform the CPU
    /// work on a worker thread without touching the rendering server there.
    /// The source remains owned by its caller.
    /// </summary>
    public Image? analysis_image(Image? source,int limit,out Vector2[] sampleCoordinates)
    {
        sampleCoordinates=Array.Empty<Vector2>();
        if(source==null||source.IsEmpty())return null;
        try
        {
            // The caller owns this image. bounded() converts a temporary when
            // downsampling; never convert the caller's source in place.
            using var morph=new TransformationMorphOperations();
            var bounded=morph.bounded(source,limit,out sampleCoordinates);
            if(!ReferenceEquals(bounded,source))return bounded;
            // When no resize was needed, make one owned result and normalize
            // it for analysis without changing the original image.
            var result=(Image)source.Duplicate();
            if(result.GetFormat()!=Image.Format.Rgba8)result.Convert(Image.Format.Rgba8);
            return result;
        }
        catch(Exception)
        {
            sampleCoordinates=Array.Empty<Vector2>();
            return null;
        }
    }
    public Image? analysis_image(Texture2D? texture,int limit) => analysis_image(texture,limit,out _);
    private static Image? Readback(Variant value)
    {
        try
        {
            var texture=value.As<Texture2D>();
            return texture!=null&&GodotObject.IsInstanceValid(texture)?texture.GetImage():null;
        }
        catch(Exception)
        {
            return null;
        }
    }
    private static void ReleaseActive(Node owner)
    {
        using var task=owner.Get("active_task").AsGodotDictionary();
        using var basis=owner.Get("active_basis_data").AsGodotDictionary();
        owner.Set("active_task",new Settings());
        owner.Set("active_basis_data",new Settings());
    }
    private static void ReleaseUncachedImages(Settings result)
    {
        var released=new HashSet<ulong>();
        foreach(string key in new[]{"image_a","field_a","field_b"})
            if(result.TryGetValue(key,out var value)&&value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Image image&&released.Add(image.GetInstanceId()))image.Dispose();
    }
    private Error StartImageA(Node owner,Settings task)
    {
        var source=Readback(task["texture_a"]);task.Remove("texture_a");
        var worker=new Godot.GodotThread();owner.Set("worker",worker);
        var error=worker.Start(Callable.From<Settings>(()=>
        {
            try
            {
                using(source)
                {
                    var image=analysis_image(source,task["limit"].AsInt32(),out var samples);
                    return new Settings { ["stage"]=1,["image_a"]=image!=null?Variant.From(image):default,
                        ["samples_a"]=samples };
                }
            }
            catch(Exception exception)
            {
                GD.PushWarning("Morph source analysis failed: "+exception.Message);
                return new Settings { ["stage"]=1,["samples_a"]=Array.Empty<Vector2>() };
            }
        }));
        if(error==Error.Ok)return error;
        source?.Dispose();worker.Dispose();owner.Set("worker",default(Variant));return error;
    }
    private Error StartImageBAndPrepare(Node owner,Settings task,Settings basis,Image? imageA,Vector2[] samplesA)
    {
        Image? sourceB=basis.Count==0?Readback(task["texture_b"]):null;
        task.Remove("texture_b");
        var worker=new Godot.GodotThread();owner.Set("worker",worker);
        var error=worker.Start(Callable.From<Settings>(()=>
        {
            Image? imageB=null;
            Vector2[] samplesB=Array.Empty<Vector2>();
            try
            {
                using(sourceB)
                using(imageA)
                {
                    if(basis.Count==0)imageB=analysis_image(sourceB,task["limit"].AsInt32(),out samplesB);
                    using(imageB)
                    {
                        using var morph=new TransformationMorphOperations();
                        using var settings=task["settings"].AsGodotDictionary();
                        if(basis.Count==0)
                        {
                            settings["sample_coordinates_a"]=samplesA;
                            settings["sample_coordinates_b"]=samplesB;
                        }
                        var result=morph.prepare(imageA,imageB,task["pa"].AsVector2Array(),task["pb"].AsVector2Array(),settings,basis);
                        result["analysis_us"]=(long)Time.GetTicksUsec()-task["started_usec"].AsInt64();
                        return result;
                    }
                }
            }
            catch(Exception exception)
            {
                GD.PushWarning("Morph preparation failed: "+exception.Message);
                return FailedPreparation();
            }
            finally
            {
                task.Dispose();basis.Dispose();
            }
        }));
        if(error==Error.Ok)return error;
        sourceB?.Dispose();imageA?.Dispose();worker.Dispose();owner.Set("worker",default(Variant));return error;
    }
    public Settings get_pair(Node owner,Resource first,Resource last,Resource? key)
    {
        string id=signature(first,last,key);
        var entries=owner.Get("entries").AsGodotDictionary();
        bool cached=entries.TryGetValue(id,out var existing) && existing.VariantType==Variant.Type.Dictionary;
        if(!cached && entries.ContainsKey(id))entries.Remove(id);
        var requests=owner.Get("requests").AsGodotArray();
        bool queued=false;
        bool high=key!=null&&key.Get("quality").AsString()=="High";
        string baseId=StateStamp(first)+"/"+StateStamp(last)+"/"+(high?"true":"false");
        long transition=key!=null?unchecked((long)key.GetInstanceId()):0;
        // While an artist drags a correspondence point, only the latest
        // pending version of this transition is useful. Keep requests for
        // other transitions, including those sharing the same source artwork.
        for(int i=requests.Count-1;i>=0;i--)
        {
            if(requests[i].VariantType!=Variant.Type.Dictionary)continue;
            using var request=requests[i].AsGodotDictionary();
            if(request.TryGetValue("id",out var queuedId)&&queuedId.AsString()==id){queued=true;continue;}
            if(transition!=0 && request.GetValueOrDefault("transition",0).AsInt64()==transition)requests.RemoveAt(i);
        }
        if(cached)return existing.AsGodotDictionary();
        if(owner.Get("active").AsString()!=id&&!queued&&requests.Count<PendingPairLimit)
            requests.Add(new Settings {["id"]=id,["base_id"]=baseId,["transition"]=transition,["texture_a"]=Artwork(first),["texture_b"]=Artwork(last),["limit"]=high?TransformationMorphOperations.HighAnalysisLimit:TransformationMorphOperations.StandardAnalysisLimit,["pa"]=key!=null?key.Call("paired_points_a"):Variant.From(Array.Empty<Vector2>()),["pb"]=key!=null?key.Call("paired_points_b"):Variant.From(Array.Empty<Vector2>()),["settings"]=key!=null?key.Call("settings"):Variant.From(new Settings())});
        return new Settings();
    }
    public void process(Node owner)
    {
        var worker=owner.Get("worker").As<Godot.GodotThread>();
        var entries=owner.Get("entries").AsGodotDictionary();
        var cache=owner.Get("basis_cache").AsGodotDictionary();
        if(worker!=null)
        {
            if(worker.IsAlive())return;
            var completed=worker.WaitToFinish();worker.Dispose();owner.Set("worker",default(Variant));
            var result=completed.VariantType==Variant.Type.Dictionary?completed.AsGodotDictionary():FailedPreparation();
            if(owner.Get("active").AsString().Length==0)
            {
                ReleaseUncachedImages(result);
                ReleaseActive(owner);
            }
            else if(result.TryGetValue("stage",out var stage)&&stage.AsInt32()==1)
            {
                var activeTask=owner.Get("active_task").AsGodotDictionary();
                var basis=owner.Get("active_basis_data").AsGodotDictionary();
                Image? imageA=result.TryGetValue("image_a",out var imageValue)?imageValue.As<Image>():null;
                Vector2[] samplesA=result.TryGetValue("samples_a",out var sampleValue)?sampleValue.AsVector2Array():Array.Empty<Vector2>();
                long transition=activeTask.GetValueOrDefault("transition",0).AsInt64();
                bool superseded=false;
                if(transition!=0)
                {
                    using var pending=owner.Get("requests").AsGodotArray();
                    foreach(var raw in pending)
                    {
                        if(raw.VariantType!=Variant.Type.Dictionary)continue;
                        using var candidate=raw.AsGodotDictionary();
                        if(candidate.GetValueOrDefault("transition",0).AsInt64()==transition&&
                            candidate.GetValueOrDefault("id","").AsString()!=owner.Get("active").AsString())
                        {superseded=true;break;}
                    }
                }
                if(superseded)
                {
                    // Stage one produced only a temporary CPU image. Do not
                    // start the expensive field/deformation solve for a guide
                    // revision that has already been replaced in the queue.
                    imageA?.Dispose();ReleaseActive(owner);
                    owner.Set("active","");owner.Set("active_basis","");
                }
                else
                {
                    var error=StartImageBAndPrepare(owner,activeTask,basis,imageA,samplesA);
                    if(error!=Error.Ok)
                    {
                        entries[owner.Get("active")]=FailedPreparation();ReleaseActive(owner);
                        owner.Set("active","");owner.Set("active_basis","");Trim(entries,PreparedPairLimit);owner.EmitSignal("prepared");
                    }
                    return;
                }
            }
            else
            {
                owner.Set("preparation_usec",owner.Get("preparation_usec").AsInt64()+(result.TryGetValue("analysis_us",out var elapsed)?elapsed.AsInt64():0));
                var uploadedImages=new List<Image>();
                var uploadedIds=new HashSet<ulong>();
                foreach(string name in new[]{"field_a","field_b"})
                    if(result.TryGetValue(name,out var raw)&&raw.VariantType==Variant.Type.Object&&raw.AsGodotObject() is Image image)
                    {
                        var texture=ImageTexture.CreateFromImage(image);
                        result[name]=texture;
                        if(uploadedIds.Add(image.GetInstanceId()))uploadedImages.Add(image);
                    }
                if(result.TryGetValue("basis",out var saved)&&saved.VariantType==Variant.Type.Dictionary&&result.ContainsKey("field_a")&&result.ContainsKey("field_b"))
                {var savedBasis=saved.AsGodotDictionary();savedBasis["field_a"]=result["field_a"];savedBasis["field_b"]=result["field_b"];cache[owner.Get("active_basis")]=savedBasis;result.Remove("basis");Trim(cache,BasisCacheLimit);}
                // The GPU textures now own the uploaded field data. Release
                // the temporary CPU images instead of retaining large native
                // buffers until a later managed garbage collection.
                foreach(var image in uploadedImages)image.Dispose();
                entries[owner.Get("active")]=result;ReleaseActive(owner);owner.Set("active","");owner.Set("active_basis","");Trim(entries,PreparedPairLimit);owner.EmitSignal("prepared");
            }
        }
        var requests=owner.Get("requests").AsGodotArray();
        bool ValidRequest(Variant value)
        {
            if(value.VariantType!=Variant.Type.Dictionary)return false;
            using var request=value.AsGodotDictionary();
            return request.ContainsKey("id")&&request.ContainsKey("base_id")&&request.ContainsKey("texture_a")&&request.ContainsKey("texture_b")&&
                request.ContainsKey("limit")&&request.ContainsKey("pa")&&request.ContainsKey("pb")&&request.ContainsKey("settings")&&
                request["id"].VariantType==Variant.Type.String&&request["base_id"].VariantType==Variant.Type.String&&
                request["limit"].VariantType==Variant.Type.Int&&request["pa"].VariantType==Variant.Type.PackedVector2Array&&
                request["pb"].VariantType==Variant.Type.PackedVector2Array&&request["settings"].VariantType==Variant.Type.Dictionary&&
                request["id"].AsString().Length>0&&request["base_id"].AsString().Length>0&&
                request["limit"].AsInt64()>0&&request["limit"].AsInt64()<=TransformationMorphOperations.HighAnalysisLimit;
        }
        while(requests.Count>0&&!ValidRequest(requests[0]))requests.RemoveAt(0);
        if(requests.Count==0)return;
        var task=requests[0].AsGodotDictionary();requests.RemoveAt(0);
        owner.Set("active",task["id"]);owner.Set("active_basis",task["base_id"]);owner.Set("active_task",task);
        owner.Set("analysis_count",owner.Get("analysis_count").AsInt64()+1);
        // A worker must not read a live cache entry while ClearPreview or a
        // cache trim mutates that dictionary on the main thread. Duplicate the
        // lightweight analysis metadata while keeping immutable Image fields
        // shared by reference.
        bool hasBasis=cache.TryGetValue(task["base_id"],out var found);
        if(hasBasis&&found.VariantType!=Variant.Type.Dictionary)cache.Remove(task["base_id"]);
        var basisForTask=hasBasis&&found.VariantType==Variant.Type.Dictionary
            ?found.AsGodotDictionary().Duplicate(true):new Settings();
        if(basisForTask.Count>0&&(!basisForTask.ContainsKey("analysis_a")||!basisForTask.ContainsKey("analysis_b")||
            !basisForTask.ContainsKey("field_a")||!basisForTask.ContainsKey("field_b")||
            basisForTask["analysis_a"].VariantType!=Variant.Type.Dictionary||basisForTask["analysis_b"].VariantType!=Variant.Type.Dictionary||
            !TransformationMorphOperations.ValidField(basisForTask["field_a"])||
            !TransformationMorphOperations.ValidField(basisForTask["field_b"])))
        {
            cache.Remove(task["base_id"]);
            basisForTask.Clear();
        }
        owner.Set("active_basis_data",basisForTask);task["started_usec"]=(long)Time.GetTicksUsec();
        if(basisForTask.Count==0)
        {
            owner.Set("field_analysis_count",owner.Get("field_analysis_count").AsInt64()+1);
            var error=StartImageA(owner,task);
            if(error==Error.Ok)return;
        }
        else
        {
            task.Remove("texture_a");task.Remove("texture_b");
            var error=StartImageBAndPrepare(owner,task,basisForTask,null,Array.Empty<Vector2>());
            if(error==Error.Ok)return;
        }
        entries[owner.Get("active")]=FailedPreparation();ReleaseActive(owner);owner.Set("active","");owner.Set("active_basis","");Trim(entries,PreparedPairLimit);owner.EmitSignal("prepared");
    }

    private static Settings FailedPreparation() => new()
    {
        ["valid"] = false,
        ["empty_a"] = false,
        ["empty_b"] = false,
        ["reason"] = "Morph preparation unavailable. Using a crossfade."
    };

    internal static void RetainPendingPairs(Node owner, HashSet<string> visiblePairs)
    {
        using var requests = owner.Get("requests").AsGodotArray();
        for (int index = requests.Count - 1; index >= 0; index--)
        {
            if(requests[index].VariantType!=Variant.Type.Dictionary){requests.RemoveAt(index);continue;}
            using var request = requests[index].AsGodotDictionary();
            if (!request.ContainsKey("id")||!visiblePairs.Contains(request["id"].AsString()))
                requests.RemoveAt(index);
        }
        // Keep the running pair alive: it may become visible again while its
        // worker is still running, and cancelling it here would force the
        // same expensive analysis to restart during timeline scrubbing.
    }

    private static void Trim(Settings entries,int count){while(entries.Count>count)entries.Remove(entries.Keys.First());}
    internal static void ClearPreview(Node owner)
    {
        using var requests = owner.Get("requests").AsGodotArray();
        using var entries = owner.Get("entries").AsGodotDictionary();
        using var basis = owner.Get("basis_cache").AsGodotDictionary();
        requests.Clear();
        entries.Clear();
        basis.Clear();
        owner.Set("active", "");
        owner.Set("active_basis", "");
    }

    public void exit_tree(Node owner)
    {
        ClearPreview(owner);
        foreach(var version in _textureVersions.Values)
            if(version.Texture.TryGetTarget(out var texture)&&GodotObject.IsInstanceValid(texture))texture.Changed-=version.Changed;
        _textureVersions.Clear();
        _frameTextures.Clear();
        var worker = owner.Get("worker").As<Godot.GodotThread>();
        if (worker != null)
        {
            var completed=worker.WaitToFinish();
            if(completed.VariantType==Variant.Type.Dictionary)ReleaseUncachedImages(completed.AsGodotDictionary());
            owner.Set("worker", default(Variant));
            worker.Dispose();
        }
        ReleaseActive(owner);
    }
}
