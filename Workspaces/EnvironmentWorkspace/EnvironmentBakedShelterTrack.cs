using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

// Read-only bounded projection of a completed existing physics bake.
internal sealed class EnvironmentBakedShelterTrack
{
    internal const int MaxSamples=129;
    private readonly record struct Frame(Transform3D Pose,Vector3[] Points,bool Active);
    internal readonly record struct Sample(Transform3D Pose,Vector3[] Left,Vector3[] Right,float Weight)
    {
        internal Vector3 Point(int index)=>Left[index].Lerp(Right[index],Weight);
    }

    internal double[] Times{get;}
    private readonly Frame[] _frames;
    internal int Signature{get;}
    private EnvironmentBakedShelterTrack(double[] times,Frame[] frames,int signature)
    {Times=times;_frames=frames;Signature=signature;}

    internal static EnvironmentBakedShelterTrack? Build(KiwiTimelinePhysics physics,Settings bake,
        double from,double to,double rate,int count,int pointCount)
    {
        if(count is <2 or >4096||pointCount is <0 or >256||!double.IsFinite(from)||!double.IsFinite(to)||
            to<=from||!double.IsFinite(rate)||rate<=0||string.IsNullOrEmpty(physics.signature)||
            bake.GetValueOrDefault("signature","").AsString()!=physics.signature||
            bake.GetValueOrDefault("portable",false).AsBool())return null;
        int length=Math.Min(count,MaxSamples);
        var frames=new Frame[length];var times=new double[length];var hash=new HashCode();
        hash.Add(physics.signature);hash.Add(from);hash.Add(to);hash.Add(rate);hash.Add(count);hash.Add(pointCount);
        for(int i=0;i<length;i++)
        {
            int index=(int)Math.Round(i*(count-1d)/(length-1));
            double time=index==count-1?to:Math.Min(to,from+index/rate);
            if(i>0&&time<=times[i-1])return null;
            using var state=physics._baked(bake,time);
            if(state.Count==0)return null;
            bool active=state.GetValueOrDefault("initialized",false).AsBool()&&state.GetValueOrDefault("active",true).AsBool()&&
                !state.GetValueOrDefault("destruction_detached",false).AsBool();
            var pose=state.GetValueOrDefault("pose",Transform3D.Identity).AsTransform3D();
            var points=active&&pointCount>0?state.GetValueOrDefault("points",Array.Empty<Vector3>()).AsVector3Array():Array.Empty<Vector3>();
            if(active&&(!pose.IsFinite()||Math.Abs(pose.Basis.Determinant())<1e-8f||
                points.Length!=pointCount||points.Any(p=>!p.IsFinite())))return null;
            times[i]=time;frames[i]=new Frame(pose,points,active);
            hash.Add(time);hash.Add(active);hash.Add(pose);
            foreach(var point in points)hash.Add(point);
        }
        return new EnvironmentBakedShelterTrack(times,frames,hash.ToHashCode());
    }

    internal bool TrySample(double time,out Sample sample)
    {
        sample=default;
        if(!double.IsFinite(time)||time<Times[0]-1e-7||time>Times[^1]+1e-7)return false;
        int found=Array.BinarySearch(Times,time);
        int left=found>=0?found:Math.Clamp(~found-1,0,Times.Length-1);
        int right=Math.Min(left+1,Times.Length-1);
        if(!_frames[left].Active)return false;
        var first=_frames[left];var next=_frames[right];
        float mix=found>=0||left==right||!next.Active?0:(float)Math.Clamp((time-Times[left])/(Times[right]-Times[left]),0,1);
        if(mix==0)next=first;
        sample=new Sample(mix==0?first.Pose:first.Pose.InterpolateWith(next.Pose,mix),first.Points,next.Points,mix);
        return true;
    }

    internal static EnvironmentAnimatedOcclusion.BoxFrame? TriangleFrame(Sample sample,int[] indices,
        Transform3D environmentToScene,Vector3 sceneUp)
    {
        if(sample.Left==null||sample.Left.Length<3||sample.Left.Length!=sample.Right.Length||
            indices.Length<3||indices.Length%3!=0||indices.Length>384)return null;
        var bounds=new Aabb(sample.Point(0),Vector3.Zero);
        for(int i=1;i<sample.Left.Length;i++)bounds=bounds.Expand(sample.Point(i));
        var center=bounds.GetCenter();
        var faces=new Vector3[indices.Length];
        for(int i=0;i<faces.Length;i++)
        {
            if((uint)indices[i]>=(uint)sample.Left.Length)return null;
            faces[i]=sample.Point(indices[i])-center;
        }
        var shift=new Transform3D(Basis.Identity,-center);
        return new EnvironmentAnimatedOcclusion.BoxFrame(shift*environmentToScene,sceneUp,(bounds.Size*.5f).Max(Vector3.One*.0001f))
            {Kind=EnvironmentAnimatedOcclusion.ShapeKind.Triangles,Faces=faces};
    }
}

internal sealed class EnvironmentBakedShelterCache
{
    private const long MaxGroupRawBytes=8*1024*1024;
    private readonly record struct Key(string Signature,double From,double To,double Rate,int Count,ulong CacheId,
        long Bytes,double ClipStart,double ClipEnd,int Points);
    private sealed class Entry
    {
        internal ActorData Actor=null!;
        internal Key Key;
        internal EnvironmentBakedShelterTrack? Track;
        internal Action Changed=null!;
        internal bool Invalid;
    }
    private readonly Dictionary<string,Entry> _entries=new(StringComparer.Ordinal);
    private readonly HashSet<string> _seen=new(StringComparer.Ordinal);
    internal void Begin()=>_seen.Clear();

    internal EnvironmentBakedShelterTrack? Get(ActorData actor,ActorClip clip,KiwiTimelinePhysics physics,Settings bake,int pointCount)
    {
        if(bake.GetValueOrDefault("portable",false).AsBool()||bake.GetValueOrDefault("signature","").AsString()!=physics.signature||
            string.IsNullOrEmpty(physics.signature))return null;
        double from=bake.GetValueOrDefault("from",double.NaN).AsDouble(),to=bake.GetValueOrDefault("to",double.NaN).AsDouble(),
            rate=bake.GetValueOrDefault("rate",double.NaN).AsDouble(),end=clip.start_time+clip.duration;
        if(!double.IsFinite(from)||!double.IsFinite(to)||!double.IsFinite(rate)||rate<=0||
            !double.IsFinite(end)||from>clip.start_time+1e-6||to<end-1e-6)return null;
        var resource=bake.GetValueOrDefault("cache").As<KiwiPhysicsBakeCache>();
        int count;
        if(resource!=null)
        {
            if(!resource.complete||resource.raw_bytes<0||resource.raw_bytes>MaxGroupRawBytes||resource.count>4096)return null;
            count=(int)resource.count;
        }
        else
        {
            using var frames=bake.GetValueOrDefault("frames",new Godot.Collections.Array()).AsGodotArray();
            count=frames.Count;
        }
        if(count is <2 or >4096||Math.Abs(count-1-(to-from)*rate)>1.001)return null;
        var key=new Key(physics.signature,from,to,rate,count,resource?.GetInstanceId()??0UL,resource?.raw_bytes??0L,
            clip.start_time,end,pointCount);
        _seen.Add(actor.id);
        if(_entries.TryGetValue(actor.id,out var existing)&&!existing.Invalid&&existing.Actor==actor&&existing.Key==key)return existing.Track;
        Remove(actor.id);
        if(_entries.Count>=EnvironmentAnimatedOcclusion.MaximumBoxes)return null;
        var entry=new Entry{Actor=actor,Key=key};
        entry.Changed=()=>entry.Invalid=true;
        actor.Changed+=entry.Changed;
        _entries[actor.id]=entry;
        entry.Track=EnvironmentBakedShelterTrack.Build(physics,bake,from,to,rate,count,pointCount);
        return entry.Track;
    }
    internal void End()
    {
        foreach(string id in _entries.Keys.Where(id=>!_seen.Contains(id)).ToArray())Remove(id);
    }
    private void Remove(string id)
    {
        if(_entries.Remove(id,out var entry)&&GodotObject.IsInstanceValid(entry.Actor))entry.Actor.Changed-=entry.Changed;
    }
    internal void Clear()
    {
        foreach(string id in _entries.Keys.ToArray())Remove(id);
        _seen.Clear();
    }
}
