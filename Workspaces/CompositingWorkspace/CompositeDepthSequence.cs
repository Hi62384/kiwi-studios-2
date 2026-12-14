using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

// A sequence is a lightweight manifest of separate measured resources.
// Its image data is never embedded as an array in the compositing document.
internal static class CompositeDepthSequence
{
    internal const string Property = "depth_sequence";
    internal const int MaximumFrames = 4096;
    internal sealed record Manifest(string Footage, double[] Times, string[] Paths);

    internal static bool Enabled(Settings settings)
    {
        if (!settings.TryGetValue(Property, out var raw) || raw.VariantType == Variant.Type.Nil) return false;
        if (raw.VariantType != Variant.Type.Dictionary) return true;
        using var data = raw.AsGodotDictionary();
        return data.Count > 0;
    }

    internal static Manifest? Read(Settings settings)
    {
        if (!settings.TryGetValue(Property, out var raw) || raw.VariantType != Variant.Type.Dictionary) return null;
        using var data = raw.AsGodotDictionary();
        string footage = data.GetValueOrDefault("footage", "").AsString();
        var timeData = data.GetValueOrDefault("times", Array.Empty<double>());
        var pathData = data.GetValueOrDefault("paths", Array.Empty<string>());
        if (timeData.VariantType != Variant.Type.PackedFloat64Array || pathData.VariantType != Variant.Type.PackedStringArray)
            return null;
        var times = timeData.AsFloat64Array();
        var paths = pathData.AsStringArray();
        if (footage.Length == 0 || times.Length == 0 || times.Length > MaximumFrames || paths.Length != times.Length) return null;
        for (int i = 0; i < times.Length; i++)
            if (!double.IsFinite(times[i]) || times[i] < 0 || i > 0 && times[i]-times[i-1] <= .000001 ||
                paths[i].Length == 0 || !KiwiFootageDepthMap.IsResourcePath(paths[i])) return null;
        return new Manifest(footage,times,paths);
    }

    internal static KiwiFootageDepthMap? Load(string path)
    {
        if (!KiwiFootageDepthMap.IsResourcePath(path) || !ResourceLoader.Exists(path)) return null;
        // The asset itself is read afresh, including its embedded raster, but
        // external dependencies (especially the managed C# script) stay shared.
        // IgnoreDeep can recreate script resources during consecutive frame loads.
        var resource = ResourceLoader.Load(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        if (resource is KiwiFootageDepthMap { IsUsable: true, HasAlignedCamera: true, DepthUnits: 1 } asset &&
            asset.SourceMethod != KiwiFootageDepthMap.Method.Monocular && asset.FootagePath.Length > 0 &&
            FootageCameraCalibration.Valid(asset.Lens) && FootageCameraCalibration.ValidCamera(asset.CameraPose))
            return asset;
        resource?.Dispose();
        return null;
    }

    internal static Settings? Build(string[] paths, out string error)
    {
        error = "";
        if (paths.Length == 0 || paths.Length > MaximumFrames)
        { error = $"Select between 1 and {MaximumFrames} aligned metric depth resources."; return null; }
        var rows = new List<(double Time,string Path)>(paths.Length);
        string footage = "";
        foreach (string path in paths.Distinct(StringComparer.Ordinal))
        {
            string resolved = CompositingEvaluator.ResolveDepthPath(path);
            using var asset = Load(resolved);
            if (asset == null)
            { error = $"{path.GetFile()} is not an aligned measured metric depth resource."; return null; }
            if (footage.Length == 0) footage = asset.FootagePath;
            if (!CompositeFootageRelink.SameSource(footage, asset.FootagePath))
            { error = "Every depth frame must refer to the same source footage."; return null; }
            rows.Add((asset.SourceTime,ProjectAssetReference.Encode(path,ProjectAssetReference.Root())));
        }
        rows.Sort((a,b)=>a.Time.CompareTo(b.Time));
        for (int i = 1; i < rows.Count; i++)
            if (rows[i].Time-rows[i-1].Time <= .000001)
            { error = "Two depth assets claim the same source frame. Choose one observation per frame."; return null; }
        return new Settings { ["footage"]=footage, ["times"]=rows.Select(row=>row.Time).ToArray(),
            ["paths"]=rows.Select(row=>row.Path).ToArray() };
    }

    // Mapping both sides to the presentation index handles a held VFR frame
    // without inventing measurements at the next presentation timestamp.
    internal static int Select(Manifest manifest,double time,CompositeFootageDecoder.Index? index)
    {
        if (!double.IsFinite(time)) return -1;
        double At(double t)=>index?.At(t)??t;
        double target=At(time);
        int lo=0,hi=manifest.Times.Length;
        while(lo<hi)
        {
            int mid=lo+(hi-lo)/2;
            if(At(manifest.Times[mid])<target-.0001)lo=mid+1;else hi=mid;
        }
        if(lo>=manifest.Times.Length||Math.Abs(At(manifest.Times[lo])-target)>.0001)return -1;
        // Multiple assets mapped to the same presentation frame are ambiguous.
        if(lo+1<manifest.Times.Length&&Math.Abs(At(manifest.Times[lo+1])-target)<=.0001)return -1;
        return lo;
    }
}

public partial class CompositingEvaluator
{
    private CompositeBuffer? DepthSequence(Resource document, Settings settings, double time)
    {
        var manifest=CompositeDepthSequence.Read(settings);
        if(manifest==null)return Fail("Depth sequence has invalid or empty frame metadata.");
        string timingId=Value(settings,"layer_id","").AsString();
        var plate=_documents.layer_resource(document,timingId);
        if(plate==null||!CompositeRotoTiming.TryResolve(document,timingId,out var timing))
            return Fail("Depth sequence needs its original footage timing layer.");
        string footage=Text(plate,"source_path");
        if(!CompositeFootageRelink.SameSource(manifest.Footage,footage))
            return Fail("Depth sequence belongs to a different footage source.");
        CompositeBuffer Unknown(string message)
        {
            var size=Canvas(document);
            var result=DepthBuffer(Image.CreateEmpty(size.X,size.Y,false,Image.Format.Rf),time,"depth_sequence_unknown",footage);
            result.pixel_aspect_ratio=document.Get("pixel_aspect_ratio").AsSingle();
            result.InputInterpretation=message;
            return result;
        }
        if(!timing.Contains(time))return Unknown("Depth sequence is outside its footage clip.");
        double at=CgiDepthObservationTime(timingId,timing.SourceTime(time));
        if(!double.IsFinite(at))return Unknown("No finite footage source time for depth.");
        var index=FootageReader?.ReadyIndex(footage);
        if(index==null&&FootageReader is { } reader)
        {
            using var options=Options(plate);
            var decoded=reader.Frame(footage,at,fields:ReadFieldMode(options),
                inputColor:CompositeInputColor.Read(Value(options,CompositeInputColor.Property,0)));
            if(decoded.Image==null)return Fail(decoded.Error);
            at=decoded.Time;
            index=reader.ReadyIndex(footage);
        }
        int selected=CompositeDepthSequence.Select(manifest,at,index);
        if(selected<0)return Unknown("No unique measured depth for this presentation frame.");
        string path=ResolveDepthPath(manifest.Paths[selected]);
        using var asset=CompositeDepthSequence.Load(path);
        if(asset==null)return Unknown("Missing or invalid measured depth frame: "+manifest.Paths[selected].GetFile());
        if(!CompositeFootageRelink.SameSource(asset.FootagePath,footage)||
            Math.Abs(asset.SourceTime-manifest.Times[selected])>.0001)
            return Unknown("Depth resource source or timestamp changed; rebuild its sequence manifest.");
        using var frameSettings=settings.Duplicate(false);
        frameSettings.Remove(CompositeDepthSequence.Property);
        frameSettings.Remove("texture");
        frameSettings.Remove(CompositeNamedExrSequence.Layer);
        frameSettings["path"]=manifest.Paths[selected];
        var buffer=DepthMap(document,frameSettings,time,asset);
        if(buffer!=null)buffer.InputInterpretation=$"Measured depth sequence · source frame {asset.SourceTime:F3} s. " + buffer.InputInterpretation;
        return buffer;
    }
}
